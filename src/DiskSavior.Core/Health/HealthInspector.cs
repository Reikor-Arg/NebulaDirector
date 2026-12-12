using DiskSavior.Core.Contracts;

namespace DiskSavior.Core.Health;

/// <summary>Salud en detalle (estilo CrystalDiskInfo): atributos SMART ATA con umbrales, log NVMe 0x02 y el estado de siempre.</summary>
public sealed class HealthInspector : IHealthInspector
{
    private readonly bool _english;

    public HealthInspector(string language = "es") => _english = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase);

    public HealthDetail Inspect(int diskNumber) => Build(diskNumber, HealthCollector.Collect(diskNumber));

    internal HealthDetail Build(int diskNumber, HealthSnapshot s)
    {
        var attrs = AtaSmartParser.Parse(s.AtaAttributes, s.AtaThresholds, _english);
        var (status, findings) = SmartClassifier.Classify(s.Data);

        // Un USB sin SMART ni contadores no permite afirmar que está sano: Desconocido.
        if (s.BusType == 7 && attrs.Count == 0 && s.Nvme is null && s.Data.PredictFailure is null
            && s.Data.WearPercent is null && s.Data.TemperatureC is null && s.Data.PowerOnHours is null)
        {
            status = HealthStatus.Unknown;
            findings = new List<HealthFinding> { new(HealthFindingCodes.Unreadable) };
        }

        SmartAttribute? A(params int[] ids) => ids.Select(i => attrs.FirstOrDefault(a => a.Id == i)).FirstOrDefault(a => a != null);

        int? temp = s.Data.TemperatureC;
        if (temp is null && A(194, 190) is { } t) temp = HealthCollector.ValidTemperature((int)(t.Raw & 0xFF));
        long? hours = s.Data.PowerOnHours;
        if (hours is null && A(9) is { } h) hours = h.Raw & 0xFFFFFFFF;

        long? cycles = s.Nvme != null ? (long)s.Nvme.PowerCycles : A(12) is { } c ? c.Raw & 0xFFFFFFFF : null;
        long? read = null, written = null;
        if (s.Nvme != null)
        {
            read = NvmeLogParser.UnitsToBytes(s.Nvme.DataUnitsRead);
            written = NvmeLogParser.UnitsToBytes(s.Nvme.DataUnitsWritten);
        }
        else
        {
            // Atributos 241/242 = LBA escritas/leídas; se asume sector de 512 bytes (varía por fabricante).
            if (A(0xF2) is { } r) read = r.Raw * 512;
            if (A(0xF1) is { } w) written = w.Raw * 512;
        }

        var summary = new DiskHealth(diskNumber, s.Model, s.Serial, status, findings);
        return new HealthDetail(summary, InterfaceName(s.BusType), attrs, s.Nvme, temp, hours,
                                cycles, read, written, s.Firmware);
    }

    internal static string InterfaceName(int busType) => busType switch
    {
        1 => "SCSI", 2 => "ATAPI", 3 => "ATA", 7 => "USB", 8 => "RAID", 10 => "SAS", 11 => "SATA", 17 => "NVMe",
        _ => "?",
    };
}
