using System.Buffers;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using TrueCopyClone.Core.Hashing;

namespace TrueCopyClone.Core.Copy;

/// <summary>Copia de datos de un archivo o stream ADS con hash del Origen, escritura, flush y Verificación sin caché.</summary>
internal static unsafe class FileCopier
{
    public const int BufferSize = 4 * 1024 * 1024;

    private static readonly byte[] Zeros = new byte[BufferSize];

    /// <summary>Datos principales de un archivo común. Devuelve el hash (hex) verificado.</summary>
    public static string CopyData(string src, string dst, FileMeta m, bool replaceExisting, Action<long> onBytes,
                                  Action<long> onVerified, Action<string>? afterWrite, Action<string> warn, CancellationToken ct)
    {
        SafeFileHandle s = OpenSource(src);
        using (s)
        {
            if (replaceExisting) Win32.SetFileAttributesW(dst, Win32.ATTR_NORMAL);
            return CopyStream(s, dst, m.Size, (m.Attributes & Win32.ATTR_SPARSE) != 0, (m.Attributes & Win32.ATTR_COMPRESSED) != 0,
                              onBytes, onVerified, afterWrite, warn, ct, stream: null);
        }
    }

    /// <summary>Un stream ADS (nombre sin los ':' ni '$DATA'): se copia y se verifica igual que un archivo.</summary>
    public static string CopyStreamAds(string src, string dst, string stream, Action<long> onBytes, Action<long> onVerified,
                                       Action<string>? afterWrite, Action<string> warn, CancellationToken ct)
    {
        SafeFileHandle s = OpenSource(src + ":" + stream);
        using (s)
        {
            long size;
            try { size = RandomAccess.GetLength(s); }
            catch (Exception e) { throw new SourceReadException($"No se pudo leer el tamaño del stream {stream}: {e.Message}", e); }
            return CopyStream(s, dst + ":" + stream, size, false, false, onBytes, onVerified, afterWrite, warn, ct, stream);
        }
    }

    private static SafeFileHandle OpenSource(string path)
    {
        try
        {
            return Win32.Open(path, Win32.GENERIC_READ, Win32.OPEN_EXISTING,
                              Win32.FLAG_SEQUENTIAL_SCAN | Win32.FLAG_BACKUP_SEMANTICS, $"No se pudo abrir el Origen {path}");
        }
        catch (IOException e) { throw new SourceReadException(e.Message, e); }
    }

