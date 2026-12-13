// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Clone;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.Tests.Clone;

internal static class CloneFakes
{
    public const long MiB = 1024L * 1024;
    public const long GiB = 1024 * MiB;

    public static PartitionInfo Efi(int n, long offMiB, long lenMiB) =>
        new(n, offMiB * MiB, lenMiB * MiB, ClonePlanner.GptEfi, Guid.NewGuid(), null, false, null, "FAT32", null);

    public static PartitionInfo Msr(int n, long offMiB, long lenMiB) =>
        new(n, offMiB * MiB, lenMiB * MiB, ClonePlanner.GptMsr, Guid.NewGuid(), null, false, null, null, null);

    public static PartitionInfo GptNtfs(int n, long offMiB, long lenMiB, string letter = "C") =>
        new(n, offMiB * MiB, lenMiB * MiB, ClonePlanner.GptBasicData, Guid.NewGuid(), null, false, letter, "NTFS", @"\\?\Volume{" + Guid.NewGuid() + @"}\");

    public static PartitionInfo GptRecovery(int n, long offMiB, long lenMiB) =>
        new(n, offMiB * MiB, lenMiB * MiB, ClonePlanner.GptRecovery, Guid.NewGuid(), null, false, null, "NTFS", @"\\?\Volume{" + Guid.NewGuid() + @"}\");

    public static PartitionInfo MbrNtfs(int n, long offBytes, long lenBytes, string? letter, bool active = false, byte type = 0x07) =>
        new(n, offBytes, lenBytes, null, null, type, active, letter, "NTFS", letter == null ? null : @"\\?\Volume{" + Guid.NewGuid() + @"}\");

    public static DiskInfo Disk(int number, long size, PartitionStyleKind style, IEnumerable<PartitionInfo> parts,
                                bool boot = false, bool system = false, int logical = 512, int physical = 4096,
                                string? serial = null) =>
        new(number, "Disco de prueba " + number, serial ?? "SER" + number, size, logical, physical, style, boot, system, parts.ToList());

    /// <summary>Disco de sistema GPT típico de 100 GiB: EFI 100, MSR 16, Windows (el resto), Recovery 1000. Termina en 102399 MiB.</summary>
    public static DiskInfo SystemGpt(int number = 0, long sizeGiB = 100, bool boot = true)
    {
        long size = sizeGiB * GiB;
        return Disk(number, size, PartitionStyleKind.Gpt, new[]
        {
            Efi(1, 1, 100), Msr(2, 101, 16), GptNtfs(3, 117, size / MiB - 117 - 1000 - 1), GptRecovery(4, size / MiB - 1001, 1000),
        }, boot: boot, system: boot);
    }

    public static DiskInfo EmptyDest(int number, long size, PartitionStyleKind style = PartitionStyleKind.Gpt, int logical = 512, int physical = 4096) =>
        Disk(number, size, style, Array.Empty<PartitionInfo>(), logical: logical, physical: physical);

    public static ClonePlan Plan(DiskInfo src, DiskInfo dst, PartitionStyleKind? convert = null,
                                 long? used = null, Func<PartitionInfo, bool>? winload = null)
    {
        var o = new CloneOptions(src.Number, dst.Number, convert);
        return ClonePlanner.Plan(o, src, dst, winload ?? (_ => false), p => used);
    }

    public static string Msg(Action a) => Assert.Throws<InvalidOperationException>(a).Message;
}

internal sealed class FakeEnumerator : IDiskEnumerator
{
    private readonly IReadOnlyList<DiskInfo> _disks;
    public FakeEnumerator(params DiskInfo[] disks) => _disks = disks;
    public IReadOnlyList<DiskInfo> GetDisks() => _disks;
    public int GetDiskNumberForPath(string path) => throw new NotSupportedException();
}

internal sealed class FakeSnapshots : ISnapshotProvider
{
    public ISnapshot Create(string volumeRoot) => throw new NotSupportedException("Sin Windows real.");
}

internal sealed class FakeCopy : ICopyEngine
{
    public Task<Report> RunAsync(CopyOptions options, IConflictResolver resolver, IProgressSink progress, CancellationToken ct) =>
        throw new NotSupportedException("Sin Windows real.");
}
