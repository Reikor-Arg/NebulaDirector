// SPDX-License-Identifier: GPL-3.0-or-later
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.Core.Health;

/// <summary>Todo lo que se pudo leer de un disco (WMI Storage, SMART ATA por root\wmi, log NVMe 0x02).</summary>
internal sealed class HealthSnapshot
{
    public string Model { get; set; } = "";
    public string? Serial { get; set; }
    public string? Firmware { get; set; }
    public int BusType { get; set; }
    public SmartData Data { get; } = new();
    public byte[]? AtaAttributes { get; set; }
    public byte[]? AtaThresholds { get; set; }
    public NvmeHealthLog? Nvme { get; set; }
}

/// <summary>Lectura de los datos de salud; la comparten <see cref="SmartHealthChecker"/> y <see cref="HealthInspector"/>.</summary>
internal static class HealthCollector
{
    private const string StorageScope = @"root\Microsoft\Windows\Storage";

    public static HealthSnapshot Collect(int diskNumber)
    {
        var s = new HealthSnapshot();
        var data = s.Data;
        try
        {
            var scope = new ManagementScope(StorageScope);
            scope.Connect();
            using var disks = new ManagementObjectSearcher(scope, new ObjectQuery($"SELECT * FROM MSFT_Disk WHERE Number={diskNumber}"));
            foreach (ManagementObject d in disks.Get())
            {
                s.Model = ((d["Model"] as string) ?? (d["FriendlyName"] as string) ?? "").Trim();
                s.Serial = (d["SerialNumber"] as string)?.Trim();
                s.Firmware = (d["FirmwareVersion"] as string)?.Trim();
                d.Dispose();
            }
            using var pds = new ManagementObjectSearcher(scope, new ObjectQuery($"SELECT * FROM MSFT_PhysicalDisk WHERE DeviceId='{diskNumber}'"));
            foreach (ManagementObject pd in pds.Get())
            {
                s.BusType = pd["BusType"] is null ? 0 : Convert.ToInt32(pd["BusType"]);
                if (string.IsNullOrEmpty(s.Model)) s.Model = ((pd["FriendlyName"] as string) ?? "").Trim();
                if (string.IsNullOrEmpty(s.Serial)) s.Serial = (pd["SerialNumber"] as string)?.Trim();
                if (string.IsNullOrEmpty(s.Firmware)) s.Firmware = (pd["FirmwareVersion"] as string)?.Trim();
                data.WmiHealthStatus = pd["HealthStatus"] is null ? null : Convert.ToInt32(pd["HealthStatus"]) switch
                {
                    0 => "Healthy", 1 => "Warning", 2 => "Unhealthy", _ => null,
                };
                try
                {
                    foreach (ManagementObject rc in pd.GetRelated("MSFT_StorageReliabilityCounter"))
                    {
                        data.WearPercent = ToInt(rc["Wear"]);
                        data.ReadErrorsUncorrected = ToLong(rc["ReadErrorsUncorrected"]);
                        data.WriteErrorsUncorrected = ToLong(rc["WriteErrorsUncorrected"]);
                        data.TemperatureC = ValidTemperature(ToInt(rc["Temperature"]));
                        data.PowerOnHours = ToLong(rc["PowerOnHours"]);
                        rc.Dispose();
                    }
                }
                catch (Exception) { /* sin contadores de confiabilidad */ }
                pd.Dispose();
            }
        }
        catch (Exception) { /* WMI de Storage no disponible: se sigue con lo demás */ }

        if (s.BusType == 17 || s.Model.Contains("NVMe", StringComparison.OrdinalIgnoreCase))
            TryNvme(diskNumber, s);
        else
            TrySataSmart(diskNumber, s);
        return s;
    }

    /// <summary>Windows informa 0 cuando el disco no tiene sensor (discos virtuales, USB): eso es "sin dato", no 0 grados.</summary>
    internal static int? ValidTemperature(int? celsius) => celsius is > 0 and < 150 ? celsius : null;

    private static int? ToInt(object? o) => o is null ? null : (int?)Convert.ToInt32(o);
    private static long? ToLong(object? o) => o is null ? null : (long?)Convert.ToInt64(o);

