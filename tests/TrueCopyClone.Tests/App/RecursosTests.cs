using System.Text.RegularExpressions;
using System.Xml.Linq;
using TrueCopyClone.App;

namespace TrueCopyClone.Tests.App;

public class RecursosTests
{
    private static string CarpetaApp()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var c = Path.Combine(dir.FullName, "src", "TrueCopyClone.App");
            if (Directory.Exists(c)) return c;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("No se encontró src/TrueCopyClone.App");
    }

    private static Dictionary<string, string> Leer(string archivo) =>
        XDocument.Load(Path.Combine(CarpetaApp(), "Recursos", archivo)).Root!
            .Elements("data").ToDictionary(e => e.Attribute("name")!.Value, e => e.Element("value")!.Value);

    [Fact]
    public void LasClavesDeEsYEnSonLasMismas()
    {
        var es = Leer("Textos.resx");
        var en = Leer("Textos.en.resx");
        Assert.Empty(es.Keys.Except(en.Keys));
        Assert.Empty(en.Keys.Except(es.Keys));
    }

    [Fact]
    public void NingunTextoEstaVacio()
    {
        foreach (var archivo in new[] { "Textos.resx", "Textos.en.resx" })
            foreach (var (k, v) in Leer(archivo))
                Assert.False(string.IsNullOrWhiteSpace(v), $"{archivo}: '{k}' está vacío");
    }

    [Fact]
    public void LosMarcadoresDeFormatoCoinciden()
    {
        var es = Leer("Textos.resx");
        var en = Leer("Textos.en.resx");
        foreach (var k in es.Keys)
        {
            string[] M(string t) => Regex.Matches(t, @"\{(\d+)").Select(m => m.Groups[1].Value).Distinct().OrderBy(x => x).ToArray();
            Assert.True(M(es[k]).SequenceEqual(M(en[k])), $"'{k}': los {{n}} de es y en no coinciden");
        }
    }

    [Fact]
    public void TodaClaveUsadaEnElCodigoExiste()
    {
        var es = Leer("Textos.resx");
        var re = new Regex(@"(?:Textos\.)?(?:T|TOValor)\(\s*""([^""]+)""");
        var archivos = Directory.EnumerateFiles(CarpetaApp(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\"));
        var usadas = archivos.SelectMany(f => re.Matches(File.ReadAllText(f)).Select(m => (f, k: m.Groups[1].Value)))
            .Where(x => !x.k.EndsWith('.')).ToList();
        Assert.NotEmpty(usadas);
        foreach (var (f, k) in usadas)
            Assert.True(es.ContainsKey(k), $"{Path.GetFileName(f)} usa la clave '{k}' que no está en los .resx");
    }

    [Fact]
    public void LosGlosariosEnIngles()
    {
        var en = Leer("Textos.en.resx");
        Assert.Equal("Source", en["origen"]);
        Assert.Equal("Destination", en["destino"]);
        Assert.Equal("Copy", en["tab.copia"]);
        Assert.Equal("Clone", en["tab.clon"]);
        Assert.Equal("System clone", en["plan.tipo.sistema"]);
        Assert.Equal("Health check", en["salud.titulo"]);
        Assert.Equal("Conflict", en["conflicto.titulo"]);
        Assert.Equal("ERASE", en["palabra.borrar"]);
    }

    [Fact]
    public void ElRecursoCompiladoDevuelveCadaIdioma()
    {
        try
        {
            Textos.Establecer("es");
            Assert.Equal("Origen", Textos.T("origen"));
            Textos.Establecer("en");
            Assert.Equal("Source", Textos.T("origen"));
            Assert.Equal("ERASE", Textos.T("palabra.borrar"));
        }
        finally { Textos.Establecer("es"); }
    }

    [Fact]
    public void ConfigGuardaYRecuerdaElIdioma()
    {
        var ruta = Path.Combine(Path.GetTempPath(), "tcc-test-" + Guid.NewGuid().ToString("N"), "config.json");
        try
        {
            new ConfigApp { Idioma = "en" }.Guardar(ruta);
            Assert.Equal("en", ConfigApp.Cargar(ruta).Idioma);
            Assert.Null(ConfigApp.Cargar(ruta + ".noexiste").Idioma);
        }
        finally { try { Directory.Delete(Path.GetDirectoryName(ruta)!, true); } catch { } }
    }
}
