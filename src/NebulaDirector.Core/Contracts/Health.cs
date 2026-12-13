// SPDX-License-Identifier: GPL-3.0-or-later
namespace NebulaDirector.Core.Contracts;

public enum HealthStatus { Ok, Warning, Bad, Unknown }

public sealed record DiskHealth(int DiskNumber, string Model, string? Serial, HealthStatus Status, IReadOnlyList<HealthFinding> Findings);

/// <summary>
/// Un hallazgo de salud sin texto: un código estable (<see cref="HealthFindingCodes"/>) y sus valores. El texto lo arma quien muestra el dato,
/// en el idioma elegido; Core no trae textos de interfaz.
/// </summary>
public sealed record HealthFinding(string Code, IReadOnlyList<object?> Args)
{
    public HealthFinding(string code, params object?[] args) : this(code, (IReadOnlyList<object?>)args) { }
}

public static class HealthFindingCodes
{
    public const string None = "none";
    public const string Unreadable = "unreadable";
    public const string PredictFailure = "predict-failure";
    public const string WindowsUnhealthy = "windows-unhealthy";
    public const string WindowsWarning = "windows-warning";
    public const string NvmeCritical = "nvme-critical";          // {0} = código (byte)
    public const string NvmeMediaErrors = "nvme-media-errors";   // {0} = cantidad
    public const string PendingSectors = "pending-sectors";      // {0} = cantidad
    public const string UncorrectableSectors = "uncorrectable-sectors";
    public const string ReportedUncorrectable = "reported-uncorrectable";
    public const string ReadErrors = "read-errors";
    public const string WriteErrors = "write-errors";
    public const string ReallocatedSectors = "reallocated-sectors";
    public const string WearHigh = "wear-high";                  // {0} = porcentaje
    public const string Wear = "wear";                           // {0} = porcentaje
    public const string Temperature = "temperature";            // {0} = grados
    public const string PowerOnHours = "power-on-hours";         // {0} = horas
    public const string Error = "error";                         // {0} = mensaje de la excepción (no se traduce)

    /// <summary>Hallazgos que son solo información (no cuentan como problema).</summary>
    public static bool IsInformational(string code) => code is Wear or Temperature or PowerOnHours;
}

public interface IHealthChecker
{
    DiskHealth Check(int diskNumber);
}
