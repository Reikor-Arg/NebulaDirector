// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App;
using NebulaDirector.App.Consola;
using NebulaDirector.App.Consola.Comandos;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Native;
using NebulaDirector.Core.Zfs;
using NebulaDirector.Tests.Clone;

namespace NebulaDirector.Tests.Zfs;

public class ZfsConsolaTests
{
    private static ComandoConsola Ok(params string[] a)
    {
        var r = ParserZfs.Parsear(a);
        Assert.NotNull(r.Comando);
        return r.Comando!;
    }
    private static string? Clave(params string[] a) => ParserZfs.Parsear(a).ClaveError;

    [Fact]
    public void SubcomandosSimples()
    {
        Assert.Equal(new ComandoZfsEstado(true), Ok());
        Assert.Equal(new ComandoZfsInstalar(), Ok("install"));
        Assert.Equal(new ComandoZfsEstado(), Ok("status"));
        Assert.Equal(new ComandoZfsPool("scrub", "tank"), Ok("scrub", "tank"));
        Assert.Equal(new ComandoZfsPool("export", "tank"), Ok("export", "tank"));
        Assert.Equal(new ComandoZfsPool("import", null), Ok("import"));
        Assert.Equal(new ComandoZfsPool("import", "tank"), Ok("import", "tank"));
        Assert.Equal(new ComandoZfsPool("import", "7202308475313835760"), Ok("import", "7202308475313835760"));
    }

    [Fact]
    public void CrearConTodasLasOpciones()
    {
        var c = (ComandoZfsCrear)Ok("create", "tank", "1:2", "2:1", "--layout", "RAIDZ1", "--letter=z:", "--confirm", "BORRAR", "--confirm-serial", "S1, S2");
        Assert.Equal("tank", c.Pool);
        Assert.Equal(new[] { (1, 2), (2, 1) }, c.Miembros);
        Assert.Equal(ZpoolLayout.RaidZ1, c.Layout);
        Assert.Equal('Z', c.Letra);
        Assert.Equal(new[] { "S1", "S2" }, c.Series);
    }

    [Fact]
    public void CrearPorDefectoEsStripe()
    {
        var c = (ComandoZfsCrear)Ok("create", "tank", "1:2", "--confirm", "ERASE", "--confirm-serial", "S1");
        Assert.Equal(ZpoolLayout.Stripe, c.Layout);
        Assert.Null(c.Letra);
    }

    [Fact]
    public void ErroresDeArgumentos()
    {
        Assert.Equal("zfs.cli.err.sub", Clave("foo"));
        Assert.Equal("cli.err.opcion", Clave("scrub", "tank", "--x"));
        Assert.Equal("cli.err.faltan", Clave("scrub"));
        Assert.Equal("cli.err.sobran", Clave("scrub", "a", "b"));
        Assert.Equal("zfs.err.nombre", Clave("scrub", "mirror"));
        Assert.Equal("zfs.err.nombre", Clave("import", "a;b"));
        Assert.Equal("cli.err.faltan", Clave("create", "tank"));
        Assert.Equal("zfs.cli.err.miembro", Clave("create", "tank", "1-2", "--confirm", "BORRAR", "--confirm-serial", "S"));
        Assert.Equal("zfs.cli.err.miembro", Clave("create", "tank", "1:0", "--confirm", "BORRAR", "--confirm-serial", "S"));
        Assert.Equal("zfs.cli.err.miembro.repetido", Clave("create", "tank", "1:2", "1:2", "--confirm", "BORRAR", "--confirm-serial", "S"));
        Assert.Equal("cli.err.valor", Clave("create", "tank", "1:2", "--layout", "raid5", "--confirm", "BORRAR", "--confirm-serial", "S"));
        Assert.Equal("cli.err.letra", Clave("create", "tank", "1:2", "--letter", "12", "--confirm", "BORRAR", "--confirm-serial", "S"));
    }

