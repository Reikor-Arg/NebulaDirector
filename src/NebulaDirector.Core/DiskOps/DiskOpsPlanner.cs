// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using NebulaDirector.Core.Clone;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Native;

namespace NebulaDirector.Core.DiskOps;

/// <summary>
/// Plan de una operación de disco: valida contra el layout actual y explica qué va a pasar. No toca nada.
/// Lanza InvalidOperationException con un texto claro (clave <c>discos.err.*</c>) si no se puede.
/// </summary>
public sealed class DiskOpsPlanner
{
    public const long MiB = 1024 * 1024;
    public const long GiB = 1024 * MiB;
    public const long Fat32MaxBytes = 32 * GiB;       // Windows no formatea FAT32 más grande
    public const long DevDriveMinBytes = 50 * GiB;    // mínimo de Dev Drive
    public const long RefsMinBytes = 2 * GiB;         // piso real de ReFS común (validado en Server 2025: 200 MB "Size Not Supported", 512 MB y 1 GB "Failed", 2 GB anda)
    public const int MbrMaxPrimary = 4;

    private readonly IDiskLayout _layout;
    private readonly DiskText _t;
    private readonly WindowsEditionKind _edition;
    private readonly Func<PartitionRef, (long Min, long Max)>? _supportedSize;
    private readonly Func<int> _build;

    public DiskOpsPlanner(IDiskLayout layout, DiskText t, WindowsEditionKind edition,
                          Func<PartitionRef, (long Min, long Max)>? supportedSize = null, Func<int>? build = null)
    {
        _layout = layout; _t = t; _edition = edition; _supportedSize = supportedSize; _build = build ?? WindowsEdition.CurrentBuild;
    }

    private Exception Err(string key, params object?[] args) => new InvalidOperationException(_t(key, args));

    /// <summary>Un disco GPT que solo trae la partición reservada de Microsoft (MSR) cuenta como vacío (así lo deja "convert gpt").</summary>
    public static bool OnlyMsr(IReadOnlyList<PartitionInfo> parts) => parts.All(p => p.GptType == ClonePlanner.GptMsr);

    public static bool IsEmptyDisk(DiskView dv) => dv.Partitions.All(p => p.Kind == PartitionKind.Msr);

    public DiskOpPlan Plan(DiskOpRequest request) => request switch
    {
        CreatePartition r => PlanCreate(r),
        DeletePartition r => PlanDelete(r),
        FormatPartition r => PlanFormat(r),
        ChangeLetter r => PlanLetter(r),
        ChangeLabel r => PlanLabel(r),
        ResizePartition r => PlanResize(r),
        ConvertStyle r => PlanConvert(r),
        InitializeDisk r => PlanInitialize(r),
        CleanDisk r => PlanClean(r),
        SetActive r => PlanActive(r),
        _ => throw Err("discos.err.operacion", request.GetType().Name),
    };

    // ------------------------------------------------------------ búsqueda y reglas comunes

    private DiskView FindDisk(DiskInfo expected)
    {
        var dv = _layout.Read().FirstOrDefault(d => d.Disk.Number == expected.Number)
                 ?? throw Err("discos.err.disco.noexiste", expected.Number);
        if (!CloneSafety.Same(dv.Disk, expected)) throw Err("discos.err.disco.cambio", expected.Number);
        return dv;
    }

    private (DiskView Disk, PartitionView Part) FindPartition(PartitionRef r)
    {
        var dv = FindDisk(r.Disk);
        var pv = dv.Partitions.FirstOrDefault(p => p.Info.Number == r.Number)
                 ?? throw Err("discos.err.part.noexiste", r.Disk.Number, r.Number);
        if (pv.Info.Offset != r.Offset) throw Err("discos.err.part.offset", r.Number, Size(pv.Info.Offset), Size(r.Offset));
        if (r.GptId is { } g && pv.Info.GptId is { } cur && g != cur) throw Err("discos.err.part.guid", r.Number);
        return (dv, pv);
    }

