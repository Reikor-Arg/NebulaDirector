// SPDX-License-Identifier: GPL-3.0-or-later
using System.Buffers;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using NebulaDirector.Core.Hashing;

namespace NebulaDirector.Core.Copy;

/// <summary>Copia de datos de un archivo o stream ADS con hash del Origen, escritura, flush y Verificación sin caché.</summary>
internal static unsafe class FileCopier
{
    public const int BufferSize = 4 * 1024 * 1024;

    private static readonly byte[] Zeros = new byte[BufferSize];

    /// <summary>Datos principales de un archivo común. Devuelve el hash (hex) verificado.</summary>
    public static string CopyData(string src, string dst, FileMeta m, bool replaceExisting, Action<long> onBytes,
                                  Action<long> onVerified, Action<string>? afterWrite, Action<string> warn, DestGuard guard, CancellationToken ct)
    {
        SafeFileHandle s = OpenSource(src);
        using (s)
        {
            // Reemplazar = borrar el nombre y crear de nuevo (truncar corrompería los otros enlaces duros del mismo archivo).
            if (replaceExisting) DeleteExisting(dst);
            return CopyStream(s, dst, m.Size, (m.Attributes & Win32.ATTR_SPARSE) != 0, (m.Attributes & Win32.ATTR_COMPRESSED) != 0,
                              onBytes, onVerified, afterWrite, warn, guard, ct, stream: null);
        }
    }

    /// <summary>Borra el nombre del Destino (si es un enlace, el enlace mismo). No existir no es un error.</summary>
    private static void DeleteExisting(string dst)
    {
        Win32.SetFileAttributesW(dst, Win32.ATTR_NORMAL);
        if (Win32.DeleteFileW(dst)) return;
        int err = Marshal.GetLastWin32Error();
        if (err is Win32.ERROR_FILE_NOT_FOUND or Win32.ERROR_PATH_NOT_FOUND) return;
        throw new DestWriteException(Win32.Error(err, $"No se pudo reemplazar {dst}").Message);
    }

