// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Native;
using NebulaDirector.Core.Surface;
using NebulaDirector.Tests.Clone;

namespace NebulaDirector.Tests.Surface;

public class VolumeCheckTests
{
    private const string Chk = @"C:\Windows\System32\chkdsk.exe";

    private sealed class FakeRunner : IProcessRunner
    {
        public string? Exe, Args, Stdin; public ProcessResult Result = new(0, "", "");
        public ProcessResult Run(string exe, string args, string? stdin = null, int timeoutMs = 600_000)
        { Exe = exe; Args = args; Stdin = stdin; return Result; }
    }

    private static PartitionRef Part(string? letter, string? volume = null, bool system = false)
    {
        var p = new PartitionInfo(2, 1024 * 1024, 100L * 1024 * 1024, null, Guid.NewGuid(), 7, false, letter, "NTFS", volume);
        var d = CloneFakes.Disk(0, 200L * 1024 * 1024, PartitionStyleKind.Mbr, new[] { p }, boot: system, system: system);
        return new PartitionRef(d, 2, p.Offset, null);
    }

    private static async Task<(FakeRunner, VolumeCheckResult)> Correr(PartitionRef p, VolumeCheckMode m, ProcessResult? res = null)
    {
        var f = new FakeRunner(); if (res != null) f.Result = res;
        var r = await new VolumeCheck(f, Chk, "C:").RunAsync(p, m, new SinkNulo(), CancellationToken.None);
        return (f, r);
    }

    [Theory]
    [InlineData(VolumeCheckMode.Scan, "D: /scan")]
    [InlineData(VolumeCheckMode.SpotFix, "D: /spotfix")]
    [InlineData(VolumeCheckMode.Fix, "D: /f /r")]
    public async Task ArmaLosArgumentosYUsaRutaAbsoluta(VolumeCheckMode m, string args)
    {
        var (f, r) = await Correr(Part("D"), m, new ProcessResult(0, "salida", ""));
        Assert.Equal(Chk, f.Exe);
        Assert.Equal(args, f.Args);
        Assert.Equal("salida", r.Output);
        Assert.Equal(0, r.ExitCode);
    }

    [Fact]
    public async Task ScanCierraLaEntradaYFixContesta()
    {
        var (fs, _) = await Correr(Part("D"), VolumeCheckMode.Scan);
        Assert.Equal("", fs.Stdin);
        // Fix: primero con stdin vacío (contesta "No" a todo); solo si chkdsk pregunta se contesta (ver RevisionCoreTests).
        var (ff, _) = await Correr(Part("D"), VolumeCheckMode.Fix);
        Assert.Equal("", ff.Stdin);
    }

