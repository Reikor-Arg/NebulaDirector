using TrueCopyClone.Core.Contracts;

namespace TrueCopyClone.App;

internal static class Formato
{
    public static string Bytes(long bytes)
    {
        string[] unidades = { "B", "KB", "MB", "GB", "TB", "PB" };
        double v = bytes;
        var i = 0;
        while (v >= 1024 && i < unidades.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{bytes} B" : string.Format(Textos.Cultura, "{0:0.##} {1}", v, unidades[i]);
    }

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
