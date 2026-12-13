// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Clone;

namespace NebulaDirector.Tests.Clone;

public class DiskpartVdsTests
{
    [Theory]
    [InlineData(-2147023174, "", true)]
    [InlineData(1, "DiskPart has encountered an error: The remote procedure call failed.", true)]
    [InlineData(1, "DiskPart encountered an error starting the disk management services.", true)]
    [InlineData(1, "The specified disk is not valid.", false)]
    [InlineData(0, "", false)]
    public void ReconoceElFalloDeVds(int code, string salida, bool esperado) =>
        Assert.Equal(esperado, DiskTools.EsFalloVds(code, salida));

    private static (string? Salida, int Reinicios, int Llamadas, Exception? Error) Correr(params int[] codigos)
    {
        var cola = new Queue<int>(codigos); var reinicios = 0; var llamadas = 0;
        var viejo = DiskTools.ReiniciarVds;
        DiskTools.ReiniciarVds = () => reinicios++;
        try
        {
            var s = DiskTools.DiskpartConReintento(() => { llamadas++; var c = cola.Dequeue(); return (c, c == 0 ? "ok" : "The remote procedure call failed."); });
            return (s, reinicios, llamadas, null);
        }
        catch (Exception e) { return (null, reinicios, llamadas, e); }
        finally { DiskTools.ReiniciarVds = viejo; }
    }

    [Fact]
    public void ReintentaReiniciandoVdsYTerminaBien()
    {
        var r = Correr(-2147023174, 0);
        Assert.Equal("ok", r.Salida); Assert.Equal(1, r.Reinicios); Assert.Equal(2, r.Llamadas);
    }

    [Fact]
    public void SinFalloNoReinicia()
    {
        var r = Correr(0);
        Assert.Equal(0, r.Reinicios); Assert.Equal(1, r.Llamadas);
    }

    [Fact]
    public void SiVdsSigueCaidoLanzaTrasDosReintentos()
    {
        var r = Correr(-2147023174, -2147023174, -2147023174);
        Assert.IsType<IOException>(r.Error); Assert.Equal(2, r.Reinicios); Assert.Equal(3, r.Llamadas);
    }
}
