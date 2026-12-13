// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Surface;
using NebulaDirector.Tests.Clone;

namespace NebulaDirector.Tests.Surface;

internal sealed class FakeReader : IBlockReader
{
    private readonly HashSet<long> _badSectors;
    private readonly Func<long, double> _ms;
    public int Reads;
    public FakeReader(IEnumerable<long> badSectorOffsets, Func<long, double>? ms = null)
    { _badSectors = badSectorOffsets.ToHashSet(); _ms = ms ?? (_ => 5); }

    public TimeSpan Read(long offset, int length)
    {
        Reads++;
        for (long o = offset; o < offset + length; o += 512)
            if (_badSectors.Contains(o)) throw new IOException("sector malo en " + o);
        return TimeSpan.FromMilliseconds(_ms(offset));
    }
    public void Dispose() { }
}

internal sealed class SinkNulo : IProgressSink
{
    public int Reports; public List<string> Logs = new();
    public void Report(ProgressInfo p) => Reports++;
    public void Log(NebulaDirector.Core.Contracts.LogLevel level, string message) => Logs.Add(message);
}

public class SurfaceTestTests
{
    private const int MiB = 1024 * 1024;
    private static DiskInfo Disco(long mib) => CloneFakes.Disk(5, mib * MiB, PartitionStyleKind.Gpt, Array.Empty<PartitionInfo>());

    [Fact]
    public async Task DiscoSanoQuedaTodoOk()
    {
        var f = new FakeReader(Array.Empty<long>());
        var sink = new SinkNulo();
        var (r, d) = await new SurfaceTest(_ => f, null).RunDetailedAsync(Disco(10), sink, CancellationToken.None);
        Assert.True(r.Completed);
        Assert.Equal(10, r.Map.Blocks.Count);
        Assert.All(r.Map.Blocks, b => Assert.Equal(SurfaceBlockState.Ok, b));
        Assert.Equal(0, r.BadBlocks);
        Assert.Equal(10, f.Reads);
        Assert.Equal(10, sink.Reports);
        Assert.Equal(5, d.AverageMs);
    }

    [Fact]
    public async Task SectorMaloSeLocalizaPorBiseccion()
    {
        long bad = 3 * MiB + 512 * 777;
        var f = new FakeReader(new[] { bad });
        var (r, d) = await new SurfaceTest(_ => f, null).RunDetailedAsync(Disco(8), new SinkNulo(), CancellationToken.None);
        Assert.Equal(1, r.BadBlocks);
        Assert.Equal(SurfaceBlockState.Error, r.Map.Blocks[3]);
        Assert.Equal(7, r.Map.Blocks.Count(b => b == SurfaceBlockState.Ok));
        Assert.Equal(new[] { bad }, d.BadSectorOffsets);
        Assert.True(f.Reads < 8 + 2 * 12 + 2);   // bisección, no sector por sector
    }

    [Fact]
    public async Task VariosSectoresMalosEnElMismoBloque()
    {
        long a = 2 * MiB, b = 2 * MiB + 512 * 2047;
        var (r, d) = await new SurfaceTest(_ => new FakeReader(new[] { a, b }), null).RunDetailedAsync(Disco(4), new SinkNulo(), CancellationToken.None);
        Assert.Equal(1, r.BadBlocks);
        Assert.Equal(new[] { a, b }, d.BadSectorOffsets);
    }

    [Fact]
    public async Task BloquesLentosSeMarcanYSeCuentan()
    {
        var opt = new SurfaceOptions(SlowMs: 100);
        var (r, d) = await new SurfaceTest(_ => new FakeReader(Array.Empty<long>(), o => o == 2L * MiB ? 900 : 5), opt)
            .RunDetailedAsync(Disco(5), new SinkNulo(), CancellationToken.None);
        Assert.Equal(1, r.SlowBlocks);
        Assert.Equal(SurfaceBlockState.Slow, r.Map.Blocks[2]);
        Assert.Equal(900, d.MaxMs);
        Assert.Equal(900, d.BlockMs[2]);
    }

    [Fact]
    public async Task UltimoBloqueParcialSeLee()
    {
        var f = new FakeReader(Array.Empty<long>());
        var disk = CloneFakes.Disk(1, 2 * MiB + 4096, PartitionStyleKind.Mbr, Array.Empty<PartitionInfo>());
        var r = await new SurfaceTest(_ => f, null).RunAsync(disk, new SinkNulo(), CancellationToken.None);
        Assert.Equal(3, r.Map.Blocks.Count);
        Assert.Equal(SurfaceBlockState.Ok, r.Map.Blocks[2]);
    }

    [Fact]
    public async Task CancelarDejaBloquesPendientesYNoCompleta()
    {
        using var cts = new CancellationTokenSource();
        var sink = new CancelaAlTercero(cts);
        var r = await new SurfaceTest(_ => new FakeReader(Array.Empty<long>()), null).RunAsync(Disco(10), sink, cts.Token);
        Assert.False(r.Completed);
        Assert.Equal(3, r.Map.Blocks.Count(b => b == SurfaceBlockState.Ok));
        Assert.Equal(7, r.Map.Blocks.Count(b => b == SurfaceBlockState.Pending));
    }

    private sealed class CancelaAlTercero : IProgressSink
    {
        private readonly CancellationTokenSource _c; private int _n;
        public CancelaAlTercero(CancellationTokenSource c) => _c = c;
        public void Report(ProgressInfo p) { if (++_n == 3) _c.Cancel(); }
        public void Log(NebulaDirector.Core.Contracts.LogLevel l, string m) { }
    }

    [Fact]
    public async Task ElTopeDeSectoresMalosCortaLaBiseccion()
    {
        var malos = Enumerable.Range(0, 100).Select(i => 512L * i);
        var (r, d) = await new SurfaceTest(_ => new FakeReader(malos), new SurfaceOptions(MaxBadSectors: 10)).RunDetailedAsync(Disco(1), new SinkNulo(), CancellationToken.None);
        Assert.Equal(1, r.BadBlocks);
        Assert.True(d.BadSectorListTruncated);
        Assert.Equal(10, d.BadSectorOffsets.Count);
    }

    [Fact]
    public async Task InformeListaMalosYLentos()
    {
        long bad = MiB + 512;
        var (r, d) = await new SurfaceTest(_ => new FakeReader(new[] { bad }, o => o == 0 ? 900 : 5), new SurfaceOptions(SlowMs: 100))
            .RunDetailedAsync(Disco(3), new SinkNulo(), CancellationToken.None);
        var rep = SurfaceReports.FromSurface(Disco(3), r, d, DateTime.UtcNow);
        Assert.Equal("Prueba de superficie", rep.Operation);
        Assert.Contains(rep.Entries, e => e.Status == ReportStatus.Failed && e.Reason!.Contains(bad.ToString()));
        Assert.Contains(rep.Entries, e => e.Status == ReportStatus.Skipped && e.Reason!.StartsWith("Lento"));
        var html = NebulaDirector.Core.Reporting.HtmlReportWriter.Render(rep);
        Assert.Contains("Informe de Prueba de superficie", html);
    }
}
