// SPDX-License-Identifier: GPL-3.0-or-later
using System.Xml.Linq;
using NebulaDirector.App;

namespace NebulaDirector.Tests.Surface;

[Collection("Textos")]
public class TextosSuperficieTests
{
    private static Dictionary<string, string> Leer(string archivo)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "NebulaDirector.App"))) dir = dir.Parent;
        return XDocument.Load(Path.Combine(dir!.FullName, "src", "NebulaDirector.App", "Recursos", archivo)).Root!
            .Elements("data").ToDictionary(e => e.Attribute("name")!.Value, e => e.Element("value")!.Value);
    }

    [Fact]
    public void EsYEnTienenLasMismasClavesConElPrefijo()
    {
        var es = Leer("TextosSuperficie.resx"); var en = Leer("TextosSuperficie.en.resx");
        Assert.Equal(es.Keys.OrderBy(x => x), en.Keys.OrderBy(x => x));
        Assert.All(es.Keys, k => Assert.StartsWith("superficie.", k));
    }

    [Fact]
    public void ElMecanismoDePrefijosLasEncuentra()
    {
        try
        {
            Textos.Establecer("es");
            Assert.Equal("Prueba de superficie", Textos.T("superficie.titulo"));
            Textos.Establecer("en");
            Assert.Equal("Surface test", Textos.T("superficie.titulo"));
            Assert.Equal("chkdsk: no problems found.", Textos.T("superficie.chk.Clean"));
        }
        finally { Textos.Establecer("es"); }
    }
}
