// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NebulaDirector.App.Consola;
using NebulaDirector.App.Consola.Comandos;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using static NebulaDirector.Tests.DiskOps.DiskOpsData;

namespace NebulaDirector.Tests.DiskOps;

public class ConsolaPartTests
{
    private static ComandoConsola Ok(params string[] a)
    {
        var r = ParserPart.Parsear(a);
        Assert.NotNull(r.Comando);
        return r.Comando!;
    }
    private static string? Clave(params string[] a) => ParserPart.Parsear(a).ClaveError;

    [Fact]
    public void TamanosConSufijo()
    {
        Assert.Equal(1024L, TamanosConsola.Parsear("1K"));
        Assert.Equal(100L << 30, TamanosConsola.Parsear("100g"));
        Assert.Equal(512L << 20, TamanosConsola.Parsear("512MiB"));
        Assert.Equal(1L << 40, TamanosConsola.Parsear("1T"));
        Assert.Equal(12345L, TamanosConsola.Parsear("12345"));
        Assert.Equal(1536L << 20, TamanosConsola.Parsear("1.5G"));
        Assert.Null(TamanosConsola.Parsear("abc"));
        Assert.Null(TamanosConsola.Parsear("-5G"));
        Assert.Null(TamanosConsola.Parsear(""));
        Assert.Null(TamanosConsola.Parsear("0"));
    }

    [Fact]
    public void ListarYAyuda()
    {
        Assert.Equal(new ComandoPartListar(), Ok("list"));
        Assert.Equal(new ComandoPartListar(true), Ok());
        Assert.Equal("cli.err.sobran", Clave("list", "3"));
    }

    [Fact]
    public void CrearConTodasLasOpciones()
    {
        var c = (ComandoPartOp)Ok("create", "2", "--offset", "1M", "--length=10G", "--fs", "exfat", "--label", "DATOS", "--letter", "k:");
        Assert.Equal(("create", 2, MiB, 10L << 30, VolumeFileSystem.ExFat, "DATOS", 'K'), (c.Sub, c.Disco, c.Offset, c.Largo, c.Fs, c.Etiqueta, c.Letra));
    }

    [Fact]
    public void LasQueBorranExigenConfirmacionYSerie()
    {
        Assert.Equal("discos.cli.confirm", Clave("delete", "2", "1"));
        Assert.Equal("discos.cli.confirm", Clave("delete", "2", "1", "--confirm", "borrar", "--confirm-serial", "X"));
        Assert.Equal("discos.cli.confirm", Clave("clean", "2", "--confirm", "BORRAR"));
        Assert.Equal("discos.cli.confirm", Clave("format", "2", "1", "--fs", "ntfs"));
        var c = (ComandoPartOp)Ok("format", "2", "1", "--fs", "ntfs", "--confirm", "ERASE", "--confirm-serial", " S1 ", "--full", "--devdrive");
        Assert.True(c.Completo && c.DevDrive);
        Assert.Equal("S1", c.Serie);
    }

    [Fact]
    public void ErroresDeUso()
    {
        Assert.Equal("discos.cli.err.sub", Clave("explotar"));
        Assert.Equal("cli.err.faltan", Clave("delete", "2"));
        Assert.Equal("cli.err.disco", Clave("active", "x", "1"));
        Assert.Equal("cli.err.opcion", Clave("label", "2", "1", "--nada", "x"));
        Assert.Equal("discos.cli.err.fs", Clave("format", "2", "1", "--fs", "ext4", "--confirm", "BORRAR", "--confirm-serial", "S"));
        Assert.Equal("discos.cli.err.falta", Clave("format", "2", "1", "--confirm", "BORRAR", "--confirm-serial", "S"));
        Assert.Equal("discos.cli.err.tamano", Clave("resize", "2", "1", "--size", "mucho"));
        Assert.Equal("discos.cli.err.estilo", Clave("init", "2", "--style", "raw"));
        Assert.Equal("discos.cli.err.letraoquitar", Clave("letter", "2", "1"));
        Assert.Equal("discos.cli.err.letraoquitar", Clave("letter", "2", "1", "--letter", "K", "--remove"));
        Assert.Equal("discos.cli.err.letra", Clave("letter", "2", "1", "--letter", "KK"));
        Assert.True(((ComandoPartOp)Ok("letter", "2", "1", "--remove")).QuitarLetra);
    }