    /// <summary>Un stream ADS (nombre sin los ':' ni '$DATA'): se copia y se verifica igual que un archivo.</summary>
    public static string CopyStreamAds(string src, string dst, string stream, Action<long> onBytes, Action<long> onVerified,
                                       Action<string>? afterWrite, Action<string> warn, DestGuard guard, CancellationToken ct)
    {
        SafeFileHandle s = OpenSource(src + ":" + stream);
        using (s)
        {
            long size;
            try { size = RandomAccess.GetLength(s); }
            catch (Exception e) { throw new SourceReadException($"No se pudo leer el tamaño del stream {stream}: {e.Message}", e); }
            try { return CopyStream(s, dst + ":" + stream, size, false, false, onBytes, onVerified, afterWrite, warn, guard, ct, stream); }
            catch (DestWriteException e) when (Win32.IsFsLimitation(e))
            {
                // Streams en una carpeta (ZFS) o en un Destino sin ADS: limitación del sistema de archivos, no se reintenta ni aborta.
                throw new FsLimitationException($"El Destino no acepta el stream {stream}: {e.Message}", e);
            }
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
                                     Action<long> onVerified, Action<string>? afterWrite, Action<string> warn, DestGuard guard, CancellationToken ct, string? stream)
    {
        var hasher = new XxHash128();
        SafeFileHandle d;
        try
        {
            // Archivo principal: CREATE_NEW (nunca se pisa ni se trunca algo ajeno); stream ADS: el archivo ya es nuestro.
            // FILE_FLAG_OPEN_REPARSE_POINT: si el nombre es un enlace no se lo sigue.
            d = Win32.Open(dst, Win32.GENERIC_READ | Win32.GENERIC_WRITE, stream is null ? Win32.CREATE_NEW : Win32.CREATE_ALWAYS,
                           Win32.FLAG_BACKUP_SEMANTICS | Win32.FLAG_OPEN_REPARSE_POINT, $"No se pudo crear el Destino {dst}");
        }
        catch (IOException e) when (stream is null && e.InnerException is System.ComponentModel.Win32Exception { NativeErrorCode: Win32.ERROR_FILE_EXISTS })
        { throw new DestExistsException(e.Message); }
        catch (IOException e) { throw new DestWriteException(e.Message, e); }

        using (d)
        {
            guard.Verify(d, dst);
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
        if (actual != expected)
            throw new DestWriteException($"Verificación distinta en {dst}: Origen {expected}, Destino {actual}");
        onVerified(size);   // solo lo ya comparado y bien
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

    /// <summary>
    /// Nombres de los streams ADS (sin el principal). Se listan sobre un handle abierto con FILE_FLAG_BACKUP_SEMANTICS
    /// (NtQueryInformationFile, FileStreamInformation), así respeta SeBackupPrivilege; FindFirstStreamW abre por ruta y no.
    /// </summary>
    public static List<string> ListStreams(string path)
    {
        var names = new List<string>();
        using var h = Win32.CreateFileW(path, Win32.FILE_READ_ATTRIBUTES, Win32.SHARE_ALL, IntPtr.Zero, Win32.OPEN_EXISTING,
                                        Win32.FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
        if (h.IsInvalid)
            throw new SourceReadException(Win32.Error(Marshal.GetLastWin32Error(), $"No se pudieron listar los streams de {path}").Message);
        var buf = new byte[16 * 1024];
        while (true)
        {
            int status;
            Win32.IO_STATUS_BLOCK io;
            fixed (byte* p = buf) status = Win32.NtQueryInformationFile(h, out io, p, (uint)buf.Length, 22);   // FileStreamInformation
            if (status == STATUS_BUFFER_OVERFLOW || status == STATUS_BUFFER_TOO_SMALL || status == STATUS_INFO_LENGTH_MISMATCH)
            {
                if (buf.Length >= 64 * 1024 * 1024) throw new SourceReadException($"Demasiados streams en {path}");
                buf = new byte[buf.Length * 4];
                continue;
            }
            if (status < 0)
            {
                int err = (int)Win32.RtlNtStatusToDosError(status);
                if (NoStreams(err)) return names;
                throw new SourceReadException(Win32.Error(err, $"No se pudieron listar los streams de {path}").Message);
            }
            ParseStreams(buf, (int)io.Information, names);
            return names;
        }
    }

    private const int STATUS_BUFFER_OVERFLOW = unchecked((int)0x80000005), STATUS_BUFFER_TOO_SMALL = unchecked((int)0xC0000023),
                      STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC0000004);

    /// <summary>Recorre la lista FILE_STREAM_INFORMATION y agrega los nombres de los streams con nombre (":nombre:$DATA").</summary>
    internal static void ParseStreams(byte[] buf, int length, List<string> names)
    {
        if (length < 24) return;
        int off = 0;
        while (true)
        {
            uint next = BitConverter.ToUInt32(buf, off);
            int nameLen = (int)BitConverter.ToUInt32(buf, off + 4);
            if (off + 24 + nameLen > length || nameLen < 0) throw new SourceReadException("El listado de streams está dañado");
            string n = System.Text.Encoding.Unicode.GetString(buf, off + 24, nameLen);
            if (n.EndsWith(":$DATA", StringComparison.Ordinal) && n.Length > 7 && n[0] == ':')
                names.Add(n[1..^6]);
            if (next == 0) break;
            off += (int)next;
            if (off + 24 > length) throw new SourceReadException("El listado de streams está dañado");
        }
    }

    /// <summary>Errores que significan "no hay streams": sin streams (EOF) y sistemas de archivos sin ADS (FAT).</summary>
    public static bool NoStreams(int err) => err is Win32.ERROR_HANDLE_EOF or Win32.ERROR_INVALID_PARAMETER or Win32.ERROR_NOT_SUPPORTED;

    // ---- EFS ----

    /// <summary>Copia cruda de un archivo cifrado. Devuelve el hash del volcado crudo, verificado releyendo el Destino.</summary>
    public static string CopyEncrypted(string src, string dst, string tempDir, Action<long> onBytes, Action<long> onVerified,
                                       Action<string>? afterWrite, DestGuard guard, CancellationToken ct)
    {
        string tmp = tempDir + "\\efs-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            string expected;
            try { expected = ExportRaw(src, tmp, onBytes, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { throw new SourceReadException($"No se pudo exportar el archivo cifrado {src}: {e.Message}", e); }

            try
            {
                // Lo que haya se borra antes (un nombre existente puede ser un enlace o compartir datos con otros enlaces duros).
                if (Win32.TryGetAttributes(dst).HasValue) DeleteExisting(dst);
                ImportRaw(dst, tmp);
                FlushEncrypted(dst, guard);
            }
            catch (OperationCanceledException) { throw; }
            catch (UnsafeDestinationException) { throw; }
            catch (Exception e) when (Win32.IsFsLimitation(e))
            {
                // El Destino no soporta EFS (ZFS, ReFS, FAT...): afecta solo a este archivo.
                try { if (Win32.TryGetAttributes(dst).HasValue) DeleteExisting(dst); } catch (IOException) { }
                throw new FsLimitationException($"El Destino no soporta archivos cifrados (EFS): {e.Message}", e);
            }
            catch (Exception e) { throw new DestWriteException($"No se pudo escribir el archivo cifrado {dst}: {e.Message}", e); }

            afterWrite?.Invoke(dst);
            string actual;
            try { actual = ExportRaw(dst, null, _ => { }, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { throw new DestWriteException($"No se pudo releer el archivo cifrado {dst}: {e.Message}", e); }
            if (actual != expected) throw new DestWriteException($"Verificación distinta en el archivo cifrado {dst}");
            onVerified(new FileInfo(tmp).Length);
            return expected;
        }
        finally { try { File.Delete(tmp); } catch (IOException) { } }
    }

    /// <summary>WriteEncryptedFileRaw no expone el handle: se reabre el archivo recién escrito para FlushFileBuffers y se comprueba que está dentro del Destino.</summary>
    private static void FlushEncrypted(string dst, DestGuard guard)
    {
        using var h = Win32.Open(dst, Win32.GENERIC_WRITE, Win32.OPEN_EXISTING,
                                 Win32.FLAG_BACKUP_SEMANTICS | Win32.FLAG_OPEN_REPARSE_POINT, $"No se pudo reabrir {dst} para el flush");
        guard.Verify(h, dst);
        if (!Win32.FlushFileBuffers(h))
            throw new DestWriteException(Win32.Error(Marshal.GetLastWin32Error(), $"FlushFileBuffers de {dst}").Message);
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
