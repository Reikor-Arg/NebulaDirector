// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NebulaDirector.App.Consola;
using NebulaDirector.App.Consola.Comandos;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Raid;
using NebulaDirector.Tests.DiskOps;
using static NebulaDirector.Tests.Raid.RaidData;

namespace NebulaDirector.Tests.Raid;

public class ConsolaRaidTests
{
    private static ComandoConsola Ok(params string[] a)
    {
        var r = ParserRaid.Parsear(a);
        Assert.NotNull(r.Comando);
        return r.Comando!;
    }
    private static string? Clave(params string[] a) => ParserRaid.Parsear(a).ClaveError;

    // ------------------------------------------------------------ parser

    [Fact]
    public void ListarYAyuda()
    {
        Assert.Equal(new ComandoRaidListar(true), Ok());
        Assert.Equal(new ComandoRaidListar(false), Ok("list"));
        Assert.Equal("cli.err.sobran", Clave("list", "x"));
        Assert.Equal("raid.cli.err.sub", Clave("raid5"));
    }

    [Fact]
    public void CreateSpaceCompleto()
    {
        var c = (ComandoRaidOp)Ok("create-space", "datos", "1", "2", "--type", "mirror", "--size", "100G", "--thin",
            "--confirm", "BORRAR", "--confirm-serial", "A", "--confirm-serial=B");
        Assert.Equal("create-space", c.Sub);
        Assert.Equal("datos", c.Nombre);
        Assert.Equal(new[] { 1, 2 }, c.Discos);
        Assert.Equal(ResiliencyKind.Mirror, c.Tipo);
        Assert.Equal(100L << 30, c.Tamano);
        Assert.True(c.Delgado);
        Assert.Equal(new[] { "A", "B" }, c.Series);
        Assert.Equal("BORRAR", c.Confirmar);
    }

    [Theory]
    [InlineData("simple", ResiliencyKind.Simple)]
    [InlineData("MIRROR", ResiliencyKind.Mirror)]
    [InlineData("parity", ResiliencyKind.Parity)]
    public void TiposDeEspacio(string t, ResiliencyKind k) =>
        Assert.Equal(k, ((ComandoRaidOp)Ok("create-space", "x", "1", "--type", t, "--confirm", "ERASE", "--confirm-serial", "A")).Tipo);

    [Fact]
    public void ErroresDeCreateSpace()
    {
        string[] conf = { "--confirm", "BORRAR", "--confirm-serial", "A" };
        Assert.Equal("raid.cli.err.falta", Clave(new[] { "create-space", "x", "1" }.Concat(conf).ToArray()));
        Assert.Equal("raid.cli.err.tipo", Clave(new[] { "create-space", "x", "1", "--type", "raid5" }.Concat(conf).ToArray()));
        Assert.Equal("raid.cli.err.tamano", Clave(new[] { "create-space", "x", "1", "--type", "simple", "--size", "mucho" }.Concat(conf).ToArray()));
        Assert.Equal("cli.err.disco", Clave(new[] { "create-space", "x", "uno", "--type", "simple" }.Concat(conf).ToArray()));
        Assert.Equal("cli.err.faltan", Clave(new[] { "create-space", "x", "--type", "simple" }.Concat(conf).ToArray()));
        Assert.Equal("cli.err.opcion", Clave("create-space", "x", "1", "--type", "simple", "--zzz"));
    }

    [Fact]
    public void LasQueBorranExigenBorrarYSerie()
    {
        Assert.Equal("raid.cli.confirm", Clave("create-space", "x", "1", "--type", "simple"));
        Assert.Equal("raid.cli.confirm", Clave("create-space", "x", "1", "--type", "simple", "--confirm", "BORRAR"));
        Assert.Equal("raid.cli.confirm", Clave("create-space", "x", "1", "--type", "simple", "--confirm", "si", "--confirm-serial", "A"));
        Assert.Equal("raid.cli.confirm", Clave("delete-space", "x"));
        Assert.Equal("raid.cli.confirm", Clave("create-dynamic", "stripe", "1", "2"));
    }

