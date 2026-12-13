// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;

namespace NebulaDirector.Core;

/// <summary>
/// Único formateador de tamaños de toda la aplicación: base 1024 con las etiquetas que usa Windows (KB, MB, GB, TB, PB), hasta dos decimales (un disco de 500 GB comerciales se ve como 465,76 GB).
/// La cultura de los decimales la fija la aplicación una sola vez al elegir el idioma; por defecto es la invariante.
/// </summary>
public static class ByteFormat
{
    private static readonly string[] Unidades = { "B", "KB", "MB", "GB", "TB", "PB" };

    public static CultureInfo Culture { get; set; } = CultureInfo.InvariantCulture;

    public static string Format(long bytes) => Format(bytes, Culture);

    public static string Format(long bytes, CultureInfo cultura)
    {
        double v = Math.Abs((double)bytes);
        var i = 0;
        while (v >= 1024 && i < Unidades.Length - 1) { v /= 1024; i++; }
        if (bytes < 0) v = -v;
        return i == 0 ? $"{bytes.ToString(cultura)} B" : v.ToString("0.##", cultura) + " " + Unidades[i];
    }

    /// <summary>Como <see cref="Format(long)"/> pero truncando (nunca sube): para un valor que "no llega" a un mínimo (49,996 GB no se muestra como 50 GB).</summary>
    public static string FormatFloor(long bytes) => Rounded(bytes, Math.Floor);

    /// <summary>Como <see cref="Format(long)"/> pero redondeando hacia arriba: para el mínimo que se pide (nunca muestra menos de lo necesario).</summary>
    public static string FormatCeil(long bytes) => Rounded(bytes, Math.Ceiling);

    private static string Rounded(long bytes, Func<double, double> round)
    {
        if (bytes <= 0) return Format(bytes);
        double v = bytes; var i = 0;
        while (v >= 1024 && i < Unidades.Length - 1) { v /= 1024; i++; }
        if (i == 0) return Format(bytes);
        return (round(v * 100) / 100).ToString("0.##", Culture) + " " + Unidades[i];
    }
}
