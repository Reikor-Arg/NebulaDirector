// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using NebulaDirector.Core.Clone;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Copy;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Hashing;
using NebulaDirector.Core.Native;
using NebulaDirector.Core.Zfs;

namespace NebulaDirector.Core.Conversion;

/// <summary>Resultado de comparar dos árboles de archivos.</summary>
public sealed record TreeVerifyResult(long Files, long Bytes, IReadOnlyList<string> Differences);

/// <summary>Compara el contenido de dos raíces con hashes releídos del disco (la Verificación completa de la conversión).</summary>
public interface ITreeVerifier
{
    Task<TreeVerifyResult> VerifyAsync(string sourceRoot, string destinationRoot, string phase, IProgressSink progress, CancellationToken ct);

    /// <summary>Huella rápida del árbol (ruta, tamaño y fecha de modificación de cada archivo; sin leer contenido). Dos huellas distintas = el árbol cambió.</summary>
    Task<string> SignatureAsync(string root, CancellationToken ct);
}

/// <summary>
/// Bloquea las escrituras en A entre la Verificación y el borrado (lo escrito después de verificar se perdería). Idempotente.
/// El atributo "solo lectura" del volumen sobrevive a un reinicio del proceso (queda en el volumen), por eso se vuelve a pedir al retomar.
/// </summary>
public interface ISourceLock
{
    void SetReadOnly(char letter, bool readOnly);
}

/// <summary>Sin bloqueo (para quien no tiene cómo): la comparación de la huella antes de borrar sigue siendo obligatoria.</summary>
public sealed class NoSourceLock : ISourceLock
{
    public void SetReadOnly(char letter, bool readOnly) { }
}

/// <summary><c>diskpart: select volume X / attributes volume set|clear readonly</c>. Validado en VM: con la NTFS montada y con un archivo abierto, "attributes volume set readonly" bloquea archivos nuevos, borrados y la escritura por handles ya abiertos; "clear readonly" lo deja como estaba.</summary>
public sealed class DiskpartSourceLock : ISourceLock
{
    public void SetReadOnly(char letter, bool readOnly)
    {
        if (!char.IsAsciiLetter(letter)) throw new ArgumentException("letra inválida", nameof(letter));
        DiskTools.Diskpart($"select volume {char.ToUpperInvariant(letter)}", readOnly ? "attributes volume set readonly" : "attributes volume clear readonly");
    }
}

/// <summary>
/// Compara por ruta relativa, tamaño y XxHash128 sin caché (<see cref="FileHasher.HashFileUnbuffered"/>). Las exclusiones del motor de Copia
/// (System Volume Information, $RECYCLE.BIN, la carpeta de trabajo...) valen solo en la raíz. No entra en reanálisis de enlace o junction
/// (los de datos: WOF, dedup, nube... se verifican como archivos). Una carpeta que no se puede listar es una diferencia.
/// </summary>
public sealed class TreeVerifier : ITreeVerifier
{
    private const int MaxDifferences = 50;
    private const int FindExInfoBasic = 1, FIND_FIRST_EX_LARGE_FETCH = 2;

    public Task<TreeVerifyResult> VerifyAsync(string sourceRoot, string destinationRoot, string phase, IProgressSink progress, CancellationToken ct) =>
        Task.Run(() => Verify(sourceRoot, destinationRoot, phase, progress, ct), ct);

    public Task<string> SignatureAsync(string root, CancellationToken ct) => Task.Run(() =>
    {
        var files = Walk(root, ct, out var unlisted);
        var sb = new StringBuilder();
        foreach (var u in unlisted) sb.Append("U|").Append(u).Append('\n');
        foreach (var f in files.OrderBy(x => x.Rel, StringComparer.OrdinalIgnoreCase))
            sb.Append(f.Rel).Append('|').Append(f.Size).Append('|').Append(f.Write).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }, ct);