    private static string CopyStream(SafeFileHandle s, string dst, long size, bool sparse, bool compressed, Action<long> onBytes,
                                     Action<long> onVerified, Action<string>? afterWrite, Action<string> warn, CancellationToken ct, string? stream)
    {
        var hasher = new XxHash128();
        SafeFileHandle d;
        try
        {
            d = Win32.Open(dst, Win32.GENERIC_READ | Win32.GENERIC_WRITE, Win32.CREATE_ALWAYS, Win32.FLAG_BACKUP_SEMANTICS,
                           $"No se pudo crear el Destino {dst}");
        }
        catch (IOException e) { throw new DestWriteException(e.Message, e); }

        using (d)
        {
            if (stream is null && compressed) TryIoctlU16(d, Win32.FSCTL_SET_COMPRESSION, 1, "compresión NTFS", dst, warn);
            if (stream is null && sparse) TryIoctl(d, Win32.FSCTL_SET_SPARSE, "archivo disperso (sparse)", dst, warn);

            byte[] buf = ArrayPool<byte>.Shared.Rent((int)Math.Clamp(size, 4096, BufferSize));
            try
            {
                if (sparse) CopySparse(s, d, size, buf, hasher, onBytes, ct);
                else CopyRange(s, d, 0, size, buf, hasher, onBytes, ct, writeZerosHole: false);

                if (sparse || stream is null && RandomAccess.GetLength(d) != size) SetLength(d, size);
            }
            finally { ArrayPool<byte>.Shared.Return(buf); }

            if (!Win32.FlushFileBuffers(d))
                throw new DestWriteException(Win32.Error(Marshal.GetLastWin32Error(), $"FlushFileBuffers de {dst}").Message);
        }

        afterWrite?.Invoke(dst);
        string expected = FileHasher.ToHex(hasher.GetCurrentHash());
        string actual;
        try { actual = FileHasher.HashFile(dst, null, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) { throw new DestWriteException($"No se pudo releer el Destino para la Verificación: {e.Message}", e); }
        onVerified(size);
        if (actual != expected)
            throw new DestWriteException($"Verificación distinta en {dst}: Origen {expected}, Destino {actual}");
        return expected;
    }

    private static void SetLength(SafeFileHandle d, long size)
    {
        try { RandomAccess.SetLength(d, size); }
        catch (Exception e) { throw new DestWriteException($"No se pudo fijar el tamaño del Destino: {e.Message}", e); }
    }

    private static void CopyRange(SafeFileHandle s, SafeFileHandle d, long start, long end, byte[] buf, XxHash128 hasher,
                                  Action<long> onBytes, CancellationToken ct, bool writeZerosHole)
    {
        long pos = start;
        while (pos < end)
        {
            ct.ThrowIfCancellationRequested();
            int want = (int)Math.Min(buf.Length, end - pos);
            int n;
            try { n = RandomAccess.Read(s, buf.AsSpan(0, want), pos); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { throw new SourceReadException($"Error de lectura del Origen en el byte {pos}: {e.Message}", e); }
            if (n <= 0) throw new SourceReadException($"El Origen terminó antes de lo esperado (byte {pos} de {end}).");
            hasher.Append(buf.AsSpan(0, n));
            try { RandomAccess.Write(d, buf.AsSpan(0, n), pos); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { throw new DestWriteException($"Error de escritura en el Destino en el byte {pos}: {e.Message}", e); }
            pos += n;
            onBytes(n);
        }
    }

    private static void CopySparse(SafeFileHandle s, SafeFileHandle d, long size, byte[] buf, XxHash128 hasher,
                                   Action<long> onBytes, CancellationToken ct)
    {
        long pos = 0;
        foreach (var (off, len) in QueryRanges(s, size))
        {
            long start = Math.Min(off, size), end = Math.Min(off + len, size);
            AppendZeros(hasher, start - pos);       // el hueco cuenta en el hash como ceros
            CopyRange(s, d, start, end, buf, hasher, onBytes, ct, false);
            pos = end;
        }
        AppendZeros(hasher, size - pos);
    }

    private static void AppendZeros(XxHash128 hasher, long count)
    {
        while (count > 0)
        {
            int n = (int)Math.Min(count, Zeros.Length);
            hasher.Append(Zeros.AsSpan(0, n));
            count -= n;
        }
    }

    private static List<(long Offset, long Length)> QueryRanges(SafeFileHandle s, long size)
    {
        var result = new List<(long, long)>();
        long from = 0;
        var buffer = new Win32.FILE_ALLOCATED_RANGE_BUFFER[1024];
        while (from < size)
        {
            var input = new Win32.FILE_ALLOCATED_RANGE_BUFFER { Offset = from, Length = size - from };
            uint ret;
            bool ok;
            fixed (Win32.FILE_ALLOCATED_RANGE_BUFFER* o = buffer)
                ok = Win32.DeviceIoControl(s, Win32.FSCTL_QUERY_ALLOCATED_RANGES, &input, (uint)sizeof(Win32.FILE_ALLOCATED_RANGE_BUFFER),
                                           o, (uint)(buffer.Length * sizeof(Win32.FILE_ALLOCATED_RANGE_BUFFER)), out ret, IntPtr.Zero);
            int err = Marshal.GetLastWin32Error();
            if (!ok && err != Win32.ERROR_MORE_DATA)
                throw new SourceReadException(Win32.Error(err, "FSCTL_QUERY_ALLOCATED_RANGES").Message);
            int count = (int)(ret / (uint)sizeof(Win32.FILE_ALLOCATED_RANGE_BUFFER));
            if (count == 0) break;
            for (int i = 0; i < count; i++) result.Add((buffer[i].Offset, buffer[i].Length));
            from = buffer[count - 1].Offset + buffer[count - 1].Length;
            if (ok) break;
        }
        return result;
    }

    private static void TryIoctl(SafeFileHandle d, uint code, string what, string dst, Action<string> warn)
    {
        if (!Win32.DeviceIoControl(d, code, null, 0, null, 0, out _, IntPtr.Zero))
            warn($"No se pudo activar {what} en {dst}: {Win32.Error(Marshal.GetLastWin32Error(), "DeviceIoControl").Message}");
    }

    private static void TryIoctlU16(SafeFileHandle d, uint code, ushort value, string what, string dst, Action<string> warn)
    {
        if (!Win32.DeviceIoControl(d, code, &value, 2, null, 0, out _, IntPtr.Zero))
            warn($"No se pudo activar {what} en {dst}: {Win32.Error(Marshal.GetLastWin32Error(), "DeviceIoControl").Message}");
    }

    /// <summary>Nombres de los streams ADS (sin el principal), por FindFirstStreamW.</summary>
    public static List<string> ListStreams(string path)
    {
        var names = new List<string>();
        IntPtr h = Win32.FindFirstStreamW(path, 0, out var data, 0);
        if (h == new IntPtr(-1)) return names;   // sin streams o no soportado (FAT): no hay nada que copiar
        try
        {
            do
            {
                // ":nombre:$DATA"; el principal es "::$DATA"
                string n = data.cStreamName;
                if (n.EndsWith(":$DATA", StringComparison.Ordinal) && n.Length > 7 && n[0] == ':')
                    names.Add(n[1..^6]);
            } while (Win32.FindNextStreamW(h, out data));
        }
        finally { Win32.FindClose(h); }
        return names;
    }

    // ---- EFS ----

    /// <summary>Copia cruda de un archivo cifrado. Devuelve el hash del volcado crudo, verificado releyendo el Destino.</summary>
    public static string CopyEncrypted(string src, string dst, string tempDir, Action<long> onBytes, Action<long> onVerified,
                                       Action<string>? afterWrite, CancellationToken ct)
    {
        string tmp = tempDir + "\\efs-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            string expected;
            try { expected = ExportRaw(src, tmp, onBytes, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { throw new SourceReadException($"No se pudo exportar el archivo cifrado {src}: {e.Message}", e); }

            try { ImportRaw(dst, tmp); }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { throw new DestWriteException($"No se pudo escribir el archivo cifrado {dst}: {e.Message}", e); }

            afterWrite?.Invoke(dst);
            string actual;
            try { actual = ExportRaw(dst, null, _ => { }, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { throw new DestWriteException($"No se pudo releer el archivo cifrado {dst}: {e.Message}", e); }
            onVerified(new FileInfo(tmp).Length);
            if (actual != expected) throw new DestWriteException($"Verificación distinta en el archivo cifrado {dst}");
            return expected;
        }
        finally { try { File.Delete(tmp); } catch (IOException) { } }
    }

    private static string ExportRaw(string path, string? tmpPath, Action<long> onBytes, CancellationToken ct)
    {
        uint err = Win32.OpenEncryptedFileRawW(path, 0, out IntPtr ctx);
        if (err != 0) throw Win32.Error((int)err, "OpenEncryptedFileRaw");
        var hasher = new XxHash128();
        FileStream? fs = tmpPath is null ? null : new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None);
        Exception? failure = null;
        try
        {
            var cb = new Win32.ExportCallback((data, _, length) =>
            {
                try
                {
                    ct.ThrowIfCancellationRequested();
                    var span = new ReadOnlySpan<byte>((void*)data, (int)length);
                    hasher.Append(span);
                    fs?.Write(span);
                    onBytes(length);
                    return 0;
                }
                catch (Exception e) { failure = e; return 29; }   // ERROR_WRITE_FAULT
            });
            err = Win32.ReadEncryptedFileRaw(cb, IntPtr.Zero, ctx);
            GC.KeepAlive(cb);
            if (failure is not null) throw failure;
            if (err != 0) throw Win32.Error((int)err, "ReadEncryptedFileRaw");
            return FileHasher.ToHex(hasher.GetCurrentHash());
        }
        finally { Win32.CloseEncryptedFileRaw(ctx); fs?.Dispose(); }
    }

    private static void ImportRaw(string dst, string tmpPath)
    {
        uint err = Win32.OpenEncryptedFileRawW(dst, 1 | 4, out IntPtr ctx);   // CREATE_FOR_IMPORT | OVERWRITE_HIDDEN
        if (err != 0) throw Win32.Error((int)err, "OpenEncryptedFileRaw");
        using var fs = new FileStream(tmpPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        Exception? failure = null;
        try
        {
            var cb = new Win32.ImportCallback((IntPtr data, IntPtr _, ref uint length) =>
            {
                try
                {
                    int n = fs.Read(new Span<byte>((void*)data, (int)length));
                    length = (uint)n;
                    return 0;
                }
                catch (Exception e) { failure = e; return 29; }
            });
            err = Win32.WriteEncryptedFileRaw(cb, IntPtr.Zero, ctx);
            GC.KeepAlive(cb);
            if (failure is not null) throw failure;
            if (err != 0) throw Win32.Error((int)err, "WriteEncryptedFileRaw");
        }
        finally { Win32.CloseEncryptedFileRaw(ctx); }
    }
}
