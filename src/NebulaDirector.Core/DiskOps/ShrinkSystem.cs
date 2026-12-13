// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.Core.DiskOps;

/// <summary>Lo que hay en el sistema que suele impedir achicar más (archivos que Windows no puede mover).</summary>
public sealed record SystemProbe(bool HibernationOn, long HiberfilBytes, bool PagingOnVolume, long PagefileBytes, int ShadowCopies)
{
    public static readonly SystemProbe None = new(false, 0, false, 0, 0);
}

/// <summary>Una causa probable del mínimo alto. <see cref="Bytes"/> = lo que ocupa, si se sabe.</summary>
public sealed record ShrinkLimiter(SystemTweak Kind, long? Bytes, int Count = 0);

/// <summary>Estado de la partición de Windows para achicarla. Min/Max los da Windows (GetSupportedSize).</summary>
public sealed record ShrinkInfo(PartitionRef Partition, char? Letter, long Current, long? Used, long Min, long Max,
                                IReadOnlyList<ShrinkLimiter> Limiters, bool MinMuchAboveUsed);

/// <summary>Cómo se toca el sistema (powercfg, vssadmin, registro, WMI). Se reemplaza por un fake en los tests.</summary>
public interface ISystemTweaks
{
    SystemProbe Probe(char letter);

    /// <summary>Lee cómo está hoy lo que va a cambiar <paramref name="kind"/> (para poder devolverlo). No modifica nada.</summary>
    Dictionary<string, string> Capture(SystemTweak kind);

    /// <summary>Hace el cambio. <paramref name="pagingTarget"/>: letra a la que se pasa el archivo de paginación (null = sin paginación hasta restaurar).</summary>
    void Apply(SystemTweak kind, char letter, char? pagingTarget);

    /// <summary>Devuelve lo que guardó <see cref="Capture"/>.</summary>
    void Restore(SystemTweak kind, IReadOnlyDictionary<string, string> saved);
}

public sealed record NewPartitionSpec(VolumeFileSystem Format, string? Label, char? Letter);

public sealed record ShrinkSystemRequest(PartitionRef System, long NewLength, NewPartitionSpec? Create);

public sealed record ShrinkSystemPlan(ShrinkSystemRequest Request, DiskOpPlan Resize, string Summary, IReadOnlyList<string> Steps,
                                      IReadOnlyList<string> Warnings, bool Destructive, long FreedBytes);

public sealed record RestoreResult(IReadOnlyList<SystemTweak> Restored, IReadOnlyList<SystemTweak> Irreversible,
                                   IReadOnlyList<(SystemTweak Kind, string Error)> Failed, bool NeedsReboot);

/// <summary>
/// Achicar la partición de Windows en caliente (MSFT_Partition.Resize, que mueve los datos movibles con la API de desfragmentación)
/// y crear una partición nueva con el espacio liberado. Los cambios opcionales del sistema (hibernación, paginación, instantáneas VSS)
/// solo se hacen si el usuario los pide, uno por uno, y quedan anotados para devolverlos.
/// </summary>
public sealed class ShrinkSystemService
{
    private const long MiB = 1024 * 1024, GiB = 1024 * MiB;

    private readonly IDiskOps _ops;
    private readonly IDiskLayout _layout;
    private readonly Func<PartitionRef, (long Min, long Max)> _supported;
    private readonly ISystemTweaks _tweaks;
    private readonly ShrinkStateStore _store;
    private readonly DiskText _t;
    private readonly WindowsEditionKind _edition;
    private readonly char _systemLetter;
    private readonly TimeSpan _holeWait;
    /// <summary>Letras ocupadas por cualquier unidad (también lectoras de CD, de red): una letra que ocupa un CD no se ve en las particiones.</summary>
    private readonly Func<IReadOnlySet<char>>? _lettersInUse;

    public ShrinkSystemService(IDiskOps ops, IDiskLayout layout, Func<PartitionRef, (long Min, long Max)> supportedSize, ISystemTweaks tweaks,
                               ShrinkStateStore store, DiskText t, WindowsEditionKind edition, char? systemLetter = null, TimeSpan? holeWait = null,
                               Func<IReadOnlySet<char>>? lettersInUse = null)
    {
        _lettersInUse = lettersInUse;
        _ops = ops; _layout = layout; _supported = supportedSize; _tweaks = tweaks; _store = store; _t = t; _edition = edition;
        _systemLetter = char.ToUpperInvariant(systemLetter ?? Environment.SystemDirectory[0]);
        _holeWait = holeWait ?? TimeSpan.FromSeconds(15);
    }

