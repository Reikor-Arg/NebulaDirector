// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.Core.Health;

/// <summary>Chequeo de salud: MSFT_PhysicalDisk + contadores de confiabilidad + SMART ATA + log de salud NVMe (ver <see cref="HealthCollector"/>).</summary>
public sealed class SmartHealthChecker : IHealthChecker
{
    public DiskHealth Check(int diskNumber)
    {
        var s = HealthCollector.Collect(diskNumber);
        // Los atributos SMART ATA también cuentan como dato (los mismos que usa el detalle de salud).
        var (status, findings) = SmartClassifier.Classify(s, AtaSmartParser.Parse(s.AtaAttributes, s.AtaThresholds, false).Count);
        return new DiskHealth(diskNumber, s.Model, s.Serial, status, findings);
    }

    /// <summary>Tabla de atributos SMART (ver <see cref="AtaSmartParser"/>) volcada a los campos del clasificador.</summary>
    internal static void ParseAttributes(byte[] vs, SmartData data) =>
        AtaSmartParser.ApplyTo(AtaSmartParser.Parse(vs), data);
}
