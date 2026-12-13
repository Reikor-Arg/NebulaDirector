// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Consola;
using NebulaDirector.App.Consola.Comandos;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.Tests.App;

public class ArgumentosConsolaTests
{
    private static T Cmd<T>(params string[] args) where T : ComandoConsola
    {
        var r = ArgumentosConsola.Parsear(args);
        Assert.Null(r.ClaveError);
        return Assert.IsType<T>(r.Comando);
    }

    private static string Error(params string[] args)
    {
        var r = ArgumentosConsola.Parsear(args);
        Assert.Null(r.Comando);
        return r.ClaveError!;
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("/?")]
    [InlineData("help")]
    public void Ayuda(string arg) => Cmd<ComandoAyuda>(arg);

    [Fact]
    public void SinArgumentosEsAyuda() => Cmd<ComandoAyuda>();

    [Fact]
    public void Disks() => Cmd<ComandoDiscos>("disks");

    [Fact]
    public void DisksConSobrantes() => Assert.Equal("cli.err.sobran", Error("disks", "x"));

    [Fact]
    public void Health() => Assert.Equal(3, Cmd<ComandoSalud>("health", "3").Disco);

    [Theory]
    [InlineData("x")]
    [InlineData("-1")]
    public void HealthDiscoInvalido(string d) => Assert.Equal("cli.err.disco", Error("health", d));

    [Fact]
    public void HealthSinDisco() => Assert.Equal("cli.err.faltan", Error("health"));

    [Fact]
    public void CopyPorDefecto()
    {
        var c = Cmd<ComandoCopia>("copy", @"D:\a", @"E:\b");
        Assert.Equal(@"D:\a", c.Origen);
        Assert.Equal(@"E:\b", c.Destino);
        Assert.Equal(ConflictMode.Ask, c.Conflictos);
        Assert.True(c.UsarInstantanea);
    }

    [Fact]
    public void CopyConOpciones()
    {
        var c = Cmd<ComandoCopia>("copy", "--conflicts", "auto", @"D:\a b", @"E:\b", "--no-snapshot");
        Assert.Equal(ConflictMode.Automatic, c.Conflictos);
        Assert.False(c.UsarInstantanea);
        Assert.Equal(@"D:\a b", c.Origen);
    }

    [Fact]
    public void CopyOpcionConIgual() =>
        Assert.Equal(ConflictMode.Automatic, Cmd<ComandoCopia>("copy", "a", "b", "--conflicts=AUTO").Conflictos);

    [Fact]
    public void CopyConflictosInvalido() => Assert.Equal("cli.err.valor", Error("copy", "a", "b", "--conflicts", "nunca"));

    [Fact]
    public void CopyFaltanRutas() => Assert.Equal("cli.err.faltan", Error("copy", "a"));

    [Fact]
    public void CopySobranRutas() => Assert.Equal("cli.err.sobran", Error("copy", "a", "b", "c"));

    [Fact]
    public void CopyOpcionDesconocida() => Assert.Equal("cli.err.opcion", Error("copy", "a", "b", "--rapido"));

    [Fact]
    public void CopyOpcionSinValor() => Assert.Equal("cli.err.valor", Error("copy", "a", "b", "--conflicts"));

    [Theory]
    [InlineData("BORRAR")]
    [InlineData("ERASE")]
    public void CloneConConfirmacion(string palabra)
    {
        var c = Cmd<ComandoClon>("clone", "1", "2", "--confirm", palabra, "--confirm-serial", " ab12 ");
        Assert.Equal("ab12", c.ConfirmarSerie);
        Assert.Equal(1, c.DiscoOrigen);
        Assert.Equal(2, c.DiscoDestino);
        Assert.Null(c.Convertir);
    }

    [Fact]
    public void CloneConvertir()
    {
        Assert.Equal(PartitionStyleKind.Mbr, Cmd<ComandoClon>("clone", "1", "2", "--convert", "mbr", "--confirm", "BORRAR", "--confirm-serial", "S").Convertir);
        Assert.Equal(PartitionStyleKind.Gpt, Cmd<ComandoClon>("clone", "1", "2", "--convert=GPT", "--confirm=BORRAR", "--confirm-serial=S").Convertir);
    }

    [Theory]
    [InlineData]                                   // sin --confirm-serial
    [InlineData("--confirm-serial", "   ")]
    [InlineData("--confirm-serial=")]
    public void CloneSinSerieSeRechaza(params string[] extra) =>
        Assert.Equal("cli.err.confirmserial", Error(new[] { "clone", "1", "2", "--confirm", "BORRAR" }.Concat(extra).ToArray()));

    [Fact]
    public void CloneSerieSinValor() => Assert.Equal("cli.err.valor", Error("clone", "1", "2", "--confirm", "BORRAR", "--confirm-serial"));

    [Fact]
    public void CloneSoloSerieSinConfirmSeRechaza() =>
        Assert.Equal("cli.err.confirm", Error("clone", "1", "2", "--confirm-serial", "S"));

    private static DiskInfo Disco(string? serial, string? uid) =>
        new(2, "Modelo", serial, 1000, 512, 512, PartitionStyleKind.Gpt, false, false, Array.Empty<PartitionInfo>(), uid);

