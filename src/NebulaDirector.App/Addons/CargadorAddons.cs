// SPDX-License-Identifier: GPL-3.0-or-later
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;

namespace NebulaDirector.App.Addons;

/// <summary>
/// Carga NebulaDirector.Addon.dll solo si su SHA-256 coincide con el que se fijó al compilar el programa (AssemblyMetadata "AddonPins").
/// Se leen los bytes una vez, se verifica el hash y se carga ESE mismo arreglo. La carpeta es la del .exe (nunca el directorio actual ni el PATH).
/// Cualquier falla deja el motivo en arranque.log y el programa sigue sin addon.
/// </summary>
internal static class CargadorAddons
{
    public const string NombreDll = "NebulaDirector.Addon.dll";
    public const int VersionContrato = 1;
    public const string ClavePins = "AddonPins";

    /// <summary>Los pins que el compilador dejó en el ensamblado ("archivo.dll=hex;archivo2.dll=hex"); null si no hay.</summary>
    public static string? PinsDelEnsamblado() =>
        typeof(CargadorAddons).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == ClavePins)?.Value;

    /// <summary>Carga con la carpeta del .exe y los pins del ensamblado. Nunca lanza.</summary>
    public static void CargarDeDisco(Anfitrion host)
    {
        string? carpeta = null;
        try { carpeta = Path.GetDirectoryName(Environment.ProcessPath); } catch (Exception) { /* sin carpeta no hay addon */ }
        if (string.IsNullOrEmpty(carpeta)) return;
        Cargar(host, carpeta, LeerArchivo, PinsDelEnsamblado(), Arranque.Registrar);
    }

    private static byte[]? LeerArchivo(string ruta)
    {
        try { return File.Exists(ruta) ? File.ReadAllBytes(ruta) : null; }
        catch (Exception) { return null; }
    }

    internal static Dictionary<string, string> ParsearPins(string? pins)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(pins)) return d;
        foreach (var par in pins.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var i = par.IndexOf('=');
            if (i <= 0 || i == par.Length - 1) continue;
            d[par[..i].Trim()] = par[(i + 1)..].Trim();
        }
        return d;
    }

    private static bool Coincide(byte[] bytes, string hexEsperado) =>
        string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), hexEsperado, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Devuelve true si el addon quedó cargado y registrado en <paramref name="host"/>. Los parámetros se inyectan para poder probarlo:
    /// <paramref name="leer"/> lee un archivo (null si no existe), <paramref name="cargarBytes"/> carga un ensamblado desde los bytes
    /// y <paramref name="filtroTipo"/> acota qué tipo se toma como addon (solo lo usan las pruebas).
    /// </summary>
    internal static bool Cargar(Anfitrion host, string carpeta, Func<string, byte[]?> leer, string? pins, Action<string> log,
                                Func<byte[], Assembly>? cargarBytes = null, Func<Type, bool>? filtroTipo = null)
    {
        Func<AssemblyLoadContext, AssemblyName, Assembly?>? resolver = null;
        var ok = false;
        try
        {
            var bytes = leer(Path.Combine(carpeta, NombreDll));
            if (bytes is null) return false;   // sin DLL no hay addon: es lo normal

            var tabla = ParsearPins(pins);
            if (!tabla.TryGetValue(NombreDll, out var esperado)) { log($"addon rechazado: {NombreDll} está pero este programa no trae su hash fijado."); return false; }
            if (!Coincide(bytes, esperado)) { log($"addon rechazado: el hash de {NombreDll} no coincide con el fijado."); return false; }

            // Las dependencias del addon (p. ej. una biblioteca de criptografía) se resuelven solo si están en los pins y con el hash correcto.
            resolver = (_, nombre) => ResolverDependencia(nombre, carpeta, leer, tabla, log);
            AssemblyLoadContext.Default.Resolving += resolver;

            var ensamblado = (cargarBytes ?? Assembly.Load)(bytes);
            var tipos = ensamblado.GetTypes().Where(t => t is { IsAbstract: false, IsInterface: false } && typeof(INebulaAddon).IsAssignableFrom(t) && (filtroTipo?.Invoke(t) ?? true)).ToList();
            if (tipos.Count != 1) { log($"addon rechazado: se esperaba un solo tipo INebulaAddon y hay {tipos.Count}."); return false; }

            var addon = (INebulaAddon)Activator.CreateInstance(tipos[0], nonPublic: true)!;
            if (addon.ContractVersion != VersionContrato) { log($"addon rechazado: versión de contrato {addon.ContractVersion}, se necesita {VersionContrato}."); return false; }

            var staging = new Anfitrion(host.Servicios);
            try { addon.Registrar(staging); }
            catch (Exception e) { log($"addon rechazado: {addon.Id} falló al registrarse: {e.Message}"); return false; }
            host.Absorber(staging);
            ok = true;
            return true;
        }
        catch (Exception e) { log("addon rechazado: " + e.Message); return false; }
        finally { if (!ok && resolver is not null) AssemblyLoadContext.Default.Resolving -= resolver; }
    }

    internal static Assembly? ResolverDependencia(AssemblyName nombre, string carpeta, Func<string, byte[]?> leer, Dictionary<string, string> pins, Action<string> log)
    {
        var archivo = nombre.Name + ".dll";
        if (string.Equals(archivo, NombreDll, StringComparison.OrdinalIgnoreCase) || !pins.TryGetValue(archivo, out var esperado)) return null;
        try
        {
            var bytes = leer(Path.Combine(carpeta, archivo));
            if (bytes is null) return null;
            if (!Coincide(bytes, esperado)) { log($"dependencia del addon rechazada: el hash de {archivo} no coincide con el fijado."); return null; }
            return Assembly.Load(bytes);
        }
        catch (Exception e) { log($"dependencia del addon rechazada ({archivo}): {e.Message}"); return null; }
    }
}
