using System.Globalization;

namespace DiskSavior.Core;

/// <summary>
/// Único formateador de tamaños de toda la aplicación: base 1024 con unidades IEC (KiB, MiB, GiB, TiB, PiB), hasta dos decimales.
/// La cultura de los decimales la fija la aplicación una sola vez al elegir el idioma; por defecto es la invariante.
/// </summary>
public static class ByteFormat
{
    private static readonly string[] Unidades = { "B", "KiB", "MiB", "GiB", "TiB", "PiB" };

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
}