    [Fact]
    public void DeleteSpaceYCreateDynamic()
    {
        var d = (ComandoRaidOp)Ok("delete-space", "datos", "--confirm", "BORRAR", "--confirm-serial", "A", "--confirm-serial", "B");
        Assert.Equal("datos", d.Nombre);
        Assert.Empty(d.Discos);
        Assert.Equal("cli.err.sobran", Clave("delete-space", "datos", "3", "--confirm", "BORRAR", "--confirm-serial", "A"));

        Assert.Equal(DynamicVolumeKind.Striped, ((ComandoRaidOp)Ok("create-dynamic", "stripe", "1", "2", "--confirm", "BORRAR", "--confirm-serial", "A")).Dinamico);
        Assert.Equal(DynamicVolumeKind.Mirrored, ((ComandoRaidOp)Ok("create-dynamic", "mirror", "1", "2", "--confirm", "BORRAR", "--confirm-serial", "A")).Dinamico);
        Assert.Equal(DynamicVolumeKind.Spanned, ((ComandoRaidOp)Ok("create-dynamic", "span", "1", "2", "--confirm", "BORRAR", "--confirm-serial", "A")).Dinamico);
        Assert.Equal(DynamicVolumeKind.Raid5, ((ComandoRaidOp)Ok("create-dynamic", "raid5", "1", "2", "3", "--confirm", "BORRAR", "--confirm-serial", "A")).Dinamico);
        Assert.Equal("raid.cli.err.dinamico", Clave("create-dynamic", "raid6", "1", "2", "--confirm", "BORRAR", "--confirm-serial", "A"));
        Assert.Equal("cli.err.faltan", Clave("create-dynamic", "stripe", "--confirm", "BORRAR", "--confirm-serial", "A"));
    }

    // ------------------------------------------------------------ ejecución con fakes

    private static ComandoRaidOp Cmd(string sub, string? nombre, int[] discos, string[] series, ResiliencyKind? tipo = null,
                                     DynamicVolumeKind? din = null, string? conf = "BORRAR") =>
        new(sub, nombre, discos, tipo, null, false, din, conf, series);

    private static (int Code, string Out, string Err) Run(IStorageSpaces sp, IDynamicDisks dd, IReadOnlyList<DiskInfo> discos,
                                                       ComandoRaidOp c, WindowsEditionKind ed = WindowsEditionKind.Professional)
    {
        var o = new StringWriter(); var e = new StringWriter();
        var code = RaidOp.Ejecutar(sp, dd, discos, ed, c, o, e, CancellationToken.None);
        return (code, o.ToString(), e.ToString());
    }

    private static IDynamicDisks Dyn(List<DiskInfo> discos, List<string[]> scripts) =>
        new DynamicDisks(DiskTexts.Keys, () => discos, _ => { }, l => { scripts.Add(l); return "ok"; }, () => WindowsEditionKind.Professional);

    [Fact]
    public void CreateSpaceConUnaSeriePorDisco()
    {
        var (s, api, disks, _) = Make(8, 12);
        var r = Run(s, Dyn(disks, new()), disks, Cmd("create-space", "datos", new[] { 1, 2 }, new[] { "ser2", "SER1" }, ResiliencyKind.Mirror));
        Assert.Equal(0, r.Code);
        Assert.Contains(api.Calls, c => c.StartsWith("CreatePool:datos:1,2"));
        Assert.Contains("datos", r.Out);
        Assert.Equal("", r.Err);
    }

    [Fact]
    public void CreateSpaceSinLaSerieDeUnDiscoNoCreaNada()
    {
        var (s, api, disks, _) = Make(8, 12);
        var r = Run(s, Dyn(disks, new()), disks, Cmd("create-space", "datos", new[] { 1, 2 }, new[] { "SER1" }, ResiliencyKind.Mirror));
        Assert.Equal(2, r.Code);
        Assert.Contains("SER2", r.Err);
        Assert.Empty(api.Calls);
    }

    [Fact]
    public void CreateSpaceConSerieAjenaNoCreaNada()
    {
        var (s, api, disks, _) = Make(8, 12);
        var r = Run(s, Dyn(disks, new()), disks, Cmd("create-space", "datos", new[] { 1, 2 }, new[] { "SER1", "SER2", "OTRA" }, ResiliencyKind.Mirror));
        Assert.Equal(2, r.Code);
        Assert.Contains("OTRA", r.Err);
        Assert.Empty(api.Calls);
    }

    [Fact]
    public void CreateSpaceRechazaDiscoInexistenteYPlanInvalido()
    {
        var (s, api, disks, _) = Make(8, 12);
        Assert.Equal(2, Run(s, Dyn(disks, new()), disks, Cmd("create-space", "datos", new[] { 1, 9 }, new[] { "SER1" }, ResiliencyKind.Mirror)).Code);
        var uno = Run(s, Dyn(disks, new()), disks, Cmd("create-space", "datos", new[] { 1 }, new[] { "SER1" }, ResiliencyKind.Mirror));
        Assert.Equal(2, uno.Code);
        Assert.NotEqual("", uno.Err);
        Assert.Empty(api.Calls);
    }