    private Exception Err(string key, params object?[] args) => new InvalidOperationException(_t(key, args));

    private static string Size(long b) => ByteFormat.Format(b);

    // ------------------------------------------------------------ qué partición

    /// <summary>La partición de Windows: la de la letra del sistema, o la marcada Sistema con sistema de archivos. Null si no hay.</summary>
    public PartitionRef? FindSystemPartition(IReadOnlyList<DiskView>? discos = null) => Find(discos ?? _layout.Read(), _systemLetter);

    public static PartitionRef? Find(IReadOnlyList<DiskView> discos, char systemLetter)
    {
        foreach (var dv in discos)
            foreach (var pv in dv.Partitions)
                if (pv.Kind == PartitionKind.Basic && pv.Info.DriveLetter is { Length: 1 } l && char.ToUpperInvariant(l[0]) == char.ToUpperInvariant(systemLetter)
                    && pv.Marks.HasFlag(LayoutMarks.System))
                    return new PartitionRef(dv.Disk, pv.Info.Number, pv.Info.Offset, pv.Info.GptId);
        return null;
    }

    private (DiskView Disk, PartitionView Part) Locate(PartitionRef r)
    {
        var dv = _layout.Read().FirstOrDefault(d => d.Disk.Number == r.Disk.Number) ?? throw Err("discos.err.disco.noexiste", r.Disk.Number);
        var pv = dv.Partitions.FirstOrDefault(p => p.Info.Number == r.Number && p.Info.Offset == r.Offset)
                 ?? throw Err("discos.err.part.noexiste", r.Disk.Number, r.Number);
        return (dv, pv);
    }

    // ------------------------------------------------------------ información

    public ShrinkInfo Info(PartitionRef sys)
    {
        var (_, pv) = Locate(sys);
        var (min, max) = _supported(sys);
        char? letter = pv.Info.DriveLetter is { Length: 1 } l ? char.ToUpperInvariant(l[0]) : null;
        var probe = letter is { } c ? _tweaks.Probe(c) : SystemProbe.None;
        var limiters = new List<ShrinkLimiter>();
        if (probe.HibernationOn) limiters.Add(new ShrinkLimiter(SystemTweak.Hibernation, probe.HiberfilBytes > 0 ? probe.HiberfilBytes : null));
        if (probe.PagingOnVolume) limiters.Add(new ShrinkLimiter(SystemTweak.PagingFile, probe.PagefileBytes > 0 ? probe.PagefileBytes : null));
        if (probe.ShadowCopies > 0) limiters.Add(new ShrinkLimiter(SystemTweak.ShadowCopies, null, probe.ShadowCopies));
        long? used = pv.UsedBytes;
        bool muchAbove = used is { } u && min - u > Math.Max(2 * GiB, u / 10);
        return new ShrinkInfo(sys, letter, pv.Info.Length, used, min, max, limiters, muchAbove);
    }

    // ------------------------------------------------------------ cambios opcionales

    public IReadOnlyList<AppliedTweak> Pending() => _store.Read();

    /// <summary>Aplica UN cambio que el usuario marcó. Anota antes qué había, para poder devolverlo. Devuelve si hace falta reiniciar.</summary>
    public bool ApplyTweak(SystemTweak kind, char letter, char? pagingTarget = null)
    {
        letter = char.ToUpperInvariant(letter);
        if (kind == SystemTweak.PagingFile && pagingTarget is { } t && char.ToUpperInvariant(t) == letter)
            throw Err("achicar.err.paginacion.destino", t, letter);
        bool reboot = kind == SystemTweak.PagingFile;
        var previo = _store.Read().FirstOrDefault(x => x.Kind == kind);
        var saved = previo?.Saved ?? _tweaks.Capture(kind);   // si ya se había cambiado, lo "de antes" sigue siendo lo primero que se guardó
        _store.Add(new AppliedTweak(kind, letter, previo?.WhenUtc ?? DateTime.UtcNow, reboot, saved));
        try { _tweaks.Apply(kind, letter, pagingTarget is { } p ? char.ToUpperInvariant(p) : null); }
        catch { if (previo is null) _store.Remove(kind); throw; }
        return reboot;
    }

