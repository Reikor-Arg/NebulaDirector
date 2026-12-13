// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using NebulaDirector.Core.Clone;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Disks;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Native;

namespace NebulaDirector.Core.Raid;

/// <summary>
/// Discos dinámicos con diskpart (guion en %ProgramData%\NebulaDirector\tmp con ACL de Administradores y SYSTEM, lanzado con ruta absoluta
/// por IProcessRunner). Volumen distribuido (span), seccionado (stripe) reflejado (mirror) y RAID-5 (solo Windows Server).
/// </summary>
public sealed class DynamicDisks : IDynamicDisks
{
    /// <summary>Lo que se deja libre en cada disco para la base de datos LDM si no se puede leer el libre real (medido: un disco de 8 GB queda con 8175 MB libres tras convertir).</summary>
    public const long Margin = 32L * 1024 * 1024;
    public const int MinDisks = 2;
    public const int MinDisksRaid5 = 3;

    private readonly DiskText _t;
    private readonly SpacePlanner _check;
    private readonly Func<IReadOnlyList<DiskInfo>> _readDisks;
    private readonly Action<DiskInfo> _assertDisk;
    private readonly Func<string[], string> _diskpart;
    private readonly Func<WindowsEditionKind> _edition;

    public DynamicDisks(DiskText t, Func<IReadOnlyList<DiskInfo>> readDisks, Action<DiskInfo> assertDisk,
                        Func<string[], string> diskpart, Func<WindowsEditionKind> edition)
    {
        _t = t; _check = new SpacePlanner(t); _readDisks = readDisks; _assertDisk = assertDisk; _diskpart = diskpart; _edition = edition;
    }

    public static DynamicDisks CreateDefault(DiskText t) =>
        new(t, () => new DiskEnumerator().GetDisks(), DiskTools.AssertDisk, lines => DiskTools.Diskpart(lines), WindowsEdition.Current);

    private Exception Err(string key, params object?[] args) => new InvalidOperationException(_t(key, args));

    public bool Supported(WindowsEditionKind edition) => !WindowsEdition.IsHome(edition);


    /// <summary>Margen del disco: <see cref="Margin"/> más lo que ocupa la MSR (un GPT con solo MSR cuenta como vacío y su MSR de 128 MB sigue ahí al convertir).</summary>
    public static long MarginOf(DiskInfo d) =>
        Margin + (d.Partitions?.Where(ClonePlanner.IsMsr).Sum(p => p.Length) ?? 0);

    private static long PerDisk(IReadOnlyList<DiskInfo> disks) => Math.Max(0, disks.Min(d => d.SizeBytes - MarginOf(d)));

    public DynamicPlan Plan(DynamicVolumeKind kind, IReadOnlyList<DiskInfo> disks, WindowsEditionKind edition)
    {
        if (!Supported(edition)) throw Err("raid.err.dinamico.home");
        if (kind == DynamicVolumeKind.Raid5 && !WindowsEdition.IsServer(edition)) throw Err("raid.err.dinamico.raid5.edicion");
        int min = kind == DynamicVolumeKind.Raid5 ? MinDisksRaid5 : MinDisks;
        if (disks.Count < min) throw Err("raid.err.dinamico.minimo", _t("raid.dinamico." + kind), min, disks.Count);
        if (kind == DynamicVolumeKind.Mirrored && disks.Count != 2) throw Err("raid.err.dinamico.espejo2", disks.Count);
        SpacePlanner.DistinctOrThrow(disks, n => Err("raid.err.duplicado", n));
        foreach (var d in disks) _check.CheckDisk(d);
        long per = PerDisk(disks);
        if (per < SpacePlanner.MiB) throw Err("raid.err.chico");
        long usable = kind switch
        {
            DynamicVolumeKind.Striped => per * disks.Count,
            DynamicVolumeKind.Mirrored => per,
            DynamicVolumeKind.Raid5 => per * (disks.Count - 1),
            _ => disks.Sum(d => Math.Max(0, d.SizeBytes - MarginOf(d))),
        };
        var warnings = new List<string> { _t("raid.aviso.dinamico.obsoleto"), _t("raid.aviso.dinamico.convierte") };
        if (kind == DynamicVolumeKind.Striped) warnings.Add(_t("raid.aviso.stripe.sinredundancia"));
        if (kind == DynamicVolumeKind.Spanned) warnings.Add(_t("raid.aviso.span.sinredundancia"));
        if (kind == DynamicVolumeKind.Mirrored) warnings.Add(_t("raid.aviso.espejo.resync"));
        if (kind == DynamicVolumeKind.Raid5) warnings.Add(_t("raid.aviso.raid5.resync"));
        if (disks.Select(d => d.SizeBytes).Distinct().Count() > 1 && kind != DynamicVolumeKind.Spanned)
            warnings.Add(_t("raid.aviso.desparejos", SpacePlanner.Fmt(usable), SpacePlanner.Fmt(disks.Sum(d => d.SizeBytes))));
        return new DynamicPlan(kind, usable, warnings);
    }

