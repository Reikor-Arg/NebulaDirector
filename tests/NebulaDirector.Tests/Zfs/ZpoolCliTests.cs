// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Native;
using NebulaDirector.Core.Zfs;
using NebulaDirector.Tests.Clone;

namespace NebulaDirector.Tests.Zfs;

public class ZpoolCliTests
{
    private const string Zpool = @"C:\Program Files\OpenZFS On Windows\zpool.exe";

    private sealed class Ctx
    {
        public ScriptedRunner Runner = new();
        public FakeZfsRegistry Reg = new();
        public FakeLookup Lookup = new();
        public int Delays;
        public ZpoolCli Cli;
        public Ctx(string? known = null)
        {
            Cli = new ZpoolCli(Runner, Reg, new VdevResolver(Lookup, DiskTexts.Keys), DiskTexts.Keys, (d, ct) => { Delays++; ct.ThrowIfCancellationRequested(); return Task.CompletedTask; },
                new ZfsKnownPools(known ?? Path.Combine(Path.GetTempPath(), "nd-pools-nada-" + Guid.NewGuid().ToString("N") + ".txt")));
        }

        public VdevTarget Target(int disk, int part, bool boot = false)
        {
            var g = Guid.NewGuid();
            Lookup.Set(g, disk, part);
            return new VdevTarget(CloneFakes.Disk(disk, 100 * CloneFakes.GiB, PartitionStyleKind.Gpt, Array.Empty<PartitionInfo>(), boot: boot, system: boot), g);
        }
    }

    private sealed class Sink : IProgressSink
    {
        public List<ProgressInfo> Reports { get; } = new();
        public List<string> Logs { get; } = new();
        public void Report(ProgressInfo p) => Reports.Add(p);
        public void Log(NebulaDirector.Core.Contracts.LogLevel level, string m) => Logs.Add(m);
    }

    private static string Fail(Func<Task> f) => Assert.ThrowsAsync<InvalidOperationException>(f).GetAwaiter().GetResult().Message;

    [Fact]
    public async Task CreateStripeConLosParametrosValidados()
    {
        var c = new Ctx(); var t = c.Target(1, 2);
        await c.Cli.CreateAsync(new ZpoolSpec("tank", ZpoolLayout.Stripe, new[] { t }, true, 12, 'z'), default);
        var call = Assert.Single(c.Runner.Calls);
        Assert.Equal(Zpool, call.Exe);
        Assert.Equal("create -o ashift=12 -O compression=lz4 -O casesensitivity=insensitive -O normalization=formD -O atime=off -O driveletter=Z tank Harddisk1Partition2", call.Args);
    }

    [Theory]
    [InlineData(ZpoolLayout.Mirror, "mirror ")]
    [InlineData(ZpoolLayout.RaidZ1, "raidz1 ")]
    [InlineData(ZpoolLayout.RaidZ2, "raidz2 ")]
    [InlineData(ZpoolLayout.RaidZ3, "raidz3 ")]
    public async Task CreateConDisposicion(ZpoolLayout l, string palabra)
    {
        var c = new Ctx();
        var ts = new[] { c.Target(1, 2), c.Target(2, 2), c.Target(3, 2), c.Target(4, 2) };
        await c.Cli.CreateAsync(new ZpoolSpec("datos", l, ts), default);
        Assert.Equal("create -o ashift=12 -O compression=lz4 -O casesensitivity=insensitive -O normalization=formD -O atime=off datos " + palabra +
                     "Harddisk1Partition2 Harddisk2Partition2 Harddisk3Partition2 Harddisk4Partition2", c.Runner.Calls[0].Args);
    }

