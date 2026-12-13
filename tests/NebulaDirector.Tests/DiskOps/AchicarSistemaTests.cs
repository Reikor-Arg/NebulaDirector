// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Consola;
using NebulaDirector.App.Consola.Comandos;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Native;
using NebulaDirector.Tests.Clone;
using static NebulaDirector.Tests.DiskOps.DiskOpsData;

namespace NebulaDirector.Tests.DiskOps;

/// <summary>Achicar la partición de Windows en caliente y crear otra con el espacio liberado (todo con fakes, sin tocar Windows).</summary>
[Collection("Textos")]
public class AchicarSistemaTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nd-achicar-" + Guid.NewGuid().ToString("N"));

    public AchicarSistemaTests() { Directory.CreateDirectory(_dir); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private sealed class FakeTweaks : ISystemTweaks
    {
        public SystemProbe Probe { get; set; } = new(true, 12 * GiB, true, 8 * GiB, 3);
        public List<string> Calls { get; } = new();
        public string? FailApply { get; set; }
        public string? FailRestore { get; set; }
        public Func<bool>? EstadoGuardado { get; set; }
        SystemProbe ISystemTweaks.Probe(char letter) => Probe;
        public Dictionary<string, string> Capture(SystemTweak kind) { Calls.Add("Capture:" + kind); return new() { ["antes"] = kind.ToString() }; }
        public void Apply(SystemTweak kind, char letter, char? pagingTarget)
        {
            Calls.Add($"Apply:{kind}:{letter}:{pagingTarget}");
            if (EstadoGuardado is { } f && !f()) throw new InvalidOperationException("el estado no estaba guardado antes de tocar");
            if (FailApply == kind.ToString()) throw new IOException("falla " + kind);
        }
        public void Restore(SystemTweak kind, IReadOnlyDictionary<string, string> saved)
        {
            Calls.Add($"Restore:{kind}:{saved["antes"]}");
            if (FailRestore == kind.ToString()) throw new IOException("falla " + kind);
        }
    }

    /// <summary>Disco de Windows de 512 GiB: Windows (partición 3) con 100 GiB usados.</summary>
    private sealed class Escenario
    {
        public FakeLayout Layout = new();
        public FakeStorage Storage = new();
        public FakeTweaks Tweaks = new();
        public ShrinkStateStore Store;
        public ShrinkSystemService Svc;
        public DiskInfo Disk;
        public PartitionRef Sys;
        public const long UsadoGiB = 100;

        public Escenario(string dir, bool mutarAlAchicar = true, WindowsEditionKind ed = WindowsEditionKind.Professional, Func<IReadOnlySet<char>>? letras = null)
        {
            Disk = CloneFakes.SystemGpt(0, 512);
            var win = Disk.Partitions.First(p => p.Number == 3);
            Layout.Disks.Add(Disk);
            Layout.Facts = new LayoutFacts { SystemLetter = 'C' };
            Layout.Facts.Volumes[win.VolumePath!] = ("Windows", win.Length, win.Length - UsadoGiB * GiB);
            Storage.Supported = (UsadoGiB * GiB + 20 * GiB, win.Length);
            Sys = Ref(Disk, 3);
            var planner = new DiskOpsPlanner(Layout, DiskTexts.Keys, ed, p => Storage.Supported);
            var ops = new DiskOpsService(planner, new DiskOpsExecutor(Storage, planner, Layout, new FakeRunner(), DiskTexts.Keys));
            Store = new ShrinkStateStore(dir);
            Svc = new ShrinkSystemService(ops, Layout, p => Storage.Supported, Tweaks, Store, DiskTexts.Keys, ed, 'C', TimeSpan.Zero, letras);
            if (mutarAlAchicar)
                Storage.OnCall = call =>
                {
                    if (!call.StartsWith("ResizePartition")) return;
                    var d = Layout.Disks[0];
                    Layout.Disks[0] = d with { Partitions = d.Partitions.Select(p => p.Number == 3 ? p with { Length = Nuevo } : p).ToList() };
                };
        }

        public long Nuevo;   // largo al que queda la partición de Windows cuando se achica
        public ShrinkSystemRequest Pedido(long nuevoGiB, NewPartitionSpec? crear)
        {
            Nuevo = nuevoGiB * GiB;
            return new ShrinkSystemRequest(Sys, Nuevo, crear);
        }
    }

    [Fact]
    public void UnaLetraQueOcupaUnaLectoraDeCdSeRechazaAntesDeAchicar()
    {
        var e = new Escenario(_dir, letras: () => new HashSet<char> { 'Z' });
        e.Storage.Supported = (120 * GiB, e.Disk.Partitions.First(p => p.Number == 3).Length);
        e.Nuevo = 128 * GiB;
        Assert.StartsWith("discos.err.letra.usada|Z", Err(() => e.Svc.Plan(new ShrinkSystemRequest(e.Sys, e.Nuevo, new NewPartitionSpec(VolumeFileSystem.Ntfs, null, 'z')))));
        Assert.DoesNotContain(e.Storage.Calls, c => c.StartsWith("ResizePartition"));
    }

    private static string Err(Action a) => Assert.Throws<InvalidOperationException>(a).Message;

    // ------------------------------------------------------------ planificador

    [Fact]
    public void LaParticionDeWindowsSePuedeAchicarYAgrandarConAvisoEnCaliente()
    {
        var e = new Escenario(_dir);
        var planner = new DiskOpsPlanner(e.Layout, DiskTexts.Keys, WindowsEditionKind.Professional, p => (e.Storage.Supported.Min, e.Storage.Supported.Max + 100 * GiB));
        var achicar = planner.Plan(new ResizePartition(e.Sys, 128 * GiB));
        Assert.Contains("achicar.aviso.caliente", achicar.Warnings);
        Assert.StartsWith("discos.paso.achicar", achicar.Steps[0]);
        Assert.StartsWith("discos.paso.agrandar", planner.Plan(new ResizePartition(e.Sys, e.Sys.Disk.Partitions.First(p => p.Number == 3).Length + 50 * GiB)).Steps[0]);
    }

    [Fact]
    public void EfiMsrRecuperacionYBitLockerSiguenRechazados()
    {
        var e = new Escenario(_dir);
        var planner = new DiskOpsPlanner(e.Layout, DiskTexts.Keys, WindowsEditionKind.Professional, p => (1, 1L << 40));
        foreach (var n in new[] { 1, 2, 4 })
            Assert.StartsWith("discos.err.tamano.tipo", Err(() => planner.Plan(new ResizePartition(Ref(e.Disk, n), 50 * MiB))));
        var vol = e.Disk.Partitions.First(p => p.Number == 3).VolumePath!;
        e.Layout.Facts.BitLockerVolumes.Add(vol);
        Assert.StartsWith("discos.err.bitlocker.tamano", Err(() => planner.Plan(new ResizePartition(e.Sys, 128 * GiB))));
    }

    [Fact]
    public void ReFsSoloSeAgrandaNuncaSeAchica()
    {
        var d = DataDisk(parts: new[] { Part(1, 1, 10 * 1024, "E", "ReFS") });
        var pl = Planner(d, size: p => (1 * GiB, 20 * GiB)).Planner;
        Assert.StartsWith("discos.err.refs.achicar", Err(() => pl.Plan(new ResizePartition(Ref(d, 1), 6 * GiB))));
        var plMin = Planner(d, size: p => (10 * GiB, 20 * GiB)).Planner;   // Windows da como mínimo el largo actual: el mensaje tiene que ser el de ReFS, no "menor que el mínimo"
        Assert.StartsWith("discos.err.refs.achicar", Err(() => plMin.Plan(new ResizePartition(Ref(d, 1), 6 * GiB))));
        Assert.StartsWith("discos.paso.agrandar", pl.Plan(new ResizePartition(Ref(d, 1), 12 * GiB)).Steps[0]);
    }

    // ------------------------------------------------------------ información

    [Fact]
    public void InfoDiceUsadoMinimoYQueLoLimita()
    {
        var e = new Escenario(_dir);
        var i = e.Svc.Info(e.Sys);
        Assert.Equal('C', i.Letter);
        Assert.Equal(100 * GiB, i.Used);
        Assert.Equal(120 * GiB, i.Min);
        Assert.True(i.MinMuchAboveUsed);   // 20 GiB por encima de lo usado
        Assert.Equal(new[] { SystemTweak.Hibernation, SystemTweak.PagingFile, SystemTweak.ShadowCopies }, i.Limiters.Select(l => l.Kind).ToArray());
        Assert.Equal(12 * GiB, i.Limiters[0].Bytes);
        Assert.Equal(3, i.Limiters[2].Count);
    }

    [Fact]
    public void SiElMinimoEstaCercaDeLoUsadoNoHayAvisoNiLimites()
    {
        var e = new Escenario(_dir);
        e.Storage.Supported = (101 * GiB, e.Storage.Supported.Max);
        e.Tweaks.Probe = SystemProbe.None;
        var i = e.Svc.Info(e.Sys);
        Assert.False(i.MinMuchAboveUsed);
        Assert.Empty(i.Limiters);
    }

    [Fact]
    public void BuscaLaParticionDeWindowsPorLaLetraDelSistema()
    {
        var e = new Escenario(_dir);
        var r = e.Svc.FindSystemPartition();
        Assert.Equal(3, r!.Number);
        Assert.Null(ShrinkSystemService.Find(e.Layout.Read(), 'D'));
    }

    // ------------------------------------------------------------ plan

    [Fact]
    public void ElPlanConParticionNuevaEsDestructivoYListaLosPasos()
    {
        var e = new Escenario(_dir);
        var plan = e.Svc.Plan(e.Pedido(128, new NewPartitionSpec(VolumeFileSystem.Ntfs, "DATOS", 'e')));
        Assert.True(plan.Destructive);
        Assert.Contains("achicar.aviso.caliente", plan.Warnings);
        Assert.Contains("achicar.aviso.crear", plan.Warnings);
        Assert.Equal(plan.FreedBytes, plan.Request.System.Disk.Partitions.First(p => p.Number == 3).Length - 128 * GiB);
        Assert.Contains(plan.Steps, s => s.StartsWith("achicar.paso.crear"));
        Assert.Contains(plan.Steps, s => s.StartsWith("achicar.paso.formato.etiqueta|NTFS|DATOS"));
        Assert.Contains(plan.Steps, s => s.StartsWith("achicar.paso.letra|E"));
        Assert.DoesNotContain("ResizePartition", string.Join(",", e.Storage.Calls));   // planear no toca nada
    }

    [Fact]
    public void ElPlanSoloAchicarNoEsDestructivo()
    {
        var e = new Escenario(_dir);
        var plan = e.Svc.Plan(e.Pedido(200, null));
        Assert.False(plan.Destructive);
        Assert.StartsWith("achicar.plan.resumen|", plan.Summary);
    }

    [Fact]
    public void ElPlanRechazaAgrandarEIgualarYLoQueNoSirveDeLaParticionNueva()
    {
        var e = new Escenario(_dir);
        long actual = e.Disk.Partitions.First(p => p.Number == 3).Length;
        Assert.StartsWith("discos.err.tamano.igual", Err(() => e.Svc.Plan(new ShrinkSystemRequest(e.Sys, actual, null))));
        e.Storage.Supported = (e.Storage.Supported.Min, actual + 10 * GiB);
        Assert.StartsWith("achicar.err.soloachicar", Err(() => e.Svc.Plan(new ShrinkSystemRequest(e.Sys, actual + 5 * GiB, null))));
        e.Storage.Supported = (120 * GiB, actual);
        Assert.StartsWith("discos.err.tamano.menor", Err(() => e.Svc.Plan(e.Pedido(110, null))));
        Assert.StartsWith("discos.err.letra.usada|C", Err(() => e.Svc.Plan(e.Pedido(128, new NewPartitionSpec(VolumeFileSystem.Ntfs, null, 'c')))));
        Assert.StartsWith("discos.err.letra.invalida", Err(() => e.Svc.Plan(e.Pedido(128, new NewPartitionSpec(VolumeFileSystem.Ntfs, null, '1')))));
        Assert.StartsWith("discos.err.etiqueta.larga|15", Err(() => e.Svc.Plan(e.Pedido(128, new NewPartitionSpec(VolumeFileSystem.ExFat, new string('x', 16), null)))));
        Assert.StartsWith("discos.err.fat32.grande", Err(() => e.Svc.Plan(e.Pedido(128, new NewPartitionSpec(VolumeFileSystem.Fat32, null, null)))));
        Assert.DoesNotContain(e.Storage.Calls, c => c.StartsWith("ResizePartition"));
    }

    [Fact]
    public void ReFsNoSeOfreceEnWindowsHome()
    {
        var e = new Escenario(_dir, ed: WindowsEditionKind.Core);
        Assert.StartsWith("discos.err.refs.cliente", Err(() => e.Svc.Plan(e.Pedido(128, new NewPartitionSpec(VolumeFileSystem.ReFS, null, null)))));
    }

    // ------------------------------------------------------------ aplicar

    [Fact]
    public async Task AchicaYCreaLaParticionNuevaConLaIdentidadRevalidada()
    {
        var e = new Escenario(_dir);
        var plan = e.Svc.Plan(e.Pedido(128, new NewPartitionSpec(VolumeFileSystem.Ntfs, "DATOS", 'E')));
        var r = await e.Svc.ApplyAsync(plan, new NullProgress(), CancellationToken.None);
        Assert.False(r.Aborted);
        Assert.DoesNotContain(r.Entries, x => x.Status == ReportStatus.Failed);
        var calls = e.Storage.Calls;
        int iRes = calls.FindIndex(c => c.StartsWith("ResizePartition:" + 128 * GiB));
        int iCre = calls.IndexOf("CreatePartition");
        Assert.True(iRes >= 0 && iCre > iRes, string.Join(",", calls));
        Assert.Contains("AssertPartition", calls.Take(iRes));   // antes de tocar C: se revalida la partición
        Assert.Contains("AssertDisk", calls.Skip(iRes).Take(iCre - iRes + 1));   // y el disco antes de crear
        Assert.True(calls.IndexOf("FormatVolume:Ntfs:DATOS:False:False") > iCre);
        Assert.True(calls.IndexOf("AssignLetter:E") > calls.IndexOf("FormatVolume:Ntfs:DATOS:False:False"));
        var hueco = e.Storage.Created!.Value;
        Assert.Equal(0, hueco.Item1);
        Assert.Equal(e.Disk.Partitions.First(p => p.Number == 3).Offset + 128 * GiB, hueco.Item2);
        Assert.Equal(e.Disk.Partitions.First(p => p.Number == 4).Offset - hueco.Item2, hueco.Item3 + 0);   // todo el espacio liberado hasta la recuperación
    }

    [Fact]
    public async Task SoloAchicarNoCreaNada()
    {
        var e = new Escenario(_dir);
        var r = await e.Svc.ApplyAsync(e.Svc.Plan(e.Pedido(200, null)), new NullProgress(), CancellationToken.None);
        Assert.False(r.Aborted);
        Assert.Contains(e.Storage.Calls, c => c.StartsWith("ResizePartition"));
        Assert.DoesNotContain("CreatePartition", e.Storage.Calls);
    }

    [Fact]
    public async Task SiFallaAchicarNoSeCreaNada()
    {
        var e = new Escenario(_dir);
        e.Storage.OnCall = c => { if (c.StartsWith("ResizePartition")) throw new IOException("Windows dijo que no"); };
        var r = await e.Svc.ApplyAsync(e.Svc.Plan(e.Pedido(128, new NewPartitionSpec(VolumeFileSystem.Ntfs, null, null))), new NullProgress(), CancellationToken.None);
        Assert.True(r.Aborted);
        Assert.DoesNotContain("CreatePartition", e.Storage.Calls);
    }

    [Fact]
    public async Task SiFallaCrearElInformeDiceQueWindowsYaQuedoAchicada()
    {
        var e = new Escenario(_dir);
        e.Storage.FailOn = "CreatePartition";
        var r = await e.Svc.ApplyAsync(e.Svc.Plan(e.Pedido(128, new NewPartitionSpec(VolumeFileSystem.Ntfs, null, null))), new NullProgress(), CancellationToken.None);
        Assert.True(r.Aborted);
        Assert.StartsWith("achicar.err.creando|", r.AbortReason);
        Assert.Contains(e.Storage.Calls, c => c.StartsWith("ResizePartition"));
    }

    [Fact]
    public async Task SiWindowsNoMuestraElHuecoNoSeCreaNada()
    {
        var e = new Escenario(_dir, mutarAlAchicar: false);
        var r = await e.Svc.ApplyAsync(e.Svc.Plan(e.Pedido(128, new NewPartitionSpec(VolumeFileSystem.Ntfs, null, null))), new NullProgress(), CancellationToken.None);
        Assert.True(r.Aborted);
        Assert.Contains("achicar.err.sinhueco", r.AbortReason);
        Assert.DoesNotContain("CreatePartition", e.Storage.Calls);
    }

    // ------------------------------------------------------------ cambios opcionales y restaurar

    [Fact]
    public void ElCambioSeAnotaAntesDeHacerseYSeDevuelveConRestaurar()
    {
        var e = new Escenario(_dir);
        e.Tweaks.EstadoGuardado = () => e.Store.Read().Any(x => x.Kind == SystemTweak.Hibernation);
        Assert.False(e.Svc.ApplyTweak(SystemTweak.Hibernation, 'C'));   // la hibernación rige al instante
        Assert.True(e.Svc.ApplyTweak(SystemTweak.PagingFile, 'c', 'D'));    // la paginación pide reiniciar
        Assert.Equal(2, e.Svc.Pending().Count);
        Assert.Contains("Apply:PagingFile:C:D", e.Tweaks.Calls);

        var nuevo = new ShrinkSystemService(new DiskOpsService(null!, null!), e.Layout, p => e.Storage.Supported, e.Tweaks, new ShrinkStateStore(_dir), DiskTexts.Keys, WindowsEditionKind.Professional, 'C');
        Assert.Equal(2, nuevo.Pending().Count);   // sobrevive a cerrar el programa o reiniciar la PC
        var r = nuevo.RestoreAll();
        Assert.Equal(new[] { SystemTweak.Hibernation, SystemTweak.PagingFile }, r.Restored.ToArray());
        Assert.True(r.NeedsReboot);
        Assert.Contains("Restore:Hibernation:Hibernation", e.Tweaks.Calls);
        Assert.Empty(nuevo.Pending());
        Assert.False(File.Exists(e.Store.FilePath));
    }

    [Fact]
    public void LasInstantaneasBorradasNoSePuedenRestaurar()
    {
        var e = new Escenario(_dir);
        e.Svc.ApplyTweak(SystemTweak.ShadowCopies, 'C');
        var r = e.Svc.RestoreAll();
        Assert.Equal(new[] { SystemTweak.ShadowCopies }, r.Irreversible.ToArray());
        Assert.Empty(r.Restored);
        Assert.DoesNotContain(e.Tweaks.Calls, c => c.StartsWith("Restore:"));
        Assert.Empty(e.Svc.Pending());
    }

    [Fact]
    public void SiElCambioFallaNoQuedaAnotado()
    {
        var e = new Escenario(_dir);
        e.Tweaks.FailApply = "Hibernation";
        Assert.Throws<IOException>(() => e.Svc.ApplyTweak(SystemTweak.Hibernation, 'C'));
        Assert.Empty(e.Svc.Pending());
    }

    [Fact]
    public void SiRestaurarFallaQuedaAnotadoParaReintentar()
    {
        var e = new Escenario(_dir);
        e.Svc.ApplyTweak(SystemTweak.Hibernation, 'C');
        e.Tweaks.FailRestore = "Hibernation";
        var r = e.Svc.RestoreAll();
        Assert.Single(r.Failed);
        Assert.Single(e.Svc.Pending());
        e.Tweaks.FailRestore = null;
        Assert.Single(e.Svc.RestoreAll().Restored);
    }

    [Fact]
    public void HacerDosVecesElMismoCambioConservaLoDeAntesOriginal()
    {
        var e = new Escenario(_dir);
        e.Svc.ApplyTweak(SystemTweak.Hibernation, 'C');
        e.Svc.ApplyTweak(SystemTweak.Hibernation, 'C');
        Assert.Equal(1, e.Tweaks.Calls.Count(c => c == "Capture:Hibernation"));
        Assert.Single(e.Svc.Pending());
    }

    [Fact]
    public void LaPaginacionNoSePasaALaMismaUnidad()
    {
        var e = new Escenario(_dir);
        Assert.StartsWith("achicar.err.paginacion.destino", Err(() => e.Svc.ApplyTweak(SystemTweak.PagingFile, 'C', 'c')));
        Assert.Empty(e.Svc.Pending());
    }

    [Fact]
    public void LaPaginacionDelRegistroSeLeeComoTextoUnicoOComoLista()
    {
        Assert.Equal(new[] { @"?:\pagefile.sys" }, WindowsSystemTweaks.ParsePaging(@"?:\pagefile.sys"));   // REG_SZ
        Assert.Equal(new[] { @"C:\pagefile.sys 0 0", @"D:\pagefile.sys 0 0" }, WindowsSystemTweaks.ParsePaging(new[] { @"C:\pagefile.sys 0 0", "", @"D:\pagefile.sys 0 0" }));   // REG_MULTI_SZ
        Assert.Empty(WindowsSystemTweaks.ParsePaging(null));
    }

    [Fact]
    public void LasEntradasDeLaPaginacionSeLeenPorUnidad()
    {
        Assert.Equal('C', WindowsSystemTweaks.EntryDrive(@"C:\pagefile.sys 0 0"));
        Assert.Equal('D', WindowsSystemTweaks.EntryDrive(@"d:\pagefile.sys 1024 2048"));
        Assert.Equal(char.ToUpperInvariant(Environment.SystemDirectory[0]), WindowsSystemTweaks.EntryDrive(@"?:\pagefile.sys"));
        Assert.Null(WindowsSystemTweaks.EntryDrive("basura"));
    }

    // ------------------------------------------------------------ consola

    private static ComandoConsola Ok(params string[] a)
    {
        var r = ParserPart.Parsear(a);
        Assert.NotNull(r.Comando);
        return r.Comando!;
    }
    private static string? Clave(params string[] a) => ParserPart.Parsear(a).ClaveError;

    [Fact]
    public void ElParserEntiendeShrinkInfoYShrinkSystem()
    {
        Assert.Equal(new ComandoPartAchicar(true), Ok("shrink-info"));
        var solo = (ComandoPartAchicar)Ok("shrink-system", "--to", "128G");
        Assert.Equal((false, 128L << 30, null), (solo.Info, solo.A, solo.CrearFs));
        var c = (ComandoPartAchicar)Ok("shrink-system", "--to=128G", "--create-fs", "ntfs", "--label", "DATOS", "--letter", "e:", "--confirm", "BORRAR", "--confirm-serial", " S1 ");
        Assert.Equal((VolumeFileSystem.Ntfs, "DATOS", 'E', "BORRAR", "S1"), (c.CrearFs!.Value, c.Etiqueta, c.Letra, c.Confirmar, c.Serie));
    }

    [Fact]
    public void ElParserExigeLoQueFalta()
    {
        Assert.Equal("discos.cli.err.falta", Clave("shrink-system"));
        Assert.Equal("discos.cli.err.tamano", Clave("shrink-system", "--to", "mucho"));
        Assert.Equal("discos.cli.err.fs", Clave("shrink-system", "--to", "128G", "--create-fs", "ext4"));
        Assert.Equal("achicar.cli.err.sincrear", Clave("shrink-system", "--to", "128G", "--label", "X"));
        Assert.Equal("discos.cli.confirm", Clave("shrink-system", "--to", "128G", "--create-fs", "ntfs"));
        Assert.Equal("discos.cli.confirm", Clave("shrink-system", "--to", "128G", "--create-fs", "ntfs", "--confirm", "borrar", "--confirm-serial", "S"));
        Assert.Equal("discos.cli.err.letra", Clave("shrink-system", "--to", "128G", "--create-fs", "ntfs", "--letter", "KK", "--confirm", "BORRAR", "--confirm-serial", "S"));
        Assert.Equal("cli.err.opcion", Clave("shrink-info", "--to", "1G"));
    }

    private static (int Code, string Out, string Err) Consola(Escenario e, ComandoPartAchicar c)
    {
        var o = new StringWriter(); var er = new StringWriter();
        var code = PartAchicar.Ejecutar(e.Svc, c, o, er, CancellationToken.None);
        return (code, o.ToString(), er.ToString());
    }

    [Fact]
    public void ShrinkInfoMuestraUsadoMinimoYLoQueLimita()
    {
        var e = new Escenario(_dir);
        var r = Consola(e, new ComandoPartAchicar(true));
        Assert.Equal(0, r.Code);
        Assert.Contains("Mínimo que admite Windows", r.Out);
        Assert.Contains("por encima de lo usado", r.Out);
        Assert.Contains("hiberfil.sys", r.Out);
        Assert.Contains("pagefile.sys", r.Out);
        Assert.Contains("instantáneas VSS", r.Out);
        Assert.DoesNotContain(e.Storage.Calls, c => c.StartsWith("ResizePartition"));
    }

    [Fact]
    public void ShrinkSystemSinParticionNuevaNoPideConfirmacion()
    {
        var e = new Escenario(_dir);
        e.Nuevo = 200 * GiB;
        var r = Consola(e, new ComandoPartAchicar(false, 200 * GiB));
        Assert.Equal(0, r.Code);
        Assert.Contains(e.Storage.Calls, c => c.StartsWith("ResizePartition"));
    }

    [Fact]
    public void ShrinkSystemConParticionNuevaPideBorrarYLaSerieDelDisco()
    {
        var e = new Escenario(_dir);
        e.Nuevo = 128 * GiB;
        var sin = Consola(e, new ComandoPartAchicar(false, 128 * GiB, VolumeFileSystem.Ntfs, "DATOS", 'E'));
        Assert.Equal(2, sin.Code);
        var mala = Consola(e, new ComandoPartAchicar(false, 128 * GiB, VolumeFileSystem.Ntfs, "DATOS", 'E', "BORRAR", "OTRA"));
        Assert.Equal(2, mala.Code);
        Assert.DoesNotContain(e.Storage.Calls, c => c.StartsWith("ResizePartition"));
        var bien = Consola(e, new ComandoPartAchicar(false, 128 * GiB, VolumeFileSystem.Ntfs, "DATOS", 'E', "BORRAR", "ser0"));
        Assert.Equal(0, bien.Code);
        Assert.Contains("CreatePartition", e.Storage.Calls);
    }
}
