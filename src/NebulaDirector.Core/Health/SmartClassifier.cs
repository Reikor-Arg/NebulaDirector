// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.Core.Health;

internal static class SmartClassifier
{
    /// <summary>
    /// Lo mismo que <see cref="Classify(SmartData)"/> más la regla común a `health`, al chequeo previo de Copia/Clon y a la ventana:
    /// sin atributos SMART, sin log NVMe y sin ningún contador, el "Healthy" de Windows no alcanza para decir Sano (típico de un USB): Desconocido.
    /// Un Warning/Unhealthy de Windows se respeta igual.
    /// </summary>
    public static (HealthStatus Status, List<HealthFinding> Findings) Classify(HealthSnapshot s, int attributeCount)
    {
        var r = Classify(s.Data);
        var d = s.Data;
        bool sinDatos = attributeCount == 0 && s.Nvme is null
            && d.PredictFailure is null && d.WearPercent is null && d.TemperatureC is null && d.PowerOnHours is null
            && d.ReadErrorsUncorrected is null && d.WriteErrorsUncorrected is null && d.Reallocated is null && d.Pending is null
            && d.Uncorrectable is null && d.ReportedUncorrectable is null && d.NvmeCriticalWarning is null && d.NvmeMediaErrors is null;
        if (sinDatos && r.Status == HealthStatus.Ok)
            return (HealthStatus.Unknown, new List<HealthFinding> { new(HealthFindingCodes.Unreadable) });
        return r;
    }

    public static (HealthStatus Status, List<HealthFinding> Findings) Classify(SmartData d)
    {
        var findings = new List<HealthFinding>();
        if (!d.HasAnything)
        {
            findings.Add(new HealthFinding(HealthFindingCodes.Unreadable));
            return (HealthStatus.Unknown, findings);
        }

        bool bad = false, warn = false;
        void Add(string code, params object?[] args) => findings.Add(new HealthFinding(code, args));

        if (d.PredictFailure == true) { bad = true; Add(HealthFindingCodes.PredictFailure); }
        if (string.Equals(d.WmiHealthStatus, "Unhealthy", StringComparison.OrdinalIgnoreCase))
        { bad = true; Add(HealthFindingCodes.WindowsUnhealthy); }
        else if (string.Equals(d.WmiHealthStatus, "Warning", StringComparison.OrdinalIgnoreCase))
        { warn = true; Add(HealthFindingCodes.WindowsWarning); }

        if (d.NvmeCriticalWarning is > 0)
        { bad = true; Add(HealthFindingCodes.NvmeCritical, $"0x{d.NvmeCriticalWarning:X2}"); }
        if (d.NvmeMediaErrors is > 0) Add(HealthFindingCodes.NvmeMediaErrors, d.NvmeMediaErrors);
        if (d.Pending is > 0) { bad = true; Add(HealthFindingCodes.PendingSectors, d.Pending); }
        if (d.Uncorrectable is > 0) { bad = true; Add(HealthFindingCodes.UncorrectableSectors, d.Uncorrectable); }
        if (d.ReportedUncorrectable is > 0) Add(HealthFindingCodes.ReportedUncorrectable, d.ReportedUncorrectable);
        if (d.ReadErrorsUncorrected is > 0) Add(HealthFindingCodes.ReadErrors, d.ReadErrorsUncorrected);
        if (d.WriteErrorsUncorrected is > 0) Add(HealthFindingCodes.WriteErrors, d.WriteErrorsUncorrected);
        if (d.Reallocated is > 0) { warn = true; Add(HealthFindingCodes.ReallocatedSectors, d.Reallocated); }
        if (d.WearPercent is >= 90) { warn = true; Add(HealthFindingCodes.WearHigh, d.WearPercent); }
        else if (d.WearPercent != null) Add(HealthFindingCodes.Wear, d.WearPercent);
        if (d.TemperatureC != null) Add(HealthFindingCodes.Temperature, d.TemperatureC);
        if (d.PowerOnHours != null) Add(HealthFindingCodes.PowerOnHours, d.PowerOnHours);

        var status = bad ? HealthStatus.Bad : warn ? HealthStatus.Warning : HealthStatus.Ok;
        if (status == HealthStatus.Ok && findings.All(f => HealthFindingCodes.IsInformational(f.Code)))
            findings.Insert(0, new HealthFinding(HealthFindingCodes.None));
        return (status, findings);
    }
}
