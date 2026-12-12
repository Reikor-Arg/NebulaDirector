using System.Management;
using DiskSavior.Core.Contracts;
using DiskSavior.Core.Disks;

namespace DiskSavior.Core.DiskOps;

/// <summary>Datos de Windows que no trae el enumerador de discos: etiqueta y uso por volumen, pagefile, BitLocker, miembros de Espacio.</summary>
public sealed class LayoutFacts
{
    public Dictionary<string, (string? Label, long Size, long Free)> Volumes { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<char> PagefileLetters { get; init; } = new();
    public char? SystemLetter { get; init; }
    public HashSet<string> BitLockerVolumes { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<int> PoolDisks { get; init; } = new();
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
        if (p.VolumePath is { } v && facts.BitLockerVolumes.Contains(v)) marks |= LayoutMarks.BitLocker;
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
        return result;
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
                    if (r?["ConversionStatus"] is { } st && Convert.ToUInt32(st) != 0 && v["DeviceID"] is string id) facts.BitLockerVolumes.Add(id);
                }
                catch { }
            }
        }
        catch { }
        return facts;
    }
}
