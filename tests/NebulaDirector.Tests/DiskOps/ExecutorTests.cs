// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Native;
using static NebulaDirector.Tests.DiskOps.DiskOpsData;

namespace NebulaDirector.Tests.DiskOps;

public class ExecutorTests
{
    private sealed class Rig
    {
        public DiskInfo Disk { get; }
        public FakeStorage A { get; } = new();
        public FakeRunner R { get; } = new();
        public FakeLayout Layout { get; }
        public DiskOpsPlanner Planner { get; }
        public DiskOpsExecutor Exec { get; }

        private Rig(DiskInfo disk, WindowsEditionKind ed, LayoutFacts? facts)
        {
            Disk = disk;
            (Planner, Layout) = DiskOpsData.Planner(disk, ed, facts: facts);
            Exec = new DiskOpsExecutor(A, Planner, Layout, R, DiskTexts.Keys, @"C:\Win\System32");
        }

        public static Rig Make(DiskInfo? disk = null, WindowsEditionKind ed = WindowsEditionKind.Professional, LayoutFacts? facts = null) =>
            new(disk ?? DataDisk(), ed, facts);

        public Report Run(DiskOpRequest req)
        {
            var plan = Planner.Plan(req);
            return Exec.ApplyAsync(plan, new NullProgress(), CancellationToken.None).GetAwaiter().GetResult();
        }
    }

    [Fact]
    public void BorrarValidaAntesDeBorrarYRefrescaAlFinal()
    {
        var r = Rig.Make();
        var rep = r.Run(new DeletePartition(Ref(r.Disk, 1)));
        Assert.False(rep.Aborted);
        Assert.Equal(new[] { "AssertPartition", "DeletePartition", "Refresh" }, r.A.Calls);
    }

    [Fact]
    public void SiLaIdentidadFallaNoSeBorraNada()
    {
        var r = Rig.Make();
        r.A.FailOn = "AssertPartition";
        var rep = r.Run(new DeletePartition(Ref(r.Disk, 1)));
        Assert.True(rep.Aborted);
        Assert.DoesNotContain("DeletePartition", r.A.Calls);
        Assert.Equal("Refresh", r.A.Calls.Last());
    }

    [Fact]
    public async Task SiElDiscoSeVolvioDeSistemaDespuesDelPlanNoSeToca()
    {
        var r = Rig.Make();
        var plan = r.Planner.Plan(new DeletePartition(Ref(r.Disk, 1)));
        r.Layout.Disks[0] = r.Layout.Disks[0] with { IsBoot = true };   // cambió entre el plan y el Apply
        var rep = await r.Exec.ApplyAsync(plan, new NullProgress(), CancellationToken.None);
        Assert.True(rep.Aborted);
        Assert.StartsWith("discos.err.sistema", rep.AbortReason);
        Assert.DoesNotContain("DeletePartition", r.A.Calls);
    }

    [Fact]
    public void UnFalloDelApiQuedaEnElInformeYSeRefresca()
    {
        var r = Rig.Make();
        r.A.FailOn = "DeletePartition";
        var rep = r.Run(new DeletePartition(Ref(r.Disk, 1)));
        Assert.True(rep.Aborted);
        Assert.Equal("falla DeletePartition", rep.AbortReason);
        Assert.Contains(rep.Entries, e => e.Status == ReportStatus.Failed);
        Assert.Equal("Refresh", r.A.Calls.Last());
    }

    [Fact]
    public void CrearFormateaYAsignaLetraConAssertAntesDeCadaPaso()
    {
        var r = Rig.Make();
        var rep = r.Run(new CreatePartition(r.Disk, 30 * GiB + MiB, 10 * GiB, VolumeFileSystem.ExFat, "NUEVA", 'g'));
        Assert.False(rep.Aborted);
        Assert.Equal(new[]
        {
            "AssertDisk", "CreatePartition",
            "AssertPartition", "FormatVolume:ExFat:NUEVA:False:False",
            "AssertPartition", "AssignLetter:G",
            "Refresh",
        }, r.A.Calls);
        Assert.Equal((5, 30 * GiB + MiB, 10 * GiB, (VolumeFileSystem?)VolumeFileSystem.ExFat), r.A.Created);
    }

