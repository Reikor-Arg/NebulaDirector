// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Native;

namespace NebulaDirector.Core.Disks;

/// <summary>Enumera discos y particiones vía WMI de Storage (no necesita admin para leer).</summary>
public sealed class DiskEnumerator : IDiskEnumerator
{
    private const string StorageScope = @"root\Microsoft\Windows\Storage";

    public IReadOnlyList<DiskInfo> GetDisks()
    {
        var scope = new ManagementScope(StorageScope);
        scope.Connect();

        // Volúmenes por ruta de acceso (\\?\Volume{...}\) para completar letra y FS.
        var volumes = new Dictionary<string, (string? Letter, string? Fs)>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in Query(scope, "SELECT * FROM MSFT_Volume"))
        {
            var path = v["Path"] as string;
            if (string.IsNullOrEmpty(path)) continue;
            string? letter = null;
            if (v["DriveLetter"] is char c && c != '\0') letter = c.ToString();
            else if (v["DriveLetter"] is ushort u && u != 0) letter = ((char)u).ToString();
            volumes[path] = (letter, v["FileSystem"] as string);
        }

        var partsByDisk = new Dictionary<int, List<PartitionInfo>>();
        foreach (var p in Query(scope, "SELECT * FROM MSFT_Partition"))
        {
            int disk = Convert.ToInt32(p["DiskNumber"]);
            string? volPath = null;
            if (p["AccessPaths"] is string[] aps)
                volPath = aps.FirstOrDefault(a => a.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase));
            string? letter = null, fs = null;
            if (volPath != null && volumes.TryGetValue(volPath, out var vi)) { letter = vi.Letter; fs = vi.Fs; }
            if (letter == null)
            {
                if (p["DriveLetter"] is char c && c != '\0') letter = c.ToString();
                else if (p["DriveLetter"] is ushort u && u != 0) letter = ((char)u).ToString();
            }
            if (string.IsNullOrWhiteSpace(fs)) fs = null;

            Guid? gptType = ParseGuid(p["GptType"] as string);
            Guid? gptId = ParseGuid(p["Guid"] as string);
            byte? mbrType = null;
            if (gptType == null && p["MbrType"] != null) mbrType = (byte)Convert.ToUInt16(p["MbrType"]);
            bool active = p["IsActive"] is bool b && b;

            if (!partsByDisk.TryGetValue(disk, out var list)) partsByDisk[disk] = list = new();
            list.Add(new PartitionInfo(Convert.ToInt32(p["PartitionNumber"]), Convert.ToInt64(p["Offset"]),
                Convert.ToInt64(p["Size"]), gptType, gptId, mbrType, active, letter, fs, volPath));
        }

        var result = new List<DiskInfo>();
        foreach (var d in Query(scope, "SELECT * FROM MSFT_Disk"))
        {
            int number = Convert.ToInt32(d["Number"]);
            var style = Convert.ToInt32(d["PartitionStyle"]) switch
            {
                1 => PartitionStyleKind.Mbr,
                2 => PartitionStyleKind.Gpt,
                _ => PartitionStyleKind.Raw,
            };
            var parts = partsByDisk.TryGetValue(number, out var pl)
                ? pl.OrderBy(x => x.Offset).ToList() : new List<PartitionInfo>();
            result.Add(new DiskInfo(number,
                ((d["Model"] as string) ?? (d["FriendlyName"] as string) ?? "").Trim(),
                (d["SerialNumber"] as string)?.Trim(),
                Convert.ToInt64(d["Size"]),
                Convert.ToInt32(d["LogicalSectorSize"]),
                Convert.ToInt32(d["PhysicalSectorSize"]),
                style,
                d["IsBoot"] is bool ib && ib,
                d["IsSystem"] is bool isy && isy,
                parts,
                (d["UniqueId"] as string)?.Trim()));
        }
        return result.OrderBy(x => x.Number).ToList();
    }

    public int GetDiskNumberForPath(string path)
    {
        var sb = new char[32768];
        if (!GetVolumePathNameW(LongPath.ToExtended(path), sb, sb.Length))
            throw new IOException($"No pude determinar el volumen de '{path}'.", new Win32Exception());
        var root = new string(sb, 0, Array.IndexOf(sb, '\0'));
        // CreateFile del volumen: \\.\X: (sin barra final)
        string dev = root.StartsWith(@"\\?\", StringComparison.Ordinal) ? root : root;
        dev = dev.TrimEnd('\\');
        if (dev.StartsWith(@"\\?\", StringComparison.Ordinal)) dev = @"\\.\" + dev.Substring(4);

        using var h = CreateFileW(dev, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h.IsInvalid)
            throw new IOException($"No pude abrir el volumen '{root}'.", new Win32Exception());

        const uint IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x00560000;
        var buf = new byte[1024];
        if (!DeviceIoControl(h, IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, IntPtr.Zero, 0, buf, buf.Length, out _, IntPtr.Zero))
            throw new IOException($"No pude obtener el disco del volumen '{root}'.", new Win32Exception());
        int n = BitConverter.ToInt32(buf, 0);
        if (n < 1) throw new IOException($"El volumen '{root}' no tiene extensiones de disco.");
        // DISK_EXTENT empieza en el offset 8 (alineado a 8): DiskNumber es el primer campo.
        return BitConverter.ToInt32(buf, 8);
    }

    private static Guid? ParseGuid(string? s) =>
        !string.IsNullOrWhiteSpace(s) && Guid.TryParse(s, out var g) && g != Guid.Empty ? g : null;

    private static IEnumerable<ManagementBaseObject> Query(ManagementScope scope, string wql)
    {
        using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(wql));
        foreach (var o in searcher.Get()) yield return o;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumePathNameW(string fileName, [Out] char[] volumePathName, int bufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr inBuf, int inSize, [Out] byte[] outBuf, int outSize, out int returned, IntPtr overlapped);
}
