// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using NebulaDirector.Core;
using NebulaDirector.Core.Clone;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Health;
using NebulaDirector.Core.Native;
using NebulaDirector.Core.Raid;
using NebulaDirector.Core.Surface;
using NebulaDirector.Tests.Clone;
using NebulaDirector.Tests.DiskOps;
using NebulaDirector.Tests.Surface;
using static NebulaDirector.Tests.Raid.RaidData;

namespace NebulaDirector.Tests.Revision;

[Collection("Textos")]
public class RevisionCoreTests
{
    private const long MiB = 1024 * 1024;

    // ---------------------------------------------------------------- ProcessRunner

    [Fact]
    public void LaSalidaDeUnProgramaDeWindowsNoTrae_U_FFFD()
    {
        var chk = Path.Combine(Environment.SystemDirectory, "chkdsk.exe");
        var r = ProcessRunner.Default.Run(chk, "/?");
        Assert.DoesNotContain('\uFFFD', r.Output);
        Assert.NotNull(ProcessRunner.OutputEncodingFor(chk));
        Assert.Null(ProcessRunner.OutputEncodingFor(@"C:\Program Files\OpenZFS On Windows\zpool.exe"));
    }

    [Fact]
    public void CmdConAcentosVuelveBien()
    {
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var r = ProcessRunner.Default.Run(cmd, "/c echo ñandú");   // lo escribe cmd en la OEM de la consola
        Assert.Contains("ñandú", r.StdOut);
    }