    [Fact]
    public void FormatearUsaElApiConLosParametrosDelPedido()
    {
        var r = Rig.Make();
        r.Run(new FormatPartition(Ref(r.Disk, 1), VolumeFileSystem.Ntfs, "X", Quick: false));
        Assert.Equal(new[] { "AssertPartition", "FormatVolume:Ntfs:X:True:False", "Refresh" }, r.A.Calls);
    }

    [Fact]
    public void DevDriveSinLetraAsignaUnaLibreAntes()
    {
        var disk = DataDisk(parts: new[] { Part(1, 1, 60 * 1024, null) });
        var r = Rig.Make(disk, WindowsEditionKind.Core);
        r.A.Used.UnionWith(new[] { 'Z', 'Y', 'C' });
        var rep = r.Run(new FormatPartition(Ref(disk, 1), VolumeFileSystem.ReFS, "DEV", DevDrive: true));
        Assert.False(rep.Aborted);
        Assert.Equal(new[] { "AssertPartition", "CurrentLetter", "AssertPartition", "AssignLetter:X", "AssertPartition", "FormatDevDrive:X:DEV", "Refresh" }, r.A.Calls);
    }

    [Fact]
    public void CambiarLetraQuitaLaVieja_PonelaNuevaYSiFallaDevuelveLaVieja()
    {
        var r = Rig.Make();
        r.A.Letter = 'E';
        r.Run(new ChangeLetter(Ref(r.Disk, 1), 'K'));
        Assert.Equal(new[] { "AssertPartition", "CurrentLetter", "RemoveLetter:E", "AssertPartition", "AssignLetter:K", "Refresh" }, r.A.Calls);

        var r2 = Rig.Make();
        r2.A.Letter = 'E';
        var assigns = 0;
        r2.A.OnCall = n =>
        {
            if (n.StartsWith("AssignLetter") && assigns++ == 0) throw new IOException("falla K");
        };
        var rep = r2.Run(new ChangeLetter(Ref(r2.Disk, 1), 'K'));
        Assert.True(rep.Aborted);
        Assert.Equal(new[] { "AssertPartition", "CurrentLetter", "RemoveLetter:E", "AssertPartition", "AssignLetter:K", "AssignLetter:E", "Refresh" }, r2.A.Calls);
    }

    [Fact]
    public void ResizeRevalidaElRangoEnVivo()
    {
        var r = Rig.Make();
        r.A.Supported = (5 * GiB, 12 * GiB);
        var rep = r.Run(new ResizePartition(Ref(r.Disk, 1), 8 * GiB));
        Assert.False(rep.Aborted);
        Assert.Equal(new[] { "AssertPartition", "GetSupportedSize", "AssertPartition", $"ResizePartition:{8 * GiB}", "Refresh" }, r.A.Calls);

        var r2 = Rig.Make();
        r2.A.Supported = (9 * GiB, 12 * GiB);   // en vivo el mínimo subió
        var rep2 = r2.Run(new ResizePartition(Ref(r2.Disk, 1), 8 * GiB));
        Assert.True(rep2.Aborted);
        Assert.DoesNotContain(r2.A.Calls, c => c.StartsWith("ResizePartition"));
    }