    /// <summary>Guion de diskpart (puro, se prueba sin Windows). Con el margen fijo; <see cref="CreateAsync"/> usa el libre real que informa diskpart.</summary>
    public static string[] Script(DynamicVolumeKind kind, IReadOnlyList<DiskInfo> disks) =>
        PrepareScript(disks, listDisks: false).Concat(CreateScript(kind, disks, FallbackPerDiskMb(disks))).ToArray();

    /// <summary>Convierte cada disco a dinámico (y, si se pide, lista los discos para leer el libre real).</summary>
    public static string[] PrepareScript(IReadOnlyList<DiskInfo> disks, bool listDisks = true)
    {
        var lines = new List<string>();
        foreach (var d in disks)
        {
            lines.Add($"select disk {d.Number}");
            lines.Add("online disk noerr");
            lines.Add("attributes disk clear readonly noerr");
            if (d.Style == PartitionStyleKind.Raw) lines.Add("convert gpt noerr");
            lines.Add("convert dynamic");
        }
        if (listDisks) lines.Add("list disk");
        return lines.ToArray();
    }

    private static long FallbackPerDiskMb(IReadOnlyList<DiskInfo> disks) => PerDisk(disks) / SpacePlanner.MiB;

    public static string[] CreateScript(DynamicVolumeKind kind, IReadOnlyList<DiskInfo> disks, long perMb)
    {
        var lines = new List<string>();
        var ids = string.Join(",", disks.Select(d => d.Number));
        switch (kind)
        {
            case DynamicVolumeKind.Striped:
                lines.Add($"create volume stripe size={perMb} disk={ids}");
                break;
            case DynamicVolumeKind.Raid5:
                lines.Add($"create volume raid size={perMb} disk={ids}");
                break;
            case DynamicVolumeKind.Mirrored:
                lines.Add($"create volume simple size={perMb} disk={disks[0].Number}");
                break;
            default:
                lines.Add($"create volume simple disk={disks[0].Number}");
                foreach (var d in disks.Skip(1)) lines.Add($"extend disk={d.Number}");
                break;
        }
        lines.Add("format fs=ntfs quick");
        lines.Add("assign");
        if (kind == DynamicVolumeKind.Mirrored) lines.Add($"add disk={disks[1].Number}");
        return lines.ToArray();
    }

    private static readonly System.Text.RegularExpressions.Regex ListDiskRow = new(
        @"^\s*(?:\*\s+)?[^\d\s]+\s+(\d+)\s+.+?\s(\d+)\s+(B|KB|MB|GB|TB)\s+(\d+)\s+(B|KB|MB|GB|TB)(\s|$)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Multiline);

    /// <summary>
    /// Tamaño por disco (MB) para el volumen: el libre real que muestra "list disk" tras convertir, menos 1 MB. diskpart redondea el
    /// libre a GB en los discos grandes: ahí (o si no se pudo leer) se usa el tamaño menos <see cref="Margin"/>. Devuelve el mínimo de todos.
    /// </summary>
    public static long PerDiskMb(string listDiskOutput, IReadOnlyList<DiskInfo> disks)
    {
        var free = new Dictionary<int, long>();
        foreach (System.Text.RegularExpressions.Match m in ListDiskRow.Matches(listDiskOutput ?? ""))
        {
            var unit = m.Groups[5].Value.ToUpperInvariant();
            if (unit is "GB" or "TB") continue;   // redondeado: no sirve
            long v = long.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
            free[int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)] = unit switch { "B" => v >> 20, "KB" => v >> 10, _ => v };
        }
        long best = long.MaxValue;
        foreach (var d in disks)
        {
            long fallback = Math.Max(0, d.SizeBytes - MarginOf(d)) / SpacePlanner.MiB;
            long mb = free.TryGetValue(d.Number, out var f) && f > 1 ? f - 1 : fallback;
            best = Math.Min(best, mb);
        }
        return best == long.MaxValue ? 0 : best;
    }

    public Task CreateAsync(DynamicVolumeKind kind, IReadOnlyList<DiskInfo> disks, CancellationToken ct) => Task.Run(() =>
    {
        Plan(kind, disks, _edition());
        // Revalidación justo antes de convertir: identidad por WMI y que siga vacío.
        var fresh = _readDisks();
        foreach (var d in disks)
        {
            _assertDisk(d);
            var now = fresh.FirstOrDefault(x => x.Number == d.Number) ?? throw Err("raid.err.disco.noexiste", d.Number);
            if (!CloneSafety.Same(now, d)) throw Err("raid.err.disco.cambio", d.Number);
            _check.CheckDisk(now);
        }
        ct.ThrowIfCancellationRequested();
        var listado = _diskpart(PrepareScript(disks));
        _diskpart(CreateScript(kind, disks, PerDiskMb(listado, disks)));
    }, ct);
}