    // ------------------------------------------------------------ ejecución con fakes

    private sealed class FakeOps : IDiskOps
    {
        public List<DiskOpRequest> Planned { get; } = new();
        public int Applied { get; private set; }
        public bool Destructive { get; set; }
        public string? AbortarCon { get; set; }
        public DiskOpPlan Plan(DiskOpRequest request)
        {
            Planned.Add(request);
            return new DiskOpPlan(request, "resumen", new[] { "paso" }, new[] { "aviso" }, Destructive);
        }
        public Task<Report> ApplyAsync(DiskOpPlan plan, IProgressSink progress, CancellationToken ct)
        {
            Applied++;
            var rep = new Report { Operation = "x", Source = "", Destination = "" };
            if (AbortarCon is not null)
            {
                rep.Aborted = true; rep.AbortReason = AbortarCon;
                rep.Add(new ReportEntry("resumen", ReportStatus.Failed, AbortarCon));
            }
            return Task.FromResult(rep);
        }
    }

    private static (int Code, string Out, string Err, FakeOps Ops) Run(ComandoPartOp c, bool destructive, DiskInfo? disk = null)
    {
        var layout = new FakeLayout { Disks = { disk ?? DataDisk() } };
        var ops = new FakeOps { Destructive = destructive };
        var o = new StringWriter(); var e = new StringWriter();
        var code = PartOp.Ejecutar(layout, ops, c, o, e, CancellationToken.None);
        return (code, o.ToString(), e.ToString(), ops);
    }

    [Fact]
    public void DestructivaConSerieEquivocadaNoAplica()
    {
        var c = (ComandoPartOp)Ok("delete", "5", "1", "--confirm", "BORRAR", "--confirm-serial", "OTRA");
        var r = Run(c, destructive: true);
        Assert.Equal(2, r.Code);
        Assert.Equal(0, r.Ops.Applied);
        Assert.False(string.IsNullOrWhiteSpace(r.Err));
    }

    [Fact]
    public void DestructivaConLaSerieCorrectaAplica()
    {
        var c = (ComandoPartOp)Ok("delete", "5", "1", "--confirm", "BORRAR", "--confirm-serial", "ser5");   // sin distinguir mayúsculas
        var r = Run(c, destructive: true);
        Assert.Equal(0, r.Code);
        Assert.Equal(1, r.Ops.Applied);
        var req = Assert.IsType<DeletePartition>(r.Ops.Planned.Single());
        Assert.Equal(1, req.Partition.Number);
        Assert.Contains("resumen", r.Out);
    }

    [Fact]
    public void NoDestructivaNoPideConfirmacion()
    {
        var c = (ComandoPartOp)Ok("label", "5", "1", "--label", "HOLA");
        var r = Run(c, destructive: false);
        Assert.Equal(0, r.Code);
        Assert.Equal(1, r.Ops.Applied);
        Assert.Equal("HOLA", Assert.IsType<ChangeLabel>(r.Ops.Planned.Single()).Label);
    }

    [Fact]
    public void DiscoOParticionInexistente()
    {
        Assert.Equal(2, Run((ComandoPartOp)Ok("label", "9", "1", "--label", "X"), false).Code);
        var r = Run((ComandoPartOp)Ok("label", "5", "7", "--label", "X"), false);
        Assert.Equal(2, r.Code);
        Assert.Empty(r.Ops.Planned);
    }

    [Fact]
    public void CrearSinOffsetUsaElPrimerHuecoYTodoSuLargo()
    {
        var r = Run((ComandoPartOp)Ok("create", "5", "--fs", "ntfs"), false);
        var req = Assert.IsType<CreatePartition>(r.Ops.Planned.Single());
        Assert.Equal(30 * GiB + MiB, req.Offset);
        Assert.Equal(100 * GiB - MiB - (30 * GiB + MiB), req.Length);
        // Con tamaño, ese tamaño en el primer hueco que entra.
        var r2 = Run((ComandoPartOp)Ok("create", "5", "--length", "5G"), false);
        Assert.Equal(5 * GiB, Assert.IsType<CreatePartition>(r2.Ops.Planned.Single()).Length);
        // Si no hay hueco que entre, avisa.
        var r3 = Run((ComandoPartOp)Ok("create", "5", "--length", "500G"), false);
        Assert.Equal(2, r3.Code);
    }