    /// <summary>Devuelve todo lo que se cambió. Lo que falla queda anotado para reintentar; las instantáneas borradas no se pueden recuperar.</summary>
    public RestoreResult RestoreAll()
    {
        var restored = new List<SystemTweak>(); var irreversible = new List<SystemTweak>(); var failed = new List<(SystemTweak, string)>();
        bool reboot = false;
        foreach (var a in _store.Read())
        {
            if (a.Kind == SystemTweak.ShadowCopies) { irreversible.Add(a.Kind); _store.Remove(a.Kind); continue; }
            try { _tweaks.Restore(a.Kind, a.Saved); _store.Remove(a.Kind); restored.Add(a.Kind); reboot |= a.NeedsReboot; }
            catch (Exception e) { failed.Add((a.Kind, e.Message)); }
        }
        return new RestoreResult(restored, irreversible, failed, reboot);
    }

    // ------------------------------------------------------------ achicar y crear

    public ShrinkSystemPlan Plan(ShrinkSystemRequest r)
    {
        var (dv, pv) = Locate(r.System);
        var resize = _ops.Plan(new ResizePartition(r.System, r.NewLength));   // valida identidad, tipo, BitLocker, dinámicos y el rango de Windows
        long nuevo = ((ResizePartition)resize.Request).NewLength;
        if (nuevo >= pv.Info.Length) throw Err("achicar.err.soloachicar", Size(nuevo), Size(pv.Info.Length));
        long liberado = pv.Info.Length - nuevo;
        string actual = pv.Info.DriveLetter is { Length: 1 } l ? l + ":" : pv.Info.Number.ToString();

        var steps = new List<string>(resize.Steps);
        var warnings = new List<string>(resize.Warnings);
        string resumen;
        if (r.Create is { } c)
        {
            CheckCreate(c, liberado, dv);
            steps.Add(_t("achicar.paso.crear", Size(liberado)));
            steps.Add(string.IsNullOrEmpty(c.Label) ? _t("achicar.paso.formato", FsName(c.Format)) : _t("achicar.paso.formato.etiqueta", FsName(c.Format), c.Label));
            if (c.Letter is { } k) steps.Add(_t("achicar.paso.letra", char.ToUpperInvariant(k)));
            warnings.Add(_t("achicar.aviso.crear"));
            resumen = _t("achicar.plan.resumen.crear", actual, Size(nuevo), Size(liberado));
        }
        else resumen = _t("achicar.plan.resumen", actual, Size(nuevo));
        return new ShrinkSystemPlan(r with { NewLength = nuevo }, resize, resumen, steps, warnings, r.Create is not null, liberado);
    }

    private static string FsName(VolumeFileSystem fs) => fs switch
    {
        VolumeFileSystem.Ntfs => "NTFS", VolumeFileSystem.ReFS => "ReFS", VolumeFileSystem.Fat32 => "FAT32", _ => "exFAT",
    };

    /// <summary>Lo mismo que valida el planificador al crear, pero ahora (antes de achicar), para no achicar y recién ahí enterarse.</summary>
    private void CheckCreate(NewPartitionSpec c, long length, DiskView dv)
    {
        if (c.Format == VolumeFileSystem.ReFS && Native.WindowsEdition.NoPlainRefs(_edition)) throw Err("discos.err.refs.cliente");
        if (c.Format == VolumeFileSystem.Fat32 && length > DiskOpsPlanner.Fat32MaxBytes)
            throw Err("discos.err.fat32.grande", ByteFormat.FormatFloor(DiskOpsPlanner.Fat32MaxBytes), ByteFormat.FormatCeil(length));
        if (!string.IsNullOrEmpty(c.Label))
        {
            if (c.Label.Any(ch => char.IsControl(ch) || ch == '"')) throw Err("discos.err.etiqueta.invalida");
            int max = c.Format switch { VolumeFileSystem.Fat32 => 11, VolumeFileSystem.ExFat => 15, _ => 32 };
            if (c.Label.Length > max) throw Err("discos.err.etiqueta.larga", max, FsName(c.Format));
        }
        if (c.Letter is { } k)
        {
            char u = char.ToUpperInvariant(k);
            if (u is < 'A' or > 'Z') throw Err("discos.err.letra.invalida", k);
            if (_layout.Read().SelectMany(d => d.Partitions).Any(p => p.Info.DriveLetter is { Length: 1 } x && char.ToUpperInvariant(x[0]) == u)
                || (_lettersInUse?.Invoke().Contains(u) ?? false))
                throw Err("discos.err.letra.usada", u);
        }
        if (dv.Disk.Style == PartitionStyleKind.Mbr && dv.Partitions.Count >= DiskOpsPlanner.MbrMaxPrimary) throw Err("discos.err.mbr.cuatro");
    }

