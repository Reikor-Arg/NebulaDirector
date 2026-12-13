// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Zfs;

namespace NebulaDirector.Tests.Zfs;

public class ZpoolParsersTests
{
    [Fact]
    public void ListHpReal()
    {
        var l = ZpoolParsers.ParseList(Fix.Read("list-Hp.txt"));
        var p = Assert.Single(l);
        Assert.Equal(new ZpoolListRow("tank", 4160749568, 667648, 4160081920, 0, 0, "ONLINE"), p);
    }

    [Fact]
    public void ListVerboseUnVdev()
    {
        var f = Assert.Single(ZpoolParsers.ParseListFull(Fix.Read("list-v-Hp-single.txt")));
        Assert.Equal("tank", f.Pool.Name);
        var v = Assert.Single(f.Vdevs);
        Assert.Equal("Harddisk1Partition2", v.Name);
        Assert.Equal(4294967296, v.Size);
        Assert.False(v.IsGroup);
        Assert.Equal("ONLINE", v.Health);
        Assert.Equal(ZpoolLayout.Stripe, ZpoolParsers.InferLayout(f.Vdevs));
    }

    [Fact]
    public void ListVerboseConIndirectTrasRemove()
    {
        // Salida real de la VM tras zpool remove: queda indirect-0 con "-" en los números.
        var text = "tank\t5100273664\t168673280\t4931600384\t-\t-\t0\t3\t1.00\tONLINE\t-\n\tindirect-0\t-\t-\t-\t-\t-\t-\t-\t-\tONLINE\t-\n\tHarddisk0Partition2\t5368709120\t168673280\t4931600384\t-\t-\t0\t3\t-\tONLINE\t-\n";
        var f = Assert.Single(ZpoolParsers.ParseListFull(text));
        Assert.Equal(2, f.Vdevs.Count);
        Assert.True(f.Vdevs[0].IsGroup);
        Assert.Null(f.Vdevs[0].Size);
        Assert.Equal(5368709120, f.Vdevs[1].Size);
        Assert.Equal(3, f.Pool.Capacity);
    }

    [Theory]
    [InlineData("sint-list-v-mirror.txt", ZpoolLayout.Mirror, 2)]
    [InlineData("sint-list-v-raidz1.txt", ZpoolLayout.RaidZ1, 3)]
    public void LayoutDeLosGrupos(string file, ZpoolLayout esperado, int hojas)
    {
        var f = Assert.Single(ZpoolParsers.ParseListFull(Fix.Read(file)));
        Assert.Equal(esperado, ZpoolParsers.InferLayout(f.Vdevs));
        Assert.Equal(hojas, f.Vdevs.Count(v => !v.IsGroup));
    }

    [Fact]
    public void ListaVaciaOSinPools()
    {
        Assert.Empty(ZpoolParsers.ParseList(""));
        Assert.Empty(ZpoolParsers.ParseList("no pools available\n"));
    }

    [Fact]
    public void StatusRealConPathAbsoluto()
    {
        var s = ZpoolParsers.ParseStatus(Fix.Read("status-P-single.txt"));
        Assert.Equal("tank", s.Pool);
        Assert.Equal("ONLINE", s.State);
        Assert.Equal(ZpoolScanKind.None, s.Scan.Kind);
        Assert.False(s.RemoveInProgress);
        Assert.Equal(new[] { "//?/Harddisk1Partition2" }, s.Leaves);
        Assert.Equal(0, s.Vdevs[0].Depth);
        Assert.Equal(1, s.Vdevs[1].Depth);
        Assert.Equal("No known data errors", s.ErrorsText);
    }

    [Fact]
    public void StatusTrasAgregarConScrubTerminado()
    {
        var s = ZpoolParsers.ParseStatus(Fix.Read("v05-add.txt")); // incluye líneas sueltas de zpool add antes del status
        Assert.Equal(ZpoolScanKind.ScrubFinished, s.Scan.Kind);
        Assert.Equal(0, s.Scan.Errors);
        Assert.Equal(new[] { "//?/Harddisk1Partition2", "//?/Harddisk0Partition2" }, s.Leaves);
    }

