// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Health;

namespace NebulaDirector.Tests.Health;

public class HealthParsersTests
{
    private static void Entry(byte[] b, int slot, byte id, int flags, byte cur, byte worst, long raw)
    {
        var i = 2 + slot * 12;
        b[i] = id; b[i + 1] = (byte)flags; b[i + 2] = (byte)(flags >> 8); b[i + 3] = cur; b[i + 4] = worst;
        for (int k = 0; k < 6; k++) b[i + 5 + k] = (byte)(raw >> (8 * k));
    }

    private static (byte[] Attrs, byte[] Limits) Muestra()
    {
        var a = new byte[512]; var t = new byte[512];
        Entry(a, 0, 0x05, 0x0033, 100, 100, 7);
        Entry(a, 1, 0x09, 0x0032, 99, 99, 0x0000_1234_5678);
        Entry(a, 2, 0xC2, 0x0022, 70, 50, 0x0000_0012_0023);
        Entry(a, 3, 0xC5, 0x0032, 90, 90, 3);
        Entry(a, 4, 0xF1, 0x0032, 100, 100, 1000);
        Entry(a, 5, 0x99, 0, 1, 1, 0);
        t[2] = 0x05; t[3] = 10; t[14] = 0x09; t[15] = 0; t[26] = 0xC2; t[27] = 0; t[38] = 0xC5; t[39] = 0;
        return (a, t);
    }

    [Fact] public void Atributos_con_umbrales_y_crudo_de_48_bits()
    {
        var (a, t) = Muestra();
        var l = AtaSmartParser.Parse(a, t);
        Assert.Equal(6, l.Count);
        var r5 = l[0];
        Assert.Equal(5, r5.Id); Assert.Equal(100, r5.Current); Assert.Equal(10, r5.Threshold); Assert.Equal(7, r5.Raw); Assert.Equal(0x33, r5.Flags);
        Assert.Equal(0x1234_5678L, l[1].Raw);
        Assert.Equal("Sectores reasignados", r5.Name);
        Assert.Equal("Power-On Hours", AtaSmartParser.Parse(a, t, true)[1].Name);
    }

    [Fact] public void Sin_umbrales_queda_en_cero_y_sin_bloque_es_vacio()
    {
        var (a, _) = Muestra();
        Assert.All(AtaSmartParser.Parse(a), x => Assert.Equal(0, x.Threshold));
        Assert.Empty(AtaSmartParser.Parse(null));
        Assert.Empty(AtaSmartParser.Parse(new byte[10]));
    }

    [Fact] public void ApplyTo_llena_SmartData()
    {
        var (a, _) = Muestra();
        var d = new SmartData();
        AtaSmartParser.ApplyTo(AtaSmartParser.Parse(a), d);
        Assert.Equal(7, d.Reallocated); Assert.Equal(3, d.Pending);
        Assert.Equal(HealthStatus.Bad, SmartClassifier.Classify(d).Status);
    }

    [Fact] public void Nombres_es_en_y_desconocido()
    {
        Assert.Equal("Temperature", SmartNames.Get(0xC2, true));
        Assert.Equal("Temperatura", SmartNames.Get(0xC2, false));
        Assert.Contains("0xFE", SmartNames.Get(0xFE, false));
    }

    private static byte[] LogNvme()
    {
        var b = new byte[512];
        b[0] = 0; b[1] = 0x28; b[2] = 0x01; // 296 K
        b[3] = 100; b[4] = 10; b[5] = 4;
        BitConverter.GetBytes(2000UL).CopyTo(b, 32);
        BitConverter.GetBytes(1000UL).CopyTo(b, 48);
        BitConverter.GetBytes(11UL).CopyTo(b, 64);
        BitConverter.GetBytes(22UL).CopyTo(b, 80);
        BitConverter.GetBytes(33UL).CopyTo(b, 96);
        BitConverter.GetBytes(44UL).CopyTo(b, 112);
        BitConverter.GetBytes(5555UL).CopyTo(b, 128);
        BitConverter.GetBytes(6UL).CopyTo(b, 144);
        BitConverter.GetBytes(0UL).CopyTo(b, 160);
        BitConverter.GetBytes(77UL).CopyTo(b, 176);
        BitConverter.GetBytes(8u).CopyTo(b, 192);
        BitConverter.GetBytes(9u).CopyTo(b, 196);
        BitConverter.GetBytes((ushort)300).CopyTo(b, 200);
        BitConverter.GetBytes((ushort)310).CopyTo(b, 202);
        return b;
    }