    [Fact]
    public async Task SinLetraUsaElNombreDeVolumen()
    {
        var (f, _) = await Correr(Part(null, @"\\?\Volume{11111111-2222-3333-4444-555555555555}\"), VolumeCheckMode.Scan);
        Assert.Equal(@"\\?\Volume{11111111-2222-3333-4444-555555555555} /scan", f.Args);
    }

    [Fact]
    public async Task SinLetraNiVolumenValidoSeRechaza()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Correr(Part(null, @"\\?\Volume{x}\ /f"), VolumeCheckMode.Scan));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Correr(Part(null), VolumeCheckMode.Scan));
    }

    [Fact]
    public void FixEnElVolumenDelSistemaQuedaParaElReinicio()
    {
        var v = new VolumeCheck(new FakeRunner(), Chk, "C:");
        Assert.True(v.WaitsForRestart(Part("C", system: true), VolumeCheckMode.Fix));
        Assert.False(v.WaitsForRestart(Part("C", system: true), VolumeCheckMode.Scan));
        Assert.False(v.WaitsForRestart(Part("D"), VolumeCheckMode.Fix));
    }

    [Fact]
    public async Task AvisaPorElLogCuandoQuedaParaElReinicio()
    {
        var sink = new SinkNulo();
        await new VolumeCheck(new FakeRunner(), Chk, "C:").RunAsync(Part("C", system: true), VolumeCheckMode.Fix, sink, CancellationToken.None);
        Assert.Contains(sink.Logs, l => l.Contains("próximo reinicio"));
    }

    [Fact]
    public async Task CancelarAntesDeEmpezarNoLanzaChkdsk()
    {
        var f = new FakeRunner(); using var cts = new CancellationTokenSource(); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new VolumeCheck(f, Chk, "C:").RunAsync(Part("D"), VolumeCheckMode.Scan, new SinkNulo(), cts.Token));
        Assert.Null(f.Exe);
    }

    // Salidas de muestra de chkdsk.
    private const string EsLimpio = "El tipo del sistema de archivos es NTFS.\r\nEtapa 1: Examen de la estructura básica del sistema de archivos...\r\nWindows ha analizado el sistema de archivos y no ha encontrado problemas.\r\nNo es necesario realizar ninguna otra acción.\r\n  488386559 KB de espacio total en disco.\r\n";
    private const string EnLimpio = "The type of the file system is NTFS.\r\nStage 1: Examining basic file system structure ...\r\nWindows has scanned the file system and found no problems.\r\nNo further action is required.\r\n";
    private const string EnCorregido = "Windows has made corrections to the file system.\r\nNo further action is required.\r\n         4 KB in bad sectors.\r\n";
    private const string EsCorregido = "Windows ha corregido el sistema de archivos.\r\n     1.234 KB en sectores defectuosos.\r\n";
    private const string EnProblemas = "Windows has scanned the file system and found problems.\r\nRun CHKDSK with the /F (fix) option to correct these.\r\n";
    private const string EsProgramado = "Chkdsk no se puede ejecutar porque otro proceso está usando el volumen. ¿Desea programar la comprobación del volumen la próxima vez que se reinicie el sistema? (S/N) Se comprobará este volumen la próxima vez que se reinicie el sistema.\r\n";
    private const string EnProgramado = "Cannot lock current drive.\r\nChkdsk cannot run because the volume is in use by another process. Would you like to schedule this volume to be checked the next time the system restarts? (Y/N) This volume will be checked the next time the system restarts.\r\n";
    private const string EnNoPudo = "Access Denied as you do not have sufficient privileges.\r\n";

    [Theory]
    [InlineData(EsLimpio, 0, ChkdskOutcome.Clean, 0)]
    [InlineData(EnLimpio, 0, ChkdskOutcome.Clean, 0)]
    [InlineData(EnCorregido, 1, ChkdskOutcome.Repaired, 4)]
    [InlineData(EsCorregido, 1, ChkdskOutcome.Repaired, 1234)]
    [InlineData(EnProblemas, 0, ChkdskOutcome.ErrorsFound, 0)]
    [InlineData(EnProblemas, 2, ChkdskOutcome.ErrorsFound, 0)]
    [InlineData(EsProgramado, 3, ChkdskOutcome.ScheduledOnRestart, 0)]
    [InlineData(EnProgramado, 3, ChkdskOutcome.ScheduledOnRestart, 0)]
    [InlineData(EnNoPudo, 3, ChkdskOutcome.CouldNotRun, 0)]
    [InlineData("", 5, ChkdskOutcome.CouldNotRun, 0)]
    public void InterpretaLaSalida(string salida, int codigo, ChkdskOutcome esperado, long kb)
    {
        var s = ChkdskOutput.Parse(salida, codigo);
        Assert.Equal(esperado, s.Outcome);
        Assert.Equal(kb, s.BadSectorKb);
    }

    [Theory]
    [InlineData("The type of the file system is NTFS.\r\nVolume label is SUPERF.\r\n\r\n0 corruption records processed in 0.0 seconds.\r\n\r\nWindows could not fix all issues with this drive.\r\nPlease run chkdsk /f to find and fix all problems with this drive.\r\n")]
    [InlineData("El tipo del sistema de archivos es NTFS.\r\n\r\nSe procesaron 0 registros de corrupción en 0,0 segundos.\r\n\r\nWindows no pudo corregir todos los problemas de esta unidad.\r\n")]
    [InlineData("El tipo del sistema de archivos es NTFS.\r\n\r\n0 registros de daños procesados en 0,0 segundos.\r\n")]
    public void SpotfixConCodigo3SinRegistrosEsUnVolumenSano(string salida)
    {
        var s = ChkdskOutput.Parse(salida, 3);
        Assert.Equal(ChkdskOutcome.Clean, s.Outcome);
        Assert.True(s.NoRecordsNote);
        Assert.Equal(ChkdskOutcome.CouldNotRun, ChkdskOutput.Parse("5 corruption records processed in 0.1 seconds.", 3).Outcome);
        Assert.Equal(ChkdskOutcome.Clean, ChkdskOutput.Parse("Windows has scanned the file system and found no problems.", 0).Outcome);
    }

    [Fact]
    public void InformeDeChequeo()
    {
        var rep = SurfaceReports.FromCheck("D:", VolumeCheckMode.Scan, new VolumeCheckResult(0, EnLimpio), DateTime.UtcNow, DateTime.UtcNow);
        Assert.Equal("Chequeo", rep.Operation);
        Assert.Contains(rep.Entries, e => e.Status == ReportStatus.Ok);
        var rep2 = SurfaceReports.FromCheck("D:", VolumeCheckMode.Scan, new VolumeCheckResult(3, EnNoPudo), DateTime.UtcNow, DateTime.UtcNow);
        Assert.Contains(rep2.Entries, e => e.Status == ReportStatus.Failed);
    }
}
