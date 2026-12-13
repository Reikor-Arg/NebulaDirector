// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using System.Resources;

namespace NebulaDirector.App;

/// <summary>Acceso a los textos visibles (.resx: es por defecto, en como idioma alternativo).</summary>
public static class Textos
{
    private static readonly ResourceManager Recursos = new("NebulaDirector.App.Textos", typeof(Textos).Assembly);

    /// <summary>Prefijo de la clave (lo anterior al primer punto) -> recurso propio. Si ahí no está la clave, se busca en Textos.resx.</summary>
    internal static readonly IReadOnlyDictionary<string, string> RecursosPorPrefijo = new Dictionary<string, string>
    {
        ["discos"] = "TextosDiscos",
        ["salud"] = "TextosSalud",
        ["zfs"] = "TextosZfs",
        ["raid"] = "TextosRaid",
        ["ui"] = "TextosUi",
        ["superficie"] = "TextosSuperficie",
        ["achicar"] = "TextosAchicar",
    };

    private static readonly Dictionary<string, ResourceManager> PorPrefijo = RecursosPorPrefijo.ToDictionary(
        kv => kv.Key, kv => new ResourceManager("NebulaDirector.App.Recursos." + kv.Value, typeof(Textos).Assembly));

    private static readonly List<(string Prefijo, ResourceManager Es, ResourceManager En)> Extras = new();

    /// <summary>Textos de un addon: se buscan después de los del programa para las claves con ese prefijo. Los recursos del addon son neutrales (uno por idioma).</summary>
    internal static void RegistrarRecursos(string prefijo, ResourceManager es, ResourceManager en)
    {
        lock (Extras) Extras.Add((prefijo, es, en));
    }

    private static string? Buscar(string clave)
    {
        var punto = clave.IndexOf('.');
        if (punto > 0)
        {
            var prefijo = clave[..punto];
            if (PorPrefijo.TryGetValue(prefijo, out var rm) && rm.GetString(clave, Cultura) is { } v) return v;
            (string Prefijo, ResourceManager Es, ResourceManager En)[] extras;
            lock (Extras) extras = Extras.ToArray();
            foreach (var e in extras)
                if (e.Prefijo == prefijo && (Idioma == "en" ? e.En : e.Es).GetString(clave, CultureInfo.InvariantCulture) is { } x) return x;
        }
        return Recursos.GetString(clave, Cultura);
    }

    public static readonly string[] IdiomasSoportados = { "es", "en" };

    public static CultureInfo Cultura { get; private set; } = CultureInfo.GetCultureInfo("es");

    public static string Idioma => Cultura.TwoLetterISOLanguageName;

    /// <summary>Idioma del sistema si es es/en; si no, inglés.</summary>
    public static string IdiomaDelSistema() =>
        CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == "es" ? "es" : "en";

    public static void Establecer(string codigo)
    {
        Cultura = CultureInfo.GetCultureInfo(codigo == "en" ? "en" : "es");
        NebulaDirector.Core.ByteFormat.Culture = Cultura;   // los planes que arma Core formatean los tamaños con el mismo idioma
        CultureInfo.DefaultThreadCurrentUICulture = Cultura;
        Thread.CurrentThread.CurrentUICulture = Cultura;
    }

    public static string T(string clave) => Buscar(clave) ?? $"!{clave}!";

    public static string T(string clave, params object?[] args) => string.Format(Cultura, T(clave), args);

    /// <summary>Texto si existe la clave; si no, el valor tal cual (para enums que podrían crecer).</summary>
    public static string TOValor(string clave, string valor) => Buscar(clave) ?? valor;
}
