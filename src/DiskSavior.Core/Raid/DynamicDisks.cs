using DiskSavior.Core.Clone;
using DiskSavior.Core.Contracts;
using DiskSavior.Core.Disks;
using DiskSavior.Core.DiskOps;
using DiskSavior.Core.Native;

namespace DiskSavior.Core.Raid;

/// <summary>
/// Discos dinámicos con diskpart (guion en %ProgramData%\DiskSavior\tmp con ACL de Administradores y SYSTEM, lanzado con ruta absoluta
/// por IProcessRunner). Volumen distribuido (span), seccionado (stripe) y reflejado (mirror). RAID-5 no existe en Windows cliente.
/// </summary>
public sealed class DynamicDisks : IDynamicDisks
{
    /// <summary>Lo que se deja libre en cada disco para la base de datos LDM.</summary>
    public const long Margin = 16L * 1024 * 1024;
    public const int MinDisks = 2;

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


    private static long PerDisk(IReadOnlyList<DiskInfo> disks) => Math.Max(0, disks.Min(d => d.SizeBytes) - Margin);

    public DynamicPlan Plan(DynamicVolumeKind kind, IReadOnlyList<DiskInfo> disks, WindowsEditionKind edition)
    {
        if (!Supported(edition)) throw Err("raid.err.dinamico.home");
        if (disks.Count < MinDisks) throw Err("raid.err.dinamico.minimo", _t("raid.dinamico." + kind), MinDisks, disks.Count);
        if (kind == DynamicVolumeKind.Mirrored && disks.Count != 2) throw Err("raid.err.dinamico.espejo2", disks.Count);
        SpacePlanner.DistinctOrThrow(disks, n => Err("raid.err.duplicado", n));
        foreach (var d in disks) _check.CheckDisk(d);
        long per = PerDisk(disks);
        if (per < SpacePlanner.MiB) throw Err("raid.err.chico");
        long usable = kind switch
        {
            DynamicVolumeKind.Striped => per * disks.Count,
            DynamicVolumeKind.Mirrored => per,
            _ => disks.Sum(d => Math.Max(0, d.SizeBytes - Margin)),
        };
        var warnings = new List<string> { _t("raid.aviso.dinamico.obsoleto"), _t("raid.aviso.dinamico.convierte") };
        if (kind == DynamicVolumeKind.Striped) warnings.Add(_t("raid.aviso.stripe.sinredundancia"));
        if (kind == DynamicVolumeKind.Spanned) warnings.Add(_t("raid.aviso.span.sinredundancia"));
        if (kind == DynamicVolumeKind.Mirrored) warnings.Add(_t("raid.aviso.espejo.resync"));
        if (disks.Select(d => d.SizeBytes).Distinct().Count() > 1 && kind != DynamicVolumeKind.Spanned)
            warnings.Add(_t("raid.aviso.desparejos", SpacePlanner.Fmt(usable), SpacePlanner.Fmt(disks.Sum(d => d.SizeBytes))));
        return new DynamicPlan(kind, usable, warnings);
    }

    /// <summary>Guion de diskpart (puro, se prueba sin Windows).</summary>
    public static string[] Script(DynamicVolumeKind kind, IReadOnlyList<DiskInfo> disks)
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
        long perMb = (disks.Min(d => d.SizeBytes) - Margin) / SpacePlanner.MiB;
        var ids = string.Join(",", disks.Select(d => d.Number));
        switch (kind)
        {
            case DynamicVolumeKind.Striped:
                lines.Add($"create volume stripe size={perMb} disk={ids}");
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
        _diskpart(Script(kind, disks));
    }, ct);
}
