// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace NebulaDirector.Core.Copy;

/// <summary>Error de lectura del Origen (se reintenta ReadRetries veces y después se informa como Failed).</summary>
internal sealed class SourceReadException(string message, Exception? inner = null) : IOException(message, inner);

/// <summary>Error de escritura o de Verificación en el Destino (se reintenta WriteRetries veces y después se aborta).</summary>
internal sealed class DestWriteException(string message, Exception? inner = null) : IOException(message, inner);

/// <summary>El sistema de archivos del Destino no soporta lo pedido (ERROR_INVALID_FUNCTION / ERROR_NOT_SUPPORTED): afecta solo a ese ítem, nunca aborta la corrida y no se reintenta.</summary>
internal sealed class FsLimitationException(string message, Exception? inner = null) : IOException(message, inner);

/// <summary>Fin de la corrida por error irrecuperable en el Destino.</summary>
internal sealed class AbortException(string message) : Exception(message);

internal readonly record struct FileMeta(uint Attributes, long Creation, long Access, long Write, long Change,
                                         long Size, uint Links, ulong Volume, ulong Id0, ulong Id1)
{
    public string LinkKey => $"{Volume:x}-{Id0:x}-{Id1:x}";
}

/// <summary>P/Invoke del motor de Copia y de la lectura sin caché.</summary>
internal static unsafe class Win32
{
    public const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
    public const uint FILE_READ_ATTRIBUTES = 0x80, FILE_WRITE_ATTRIBUTES = 0x100;
    public const uint READ_CONTROL = 0x20000, WRITE_DAC = 0x40000, WRITE_OWNER = 0x80000, ACCESS_SYSTEM_SECURITY = 0x01000000;
    public const uint SHARE_ALL = 7;
    public const uint CREATE_NEW = 1, CREATE_ALWAYS = 2, OPEN_EXISTING = 3;
    public const uint FLAG_BACKUP_SEMANTICS = 0x02000000, FLAG_OPEN_REPARSE_POINT = 0x00200000,
                      FLAG_NO_BUFFERING = 0x20000000, FLAG_SEQUENTIAL_SCAN = 0x08000000;

    public const uint ATTR_READONLY = 1, ATTR_HIDDEN = 2, ATTR_SYSTEM = 4, ATTR_DIRECTORY = 0x10, ATTR_ARCHIVE = 0x20,
                      ATTR_NORMAL = 0x80, ATTR_TEMPORARY = 0x100, ATTR_SPARSE = 0x200, ATTR_REPARSE = 0x400,
                      ATTR_COMPRESSED = 0x800, ATTR_OFFLINE = 0x1000, ATTR_NOT_INDEXED = 0x2000, ATTR_ENCRYPTED = 0x4000;

    public const int ERROR_FILE_NOT_FOUND = 2, ERROR_PATH_NOT_FOUND = 3, ERROR_PRIVILEGE_NOT_HELD = 1314,
                     ERROR_ALREADY_EXISTS = 183, ERROR_MORE_DATA = 234, ERROR_HANDLE_EOF = 38, ERROR_NO_MORE_FILES = 18,
                     ERROR_FILE_EXISTS = 80, ERROR_INVALID_PARAMETER = 87, ERROR_NOT_SUPPORTED = 50, ERROR_INVALID_FUNCTION = 1;

    public const uint FSCTL_SET_COMPRESSION = 0x9C040, FSCTL_SET_SPARSE = 0x900C4, FSCTL_QUERY_ALLOCATED_RANGES = 0x940CF,
                      FSCTL_GET_REPARSE_POINT = 0x900A8, FSCTL_SET_REPARSE_POINT = 0x900A4;

    public const uint IO_REPARSE_TAG_SYMLINK = 0xA000000C;

