// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Concurrent;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using NebulaDirector.Core.Copy;
using NebulaDirector.Core.Native;

namespace NebulaDirector.Core.Hashing;

/// <summary>XxHash128 de bytes, archivos y streams ADS; la lectura de archivos es sin caché (Verificación).</summary>
public static unsafe class FileHasher
{
    public const int DefaultBufferSize = 4 * 1024 * 1024;
    private const int FallbackSector = 4096;
    private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;

    private static readonly ConcurrentDictionary<string, int> SectorCache = new(StringComparer.OrdinalIgnoreCase);

    public static XxHash128 CreateHasher() => new();

    public static string ToHex(ReadOnlySpan<byte> hash) => Convert.ToHexString(hash).ToLowerInvariant();

    public static string HashBytes(ReadOnlySpan<byte> data)
    {
        var h = CreateHasher();
        h.Append(data);
        return ToHex(h.GetCurrentHash());
    }

    /// <summary>
    /// Hash (hex) de un archivo o de un stream ADS, leído sin caché. <paramref name="path"/> puede ser "ruta" o "ruta:stream",
    /// o se pasa el stream aparte.
    /// </summary>
    public static string HashFile(string path, string? stream = null, CancellationToken ct = default) =>
        HashFileUnbuffered(path, stream, ct).Hash;

    public static (string Hash, long Length) HashFileUnbuffered(string path, string? stream = null, CancellationToken ct = default)
    {
        if (stream is null) (path, stream) = SplitStream(path);
        string basePath = LongPath.ToExtended(path);
        string full = stream is null ? basePath : basePath + ":" + stream;
        int sector = GetSectorSize(basePath);

        using var h = Win32.Open(full, Win32.GENERIC_READ, Win32.OPEN_EXISTING,
            Win32.FLAG_NO_BUFFERING | Win32.FLAG_SEQUENTIAL_SCAN | Win32.FLAG_BACKUP_SEMANTICS, $"No se pudo abrir {path}");
        long length = RandomAccess.GetLength(h);

        long rounded = RoundUp(Math.Max(length, 1), sector);
        int bufLen = (int)Math.Min(rounded, DefaultBufferSize / sector * sector);
        using var buf = new AlignedBuffer(bufLen, Math.Max(sector, 512));
        var hasher = CreateHasher();
        long pos = 0;
        while (pos < length)
        {
            ct.ThrowIfCancellationRequested();
            int want = (int)Math.Min(bufLen, RoundUp(length - pos, sector));
            int n = RandomAccess.Read(h, buf.Span[..want], pos);
            if (n <= 0) throw new IOException($"Lectura incompleta de {path}: se esperaban {length} bytes y hay {pos}.");
            int use = (int)Math.Min(n, length - pos);   // el último tramo se lee redondeado y se recorta
            hasher.Append(buf.Span[..use]);
            pos += use;
            if (n < want && pos < length) throw new IOException($"Lectura corta de {path} en {pos}.");
        }
        return (ToHex(hasher.GetCurrentHash()), length);
    }

    private static long RoundUp(long v, int multiple) => (v + multiple - 1) / multiple * multiple;

    private static (string, string?) SplitStream(string path)
    {
        int start = path.StartsWith(@"\\?\", StringComparison.Ordinal) ? 4 : 0;
        int i = path.IndexOf(':', start + 2 <= path.Length ? start + 2 : path.Length);
        // Para "D:\x" el primer ':' está en la posición 1; un segundo ':' marca el stream.
        if (i > 0 && i > start + 1) return (path[..i], path[(i + 1)..]);
        return (path, null);
    }

    /// <summary>Tamaño de sector (físico, o lógico como mínimo) del volumen que contiene la ruta. 4096 si no se puede saber.</summary>
    public static int GetSectorSize(string path)
    {
        try
        {
            var vol = new StringBuilder(1024);
            if (!Win32.GetVolumePathNameW(path, vol, (uint)vol.Capacity)) return FallbackSector;
            string root = vol.ToString();
            return SectorCache.GetOrAdd(root, QuerySector);
        }
        catch { return FallbackSector; }
    }

    private static int QuerySector(string root)
    {
        int logical = 0, physical = 0;
        var name = new StringBuilder(64);
        string volumeDevice = Win32.GetVolumeNameForVolumeMountPointW(root.EndsWith('\\') ? root : root + "\\", name, (uint)name.Capacity)
            ? name.ToString().TrimEnd('\\') : @"\\.\" + root.TrimEnd('\\');
        try
        {
            using var h = Win32.CreateFileW(volumeDevice, 0, Win32.SHARE_ALL, IntPtr.Zero, Win32.OPEN_EXISTING, 0, IntPtr.Zero);
            if (!h.IsInvalid)
            {
                byte* query = stackalloc byte[12];   // STORAGE_PROPERTY_QUERY: PropertyId=6 (StorageAccessAlignmentProperty), QueryType=0
                new Span<byte>(query, 12).Clear();
                *(int*)query = 6;
                byte* outBuf = stackalloc byte[64];
                if (Win32.DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, query, 12, outBuf, 64, out uint ret, IntPtr.Zero) && ret >= 28)
                {
                    // STORAGE_ACCESS_ALIGNMENT_DESCRIPTOR: Version, Size, BytesPerCacheLine, BytesOffsetForCacheAlignment,
                    // BytesPerLogicalSector, BytesPerPhysicalSector, BytesOffsetForSectorAlignment
                    logical = *(int*)(outBuf + 16);
                    physical = *(int*)(outBuf + 20);
                }
            }
        }
        catch { /* respaldo abajo */ }

        if (logical <= 0 && physical <= 0
            && Win32.GetDiskFreeSpaceW(root, out _, out uint bps, out _, out _) && bps > 0)
            logical = (int)bps;

        int s = Math.Max(Math.Max(logical, physical), 0);
        if (s < 512 || (s & (s - 1)) != 0) return FallbackSector;
        return s;
    }
}
