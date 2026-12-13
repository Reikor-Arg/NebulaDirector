// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App;

internal static class Formato
{
    /// <summary>Tamaño en base 1024 con etiquetas como Windows (KB, MB, GB...) y los decimales del idioma elegido. Único formato de tamaños de la app.</summary>
    public static string Bytes(long bytes) => ByteFormat.Format(bytes, Textos.Cultura);

    /// <summary>Entero con separador de miles del idioma elegido (12.288 en es, 12,288 en en).</summary>
    public static string Numero(long n) => n.ToString("N0", Textos.Cultura);

    /// <summary>Número con un decimal en el idioma elegido.</summary>
    public static string Decimal1(double v) => v.ToString("0.0", Textos.Cultura);

    public static string Duracion(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";

    /// <summary>Tiempo restante estimado, o "--" si todavía no se puede calcular.</summary>
    public static string Restante(ProgressInfo p)
    {
        if (p.BytesPerSecond <= 0 || p.BytesTotal <= p.BytesDone) return "--";
        var s = (p.BytesTotal - p.BytesDone) / p.BytesPerSecond;
        return s > 8640000 ? "--" : Duracion(TimeSpan.FromSeconds(s));
    }

    public static double Porcentaje(ProgressInfo p) =>
        p.BytesTotal > 0 ? Math.Min(100.0, 100.0 * p.BytesDone / p.BytesTotal)
        : p.ItemsTotal > 0 ? Math.Min(100.0, 100.0 * p.ItemsDone / p.ItemsTotal) : 0;

    public static string Fecha(DateTime utc) => utc.ToLocalTime().ToString("g", Textos.Cultura);
}
