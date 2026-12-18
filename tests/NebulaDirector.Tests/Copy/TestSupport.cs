// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Copy;

namespace NebulaDirector.Tests.Copy;

/// <summary>Carpeta temporal con Origen y Destino: NEBULADIRECTOR_TEST_TMP si está definida,
/// si no D:\Claude\2.NebulaDirector\tmp\DiskSavior\pruebas cuando existe D:\Claude\2.NebulaDirector (PC de desarrollo), si no el temporal del sistema (CI).</summary>
internal sealed class TempTree : IDisposable
{
    public static readonly string Base =
        Environment.GetEnvironmentVariable("NEBULADIRECTOR_TEST_TMP") is { Length: > 0 } env ? env
        : Directory.Exists(@"D:\Claude\2.NebulaDirector") ? @"D:\Claude\2.NebulaDirector\tmp\DiskSavior\pruebas"
        : Path.Combine(Path.GetTempPath(), "NebulaDirectorTests");
    public string Root { get; }
    public string Src => Path.Combine(Root, "origen");
    public string Dst => Path.Combine(Root, "destino");

    public TempTree()
    {
        Root = Path.Combine(Base, Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(Src);
        Directory.CreateDirectory(Dst);
    }

    public string S(string rel) => Path.Combine(Src, rel);
    public string D(string rel) => Path.Combine(Dst, rel);

    public string WriteSrc(string rel, string content)
    {
        var p = S(rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
        return p;
    }

    public string WriteSrcBytes(string rel, byte[] content)
    {
        var p = S(rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, content);
        return p;
    }

    public void Dispose()
    {
        try
        {
            string ext = @"\\?\" + Root;
            foreach (var link in Directory.EnumerateDirectories(ext, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, ReturnSpecialDirectories = false })
                         .Where(d => new DirectoryInfo(d).Attributes.HasFlag(FileAttributes.ReparsePoint)).ToList())
            {
                try { Directory.Delete(link); } catch { }
            }
            foreach (var f in Directory.EnumerateFiles(ext, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
            {
                try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
            }
            Directory.Delete(ext, true);
        }
        catch (Exception e) { Console.Error.WriteLine("LIMPIEZA: " + e); }
    }
}

internal sealed class FakeSnapshotProvider : ISnapshotProvider
{
    public int Calls { get; private set; }
    public ISnapshot Create(string volumeRoot) { Calls++; throw new NotSupportedException("Los tests usan UseSnapshot=false"); }
}

internal sealed class TestProgress : IProgressSink
{
    private readonly object _l = new();
    public List<ProgressInfo> Infos { get; } = new();
    public List<(LogLevel Level, string Message)> Logs { get; } = new();
    public void Report(ProgressInfo p) { lock (_l) Infos.Add(p); }
    public void Log(LogLevel level, string message) { lock (_l) Logs.Add((level, message)); }
}

internal sealed class FixedResolver(ConflictAction action, bool applyToAll) : IConflictResolver
{
    private int _calls;
    public int Calls => _calls;
    public List<string> Seen { get; } = new();
    public ConflictDecision Resolve(ConflictInfo info)
    {
        Interlocked.Increment(ref _calls);
        lock (Seen) Seen.Add(info.RelativePath);
        return new ConflictDecision(action, applyToAll);
    }
}

internal static class Run
{
    public static CopyEngine NewEngine(int parallel = 4) =>
        new(new FakeSnapshotProvider()) { RetryDelayMs = 10, MaxParallelFiles = parallel };

    public static async Task<Report> Copy(TempTree t, ConflictMode mode = ConflictMode.Automatic, IConflictResolver? resolver = null,
                                          CopyEngine? engine = null, TestProgress? progress = null, CancellationToken ct = default,
                                          int readRetries = 1, int writeRetries = 1)
    {
        engine ??= NewEngine();
        var opts = new CopyOptions(t.Src, t.Dst, mode, UseSnapshot: false, ReadRetries: readRetries, WriteRetries: writeRetries);
        return await engine.RunAsync(opts, resolver ?? new FixedResolver(ConflictAction.Skip, false), progress ?? new TestProgress(), ct);
    }

    public static bool CanCreateSymlink(string baseDir)
    {
        string target = Path.Combine(baseDir, "t-" + Guid.NewGuid().ToString("N")[..6]), link = target + "-l";
        try
        {
            Directory.CreateDirectory(target);
            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch { return false; }
        finally
        {
            try { Directory.Delete(link); } catch { }
            try { Directory.Delete(target); } catch { }
        }
    }

    public static void MakeJunction(string link, string target)
    {
        var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using var p = Process.Start(psi)!;
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException("mklink /J falló: " + p.StandardError.ReadToEnd());
    }
}

/// <summary>[Fact] que se saltea sola si no se pueden crear symlinks (hace falta admin o modo desarrollador).</summary>
internal sealed class SymlinkFactAttribute : FactAttribute
{
    public SymlinkFactAttribute()
    {
        try
        {
            Directory.CreateDirectory(TempTree.Base);
            if (!Run.CanCreateSymlink(TempTree.Base))
                Skip = "No se pueden crear symlinks sin admin ni modo desarrollador; lo cubre tests/admin/copia.ps1";
        }
        catch (Exception e) { Skip = "No se pudo probar la creación de symlinks: " + e.Message; }
    }
}
