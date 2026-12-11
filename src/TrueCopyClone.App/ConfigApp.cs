using System.Text.Json;

namespace TrueCopyClone.App;

/// <summary>Configuración que se recuerda en %LOCALAPPDATA%\TrueCopyClone\config.json.</summary>
public sealed class ConfigApp
{
    public string? Idioma { get; set; }

    public static string RutaPorDefecto => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TrueCopyClone", "config.json");

    public static ConfigApp Cargar(string? ruta = null)
    {
        try
        {
            ruta ??= RutaPorDefecto;
            if (File.Exists(ruta))
                return JsonSerializer.Deserialize<ConfigApp>(File.ReadAllText(ruta)) ?? new ConfigApp();
        }
        catch { /* config rota: se usan los valores por defecto */ }
        return new ConfigApp();
    }

    public void Guardar(string? ruta = null)
    {
        try
        {
            ruta ??= RutaPorDefecto;
            Directory.CreateDirectory(Path.GetDirectoryName(ruta)!);
            File.WriteAllText(ruta, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* no poder recordar el idioma no es grave */ }
    }
}
