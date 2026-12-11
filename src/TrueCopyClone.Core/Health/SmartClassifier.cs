using TrueCopyClone.Core.Contracts;

namespace TrueCopyClone.Core.Health;

internal static class SmartClassifier
{
    public static (HealthStatus Status, List<string> Findings) Classify(SmartData d)
    {
        var findings = new List<string>();
        if (!d.HasAnything)
        {
            findings.Add("No se pudo leer ningún dato de salud de este disco.");
            return (HealthStatus.Unknown, findings);
        }

        bool bad = false, warn = false;

        if (d.PredictFailure == true) { bad = true; findings.Add("El disco predice una falla inminente (SMART)."); }
        if (string.Equals(d.WmiHealthStatus, "Unhealthy", StringComparison.OrdinalIgnoreCase))
        { bad = true; findings.Add("Windows informa el disco como no saludable."); }
        else if (string.Equals(d.WmiHealthStatus, "Warning", StringComparison.OrdinalIgnoreCase))
        { warn = true; findings.Add("Windows informa una advertencia de salud del disco."); }

        if (d.NvmeCriticalWarning is > 0)
        { bad = true; findings.Add($"El NVMe informa una advertencia crítica (código 0x{d.NvmeCriticalWarning:X2})."); }
        if (d.NvmeMediaErrors is > 0)
            findings.Add($"El NVMe registra {d.NvmeMediaErrors} errores de integridad de datos.");
        if (d.Pending is > 0)
        { bad = true; findings.Add($"Hay {d.Pending} sectores pendientes de reasignar (atributo 197)."); }
        if (d.Uncorrectable is > 0)
        { bad = true; findings.Add($"Hay {d.Uncorrectable} sectores incorregibles (atributo 198)."); }
        if (d.ReportedUncorrectable is > 0)
            findings.Add($"Hay {d.ReportedUncorrectable} errores incorregibles informados (atributo 187).");
        if (d.ReadErrorsUncorrected is > 0)
            findings.Add($"Hay {d.ReadErrorsUncorrected} errores de lectura no corregidos.");
        if (d.WriteErrorsUncorrected is > 0)
            findings.Add($"Hay {d.WriteErrorsUncorrected} errores de escritura no corregidos.");
        if (d.Reallocated is > 0)
        { warn = true; findings.Add($"Hay {d.Reallocated} sectores reasignados (atributo 5)."); }
        if (d.WearPercent is >= 90)
        { warn = true; findings.Add($"Desgaste del {d.WearPercent} %: el disco está cerca del fin de su vida útil."); }
        else if (d.WearPercent != null)
            findings.Add($"Desgaste: {d.WearPercent} %.");
        if (d.TemperatureC != null) findings.Add($"Temperatura: {d.TemperatureC} °C.");
        if (d.PowerOnHours != null) findings.Add($"Horas encendido: {d.PowerOnHours}.");

        var status = bad ? HealthStatus.Bad : warn ? HealthStatus.Warning : HealthStatus.Ok;
        if (status == HealthStatus.Ok && findings.Count(f => !f.StartsWith("Desgaste:") && !f.StartsWith("Temperatura") && !f.StartsWith("Horas")) == 0)
            findings.Insert(0, "Sin problemas detectados.");
        return (status, findings);
    }
}
