// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Raid;
using NebulaDirector.Tests.Clone;

namespace NebulaDirector.Tests.Raid;

internal sealed class FakeSpacesApi : ISpacesApi
{
    public List<PhysicalDiskState> Physical { get; } = new();
    public List<StoragePoolInfo> PoolList { get; } = new();
    public List<string> Calls { get; } = new();
    public string? FailOn { get; set; }

    private void Rec(string call, string name)
    {
        Calls.Add(call);
        if (FailOn == name) throw new IOException("falla " + name);
    }

    public IReadOnlyList<PhysicalDiskState> PhysicalDisks() => Physical;
    public IReadOnlyList<StoragePoolInfo> Pools() => PoolList.ToList();

    public void CreatePool(string name, IReadOnlyList<PhysicalDiskState> disks)
    {
        Rec($"CreatePool:{name}:{string.Join(",", disks.Select(d => d.Number))}", "CreatePool");
        PoolList.Add(new StoragePoolInfo(name, disks.Sum(d => d.SizeBytes), 0, disks.Select(d => d.Number).ToList(), new List<VirtualDiskInfo>(),
            disks.Select(d => new PoolMemberInfo(d.Number, d.Model, d.Serial, d.UniqueId, d.SizeBytes)).ToList(), "pool-" + name));
    }

    public long? CreatedSizeOverride { get; set; }
    public List<string> DeletedIds { get; } = new();

    public VirtualDiskCreated CreateVirtualDisk(string pool, string? poolId, string name, ResiliencyKind resiliency, int dataCopies, int columns, long sizeBytes, bool thin)
    {
        Rec($"CreateVirtualDisk:{pool}:{name}:{resiliency}:{dataCopies}:{columns}:{sizeBytes}:{thin}", "CreateVirtualDisk");
        var i = PoolList.FindIndex(p => p.Name == pool);
        var vd = new VirtualDiskInfo(name, resiliency, dataCopies, CreatedSizeOverride ?? sizeBytes, sizeBytes * 2, thin, "Healthy", "OK", 9, "vd-" + name);
        PoolList[i] = PoolList[i] with { VirtualDisks = PoolList[i].VirtualDisks!.Append(vd).ToList() };
        return new VirtualDiskCreated(9, CreatedSizeOverride ?? sizeBytes);
    }

    public void InitializeAndFormat(int diskNumber, VolumeFileSystem fs, string label, char? letter) =>
        Rec($"InitializeAndFormat:{diskNumber}:{fs}:{label}:{letter}", "InitializeAndFormat");

    public void DeleteVirtualDisk(StoragePoolInfo pool, VirtualDiskInfo disk)
    {
        Rec($"DeleteVirtualDisk:{pool.Name}:{disk.Name}", "DeleteVirtualDisk");
        DeletedIds.Add(disk.Id ?? "-");
    }

    public void DeletePool(StoragePoolInfo pool)
    {
        Rec($"DeletePool:{pool.Name}", "DeletePool");
        DeletedIds.Add(pool.Id ?? "-");
        PoolList.RemoveAll(p => pool.Id is not null ? p.Id == pool.Id : p.Name == pool.Name);
    }
}

internal static class RaidData
{
    public const long GiB = 1024L * 1024 * 1024;

    public static DiskInfo Disk(int n, long gib, IEnumerable<PartitionInfo>? parts = null, bool boot = false, string? serial = null) =>
        CloneFakes.Disk(n, gib * GiB, PartitionStyleKind.Raw, parts ?? Array.Empty<PartitionInfo>(), boot, false, serial: serial ?? "SER" + n);

    public static PhysicalDiskState Physical(DiskInfo d, bool canPool = true) =>
        new(d.Number, d.Model, d.Serial, "UID" + d.Number, d.SizeBytes, canPool, canPool ? null : "2");

    /// <summary>StorageSpaces sobre un fake: discos 1..n con los tamaños en GiB.</summary>
    public static (StorageSpaces Spaces, FakeSpacesApi Api, List<DiskInfo> Disks, List<DiskInfo> Asserted) Make(params long[] gib)
    {
        var api = new FakeSpacesApi();
        var disks = gib.Select((g, i) => Disk(i + 1, g)).ToList();
        api.Physical.AddRange(disks.Select(d => Physical(d)));
        var asserted = new List<DiskInfo>();
        var s = new StorageSpaces(api, DiskTexts.Keys, () => disks, asserted.Add, () => new HashSet<char>());
        return (s, api, disks, asserted);
    }
}
