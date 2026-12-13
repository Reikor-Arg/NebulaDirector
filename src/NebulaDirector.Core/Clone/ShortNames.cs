// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.Core.Clone;

/// <summary>
/// Pasada posterior a la copia por archivos (Method "Archivos"): lee los nombres cortos 8.3 del Origen y los
/// aplica en el Destino con SetFileShortNameW (hace falta SeRestorePrivilege: el programa corre como admin).
/// El motor de Copia no los copia; sin esto el Destino genera nombres 8.3 propios y distintos.
/// </summary>
internal static class ShortNames
{
    public sealed record Result(int Applied, int AlreadyOk, int Failed, string? FirstError);

    internal readonly record struct Entry(string Name, string Alt, bool IsDir);

    /// <summary>Qué hay que hacer en una carpeta: lo que ya está igual, lo que falta en el Destino y los nombres a poner.</summary>
    internal sealed record DirPlan(int Same, int Missing, List<(string Name, string Alt)> ToSet);

    /// <summary>
    /// Compara los nombres cortos de una carpeta del Origen con los del Destino. Solo cuentan las entradas del Origen que tienen
    /// nombre corto; el Destino se indexa una sola vez por nombre (sin distinguir mayúsculas).
    /// </summary>
    internal static DirPlan Compare(IReadOnlyList<Entry> src, IReadOnlyList<Entry> dst)
    {
        var byName = new Dictionary<string, string>(dst.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var e in dst) byName[e.Name] = e.Alt;
        int same = 0, missing = 0;
        var toSet = new List<(string, string)>();
        foreach (var e in src)
        {
            if (e.Alt.Length == 0) continue;
            if (!byName.TryGetValue(e.Name, out var cur)) { missing++; continue; }
            if (string.Equals(cur, e.Alt, StringComparison.OrdinalIgnoreCase)) same++;
            else toSet.Add((e.Name, e.Alt));
        }
        return new DirPlan(same, missing, toSet);
    }

    public const string Phase = "Nombres cortos";

    public static Result Apply(string srcRoot, string dstRoot, CancellationToken ct, Action<string>? log = null,
                               IProgressSink? progress = null, int? parallelism = null)
    {
        EnablePrivileges();
        int applied = 0, same = 0, discovered = 1, done = 0;
        var pending = new System.Collections.Concurrent.ConcurrentBag<(string Dst, string Short)>();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long lastReport = -1000;
        void Report(string? current, bool force)
        {
            if (progress is null) return;
            long now = sw.ElapsedMilliseconds, prev = Interlocked.Read(ref lastReport);
            if (!force && (now - prev < 250 || Interlocked.CompareExchange(ref lastReport, now, prev) != prev)) return;
            if (force) Interlocked.Exchange(ref lastReport, now);
            progress.Report(new ProgressInfo(Phase, current, 0, 0, Volatile.Read(ref done), Volatile.Read(ref discovered), 0));
        }

        var opts = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = parallelism ?? Math.Clamp(Environment.ProcessorCount, 2, 8) };
        var level = new List<string> { "" };
        while (level.Count > 0)
        {
            var next = new System.Collections.Concurrent.ConcurrentBag<string>();
            Parallel.ForEach(level, opts, rel =>
            {
                var srcEntries = List(Path.Combine(srcRoot, rel));
                if (srcEntries is not null)
                {
                    foreach (var e in srcEntries)
                        if (e.IsDir) { next.Add(rel.Length == 0 ? e.Name : Path.Combine(rel, e.Name)); Interlocked.Increment(ref discovered); }
                    if (srcEntries.Any(e => e.Alt.Length > 0))
                    {
                        var dstDir = Path.Combine(dstRoot, rel);
                        var plan = Compare(srcEntries, List(dstDir) ?? new List<Entry>());
                        Interlocked.Add(ref same, plan.Same);
                        foreach (var (name, alt) in plan.ToSet)
                        {
                            var dst = Path.Combine(dstDir, name);
                            switch (TrySet(dst, alt, out _))
                            {
                                case Outcome.Applied: Interlocked.Increment(ref applied); break;
                                case Outcome.Same: Interlocked.Increment(ref same); break;
                                case Outcome.Missing: break;
                                default: pending.Add((dst, alt)); break;
                            }
                        }
                    }
                }
                Interlocked.Increment(ref done);
                Report(rel.Length == 0 ? "\\" : rel, false);
            });
            level = next.ToList();
        }
        Report(null, true);

