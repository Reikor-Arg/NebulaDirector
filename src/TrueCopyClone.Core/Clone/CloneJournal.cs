using System.Security.Cryptography;
using System.Text;
using TrueCopyClone.Core.Contracts;

namespace TrueCopyClone.Core.Clone;

/// <summary>
/// Diario para retomar un Clon: %LOCALAPPDATA%\TrueCopyClone\clon-&lt;serieDestino&gt;.tsv.
/// Línea 1: PLAN huella. Después: LAYOUT, V destOffset largo (rango escrito y verificado), F marca,
/// X desde hasta (descarta los V que caen dentro de [desde, hasta): partición que se vuelve a copiar entera).
/// Solo vale si la huella del plan es la misma; si no, se descarta y se empieza de cero.
/// </summary>
public sealed class CloneJournal : IDisposable
{
    private readonly HashSet<(long, long)> _verified = new();
    private readonly HashSet<string> _flags = new();
    private StreamWriter? _w;
    public string Path { get; }
    public string Fingerprint { get; }
    public bool LayoutDone { get; private set; }
    public bool Resumed { get; private set; }

    public static string DefaultDirectory =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TrueCopyClone");

    public static string PathFor(ClonePlan plan, string? directory = null)
    {
        var serial = plan.Destination.Serial ?? ("disco" + plan.Destination.Number);
        var safe = new string(serial.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        return System.IO.Path.Combine(directory ?? DefaultDirectory, $"clon-{safe}.tsv");
    }

    /// <summary>Huella del plan: Origen, Destino, estilo y cada partición (offset, largo, método).</summary>
    public static string ComputeFingerprint(ClonePlan plan)
    {
        var sb = new StringBuilder();
        sb.Append(plan.Source.Number).Append('|').Append(plan.Source.Serial).Append('|').Append(plan.Source.SizeBytes).Append('|')
          .Append(plan.Destination.Number).Append('|').Append(plan.Destination.Serial).Append('|').Append(plan.Destination.SizeBytes).Append('|')
          .Append(plan.TargetStyle).Append('|').Append(plan.IsSystemClone);
        foreach (var p in plan.Partitions)
            sb.Append(';').Append(p.Source.Number).Append(',').Append(p.Source.Offset).Append(',').Append(p.NewOffset)
              .Append(',').Append(p.NewLength).Append(',').Append(p.Method);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    public CloneJournal(ClonePlan plan, string? directory = null)
    {
        Path = PathFor(plan, directory);
        Fingerprint = ComputeFingerprint(plan);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        if (File.Exists(Path) && !TryLoad()) { _verified.Clear(); _flags.Clear(); LayoutDone = false; Resumed = false; File.Delete(Path); }
        if (!File.Exists(Path)) File.WriteAllText(Path, "PLAN\t" + Fingerprint + "\n");
        _w = new StreamWriter(new FileStream(Path, FileMode.Append, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
    }

    private bool TryLoad()
    {
        try
        {
            var lines = File.ReadAllLines(Path);
            if (lines.Length == 0 || lines[0] != "PLAN\t" + Fingerprint) return false;
            foreach (var l in lines.Skip(1))
            {
                var f = l.Split('\t');
                if (f[0] == "LAYOUT") LayoutDone = true;
                else if (f[0] == "V" && f.Length == 3) _verified.Add((long.Parse(f[1]), long.Parse(f[2])));
                else if (f[0] == "F" && f.Length == 2) _flags.Add(f[1]);
                else if (f[0] == "X" && f.Length == 3) _verified.RemoveWhere(v => InRange(v, long.Parse(f[1]), long.Parse(f[2])));
            }
            Resumed = LayoutDone;
            return true;
        }
        catch (Exception) { return false; }
    }

    private void Append(string line)
    {
        lock (_verified) { _w!.WriteLine(line); _w.Flush(); ((FileStream)_w.BaseStream).Flush(true); }
    }

    public void MarkLayout() { LayoutDone = true; Append("LAYOUT"); }
    public bool IsVerified(long destOffset, long length) => _verified.Contains((destOffset, length));
    public void MarkVerified(long destOffset, long length) { if (_verified.Add((destOffset, length))) Append($"V\t{destOffset}\t{length}"); }
    private static bool InRange((long Offset, long Length) v, long from, long to) => v.Offset >= from && v.Offset < to;

    /// <summary>
    /// Olvida lo verificado dentro de [from, to): se usa cuando una partición copiada por Bloques quedó a medias
    /// (cada intento usa otra Instantánea, así que no se pueden mezclar tramos de dos intentos). Queda escrito en el diario.
    /// </summary>
    public void Discard(long from, long to)
    {
        if (_verified.RemoveWhere(v => InRange(v, from, to)) > 0) Append($"X	{from}	{to}");
    }

    public bool HasFlag(string f) => _flags.Contains(f);
    public void MarkFlag(string f) { if (_flags.Add(f)) Append("F\t" + f); }

    /// <summary>Cierra y borra el diario (Clon terminado sin aborto).</summary>
    public void Complete()
    {
        Dispose();
        try { File.Delete(Path); } catch { }
    }

    public void Dispose() { _w?.Dispose(); _w = null; }
}
