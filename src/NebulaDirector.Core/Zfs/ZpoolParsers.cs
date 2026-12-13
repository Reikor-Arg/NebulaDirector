// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using System.Text.RegularExpressions;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.Core.Zfs;

public sealed record ZpoolListRow(string Name, long Size, long Allocated, long Free, int? Fragmentation, int? Capacity, string Health);

/// <summary>Fila de vdev de <c>zpool list -v -Hp</c>. IsGroup = mirror-0, raidz1-0, indirect-0...; Size/Allocated/Free vienen en "-" para indirect.</summary>
public sealed record ZpoolVdevRow(string Name, long? Size, long? Allocated, long? Free, string Health, bool IsGroup);

public sealed record ZpoolListFull(ZpoolListRow Pool, IReadOnlyList<ZpoolVdevRow> Vdevs);

public enum ZpoolScanKind { None, ScrubInProgress, ScrubFinished, ScrubCanceled, ResilverInProgress, ResilverFinished, Other }

public sealed record ZpoolScan(ZpoolScanKind Kind, double? PercentDone, long Errors, string Raw);

/// <summary>Fila de la sección config de <c>zpool status</c>. Depth 0 = el pool, 1 = vdev de primer nivel, 2 = hijo.</summary>
public sealed record ZpoolStatusVdev(string Name, string State, long Read, long Write, long Cksum, int Depth);

public sealed record ZpoolStatus(string Pool, string State, ZpoolScan Scan, bool RemoveInProgress, string? RemoveText,
                                 IReadOnlyList<ZpoolStatusVdev> Vdevs, string? ErrorsText)
{
    /// <summary>Nombres de los dispositivos hoja (sin el pool ni mirror-0/raidz1-0).</summary>
    public IEnumerable<string> Leaves => Vdevs.Where(v => v.Depth > 0 && !ZpoolParsers.IsGroupName(v.Name)).Select(v => v.Name);
}

/// <summary>Valor y origen de una propiedad (<c>atime on temporary</c>: el origen "temporary" es normal en OpenZFS for Windows).</summary>
public sealed record ZfsProperty(string Value, string Source);

public sealed record ZfsDatasetRow(string Name, long Used, long Available, long Referenced, string Mountpoint);

public sealed record ZpoolImportable(string Name, string Id, string State, IReadOnlyList<string> Vdevs);