    [Fact]
    public async Task DeleteSpaceExigeLaSerieDeCadaMiembro()
    {
        var (s, api, disks, _) = Make(8, 12);
        await s.CreateSpaceAsync(new SpaceSpec("datos", ResiliencyKind.Mirror), disks, CancellationToken.None);
        api.Calls.Clear();

        var mal = Run(s, Dyn(disks, new()), disks, Cmd("delete-space", "datos", Array.Empty<int>(), new[] { "SER1" }));
        Assert.Equal(2, mal.Code);
        Assert.Empty(api.Calls);

        var ok = Run(s, Dyn(disks, new()), disks, Cmd("delete-space", "datos", Array.Empty<int>(), new[] { "SER1", "SER2" }));
        Assert.Equal(0, ok.Code);
        Assert.Equal(new[] { "DeleteVirtualDisk:datos:datos", "DeletePool:datos" }, api.Calls);

        Assert.Equal(2, Run(s, Dyn(disks, new()), disks, Cmd("delete-space", "nada", Array.Empty<int>(), new[] { "SER1" })).Code);
    }

    [Fact]
    public void CreateDynamicCorreElGuionSoloConSeriesYNoEnHome()
    {
        var (s, _, disks, _) = Make(8, 12);
        var scripts = new List<string[]>();
        var dd = Dyn(disks, scripts);

        Assert.Equal(2, Run(s, dd, disks, Cmd("create-dynamic", null, new[] { 1, 2 }, new[] { "SER1" }, din: DynamicVolumeKind.Striped)).Code);
        Assert.Empty(scripts);
        Assert.Equal(2, Run(s, dd, disks, Cmd("create-dynamic", null, new[] { 1, 2 }, new[] { "SER1", "SER2" }, din: DynamicVolumeKind.Striped), WindowsEditionKind.Core).Code);
        Assert.Empty(scripts);

        var ok = Run(s, dd, disks, Cmd("create-dynamic", null, new[] { 1, 2 }, new[] { "SER1", "SER2" }, din: DynamicVolumeKind.Striped));
        Assert.Equal(0, ok.Code);
        Assert.Equal(2, scripts.Count);   // convertir y listar, después crear el volumen
    }

    [Fact]
    public async Task ListarMuestraPoolsYDiscosDinamicos()
    {
        var (s, _, disks, _) = Make(8, 12);
        await s.CreateSpaceAsync(new SpaceSpec("datos", ResiliencyKind.Mirror), disks, CancellationToken.None);
        var layout = new FakeLayout
        {
            Disks = { DiskOpsData.DataDisk(5) },
            Facts = { DynamicDisks = { new DynamicDiskFact(7, "Disco dinamico X", "D7", 8L << 30, 512,
                new[] { new DynamicVolumeFact(@"\\?\Volume{a}\", "S", "rayado", "NTFS", 1000, 500, 1 << 20, 1 << 20) }) } },
        };
        var o = new StringWriter(); var e = new StringWriter();
        Assert.Equal(0, RaidListar.Ejecutar(s, layout, o, e));
        Assert.Contains("datos", o.ToString());
        Assert.Contains("Disco dinamico X", o.ToString());
        Assert.Equal("", e.ToString());

        var vacio = new StringWriter();
        Assert.Equal(0, RaidListar.Ejecutar(Make(1).Spaces, new FakeLayout(), vacio, e));
        Assert.NotEqual("", vacio.ToString());
    }

    // ------------------------------------------------------------ textos

    [Fact]
    public void TodaClaveRaidDelCoreExisteEnLosDosIdiomas()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "NebulaDirector.Core"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var src = Path.Combine(dir!.FullName, "src");
        var claves = Directory.EnumerateFiles(Path.Combine(src, "NebulaDirector.Core", "Raid"), "*.cs")
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), "\"(raid\\.[A-Za-z0-9.]+)\"").Select(m => m.Groups[1].Value))
            .Where(k => !k.EndsWith('.')).Distinct().ToList();
        claves.AddRange(new[] { "raid.dinamico.Spanned", "raid.dinamico.Striped", "raid.dinamico.Mirrored", "raid.dinamico.Raid5" });
        Assert.NotEmpty(claves);
        foreach (var archivo in new[] { "TextosRaid.resx", "TextosRaid.en.resx" })
        {
            var datos = XDocument.Load(Path.Combine(src, "NebulaDirector.App", "Recursos", archivo)).Root!.Elements("data").Select(x => x.Attribute("name")!.Value).ToHashSet();
            foreach (var k in claves) Assert.True(datos.Contains(k), $"{archivo} no tiene '{k}'");
        }
    }
}