    [Fact] public void Log_NVMe_completo()
    {
        var n = NvmeLogParser.Parse(LogNvme())!;
        Assert.Equal(296, n.TemperatureKelvin); Assert.Equal(100, n.AvailableSpare); Assert.Equal(10, n.AvailableSpareThreshold);
        Assert.Equal(4, n.PercentageUsed); Assert.Equal(2000UL, n.DataUnitsRead); Assert.Equal(1000UL, n.DataUnitsWritten);
        Assert.Equal(11UL, n.HostReadCommands); Assert.Equal(22UL, n.HostWriteCommands); Assert.Equal(33UL, n.ControllerBusyMinutes);
        Assert.Equal(44UL, n.PowerCycles); Assert.Equal(5555UL, n.PowerOnHours); Assert.Equal(6UL, n.UnsafeShutdowns);
        Assert.Equal(0UL, n.MediaErrors); Assert.Equal(77UL, n.ErrorLogEntries); Assert.Equal(8u, n.WarningTempMinutes);
        Assert.Equal(9u, n.CriticalTempMinutes); Assert.Equal(new[] { 300, 310 }, n.TemperatureSensorsKelvin);
    }

    [Fact] public void Log_NVMe_con_offset_y_corto()
    {
        var inner = LogNvme();
        var buf = new byte[inner.Length + 48];
        inner.CopyTo(buf, 48);
        Assert.Equal(5555UL, NvmeLogParser.Parse(buf, 48)!.PowerOnHours);
        Assert.Null(NvmeLogParser.Parse(new byte[100]));
        Assert.Equal(512000L, NvmeLogParser.UnitsToBytes(1));
    }

    [Fact] public void Inspector_arma_el_detalle_NVMe_y_ATA()
    {
        var nvme = new HealthSnapshot { Model = "X NVMe", BusType = 17, Firmware = "F1" };
        var log = NvmeLogParser.Parse(LogNvme())!;
        nvme.Nvme = log; NvmeLogParser.ApplyTo(log, nvme.Data);
        var d = new HealthInspector().Build(1, nvme);
        Assert.Equal("NVMe", d.Interface); Assert.Equal(23, d.TemperatureCelsius); Assert.Equal(5555, d.PowerOnHours);
        Assert.Equal(44, d.PowerCycles); Assert.Equal(1000L * 512000, d.BytesWritten); Assert.Equal("F1", d.Firmware);
        Assert.Equal(HealthStatus.Ok, d.Summary.Status);

        var (a, t) = Muestra();
        var sata = new HealthSnapshot { Model = "S", BusType = 11, AtaAttributes = a, AtaThresholds = t };
        AtaSmartParser.ApplyTo(AtaSmartParser.Parse(a), sata.Data);
        var e = new HealthInspector().Build(2, sata);
        Assert.Equal("SATA", e.Interface); Assert.Equal(0x23, e.TemperatureCelsius); Assert.Equal(0x1234_5678L, e.PowerOnHours);
        Assert.Equal(1000L * 512, e.BytesWritten); Assert.Equal(HealthStatus.Bad, e.Summary.Status);
    }

    [Fact] public void USB_sin_datos_es_Desconocido()
    {
        var usb = new HealthSnapshot { Model = "U", BusType = 7 };
        usb.Data.WmiHealthStatus = "Healthy";
        Assert.Equal(HealthStatus.Unknown, new HealthInspector().Build(3, usb).Summary.Status);
    }
}
