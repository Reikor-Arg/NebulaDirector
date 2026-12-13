// SPDX-License-Identifier: GPL-3.0-or-later
using System.Security.Cryptography;
using System.Text;
using NebulaDirector.Core.Clone;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Native;

namespace NebulaDirector.Core.Conversion;

/// <summary>
/// Plan puro de la conversión NTFS a ZFS o Dev Drive en el mismo disco. Valida contra el layout de ahora y calcula los tamaños:
/// A se achica a max(usado + margen, mínimo de Windows); B (temporal) va al final de lo que ocupaba A.
/// Lanza InvalidOperationException con un texto claro (<c>discos.conv.err.*</c>) si no se puede. No toca nada.
/// </summary>
public sealed class ConversionPlanner
{
    public const long MiB = 1024 * 1024;
    public const long GiB = 1024 * MiB;
    public const long DevDriveMinBytes = 50 * GiB;

    private readonly IDiskLayout _layout;
    private readonly DiskText _t;
    private readonly Func<PartitionRef, (long Min, long Max)> _supportedSize;
    private readonly Func<IReadOnlyList<string>> _poolNames;
    private readonly string? _journalDir;
    private readonly Func<bool> _devDriveOk;
    private readonly Func<bool> _zfsOk;

    public ConversionPlanner(IDiskLayout layout, DiskText t, Func<PartitionRef, (long Min, long Max)> supportedSize,
                             Func<IReadOnlyList<string>> poolNames, string? journalDir = null, Func<bool>? devDriveSupported = null, Func<bool>? zfsSupported = null)
    {
        _layout = layout; _t = t; _supportedSize = supportedSize; _poolNames = poolNames; _journalDir = journalDir;
        _devDriveOk = devDriveSupported ?? WindowsEdition.DevDriveAvailable;
        _zfsOk = zfsSupported ?? WindowsEdition.ZfsAvailable;
    }

    private Exception Err(string key, params object?[] args) => new InvalidOperationException(_t(key, args));

    internal static long AlignUp(long v) => (v + MiB - 1) / MiB * MiB;
    internal static long AlignDown(long v) => v / MiB * MiB;

    /// <summary>Margen sobre lo usado: 5 % y por lo menos 1 GB.</summary>
    public static long Margin(long used) => Math.Max(GiB, used / 20);

    public static string Size(long bytes) => ByteFormat.Format(bytes);

    /// <summary>Carpeta de los diarios de conversión. Único lugar donde se decide: cambiarla acá la mueve para todos (motor, retomar, listar).</summary>
    public static string JournalDirectory(string? directory = null) => directory ?? CloneJournal.DefaultDirectory;