        // Segunda vuelta: un nombre corto puede haber estado ocupado por otro archivo que recién ahora lo soltó.
        int failed = 0; string? first = null;
        foreach (var (dst, alt) in pending)
        {
            ct.ThrowIfCancellationRequested();
            switch (TrySet(dst, alt, out var err))
            {
                case Outcome.Applied: applied++; break;
                case Outcome.Same: same++; break;
                case Outcome.Missing: break;
                default:
                    failed++; first ??= $"{dst} -> {alt}: {err}";
                    log?.Invoke($"No pude poner el nombre corto {alt} a {dst}: {err}");
                    break;
            }
        }
        return new Result(applied, same, failed, first);
    }

    private enum Outcome { Applied, Same, Missing, Failed }

    private static Outcome TrySet(string dst, string alt, out string? error)
    {
        error = null;
        var ext = ToExtended(dst);
        var current = AltNameOf(ext);
        if (current == null && !PathExists(ext)) return Outcome.Missing;
        if (string.Equals(current, alt, StringComparison.OrdinalIgnoreCase)) return Outcome.Same;
        using var h = CreateFileW(ext, DELETE | FILE_WRITE_ATTRIBUTES | GENERIC_READ, 7, IntPtr.Zero, 3,
                                  FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
        if (h.IsInvalid) { error = new Win32Exception(Marshal.GetLastWin32Error()).Message; return Outcome.Failed; }
        if (!SetFileShortNameW(h, alt)) { error = new Win32Exception(Marshal.GetLastWin32Error()).Message; return Outcome.Failed; }
        return Outcome.Applied;
    }

    /// <summary>Lista una carpeta una sola vez (sin seguir enlaces): nombre, nombre 8.3 y si es carpeta real (no reanálisis). null si no se puede listar.</summary>
    internal static List<Entry>? List(string dir)
    {
        var res = new List<Entry>();
        var h = FindFirstFileExW(ToExtended(dir).TrimEnd('\\') + @"\*", 0, out var fd, 0, IntPtr.Zero, 2);
        if (h == new IntPtr(-1)) return null;
        try
        {
            do
            {
                var name = fd.cFileName;
                if (name is "." or "..") continue;
                bool isDir = (fd.dwFileAttributes & 0x10) != 0, reparse = (fd.dwFileAttributes & 0x400) != 0;
                res.Add(new Entry(name, fd.cAlternateFileName ?? "", isDir && !reparse));
            } while (FindNextFileW(h, out fd));
        }
        finally { FindClose(h); }
        return res;
    }

    private static string? AltNameOf(string extendedPath)
    {
        var h = FindFirstFileExW(extendedPath, 0, out var fd, 0, IntPtr.Zero, 0);
        if (h == new IntPtr(-1)) return null;
        FindClose(h);
        return fd.cAlternateFileName ?? "";
    }

    private static bool PathExists(string extendedPath) => GetFileAttributesW(extendedPath) != 0xFFFFFFFF;

    internal static string ToExtended(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + path.Substring(2);
        return @"\\?\" + path;
    }

    private static void EnablePrivileges()
    {
        if (!OpenProcessToken(GetCurrentProcess(), 0x20 | 0x8, out var token)) return;   // ADJUST_PRIVILEGES | QUERY
        using (token)
            foreach (var name in new[] { "SeRestorePrivilege", "SeBackupPrivilege" })
            {
                if (!LookupPrivilegeValueW(null, name, out var luid)) continue;
                var tp = new TOKEN_PRIVILEGES { Count = 1, Luid = luid, Attributes = 2 };
                AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
            }
    }

    private const uint DELETE = 0x10000, FILE_WRITE_ATTRIBUTES = 0x100, GENERIC_READ = 0x80000000;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000, FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
    private struct WIN32_FIND_DATAW
    {
        public uint dwFileAttributes;
        public long ftCreationTime, ftLastAccessTime, ftLastWriteTime;
        public uint nFileSizeHigh, nFileSizeLow, dwReserved0, dwReserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string cFileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string cAlternateFileName;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TOKEN_PRIVILEGES { public uint Count; public long Luid; public uint Attributes; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstFileExW(string name, int infoLevel, out WIN32_FIND_DATAW data, int searchOp, IntPtr filter, int flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool FindNextFileW(IntPtr h, out WIN32_FIND_DATAW data);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FindClose(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFileAttributesW(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetFileShortNameW(SafeFileHandle h, string shortName);
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out SafeFileHandle token);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LookupPrivilegeValueW(string? system, string name, out long luid);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(SafeFileHandle token, bool disableAll, ref TOKEN_PRIVILEGES tp, uint len, IntPtr prev, IntPtr retLen);
}
