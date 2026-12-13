// SPDX-License-Identifier: GPL-3.0-or-later
namespace NebulaDirector.Core.Health;

/// <summary>Datos de salud crudos de un disco; cada campo es null si no se pudo leer.</summary>
internal sealed class SmartData
{
    public string? WmiHealthStatus { get; set; }      // Healthy / Warning / Unhealthy (MSFT_PhysicalDisk)
    public int? WearPercent { get; set; }             // desgaste, 0-100
    public long? ReadErrorsUncorrected { get; set; }
    public long? WriteErrorsUncorrected { get; set; }
    public int? TemperatureC { get; set; }
    public long? PowerOnHours { get; set; }
    public bool? PredictFailure { get; set; }         // MSStorageDriver_FailurePredictStatus
    public long? Reallocated { get; set; }            // atributo 5
    public long? Pending { get; set; }                // atributo 197
    public long? Uncorrectable { get; set; }          // atributo 198
    public long? ReportedUncorrectable { get; set; }  // atributo 187
    public int? NvmeCriticalWarning { get; set; }
    public long? NvmeMediaErrors { get; set; }

    public bool HasAnything =>
        WmiHealthStatus != null || WearPercent != null || ReadErrorsUncorrected != null || WriteErrorsUncorrected != null
        || TemperatureC != null || PowerOnHours != null || PredictFailure != null || Reallocated != null
        || Pending != null || Uncorrectable != null || ReportedUncorrectable != null
        || NvmeCriticalWarning != null || NvmeMediaErrors != null;
}
