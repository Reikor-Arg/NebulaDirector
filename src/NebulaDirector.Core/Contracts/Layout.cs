// SPDX-License-Identifier: GPL-3.0-or-later
namespace NebulaDirector.Core.Contracts;

public enum PartitionKind { Unknown, Basic, Efi, Msr, Recovery, System, Zfs, Other }

/// <summary>Marcas que impiden o condicionan operaciones destructivas sobre un disco o una partición.</summary>
[Flags]
public enum LayoutMarks
{
    None = 0,
    Dynamic = 1,        // disco dinámico (LDM)
    PoolMember = 2,     // miembro de un Espacio de almacenamiento
    ZfsMember = 4,      // miembro de un pool ZFS
    BitLocker = 8,
    System = 16,        // arranque, sistema o pagefile
    BitLockerSuspended = 32,   // junto con BitLocker: el volumen está cifrado pero con la protección suspendida
}

/// <summary>Tramo de disco sin partición (sin asignar).</summary>
public sealed record UnallocatedSpace(long Offset, long Length);

public sealed record PartitionView(PartitionInfo Info, PartitionKind Kind, LayoutMarks Marks, string? Label = null,
                                   long? UsedBytes = null);

public sealed record DiskView(DiskInfo Disk, IReadOnlyList<PartitionView> Partitions, IReadOnlyList<UnallocatedSpace> Unallocated,
                              LayoutMarks Marks);

public interface IDiskLayout
{
    IReadOnlyList<DiskView> Read();
}

/// <summary>Cálculo puro de los espacios sin asignar de un disco.</summary>
public static class UnallocatedSpaces
{
    public const long MiB = 1024 * 1024;

    /// <summary>
    /// Huecos entre particiones, alineados a <paramref name="alignment"/>. El primer MiB y el último
    /// (<paramref name="reservedEnd"/>) quedan reservados para las tablas de particiones. Los huecos menores que la alineación no se informan.
    /// </summary>
    public static IReadOnlyList<UnallocatedSpace> Compute(long diskSize, IEnumerable<PartitionInfo> partitions,
                                                          long alignment = MiB, long reservedEnd = MiB)
    {
        if (alignment <= 0) throw new ArgumentOutOfRangeException(nameof(alignment));
        var result = new List<UnallocatedSpace>();
        long limit = diskSize - reservedEnd;
        long cursor = alignment;   // primer MiB reservado (MBR / GPT)

        void Gap(long from, long to)
        {
            long start = AlignUp(from, alignment), end = to / alignment * alignment;
            if (end - start >= alignment) result.Add(new UnallocatedSpace(start, end - start));
        }

        foreach (var p in partitions.OrderBy(x => x.Offset))
        {
            if (p.Offset > cursor) Gap(cursor, Math.Min(p.Offset, limit));
            cursor = Math.Max(cursor, p.Offset + p.Length);
        }
        if (limit > cursor) Gap(cursor, limit);
        return result;
    }

    private static long AlignUp(long v, long a) => (v + a - 1) / a * a;
}
