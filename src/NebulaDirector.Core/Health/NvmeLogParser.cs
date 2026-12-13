// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.Core.Health;

/// <summary>Parser de la página 0x02 del log NVMe (SMART / Health Information, 512 bytes). Contadores de 128 bits: se toman los 64 bajos.</summary>
internal static class NvmeLogParser
{
    public const int MinLength = 176;   // hasta "entradas del log de errores"
    public const int FullLength = 216;  // incluye los 8 sensores de temperatura

    /// <summary>Null si no alcanzan los bytes.</summary>
    public static NvmeHealthLog? Parse(byte[] buf, int offset = 0)
    {
        if (offset < 0 || buf.Length - offset < MinLength) return null;
        var o = offset;
        var sensors = new List<int>();
        if (buf.Length - o >= FullLength)
            for (int i = 0; i < 8; i++)
            {
                int k = BitConverter.ToUInt16(buf, o + 200 + i * 2);
                if (k > 0) sensors.Add(k);
            }
        uint U32(int p) => buf.Length - o >= p + 4 ? BitConverter.ToUInt32(buf, o + p) : 0;
        return new NvmeHealthLog(
            CriticalWarning: buf[o],
            TemperatureKelvin: BitConverter.ToUInt16(buf, o + 1),
            AvailableSpare: buf[o + 3],
            AvailableSpareThreshold: buf[o + 4],
            PercentageUsed: buf[o + 5],
            DataUnitsRead: BitConverter.ToUInt64(buf, o + 32),
            DataUnitsWritten: BitConverter.ToUInt64(buf, o + 48),
            HostReadCommands: BitConverter.ToUInt64(buf, o + 64),
            HostWriteCommands: BitConverter.ToUInt64(buf, o + 80),
            ControllerBusyMinutes: BitConverter.ToUInt64(buf, o + 96),
            PowerCycles: BitConverter.ToUInt64(buf, o + 112),
            PowerOnHours: BitConverter.ToUInt64(buf, o + 128),
            UnsafeShutdowns: BitConverter.ToUInt64(buf, o + 144),
            MediaErrors: BitConverter.ToUInt64(buf, o + 160),
            ErrorLogEntries: buf.Length - o >= 184 ? BitConverter.ToUInt64(buf, o + 176) : 0,
            WarningTempMinutes: U32(192),
            CriticalTempMinutes: U32(196),
            TemperatureSensorsKelvin: sensors);
    }

    /// <summary>Vuelca a <see cref="SmartData"/> lo que usa el clasificador.</summary>
    public static void ApplyTo(NvmeHealthLog log, SmartData data)
    {
        data.NvmeCriticalWarning = log.CriticalWarning;
        if (log.TemperatureKelvin > 0) data.TemperatureC ??= HealthCollector.ValidTemperature(log.TemperatureKelvin - 273);
        data.WearPercent ??= log.PercentageUsed;
        data.PowerOnHours ??= (long)log.PowerOnHours;
        data.NvmeMediaErrors = (long)log.MediaErrors;
    }

    /// <summary>Una unidad de datos NVMe son 1000 bloques de 512 bytes.</summary>
    public static long UnitsToBytes(ulong units) => units > (ulong)(long.MaxValue / 512000) ? long.MaxValue : (long)units * 512000;
}
