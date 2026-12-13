// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using NebulaDirector.Core.Clone;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.Core.Surface;

/// <summary>Lee un tramo del disco. Solo lectura. Lanza IOException si el tramo no se puede leer.</summary>
public interface IBlockReader : IDisposable
{
    /// <summary>Lee <paramref name="length"/> bytes desde <paramref name="offset"/> (múltiplos del sector) y devuelve lo que tardó.</summary>
    TimeSpan Read(long offset, int length);
}

/// <summary>Detalle de la prueba que no cabe en <see cref="SurfaceResult"/>: tiempos por bloque y sectores ilegibles.</summary>
public sealed record SurfaceDetail(IReadOnlyList<double> BlockMs, IReadOnlyList<long> BadSectorOffsets,
                                   bool BadSectorListTruncated, double MaxMs, double AverageMs, TimeSpan Elapsed);

public sealed record SurfaceOptions(int BlockSize = 1024 * 1024, double SlowMs = 250, int MaxBadSectors = 10_000);

/// <summary>Lee todo \.\PhysicalDriveN sin caché (NO_BUFFERING). Nunca escribe: abre con GENERIC_READ y no tiene ninguna ruta de escritura.</summary>
public sealed class SurfaceTest : ISurfaceTest
{
    private readonly Func<DiskInfo, IBlockReader> _open;
    private readonly SurfaceOptions _opt;

    public SurfaceTest() : this(null, null) { }

    public SurfaceTest(Func<DiskInfo, IBlockReader>? openReader, SurfaceOptions? options)
    {
        _opt = options ?? new SurfaceOptions();
        _open = openReader ?? (d => new PhysicalBlockReader(d.Number, Math.Max(_opt.BlockSize, d.LogicalSectorSize)));
    }

    public async Task<SurfaceResult> RunAsync(DiskInfo disk, IProgressSink progress, CancellationToken ct) =>
        (await RunDetailedAsync(disk, progress, ct).ConfigureAwait(false)).Result;

    public Task<(SurfaceResult Result, SurfaceDetail Detail)> RunDetailedAsync(DiskInfo disk, IProgressSink progress, CancellationToken ct) =>
        Task.Run(() => Run(disk, progress, ct), CancellationToken.None);

    private (SurfaceResult, SurfaceDetail) Run(DiskInfo disk, IProgressSink progress, CancellationToken ct)
    {
        int sector = Math.Max(512, disk.LogicalSectorSize);
        int bs = Math.Max(sector, _opt.BlockSize / sector * sector);
        long size = disk.SizeBytes / sector * sector;
        if (size <= 0) throw new InvalidOperationException($"El disco {disk.Number} no informa su tamaño.");
        long count = (size + bs - 1) / bs;
        var states = new SurfaceBlockState[count];
        var ms = new double[count];
        var bad = new List<long>();
        bool truncated = false;
        long badBlocks = 0, slowBlocks = 0, done = 0;
        bool completed = true;
        var total = Stopwatch.StartNew();
        long lastOkOff = -1; int lastOkLen = 0;

        using var reader = _open(disk);
        for (long i = 0; i < count; i++)
        {
            if (ct.IsCancellationRequested) { completed = false; break; }
            long off = i * bs;
            int len = (int)Math.Min(bs, size - off);
            try
            {
                var t = reader.Read(off, len);
                ms[i] = t.TotalMilliseconds;
                if (t.TotalMilliseconds > _opt.SlowMs) { states[i] = SurfaceBlockState.Slow; slowBlocks++; }
                else states[i] = SurfaceBlockState.Ok;
                lastOkOff = off; lastOkLen = len;
            }
            catch (IOException e)
            {
                // Si el último tramo que se leyó bien ahora tampoco se lee, no es un sector malo: el dispositivo desapareció (USB sacado).
                // Lo que falta no se cuenta como sectores ilegibles: queda Pendiente y la prueba termina Incompleta.
                if (lastOkOff >= 0 && !Responds(reader, lastOkOff, lastOkLen))
                {
                    progress.Log(Contracts.LogLevel.Error,
                        $"El disco {disk.Number} dejó de responder en el byte {off} (¿se desconectó?): la prueba queda incompleta; el resto no se cuenta como sectores malos. {e.Message}");
                    completed = false;
                    break;
                }
                states[i] = SurfaceBlockState.Error; badBlocks++;
                int antes = bad.Count;
                Bisect(reader, off, len, sector, bad, ref truncated, ct);
                progress.Log(Contracts.LogLevel.Warning,
                    $"Bloque ilegible en el byte {off} ({bad.Count - antes} sector(es) localizados): {e.Message}");
            }
            done += len;
            var secs = Math.Max(total.Elapsed.TotalSeconds, 0.001);
            progress.Report(new ProgressInfo("Prueba de superficie", $"Disco {disk.Number}, byte {off}", done, size, i + 1, count, done / secs));
        }
        total.Stop();

        var read = ms.Where((_, k) => states[k] is SurfaceBlockState.Ok or SurfaceBlockState.Slow).ToList();
        var detail = new SurfaceDetail(ms, bad, truncated, read.Count == 0 ? 0 : read.Max(), read.Count == 0 ? 0 : read.Average(), total.Elapsed);
        return (new SurfaceResult(new SurfaceMap(bs, states), badBlocks, slowBlocks, completed), detail);
    }

    private static bool Responds(IBlockReader r, long off, int len)
    {
        try { r.Read(off, len); return true; }
        catch (IOException) { return false; }
    }

    /// <summary>Parte el tramo ilegible en mitades alineadas hasta llegar al sector. Un tramo que ya no falla (error intermitente) no se anota.</summary>
    private void Bisect(IBlockReader r, long off, int len, int sector, List<long> bad, ref bool truncated, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return;
        if (bad.Count >= _opt.MaxBadSectors) { truncated = true; return; }
        if (len <= sector) { bad.Add(off); return; }
        int half = len / sector / 2 * sector;
        if (half == 0) half = sector;
        foreach (var (o, l) in new[] { (off, half), (off + half, len - half) })
        {
            if (l <= 0) continue;
            try { r.Read(o, l); }
            catch (IOException) { Bisect(r, o, l, sector, bad, ref truncated, ct); }
        }
    }
}

/// <summary>Lector real: \.\PhysicalDriveN abierto solo para lectura y sin caché, con buffer alineado.</summary>
internal sealed unsafe class PhysicalBlockReader : IBlockReader
{
    private readonly RawDevice _dev;
    private readonly AlignedBuffer _buf;

    public PhysicalBlockReader(int disk, int maxBlock)
    {
        _dev = RawDevice.Open(RawDevice.PhysicalPath(disk), write: false, noBuffering: true);
        _buf = new AlignedBuffer(maxBlock);
    }

    public TimeSpan Read(long offset, int length)
    {
        if (length > _buf.Size) throw new ArgumentOutOfRangeException(nameof(length));
        var sw = Stopwatch.StartNew();
        _dev.ReadExact(offset, _buf.Ptr, length);
        return sw.Elapsed;
    }

    public void Dispose() { _buf.Dispose(); _dev.Dispose(); }
}
