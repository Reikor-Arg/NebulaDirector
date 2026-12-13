// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using System.Reflection;
using System.Resources;
using System.Security.Cryptography;
using NebulaDirector.App;
using NebulaDirector.App.Addons;
using NebulaDirector.App.Consola;

namespace NebulaDirector.Tests.App;

/// <summary>Un recurso de textos hecho a mano para las pruebas.</summary>
internal sealed class TextosFalsos : ResourceManager
{
    private readonly Dictionary<string, string> _d;
    public TextosFalsos(Dictionary<string, string> d) { _d = d; }
    public override string? GetString(string name, CultureInfo? culture) => _d.GetValueOrDefault(name);
}

internal sealed record ComandoFalso(string Arg) : ComandoConsola;

internal sealed class AddonFalsoBueno : INebulaAddon
{
    public int ContractVersion => 1;
    public string Id => "falso";
    public void Registrar(IAnfitrion host)
    {
        host.RegistrarComando<ComandoFalso>("falso", args => new(new ComandoFalso(string.Join(' ', args))), (s, c, ct) => 42);
        host.RegistrarVista(new VistaAddon("vista-falsa", "ui.barra.falsa", "x", _ => throw new NotSupportedException()));
        host.RegistrarAccionAsistente(new AccionAsistenteAddon("accion-falsa", "ui.accion.falsa", "x", _ => Task.CompletedTask));
        host.RegistrarAyuda(() => "  NebulaDirector falso   comando de prueba");
        host.RegistrarArranque(() => Task.CompletedTask);
        host.RegistrarTextos("fakeaddon", new TextosFalsos(new() { ["fakeaddon.hola"] = "Hola" }), new TextosFalsos(new() { ["fakeaddon.hola"] = "Hello" }));
    }
}

internal sealed class AddonFalsoOtraVersion : INebulaAddon
{
    public int ContractVersion => 2;
    public string Id => "falso2";
    public void Registrar(IAnfitrion host) => host.RegistrarComando<ComandoFalso>("falso2", _ => new(new ComandoFalso("")), (s, c, ct) => 0);
}

internal sealed class AddonFalsoQueFalla : INebulaAddon
{
    public int ContractVersion => 1;
    public string Id => "falla";
    public void Registrar(IAnfitrion host)
    {
        host.RegistrarComando<ComandoFalso>("falla", _ => new(new ComandoFalso("")), (s, c, ct) => 0);
        host.RegistrarVista(new VistaAddon("v", "k", "g", _ => throw new NotSupportedException()));
        throw new InvalidOperationException("se rompió");
    }
}

[Collection("Textos")]
public class CargadorAddonsTests
{
    private static readonly byte[] Bytes = { 1, 2, 3, 4, 5 };
    private static string Hash(byte[] b) => Convert.ToHexString(SHA256.HashData(b));
    private static string Pins(byte[] b) => $"{CargadorAddons.NombreDll}={Hash(b)}";
    private static readonly string Carpeta = @"C:\falso";

    private static Anfitrion Host() => new(new Servicios(null!, null!, null!, null!, null!));

    private static (bool Ok, Anfitrion Host, List<string> Log) Cargar(Type tipo, byte[]? archivo, string? pins)
    {
        var host = Host();
        var log = new List<string>();
        var ok = CargadorAddons.Cargar(host, Carpeta, _ => archivo, pins, log.Add, _ => typeof(CargadorAddonsTests).Assembly, t => t == tipo);
        return (ok, host, log);
    }

