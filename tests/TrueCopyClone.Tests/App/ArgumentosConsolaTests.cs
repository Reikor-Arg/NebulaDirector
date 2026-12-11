using TrueCopyClone.App.Consola;
using TrueCopyClone.Core.Contracts;

namespace TrueCopyClone.Tests.App;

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
        var c = Cmd<ComandoClon>("clone", "1", "2", "--confirm", palabra);
        Assert.Equal(1, c.DiscoOrigen);
        Assert.Equal(2, c.DiscoDestino);
        Assert.Null(c.Convertir);
    }

    [Fact]
    public void CloneConvertir()
    {
        Assert.Equal(PartitionStyleKind.Mbr, Cmd<ComandoClon>("clone", "1", "2", "--convert", "mbr", "--confirm", "BORRAR").Convertir);
        Assert.Equal(PartitionStyleKind.Gpt, Cmd<ComandoClon>("clone", "1", "2", "--convert=GPT", "--confirm=BORRAR").Convertir);
    }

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
}