    /// <summary>Rechazo para operaciones destructivas: disco de arranque/sistema, pagefile, dinámico, miembro de Espacio o de ZFS.</summary>
    private void RejectProtected(DiskView dv, bool allowSystem = false)
    {
        var m = dv.Marks | dv.Partitions.Aggregate(LayoutMarks.None, (a, p) => a | p.Marks);
        int n = dv.Disk.Number;
        if (m.HasFlag(LayoutMarks.Dynamic)) throw Err("discos.err.dinamico", n);
        if (m.HasFlag(LayoutMarks.PoolMember)) throw Err("discos.err.pool", n);
        if (m.HasFlag(LayoutMarks.ZfsMember)) throw Err("discos.err.zfs", n);
        if (!allowSystem && (dv.Disk.IsBoot || dv.Disk.IsSystem || m.HasFlag(LayoutMarks.System))) throw Err("discos.err.sistema", n);
    }

    private static string Size(long bytes) => ByteFormat.Format(bytes);

    private string DiskName(DiskInfo d) => _t("discos.plan.disco", d.Number, d.Model, Size(d.SizeBytes));

    private string PartName(PartitionRef r, PartitionView pv) =>
        _t("discos.plan.particion", r.Number, r.Disk.Number, Size(pv.Info.Length),
           pv.Info.DriveLetter is { Length: > 0 } l ? l + ":" : "-");

    private static string FsName(VolumeFileSystem fs) => fs switch
    {
        VolumeFileSystem.Ntfs => "NTFS", VolumeFileSystem.ReFS => "ReFS", VolumeFileSystem.Fat32 => "FAT32", _ => "exFAT",
    };

    private static int LabelLimit(string? fs) => fs?.ToUpperInvariant() switch { "FAT32" or "FAT" => 11, "EXFAT" => 15, _ => 32 };

    private void CheckLabel(string? label, string? fs)
    {
        if (string.IsNullOrEmpty(label)) return;
        if (label.Any(c => char.IsControl(c) || c == '"')) throw Err("discos.err.etiqueta.invalida");
        int max = LabelLimit(fs);
        if (label.Length > max) throw Err("discos.err.etiqueta.larga", max, fs ?? "NTFS");
    }

    private void CheckLetter(char letter, DiskView dv)
    {
        char l = char.ToUpperInvariant(letter);
        if (l is < 'A' or > 'Z') throw Err("discos.err.letra.invalida", letter);
        if (_layout.Read().SelectMany(d => d.Partitions).Any(p => p.Info.DriveLetter is { Length: 1 } x && char.ToUpperInvariant(x[0]) == l))
            throw Err("discos.err.letra.usada", l);
    }

    private void CheckFormat(VolumeFileSystem fs, bool devDrive, bool integrity, long length, string? label)
    {
        if (devDrive && !WindowsEdition.DevDriveSupported(_edition, _build())) throw Err("discos.err.devdrive.version");
        if (devDrive && fs != VolumeFileSystem.ReFS) throw Err("discos.err.devdrive.refs");
        if (devDrive && length < DevDriveMinBytes) throw Err("discos.err.devdrive.tamano", ByteFormat.FormatCeil(DevDriveMinBytes), ByteFormat.FormatFloor(length));
        if (fs == VolumeFileSystem.ReFS && !devDrive && WindowsEdition.NoPlainRefs(_edition)) throw Err("discos.err.refs.cliente");
        if (fs == VolumeFileSystem.ReFS && !devDrive && length < RefsMinBytes) throw Err("discos.err.refs.minimo", ByteFormat.FormatCeil(RefsMinBytes), ByteFormat.FormatFloor(length));
        if (integrity && fs != VolumeFileSystem.ReFS) throw Err("discos.err.integridad.refs");
        if (fs == VolumeFileSystem.Fat32 && length > Fat32MaxBytes) throw Err("discos.err.fat32.grande", ByteFormat.FormatFloor(Fat32MaxBytes), ByteFormat.FormatCeil(length));
        CheckLabel(label, FsName(fs));
    }