    public Task<Report> ApplyAsync(ShrinkSystemPlan plan, IProgressSink progress, CancellationToken ct) =>
        Task.Run(() => Apply(plan, progress, ct), CancellationToken.None);

    private async Task<Report> Apply(ShrinkSystemPlan plan, IProgressSink progress, CancellationToken ct)
    {
        var report = new Report { Operation = _t("achicar.informe.operacion"), Source = plan.Summary, Destination = "", StartedUtc = DateTime.UtcNow };
        bool achicada = false;
        try
        {
            ct.ThrowIfCancellationRequested();
            var r1 = await _ops.ApplyAsync(plan.Resize, progress, ct).ConfigureAwait(false);
            Merge(report, r1);
            if (r1.Aborted || r1.Entries.Any(e => e.Status == ReportStatus.Failed)) return report;
            achicada = true;
            if (plan.Request.Create is { } spec)
            {
                if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
                var (disk, hole) = WaitHole(plan.Request.System);
                var create = _ops.Plan(new CreatePartition(disk, hole.Offset, hole.Length / MiB * MiB, spec.Format, string.IsNullOrEmpty(spec.Label) ? null : spec.Label, spec.Letter));
                var r2 = await _ops.ApplyAsync(create, progress, CancellationToken.None).ConfigureAwait(false);   // ya achicada: crear no se corta a medias
                Merge(report, r2);
                if (r2.Aborted || r2.Entries.Any(x => x.Status == ReportStatus.Failed))
                {
                    report.Aborted = true;
                    report.AbortReason = _t("achicar.err.creando", r2.AbortReason ?? r2.Entries.First(x => x.Status == ReportStatus.Failed).Reason);
                }
            }
        }
        catch (OperationCanceledException) { report.Aborted = true; report.AbortReason = _t(achicada ? "achicar.err.cancelado.creando" : "discos.informe.cancelado"); }
        catch (Exception e)
        {
            report.Aborted = true;
            report.AbortReason = achicada ? _t("achicar.err.creando", e.Message) : e.Message;
            report.Add(new ReportEntry(plan.Summary, ReportStatus.Failed, report.AbortReason));
            progress.Log(Contracts.LogLevel.Error, report.AbortReason);
        }
        finally { report.FinishedUtc = DateTime.UtcNow; }
        return report;
    }

    private static void Merge(Report into, Report from)
    {
        foreach (var e in from.Entries) into.Add(e);
        if (from.Aborted) { into.Aborted = true; into.AbortReason = from.AbortReason; }
    }

    /// <summary>El espacio sin asignar que quedó justo después de la partición achicada (Windows tarda unos segundos en mostrarlo).</summary>
    private (DiskInfo Disk, UnallocatedSpace Hole) WaitHole(PartitionRef sys)
    {
        var until = DateTime.UtcNow + _holeWait;
        while (true)
        {
            var dv = _layout.Read().FirstOrDefault(d => d.Disk.Number == sys.Disk.Number) ?? throw Err("discos.err.disco.noexiste", sys.Disk.Number);
            var pv = dv.Partitions.FirstOrDefault(p => p.Info.Number == sys.Number && p.Info.Offset == sys.Offset) ?? throw Err("discos.err.part.noexiste", sys.Disk.Number, sys.Number);
            long end = pv.Info.Offset + pv.Info.Length;
            var hole = dv.Unallocated.FirstOrDefault(u => u.Offset >= end - MiB && u.Offset <= end + 64 * MiB);
            if (hole is not null) return (dv.Disk, hole);
            if (DateTime.UtcNow >= until) throw Err("achicar.err.sinhueco");
            Thread.Sleep(1000);
        }
    }
}