    [Fact]
    public void StatusTrasRemoveTerminado()
    {
        var s = ZpoolParsers.ParseStatus(Fix.Read("v05-remove.txt"));
        Assert.False(s.RemoveInProgress);
        Assert.Contains("completed", s.RemoveText);
        Assert.Equal(new[] { "//?/Harddisk0Partition2" }, s.Leaves);
        Assert.Equal(ZpoolScanKind.ScrubFinished, s.Scan.Kind);
    }

    [Fact]
    public void StatusSinPathAbsoluto()
    {
        var s = ZpoolParsers.ParseStatus(Fix.Read("v05-scrub.txt"));
        Assert.Equal(new[] { "Harddisk0Partition2" }, s.Leaves);
        Assert.Equal(ZpoolScanKind.ScrubFinished, s.Scan.Kind);
    }

    [Fact]
    public void StatusScrubYRemoveEnCurso()
    {
        var sc = ZpoolParsers.ParseStatus(Fix.Read("sint-status-scrub-en-curso.txt"));
        Assert.Equal(ZpoolScanKind.ScrubInProgress, sc.Scan.Kind);
        Assert.Equal(27.5, sc.Scan.PercentDone);
        var rm = ZpoolParsers.ParseStatus(Fix.Read("sint-status-remove-en-curso.txt"));
        Assert.True(rm.RemoveInProgress);
        Assert.Equal(2, rm.Leaves.Count());
    }

    [Fact]
    public void StatusDegradadoConGrupoYErrores()
    {
        var s = ZpoolParsers.ParseStatus(Fix.Read("sint-status-degradado-errores.txt"));
        Assert.Equal("DEGRADED", s.State);
        Assert.Equal(3, s.Scan.Errors);
        Assert.Equal(new[] { "//?/Harddisk1Partition2", "//?/Harddisk2Partition2" }, s.Leaves);
        var u = s.Vdevs.Single(v => v.Name.EndsWith("Harddisk2Partition2"));
        Assert.Equal("UNAVAIL", u.State);
        Assert.Equal(2, u.Depth);
        Assert.StartsWith("3 data errors", s.ErrorsText);
    }

    [Fact]
    public void ZfsGetConAtimeTemporal()
    {
        var d = ZpoolParsers.ParseGet(Fix.Read("zfs-get-all.txt"));
        var tank = d["tank"];
        Assert.Equal(new ZfsProperty("on", "temporary"), tank["atime"]);          // se creó con atime=off pero sale "on temporary"
        Assert.Equal(new ZfsProperty("lz4", "local"), tank["compression"]);
        Assert.Equal(new ZfsProperty("insensitive", "-"), tank["casesensitivity"]);
        Assert.Equal(new ZfsProperty("Z", "local"), tank["driveletter"]);
        Assert.Equal("formD", tank["normalization"].Value);
        Assert.Equal("442368", tank["used"].Value);
    }

    [Fact]
    public void ZpoolGetYZfsList()
    {
        var g = ZpoolParsers.ParseGet(Fix.Read("zpool-get-all.txt"))["tank"];
        Assert.Equal("12", g["ashift"].Value);
        Assert.Equal("local", g["ashift"].Source);
        var l = Assert.Single(ZpoolParsers.ParseZfsList(Fix.Read("zfs-list-Hp.txt")));
        Assert.Equal(new ZfsDatasetRow("tank", 442368, 4026089472, 122880, "/tank"), l);
    }

    [Fact]
    public void ImportSinPools()
    {
        Assert.Empty(ZpoolParsers.ParseImport(Fix.Read("import-ninguno.txt")));
    }

    [Fact]
    public void ImportDescubrimientoConDosPools()
    {
        var l = ZpoolParsers.ParseImport(Fix.Read("sint-import-descubrimiento.txt"));
        Assert.Equal(2, l.Count);
        Assert.Equal("tank", l[0].Name);
        Assert.Equal("7202308475313835760", l[0].Id);
        Assert.Equal("ONLINE", l[0].State);
        Assert.Equal(new[] { "//?/Harddisk3Partition2" }, l[0].Vdevs);
        Assert.Equal("datos", l[1].Name);
        Assert.Equal("DEGRADED", l[1].State);
        Assert.Equal(new[] { "//?/Harddisk4Partition2", "//?/Harddisk5Partition2" }, l[1].Vdevs);
    }
}