    [Fact]
    public void CreateValidaAntesDeTocarNada()
    {
        var c = new Ctx();
        var uno = c.Target(1, 2);
        Assert.StartsWith("zfs.err.pocosdiscos|Mirror|2", Fail(() => c.Cli.CreateAsync(new ZpoolSpec("tank", ZpoolLayout.Mirror, new[] { uno }), default)));
        Assert.StartsWith("zfs.err.repetidos", Fail(() => c.Cli.CreateAsync(new ZpoolSpec("tank", ZpoolLayout.Mirror, new[] { uno, uno }), default)));
        var sis = c.Target(0, 3, boot: true);
        Assert.StartsWith("zfs.err.sistema", Fail(() => c.Cli.CreateAsync(new ZpoolSpec("tank", ZpoolLayout.Stripe, new[] { sis }), default)));
        Assert.StartsWith("zfs.err.nombre", Fail(() => c.Cli.CreateAsync(new ZpoolSpec("mirror", ZpoolLayout.Stripe, new[] { uno }), default)));
        Assert.StartsWith("zfs.err.ashift", Fail(() => c.Cli.CreateAsync(new ZpoolSpec("tank", ZpoolLayout.Stripe, new[] { uno }, true, 20), default)));
        Assert.StartsWith("zfs.err.letra", Fail(() => c.Cli.CreateAsync(new ZpoolSpec("tank", ZpoolLayout.Stripe, new[] { uno }, true, 12, '1'), default)));
        var fantasma = new VdevTarget(uno.Disk, Guid.NewGuid());
        Assert.StartsWith("zfs.err.vdev.noexiste", Fail(() => c.Cli.CreateAsync(new ZpoolSpec("tank", ZpoolLayout.Stripe, new[] { fantasma }), default)));
        Assert.StartsWith("zfs.err.vdev.singuid", Fail(() => c.Cli.CreateAsync(new ZpoolSpec("tank", ZpoolLayout.Stripe, new[] { uno with { PartitionGptId = Guid.Empty } }), default)));
        Assert.Empty(c.Runner.Calls);
    }

    [Fact]
    public void GuidRepetidoEnDosDiscosSeRechaza()
    {
        var c = new Ctx(); var t = c.Target(1, 2);
        c.Lookup.Map[t.PartitionGptId] = new() { (1, 2), (5, 2) };
        Assert.StartsWith("zfs.err.vdev.repetido", Fail(() => c.Cli.CreateAsync(new ZpoolSpec("tank", ZpoolLayout.Stripe, new[] { t }), default)));
    }

    [Fact]
    public void SinOpenZfsNoHaceNada()
    {
        var c = new Ctx(); c.Reg.Info = new ZfsInstallInfo(false, null, null, false);
        Assert.Empty(c.Cli.ListPools());
        Assert.StartsWith("zfs.err.noinstalado", Fail(() => c.Cli.ExportAsync("tank", default)));
        Assert.Empty(c.Runner.Calls);
    }

    [Fact]
    public void ErrorDeZpoolSaleConElTexto()
    {
        var c = new Ctx(); c.Runner.Handler = _ => new ProcessResult(1, "", "cannot create 'tank': pool already exists\n");
        var m = Fail(() => c.Cli.ExportAsync("tank", default));
        Assert.Equal("zfs.err.cmd|export|1|cannot create 'tank': pool already exists", m);
    }

    [Fact]
    public async Task ElAvisoDeMountpointEnStderrNoEsError()
    {
        var c = new Ctx(); c.Runner.Handler = _ => new ProcessResult(0, "", "sending mountpoint: '\\??\\z:'\n");
        await c.Cli.ImportAsync("tank", default);
        Assert.Equal("import tank", c.Runner.Calls[0].Args);
    }

    [Fact]
    public void ListPoolsConLayouts()
    {
        var c = new Ctx();
        c.Runner.Handler = _ => new ProcessResult(0, Fix.Read("sint-list-v-mirror.txt") + Fix.Read("v05-remove.txt").Split('\n').First(l => l.StartsWith("tank\t")) + "\n", "");
        var l = c.Cli.ListPools();
        Assert.Equal("list -v -Hp", c.Runner.Calls[0].Args);
        Assert.Equal(2, l.Count);
        Assert.Equal(new ZpoolInfo("tank", "ONLINE", 12884901888, 1048576, ZpoolLayout.Mirror, new[] { "Harddisk1Partition2", "Harddisk2Partition2" }), l[0], new InfoCmp());
    }

    private sealed class InfoCmp : IEqualityComparer<ZpoolInfo>
    {
        public bool Equals(ZpoolInfo? a, ZpoolInfo? b) => a!.Name == b!.Name && a.Health == b.Health && a.SizeBytes == b.SizeBytes && a.AllocatedBytes == b.AllocatedBytes
            && a.Layout == b.Layout && a.Vdevs.SequenceEqual(b.Vdevs);
        public int GetHashCode(ZpoolInfo o) => o.Name.GetHashCode();
    }

    [Fact]
    public void ListPoolsSinPools()
    {
        var c = new Ctx(); c.Runner.Handler = _ => new ProcessResult(1, "", "no pools available\n");
        Assert.Empty(c.Cli.ListPools());
        c.Runner.Handler = _ => new ProcessResult(0, "", "");
        Assert.Empty(c.Cli.ListPools());
    }