    private List<string> FormatSteps(VolumeFileSystem fs, string? label, bool quick, bool devDrive, bool integrity)
    {
        var steps = new List<string>();
        var sinEtiqueta = string.IsNullOrEmpty(label);
        steps.Add(devDrive ? (sinEtiqueta ? _t("discos.paso.formato.devdrive.sinetiqueta") : _t("discos.paso.formato.devdrive", label!))
                           : (sinEtiqueta ? _t("discos.paso.formato.sinetiqueta", FsName(fs), _t(quick ? "discos.rapido" : "discos.completo"))
                                          : _t("discos.paso.formato", FsName(fs), label!, _t(quick ? "discos.rapido" : "discos.completo"))));
        if (integrity) steps.Add(_t("discos.paso.integridad"));
        return steps;
    }

    // ------------------------------------------------------------ operaciones

    private DiskOpPlan PlanCreate(CreatePartition r)
    {
        var dv = FindDisk(r.Disk);
        if (dv.Disk.Style == PartitionStyleKind.Raw) throw Err("discos.err.sinestilo", r.Disk.Number);
        if (r.Length < MiB) throw Err("discos.err.largo.minimo");
        if (r.Offset % MiB != 0 || r.Length % MiB != 0) throw Err("discos.err.alineacion");
        if (!dv.Unallocated.Any(u => r.Offset >= u.Offset && r.Offset + r.Length <= u.Offset + u.Length))
            throw Err("discos.err.sinhueco", Size(r.Length), r.Disk.Number);
        if (dv.Disk.Style == PartitionStyleKind.Mbr)
        {
            if (dv.Partitions.Count >= MbrMaxPrimary) throw Err("discos.err.mbr.cuatro");
            if (r.Offset + r.Length > 2199023255552L - MiB) throw Err("discos.err.mbr.2tb");
        }
        if (r.Letter is { } l)
        {
            if (r.Format is null) throw Err("discos.err.letra.sinformato");
            CheckLetter(l, dv);
        }
        var warnings = new List<string>();
        var steps = new List<string> { _t("discos.paso.crear", Size(r.Length), Size(r.Offset)) };
        if (r.Format is { } fs)
        {
            CheckFormat(fs, false, false, r.Length, r.Label);
            steps.AddRange(FormatSteps(fs, r.Label, true, false, false));
        }
        else CheckLabel(r.Label, null);
        if (r.Letter is { } l2) steps.Add(_t("discos.paso.letra", char.ToUpperInvariant(l2)));
        AddDiskWarnings(dv, warnings);
        return new DiskOpPlan(r, _t("discos.plan.crear", Size(r.Length), DiskName(dv.Disk)), steps, warnings, false);
    }

    private DiskOpPlan PlanDelete(DeletePartition r)
    {
        var (dv, pv) = FindPartition(r.Partition);
        RejectProtected(dv);
        if (pv.Marks.HasFlag(LayoutMarks.System)) throw Err("discos.err.sistema", dv.Disk.Number);
        var warnings = new List<string> { _t("discos.aviso.borra.datos") };
        if (pv.Kind is PartitionKind.Efi or PartitionKind.Msr or PartitionKind.Recovery) warnings.Add(_t("discos.aviso.borra.especial", pv.Kind));
        if (pv.Marks.HasFlag(LayoutMarks.BitLocker)) warnings.Add(_t("discos.aviso.bitlocker"));
        if (pv.UsedBytes is > 0) warnings.Add(_t("discos.aviso.usado", Size(pv.UsedBytes.Value)));
        var steps = new List<string> { _t("discos.paso.borrar", r.Partition.Number) };
        return new DiskOpPlan(r, _t("discos.plan.borrar", PartName(r.Partition, pv)), steps, warnings, true);
    }