    [Theory]
    [InlineData("create tank 1:2")]
    [InlineData("create tank 1:2 --confirm borrar --confirm-serial S")]
    [InlineData("create tank 1:2 --confirm BORRAR")]
    [InlineData("destroy tank")]
    [InlineData("destroy tank --confirm BORRAR")]
    [InlineData("destroy tank --confirm-serial S")]
    public void LasDestructivasExigenConfirmacion(string linea) => Assert.Equal("zfs.cli.err.confirm", Clave(linea.Split(' ')));

    [Fact]
    public void ElParserGeneralDelegaEnZfsSoloCuandoSeRegistre()
    {
        // ArgumentosConsola todavía no llama a ParserZfs: lo hace el integrador con una línea.
        Assert.NotNull(ArgumentosConsola.Parsear(new[] { "disks" }).Comando);
    }

    // ---- ejecución con fakes ----

    private sealed class FakeZfs : IZfs
    {
        public List<ZpoolSpec> Created { get; } = new();
        public IReadOnlyList<ZpoolInfo> ListPools() => Array.Empty<ZpoolInfo>();
        public Task CreateAsync(ZpoolSpec spec, CancellationToken ct) { Created.Add(spec); return Task.CompletedTask; }
        public Task AddAsync(string pool, VdevTarget target, CancellationToken ct) => Task.CompletedTask;
        public Task RemoveAsync(string pool, VdevTarget target, CancellationToken ct) => Task.CompletedTask;
        public Task OnlineExpandAsync(string pool, VdevTarget target, CancellationToken ct) => Task.CompletedTask;
        public Task ScrubAsync(string pool, IProgressSink progress, CancellationToken ct) => Task.CompletedTask;
        public Task ExportAsync(string pool, CancellationToken ct) => Task.CompletedTask;
        public Task ImportAsync(string pool, CancellationToken ct) => Task.CompletedTask;
        public Task DestroyAsync(string pool, CancellationToken ct) => Task.CompletedTask;
    }

    private static (FakeEnumerator, DiskInfo, DiskInfo) Discos()
    {
        var p1 = new PartitionInfo(2, 16 * CloneFakes.MiB, 10 * CloneFakes.GiB, ClonePlanner_Basic, Guid.NewGuid(), null, false, null, "NTFS", null);
        var p2 = new PartitionInfo(2, 16 * CloneFakes.MiB, 10 * CloneFakes.GiB, ClonePlanner_Basic, Guid.NewGuid(), null, false, null, null, null);
        var a = CloneFakes.Disk(1, 20 * CloneFakes.GiB, PartitionStyleKind.Gpt, new[] { p1 }, serial: "SA");
        var b = CloneFakes.Disk(2, 20 * CloneFakes.GiB, PartitionStyleKind.Gpt, new[] { p2 }, serial: "SB");
        return (new FakeEnumerator(CloneFakes.SystemGpt(0), a, b), a, b);
    }
    private static readonly Guid ClonePlanner_Basic = new("ebd0a0a2-b9e5-4433-87c0-68b6b72699c7");

    private static int Crear(FakeEnumerator d, FakeZfs z, ComandoZfsCrear c, out string o, out string e, ZfsInstallState st = ZfsInstallState.Installed)
    {
        var so = new StringWriter(); var se = new StringWriter();
        var r = ZfsCrear.Ejecutar(d, new LayoutDeEnumerador(d), z, () => st, c, so, se, default);
        o = so.ToString(); e = se.ToString();
        return r;
    }

    [Fact]
    public void CrearAvisaSiLaLetraNoMonta()
    {
        var (d, _, _) = Discos(); var z = new FakeZfs();
        var c = new ComandoZfsCrear("tank", new[] { (1, 2) }, ZpoolLayout.Stripe, 'q', "BORRAR", new[] { "SA" });
        var so = new StringWriter();
        Assert.Equal(0, ZfsCrear.Ejecutar(d, new LayoutDeEnumerador(d), z, () => ZfsInstallState.Installed, c, so, new StringWriter(), default, _ => false));
        Assert.Contains("'tank'", so.ToString()); Assert.Contains("Q:", so.ToString());
        Assert.Single(z.Created);
        var so2 = new StringWriter();
        Assert.Equal(0, ZfsCrear.Ejecutar(d, new LayoutDeEnumerador(d), new FakeZfs(), () => ZfsInstallState.Installed, c, so2, new StringWriter(), default, _ => true));
        Assert.DoesNotContain("Q:", so2.ToString());
    }