    [Fact]
    public void UnaOperacionAbortadaMuestraElMotivoUnaSolaVez()
    {
        var layout = new FakeLayout { Disks = { DataDisk() } };
        var ops = new FakeOps { AbortarCon = "MOTIVO-UNICO" };
        var o = new StringWriter(); var e = new StringWriter();
        var code = PartOp.Ejecutar(layout, ops, (ComandoPartOp)Ok("active", "5", "1"), o, e, CancellationToken.None);
        Assert.Equal(2, code);
        Assert.Equal(1, Regex.Matches(o.ToString() + e.ToString(), "MOTIVO-UNICO").Count);
    }

    [Fact]
    public void ElPlanQueRechazaDevuelve2ConElMensaje()
    {
        var layout = new FakeLayout { Disks = { DataDisk(0, boot: true) } };
        var planner = new DiskOpsPlanner(layout, DiskTexts.Keys, WindowsEditionKind.Professional);
        var ops = new DiskOpsService(planner, new DiskOpsExecutor(new FakeStorage(), planner, layout, new FakeRunner(), DiskTexts.Keys));
        var o = new StringWriter(); var e = new StringWriter();
        var code = PartOp.Ejecutar(layout, ops, (ComandoPartOp)Ok("clean", "0", "--confirm", "BORRAR", "--confirm-serial", "SER0"), o, e, CancellationToken.None);
        Assert.Equal(2, code);
        Assert.StartsWith("discos.err.sistema", e.ToString());
    }

    [Fact]
    public void ListarMuestraDiscosParticionesYHuecos()
    {
        var o = new StringWriter();
        PartListar.Escribir(LayoutBuilder.Build(new[] { DataDisk() }, new LayoutFacts()), o);
        var txt = o.ToString();
        Assert.Equal(4, txt.TrimEnd().Split('\n').Length);   // disco, 2 particiones y 1 hueco (sin depender del idioma)
        Assert.Contains((MiB).ToString(), txt);
        Assert.Contains((30 * GiB + MiB).ToString(), txt);
    }

    // ------------------------------------------------------------ textos

    [Fact]
    public void TodaClaveDeDiscosUsadaEnCoreYEnLaConsolaExisteEnLosDosIdiomas()
    {
        var raiz = AppContext.BaseDirectory;
        var dir = new DirectoryInfo(raiz);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "NebulaDirector.Core"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var src = Path.Combine(dir!.FullName, "src");
        HashSet<string> Claves(string archivo) => XDocument.Load(Path.Combine(src, "NebulaDirector.App", "Recursos", archivo)).Root!
            .Elements("data").Select(e => e.Attribute("name")!.Value).ToHashSet();
        var es = Claves("TextosDiscos.resx"); var en = Claves("TextosDiscos.en.resx");

        var re = new Regex(@"\b(?:_t|T)\(\s*""(discos\.[a-z0-9.]+)""");
        var archivos = Directory.EnumerateFiles(Path.Combine(src, "NebulaDirector.Core", "DiskOps"), "*.cs")
            .Concat(Directory.EnumerateFiles(Path.Combine(src, "NebulaDirector.App", "Consola", "Comandos"), "Part*.cs"));
        var usadas = archivos.SelectMany(f => re.Matches(File.ReadAllText(f)).Select(m => (f, k: m.Groups[1].Value))).ToList();
        Assert.True(usadas.Count > 50);
        foreach (var (f, k) in usadas)
        {
            Assert.True(es.Contains(k), $"{Path.GetFileName(f)}: falta '{k}' en TextosDiscos.resx");
            Assert.True(en.Contains(k), $"{Path.GetFileName(f)}: falta '{k}' en TextosDiscos.en.resx");
        }
    }
}
