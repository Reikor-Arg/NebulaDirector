// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace NebulaDirector.Core.Clone;

/// <summary>P/Invoke del motor de Clon (acceso crudo a discos y volúmenes).</summary>
internal static unsafe class CloneNative
{
    public const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
    public const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2;
    public const uint OPEN_EXISTING = 3;
    public const uint FILE_FLAG_NO_BUFFERING = 0x20000000, FILE_FLAG_WRITE_THROUGH = 0x80000000;

    public const uint IOCTL_DISK_GET_DRIVE_LAYOUT_EX = 0x00070050;
    public const uint IOCTL_DISK_SET_DRIVE_LAYOUT_EX = 0x0007C054;
    public const uint IOCTL_DISK_UPDATE_PROPERTIES = 0x00070140;
    public const uint FSCTL_GET_VOLUME_BITMAP = 0x0009006F;
    public const int ERROR_MORE_DATA = 234;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security,
                                                    uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool SetFilePointerEx(SafeFileHandle h, long distance, out long newPos, uint method);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool ReadFile(SafeFileHandle h, byte* buf, uint count, out uint read, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool WriteFile(SafeFileHandle h, byte* buf, uint count, out uint written, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool FlushFileBuffers(SafeFileHandle h);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte* inBuf, uint inSize,
                                              byte* outBuf, uint outSize, out uint returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool GetDiskFreeSpaceExW(string dir, out long freeToCaller, out long total, out long totalFree);

    public static SafeFileHandle Open(string path, bool write, bool noBuffering, bool writeThrough)
    {
        uint access = GENERIC_READ | (write ? GENERIC_WRITE : 0);
        uint flags = (noBuffering ? FILE_FLAG_NO_BUFFERING : 0) | (writeThrough ? FILE_FLAG_WRITE_THROUGH : 0);
        var h = CreateFileW(path, access, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, flags, IntPtr.Zero);
        if (h.IsInvalid) throw new IOException($"No pude abrir {path}: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
        return h;
    }
}

/// <summary>Buffer alineado (4096) para E/S sin caché.</summary>
internal sealed unsafe class AlignedBuffer : IDisposable
{
    public byte* Ptr { get; private set; }
    public int Size { get; }
    public AlignedBuffer(int size)
    {
        Size = size;
        Ptr = (byte*)NativeMemory.AlignedAlloc((nuint)size, 4096);
    }
    public Span<byte> Span(int length) => new(Ptr, length);
    public void Dispose()
    {
        if (Ptr != null) { NativeMemory.AlignedFree(Ptr); Ptr = null; }
    }
}

/// <summary>Dispositivo en crudo (\\.\PhysicalDriveN o volumen) con lectura/escritura posicionada.</summary>
internal sealed unsafe class RawDevice : IDisposable
{
    private readonly SafeFileHandle _h;
    public string Path { get; }
    private RawDevice(string path, SafeFileHandle h) { Path = path; _h = h; }

    public static RawDevice Open(string path, bool write = false, bool noBuffering = true, bool writeThrough = false) =>
        new(path, CloneNative.Open(path, write, noBuffering, writeThrough));

    public static string PhysicalPath(int disk) => $@"\\.\PhysicalDrive{disk}";

    private void Seek(long offset)
    {
        if (!CloneNative.SetFilePointerEx(_h, offset, out _, 0))
            throw new IOException($"Seek a {offset} falló en {Path}: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
    }

    /// <summary>Lee exactamente count bytes (múltiplo de sector). Lanza IOException si no llega.</summary>
    public void ReadExact(long offset, byte* buf, int count)
    {
        Seek(offset);
        int done = 0;
        while (done < count)
        {
            if (!CloneNative.ReadFile(_h, buf + done, (uint)(count - done), out var n, IntPtr.Zero))
                throw new IOException($"Lectura en {offset + done} falló en {Path}: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
            if (n == 0) throw new IOException($"Fin de dispositivo en {offset + done} ({Path}).");
            done += (int)n;
        }
    }

    public void WriteExact(long offset, byte* buf, int count)
    {
        Seek(offset);
        int done = 0;
        while (done < count)
        {
            if (!CloneNative.WriteFile(_h, buf + done, (uint)(count - done), out var n, IntPtr.Zero))
                throw new IOException($"Escritura en {offset + done} falló en {Path}: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
            if (n == 0) throw new IOException($"Escritura de 0 bytes en {offset + done} ({Path}).");
            done += (int)n;
        }
    }

    public void Flush()
    {
        if (!CloneNative.FlushFileBuffers(_h))
            throw new IOException($"FlushFileBuffers falló en {Path}: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
    }

    /// <summary>DeviceIoControl; devuelve el código de error Win32 (0 = bien) y los bytes devueltos.</summary>
    public int Ioctl(uint code, byte[]? input, byte[]? output, out int returned)
    {
        fixed (byte* pi = input) fixed (byte* po = output)
        {
            bool ok = CloneNative.DeviceIoControl(_h, code, input is { Length: > 0 } ? pi : null, (uint)(input?.Length ?? 0),
                                                  output is { Length: > 0 } ? po : null, (uint)(output?.Length ?? 0), out var r, IntPtr.Zero);
            returned = (int)r;
            return ok ? 0 : Marshal.GetLastWin32Error();
        }
    }

    public void Dispose() => _h.Dispose();
}
