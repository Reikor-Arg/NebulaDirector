using DiskSavior.Core.Contracts;
using DiskSavior.Core.Health;

namespace DiskSavior.App.Consola.Comandos;

internal static class Salud
{
    public static int Ejecutar(Servicios s, ComandoSalud c, CancellationToken ct)
    {
        var h = Operaciones.ChequearSalud(s, new[] { c.Disco })[0];
        Console.WriteLine(Operaciones.TextoSalud(h));
        if (c.Completo)
            foreach (var linea in TablaCompleta(new HealthInspector(Textos.Idioma).Inspect(c.Disco)))
                Console.WriteLine(linea);
        return h.Status == HealthStatus.Ok ? 0 : 1;
    }

    internal static IEnumerable<string> TablaCompleta(HealthDetail d)
    {
        yield return "";
        yield return Textos.T("salud.full.interfaz", d.Interface);
        if (!string.IsNullOrEmpty(d.Firmware)) yield return Textos.T("salud.full.firmware", d.Firmware);
        if (!string.IsNullOrEmpty(d.Summary.Serial)) yield return Textos.T("salud.full.serie", d.Summary.Serial);
        if (d.TemperatureCelsius is { } t) yield return Textos.T("salud.full.temperatura", t);
        if (d.PowerOnHours is { } h) yield return Textos.T("salud.full.horas", h);
        if (d.PowerCycles is { } c) yield return Textos.T("salud.full.ciclos", c);
        if (d.BytesRead is { } r) yield return Textos.T("salud.full.leido", Bytes(r));
        if (d.BytesWritten is { } w) yield return Textos.T("salud.full.escrito", Bytes(w));

        if (d.Attributes.Count > 0)
        {
            yield return "";
            yield return Textos.T("salud.full.cabecera");
            foreach (var a in d.Attributes)
            {
                var falla = a.Threshold > 0 && a.Current <= a.Threshold;
                var estado = Textos.T(falla ? "salud.full.atr.falla" : "salud.full.atr.ok");
                yield return $"{a.Id:X2}  {Cortar(a.Name, 40),-40} {a.Current,6} {a.Worst,4} {a.Threshold,6} {a.Raw:X12} {estado}";
            }
        }
        else if (d.Nvme is null)
            yield return Textos.T("salud.full.sinatributos");

        if (d.Nvme is { } n)
        {
            yield return "";
            yield return Textos.T("salud.full.nvme.titulo");
            yield return Textos.T("salud.full.nvme.critico", n.CriticalWarning);
            if (n.TemperatureKelvin > 0) yield return Textos.T("salud.full.nvme.temp", n.TemperatureKelvin - 273);
            for (var i = 0; i < n.TemperatureSensorsKelvin.Count; i++)
                yield return Textos.T("salud.full.nvme.sensor", i + 1, n.TemperatureSensorsKelvin[i] - 273);
            yield return Textos.T("salud.full.nvme.reserva", n.AvailableSpare, n.AvailableSpareThreshold);
            yield return Textos.T("salud.full.nvme.usado", n.PercentageUsed);
            yield return Textos.T("salud.full.nvme.leidas", n.DataUnitsRead);
            yield return Textos.T("salud.full.nvme.escritas", n.DataUnitsWritten);
            yield return Textos.T("salud.full.nvme.cmdleer", n.HostReadCommands);
            yield return Textos.T("salud.full.nvme.cmdescribir", n.HostWriteCommands);
            yield return Textos.T("salud.full.nvme.ocupado", n.ControllerBusyMinutes);
            yield return Textos.T("salud.full.nvme.ciclos", n.PowerCycles);
            yield return Textos.T("salud.full.nvme.horas", n.PowerOnHours);
            yield return Textos.T("salud.full.nvme.inseguros", n.UnsafeShutdowns);
            yield return Textos.T("salud.full.nvme.mediaerr", n.MediaErrors);
            yield return Textos.T("salud.full.nvme.errlog", n.ErrorLogEntries);
            yield return Textos.T("salud.full.nvme.tadv", n.WarningTempMinutes);
            yield return Textos.T("salud.full.nvme.tcrit", n.CriticalTempMinutes);
        }
    }

    private static string Cortar(string s, int max) => s.Length <= max ? s : s[..max];

    private static string Bytes(long b)
    {
        string[] u = { "B", "KB", "MB", "GB", "TB", "PB" };
        double v = b; var i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return string.Format(Textos.Cultura, "{0:0.##} {1}", v, u[i]);
    }
}