    private static void TrySataSmart(int diskNumber, HealthSnapshot s)
    {
        try
        {
            string? pnp = null;
            using (var dd = new ManagementObjectSearcher(@"root\cimv2", $"SELECT PNPDeviceID, FirmwareRevision FROM Win32_DiskDrive WHERE Index={diskNumber}"))
                foreach (ManagementObject o in dd.Get())
                {
                    pnp = o["PNPDeviceID"] as string;
                    if (string.IsNullOrEmpty(s.Firmware)) s.Firmware = (o["FirmwareRevision"] as string)?.Trim();
                    o.Dispose();
                }
            if (string.IsNullOrEmpty(pnp)) return;

            using (var st = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM MSStorageDriver_FailurePredictStatus"))
                foreach (ManagementObject o in st.Get())
                {
                    if (Matches(o["InstanceName"] as string, pnp) && o["PredictFailure"] is bool pf) s.Data.PredictFailure = pf;
                    o.Dispose();
                }
            using (var da = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM MSStorageDriver_FailurePredictData"))
                foreach (ManagementObject o in da.Get())
                {
                    if (Matches(o["InstanceName"] as string, pnp) && o["VendorSpecific"] is byte[] vs) s.AtaAttributes = vs;
                    o.Dispose();
                }
            using (var th = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM MSStorageDriver_FailurePredictThresholds"))
                foreach (ManagementObject o in th.Get())
                {
                    if (Matches(o["InstanceName"] as string, pnp) && o["VendorSpecific"] is byte[] vs) s.AtaThresholds = vs;
                    o.Dispose();
                }
            if (s.AtaAttributes != null) AtaSmartParser.ApplyTo(AtaSmartParser.Parse(s.AtaAttributes), s.Data);
        }
        catch (Exception) { /* el disco no expone SMART ATA (p. ej. USB o NVMe) */ }
    }

    private static bool Matches(string? instance, string pnp) =>
        instance != null && instance.StartsWith(pnp, StringComparison.OrdinalIgnoreCase);

    // ---- NVMe: IOCTL_STORAGE_QUERY_PROPERTY con StorageDeviceProtocolSpecificProperty (health log, página 0x02) ----
    private static void TryNvme(int diskNumber, HealthSnapshot s)
    {
        try
        {
            using var h = CreateFileW($@"\\.\PhysicalDrive{diskNumber}", 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h.IsInvalid) return;
            const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
            const int specific = 40, logLen = 512;
            var buf = new byte[8 + specific + logLen];
            BitConverter.GetBytes(50).CopyTo(buf, 0);          // StorageDeviceProtocolSpecificProperty
            BitConverter.GetBytes(0).CopyTo(buf, 4);           // PropertyStandardQuery
            BitConverter.GetBytes(3).CopyTo(buf, 8);           // ProtocolTypeNvme
            BitConverter.GetBytes(2).CopyTo(buf, 12);          // NVMeDataTypeLogPage
            BitConverter.GetBytes(2).CopyTo(buf, 16);          // log de salud (0x02)
            BitConverter.GetBytes(0).CopyTo(buf, 20);          // subvalor
            BitConverter.GetBytes(specific).CopyTo(buf, 24);   // offset de los datos
            BitConverter.GetBytes(logLen).CopyTo(buf, 28);     // largo
            if (!DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, buf, buf.Length, buf, buf.Length, out int ret, IntPtr.Zero)) return;
            if (ret < 8 + specific + 168) return;
            int off = 8 + BitConverter.ToInt32(buf, 8 + 16);   // descriptor: Version, Size + datos específicos
            var log = NvmeLogParser.Parse(buf, off);
            if (log is null) return;
            s.Nvme = log;
            NvmeLogParser.ApplyTo(log, s.Data);
        }
        catch (Exception) { /* sin acceso al dispositivo: queda lo que dio WMI */ }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, [In] byte[] inBuf, int inSize, [Out] byte[] outBuf, int outSize, out int returned, IntPtr overlapped);
}