/// <summary>Lectura de la salida de zpool/zfs (formatos medidos en la VM el 2026-12-11; ver tests/.../Zfs/Fixtures).</summary>
public static partial class ZpoolParsers
{
    private static readonly Regex GroupName = new(@"^(mirror|raidz[123]?|draid\S*|spare|log|cache|special|dedup|replacing|indirect)(-\d+)?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static bool IsGroupName(string name) => GroupName.IsMatch(name);

    private static IEnumerable<string> Lines(string text) => text.Replace("\r", "").Split('\n');

    private static long? Num(string s) => long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    // ---- zpool list -Hp / zpool list -v -Hp ----

    /// <summary>Solo las filas de pool (las que no empiezan con tab).</summary>
    public static IReadOnlyList<ZpoolListRow> ParseList(string text) => ParseListFull(text).Select(p => p.Pool).ToList();

    public static IReadOnlyList<ZpoolListFull> ParseListFull(string text)
    {
        var res = new List<ZpoolListFull>();
        ZpoolListRow? cur = null;
        List<ZpoolVdevRow>? vd = null;
        foreach (var raw in Lines(text))
        {
            if (raw.Length == 0) continue;
            var f = raw.Split('\t');
            if (raw[0] == '\t')
            {
                if (cur is null || f.Length < 11) continue;
                var name = f[1].Trim();
                vd!.Add(new ZpoolVdevRow(name, Num(f[2]), Num(f[3]), Num(f[4]), f[10].Trim(), IsGroupName(name)));
                continue;
            }
            // nombre size alloc free ckpoint expandsz frag cap dedup health altroot
            if (f.Length < 10 || Num(f[1]) is not { } size) continue;
            if (cur is not null) res.Add(new ZpoolListFull(cur, vd!));
            cur = new ZpoolListRow(f[0], size, Num(f[2]) ?? 0, Num(f[3]) ?? 0, (int?)Num(f[6]), (int?)Num(f[7]), f[9]);
            vd = new List<ZpoolVdevRow>();
        }
        if (cur is not null) res.Add(new ZpoolListFull(cur, vd!));
        return res;
    }

    /// <summary>Disposición según los grupos de la lista: mirror-N, raidzN-N; sin grupos es stripe; null si no hay vdevs.</summary>
    public static ZpoolLayout? InferLayout(IReadOnlyList<ZpoolVdevRow> vdevs)
    {
        foreach (var v in vdevs)
        {
            var n = v.Name.ToLowerInvariant();
            if (n.StartsWith("mirror")) return ZpoolLayout.Mirror;
            if (n.StartsWith("raidz3")) return ZpoolLayout.RaidZ3;
            if (n.StartsWith("raidz2")) return ZpoolLayout.RaidZ2;
            if (n.StartsWith("raidz")) return ZpoolLayout.RaidZ1;
        }
        return vdevs.Any(v => !v.IsGroup) ? ZpoolLayout.Stripe : null;
    }

    // ---- zpool status [-P] ----

    [GeneratedRegex(@"([\d.]+)%\s+done")]
    private static partial Regex PercentDone();

    [GeneratedRegex(@"with\s+(\d+)\s+errors?")]
    private static partial Regex WithErrors();

    public static ZpoolStatus ParseStatus(string text)
    {
        string pool = "", state = "";
        var scan = new ZpoolScan(ZpoolScanKind.None, null, 0, "");
        bool removing = false; string? removeText = null; string? errors = null;
        var vdevs = new List<ZpoolStatusVdev>();
        var all = Lines(text).ToList();
        bool inConfig = false, header = false;
        for (int i = 0; i < all.Count; i++)
        {
            var line = all[i];
            var t = line.TrimStart();
            if (inConfig)
            {
                if (line.Length == 0) { if (header) inConfig = false; continue; }
                if (line[0] != '\t') { inConfig = false; }
                else
                {
                    var body = line[1..];
                    if (!header) { header = body.TrimStart().StartsWith("NAME", StringComparison.Ordinal); continue; }
                    var ind = body.Length - body.TrimStart().Length;
                    var w = body.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (w.Length < 2) continue;
                    vdevs.Add(new ZpoolStatusVdev(w[0], w[1], w.Length > 2 ? Cnt(w[2]) : 0, w.Length > 3 ? Cnt(w[3]) : 0, w.Length > 4 ? Cnt(w[4]) : 0, ind / 2));
                    continue;
                }
            }
            if (t.StartsWith("pool:")) pool = t[5..].Trim();
            else if (t.StartsWith("state:")) state = t[6..].Trim();
            else if (t.StartsWith("scan:")) scan = ParseScan(all, i, t[5..].Trim());
            else if (t.StartsWith("remove:"))
            {
                removeText = t[7..].Trim();
                removing = removeText.Contains("in progress", StringComparison.OrdinalIgnoreCase);
            }
            else if (t.StartsWith("errors:")) errors = t[7..].Trim();
            else if (t.StartsWith("config:")) { inConfig = true; header = false; }
        }
        return new ZpoolStatus(pool, state, scan, removing, removeText, vdevs, errors);
    }

    private static long Cnt(string s)
    {
        var d = new string(s.TakeWhile(char.IsDigit).ToArray());
        return long.TryParse(d, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
    }

    private static ZpoolScan ParseScan(List<string> all, int at, string first)
    {
        // Las líneas de detalle del scan empiezan con tab y llegan hasta "config:".
        var detail = new List<string> { first };
        for (int j = at + 1; j < all.Count && all[j].StartsWith('\t'); j++) detail.Add(all[j].Trim());
        var raw = string.Join(" | ", detail);
        double? pct = PercentDone().Match(raw) is { Success: true } m ? double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;
        long errs = WithErrors().Match(first) is { Success: true } e ? long.Parse(e.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        ZpoolScanKind kind;
        if (first.StartsWith("none", StringComparison.OrdinalIgnoreCase)) kind = ZpoolScanKind.None;
        else if (first.StartsWith("scrub in progress", StringComparison.OrdinalIgnoreCase)) kind = ZpoolScanKind.ScrubInProgress;
        else if (first.StartsWith("scrub repaired", StringComparison.OrdinalIgnoreCase)) kind = ZpoolScanKind.ScrubFinished;
        else if (first.StartsWith("scrub canceled", StringComparison.OrdinalIgnoreCase) || first.StartsWith("scrub cancelled", StringComparison.OrdinalIgnoreCase)) kind = ZpoolScanKind.ScrubCanceled;
        else if (first.StartsWith("resilver in progress", StringComparison.OrdinalIgnoreCase)) kind = ZpoolScanKind.ResilverInProgress;
        else if (first.StartsWith("resilvered", StringComparison.OrdinalIgnoreCase)) kind = ZpoolScanKind.ResilverFinished;
        else kind = ZpoolScanKind.Other;
        return new ZpoolScan(kind, pct, errs, raw);
    }

    // ---- zfs get -Hp / zpool get -Hp  (nombre propiedad valor origen) ----

    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, ZfsProperty>> ParseGet(string text)
    {
        var res = new Dictionary<string, Dictionary<string, ZfsProperty>>(StringComparer.Ordinal);
        foreach (var line in Lines(text))
        {
            var f = line.Split('\t');
            if (f.Length < 4) continue;
            if (!res.TryGetValue(f[0], out var d)) res[f[0]] = d = new Dictionary<string, ZfsProperty>(StringComparer.Ordinal);
            d[f[1]] = new ZfsProperty(f[2], f[3].Trim());
        }
        return res.ToDictionary(kv => kv.Key, kv => (IReadOnlyDictionary<string, ZfsProperty>)kv.Value);
    }

    // ---- zfs list -Hp  (nombre used avail refer mountpoint) ----

    public static IReadOnlyList<ZfsDatasetRow> ParseZfsList(string text)
    {
        var res = new List<ZfsDatasetRow>();
        foreach (var line in Lines(text))
        {
            var f = line.Split('\t');
            if (f.Length < 5 || Num(f[1]) is not { } used || Num(f[2]) is not { } avail || Num(f[3]) is not { } refer) continue;
            res.Add(new ZfsDatasetRow(f[0], used, avail, refer, f[4].Trim()));
        }
        return res;
    }

    // ---- zpool import (sin argumentos): descubrimiento ----

    public static IReadOnlyList<ZpoolImportable> ParseImport(string text)
    {
        var res = new List<ZpoolImportable>();
        string? name = null, id = null, state = null; List<string>? vd = null;
        bool inConfig = false, visto = false;
        void Close() { if (name is not null) res.Add(new ZpoolImportable(name, id ?? "", state ?? "", vd ?? new())); name = id = state = null; vd = null; inConfig = false; visto = false; }
        foreach (var line in Lines(text))
        {
            var t = line.Trim();
            if (t.StartsWith("pool:")) { Close(); name = t[5..].Trim(); vd = new(); continue; }
            if (name is null) continue;
            if (t.StartsWith("id:")) id = t[3..].Trim();
            else if (t.StartsWith("state:")) state = t[6..].Trim();
            else if (t.StartsWith("config:")) { inConfig = true; visto = false; }
            else if (inConfig && line.StartsWith('\t'))
            {
                var tok = t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                visto = true;
                if (tok.Length > 0 && tok[0] != name && !IsGroupName(tok[0])) vd!.Add(tok[0]);
            }
            else if (inConfig && visto && t.Length == 0) inConfig = false;
        }
        Close();
        return res;
    }
}
