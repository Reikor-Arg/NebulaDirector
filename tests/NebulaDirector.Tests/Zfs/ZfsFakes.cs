// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Native;
using NebulaDirector.Core.Zfs;

namespace NebulaDirector.Tests.Zfs;

internal static class Fix
{
    private static string Dir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var c = Path.Combine(dir.FullName, "tests", "NebulaDirector.Tests", "Zfs", "Fixtures");
            if (Directory.Exists(c)) return c;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("No se encontró tests/NebulaDirector.Tests/Zfs/Fixtures");
    }

    /// <summary>Salida real (o sintética, si el archivo empieza con "sint-") de zpool/zfs.</summary>
    public static string Read(string name) => File.ReadAllText(Path.Combine(Dir(), name));
}

internal sealed class ScriptedRunner : IProcessRunner
{
    public List<(string Exe, string Args)> Calls { get; } = new();
    public Func<string, ProcessResult> Handler { get; set; } = _ => new ProcessResult(0, "", "");
    public ProcessResult Run(string exe, string args, string? stdin = null, int timeoutMs = 600_000)
    {
        Calls.Add((exe, args));
        return Handler(args);
    }
    public IEnumerable<string> Args => Calls.Select(c => c.Args);
}

internal sealed class FakeZfsRegistry : IZfsRegistry
{
    public ZfsInstallInfo Info { get; set; } = new(true, "2.4.4p1", @"C:\Program Files\OpenZFS On Windows\", true);
    public ZfsInstallInfo Read() => Info;
}

internal sealed class FakeLookup : IPartitionLookup
{
    public Dictionary<Guid, List<(int, int)>> Map { get; } = new();
    public Action? OnCall { get; set; }
    public void Set(Guid g, int disk, int part) => Map[g] = new() { (disk, part) };
    public IReadOnlyList<(int Disk, int Partition)> FindByGuid(Guid gptId)
    {
        OnCall?.Invoke();
        return Map.TryGetValue(gptId, out var l) ? l : new();
    }
}
