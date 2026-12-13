// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using static NebulaDirector.Tests.DiskOps.DiskOpsData;

namespace NebulaDirector.Tests.Raid;

public class LayoutDinamicosTests
{
    private static LayoutFacts Facts(int n = 7) => new()
    {
        DynamicDisks =
        {
            new DynamicDiskFact(n, "Disco dinámico", "DYN" + n, 8 * GiB, 512, new[]
            {
                new DynamicVolumeFact(@"\\?\Volume{a}\", "S", "stripe", "NTFS", 14 * GiB, 10 * GiB, 1 * MiB, 7 * GiB),
                new DynamicVolumeFact(@"\\?\Volume{b}\", null, null, null, 0, -1, 7 * GiB + MiB, 512 * MiB),
            }),
        },
    };

    [Fact]
    public void ElDiscoQueMsftDiskNoListaApareceComoDinamicoConSusVolumenes()
    {
        var vistas = LayoutBuilder.Build(new[] { DataDisk(5) }, Facts());
        Assert.Equal(2, vistas.Count);
        var dyn = vistas[1];
        Assert.Equal(7, dyn.Disk.Number);
        Assert.Equal("DYN7", dyn.Disk.Serial);
        Assert.True(dyn.Marks.HasFlag(LayoutMarks.Dynamic));
        Assert.Equal(2, dyn.Partitions.Count);
        Assert.All(dyn.Partitions, p => Assert.True(p.Marks.HasFlag(LayoutMarks.Dynamic)));
        Assert.Equal("S", dyn.Partitions[0].Info.DriveLetter);
        Assert.Equal("stripe", dyn.Partitions[0].Label);
        Assert.Equal(4 * GiB, dyn.Partitions[0].UsedBytes);
        Assert.Null(dyn.Partitions[1].UsedBytes);
        Assert.Empty(dyn.Unallocated);
        // El disco común sigue igual y sin la marca.
        Assert.False(vistas[0].Marks.HasFlag(LayoutMarks.Dynamic));
    }

    [Fact]
    public void SiMsftDiskYaListaElDiscoNoSeDuplica()
    {
        var vistas = LayoutBuilder.Build(new[] { DataDisk(7) }, Facts(7));
        Assert.Single(vistas);
        Assert.False(vistas[0].Marks.HasFlag(LayoutMarks.Dynamic));
    }

    [Fact]
    public void NoSePuedeOperarUnDiscoDinamico()
    {
        var (planner, layout) = Planner(DataDisk(5), facts: Facts());
        var dyn = layout.Read().Single(v => v.Disk.Number == 7);
        // Ni limpiarlo, ni inicializarlo, ni tocar sus volúmenes.
        Assert.Throws<InvalidOperationException>(() => planner.Plan(new CleanDisk(dyn.Disk)));
        Assert.Throws<InvalidOperationException>(() => planner.Plan(new InitializeDisk(dyn.Disk, PartitionStyleKind.Gpt)));
        var p = dyn.Partitions[0].Info;
        var r = new PartitionRef(dyn.Disk, p.Number, p.Offset, null);
        Assert.Throws<InvalidOperationException>(() => planner.Plan(new DeletePartition(r)));
        Assert.Throws<InvalidOperationException>(() => planner.Plan(new FormatPartition(r, VolumeFileSystem.Ntfs, null)));
    }
}