    public static string JournalPathFor(DiskInfo disk, string? directory = null)
    {
        var serial = !string.IsNullOrWhiteSpace(disk.Serial) ? disk.Serial! : !string.IsNullOrWhiteSpace(disk.UniqueId) ? disk.UniqueId! : "disco" + disk.Number;
        var safe = new string(serial.Trim().Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        return Path.Combine(JournalDirectory(directory), $"conversion-{safe}.tsv");
    }

    public ConversionPlan Plan(PartitionRef source, ConversionTarget target)
    {
        if (target == ConversionTarget.ReFS) throw Err("discos.conv.err.refs");
        if (target == ConversionTarget.Zfs && !_zfsOk()) throw Err("zfs.err.version");
        if (target == ConversionTarget.DevDrive && !_devDriveOk()) throw Err("discos.err.devdrive.version");

        var dv = _layout.Read().FirstOrDefault(d => d.Disk.Number == source.Disk.Number)
                 ?? throw Err("discos.err.disco.noexiste", source.Disk.Number);
        if (!CloneSafety.Same(dv.Disk, source.Disk)) throw Err("discos.err.disco.cambio", source.Disk.Number);
        var pv = dv.Partitions.FirstOrDefault(p => p.Info.Number == source.Number)
                 ?? throw Err("discos.err.part.noexiste", source.Disk.Number, source.Number);
        if (pv.Info.Offset != source.Offset) throw Err("discos.err.part.offset", source.Number, pv.Info.Offset, source.Offset);
        if (source.GptId is { } g && pv.Info.GptId is { } cur && g != cur) throw Err("discos.err.part.guid", source.Number);

        var disk = dv.Disk;
        int n = disk.Number;

        // Protecciones: disco de arranque o de sistema, dinámico, miembro de Espacio o de pool, pagefile, BitLocker.
        if (disk.IsBoot || disk.IsSystem || dv.Marks.HasFlag(LayoutMarks.System) || pv.Marks.HasFlag(LayoutMarks.System)) throw Err("discos.err.sistema", n);
        if (dv.Marks.HasFlag(LayoutMarks.Dynamic)) throw Err("discos.err.dinamico", n);
        if (dv.Marks.HasFlag(LayoutMarks.PoolMember)) throw Err("discos.err.pool", n);
        if (dv.Marks.HasFlag(LayoutMarks.ZfsMember) || pv.Marks.HasFlag(LayoutMarks.ZfsMember)) throw Err("discos.err.zfs", n);
        if (pv.Marks.HasFlag(LayoutMarks.BitLocker)) throw Err("discos.conv.err.bitlocker", source.Number);

        if (!string.Equals(pv.Info.FileSystem, "NTFS", StringComparison.OrdinalIgnoreCase)) throw Err("discos.conv.err.ntfs", source.Number, pv.Info.FileSystem ?? "RAW");
        if (!CloneSafety.HasIdentity(disk)) throw Err("discos.conv.err.sinidentidad", n);
        if (pv.Info.DriveLetter is not { Length: 1 } ls || !char.IsAsciiLetter(ls[0])) throw Err("discos.conv.err.sinletra", source.Number);
        char letter = char.ToUpperInvariant(ls[0]);
        if (pv.UsedBytes is not { } used) throw Err("discos.conv.err.sinuso", source.Number);

        if (target == ConversionTarget.Zfs)
        {
            if (disk.Style != PartitionStyleKind.Gpt) throw Err("discos.conv.err.gpt", n);
            if (pv.Info.GptId is null) throw Err("discos.conv.err.singuid", source.Number);
        }
        else if (disk.Style == PartitionStyleKind.Mbr && disk.Partitions.Count >= 4) throw Err("discos.conv.err.mbr.cuatro", n);

        // Tamaños.
        long orig = pv.Info.Length;
        long need = AlignUp(used + Margin(used));
        var (min, _) = _supportedSize(source with { GptId = pv.Info.GptId });
        long shrunk = AlignUp(Math.Max(need, min));
        long end = AlignDown(pv.Info.Offset + orig);
        long freeFrom = pv.Info.Offset + shrunk;
        if (shrunk >= orig || end - freeFrom < MiB)
            throw Err("discos.conv.err.sinlugar", Size(orig), Size(used), Size(shrunk));

        long tempLen;
        if (target == ConversionTarget.Zfs)
        {
            tempLen = need;
            if (end - tempLen < freeFrom)
                throw Err("discos.conv.err.sinlugar.b", Size(end - freeFrom), Size(tempLen), Size(used));
        }
        else
        {
            tempLen = AlignDown(end - freeFrom);
            if (tempLen < need) throw Err("discos.conv.err.sinlugar.b", Size(tempLen), Size(need), Size(used));
            if (tempLen < DevDriveMinBytes) throw Err("discos.conv.err.devdrive.tamano", Size(DevDriveMinBytes), Size(tempLen));
        }
        long tempOffset = end - tempLen;

        string pool = "";
        if (target == ConversionTarget.Zfs)
        {
            var existentes = _poolNames();
            pool = "Pool" + letter;
            for (int i = 2; existentes.Contains(pool, StringComparer.OrdinalIgnoreCase); i++) pool = $"Pool{letter}{i}";
        }
        var label = CloneSafety.SanitizeLabel(pv.Label);

        var ids = new List<ConversionStep>();
        if (target == ConversionTarget.Zfs) ids.Add(ConversionStep.InstallZfs);
        ids.Add(ConversionStep.ShrinkSource);
        ids.Add(ConversionStep.CreateTemp);
        ids.Add(target == ConversionTarget.Zfs ? ConversionStep.CreatePool : ConversionStep.FormatTemp);
        ids.Add(ConversionStep.Copy);
        ids.Add(ConversionStep.Verify);
        ids.Add(ConversionStep.Confirm);
        ids.Add(ConversionStep.DeleteSource);
        if (target == ConversionTarget.Zfs)
            ids.AddRange(new[]
            {
                ConversionStep.CreateFront, ConversionStep.AddFront, ConversionStep.RemoveTemp, ConversionStep.DeleteTemp,
                ConversionStep.GrowFront, ConversionStep.OnlineExpand,
            });
        ids.Add(ConversionStep.AssignLetter);
        if (target == ConversionTarget.Zfs) ids.Add(ConversionStep.FinalScrub);

        var steps = ids.Select(s => StepText(s, target, letter, pool, shrunk, tempLen, orig)).ToList();

        var warnings = new List<string> { _t("discos.conv.aviso.cerrar", letter), _t("discos.conv.aviso.borra", letter) };
        if (target == ConversionTarget.Zfs) warnings.Add(_t("discos.conv.aviso.zfs"));
        else warnings.Add(_t("discos.conv.aviso.devdrive", Size(tempOffset - pv.Info.Offset)));

        var fp = Fingerprint(disk.Number, disk.Serial, disk.UniqueId, disk.SizeBytes, pv.Info.Number, pv.Info.Offset, pv.Info.Length, pv.Info.GptId,
                             target, shrunk, tempOffset, tempLen, pool);
        return new ConversionPlan(source with { GptId = pv.Info.GptId }, target, steps, warnings, false,
            JournalPathFor(disk, _journalDir), ids, letter, orig, used, shrunk, tempOffset, tempLen, pool, label, fp);
    }

    private string StepText(ConversionStep s, ConversionTarget target, char letter, string pool, long shrunk, long tempLen, long orig) => s switch
    {
        ConversionStep.InstallZfs => _t("discos.conv.paso.instalarzfs"),
        ConversionStep.ShrinkSource => _t("discos.conv.paso.achicar", letter, Size(orig), Size(shrunk)),
        ConversionStep.CreateTemp => _t("discos.conv.paso.creartemp", Size(tempLen)),
        ConversionStep.CreatePool => _t("discos.conv.paso.crearpool", pool),
        ConversionStep.FormatTemp => _t("discos.conv.paso.formatotemp"),
        ConversionStep.Copy => _t("discos.conv.paso.copiar", letter),
        ConversionStep.Verify => _t(target == ConversionTarget.Zfs ? "discos.conv.paso.verificar.zfs" : "discos.conv.paso.verificar.devdrive"),
        ConversionStep.Confirm => _t("discos.conv.paso.confirmar"),
        ConversionStep.DeleteSource => _t("discos.conv.paso.borrar", letter),
        ConversionStep.CreateFront => _t("discos.conv.paso.crearfrente"),
        ConversionStep.AddFront => _t("discos.conv.paso.agregar", pool),
        ConversionStep.RemoveTemp => _t("discos.conv.paso.quitar", pool),
        ConversionStep.DeleteTemp => _t("discos.conv.paso.borrartemp"),
        ConversionStep.GrowFront => _t("discos.conv.paso.agrandar"),
        ConversionStep.OnlineExpand => _t("discos.conv.paso.expandir", pool),
        ConversionStep.AssignLetter => _t("discos.conv.paso.letra", letter),
        ConversionStep.FinalScrub => _t("discos.conv.paso.scrub", pool),
        _ => s.ToString(),
    };

    /// <summary>Huella del plan. Se recalcula con los campos P del diario al retomar (si no coincide con la línea PLAN, el diario está alterado).</summary>
    internal static string Fingerprint(int diskNumber, string? serial, string? uniqueId, long diskSize, int partNumber, long partOffset, long partLength,
                                       Guid? gpt, ConversionTarget target, long shrunk, long tempOffset, long tempLen, string pool)
    {
        var sb = new StringBuilder();
        sb.Append(diskNumber).Append('|').Append(serial).Append('|').Append(uniqueId).Append('|').Append(diskSize).Append('|')
          .Append(partNumber).Append('|').Append(partOffset).Append('|').Append(partLength).Append('|').Append(gpt).Append('|')
          .Append(target).Append('|').Append(shrunk).Append('|').Append(tempOffset).Append('|').Append(tempLen).Append('|').Append(pool);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }
}