    [Fact]
    public void EtiquetaInicializarLimpiarYActiva()
    {
        var r = Rig.Make();
        r.Run(new ChangeLabel(Ref(r.Disk, 1), "HOLA"));
        Assert.Equal(new[] { "AssertPartition", "SetLabel:HOLA", "Refresh" }, r.A.Calls);

        var raw = DataDisk(style: PartitionStyleKind.Raw, parts: Array.Empty<PartitionInfo>());
        var r2 = Rig.Make(raw);
        r2.Run(new InitializeDisk(raw, PartitionStyleKind.Mbr));
        Assert.Equal(new[] { "AssertDisk", "Initialize:Mbr", "Refresh" }, r2.A.Calls);

        var r3 = Rig.Make();
        r3.Run(new CleanDisk(r3.Disk));
        Assert.Equal(new[] { "AssertDisk", "Clean", "Refresh" }, r3.A.Calls);

        var mbr = DataDisk(style: PartitionStyleKind.Mbr, parts: new[] { Part(1, 1, 100, "E", "NTFS", null, 7, true), Part(2, 101, 100, "F", "NTFS", null, 7) });
        var r4 = Rig.Make(mbr);
        r4.Run(new SetActive(Ref(mbr, 2)));
        Assert.Equal(new[] { "AssertPartition", "SetActive", "Refresh" }, r4.A.Calls);
    }

    [Fact]
    public void ConvertirDiscoVacioLimpiaEInicializa()
    {
        var d = DataDisk(style: PartitionStyleKind.Mbr, parts: Array.Empty<PartitionInfo>());
        var r = Rig.Make(d);
        r.Run(new ConvertStyle(d, PartitionStyleKind.Gpt));
        Assert.Equal(new[] { "AssertDisk", "ConvertEmpty:Gpt", "Refresh" }, r.A.Calls);
        Assert.Empty(r.R.Calls);
    }

    private static DiskInfo SystemMbr() =>
        DataDisk(0, boot: true, system: true, style: PartitionStyleKind.Mbr, parts: new[] { Part(1, 1, 100, "C", "NTFS", null, 7, true) });

    [Fact]
    public void Mbr2GptValidaYConvierteConRutaAbsoluta()
    {
        var d = SystemMbr();
        var r = Rig.Make(d, facts: new LayoutFacts { SystemLetter = 'C' });
        var rep = r.Run(new ConvertStyle(d, PartitionStyleKind.Gpt));
        Assert.False(rep.Aborted);
        Assert.Equal(new[]
        {
            (@"C:\Win\System32\mbr2gpt.exe", "/validate /disk:0 /allowFullOS"),
            (@"C:\Win\System32\mbr2gpt.exe", "/convert /disk:0 /allowFullOS"),
        }, r.R.Calls);
        Assert.Equal(new[] { "AssertDisk", "AssertDisk", "Refresh" }, r.A.Calls);
    }

    [Fact]
    public void SiMbr2GptValidaConErrorNoConvierte()
    {
        var d = SystemMbr();
        var r = Rig.Make(d, facts: new LayoutFacts { SystemLetter = 'C' });
        r.R.Handler = (_, a) => a.StartsWith("/validate") ? new ProcessResult(1, "no puede", "") : new ProcessResult(0, "", "");
        var rep = r.Run(new ConvertStyle(d, PartitionStyleKind.Gpt));
        Assert.True(rep.Aborted);
        Assert.StartsWith("discos.err.mbr2gpt.validar|1|no puede", rep.AbortReason);
        Assert.Single(r.R.Calls);
    }

    [Fact]
    public async Task CancelarAntesDeEmpezarNoTocaNada()
    {
        var r = Rig.Make();
        var plan = r.Planner.Plan(new DeletePartition(Ref(r.Disk, 1)));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => r.Exec.ApplyAsync(plan, new NullProgress(), cts.Token));
        Assert.DoesNotContain("DeletePartition", r.A.Calls);
    }

    [Fact]
    public async Task ElServicioPlanificaYAplica()
    {
        var r = Rig.Make();
        IDiskOps ops = new DiskOpsService(r.Planner, r.Exec);
        var plan = ops.Plan(new ChangeLabel(Ref(r.Disk, 2), "OK"));
        Assert.False(plan.Destructive);
        var rep = await ops.ApplyAsync(plan, new NullProgress(), CancellationToken.None);
        Assert.False(rep.Aborted);
        Assert.Contains("SetLabel:OK", r.A.Calls);
    }
}