    /// <summary>Todos los archivos del árbol (con su tamaño y fecha de modificación) y las carpetas que no se pudieron listar.</summary>
    private static List<(string Rel, long Size, long Write)> Walk(string srcRoot, CancellationToken ct, out List<string> unlisted)
    {
        var files = new List<(string Rel, long Size, long Write)>();
        unlisted = new List<string>();
        var pending = new Stack<string>();
        pending.Push("");
        var invalid = new IntPtr(-1);
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var rel = pending.Pop();
            var dir = LongPath.ToExtended(rel.Length == 0 ? srcRoot : Path.Combine(srcRoot, rel)).TrimEnd('\\');
            var h = Win32.FindFirstFileExW(dir + "\\*", FindExInfoBasic, out var d, 0, IntPtr.Zero, FIND_FIRST_EX_LARGE_FETCH);
            if (h == invalid)
            {
                int err = Marshal.GetLastWin32Error();
                if (err != Win32.ERROR_FILE_NOT_FOUND) unlisted.Add((rel.Length == 0 ? "\\" : rel) + ": " + Win32.Error(err, "FindFirstFileEx").Message);
                continue;
            }
            try
            {
                do
                {
                    var name = d.cFileName ?? "";
                    if (name is "." or ".." or "") continue;
                    if (Scanner.IsExcluded(rel, name)) continue;
                    var r = rel.Length == 0 ? name : Path.Combine(rel, name);
                    bool reparse = (d.dwFileAttributes & Win32.ATTR_REPARSE) != 0;
                    if (reparse && !Win32.IsDataReparse(d.dwReserved0)) continue;   // enlace o junction: no se sigue
                    if ((d.dwFileAttributes & Win32.ATTR_DIRECTORY) != 0) pending.Push(r);
                    else files.Add((r, ((long)d.nFileSizeHigh << 32) | d.nFileSizeLow, d.ftLastWriteTime.ToLong()));
                } while (Win32.FindNextFileW(h, out d));
                int e = Marshal.GetLastWin32Error();
                if (e != Win32.ERROR_NO_MORE_FILES) unlisted.Add((rel.Length == 0 ? "\\" : rel) + ": " + Win32.Error(e, "FindNextFile").Message);
            }
            finally { Win32.FindClose(h); }
        }
        return files;
    }

    private static TreeVerifyResult Verify(string srcRoot, string dstRoot, string phase, IProgressSink progress, CancellationToken ct)
    {
        var files = Walk(srcRoot, ct, out var unlisted);
        long total = files.Sum(f => f.Size), done = 0, count = 0;
        var diffs = new List<string>();
        int more = 0;
        void Diff(string s) { if (diffs.Count < MaxDifferences) diffs.Add(s); else more++; }
        foreach (var u in unlisted) Diff("carpeta ilegible: " + u);

        foreach (var (rel, size, _) in files)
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

    /// <summary>La letra que tiene la propiedad driveletter del pool ahora (null = sin letra o no se pudo leer).</summary>
    Task<char?> GetAsync(string pool, CancellationToken ct);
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

    public Task<char?> GetAsync(string pool, CancellationToken ct)
    {
        if (!ZpoolCli.IsValidPoolName(pool)) throw new InvalidOperationException(_t("zfs.err.nombre", pool));
        var info = _registry.Read();
        if (!info.Installed || string.IsNullOrWhiteSpace(info.InstallLocation)) throw new InvalidOperationException(_t("zfs.err.noinstalado"));
        var exe = Path.Combine(info.InstallLocation, "zfs.exe");
        return Task.Run<char?>(() =>
        {
            ct.ThrowIfCancellationRequested();
            var r = _runner.Run(exe, $"get -Hp driveletter {pool}", null, 120_000);
            if (r.ExitCode != 0) throw new InvalidOperationException(_t("zfs.err.cmd", "get driveletter", r.ExitCode, r.Output.Trim()));
            var props = ZpoolParsers.ParseGet(r.StdOut);
            if (props.TryGetValue(pool, out var p) && p.TryGetValue("driveletter", out var v) && v.Value.Trim().TrimEnd(':') is { Length: 1 } l && char.IsAsciiLetter(l[0]))
                return char.ToUpperInvariant(l[0]);
            return null;
        }, ct);
    }
}
