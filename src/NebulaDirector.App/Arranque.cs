// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text;
using NebulaDirector.Core.Native;

namespace NebulaDirector.App;

/// <summary>Tareas de arranque de mejor esfuerzo: nunca tiran la aplicación y dejan una línea en %ProgramData%\NebulaDirector\estado\arranque.log.</summary>
internal static class Arranque
{
    /// <summary>Importa los pools ZFS conocidos que no están importados (si OpenZFS está instalado). Nunca lanza.</summary>
    public static Task ImportarPoolsAsync(Servicios s) => Task.Run(async () =>
    {
        if (s.Zfs is null || !s.ZfsSoportado) return;
        try
        {
            var hechos = await s.Zfs.ImportKnownPoolsAsync(CancellationToken.None).ConfigureAwait(false);
            if (hechos.Count > 0) Registrar("pools importados: " + string.Join(", ", hechos));
        }
        catch (Exception e) { Registrar("no pude importar los pools conocidos: " + e.Message); }
    });

    internal static void Registrar(string linea)
    {
        try
        {
            var ruta = Path.Combine(SecureDir.Get("estado"), "arranque.log");
            File.AppendAllText(ruta, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {linea}{Environment.NewLine}", new UTF8Encoding(false));
        }
        catch (Exception) { /* sin log no pasa nada */ }
    }
}