    private DiskOpPlan PlanFormat(FormatPartition r)
    {
        var (dv, pv) = FindPartition(r.Partition);
        RejectProtected(dv);
        if (pv.Marks.HasFlag(LayoutMarks.System)) throw Err("discos.err.sistema", dv.Disk.Number);
        if (pv.Kind is PartitionKind.Msr or PartitionKind.Efi or PartitionKind.Recovery or PartitionKind.Zfs)
            throw Err("discos.err.formato.especial", pv.Kind);
        CheckFormat(r.FileSystem, r.DevDrive, r.Integrity, pv.Info.Length, r.Label);
        var warnings = new List<string> { _t("discos.aviso.borra.datos") };
        if (pv.Marks.HasFlag(LayoutMarks.BitLocker)) warnings.Add(_t("discos.aviso.bitlocker"));
        if (pv.UsedBytes is > 0) warnings.Add(_t("discos.aviso.usado", Size(pv.UsedBytes.Value)));
        if (r.DevDrive && string.IsNullOrEmpty(pv.Info.DriveLetter)) warnings.Add(_t("discos.aviso.devdrive.letra"));
        var steps = FormatSteps(r.FileSystem, r.Label, r.Quick, r.DevDrive, r.Integrity);
        return new DiskOpPlan(r, _t("discos.plan.formatear", PartName(r.Partition, pv), r.DevDrive ? "Dev Drive" : FsName(r.FileSystem)),
                              steps, warnings, true);
    }

    private DiskOpPlan PlanLetter(ChangeLetter r)
    {
        var (dv, pv) = FindPartition(r.Partition);
        char? current = pv.Info.DriveLetter is { Length: 1 } c ? char.ToUpperInvariant(c[0]) : null;
        var warnings = new List<string>();
        var steps = new List<string>();
        if (r.NewLetter is null)
        {
            if (current is null) throw Err("discos.err.letra.sinletra", r.Partition.Number);
            steps.Add(_t("discos.paso.letra.quitar", current));
        }
        else
        {
            char n = char.ToUpperInvariant(r.NewLetter.Value);
            if (n == current) throw Err("discos.err.letra.igual", n);
            CheckLetter(n, dv);
            if (current is not null) steps.Add(_t("discos.paso.letra.quitar", current));
            steps.Add(_t("discos.paso.letra", n));
        }
        if (pv.Marks.HasFlag(LayoutMarks.System) || dv.Disk.IsBoot || dv.Disk.IsSystem) warnings.Add(_t("discos.aviso.letra.sistema"));
        return new DiskOpPlan(r, _t("discos.plan.letra", PartName(r.Partition, pv), r.NewLetter is { } x ? char.ToUpperInvariant(x) + ":" : "-"),
                              steps, warnings, false);
    }

    private DiskOpPlan PlanLabel(ChangeLabel r)
    {
        var (_, pv) = FindPartition(r.Partition);
        if (string.IsNullOrEmpty(pv.Info.FileSystem) || pv.Info.VolumePath is null) throw Err("discos.err.etiqueta.sinvolumen", r.Partition.Number);
        CheckLabel(r.Label, pv.Info.FileSystem);
        var vacia = string.IsNullOrEmpty(r.Label);
        return new DiskOpPlan(r, vacia ? _t("discos.plan.etiqueta.vacia", PartName(r.Partition, pv)) : _t("discos.plan.etiqueta", PartName(r.Partition, pv), r.Label),
                              new[] { vacia ? _t("discos.paso.etiqueta.vacia") : _t("discos.paso.etiqueta", r.Label) }, Array.Empty<string>(), false);
    }

