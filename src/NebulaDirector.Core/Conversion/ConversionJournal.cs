// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using NebulaDirector.Core.Clone;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Zfs;

namespace NebulaDirector.Core.Conversion;

/// <summary>
/// Diario de una conversión: %ProgramData%\NebulaDirector\estado\conversion-&lt;serie&gt;.tsv. Cada línea se escribe y se baja a disco (fsync) enseguida.
/// PLAN huella | P clave valor (el plan entero, para retomar sin volver a planificar) | T paso | W aviso |
/// S paso (paso completo) | K clave valor (datos que se conocen recién al correr: número, GUID y letra de las particiones nuevas).
/// </summary>
public sealed class ConversionJournal : IDisposable
{
    private readonly HashSet<ConversionStep> _done = new();
    private readonly Dictionary<string, string> _facts = new(StringComparer.Ordinal);
    private StreamWriter? _w;

    public string Path { get; }
    public string Fingerprint { get; private set; } = "";

    /// <summary>El diario existía y era de otro plan: no se toca (puede tener el estado de una conversión a medias).</summary>
    public bool OtherPlan { get; private set; }

    /// <summary>El diario existía con la huella del plan, pero sus datos (K) no cuadran con el plan: está alterado o dañado. Texto corto de qué no cuadra.</summary>
    public string? Invalid { get; private set; }

    /// <summary>Había al menos un paso completo.</summary>
    public bool Resumed => _done.Count > 0;

    public static string Clean(string s) => s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

