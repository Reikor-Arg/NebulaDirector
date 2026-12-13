// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;

namespace NebulaDirector.App.Ventana;

internal static class Explorador
{
    /// <summary>Abre un archivo o carpeta con explorer.exe (ruta absoluta): lo abre el shell del usuario, no este proceso elevado.</summary>
    public static void Abrir(string ruta)
    {
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        Process.Start(new ProcessStartInfo(explorer) { UseShellExecute = false, ArgumentList = { ruta } });
    }
}