    [Fact]
    public void CancelarMataElProceso()
    {
        var ping = Path.Combine(Environment.SystemDirectory, "ping.exe");
        using var cts = new CancellationTokenSource(400);
        var sw = Stopwatch.StartNew();
        Assert.ThrowsAny<OperationCanceledException>(() => ProcessRunner.Default.Run(ping, "-n 30 127.0.0.1", null, 60_000, cts.Token));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10));
    }

    // ---------------------------------------------------------------- chkdsk

    private const string EsPregunta = "Chkdsk no se puede ejecutar porque otro proceso está usando el volumen. ¿Desea programar la comprobación de este volumen la próxima vez que se reinicie el sistema? (S/N) ";
    private const string EnPregunta = "Cannot lock current drive.\r\nChkdsk cannot run because the volume is in use by another process. Would you like to schedule this volume to be checked the next time the system restarts? (Y/N) ";

    [Theory]
    [InlineData(EnPregunta, 0)]
    [InlineData(EsPregunta, 0)]
    public void LaPreguntaSolaNoEsProgramado(string salida, int codigo)
    {
        Assert.Equal(ChkdskOutcome.CouldNotRun, ChkdskOutput.Parse(salida, codigo).Outcome);
    }

    [Theory]
    [InlineData("Windows ha analizado el sistema de archivos y no encontró problemas.\r\n", 0)]
    [InlineData("Windows ha analizado el sistema de archivos y no ha encontrado ningún problema.\r\n", 0)]
    [InlineData("Windows has scanned the file system and found no problems.\r\n", 0)]
    public void SinProblemasEsLimpio(string salida, int codigo) =>
        Assert.Equal(ChkdskOutcome.Clean, ChkdskOutput.Parse(salida, codigo).Outcome);

    [Fact]
    public void ConProblemasEsErrores() =>
        Assert.Equal(ChkdskOutcome.ErrorsFound, ChkdskOutput.Parse("Windows ha analizado el sistema de archivos y ha encontrado problemas.\r\n", 0).Outcome);

    private sealed class SeqRunner : IProcessRunner
    {
        public readonly List<(string Args, string? Stdin)> Calls = new();
        public readonly Queue<ProcessResult> Results = new();
        public CancellationToken LastToken;
        public ProcessResult Run(string exe, string args, string? stdin = null, int timeoutMs = 600_000) => Run(exe, args, stdin, timeoutMs, CancellationToken.None);
        public ProcessResult Run(string exe, string args, string? stdin, int timeoutMs, CancellationToken ct)
        {
            LastToken = ct; Calls.Add((args, stdin)); ct.ThrowIfCancellationRequested();
            return Results.Count > 0 ? Results.Dequeue() : new ProcessResult(0, "", "");
        }
    }

    private static PartitionRef Part(string letter)
    {
        var p = new PartitionInfo(2, MiB, 100 * MiB, null, Guid.NewGuid(), 7, false, letter, "NTFS", null);
        var d = CloneFakes.Disk(0, 200 * MiB, PartitionStyleKind.Mbr, new[] { p });
        return new PartitionRef(d, 2, p.Offset, null);
    }

    private static VolumeCheck Chk(SeqRunner r) => new(r, @"C:\Windows\System32\chkdsk.exe", "C:");

    [Theory]
    [InlineData(EsPregunta, "S")]
    [InlineData(EnPregunta, "Y")]
    public async Task FixContestaConLaLetraDelIdiomaDeLaPregunta(string pregunta, string letra)
    {
        var r = new SeqRunner();
        r.Results.Enqueue(new ProcessResult(0, pregunta, ""));
        r.Results.Enqueue(new ProcessResult(0, "Se comprobará este volumen la próxima vez que se reinicie el sistema.", ""));
        var res = await Chk(r).RunAsync(Part("D"), VolumeCheckMode.Fix, new SinkNulo(), CancellationToken.None);
        Assert.Equal(2, r.Calls.Count);
        Assert.Equal("", r.Calls[0].Stdin);
        Assert.Equal($"{letra}\r\n{letra}\r\n", r.Calls[1].Stdin);
        Assert.Equal(ChkdskOutcome.ScheduledOnRestart, ChkdskOutput.Parse(res.Output, res.ExitCode).Outcome);
    }

    [Fact]
    public async Task SpotfixQueNoPuedeBloquearNoContestaNiProgramaYLoDice()
    {
        var r = new SeqRunner();
        r.Results.Enqueue(new ProcessResult(0, EnPregunta, ""));
        var sink = new SinkNulo();
        var res = await Chk(r).RunAsync(Part("D"), VolumeCheckMode.SpotFix, sink, CancellationToken.None);
        Assert.Single(r.Calls);
        Assert.Contains("--fix", res.Output);
        Assert.Contains(sink.Logs, l => l.Contains("--fix"));
        Assert.Equal(ChkdskOutcome.CouldNotRun, ChkdskOutput.Parse(res.Output, res.ExitCode).Outcome);
    }

    [Fact]
    public async Task ElTokenLlegaAlRunnerYCancelarDevuelveCancelado()
    {
        var r = new SeqRunner();
        using var cts = new CancellationTokenSource();
        var t = Chk(r).RunAsync(Part("D"), VolumeCheckMode.Scan, new SinkNulo(), cts.Token);
        await t;
        Assert.Equal(cts.Token, r.LastToken);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Chk(r).RunAsync(Part("D"), VolumeCheckMode.Scan, new SinkNulo(), cts.Token));
    }

    // ---------------------------------------------------------------- salud

    [Theory]
    [InlineData(7)]
    [InlineData(11)]
    public void SinAtributosNiContadoresEsDesconocidoEnCualquierBus(int bus)
    {
        var s = new HealthSnapshot { Model = "X", BusType = bus };
        s.Data.WmiHealthStatus = "Healthy";
        Assert.Equal(HealthStatus.Unknown, SmartClassifier.Classify(s, 0).Status);
        Assert.Equal(HealthStatus.Unknown, new HealthInspector().Build(1, s).Summary.Status);
    }

    [Fact]
    public void ConUnContadorSigueSiendoOkYWindowsUnhealthyNoSeTapa()
    {
        var s = new HealthSnapshot { Model = "X", BusType = 7 };
        s.Data.WmiHealthStatus = "Healthy"; s.Data.TemperatureC = 30;
        Assert.Equal(HealthStatus.Ok, SmartClassifier.Classify(s, 0).Status);
        var u = new HealthSnapshot { Model = "X", BusType = 7 };
        u.Data.WmiHealthStatus = "Unhealthy";
        Assert.Equal(HealthStatus.Bad, SmartClassifier.Classify(u, 0).Status);
    }

    // ---------------------------------------------------------------- superficie

    private sealed class ReaderQueSeVa : IBlockReader
    {
        private readonly long _vivoHasta; private bool _gone;
        public ReaderQueSeVa(long vivoHasta) { _vivoHasta = vivoHasta; }
        public TimeSpan Read(long offset, int length)
        {
            if (offset >= _vivoHasta) _gone = true;
            if (_gone) throw new IOException("dispositivo desconectado");
            return TimeSpan.FromMilliseconds(5);
        }
        public void Dispose() { }
    }

    [Fact]
    public async Task SiElDispositivoDesapareceLaPruebaQuedaIncompletaYNoCuentaSectoresMalos()
    {
        var disco = CloneFakes.Disk(5, 10 * MiB, PartitionStyleKind.Gpt, Array.Empty<PartitionInfo>());
        var sink = new SinkNulo();
        var (r, d) = await new SurfaceTest(_ => new ReaderQueSeVa(3 * MiB), null).RunDetailedAsync(disco, sink, CancellationToken.None);
        Assert.False(r.Completed);
        Assert.Equal(0, r.BadBlocks);
        Assert.Empty(d.BadSectorOffsets);
        Assert.Equal(3, r.Map.Blocks.Count(b => b == SurfaceBlockState.Ok));
        Assert.Equal(7, r.Map.Blocks.Count(b => b == SurfaceBlockState.Pending));
    }

    [Fact]
    public async Task UnSectorMaloSueltoSigueSiendoSectorMalo()
    {
        var disco = CloneFakes.Disk(5, 8 * MiB, PartitionStyleKind.Gpt, Array.Empty<PartitionInfo>());
        var (r, _) = await new SurfaceTest(_ => new FakeReader(new[] { 3 * MiB }), null).RunDetailedAsync(disco, new SinkNulo(), CancellationToken.None);
        Assert.True(r.Completed);
        Assert.Equal(1, r.BadBlocks);
    }

    // ---------------------------------------------------------------- dinámicos

    [Fact]
    public void ListDiskConAsteriscoDeSeleccionSeLee()
    {
        var discos = new[] { Disk(3, 8) };
        const string list = "  Disk ###  Status         Size     Free     Dyn  Gpt\r\n  --------  -------------  -------  -------  ---  ---\r\n* Disk 3    Online         8192 MB  8175 MB   *   *\r\n";
        Assert.Equal(8174, DynamicDisks.PerDiskMb(list, discos));
    }

    [Fact]
    public void LaMsrDe128MbEntraEnElMargen()
    {
        var msr = new PartitionInfo(1, MiB, 128 * MiB, ClonePlanner.GptMsr, Guid.NewGuid(), null, false, null, null, null);
        var d = Disk(3, 8, new[] { msr });
        Assert.Equal(DynamicDisks.Margin + 128 * MiB, DynamicDisks.MarginOf(d));
        Assert.Equal((8 * GiB - DynamicDisks.Margin - 128 * MiB) / MiB, DynamicDisks.PerDiskMb("ok", new[] { d }));
    }

    // ---------------------------------------------------------------- tamaños

    [Fact]
    public void LosMensajesDeMinimoNoRedondeanHaciaArriba()
    {
        var antes = ByteFormat.Culture;
        ByteFormat.Culture = System.Globalization.CultureInfo.InvariantCulture;
        try { MinimoSinRedondear(); } finally { ByteFormat.Culture = antes; }
    }

    private static void MinimoSinRedondear()
    {
        long casi = 50L * 1024 * MiB - 4 * MiB;   // 49,996 GB
        Assert.Equal("50 GB", ByteFormat.Format(casi));
        Assert.Equal("49.99 GB", ByteFormat.FormatFloor(casi));
        Assert.Equal("50 GB", ByteFormat.FormatCeil(50L * 1024 * MiB));
        Assert.Equal("50 GB", ByteFormat.FormatCeil(50L * 1024 * MiB - 1));
        Assert.Equal("50.01 GB", ByteFormat.FormatCeil(50L * 1024 * MiB + 1));
    }
}
