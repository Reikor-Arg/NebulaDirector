using DiskSavior.Core.Contracts;
using DiskSavior.Core.Copy;
using DiskSavior.Core.DiskOps;
using DiskSavior.Core.Hashing;
using DiskSavior.Core.Native;
using DiskSavior.Core.Zfs;

namespace DiskSavior.Core.Conversion;

/// <summary>Resultado de comparar dos árboles de archivos.</summary>
public sealed record TreeVerifyResult(long Files, long Bytes, IReadOnlyList<string> Differences);

/// <summary>Compara el contenido de dos raíces con hashes releídos del disco (la Verificación completa de la conversión).</summary>
public interface ITreeVerifier
{
    Task<TreeVerifyResult> VerifyAsync(string sourceRoot, string destinationRoot, string phase, IProgressSink progress, CancellationToken ct);
}

/// <summary>
/// Compara por ruta relativa, tamaño y XxHash128 sin caché (<see cref="FileHasher.HashFileUnbuffered"/>). Las exclusiones del motor de Copia
/// (System Volume Information, $RECYCLE.BIN, la carpeta de trabajo...) valen solo en la raíz. No entra en reanálisis (enlaces, junctions).
/// </summary>
public sealed class TreeVerifier : ITreeVerifier
{
    private const int MaxDifferences = 50;

    public Task<TreeVerifyResult> VerifyAsync(string sourceRoot, string destinationRoot, string phase, IProgressSink progress, CancellationToken ct) =>
        Task.Run(() => Verify(sourceRoot, destinationRoot, phase, progress, ct), ct);

    private static TreeVerifyResult Verify(string srcRoot, string dstRoot, string phase, IProgressSink progress, CancellationToken ct)
    {
        var files = new List<(string Rel, long Size)>();
        var pending = new Stack<string>();
        pending.Push("");
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var rel = pending.Pop();
            var dir = LongPath.ToExtended(rel.Length == 0 ? srcRoot : Path.Combine(srcRoot, rel));
            IEnumerable<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(dir).EnumerateFileSystemInfos().ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var e in entries)
            {
                if (Scanner.IsExcluded(rel, e.Name)) continue;
                if (e.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                var r = rel.Length == 0 ? e.Name : Path.Combine(rel, e.Name);
                if (e is DirectoryInfo) pending.Push(r);
                else if (e is FileInfo f) files.Add((r, f.Length));
            }
        }

        long total = files.Sum(f => f.Size), done = 0, count = 0;
        var diffs = new List<string>();
        int more = 0;
        void Diff(string s) { if (diffs.Count < MaxDifferences) diffs.Add(s); else more++; }

        foreach (var (rel, size) in files)
        {
            ct.ThrowIfCancellationRequested();
            var s = Path.Combine(srcRoot, rel);
            var d = Path.Combine(dstRoot, rel);
            progress.Report(new ProgressInfo(phase, rel, done, total, count, files.Count, 0));
            try
            {
                if (!File.Exists(LongPath.ToExtended(d))) { Diff(rel + ": falta en el destino"); }
                else
                {
                    var a = FileHasher.HashFileUnbuffered(s, null, ct);
                    var b = FileHasher.HashFileUnbuffered(d, null, ct);
                    if (a.Length != b.Length) Diff($"{rel}: tamaño {a.Length} y {b.Length}");
                    else if (a.Hash != b.Hash) Diff($"{rel}: el contenido no coincide");
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Diff($"{rel}: {e.Message}");
            }
            done += size; count++;
        }
        progress.Report(new ProgressInfo(phase, null, total, total, count, files.Count, 0));
        if (more > 0) diffs.Add($"... y {more} más");
        return new TreeVerifyResult(count, total, diffs);
    }
}

/// <summary>Cambia la letra de unidad de un pool ZFS ya creado (propiedad driveletter).</summary>
public interface IPoolLetter
{
    Task SetAsync(string pool, char letter, CancellationToken ct);
}

/// <summary><c>zfs.exe set driveletter=X pool</c>, con la ruta de InstallLocation (nunca del PATH).</summary>
public sealed class ZfsPoolLetter : IPoolLetter
{
    private readonly IProcessRunner _runner;
    private readonly IZfsRegistry _registry;
    private readonly DiskText _t;

    public ZfsPoolLetter(IProcessRunner runner, IZfsRegistry registry, DiskText t) { _runner = runner; _registry = registry; _t = t; }

    public static ZfsPoolLetter CreateDefault(DiskText t) => new(ProcessRunner.Default, new WindowsZfsRegistry(), t);

    public Task SetAsync(string pool, char letter, CancellationToken ct)
    {
        if (!ZpoolCli.IsValidPoolName(pool)) throw new InvalidOperationException(_t("zfs.err.nombre", pool));
        if (!char.IsAsciiLetter(letter)) throw new InvalidOperationException(_t("zfs.err.letra", letter));
        var info = _registry.Read();
        if (!info.Installed || string.IsNullOrWhiteSpace(info.InstallLocation)) throw new InvalidOperationException(_t("zfs.err.noinstalado"));
        var exe = Path.Combine(info.InstallLocation, "zfs.exe");
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var r = _runner.Run(exe, $"set driveletter={char.ToUpperInvariant(letter)} {pool}", null, 120_000);
            if (r.ExitCode != 0) throw new InvalidOperationException(_t("zfs.err.cmd", "set driveletter", r.ExitCode, r.Output.Trim()));
        }, ct);
    }
}
