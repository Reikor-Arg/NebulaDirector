// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Raid;
using static NebulaDirector.Tests.Raid.RaidData;

namespace NebulaDirector.Tests.Raid;

public class DynamicDisksTests
{
    private static (DynamicDisks D, List<string[]> Scripts, List<DiskInfo> Asserted) Make(List<DiskInfo> disks, WindowsEditionKind ed = WindowsEditionKind.Professional,
                                                                                         List<DiskInfo>? ahora = null)
    {
        var scripts = new List<string[]>();
        var asserted = new List<DiskInfo>();
        var d = new DynamicDisks(DiskTexts.Keys, () => ahora ?? disks, asserted.Add, l => { scripts.Add(l); return "ok"; }, () => ed);
        return (d, scripts, asserted);
    }

    [Theory]
    [InlineData(WindowsEditionKind.Core, false)]
    [InlineData(WindowsEditionKind.Professional, true)]
    [InlineData(WindowsEditionKind.Enterprise, true)]
    [InlineData(WindowsEditionKind.Education, true)]
    public void HomeNoOfreceDinamicos(WindowsEditionKind ed, bool esperado)
    {
        var (d, _, _) = Make(new());
        Assert.Equal(esperado, d.Supported(ed));
    }

    [Fact]
    public async Task EnHomeElPlanSeRechaza()
    {
        var discos = new List<DiskInfo> { Disk(1, 10), Disk(2, 10) };
        var (d, scripts, _) = Make(discos, WindowsEditionKind.Core);
        Assert.StartsWith("raid.err.dinamico.home", Assert.Throws<InvalidOperationException>(() => d.Plan(DynamicVolumeKind.Striped, discos, WindowsEditionKind.Core)).Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => d.CreateAsync(DynamicVolumeKind.Striped, discos, CancellationToken.None));
        Assert.Empty(scripts);
    }

    [Fact]
    public void CapacidadYAvisosPorTipo()
    {
        var discos = new List<DiskInfo> { Disk(1, 10), Disk(2, 20) };
        var (d, _, _) = Make(discos);
        var per = 10 * GiB - DynamicDisks.Margin;
        Assert.Equal(per * 2, d.Plan(DynamicVolumeKind.Striped, discos, WindowsEditionKind.Professional).UsableBytes);
        Assert.Equal(per, d.Plan(DynamicVolumeKind.Mirrored, discos, WindowsEditionKind.Professional).UsableBytes);
        var span = d.Plan(DynamicVolumeKind.Spanned, discos, WindowsEditionKind.Professional);
        Assert.Equal(30 * GiB - 2 * DynamicDisks.Margin, span.UsableBytes);
        Assert.Contains(span.Warnings, w => w.StartsWith("raid.aviso.dinamico.obsoleto"));
        Assert.Contains(span.Warnings, w => w.StartsWith("raid.aviso.span.sinredundancia"));
    }

    [Fact]
    public void Raid5SoloEnServerConTresDiscosYCapacidadNMenos1PorElMasChico()
    {
        var discos = new List<DiskInfo> { Disk(1, 10), Disk(2, 20), Disk(3, 12) };
        var (d, scripts, _) = Make(discos, WindowsEditionKind.Server);
        var per = 10 * GiB - DynamicDisks.Margin;
        var plan = d.Plan(DynamicVolumeKind.Raid5, discos, WindowsEditionKind.Server);
        Assert.Equal(per * 2, plan.UsableBytes);
        Assert.Contains(plan.Warnings, w => w.StartsWith("raid.aviso.raid5.resync"));
        Assert.Contains(plan.Warnings, w => w.StartsWith("raid.aviso.desparejos"));
        Assert.StartsWith("raid.err.dinamico.minimo", Assert.Throws<InvalidOperationException>(() => d.Plan(DynamicVolumeKind.Raid5, discos.Take(2).ToList(), WindowsEditionKind.Server)).Message);
        foreach (var ed in new[] { WindowsEditionKind.Core, WindowsEditionKind.Professional, WindowsEditionKind.Enterprise, WindowsEditionKind.Other })
            Assert.StartsWith(ed == WindowsEditionKind.Core ? "raid.err.dinamico.home" : "raid.err.dinamico.raid5.edicion",
                Assert.Throws<InvalidOperationException>(() => d.Plan(DynamicVolumeKind.Raid5, discos, ed)).Message);
        var s = DynamicDisks.Script(DynamicVolumeKind.Raid5, discos);
        long mb = (10 * GiB - DynamicDisks.Margin) / (1024 * 1024);
        Assert.Contains($"create volume raid size={mb} disk=1,2,3", s);
        Assert.Contains("format fs=ntfs quick", s);
        Assert.Empty(scripts);
    }

    [Fact]
    public void ExigeMinimosYRechazaDiscosDeSistemaOConParticiones()
    {
        var (d, _, _) = Make(new());
        var uno = new[] { Disk(1, 10) };
        Assert.StartsWith("raid.err.dinamico.minimo", Assert.Throws<InvalidOperationException>(() => d.Plan(DynamicVolumeKind.Striped, uno, WindowsEditionKind.Professional)).Message);
        var tres = new[] { Disk(1, 10), Disk(2, 10), Disk(3, 10) };
        Assert.StartsWith("raid.err.dinamico.espejo2", Assert.Throws<InvalidOperationException>(() => d.Plan(DynamicVolumeKind.Mirrored, tres, WindowsEditionKind.Professional)).Message);
        var boot = new[] { Disk(1, 10), Disk(0, 10, boot: true) };
        Assert.StartsWith("raid.err.sistema", Assert.Throws<InvalidOperationException>(() => d.Plan(DynamicVolumeKind.Striped, boot, WindowsEditionKind.Professional)).Message);
    }

