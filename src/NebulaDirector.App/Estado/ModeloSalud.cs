// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Estado;

internal enum EstadoAtributo { Ok, Falla }

internal sealed record AtributoFila(string Id, string Nombre, string Actual, string Peor, string Umbral, string Crudo, EstadoAtributo Estado);

internal sealed record CampoSalud(string Etiqueta, string Valor);

/// <summary>Lo que muestra la vista de Salud, ya formateado. Sin WinForms: se prueba con un <see cref="HealthDetail"/> armado a mano.</summary>
internal sealed record ModeloSalud(string Modelo, HealthStatus Estado, IReadOnlyList<string> Hallazgos, int? Temperatura, HealthStatus EstadoTemperatura,
                                   IReadOnlyList<CampoSalud> Campos, IReadOnlyList<AtributoFila> Atributos, IReadOnlyList<string> Nvme)
{
    public static ModeloSalud Crear(HealthDetail d)
    {
        var campos = new List<CampoSalud>();
        void Agregar(string clave, string? valor) { if (!string.IsNullOrEmpty(valor)) campos.Add(new CampoSalud(Textos.T(clave), valor)); }
        Agregar("ui.salud.interfaz", d.Interface);
        Agregar("ui.salud.firmware", d.Firmware);
        Agregar("ui.salud.serie", d.Summary.Serial);
        if (d.PowerOnHours is { } h) Agregar("ui.salud.horas", Formato.Numero(h));
        if (d.PowerCycles is { } c) Agregar("ui.salud.ciclos", Formato.Numero(c));
        if (d.BytesRead is { } r) Agregar("ui.salud.leido", Formato.Bytes(r));
        if (d.BytesWritten is { } w) Agregar("ui.salud.escrito", Formato.Bytes(w));

        var atributos = d.Attributes.Select(a => new AtributoFila(
            a.Id.ToString("X2"), a.Name, a.Current.ToString(), a.Worst.ToString(), a.Threshold.ToString(), a.Raw.ToString("X12"),
            a.Threshold > 0 && a.Current <= a.Threshold ? EstadoAtributo.Falla : EstadoAtributo.Ok)).ToList();

        return new ModeloSalud(d.Summary.Model, d.Summary.Status, d.Summary.Findings.Select(Operaciones.TextoHallazgo).ToList(), d.TemperatureCelsius,
                               ColoresEstado.Temperatura(d.TemperatureCelsius), campos, atributos, d.Nvme is { } n ? LineasNvme(n) : Array.Empty<string>());
    }

    public static string TextoEstado(HealthStatus s) => Textos.T("ui.salud.estado." + s.ToString().ToLowerInvariant());

    private static List<string> LineasNvme(NvmeHealthLog n)
    {
        var l = new List<string> { Textos.T("salud.full.nvme.critico", n.CriticalWarning) };
        if (n.TemperatureKelvin > 0) l.Add(Textos.T("salud.full.nvme.temp", n.TemperatureKelvin - 273));
        for (var i = 0; i < n.TemperatureSensorsKelvin.Count; i++) l.Add(Textos.T("salud.full.nvme.sensor", i + 1, n.TemperatureSensorsKelvin[i] - 273));
        l.Add(Textos.T("salud.full.nvme.reserva", n.AvailableSpare, n.AvailableSpareThreshold));
        l.Add(Textos.T("salud.full.nvme.usado", n.PercentageUsed));
        l.Add(Textos.T("salud.full.nvme.leidas", n.DataUnitsRead));
        l.Add(Textos.T("salud.full.nvme.escritas", n.DataUnitsWritten));
        l.Add(Textos.T("salud.full.nvme.cmdleer", n.HostReadCommands));
        l.Add(Textos.T("salud.full.nvme.cmdescribir", n.HostWriteCommands));
        l.Add(Textos.T("salud.full.nvme.ocupado", n.ControllerBusyMinutes));
        l.Add(Textos.T("salud.full.nvme.ciclos", n.PowerCycles));
        l.Add(Textos.T("salud.full.nvme.horas", n.PowerOnHours));
        l.Add(Textos.T("salud.full.nvme.inseguros", n.UnsafeShutdowns));
        l.Add(Textos.T("salud.full.nvme.mediaerr", n.MediaErrors));
        l.Add(Textos.T("salud.full.nvme.errlog", n.ErrorLogEntries));
        l.Add(Textos.T("salud.full.nvme.tadv", n.WarningTempMinutes));
        l.Add(Textos.T("salud.full.nvme.tcrit", n.CriticalTempMinutes));
        return l;
    }
}