    /// <summary>
    /// Tags de reanálisis cuyo elemento lleva datos propios y se copia como archivo o carpeta común (el sistema los resuelve al leer).
    /// Fuente: winnt.h y [MS-FSCC] 2.1.2.1 (Reparse Tags). Cualquier otro tag (symlink, junction, alias de ejecución de apps,
    /// OneDrive de archivo "link", etc.) se copia tal cual como punto de reanálisis, sin abrirlo siguiendo el enlace.
    /// </summary>
    public static bool IsDataReparse(uint tag) =>
        tag is 0x80000017u          // IO_REPARSE_TAG_WOF: archivo comprimido por Windows (Compact OS / LZX)
            or 0x80000013u          // IO_REPARSE_TAG_DEDUP: archivo deduplicado
            or 0x80000007u          // IO_REPARSE_TAG_SIS: Single Instance Storage (herencia de Windows Server)
            or 0x80000006u          // IO_REPARSE_TAG_HSM2: almacenamiento jerárquico (datos fuera de línea)
            or 0xC0000004u          // IO_REPARSE_TAG_HSM: almacenamiento jerárquico
            or 0x80000015u          // IO_REPARSE_TAG_FILE_PLACEHOLDER: marcador de OneDrive viejo
            or 0x9000001Cu          // IO_REPARSE_TAG_PROJFS: Projected File System
        || IsCloud(tag);            // IO_REPARSE_TAG_CLOUD (0x9000001A) y CLOUD_1..CLOUD_F (0x9000X01A)

    private static bool IsCloud(uint tag) => (tag & 0xFFFF0FFFu) == 0x9000001Au;