    [Fact]
    public async Task AddUsaElNombreSimple()
    {
        var c = new Ctx(); var t = c.Target(0, 2);
        await c.Cli.AddAsync("tank", t, default);
        Assert.Equal(new[] { "status -P tank", "add tank Harddisk0Partition2" }, c.Runner.Args);
        Assert.StartsWith("zfs.err.sistema", Fail(() => c.Cli.AddAsync("tank", c.Target(9, 1, boot: true), default)));
    }

    [Fact]
    public async Task RemoveEsperaLaEvacuacionYComprueba()
    {
        var c = new Ctx(); var t = c.Target(1, 2);
        int status = 0;
        c.Runner.Handler = a =>
        {
            if (!a.StartsWith("status")) return new ProcessResult(0, "", "");
            // el primero es el de antes (el vdev sigue en el pool, sin remove en curso); después la evacuación en curso y por fin lista
            return new ProcessResult(0, ++status == 1 ? Fix.Read("v05-add.txt") : status < 4 ? Fix.Read("sint-status-remove-en-curso.txt") : Fix.Read("v05-remove.txt"), "");
        };
        await c.Cli.RemoveAsync("tank", t, default);
        Assert.Equal("remove tank //?/Harddisk1Partition2", c.Runner.Calls[1].Args);
        Assert.Equal(4, c.Runner.Calls.Count(x => x.Args.StartsWith("status -P tank")));
        Assert.Equal(2, c.Delays);
    }

    // ---- retomar: los comandos no se repiten si ya se hicieron ----

    [Fact]
    public async Task AddNoSeRepiteSiElVdevYaEstaEnElPool()
    {
        var c = new Ctx(); var t = c.Target(0, 2);
        c.Runner.Handler = a => new ProcessResult(0, a.StartsWith("status") ? Fix.Read("v05-add.txt") : "", "");   // Harddisk0Partition2 ya es hoja
        await c.Cli.AddAsync("tank", t, default);
        Assert.Equal(new[] { "status -P tank" }, c.Runner.Args);
    }

    [Fact]
    public async Task RemoveConLaEvacuacionEnCursoSoloEspera()
    {
        var c = new Ctx(); var t = c.Target(1, 2);
        int status = 0;
        c.Runner.Handler = a => new ProcessResult(0, a.StartsWith("status") ? (++status < 3 ? Fix.Read("sint-status-remove-en-curso.txt") : Fix.Read("v05-remove.txt")) : "", "");
        await c.Cli.RemoveAsync("tank", t, default);
        Assert.DoesNotContain(c.Runner.Args, a => a.StartsWith("remove"));
        Assert.Equal(1, c.Delays);
    }

    [Fact]
    public async Task RemoveDeUnVdevQueYaNoEsHojaSeDaPorHecho()
    {
        var c = new Ctx(); var t = c.Target(1, 2);                      // v05-remove: solo queda Harddisk0Partition2
        c.Runner.Handler = a => new ProcessResult(0, a.StartsWith("status") ? Fix.Read("v05-remove.txt") : "", "");
        await c.Cli.RemoveAsync("tank", t, default);
        Assert.Equal(new[] { "status -P tank" }, c.Runner.Args);
    }

    [Fact]
    public async Task ScrubYaEnCursoNoLanzaOtroYSoloEspera()
    {
        var c = new Ctx(); var sink = new Sink();
        int status = 0;
        var fin = Fix.Read("v05-scrub.txt").Replace("21:14:39 2026", "21:30:00 2026");
        c.Runner.Handler = a => new ProcessResult(0, a.StartsWith("status") ? (++status < 3 ? Fix.Read("sint-status-scrub-en-curso.txt") : fin) : "", "");
        await c.Cli.ScrubAsync("tank", sink, default);
        Assert.DoesNotContain(c.Runner.Args, a => a.StartsWith("scrub"));
        Assert.Contains(sink.Logs, l => l.StartsWith("zfs.scrub.ok"));
    }

    // ---- import persistente ----

    private static string TmpFile() => Path.Combine(Path.GetTempPath(), "nd-pools-" + Guid.NewGuid().ToString("N") + ".txt");

