// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Consola;
using NebulaDirector.Core.Native;

namespace NebulaDirector.Tests.App;

public class PreguntasConsolaTests
{
    [Fact]
    public void ConYesResponderSiNoLeeLaEntrada()
    {
        var leyo = false;
        var r = AyudasConsola.Preguntar("¿Seguir?", true, true, () => { leyo = true; return null; });
        Assert.True(r);
        Assert.False(leyo);
    }

    [Fact]
    public void SinYesYEntradaRedirigidaNoPreguntaYLanza()
    {
        var leyo = false;
        Assert.Throws<PreguntaSinEntradaException>(() => AyudasConsola.Preguntar("¿Seguir?", false, true, () => { leyo = true; return "s"; }));
        Assert.False(leyo);
    }

    [Theory]
    [InlineData("s", true)]
    [InlineData("y", true)]
    [InlineData("n", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void ConEntradaInteractivaLeeLaRespuesta(string? linea, bool esperado) =>
        Assert.Equal(esperado, AyudasConsola.Preguntar("¿Seguir?", false, false, () => linea));

    [Theory]
    [InlineData("--yes")]
    [InlineData("-y")]
    [InlineData("--YES")]
    public void QuitarSiSacaLaOpcionDeCualquierLugar(string opcion)
    {
        var args = new[] { "copy", opcion, "D:\\", "F:\\" };
        Assert.True(ArgumentosConsola.QuitarSi(ref args));
        Assert.Equal(new[] { "copy", "D:\\", "F:\\" }, args);
        Assert.IsType<ComandoCopia>(ArgumentosConsola.Parsear(args).Comando);
    }

    [Fact]
    public void QuitarSiSinOpcionNoCambiaNada()
    {
        var args = new[] { "disks" };
        Assert.False(ArgumentosConsola.QuitarSi(ref args));
        Assert.Equal(new[] { "disks" }, args);
    }

    [Fact]
    public void YesNoReemplazaLasConfirmacionesDeBorrado()
    {
        var args = new[] { "clone", "1", "2", "--yes" };
        ArgumentosConsola.QuitarSi(ref args);
        Assert.Equal("cli.err.confirm", ArgumentosConsola.Parsear(args).ClaveError);
    }
}

public class NetFrameworkTests
{
    [Theory]
    [InlineData(394802, true)]    // 4.6.2 (Server 2016 de fábrica)
    [InlineData(461308, true)]    // 4.7.1
    [InlineData(461808, false)]   // 4.7.2
    [InlineData(461814, false)]
    [InlineData(528449, false)]   // 4.8
    [InlineData(533320, false)]   // 4.8.1
    [InlineData(0, false)]        // no se pudo leer: no se avisa
    public void Insuficiente(int release, bool esperado) => Assert.Equal(esperado, NetFramework.EsInsuficiente(release));

    [Fact]
    public void AvisoNombraLaVersionYLaUrl()
    {
        var t = ModoConsola.AvisoNetFramework(394802)!;
        Assert.Contains(NetFramework.NombreMinimo, t);
        Assert.Contains(NetFramework.UrlDescarga, t);
        Assert.Contains("394802", t);
        Assert.Null(ModoConsola.AvisoNetFramework(528449));
    }
}