    [StructLayout(LayoutKind.Sequential)]
    public struct FILETIME { public uint Low, High; public readonly long ToLong() => ((long)High << 32) | Low; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WIN32_FIND_DATAW
    {
        public uint dwFileAttributes;
        public FILETIME ftCreationTime, ftLastAccessTime, ftLastWriteTime;
        public uint nFileSizeHigh, nFileSizeLow, dwReserved0, dwReserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string cFileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string cAlternateFileName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WIN32_FIND_STREAM_DATA
    {
        public long StreamSize;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)] public string cStreamName;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WIN32_FILE_ATTRIBUTE_DATA
    {
        public uint dwFileAttributes;
        public FILETIME ftCreationTime, ftLastAccessTime, ftLastWriteTime;
        public uint nFileSizeHigh, nFileSizeLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BY_HANDLE_FILE_INFORMATION
    {
        public uint dwFileAttributes;
        public FILETIME ftCreationTime, ftLastAccessTime, ftLastWriteTime;
        public uint dwVolumeSerialNumber, nFileSizeHigh, nFileSizeLow, nNumberOfLinks, nFileIndexHigh, nFileIndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FILE_BASIC_INFO
    {
        public long CreationTime, LastAccessTime, LastWriteTime, ChangeTime;
        public uint FileAttributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FILE_ID_INFO { public ulong VolumeSerialNumber, Id0, Id1; }

    [StructLayout(LayoutKind.Sequential)]
    public struct FILE_ALLOCATED_RANGE_BUFFER { public long Offset, Length; }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool FlushFileBuffers(SafeFileHandle h);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool DeviceIoControl(SafeFileHandle h, uint code, void* inBuf, uint inLen, void* outBuf, uint outLen, out uint returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern IntPtr FindFirstFileExW(string name, int infoLevel, out WIN32_FIND_DATAW data, int searchOp, IntPtr filter, int flags);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool FindNextFileW(IntPtr h, out WIN32_FIND_DATAW data);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern IntPtr FindFirstStreamW(string name, int infoLevel, out WIN32_FIND_STREAM_DATA data, uint flags);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool FindNextStreamW(IntPtr h, out WIN32_FIND_STREAM_DATA data);

    [DllImport("kernel32.dll")]
    public static extern bool FindClose(IntPtr h);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool GetFileAttributesExW(string name, int level, out WIN32_FILE_ATTRIBUTE_DATA data);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool SetFileAttributesW(string name, uint attrs);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool DeleteFileW(string name);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool RemoveDirectoryW(string name);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool CreateDirectoryW(string name, IntPtr security);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, char* buf, uint len, uint flags);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool CreateHardLinkW(string newName, string existing, IntPtr security);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool CreateSymbolicLinkW(string link, string target, uint flags);

    [DllImport("ntdll.dll")]
    public static extern int NtQueryInformationFile(SafeFileHandle h, out IO_STATUS_BLOCK io, byte* buf, uint len, int fileInformationClass);

    [DllImport("ntdll.dll")]
    public static extern uint RtlNtStatusToDosError(int status);

    [StructLayout(LayoutKind.Sequential)]
    public struct IO_STATUS_BLOCK { public IntPtr Status; public IntPtr Information; }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern uint GetCompressedFileSizeW(string name, out uint high);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool GetDiskFreeSpaceExW(string dir, out ulong freeAvailable, out ulong total, out ulong totalFree);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool GetDiskFreeSpaceW(string root, out uint spc, out uint bps, out uint free, out uint total);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool GetVolumePathNameW(string path, StringBuilder buf, uint len);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, StringBuilder buf, uint len);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetFileInformationByHandle(SafeFileHandle h, out BY_HANDLE_FILE_INFORMATION info);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "GetFileInformationByHandleEx")]
    public static extern bool GetFileBasicInfo(SafeFileHandle h, int cls, out FILE_BASIC_INFO info, uint size);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "GetFileInformationByHandleEx")]
    public static extern bool GetFileIdInfo(SafeFileHandle h, int cls, out FILE_ID_INFO info, uint size);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "SetFileInformationByHandle")]
    public static extern bool SetFileBasicInfo(SafeFileHandle h, int cls, ref FILE_BASIC_INFO info, uint size);

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool GetKernelObjectSecurity(SafeFileHandle h, uint info, byte[]? sd, uint len, out uint needed);

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool SetKernelObjectSecurity(SafeFileHandle h, uint info, byte[] sd);

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool GetSecurityDescriptorControl(byte[] sd, out ushort control, out uint revision);

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool SetSecurityDescriptorControl(byte[] sd, ushort bitsOfInterest, ushort bitsToSet);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool EncryptFileW(string name);

    public delegate uint ExportCallback(IntPtr data, IntPtr ctx, uint length);
    public delegate uint ImportCallback(IntPtr data, IntPtr ctx, ref uint length);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    public static extern uint OpenEncryptedFileRawW(string name, uint flags, out IntPtr ctx);

    [DllImport("advapi32.dll")]
    public static extern void CloseEncryptedFileRaw(IntPtr ctx);

    [DllImport("advapi32.dll")]
    public static extern uint ReadEncryptedFileRaw(ExportCallback cb, IntPtr cbCtx, IntPtr ctx);

    [DllImport("advapi32.dll")]
    public static extern uint WriteEncryptedFileRaw(ImportCallback cb, IntPtr cbCtx, IntPtr ctx);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool GetVolumeInformationW(string root, StringBuilder? volumeName, uint volumeNameLen, IntPtr serial, IntPtr maxComponent,
                                                    out uint flags, StringBuilder? fsName, uint fsNameLen);

    // ---- Ayudas ----

    /// <summary>Código de error de Windows de una excepción de E/S: el Win32Exception interno o, si no, el HResult 0x8007xxxx.</summary>
    public static int ErrorCode(Exception? e)
    {
        for (var x = e; x is not null; x = x.InnerException)
        {
            if (x is Win32Exception w && w.NativeErrorCode != 0) return w.NativeErrorCode;
            if ((x.HResult & unchecked((int)0xFFFF0000)) == unchecked((int)0x80070000)) return x.HResult & 0xFFFF;
        }
        return 0;
    }

    /// <summary>El Destino rechazó la operación por una limitación de su sistema de archivos (no por un fallo del disco).</summary>
    public static bool IsFsLimitation(Exception? e) => ErrorCode(e) is ERROR_INVALID_FUNCTION or ERROR_NOT_SUPPORTED;

    public static IOException Error(int code, string what) =>
        new($"{what}: {new Win32Exception(code).Message} (error {code})", new Win32Exception(code));

    public static SafeFileHandle Open(string path, uint access, uint disposition, uint flags, string what)
    {
        var h = CreateFileW(path, access, SHARE_ALL, IntPtr.Zero, disposition, flags, IntPtr.Zero);
        if (h.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            h.Dispose();
            throw Error(err, what);
        }
        return h;
    }

    /// <summary>Atributos del elemento mismo (no sigue enlaces). null si no existe.</summary>
    public static WIN32_FILE_ATTRIBUTE_DATA? TryGetAttributes(string path)
    {
        if (!GetFileAttributesExW(path, 0, out var d)) return null;
        return d;
    }

    public static long Size(in WIN32_FILE_ATTRIBUTE_DATA d) => ((long)d.nFileSizeHigh << 32) | d.nFileSizeLow;

    public static DateTime ToUtc(long fileTime) => fileTime <= 0 ? DateTime.MinValue : DateTime.FromFileTimeUtc(fileTime);

    public static FileMeta QueryMeta(SafeFileHandle h)
    {
        if (!GetFileInformationByHandle(h, out var bh)) throw Error(Marshal.GetLastWin32Error(), "GetFileInformationByHandle");
        long change = 0;
        if (GetFileBasicInfo(h, 0, out var bi, (uint)sizeof(FILE_BASIC_INFO))) change = bi.ChangeTime;
        ulong vol = bh.dwVolumeSerialNumber, id0 = ((ulong)bh.nFileIndexHigh << 32) | bh.nFileIndexLow, id1 = 0;
        if (GetFileIdInfo(h, 18, out var fid, (uint)sizeof(FILE_ID_INFO))) { vol = fid.VolumeSerialNumber; id0 = fid.Id0; id1 = fid.Id1; }
        return new FileMeta(bh.dwFileAttributes, bh.ftCreationTime.ToLong(), bh.ftLastAccessTime.ToLong(), bh.ftLastWriteTime.ToLong(),
                            change, ((long)bh.nFileSizeHigh << 32) | bh.nFileSizeLow, bh.nNumberOfLinks, vol, id0, id1);
    }

    public static FileMeta QueryMetaPath(string path, bool reparse)
    {
        using var h = Open(path, FILE_READ_ATTRIBUTES, OPEN_EXISTING,
                           FLAG_BACKUP_SEMANTICS | (reparse ? FLAG_OPEN_REPARSE_POINT : 0), $"No se pudo abrir {path}");
        return QueryMeta(h);
    }

    public static bool SetSparseFlag(SafeFileHandle h) =>
        DeviceIoControl(h, FSCTL_SET_SPARSE, null, 0, null, 0, out _, IntPtr.Zero);

    public static bool SetCompressionFlag(SafeFileHandle h)
    {
        ushort format = 1;   // COMPRESSION_FORMAT_DEFAULT
        return DeviceIoControl(h, FSCTL_SET_COMPRESSION, &format, 2, null, 0, out _, IntPtr.Zero);
    }

    /// <summary>Tamaño realmente ocupado en disco (sparse/comprimido).</summary>
    public static long AllocatedSize(string path)
    {
        uint low = GetCompressedFileSizeW(path, out uint high);
        if (low == 0xFFFFFFFF && Marshal.GetLastWin32Error() != 0) throw Error(Marshal.GetLastWin32Error(), $"GetCompressedFileSize {path}");
        return ((long)high << 32) | low;
    }

    public static string Combine(string root, string rel) => rel.Length == 0 ? root : root + "\\" + rel;
}
