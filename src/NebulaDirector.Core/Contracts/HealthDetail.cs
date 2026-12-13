// SPDX-License-Identifier: GPL-3.0-or-later
namespace NebulaDirector.Core.Contracts;

public sealed record SmartAttribute(int Id, string Name, int Current, int Worst, int Threshold, long Raw, int Flags);

/// <summary>Página de log 0x02 de NVMe (SMART / Health Information). Los contadores de 128 bits se guardan en 64.</summary>
public sealed record NvmeHealthLog(byte CriticalWarning, int TemperatureKelvin, byte AvailableSpare, byte AvailableSpareThreshold,
                                   byte PercentageUsed, ulong DataUnitsRead, ulong DataUnitsWritten, ulong HostReadCommands,
                                   ulong HostWriteCommands, ulong ControllerBusyMinutes, ulong PowerCycles, ulong PowerOnHours,
                                   ulong UnsafeShutdowns, ulong MediaErrors, ulong ErrorLogEntries, uint WarningTempMinutes,
                                   uint CriticalTempMinutes, IReadOnlyList<int> TemperatureSensorsKelvin);

public sealed record HealthDetail(DiskHealth Summary, string Interface, IReadOnlyList<SmartAttribute> Attributes,
                                  NvmeHealthLog? Nvme, int? TemperatureCelsius, long? PowerOnHours,
                                  long? PowerCycles = null, long? BytesRead = null, long? BytesWritten = null, string? Firmware = null);

/// <summary>Salud en detalle (estilo CrystalDiskInfo). <see cref="IHealthChecker"/> no cambia.</summary>
public interface IHealthInspector
{
    HealthDetail Inspect(int diskNumber);
}
