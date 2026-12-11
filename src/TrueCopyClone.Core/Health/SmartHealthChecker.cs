using System.ComponentModel;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using TrueCopyClone.Core.Contracts;

namespace TrueCopyClone.Core.Health;

/// <summary>Chequeo de salud: MSFT_PhysicalDisk + contadores de confiabilidad + SMART ATA + log de salud NVMe.</summary>
public sealed class SmartHealthChecker : IHealthChecker
{
    private const string StorageScope = @"root\Microsoft\Windows\Storage";

    public DiskHealth Check(int diskNumber)
    {
        var data = new SmartData();
        string model = "";
        string? serial = null;
        int busType = 0;

        try
        {
            var scope = new ManagementScope(StorageScope);
            scope.Connect();
            using var disks = new ManagementObjectSearcher(scope, new ObjectQuery($"SELECT * FROM MSFT_Disk WHERE Number={diskNumber}"));
            foreach (ManagementObject d in disks.Get())
            {
                model = ((d["Model"] as string) ?? (d["FriendlyName"] as string) ?? "").Trim();
                serial = (d["SerialNumber"] as string)?.Trim();
                d.Dispose();
            }
            using var pds = new ManagementObjectSearcher(scope, new ObjectQuery($"SELECT * FROM MSFT_PhysicalDisk WHERE DeviceId='{diskNumber}'"));
            foreach (ManagementObject pd in pds.Get())
            {
                busType = pd["BusType"] is null ? 0 : Convert.ToInt32(pd["BusType"]);
                if (string.IsNullOrEmpty(model)) model = ((pd["FriendlyName"] as string) ?? "").Trim();
                if (string.IsNullOrEmpty(serial)) serial = (pd["SerialNumber"] as string)?.Trim();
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
                        data.TemperatureC = ToInt(rc["Temperature"]);
                        data.PowerOnHours = ToLong(rc["PowerOnHours"]);
                        rc.Dispose();
                    }
                }
                catch (Exception) { /* sin contadores de confiabilidad */ }
                pd.Dispose();
            }
        }
        catch (Exception) { /* WMI de Storage no disponible: se sigue con lo demás */ }

        if (busType == 17 || model.Contains("NVMe", StringComparison.OrdinalIgnoreCase))
            TryNvme(diskNumber, data);
        else
            TrySataSmart(diskNumber, data);

        var (status, findings) = SmartClassifier.Classify(data);
        return new DiskHealth(diskNumber, model, serial, status, findings);
    }

    private static int? ToInt(object? o) => o is null ? null : (int?)Convert.ToInt32(o);
    private static long? ToLong(object? o) => o is null ? null : (long?)Convert.ToInt64(o);

    private static void TrySataSmart(int diskNumber, SmartData data)
    {
        try
        {
            string? pnp = null;
            using (var dd = new ManagementObjectSearcher(@"root\cimv2", $"SELECT PNPDeviceID FROM Win32_DiskDrive WHERE Index={diskNumber}"))
                foreach (ManagementObject o in dd.Get()) { pnp = o["PNPDeviceID"] as string; o.Dispose(); }
            if (string.IsNullOrEmpty(pnp)) return;

            using (var st = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM MSStorageDriver_FailurePredictStatus"))
                foreach (ManagementObject o in st.Get())
                {
                    if (Matches(o["InstanceName"] as string, pnp) && o["PredictFailure"] is bool pf) data.PredictFailure = pf;
                    o.Dispose();
                }
            using (var da = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM MSStorageDriver_FailurePredictData"))
                foreach (ManagementObject o in da.Get())
                {
                    if (Matches(o["InstanceName"] as string, pnp) && o["VendorSpecific"] is byte[] vs) ParseAttributes(vs, data);
                    o.Dispose();
                }
        }
        catch (Exception) { /* el disco no expone SMART ATA (p. ej. USB o NVMe) */ }
    }

    private static bool Matches(string? instance, string pnp) =>
        instance != null && instance.StartsWith(pnp, StringComparison.OrdinalIgnoreCase);

    /// <summary>Tabla de atributos SMART: 2 bytes de cabecera y entradas de 12 bytes (id, flags(2), valor, peor, crudo(6), reservado).</summary>
    internal static void ParseAttributes(byte[] vs, SmartData data)
    {
        for (int i = 2; i + 12 <= vs.Length; i += 12)
        {
            byte id = vs[i];
            if (id == 0) continue;
            long raw = 0;
            for (int b = 5; b >= 0; b--) raw = (raw << 8) | vs[i + 5 + b];
            switch (id)
            {
                case 5: data.Reallocated = raw & 0xFFFFFFFF; break;
                case 187: data.ReportedUncorrectable = raw & 0xFFFFFFFF; break;
                case 197: data.Pending = raw & 0xFFFFFFFF; break;
                case 198: data.Uncorrectable = raw & 0xFFFFFFFF; break;
            }
        }
    }

    // ---- NVMe: IOCTL_STORAGE_QUERY_PROPERTY con StorageDeviceProtocolSpecificProperty (health log, página 0x02) ----
    private static void TryNvme(int diskNumber, SmartData data)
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
            if (off + 176 > buf.Length) return;
            data.NvmeCriticalWarning = buf[off];
            int kelvin = BitConverter.ToUInt16(buf, off + 1);
            if (kelvin > 0) data.TemperatureC ??= kelvin - 273;
            data.WearPercent ??= buf[off + 5];
            data.PowerOnHours ??= (long)BitConverter.ToUInt64(buf, off + 128);
            data.NvmeMediaErrors = (long)BitConverter.ToUInt64(buf, off + 160);
        }
        catch (Exception) { /* sin acceso al dispositivo: queda lo que dio WMI */ }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, [In] byte[] inBuf, int inSize, [Out] byte[] outBuf, int outSize, out int returned, IntPtr overlapped);
}
