// SPDX-License-Identifier: GPL-3.0-or-later
namespace NebulaDirector.App.Consola.Comandos;

internal static class Ayuda
{
    public static int Ejecutar(Servicios s, ComandoAyuda c, CancellationToken ct) { Console.WriteLine(Texto()); return 0; }

    /// <summary>La ayuda del programa con las líneas de los addons antes de la línea de --help (o al final si no está).</summary>
    internal static string Texto(Addons.Anfitrion? host = null)
    {
        var texto = Textos.T("cli.ayuda");
        var extra = (host ?? Addons.Anfitrion.Actual)?.LineasDeAyuda();
        if (extra is null || extra.Count == 0) return texto;
        var lineas = texto.Replace("\r\n", "\n").Split('\n').ToList();
        var i = lineas.FindIndex(l => l.TrimStart().StartsWith("NebulaDirector --help", StringComparison.Ordinal));
        if (i < 0) i = lineas.Count;
        lineas.InsertRange(i, extra.SelectMany(e => e.Replace("\r\n", "\n").Split('\n')));
        return string.Join(Environment.NewLine, lineas);
    }
}