    private DiskOpPlan PlanResize(ResizePartition r)
    {
        var (dv, pv) = FindPartition(r.Partition);
        RejectDynamicPoolZfs(dv);
        if (pv.Marks.HasFlag(LayoutMarks.BitLocker)) throw Err("discos.err.bitlocker.tamano", r.Partition.Number);
        if (pv.Kind is not (PartitionKind.Basic or PartitionKind.Unknown) || string.IsNullOrEmpty(pv.Info.FileSystem))
            throw Err("discos.err.tamano.tipo", r.Partition.Number);
        // Windows trabaja en MiB: un largo que no es múltiplo se alinea al MiB más cercano, y un cambio de menos de 1 MiB no hace nada y se rechaza.
        long aligned = (r.NewLength + MiB / 2) / MiB * MiB;
        if (aligned < MiB) throw Err("discos.err.largo.minimo");
        if (Math.Abs(aligned - pv.Info.Length) < MiB) throw Err("discos.err.tamano.igual");
        r = r with { NewLength = aligned };
        bool shrink = r.NewLength < pv.Info.Length;
        // Antes de mirar el mínimo que da Windows (en ReFS es el largo actual y el mensaje diría "menor que el mínimo"): lo claro es que ReFS no se achica.
        if (shrink && string.Equals(pv.Info.FileSystem, "ReFS", StringComparison.OrdinalIgnoreCase)) throw Err("discos.err.refs.achicar");   // ReFS (y Dev Drive) solo se agranda
        var warnings = new List<string>();
        if (_supportedSize is not null)
        {
            var (min, max) = _supportedSize(r.Partition);
            if (r.NewLength < min) throw Err("discos.err.tamano.menor", ByteFormat.FormatFloor(r.NewLength), ByteFormat.FormatCeil(min));
            if (r.NewLength > max) throw Err("discos.err.tamano.mayor", ByteFormat.FormatCeil(r.NewLength), ByteFormat.FormatFloor(max));
        }
        if (shrink) warnings.Add(_t("discos.aviso.achicar"));
        if (dv.Disk.IsBoot || dv.Disk.IsSystem) warnings.Add(_t("discos.aviso.tamano.sistema"));
        if (pv.Marks.HasFlag(LayoutMarks.System)) warnings.Add(_t("achicar.aviso.caliente"));   // la partición de Windows se cambia en caliente
        var steps = new List<string> { _t(shrink ? "discos.paso.achicar" : "discos.paso.agrandar", Size(pv.Info.Length), Size(r.NewLength)) };
        return new DiskOpPlan(r, _t("discos.plan.tamano", PartName(r.Partition, pv), Size(r.NewLength)), steps, warnings, false);
    }

    private void RejectDynamicPoolZfs(DiskView dv)
    {
        var m = dv.Marks | dv.Partitions.Aggregate(LayoutMarks.None, (a, p) => a | p.Marks);
        if (m.HasFlag(LayoutMarks.Dynamic)) throw Err("discos.err.dinamico", dv.Disk.Number);
        if (m.HasFlag(LayoutMarks.PoolMember)) throw Err("discos.err.pool", dv.Disk.Number);
        if (m.HasFlag(LayoutMarks.ZfsMember)) throw Err("discos.err.zfs", dv.Disk.Number);
    }

    private DiskOpPlan PlanInitialize(InitializeDisk r)
    {
        var dv = FindDisk(r.Disk);
        if (r.Style == PartitionStyleKind.Raw) throw Err("discos.err.estilo.invalido");
        if (dv.Disk.Style != PartitionStyleKind.Raw || dv.Partitions.Count > 0) throw Err("discos.err.yainicializado", r.Disk.Number, dv.Disk.Style);
        var warnings = new List<string>();
        if (r.Style == PartitionStyleKind.Mbr && dv.Disk.SizeBytes > 2199023255552L) warnings.Add(_t("discos.aviso.mbr.2tb"));
        return new DiskOpPlan(r, _t("discos.plan.inicializar", DiskName(dv.Disk), r.Style.ToString().ToUpperInvariant()),
                              new[] { _t("discos.paso.inicializar", r.Style.ToString().ToUpperInvariant()) }, warnings, false);
    }

    private DiskOpPlan PlanClean(CleanDisk r)
    {
        var dv = FindDisk(r.Disk);
        RejectProtected(dv);
        var warnings = new List<string> { _t("discos.aviso.limpiar.todo", dv.Partitions.Count) };
        if (dv.Marks.HasFlag(LayoutMarks.BitLocker)) warnings.Add(_t("discos.aviso.bitlocker"));
        return new DiskOpPlan(r, _t("discos.plan.limpiar", DiskName(dv.Disk)), new[] { _t("discos.paso.limpiar") }, warnings, true);
    }