    [Fact]
    public async Task PersistPoneElCachefileYAnotaElPool()
    {
        var f = TmpFile();
        try
        {
            var c = new Ctx(f);
            await c.Cli.PersistAsync("tank", default);
            Assert.Equal(new[] { "set cachefile= tank" }, c.Runner.Args);
            Assert.Equal(new[] { "tank" }, new ZfsKnownPools(f).Read());
            await c.Cli.PersistAsync("tank", default);                      // sin repetidos
            Assert.Single(new ZfsKnownPools(f).Read());
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public async Task ImportKnownImportaSoloLosConocidosQueFaltan()
    {
        var f = TmpFile();
        try
        {
            var k = new ZfsKnownPools(f);
            k.Remember("tank"); k.Remember("datos"); k.Remember("viejo");
            var c = new Ctx(f);
            c.Runner.Handler = a =>
            {
                if (a.StartsWith("list")) return new ProcessResult(0, Fix.Read("list-v-Hp-single.txt"), "");   // importado: tank
                if (a == "import") return new ProcessResult(0, Fix.Read("sint-import-descubrimiento.txt"), "");
                return new ProcessResult(0, "", "");
            };
            var hechos = await c.Cli.ImportKnownPoolsAsync(default);
            Assert.Equal(new[] { "datos" }, hechos);                         // tank ya estaba importado y viejo no aparece entre los importables
            Assert.Contains("import datos", c.Runner.Args);
            Assert.DoesNotContain("import tank", c.Runner.Args);
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public void LaListaDeConocidosIgnoraNombresInvalidos()
    {
        var f = TmpFile();
        try
        {
            File.WriteAllLines(f, new[] { "tank", "-f evil", "mirror", "a b", "datos2" });
            Assert.Equal(new[] { "tank", "datos2" }, new ZfsKnownPools(f).Read());
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public async Task DestroyOlvidaElPool()
    {
        var f = TmpFile();
        try
        {
            new ZfsKnownPools(f).Remember("tank");
            await new Ctx(f).Cli.DestroyAsync("tank", default);
            Assert.Empty(new ZfsKnownPools(f).Read());
        }
        finally { File.Delete(f); }
    }

    // ---- el vdev tiene que estar en el disco del plan ----

    [Fact]
    public void ElVdevEnOtroDiscoQueElDelPlanSeRechaza()
    {
        var c = new Ctx(); var t = c.Target(1, 2);
        c.Lookup.Set(t.PartitionGptId, 4, 2);                               // el GUID apareció en el disco 4
        Assert.StartsWith("zfs.err.vdev.otrodisco|", Fail(() => c.Cli.AddAsync("tank", t, default)));
        Assert.Empty(c.Runner.Calls);
    }

    [Fact]
    public void ElVdevSeRevalidaConLaIdentidadDelDiscoAntesDeCadaComando()
    {
        var lookup = new FakeLookup();
        var g = Guid.NewGuid(); lookup.Set(g, 1, 2);
        var vistos = new List<int>();
        var r = new VdevResolver(lookup, DiskTexts.Keys, d => { vistos.Add(d.Number); if (d.Serial == "MAL") throw new InvalidOperationException("disco.cambio"); });
        var bien = new VdevTarget(CloneFakes.Disk(1, 100 * CloneFakes.GiB, PartitionStyleKind.Gpt, Array.Empty<PartitionInfo>()), g);
        Assert.Equal("Harddisk1Partition2", r.Resolve(bien));
        Assert.Equal(new[] { 1 }, vistos);
        var mal = new VdevTarget(bien.Disk with { Serial = "MAL" }, g);
        Assert.Throws<InvalidOperationException>(() => r.Resolve(mal));
    }

    [Fact]
    public void RemoveFallaSiElVdevSigueEnElPool()
    {
        var c = new Ctx(); var t = c.Target(1, 2);
        c.Runner.Handler = a => new ProcessResult(0, a.StartsWith("status") ? Fix.Read("v05-add.txt") : "", "");
        Assert.StartsWith("zfs.err.remove.sigue|//?/Harddisk1Partition2", Fail(() => c.Cli.RemoveAsync("tank", t, default)));
    }

    [Fact]
    public async Task OnlineExpandHaceExportImportYDespuesOnlineConElNombreNuevo()
    {
        var c = new Ctx(); var t = c.Target(3, 2);
        int llamadasAlResolver = -1;
        c.Lookup.OnCall = () => llamadasAlResolver = c.Runner.Calls.Count;
        await c.Cli.OnlineExpandAsync("tank", t, default);
        Assert.Equal(new[] { "export tank", "import tank", "online -e tank //?/Harddisk3Partition2" }, c.Runner.Args);
        Assert.Equal(2, llamadasAlResolver); // se resolvió DESPUÉS del import
    }

    [Fact]
    public async Task ScrubEsperaYReportaElPorcentaje()
    {
        var c = new Ctx(); var sink = new Sink();
        int status = 0;
        var fin = Fix.Read("v05-scrub.txt").Replace("21:14:39 2026", "21:30:00 2026");
        c.Runner.Handler = a =>
        {
            if (!a.StartsWith("status")) return new ProcessResult(0, "", "");
            status++;
            return new ProcessResult(0, status == 1 ? Fix.Read("v05-scrub.txt") : status < 4 ? Fix.Read("sint-status-scrub-en-curso.txt") : fin, "");
        };
        await c.Cli.ScrubAsync("tank", sink, default);
        Assert.Equal(new[] { "status tank", "scrub tank", "status tank", "status tank", "status tank" }, c.Runner.Args);
        Assert.Contains(sink.Reports, r => r.BytesDone == 275 && r.BytesTotal == 1000);
        Assert.Equal(1000, sink.Reports.Last().BytesDone);
        Assert.Contains(sink.Logs, l => l.StartsWith("zfs.scrub.ok"));
    }

    [Fact]
    public void ScrubTerminadoConErroresEsFalla()
    {
        var c = new Ctx();
        int status = 0;
        c.Runner.Handler = a => !a.StartsWith("status") ? new ProcessResult(0, "", "")
            : new ProcessResult(0, ++status == 1 ? Fix.Read("v05-scrub.txt") : Fix.Read("sint-status-degradado-errores.txt"), "");
        Assert.StartsWith("zfs.err.scrub.errores|tank|3", Fail(() => c.Cli.ScrubAsync("tank", new Sink(), default)));
    }

    [Fact]
    public void ScrubViejoNoSeTomaPorElNuevo()
    {
        // Siempre el mismo resultado anterior y nunca "en curso": el scrub no arrancó.
        var c = new Ctx();
        c.Runner.Handler = a => new ProcessResult(0, a.StartsWith("status") ? Fix.Read("v05-scrub.txt") : "", "");
        Assert.StartsWith("zfs.err.scrub.noempezo|tank", Fail(() => c.Cli.ScrubAsync("tank", new Sink(), default)));
        Assert.Equal(4, c.Delays);
    }

    [Fact]
    public async Task CancelarElScrubLoFrena()
    {
        var c = new Ctx(); var cts = new CancellationTokenSource();
        int status = 0;
        c.Runner.Handler = a =>
        {
            if (a.StartsWith("status") && ++status == 2) cts.Cancel();
            return new ProcessResult(0, a.StartsWith("status") ? (status == 1 ? Fix.Read("v05-scrub.txt") : Fix.Read("sint-status-scrub-en-curso.txt")) : "", "");
        };
        await Assert.ThrowsAsync<OperationCanceledException>(() => c.Cli.ScrubAsync("tank", new Sink(), cts.Token));
        Assert.Equal("scrub -s tank", c.Runner.Calls.Last().Args);
    }

    [Fact]
    public async Task ExportImportDestroyConIdNumerico()
    {
        var c = new Ctx();
        await c.Cli.ExportAsync("tank", default);
        await c.Cli.ImportAsync("7202308475313835760", default);
        await c.Cli.DestroyAsync("tank", default);
        Assert.Equal(new[] { "export tank", "import 7202308475313835760", "destroy -f tank" }, c.Runner.Args);
    }

    [Theory]
    [InlineData("tank; calc")]
    [InlineData("-f")]
    [InlineData("mirror")]
    [InlineData("raidz2")]
    [InlineData("1tank")]
    [InlineData("")]
    [InlineData("a b")]
    public void NombresInvalidosNoLlegandAZpool(string nombre)
    {
        var c = new Ctx();
        Assert.False(ZpoolCli.IsValidPoolName(nombre));
        Assert.StartsWith("zfs.err.nombre", Fail(() => c.Cli.DestroyAsync(nombre, default)));
        Assert.StartsWith("zfs.err.nombre", Fail(() => c.Cli.ImportAsync(nombre.Length == 0 ? "x y" : nombre, default)));
        Assert.Empty(c.Runner.Calls);
    }

    [Fact]
    public void DescubrimientoDeImportables()
    {
        var c = new Ctx();
        c.Runner.Handler = _ => new ProcessResult(0, Fix.Read("sint-import-descubrimiento.txt"), "");
        Assert.Equal(2, c.Cli.DiscoverImportable().Count);
        Assert.Equal("import", c.Runner.Calls[0].Args);
        c.Runner.Handler = _ => new ProcessResult(1, "", Fix.Read("import-ninguno.txt"));
        Assert.Empty(c.Cli.DiscoverImportable());
    }

    [Fact]
    public void SiempreConRutaAbsolutaDeInstallLocation()
    {
        var c = new Ctx(); c.Reg.Info = new ZfsInstallInfo(true, "2.4.4p1", @"D:\Otro lugar\OpenZFS", true);
        c.Cli.GetStatus("tank");
        Assert.Equal(@"D:\Otro lugar\OpenZFS\zpool.exe", c.Runner.Calls[0].Exe);
    }
}