    [Fact]
    public void GuionDeStripe()
    {
        var s = DynamicDisks.Script(DynamicVolumeKind.Striped, new[] { Disk(3, 8), Disk(4, 12) });
        long mb = (8 * GiB - DynamicDisks.Margin) / (1024 * 1024);
        Assert.Equal(new[]
        {
            "select disk 3", "online disk noerr", "attributes disk clear readonly noerr", "convert gpt noerr", "convert dynamic",
            "select disk 4", "online disk noerr", "attributes disk clear readonly noerr", "convert gpt noerr", "convert dynamic",
            $"create volume stripe size={mb} disk=3,4", "format fs=ntfs quick", "assign",
        }, s);
    }

    [Fact]
    public void GuionDeEspejoCreaSimpleYAgregaElSegundoDisco()
    {
        var s = DynamicDisks.Script(DynamicVolumeKind.Mirrored, new[] { Disk(3, 8), Disk(4, 12) });
        long mb = (8 * GiB - DynamicDisks.Margin) / (1024 * 1024);
        Assert.Contains($"create volume simple size={mb} disk=3", s);
        Assert.Equal("add disk=4", s[^1]);
        Assert.True(Array.IndexOf(s, "format fs=ntfs quick") < Array.IndexOf(s, "add disk=4"));
    }

    [Fact]
    public void GuionDeSpanExtiendeConElResto()
    {
        var s = DynamicDisks.Script(DynamicVolumeKind.Spanned, new[] { Disk(3, 8), Disk(4, 12), Disk(5, 6) });
        Assert.Contains("create volume simple disk=3", s);
        Assert.Contains("extend disk=4", s);
        Assert.Contains("extend disk=5", s);
        Assert.True(Array.IndexOf(s, "extend disk=5") < Array.IndexOf(s, "format fs=ntfs quick"));
    }

    [Fact]
    public async Task CreaRevalidandoIdentidadYCorreElGuion()
    {
        var discos = new List<DiskInfo> { Disk(3, 8), Disk(4, 12) };
        var (d, scripts, asserted) = Make(discos);
        await d.CreateAsync(DynamicVolumeKind.Striped, discos, CancellationToken.None);
        Assert.Equal(2, asserted.Count);
        Assert.Equal(2, scripts.Count);
        Assert.Equal(DynamicDisks.PrepareScript(discos), scripts[0]);
        Assert.Equal(DynamicDisks.Script(DynamicVolumeKind.Striped, discos)[^3..], scripts[1]);
    }

    private const string ListDisk = @"
  Disk ###  Status         Size     Free     Dyn  Gpt
  --------  -------------  -------  -------  ---  ---
  Disk 0    Online           64 GB      0 B        *
  Disk 3    Online         8192 MB  8175 MB   *   *
  Disk 4    Online           12 GB    11 GB   *   *
";

    [Fact]
    public void ElTamanoDelVolumenSaleDelLibreRealQueInformaDiskpartMenosUnMb()
    {
        var discos = new[] { Disk(3, 8), Disk(4, 12) };
        Assert.Equal(8174, DynamicDisks.PerDiskMb(ListDisk, discos));
        Assert.Equal(8174, DynamicDisks.PerDiskMb(ListDisk.Replace("Disk ", "Disco ").Replace("Online", "En línea"), discos));
    }

    [Fact]
    public void SiDiskpartRedondeaAGbOnoSeLeeSeUsaElMargenFijo()
    {
        var discos = new[] { Disk(4, 12) };
        Assert.Equal((12 * GiB - DynamicDisks.Margin) / (1024 * 1024), DynamicDisks.PerDiskMb(ListDisk, discos));
        Assert.Equal((12 * GiB - DynamicDisks.Margin) / (1024 * 1024), DynamicDisks.PerDiskMb("ok", discos));
    }

    [Fact]
    public async Task SiElDiscoCambioNoSeConvierteNada()
    {
        var elegidos = new List<DiskInfo> { Disk(3, 8), Disk(4, 12) };
        var ahora = new List<DiskInfo> { elegidos[0], elegidos[1] with { Serial = "OTRA" } };
        var (d, scripts, _) = Make(elegidos, ahora: ahora);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => d.CreateAsync(DynamicVolumeKind.Striped, elegidos, CancellationToken.None));
        Assert.StartsWith("raid.err.disco.cambio", ex.Message);
        Assert.Empty(scripts);

        var scripts2 = new List<string[]>();
        var d2 = new DynamicDisks(DiskTexts.Keys, () => elegidos, _ => throw new IOException("otro disco"), l => { scripts2.Add(l); return "ok"; }, () => WindowsEditionKind.Professional);
        await Assert.ThrowsAsync<IOException>(() => d2.CreateAsync(DynamicVolumeKind.Striped, elegidos, CancellationToken.None));
        Assert.Empty(scripts2);
    }
}