    [Fact]
    public void CrearConLaSerieDeCadaDiscoCreaElPool()
    {
        var (d, _, _) = Discos(); var z = new FakeZfs();
        var c = new ComandoZfsCrear("tank", new[] { (1, 2), (2, 2) }, ZpoolLayout.Mirror, 'Z', "BORRAR", new[] { "sb", "SA" });
        Assert.Equal(0, Crear(d, z, c, out var o, out _));
        var spec = Assert.Single(z.Created);
        Assert.Equal(new ZpoolLayout[] { ZpoolLayout.Mirror }, new[] { spec.Layout });
        Assert.Equal(2, spec.Targets.Count);
        Assert.Equal('Z', spec.DriveLetter);
        Assert.True(spec.Lz4);
        Assert.Contains("tank", o);
    }

    [Fact]
    public void FaltaLaSerieDeUnDiscoNoCreaNada()
    {
        var (d, _, _) = Discos(); var z = new FakeZfs();
        var c = new ComandoZfsCrear("tank", new[] { (1, 2), (2, 2) }, ZpoolLayout.Mirror, null, "BORRAR", new[] { "SA" });
        Assert.Equal(2, Crear(d, z, c, out _, out var e));
        Assert.Empty(z.Created);
        Assert.Contains("SB", e);
    }

    [Fact]
    public void RechazaSistemaMbrInexistenteYSinOpenZfs()
    {
        var (d, _, _) = Discos(); var z = new FakeZfs();
        ComandoZfsCrear C(int dk, int pt) => new("tank", new[] { (dk, pt) }, ZpoolLayout.Stripe, null, "BORRAR", new[] { "SER0", "SA" });
        Assert.Equal(2, Crear(d, z, C(0, 3), out _, out var e1)); Assert.Contains("0", e1);
        Assert.Equal(2, Crear(d, z, C(9, 1), out _, out _));
        Assert.Equal(2, Crear(d, z, C(1, 7), out _, out _));
        Assert.Equal(2, Crear(d, z, C(1, 2), out _, out _, ZfsInstallState.NotInstalled));
        Assert.Equal(2, Crear(d, z, C(1, 2), out _, out _, ZfsInstallState.NeedsReboot));
        Assert.Empty(z.Created);
    }

    [Fact]
    public void ParticionSinGuidGptNoSePuedeUsar()
    {
        var mbr = CloneFakes.Disk(3, 10 * CloneFakes.GiB, PartitionStyleKind.Mbr, new[] { CloneFakes.MbrNtfs(1, 1 << 20, 1 << 30, null) }, serial: "SM");
        var z = new FakeZfs();
        Assert.Equal(2, Crear(new FakeEnumerator(mbr), z, new ComandoZfsCrear("tank", new[] { (3, 1) }, ZpoolLayout.Stripe, null, "BORRAR", new[] { "SM" }), out _, out var e));
        Assert.Empty(z.Created);
        Assert.False(string.IsNullOrWhiteSpace(e));
    }