    public ConversionJournal(ConversionPlan plan)
    {
        Path = plan.JournalPath;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        bool needPlan = true;
        if (File.Exists(Path))
        {
            var lines = File.ReadAllLines(Path);
            var fp = lines.FirstOrDefault(l => l.StartsWith("PLAN	", StringComparison.Ordinal))?[5..];
            if (fp is not null)
            {
                if (fp != plan.Fingerprint) { OtherPlan = true; return; }
                Load(lines);
                Invalid = CheckFacts(plan, _facts);
                needPlan = false;
            }
            else File.Delete(Path);   // quedó vacío o a medio escribir: no tenía nada que retomar
        }
        Fingerprint = plan.Fingerprint;
        if (Invalid is not null) return;   // alterado: no se escribe nada más ni se confía en él
        _w = new StreamWriter(new FileStream(Path, FileMode.Append, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        if (needPlan) WritePlan(plan);
    }

    private void Load(string[] lines)
    {
        foreach (var l in lines)
        {
            var f = l.Split('\t');
            if (f[0] == "S" && f.Length == 2 && Enum.TryParse<ConversionStep>(f[1], out var s)) _done.Add(s);
            else if (f[0] == "K" && f.Length >= 3) _facts[f[1]] = f[2];
        }
    }

    private void Append(string line)
    {
        lock (_done) { _w!.WriteLine(line); _w.Flush(); ((FileStream)_w.BaseStream).Flush(true); }
    }

    private void WritePlan(ConversionPlan p)
    {
        Append("PLAN\t" + p.Fingerprint);
        var d = p.Source.Disk;
        void P(string k, object? v) => Append($"P\t{k}\t{Clean(Convert.ToString(v, CultureInfo.InvariantCulture) ?? "")}");
        P("target", p.Target); P("journal", p.JournalPath);
        P("diskNumber", d.Number); P("diskModel", d.Model); P("diskSerial", d.Serial); P("diskUid", d.UniqueId); P("diskSize", d.SizeBytes);
        P("diskStyle", d.Style); P("diskLogical", d.LogicalSectorSize); P("diskPhysical", d.PhysicalSectorSize);
        P("partNumber", p.Source.Number); P("partOffset", p.Source.Offset); P("partGpt", p.Source.GptId);
        P("letter", p.SourceLetter); P("origLen", p.SourceLength); P("used", p.UsedBytes); P("shrunk", p.ShrunkLength);
        P("tempOffset", p.TempOffset); P("tempLen", p.TempLength); P("pool", p.PoolName); P("label", p.Label);
        P("ids", string.Join(",", p.StepIds));
        foreach (var s in p.Steps) Append("T\t" + Clean(s));
        foreach (var w in p.Warnings) Append("W\t" + Clean(w));
    }

    // ---- estado ----

    public bool IsDone(ConversionStep s) => _done.Contains(s);

    public void MarkDone(ConversionStep s)
    {
        if (_done.Add(s)) Append("S\t" + s);
    }

    public string? Fact(string key) => _facts.TryGetValue(key, out var v) ? v : null;

    public long? FactLong(string key) => Fact(key) is { } v && long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    public Guid? FactGuid(string key) => Fact(key) is { } v && Guid.TryParse(v, out var g) && g != Guid.Empty ? g : null;

    public void SetFact(string key, object value)
    {
        var v = Clean(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "");
        if (_facts.TryGetValue(key, out var old) && old == v) return;
        _facts[key] = v;
        Append($"K\t{key}\t{v}");
    }

    /// <summary>Cierra y borra el diario (conversión terminada o revertida del todo).</summary>
    public void Complete()
    {
        Dispose();
        try { File.Delete(Path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public void Dispose() { _w?.Dispose(); _w = null; }

    // ---- retomar ----

    /// <summary>El plan guardado en un diario (null si no existe o está dañado).</summary>
    public static ConversionPlan? ReadPlan(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var lines = File.ReadAllLines(path);
            var fp = lines.FirstOrDefault(l => l.StartsWith("PLAN\t", StringComparison.Ordinal))?[5..];
            if (fp is null) return null;
            var p = new Dictionary<string, string>();
            var steps = new List<string>(); var warns = new List<string>();
            foreach (var l in lines)
            {
                var f = l.Split('\t');
                if (f[0] == "P" && f.Length >= 3) p[f[1]] = f[2];
                else if (f[0] == "P" && f.Length == 2) p[f[1]] = "";
                else if (f[0] == "T" && f.Length >= 2) steps.Add(f[1]);
                else if (f[0] == "W" && f.Length >= 2) warns.Add(f[1]);
            }
            long L(string k) => long.Parse(p[k], CultureInfo.InvariantCulture);
            var disk = new DiskInfo((int)L("diskNumber"), p["diskModel"], string.IsNullOrEmpty(p["diskSerial"]) ? null : p["diskSerial"], L("diskSize"),
                (int)L("diskLogical"), (int)L("diskPhysical"), Enum.Parse<PartitionStyleKind>(p["diskStyle"]), false, false,
                Array.Empty<PartitionInfo>(), string.IsNullOrEmpty(p["diskUid"]) ? null : p["diskUid"]);
            Guid? gpt = Guid.TryParse(p["partGpt"], out var g) && g != Guid.Empty ? g : null;
            var src = new PartitionRef(disk, (int)L("partNumber"), L("partOffset"), gpt);
            var ids = p["ids"].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Enum.Parse<ConversionStep>).ToList();
            var plan = new ConversionPlan(src, Enum.Parse<ConversionTarget>(p["target"]), steps, warns, false, path, ids, p["letter"][0],
                L("origLen"), L("used"), L("shrunk"), L("tempOffset"), L("tempLen"), p["pool"], p["label"], fp);
            // El diario es texto común: se recalcula la huella con los campos P y la geometría tiene que cuadrar antes de confiar en él.
            var calculada = ConversionPlanner.Fingerprint(disk.Number, disk.Serial, disk.UniqueId, disk.SizeBytes, src.Number, src.Offset, plan.SourceLength,
                gpt, plan.Target, plan.ShrunkLength, plan.TempOffset, plan.TempLength, plan.PoolName);
            if (!string.Equals(calculada, fp, StringComparison.Ordinal)) return null;
            return CheckPlan(plan) is null ? plan : null;
        }
        catch (Exception e) when (e is IOException or FormatException or KeyNotFoundException or ArgumentException or OverflowException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>Todos los diarios de conversión que quedaron a medias (los que se pueden leer y cuadran).</summary>
    public static IReadOnlyList<ConversionPlan> ListPending(string? directory = null)
    {
        var res = new List<ConversionPlan>();
        try
        {
            var dir = ConversionPlanner.JournalDirectory(directory);
            if (!Directory.Exists(dir)) return res;
            foreach (var f in Directory.EnumerateFiles(dir, "conversion-*.tsv").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                if (ReadPlan(f) is { } plan) res.Add(plan);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* mejor esfuerzo */ }
        return res;
    }

    // ---- validación (el diario puede estar en una carpeta que escribe cualquiera: nada de lo que dice se acepta sin revisar) ----

    private static long End(ConversionPlan p) => p.Source.Offset + p.SourceLength;

    /// <summary>null = el plan guardado es coherente. Si no, qué campo no cuadra.</summary>
    internal static string? CheckPlan(ConversionPlan p)
    {
        if (p.Source.Offset < 0 || p.SourceLength <= 0) return "origen";
        if (p.ShrunkLength <= 0 || p.ShrunkLength >= p.SourceLength) return "shrunk";
        if (p.TempLength <= 0 || p.TempOffset < p.Source.Offset + p.ShrunkLength || p.TempOffset + p.TempLength > End(p)) return "temp";
        if (!char.IsAsciiLetter(p.SourceLetter)) return "letter";
        if (p.Target == ConversionTarget.Zfs ? !ZpoolCli.IsValidPoolName(p.PoolName) : p.PoolName.Length != 0) return "pool";
        if (CloneSafety.SanitizeLabel(p.Label) != p.Label) return "label";
        if (p.Target == ConversionTarget.Zfs && p.Source.GptId is null) return "gpt";
        return null;
    }

    /// <summary>Datos K que tienen que estar dentro del lugar que ocupaba A y coincidir con el plan. null = todo cuadra.</summary>
    internal static string? CheckFacts(ConversionPlan p, IReadOnlyDictionary<string, string> f)
    {
        long? Long(string k) => f.TryGetValue(k, out var v) && long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;
        bool Has(string k) => f.ContainsKey(k);
        long end = End(p);
        if (Has("tempOffset"))
        {
            if (Long("tempOffset") is not { } to || to < p.Source.Offset + p.ShrunkLength || to >= end) return "tempOffset";
            if (Has("tempLength") && (Long("tempLength") is not { } tl || tl <= 0 || to + tl > end)) return "tempLength";
        }
        else if (Has("tempLength")) return "tempLength";
        if (Has("frontOffset"))
        {
            if (Long("frontOffset") is not { } fo || fo < p.Source.Offset || fo >= end) return "frontOffset";
            if (Has("frontLength") && (Long("frontLength") is not { } fl || fl <= 0 || fo + fl > end)) return "frontLength";
        }
        foreach (var k in new[] { "tempGpt", "frontGpt" })
            if (f.TryGetValue(k, out var g) && !Guid.TryParse(g, out _)) return k;
        foreach (var k in new[] { "tempCreating", "frontCreating" })
            if (Has(k) && (Long(k) is not { } c || c < p.Source.Offset || c >= end)) return k;
        if (f.TryGetValue("srcVolume", out var sv) && !System.Text.RegularExpressions.Regex.IsMatch(sv, @"^\\\\\?\\Volume\{[0-9a-fA-F-]{36}\}\\$")) return "srcVolume";
        if (f.TryGetValue("treeSig", out var ts) && !System.Text.RegularExpressions.Regex.IsMatch(ts, "^[0-9A-F]{64}$")) return "treeSig";
        foreach (var k in new[] { "tempNumber", "frontNumber" })
            if (Has(k) && Long(k) is not > 0) return k;
        foreach (var k in new[] { "poolLetter", "tempLetter" })
            if (f.TryGetValue(k, out var l) && !(l.Length == 1 && char.IsAsciiLetter(l[0]))) return k;
        if (f.TryGetValue("poolStarted", out var ps) && !string.Equals(ps, p.PoolName, StringComparison.Ordinal)) return "poolStarted";
        return null;
    }
}