    [Theory]
    [InlineData("S123ABC", "s123abc", true)]
    [InlineData("S123ABC", "  S123ABC  ", true)]
    [InlineData(" S123ABC ", "S123ABC", true)]
    [InlineData("S123ABC", "S123ABD", false)]
    [InlineData("S123ABC", "", false)]
    [InlineData("S123ABC", null, false)]
    public void SerieCoincide(string serial, string? dada, bool esperado) =>
        Assert.Equal(esperado, SerieDestino.Coincide(Disco(serial, "UID-1"), dada));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void SinSerieSeUsaUniqueId(string? serial)
    {
        var d = Disco(serial, "Ab-Cd");
        Assert.True(SerieDestino.UsaUniqueId(d));
        Assert.True(SerieDestino.Coincide(d, "ab-cd"));
        Assert.False(SerieDestino.Coincide(d, "S123"));
    }

    [Fact]
    public void SinSerieNiUniqueIdNuncaCoincide() => Assert.False(SerieDestino.Coincide(Disco(null, null), "x"));

    [Theory]
    [InlineData]                                   // sin --confirm
    [InlineData("--confirm", "borrar")]            // minúsculas: no vale
    [InlineData("--confirm", "SI")]
    [InlineData("--confirm")]
    public void CloneSinConfirmacionValidaSeRechaza(params string[] extra)
    {
        var r = ArgumentosConsola.Parsear(new[] { "clone", "1", "2" }.Concat(extra).ToArray());
        Assert.Null(r.Comando);
        Assert.NotNull(r.ClaveError);
    }

    [Fact]
    public void CloneConvertirInvalido() => Assert.Equal("cli.err.valor", Error("clone", "1", "2", "--convert", "raw", "--confirm", "BORRAR"));

    [Fact]
    public void CloneDiscoInvalido() => Assert.Equal("cli.err.disco", Error("clone", "a", "2", "--confirm", "BORRAR"));

    [Fact]
    public void ComandoDesconocido() => Assert.Equal("cli.err.desconocido", Error("hacer"));

    [Fact]
    public void Las_fallas_se_listan_con_su_motivo_hasta_20_y_se_avisa_cuantas_faltan()
    {
        var r = new Report { Operation = "Copia", Source = "a", Destination = "b" };
        r.Add(new ReportEntry("ok.txt", ReportStatus.Ok, null));
        for (int i = 0; i < 23; i++) r.Add(new ReportEntry($"f{i}.txt", ReportStatus.Failed, "Conflicto: en el Destino hay un enlace"));
        var l = NebulaDirector.App.Operaciones.Fallas(r);
        Assert.Equal(21, l.Count);
        Assert.Equal("f0.txt: Conflicto: en el Destino hay un enlace", l[0]);
        Assert.Contains("3", l[20]);
        Assert.Empty(NebulaDirector.App.Operaciones.Fallas(new Report { Operation = "Copia", Source = "a", Destination = "b" }));
    }

    [Fact]
    public void Surface() => Assert.Equal(2, Cmd<ComandoSuperficie>("surface", "2").Disco);

    [Theory]
    [InlineData("x")]
    [InlineData("-1")]
    public void SurfaceDiscoInvalido(string d) => Assert.Equal("cli.err.disco", Error("surface", d));

    [Fact]
    public void SurfaceSinDisco() => Assert.Equal("cli.err.faltan", Error("surface"));

    [Fact]
    public void SurfaceSobran() => Assert.Equal("cli.err.sobran", Error("surface", "1", "2"));

    [Theory]
    [InlineData("e", 'E', VolumeCheckMode.Scan, null)]
    [InlineData("D:", 'D', VolumeCheckMode.Scan, "--scan")]
    [InlineData("f", 'F', VolumeCheckMode.SpotFix, "--spotfix")]
    [InlineData("g", 'G', VolumeCheckMode.Fix, "--fix")]
    public void Chkdsk(string letra, char esperada, VolumeCheckMode modo, string? opcion)
    {
        var c = opcion is null ? Cmd<ComandoChequeo>("chkdsk", letra) : Cmd<ComandoChequeo>("chkdsk", letra, opcion);
        Assert.Equal(esperada, c.Letra);
        Assert.Equal(modo, c.Modo);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("ab")]
    public void ChkdskLetraInvalida(string l) => Assert.Equal("cli.err.letra", Error("chkdsk", l));

    [Fact]
    public void ChkdskSinLetra() => Assert.Equal("cli.err.faltan", Error("chkdsk"));

    [Fact]
    public void ChkdskSobran() => Assert.Equal("cli.err.sobran", Error("chkdsk", "c", "d"));

    [Fact]
    public void ChkdskDosModos() => Assert.Equal("cli.err.modos", Error("chkdsk", "c", "--fix", "--scan"));

    [Fact]
    public void PartSinSubcomandoEsAyudaDePart() => Assert.True(Cmd<ComandoPartListar>("part").Ayuda);

    [Fact]
    public void PartList() => Assert.False(Cmd<ComandoPartListar>("part", "list").Ayuda);

    [Fact]
    public void PartSubcomandoDesconocido() => Assert.Equal("discos.cli.err.sub", Error("part", "zzz"));

    [Fact]
    public void PartLetter()
    {
        var c = Cmd<ComandoPartOp>("part", "letter", "1", "2", "--letter", "x");
        Assert.Equal("letter", c.Sub);
        Assert.Equal(1, c.Disco);
        Assert.Equal(2, c.Particion);
    }
}