    [Fact]
    public void DestroyPideLaSerieDeLosDiscosDelPool()
    {
        var (d, a, _) = Discos();
        var runner = new ScriptedRunner();
        var pa = a.Partitions[0].GptId!.Value;
        var lookup = new FakeLookup(); lookup.Set(pa, 1, 2);
        runner.Handler = args => args.StartsWith("list") ? new ProcessResult(0, "tank\t100\t1\t99\t-\t-\t0\t0\t1.00\tONLINE\t-\n\tHarddisk1Partition2\t100\t1\t99\t-\t-\t0\t0\t-\tONLINE\t-\n", "") : new ProcessResult(0, "", "");
        var cli = new ZpoolCli(runner, new FakeZfsRegistry(), new VdevResolver(lookup, DiskTexts.Keys), DiskTexts.Keys);

        string Run(ComandoZfsPool c, out int rc) { var so = new StringWriter(); var se = new StringWriter(); rc = ZfsPool.Ejecutar(d, cli, () => ZfsInstallState.Installed, c, so, se, default); return so + "|" + se; }

        Run(new ComandoZfsPool("destroy", "tank", "BORRAR", new[] { "SB" }), out var rc1);
        Assert.Equal(2, rc1);
        Assert.DoesNotContain(runner.Args, x => x.StartsWith("destroy"));

        Run(new ComandoZfsPool("destroy", "tank", "BORRAR", new[] { "sa" }), out var rc2);
        Assert.Equal(0, rc2);
        Assert.Contains("destroy -f tank", runner.Args);

        Run(new ComandoZfsPool("destroy", "otro", "BORRAR", new[] { "SA" }), out var rc3);
        Assert.Equal(2, rc3);
    }

    [Fact]
    public void ImportSinNombreListaLosImportables()
    {
        var (d, _, _) = Discos();
        var runner = new ScriptedRunner { Handler = _ => new ProcessResult(0, Fix.Read("sint-import-descubrimiento.txt"), "") };
        var cli = new ZpoolCli(runner, new FakeZfsRegistry(), new VdevResolver(new FakeLookup(), DiskTexts.Keys), DiskTexts.Keys);
        var so = new StringWriter();
        Assert.Equal(0, ZfsPool.Ejecutar(d, cli, () => ZfsInstallState.Installed, new ComandoZfsPool("import", null), so, new StringWriter(), default));
        Assert.Contains("7202308475313835760", so.ToString());
        Assert.Equal(new[] { "import" }, runner.Args);
    }

    [Fact]
    public void EstadoSinOpenZfsYConPools()
    {
        var so = new StringWriter();
        var runner = new ScriptedRunner();
        var cli = new ZpoolCli(runner, new FakeZfsRegistry(), new VdevResolver(new FakeLookup(), DiskTexts.Keys), DiskTexts.Keys);
        Assert.Equal(0, ZfsEstado.Ejecutar(ZfsInstallState.NotInstalled, new ZfsInstallInfo(false, null, null, false), cli, so, new StringWriter()));
        Assert.Empty(runner.Calls);
        Assert.Contains("zfs install", so.ToString());

        runner.Handler = a => new ProcessResult(0, a.StartsWith("list") ? Fix.Read("list-Hp.txt") + "\tHarddisk1Partition2\t100\t1\t99\t-\t-\t0\t0\t-\tONLINE\t-\n" : Fix.Read("v05-remove.txt"), "");
        so = new StringWriter();
        Assert.Equal(0, ZfsEstado.Ejecutar(ZfsInstallState.Installed, new ZfsInstallInfo(true, "2.4.4p1", @"C:\x\", true), cli, so, new StringWriter()));
        Assert.Contains("tank", so.ToString());
        Assert.Contains("ONLINE", so.ToString());
    }

    [Fact]
    public void InstalarDevuelveElResultado()
    {
        var ok = new FakeInstaller();
        Assert.Equal(0, ZfsInstalar.Ejecutar(ok, new StringWriter(), new StringWriter(), default));
        var mal = new FakeInstaller { Fail = true };
        var se = new StringWriter();
        Assert.Equal(2, ZfsInstalar.Ejecutar(mal, new StringWriter(), se, default));
        Assert.Contains("falló", se.ToString());
    }

    private sealed class FakeInstaller : IZfsInstaller
    {
        public bool Fail { get; set; }
        public ZfsInstallState GetState() => ZfsInstallState.Installed;
        public Task InstallAsync(IProgressSink progress, CancellationToken ct) => Fail ? throw new InvalidOperationException("falló") : Task.CompletedTask;
    }
}
