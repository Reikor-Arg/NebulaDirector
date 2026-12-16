// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using static NebulaDirector.Tests.DiskOps.DiskOpsData;

namespace NebulaDirector.Tests.DiskOps;

public class LayoutTests
{
    [Fact]
    public void ClasificaLosTiposPorGuidYPorTipoMbr()
    {
        Assert.Equal(PartitionKind.Efi, LayoutBuilder.KindOf(Part(1, 1, 100, null, "FAT32", LayoutBuilder.GptEfi)));
        Assert.Equal(PartitionKind.Msr, LayoutBuilder.KindOf(Part(1, 1, 16, null, null, LayoutBuilder.GptMsr)));
        Assert.Equal(PartitionKind.Recovery, LayoutBuilder.KindOf(Part(1, 1, 16, null, "NTFS", LayoutBuilder.GptRecovery)));
        Assert.Equal(PartitionKind.Basic, LayoutBuilder.KindOf(Part(1, 1, 16)));
        Assert.Equal(PartitionKind.Zfs, LayoutBuilder.KindOf(Part(1, 1, 16, null, null, LayoutBuilder.GptSolarisUsr)));
        Assert.Equal(PartitionKind.Basic, LayoutBuilder.KindOf(Part(1, 1, 16, "D", "NTFS", null, 0x07)));
        Assert.Equal(PartitionKind.Other, LayoutBuilder.KindOf(Part(1, 1, 16, null, null, null, 0x83)));
    }

    [Fact]
    public void ElVolumenBitLockerSuspendidoLlevaLaMarcaPropia()
    {
        var bl = Part(1, 1, 100, "C");
        var disk = DataDisk(parts: new[] { bl });
        var facts = new LayoutFacts { BitLockerVolumes = { bl.VolumePath! }, BitLockerSuspendedVolumes = { bl.VolumePath! } };
        var m = LayoutBuilder.Build(new[] { disk }, facts).Single().Partitions.Single().Marks;
        Assert.True(m.HasFlag(LayoutMarks.BitLocker) && m.HasFlag(LayoutMarks.BitLockerSuspended));
    }

    [Fact]
    public void MarcaSistemaPagefileDinamicoZfsPoolYBitLocker()
    {
        var bl = Part(3, 100, 10, "G");
        var disk = DataDisk(parts: new[]
        {
            Part(1, 1, 1000, "C"), Part(2, 1001, 1000, "D"), bl, Part(4, 200, 10, null, null, LayoutBuilder.GptLdmData),
            Part(5, 300, 10, null, null, LayoutBuilder.GptSolarisUsr), Part(6, 400, 10, null, null, LayoutBuilder.GptStorageSpaces),
        });
        var facts = new LayoutFacts { SystemLetter = 'C', PagefileLetters = { 'D' }, BitLockerVolumes = { bl.VolumePath! } };
        var v = LayoutBuilder.Build(new[] { disk }, facts).Single();
        LayoutMarks M(int n) => v.Partitions.Single(p => p.Info.Number == n).Marks;
        Assert.True(M(1).HasFlag(LayoutMarks.System));
        Assert.True(M(2).HasFlag(LayoutMarks.System));
        Assert.True(M(3).HasFlag(LayoutMarks.BitLocker));
        Assert.False(M(3).HasFlag(LayoutMarks.BitLockerSuspended));
        Assert.True(M(4).HasFlag(LayoutMarks.Dynamic));
        Assert.True(M(5).HasFlag(LayoutMarks.ZfsMember));
        Assert.True(M(6).HasFlag(LayoutMarks.PoolMember));
        // El disco hereda las marcas de sus particiones.
        Assert.True(v.Marks.HasFlag(LayoutMarks.System | LayoutMarks.Dynamic | LayoutMarks.ZfsMember | LayoutMarks.PoolMember | LayoutMarks.BitLocker));
    }

    [Fact]
    public void ElDiscoDePoolEsMiembroYElDeArranqueEsSistema()
    {
        var v = LayoutBuilder.Build(new[] { DataDisk(1), DataDisk(2, boot: true) }, new LayoutFacts { PoolDisks = { 1 } });
        Assert.True(v[0].Marks.HasFlag(LayoutMarks.PoolMember));
        Assert.True(v[1].Marks.HasFlag(LayoutMarks.System));
    }

    [Fact]
    public void LaEfiDelDiscoDeArranqueEsDeSistemaYLaDeOtroDiscoNo()
    {
        var efi = Part(1, 1, 100, null, "FAT32", LayoutBuilder.GptEfi);
        var arranque = LayoutBuilder.Build(new[] { DataDisk(0, boot: true, parts: new[] { efi }) }, new LayoutFacts()).Single();
        Assert.True(arranque.Partitions[0].Marks.HasFlag(LayoutMarks.System));
        var otro = LayoutBuilder.Build(new[] { DataDisk(3, parts: new[] { efi }) }, new LayoutFacts()).Single();
        Assert.Equal(LayoutMarks.None, otro.Partitions[0].Marks);
    }

    [Fact]
    public void EtiquetaYUsoSalenDelVolumen()
    {
        var p = Part(1, 1, 1000, "E");
        var facts = new LayoutFacts { Volumes = { [p.VolumePath!] = ("DATOS", 1000 * MiB, 400 * MiB) } };
        var pv = LayoutBuilder.Build(new[] { DataDisk(parts: new[] { p }) }, facts).Single().Partitions.Single();
        Assert.Equal("DATOS", pv.Label);
        Assert.Equal(600 * MiB, pv.UsedBytes);
    }

    [Fact]
    public void LosHuecosSinAsignarVienenDelDisco()
    {
        var v = LayoutBuilder.Build(new[] { DataDisk() }, new LayoutFacts()).Single();
        Assert.Single(v.Unallocated);
        Assert.Equal(30 * GiB + MiB, v.Unallocated[0].Offset);
    }
}