    private DiskOpPlan PlanConvert(ConvertStyle r)
    {
        var dv = FindDisk(r.Disk);
        var d = dv.Disk;
        if (r.Target == PartitionStyleKind.Raw) throw Err("discos.err.estilo.invalido");
        if (d.Style == PartitionStyleKind.Raw) throw Err("discos.err.sinestilo", d.Number);
        if (d.Style == r.Target) throw Err("discos.err.estilo.igual", d.Number, r.Target);
        var tgt = r.Target.ToString().ToUpperInvariant();
        var warnings = new List<string>();

        if (IsEmptyDisk(dv))
        {
            RejectProtected(dv);
            warnings.Add(_t("discos.aviso.convertir.vacio"));
            return new DiskOpPlan(r, _t("discos.plan.convertir", DiskName(d), d.Style.ToString().ToUpperInvariant(), tgt),
                                  new[] { _t("discos.paso.limpiar"), _t("discos.paso.inicializar", tgt) }, warnings, false);
        }

        // Con datos: solo MBR -> GPT del disco de sistema, con mbr2gpt (conserva las particiones). GPT -> MBR con datos NO: usar el Clon.
        if (r.Target != PartitionStyleKind.Gpt) throw Err("discos.err.convertir.gptmbr", d.Number);
        if (!(d.IsBoot || d.IsSystem)) throw Err("discos.err.convertir.datos", d.Number);
        RejectProtected(dv, allowSystem: true);
        warnings.Add(_t("discos.aviso.mbr2gpt.uefi"));
        warnings.Add(_t("discos.aviso.mbr2gpt.bitlocker"));
        // BitLocker con la protección activa no: hay que suspenderla o descifrar. Suspendida sí (mbr2gpt la convierte y BitLocker sigue sano).
        var conBitLocker = dv.Partitions.Where(p => p.Marks.HasFlag(LayoutMarks.BitLocker)).ToList();
        if (conBitLocker.Any(p => !p.Marks.HasFlag(LayoutMarks.BitLockerSuspended))) throw Err("discos.err.convertir.bitlocker", d.Number);
        if (conBitLocker.Count > 0) warnings.Add(_t("discos.aviso.mbr2gpt.bitlocker.suspendido"));
        // La GPT secundaria ocupa los ultimos 33 sectores: si una particion llega hasta ahi, mbr2gpt falla.
        long fin = d.Partitions.Count == 0 ? 0 : d.Partitions.Max(p => p.Offset + p.Length);
        if (d.SizeBytes - fin < 33L * d.LogicalSectorSize) throw Err("discos.err.convertir.sinfinal", d.Number);
        return new DiskOpPlan(r, _t("discos.plan.convertir", DiskName(d), "MBR", "GPT"),
                              new[] { _t("discos.paso.mbr2gpt.validar", d.Number), _t("discos.paso.mbr2gpt.convertir", d.Number) }, warnings, false);
    }

    private DiskOpPlan PlanActive(SetActive r)
    {
        var (dv, pv) = FindPartition(r.Partition);
        if (dv.Disk.Style != PartitionStyleKind.Mbr) throw Err("discos.err.activa.mbr", dv.Disk.Number);
        if (pv.Info.IsActive) throw Err("discos.err.activa.ya", r.Partition.Number);
        if (pv.Kind != PartitionKind.Basic) throw Err("discos.err.activa.tipo", r.Partition.Number);
        RejectProtected(dv); // otra partición activa en el disco de arranque MBR = la PC no arranca
        var warnings = new List<string> { _t("discos.aviso.activa.arranque") };
        return new DiskOpPlan(r, _t("discos.plan.activa", PartName(r.Partition, pv)),
                              new[] { _t("discos.paso.activa", r.Partition.Number) }, warnings, false);
    }

    private void AddDiskWarnings(DiskView dv, List<string> warnings)
    {
        if (dv.Disk.IsBoot || dv.Disk.IsSystem) warnings.Add(_t("discos.aviso.disco.sistema", dv.Disk.Number));
    }
}
