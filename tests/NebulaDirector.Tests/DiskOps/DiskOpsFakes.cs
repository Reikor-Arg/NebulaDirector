// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Native;
using NebulaDirector.Tests.Clone;

namespace NebulaDirector.Tests.DiskOps;

internal sealed class FakeLayout : IDiskLayout
{
    public List<DiskInfo> Disks { get; set; } = new();
    public LayoutFacts Facts { get; set; } = new();
    public int Reads { get; private set; }
    public IReadOnlyList<DiskView> Read() { Reads++; return LayoutBuilder.Build(Disks, Facts); }
}

internal sealed class FakeStorage : IStorageApi
{
    public List<string> Calls { get; } = new();
    public string? FailOn { get; set; }
    public (long Min, long Max) Supported { get; set; } = (1L << 20, 1L << 40);
    public char? Letter { get; set; }
    public HashSet<char> Used { get; } = new();
    public Action<string>? OnCall { get; set; }
    public (int, long, long, VolumeFileSystem?)? Created { get; private set; }

    private void Rec(string name)
    {
        Calls.Add(name);
        OnCall?.Invoke(name);
        if (FailOn == name) throw new IOException("falla " + name);
    }

    public void AssertDisk(DiskInfo disk) => Rec("AssertDisk");
    public void AssertPartition(PartitionRef partition) => Rec("AssertPartition");
    public CreatedPartition CreatePartition(DiskInfo disk, long offset, long length, VolumeFileSystem? fs)
    { Rec("CreatePartition"); Created = (disk.Number, offset, length, fs); return new CreatedPartition(9, offset); }
    public void DeletePartition(PartitionRef partition) => Rec("DeletePartition");
    public void FormatVolume(PartitionRef partition, VolumeFileSystem fs, string? label, bool full, bool integrity) => Rec($"FormatVolume:{fs}:{label}:{full}:{integrity}");
    public void FormatDevDrive(PartitionRef partition, char letter, string? label) => Rec($"FormatDevDrive:{letter}:{label}");
    public char? CurrentLetter(PartitionRef partition) { Rec("CurrentLetter"); return Letter; }
    public string? CurrentVolumePath(PartitionRef partition) { Rec("CurrentVolumePath"); return @"\\?\Volume{x}\"; }
    public IReadOnlySet<char> LettersInUse() => Used;
    public void AssignLetter(PartitionRef partition, char letter) => Rec($"AssignLetter:{letter}");
    public void RemoveLetter(PartitionRef partition, char letter) => Rec($"RemoveLetter:{letter}");
    public void SetLabel(PartitionRef partition, string label) => Rec($"SetLabel:{label}");
    public (long Min, long Max) GetSupportedSize(PartitionRef partition) { Rec("GetSupportedSize"); return Supported; }
    public void ResizePartition(PartitionRef partition, long newLength) => Rec($"ResizePartition:{newLength}");
    public void Initialize(DiskInfo disk, PartitionStyleKind style) => Rec($"Initialize:{style}");
    public void Clean(DiskInfo disk) => Rec("Clean");
    public void ConvertEmpty(DiskInfo disk, PartitionStyleKind target) => Rec($"ConvertEmpty:{target}");
    public void SetActive(PartitionRef partition) => Rec("SetActive");
    public void Refresh() => Rec("Refresh");
}

internal sealed class FakeRunner : IProcessRunner
{
    public List<(string Exe, string Args)> Calls { get; } = new();
    public Func<string, string, ProcessResult> Handler { get; set; } = (_, _) => new ProcessResult(0, "ok", "");
    public ProcessResult Run(string exe, string args, string? stdin = null, int timeoutMs = 600000)
    { Calls.Add((exe, args)); return Handler(exe, args); }
}

internal sealed class NullProgress : IProgressSink
{
    public List<string> Logs { get; } = new();
    public void Report(ProgressInfo p) { }
    public void Log(LogLevel level, string message) => Logs.Add(message);
}

internal static class DiskOpsData
{
    public const long MiB = 1L << 20;
    public const long GiB = 1L << 30;

    public static PartitionInfo Part(int n, long offMiB, long lenMiB, string? letter = "E", string? fs = "NTFS", Guid? gptType = null,
                                     byte? mbrType = null, bool active = false) =>
        new(n, offMiB * MiB, lenMiB * MiB, mbrType is null ? gptType ?? LayoutBuilder.GptBasicData : null, mbrType is null ? Guid.NewGuid() : null,
            mbrType, active, letter, fs, @"\\?\Volume{" + Guid.NewGuid() + @"}\");

    /// <summary>Disco de datos GPT de 100 GiB: partición 1 (1 MiB, 10 GiB, E) y partición 2 (10 GiB + 1 MiB, 20 GiB, F). Libre desde 30 GiB + 1 MiB.</summary>
    public static DiskInfo DataDisk(int n = 5, bool boot = false, bool system = false, PartitionStyleKind style = PartitionStyleKind.Gpt,
                                    IEnumerable<PartitionInfo>? parts = null) =>
        CloneFakes.Disk(n, 100 * GiB, style, parts ?? new[] { Part(1, 1, 10 * 1024, "E"), Part(2, 10 * 1024 + 1, 20 * 1024, "F") }, boot, system);

    public static (DiskOpsPlanner Planner, FakeLayout Layout) Planner(DiskInfo disk, WindowsEditionKind ed = WindowsEditionKind.Professional,
                                                                     Func<PartitionRef, (long, long)>? size = null, LayoutFacts? facts = null, int build = 26100)
    {
        var layout = new FakeLayout { Disks = { disk }, Facts = facts ?? new LayoutFacts() };
        return (new DiskOpsPlanner(layout, DiskTexts.Keys, ed, size, () => build), layout);
    }

    public static PartitionRef Ref(DiskInfo d, int number)
    {
        var p = d.Partitions.First(x => x.Number == number);
        return new PartitionRef(d, p.Number, p.Offset, p.GptId);
    }
}