    [Fact]
    public void SinLaDllNoCargaNadaNiRompeNiLoguea()
    {
        var (ok, host, log) = Cargar(typeof(AddonFalsoBueno), null, Pins(Bytes));
        Assert.False(ok);
        Assert.Empty(log);
        Assert.Empty(host.Vistas);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Otra.dll=ABCD")]
    public void SinPinsParaLaDllNoCargaAunqueEstePresente(string? pins)
    {
        var (ok, host, log) = Cargar(typeof(AddonFalsoBueno), Bytes, pins);
        Assert.False(ok);
        Assert.Single(log);
        Assert.Empty(host.Vistas);
        Assert.Null(host.Parsear("falso", []));
    }

    [Fact]
    public void ConUnHashIncorrectoRechaza()
    {
        var alterado = (byte[])Bytes.Clone(); alterado[2] ^= 0xFF;
        var (ok, host, log) = Cargar(typeof(AddonFalsoBueno), alterado, Pins(Bytes));
        Assert.False(ok);
        Assert.Contains("hash", Assert.Single(log));
        Assert.Null(host.Parsear("falso", []));
    }

    [Fact]
    public void ConOtraVersionDeContratoRechaza()
    {
        var (ok, host, log) = Cargar(typeof(AddonFalsoOtraVersion), Bytes, Pins(Bytes));
        Assert.False(ok);
        Assert.Contains("contrato", Assert.Single(log));
        Assert.Null(host.Parsear("falso2", []));
    }

    [Fact]
    public void SiElAddonLanzaAlRegistrarseNoQuedaNadaRegistrado()
    {
        var (ok, host, log) = Cargar(typeof(AddonFalsoQueFalla), Bytes, Pins(Bytes));
        Assert.False(ok);
        Assert.Contains("se rompió", Assert.Single(log));
        Assert.Empty(host.Vistas);
        Assert.Null(host.Parsear("falla", []));
    }

    [Fact]
    public void ConUnAddonFalsoSeRegistranComandoVistaAccionAyudaYTextos()
    {
        var (ok, host, log) = Cargar(typeof(AddonFalsoBueno), Bytes, Pins(Bytes));
        Assert.True(ok);
        Assert.Empty(log);
        Assert.Equal("vista-falsa", Assert.Single(host.Vistas).Id);
        Assert.Equal("accion-falsa", Assert.Single(host.Acciones).Id);
        Assert.Single(host.Arranque);
        Assert.Equal(["  NebulaDirector falso   comando de prueba"], host.LineasDeAyuda());

        var r = host.Parsear("falso", ["a", "b"]);
        Assert.Equal(new ComandoFalso("a b"), r!.Comando);
        Assert.Equal(42, host.Ejecutar(host.Servicios, r.Comando!, CancellationToken.None));

        try
        {
            Textos.Establecer("es"); Assert.Equal("Hola", Textos.T("fakeaddon.hola"));
            Textos.Establecer("en"); Assert.Equal("Hello", Textos.T("fakeaddon.hola"));
        }
        finally { Textos.Establecer("es"); }
    }

    [Fact]
    public void LaConsolaUsaLosComandosDelAddonYLaAyudaLosListaAntesDeHelp()
    {
        var anterior = Anfitrion.Actual;
        try
        {
            var (ok, host, _) = Cargar(typeof(AddonFalsoBueno), Bytes, Pins(Bytes));
            Assert.True(ok);
            Anfitrion.Actual = host;
            var r = ArgumentosConsola.Parsear(["falso", "x"]);
            Assert.Equal(new ComandoFalso("x"), r.Comando);
            Assert.Equal(42, RegistroComandos.Ejecutar(host.Servicios, r.Comando!, CancellationToken.None));

            var lineas = NebulaDirector.App.Consola.Comandos.Ayuda.Texto(host).Replace("\r\n", "\n").Split('\n').ToList();
            var iFalso = lineas.FindIndex(l => l.Contains("NebulaDirector falso"));
            var iHelp = lineas.FindIndex(l => l.TrimStart().StartsWith("NebulaDirector --help"));
            Assert.True(iFalso > 0 && iFalso < iHelp);
        }
        finally { Anfitrion.Actual = anterior; }
    }

    [Fact]
    public void ParsearPinsToleraBasuraYNoDistingueMayusculasEnElNombre()
    {
        var d = CargadorAddons.ParsearPins(" NebulaDirector.Addon.dll=AB12 ; ; sin-igual ; =x ; Otra.dll= ; Dep.dll=CD34 ");
        Assert.Equal(2, d.Count);
        Assert.Equal("AB12", d["nebuladirector.addon.dll"]);
        Assert.Equal("CD34", d["Dep.dll"]);
        Assert.Empty(CargadorAddons.ParsearPins(null));
    }

    [Fact]
    public void UnaDependenciaSoloSeCargaSiEstaFijadaYCoincideElHash()
    {
        var log = new List<string>();
        var pins = CargadorAddons.ParsearPins($"{CargadorAddons.NombreDll}={Hash(Bytes)};Dep.dll={Hash(Bytes)}");
        byte[]? Leer(string ruta) => Bytes;
        // No está en los pins: ni se lee.
        Assert.Null(CargadorAddons.ResolverDependencia(new AssemblyName("Otra"), Carpeta, Leer, pins, log.Add));
        // Es el propio addon: no se resuelve por acá.
        Assert.Null(CargadorAddons.ResolverDependencia(new AssemblyName("NebulaDirector.Addon"), Carpeta, Leer, pins, log.Add));
        Assert.Empty(log);
        // Está fijada pero el archivo no tiene ese hash.
        var alterado = (byte[])Bytes.Clone(); alterado[0] ^= 0xFF;
        Assert.Null(CargadorAddons.ResolverDependencia(new AssemblyName("Dep"), Carpeta, _ => alterado, pins, log.Add));
        Assert.Contains("Dep.dll", Assert.Single(log));
        // Fijada y el archivo no existe.
        Assert.Null(CargadorAddons.ResolverDependencia(new AssemblyName("Dep"), Carpeta, _ => null, pins, log.Add));
    }
}
