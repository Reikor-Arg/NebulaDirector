// SPDX-License-Identifier: GPL-3.0-or-later
using System.Management;
using NebulaDirector.Core.Clone;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Disks;

namespace NebulaDirector.Core.DiskOps;

/// <summary>Volumen de un disco dinámico (Win32_Volume), con el tramo que ocupa en ese disco.</summary>
public sealed record DynamicVolumeFact(string Path, string? Letter, string? Label, string? FileSystem, long Size, long Free, long Offset, long Length);

/// <summary>Disco que MSFT_Disk no lista (dinámico), visto por Win32_DiskDrive.</summary>
public sealed record DynamicDiskFact(int Number, string Model, string? Serial, long SizeBytes, int SectorSize, IReadOnlyList<DynamicVolumeFact> Volumes);

/// <summary>Datos de Windows que no trae el enumerador de discos: etiqueta y uso por volumen, pagefile, BitLocker, miembros de Espacio.</summary>
public sealed class LayoutFacts
{
    public Dictionary<string, (string? Label, long Size, long Free)> Volumes { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<char> PagefileLetters { get; init; } = new();
    public char? SystemLetter { get; init; }
    public HashSet<string> BitLockerVolumes { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Los de BitLockerVolumes con la protección apagada (suspendida): cifrados, pero el arranque no pide clave.</summary>
    public HashSet<string> BitLockerSuspendedVolumes { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<int> PoolDisks { get; init; } = new();
    /// <summary>Discos que Get-Disk/MSFT_Disk no lista: los dinámicos. Se muestran con la marca Dinámico, sin poder operarlos.</summary>
    public List<DynamicDiskFact> DynamicDisks { get; init; } = new();
}

/// <summary>Clasificación pura de particiones y discos (se prueba sin Windows).</summary>
public static class LayoutBuilder
{
    public static readonly Guid GptEfi = new("c12a7328-f81f-11d2-ba4b-00a0c93ec93b");
    public static readonly Guid GptMsr = new("e3c9e316-0b5c-4db8-817d-f92df00215ae");
    public static readonly Guid GptBasicData = new("ebd0a0a2-b9e5-4433-87c0-68b6b72699c7");
    public static readonly Guid GptRecovery = new("de94bba4-06d1-4d40-a16a-bfd50179d6ac");
    public static readonly Guid GptLdmData = new("af9b60a0-1431-4f62-bc68-3311714a69ad");
    public static readonly Guid GptLdmMetadata = new("5808c8aa-7e8f-42e0-85d2-e1e90434cfb3");
    public static readonly Guid GptStorageSpaces = new("e75caf8f-f680-4cee-afa3-b001e56efc2d");
    public static readonly Guid GptSolarisUsr = new("6a898cc3-1dd2-11b2-99a6-080020736631");      // lo que usa OpenZFS para los vdevs
    public static readonly Guid GptSolarisReserved = new("6a945a3b-1dd2-11b2-99a6-080020736631"); // y su partición reservada de 8 MB

    public static PartitionKind KindOf(PartitionInfo p)
    {
        if (p.GptType is { } g)
        {
            if (g == GptEfi) return PartitionKind.Efi;
            if (g == GptMsr) return PartitionKind.Msr;
            if (g == GptRecovery) return PartitionKind.Recovery;
            if (g == GptBasicData) return PartitionKind.Basic;
            if (g == GptSolarisUsr || g == GptSolarisReserved) return PartitionKind.Zfs;
            return PartitionKind.Other;
        }
        return p.MbrType switch
        {
            null => PartitionKind.Unknown,
            0xEE => PartitionKind.Other,
            0xEF => PartitionKind.Efi,
            0x27 => PartitionKind.Recovery,
            0x07 or 0x06 or 0x0B or 0x0C or 0x0E or 0x01 or 0x04 => PartitionKind.Basic,
            _ => PartitionKind.Other,
        };
    }

    public static bool IsDynamic(PartitionInfo p) =>
        p.GptType == GptLdmData || p.GptType == GptLdmMetadata || p.MbrType == 0x42;

    public static LayoutMarks PartitionMarks(DiskInfo disk, PartitionInfo p, PartitionKind kind, LayoutFacts facts)
    {
        var marks = LayoutMarks.None;
        char? letter = p.DriveLetter is { Length: 1 } l ? char.ToUpperInvariant(l[0]) : null;
        if (letter is { } c && (facts.PagefileLetters.Contains(c) || facts.SystemLetter == c)) marks |= LayoutMarks.System;
        // La EFI (o la activa MBR) de un disco de arranque es parte del arranque.
        if ((disk.IsBoot || disk.IsSystem) && (kind == PartitionKind.Efi || (disk.Style == PartitionStyleKind.Mbr && p.IsActive)))
            marks |= LayoutMarks.System;
        if (IsDynamic(p)) marks |= LayoutMarks.Dynamic;
        if (kind == PartitionKind.Zfs) marks |= LayoutMarks.ZfsMember;
        if (p.GptType == GptStorageSpaces) marks |= LayoutMarks.PoolMember;
        if (p.VolumePath is { } v && facts.BitLockerVolumes.Contains(v))
        {
            marks |= LayoutMarks.BitLocker;
            if (facts.BitLockerSuspendedVolumes.Contains(v)) marks |= LayoutMarks.BitLockerSuspended;
        }
        return marks;
    }

    public static IReadOnlyList<DiskView> Build(IReadOnlyList<DiskInfo> disks, LayoutFacts facts)
    {
        var result = new List<DiskView>();
        foreach (var d in disks)
        {
            var views = new List<PartitionView>();
            var diskMarks = LayoutMarks.None;
            if (d.IsBoot || d.IsSystem) diskMarks |= LayoutMarks.System;
            if (facts.PoolDisks.Contains(d.Number)) diskMarks |= LayoutMarks.PoolMember;
            foreach (var p in d.Partitions.OrderBy(x => x.Offset))
            {
                var kind = KindOf(p);
                var marks = PartitionMarks(d, p, kind, facts);
                string? label = null; long? used = null;
                if (p.VolumePath is { } vp && facts.Volumes.TryGetValue(vp, out var vi))
                {
                    label = string.IsNullOrEmpty(vi.Label) ? null : vi.Label;
                    if (vi.Size > 0 && vi.Free >= 0 && vi.Free <= vi.Size) used = vi.Size - vi.Free;
                }
                views.Add(new PartitionView(p, kind, marks, label, used));
                // Un disco hereda dinámico, miembro de pool/ZFS, BitLocker y sistema de cualquiera de sus particiones.
                diskMarks |= marks;
            }
            result.Add(new DiskView(d, views, UnallocatedSpaces.Compute(d.SizeBytes, d.Partitions), diskMarks));
        }
        var known = disks.Select(x => x.Number).ToHashSet();
        foreach (var dd in facts.DynamicDisks.Where(x => !known.Contains(x.Number)).OrderBy(x => x.Number))
            result.Add(DynamicView(dd));
        return result;
    }

    /// <summary>
    /// Vista de un disco dinámico: solo se muestra. Estilo Mbr (no se sabe cuál es de verdad) para que "inicializar" se rechace siempre,
    /// sin espacio sin asignar (no se calcula) y con la marca Dinámico en el disco y en cada volumen.
    /// </summary>
    internal static DiskView DynamicView(DynamicDiskFact dd)
    {
        var parts = new List<PartitionInfo>();
        var views = new List<PartitionView>();
        int n = 0;
        foreach (var v in dd.Volumes.OrderBy(x => x.Offset))
        {
            var info = new PartitionInfo(++n, v.Offset, v.Length, null, null, 0x42, false, v.Letter, v.FileSystem, v.Path);
            parts.Add(info);
            long? used = v.Size > 0 && v.Free >= 0 && v.Free <= v.Size ? v.Size - v.Free : null;
            views.Add(new PartitionView(info, PartitionKind.Other, LayoutMarks.Dynamic, string.IsNullOrEmpty(v.Label) ? null : v.Label, used));
        }
        var disk = new DiskInfo(dd.Number, dd.Model, dd.Serial, dd.SizeBytes, dd.SectorSize, dd.SectorSize,
                                PartitionStyleKind.Mbr, false, false, parts);
        return new DiskView(disk, views, Array.Empty<UnallocatedSpace>(), LayoutMarks.Dynamic);
    }
}

/// <summary>Lee el layout real: DiskEnumerator (MSFT_Disk/MSFT_Partition) más MSFT_Volume, pagefile y BitLocker.</summary>
public sealed class LayoutReader : IDiskLayout
{
    private const string StorageScope = @"root\Microsoft\Windows\Storage";
    private readonly IDiskEnumerator _disks;
    private readonly Func<LayoutFacts> _facts;

    public LayoutReader() : this(new DiskEnumerator(), ReadFactsFromWmi) { }
    public LayoutReader(IDiskEnumerator disks, Func<LayoutFacts> facts) { _disks = disks; _facts = facts; }

    public IReadOnlyList<DiskView> Read() => LayoutBuilder.Build(_disks.GetDisks(), _facts());

    public static LayoutFacts ReadFactsFromWmi()
    {
        var facts = new LayoutFacts
        {
            SystemLetter = Environment.SystemDirectory.Length > 0 ? char.ToUpperInvariant(Environment.SystemDirectory[0]) : null,
        };
        var scope = new ManagementScope(StorageScope);
        scope.Connect();

        using (var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM MSFT_Volume")))
            foreach (ManagementBaseObject v in s.Get())
            {
                if (v["Path"] is not string path || path.Length == 0) continue;
                long size = v["Size"] is { } sz ? Convert.ToInt64(sz) : 0;
                long free = v["SizeRemaining"] is { } fr ? Convert.ToInt64(fr) : -1;
                facts.Volumes[path] = (v["FileSystemLabel"] as string, size, free);
            }

        // Miembros de un Espacio de almacenamiento: MSFT_PhysicalDisk con CannotPoolReason "In a Pool" (2).
        try
        {
            using var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM MSFT_PhysicalDisk"));
            foreach (ManagementBaseObject pd in s.Get())
            {
                if (pd["CannotPoolReason"] is not ushort[] reasons || !reasons.Contains((ushort)2)) continue;
                if (int.TryParse(pd["DeviceId"] as string, out var n)) facts.PoolDisks.Add(n);
            }
        }
        catch { /* sin datos de pools: queda vacío */ }

        try { ReadDynamicDisks(facts, scope); }
        catch { /* sin datos de discos dinámicos: no se muestran */ }

        try
        {
            using var s = new ManagementObjectSearcher(@"root\cimv2", "SELECT Name FROM Win32_PageFileUsage");
            foreach (ManagementBaseObject pf in s.Get())
                if (pf["Name"] is string n && n.Length >= 2 && n[1] == ':') facts.PagefileLetters.Add(char.ToUpperInvariant(n[0]));
        }
        catch { }

        // BitLocker: Win32_EncryptableVolume.GetConversionStatus != 0 (necesita admin; sin admin queda vacío).
        try
        {
            var bl = new ManagementScope(@"root\CIMV2\Security\MicrosoftVolumeEncryption");
            bl.Connect();
            using var s = new ManagementObjectSearcher(bl, new ObjectQuery("SELECT * FROM Win32_EncryptableVolume"));
            foreach (ManagementObject v in s.Get())
            {
                try
                {
                    var prm = v.GetMethodParameters("GetConversionStatus"); prm["PrecisionFactor"] = 0u;
                    var r = v.InvokeMethod("GetConversionStatus", prm, null);
                    if (r?["ConversionStatus"] is { } st && Convert.ToUInt32(st) != 0 && v["DeviceID"] is string id)
                    {
                        facts.BitLockerVolumes.Add(id);
                        // ProtectionStatus 0 = protección apagada (suspendida); 1 = activa; 2 = desconocida.
                        var pr = v.InvokeMethod("GetProtectionStatus", null, null);
                        if (pr?["ProtectionStatus"] is { } ps && Convert.ToUInt32(ps) == 0) facts.BitLockerSuspendedVolumes.Add(id);
                    }
                }
                catch { }
            }
        }
        catch { }
        return facts;
    }

    /// <summary>
    /// Get-Disk no lista los discos dinámicos: se buscan los de Win32_DiskDrive que MSFT_Disk no tiene, y sus volúmenes
    /// (Win32_Volume) se asignan al disco por los tramos del volumen (IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS).
    /// </summary>
    private static void ReadDynamicDisks(LayoutFacts facts, ManagementScope storage)
    {
        var known = new HashSet<int>();
        using (var s = new ManagementObjectSearcher(storage, new ObjectQuery("SELECT Number FROM MSFT_Disk")))
            foreach (ManagementBaseObject d in s.Get()) known.Add(Convert.ToInt32(d["Number"]));

        var drives = new Dictionary<int, (string Model, string? Serial, long Size, int Sector)>();
        using (var s = new ManagementObjectSearcher(@"root\cimv2", "SELECT Index, Model, SerialNumber, Size, BytesPerSector FROM Win32_DiskDrive"))
            foreach (ManagementBaseObject d in s.Get())
            {
                int n = Convert.ToInt32(d["Index"]);
                if (known.Contains(n)) continue;
                drives[n] = (((d["Model"] as string) ?? "").Trim(), (d["SerialNumber"] as string)?.Trim(),
                             d["Size"] is { } sz ? Convert.ToInt64(sz) : 0, d["BytesPerSector"] is { } bps ? Convert.ToInt32(bps) : 512);
            }
        if (drives.Count == 0) return;

        var vols = new Dictionary<int, List<DynamicVolumeFact>>();
        using (var s = new ManagementObjectSearcher(@"root\cimv2", "SELECT DeviceID, DriveLetter, Label, FileSystem, Capacity, FreeSpace FROM Win32_Volume"))
            foreach (ManagementBaseObject v in s.Get())
            {
                if (v["DeviceID"] is not string id || id.Length == 0) continue;
                List<VolumeExtent> ext;
                try { ext = DiskTools.GetVolumeExtents(id); } catch { continue; }
                string? letter = v["DriveLetter"] is string dl && dl.Length > 0 ? dl.TrimEnd(':') : null;
                long cap = v["Capacity"] is { } c ? Convert.ToInt64(c) : 0, free = v["FreeSpace"] is { } f ? Convert.ToInt64(f) : -1;
                foreach (var e in ext.Where(e => drives.ContainsKey(e.DiskNumber)))
                {
                    if (!vols.TryGetValue(e.DiskNumber, out var l)) vols[e.DiskNumber] = l = new();
                    l.Add(new DynamicVolumeFact(id, letter, v["Label"] as string, v["FileSystem"] as string, cap, free, e.Offset, e.Length));
                }
            }
        foreach (var (n, d) in drives.OrderBy(x => x.Key))
            facts.DynamicDisks.Add(new DynamicDiskFact(n, d.Model, d.Serial, d.Size, d.Sector,
                vols.TryGetValue(n, out var vl) ? vl : new List<DynamicVolumeFact>()));
    }
}
