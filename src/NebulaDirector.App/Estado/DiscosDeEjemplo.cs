// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Estado;

/// <summary>Discos inventados para ver la ventana sin tocar el equipo (capturas y pruebas).</summary>
internal sealed class DiscosDeEjemplo : IDiskLayout
{
    private const long MiB = 1024L * 1024, GiB = 1024 * MiB;
    private static readonly Guid Efi = new("c12a7328-f81f-11d2-ba4b-00a0c93ec93b");
    private static readonly Guid Msr = new("e3c9e316-0b5c-4db8-817d-f92df00215ae");
    private static readonly Guid Datos = new("ebd0a0a2-b9e5-4433-87c0-68b6b72699c7");
    private static readonly Guid Recuperacion = new("de94bba4-06d1-4d40-a16a-bfd50179d6ac");
    private static readonly Guid Zfs = new("6a898cc3-1dd2-11b2-99a6-080020736631");

    public IReadOnlyList<DiskView> Read() => new[] { Disco0(), Disco1(), Disco2(), Disco3(), Disco4() };

    // El GUID de cada partición sale de su número, posición y largo: así es el mismo en cada lectura (como en un disco real).
    private static PartitionView P(int n, long off, long len, Guid? gpt, byte? mbr, string? letra, string? fs, PartitionKind k,
                                   LayoutMarks m, string? etiqueta, long? usado, bool activa = false) =>
        new(new PartitionInfo(n, off, len, gpt, gpt is null ? null : new Guid(n, (short)(off / MiB), (short)(len / MiB), new byte[8]), mbr, activa, letra, fs, null), k, m, etiqueta, usado);

    private static DiskView Armar(int n, string modelo, long tam, PartitionStyleKind estilo, bool arranque, LayoutMarks marcas, params PartitionView[] ps)
    {
        var info = new DiskInfo(n, modelo, $"SN{n:0000}", tam, 512, 4096, estilo, arranque, arranque,
                                ps.Select(p => p.Info).ToList(), $"UID{n}");
        return new DiskView(info, ps, UnallocatedSpaces.Compute(tam, ps.Select(p => p.Info)), marcas);
    }

    private static DiskView Disco0() => Armar(0, "Samsung SSD 840 EVO 500GB", 465 * GiB, PartitionStyleKind.Mbr, true, LayoutMarks.System,
        P(1, MiB, 500 * MiB, null, 0x07, null, "NTFS", PartitionKind.System, LayoutMarks.System, "Reservada del sistema", 330 * MiB, true),
        P(2, 501 * MiB, 120 * GiB, null, 0x07, "C", "NTFS", PartitionKind.Basic, LayoutMarks.System, "Windows", 78 * GiB),
        P(3, 501 * MiB + 120 * GiB, 300 * GiB, null, 0x07, "D", "NTFS", PartitionKind.Basic, LayoutMarks.None, "Datos", 212 * GiB));

    private static DiskView Disco1() => Armar(1, "WD Black SN770 1TB", 931 * GiB, PartitionStyleKind.Gpt, false, LayoutMarks.None,
        P(1, MiB, 260 * MiB, Efi, null, null, "FAT32", PartitionKind.Efi, LayoutMarks.None, "EFI", 60 * MiB),
        P(2, 261 * MiB, 16 * MiB, Msr, null, null, null, PartitionKind.Msr, LayoutMarks.None, null, null),
        P(3, 277 * MiB, 400 * GiB, Datos, null, "E", "NTFS", PartitionKind.Basic, LayoutMarks.BitLocker, "Trabajo", 250 * GiB),
        P(4, 277 * MiB + 400 * GiB, 400 * GiB, Datos, null, "F", "ReFS", PartitionKind.Basic, LayoutMarks.None, "Proyectos", 120 * GiB),
        P(5, 931 * GiB - 1025 * MiB, 1024 * MiB, Recuperacion, null, null, "NTFS", PartitionKind.Recovery, LayoutMarks.None, "Recuperación", 520 * MiB));

    private static DiskView Disco2() => Armar(2, "ADATA SU650 960GB", 894 * GiB, PartitionStyleKind.Gpt, false, LayoutMarks.ZfsMember,
        P(1, MiB, 300 * GiB, Zfs, null, "G", "ZFS", PartitionKind.Zfs, LayoutMarks.ZfsMember, "tanque", 90 * GiB),
        P(2, MiB + 300 * GiB, 8 * MiB, Zfs, null, null, null, PartitionKind.Zfs, LayoutMarks.ZfsMember, null, null));

    private static DiskView Disco3() => Armar(3, "Kingston DataTraveler 16GB", 14 * GiB, PartitionStyleKind.Mbr, false, LayoutMarks.None,
        P(1, MiB, 14 * GiB - 2 * MiB, null, 0x0C, "H", "FAT32", PartitionKind.Basic, LayoutMarks.None, "USB", 3 * GiB, true));

    private static DiskView Disco4() => Armar(4, "Seagate Barracuda 2TB", 1863 * GiB, PartitionStyleKind.Raw, false, LayoutMarks.None);
}
