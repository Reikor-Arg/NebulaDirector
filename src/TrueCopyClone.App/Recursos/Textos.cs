using System.Globalization;
using System.Resources;

namespace TrueCopyClone.App;

/// <summary>Acceso a los textos visibles (.resx: es por defecto, en como idioma alternativo).</summary>
public static class Textos
{
    private static readonly ResourceManager Recursos = new("TrueCopyClone.App.Textos", typeof(Textos).Assembly);

    public static readonly string[] IdiomasSoportados = { "es", "en" };

    public static CultureInfo Cultura { get; private set; } = CultureInfo.GetCultureInfo("es");

    public static string Idioma => Cultura.TwoLetterISOLanguageName;

    /// <summary>Idioma del sistema si es es/en; si no, inglés.</summary>
    public static string IdiomaDelSistema() =>
        CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == "es" ? "es" : "en";

    public static void Establecer(string codigo)
    {
        Cultura = CultureInfo.GetCultureInfo(codigo == "en" ? "en" : "es");
        CultureInfo.DefaultThreadCurrentUICulture = Cultura;
        Thread.CurrentThread.CurrentUICulture = Cultura;
    }

    public static string T(string clave) => Recursos.GetString(clave, Cultura) ?? $"!{clave}!";

    public static string T(string clave, params object?[] args) => string.Format(Cultura, T(clave), args);

    /// <summary>Texto si existe la clave; si no, el valor tal cual (para enums que podrían crecer).</summary>
    public static string TOValor(string clave, string valor) => Recursos.GetString(clave, Cultura) ?? valor;
}
