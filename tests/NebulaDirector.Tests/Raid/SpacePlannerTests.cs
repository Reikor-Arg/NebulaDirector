// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Raid;
using static NebulaDirector.Tests.Raid.RaidData;

namespace NebulaDirector.Tests.Raid;

public class SpacePlannerTests
{
    private static readonly SpacePlanner P = new(DiskTexts.Keys);

    private static SpacePlan Plan(ResiliencyKind k, int copies, params long[] gib) =>
        P.Plan(new SpaceSpec("E", k, null, false, copies), gib.Select((g, i) => Disk(i + 1, g)).ToList());

    private static string Rechazo(ResiliencyKind k, int copies, long[] gib, long? size = null, bool thin = false) =>
        Assert.Throws<InvalidOperationException>(() =>
            P.Plan(new SpaceSpec("E", k, size, thin, copies), gib.Select((g, i) => Disk(i + 1, g)).ToList())).Message;

    [Theory]
    [InlineData(ResiliencyKind.Simple, 0, 1)]
    [InlineData(ResiliencyKind.Mirror, 0, 2)]
    [InlineData(ResiliencyKind.Mirror, 3, 5)]
    [InlineData(ResiliencyKind.Parity, 0, 3)]
    [InlineData(ResiliencyKind.Parity, 3, 7)]
    public void ElMinimoDeDiscosSeAceptaYUnoMenosSeRechaza(ResiliencyKind k, int copies, int min)
    {
        Plan(k, copies, Enumerable.Repeat(100L, min).ToArray());
        if (min > 1) Assert.StartsWith("raid.err.minimo", Rechazo(k, copies, Enumerable.Repeat(100L, min - 1).ToArray()));
    }

    // Medido en la VM Pro (Windows 11, New-VirtualDisk -UseMaximumSize, Fixed, columnas por defecto). Tamaños en GiB.
    [Theory]
    [InlineData(new long[] { 8, 12 }, 12)]
    [InlineData(new long[] { 6, 8 }, 8)]
    [InlineData(new long[] { 6, 12 }, 8)]
    [InlineData(new long[] { 6, 8, 12 }, 12)]
    public void SimpleCoincideConElMaximoQueCreaWindows(long[] discos, long esperadoGiB)
    {
        var plan = Plan(ResiliencyKind.Simple, 0, discos);
        Assert.Equal(esperadoGiB * GiB, plan.UsableBytes);
        Assert.Equal(esperadoGiB * GiB, plan.SizeBytes);
    }

    [Theory]
    [InlineData(new long[] { 8, 12 }, 5)]
    [InlineData(new long[] { 6, 8 }, 3)]
    [InlineData(new long[] { 6, 12 }, 3)]
    [InlineData(new long[] { 6, 8, 12 }, 9)]
    public void EspejoCoincideConElMaximoQueCreaWindows(long[] discos, long esperadoGiB)
    {
        var plan = Plan(ResiliencyKind.Mirror, 0, discos);
        Assert.Equal(esperadoGiB * GiB, plan.UsableBytes);
        Assert.Equal(esperadoGiB * GiB, plan.SizeBytes);
        Assert.Equal(2, plan.DataCopies);
    }

    [Fact]
    public void EspejoAvisaDelFootprintMedido()
    {
        // 8 + 12 GiB: Windows ocupa 12,5 GiB en el pool para un espejo de 5 GiB (2 copias + 2,5 GiB de reserva).
        var plan = Plan(ResiliencyKind.Mirror, 0, 8, 12);
        Assert.Contains(plan.Warnings, w => w.StartsWith("raid.aviso.footprint"));
        Assert.Equal(12 * GiB + GiB / 2, plan.FootprintBytes);
        Assert.Contains(plan.Warnings, w => w.StartsWith("raid.aviso.estimado"));
    }

    [Fact]
    public void ParidadDeOchoDocePlusSeisGiBUsaTresColumnas()
    {
        var plan = Plan(ResiliencyKind.Parity, 0, 8, 12, 6);
        Assert.Equal(3, plan.Columns);
        Assert.Equal(2, plan.DataCopies);
        Assert.Equal(8 * GiB, plan.UsableBytes);   // 4 GB del más chico * (3 - 1); con 10 GB CreateVirtualDisk falló en la VM
        Assert.Equal(14 * GiB + GiB / 2, plan.FootprintBytes);   // medido: 3 columnas de 4 GiB + 2,5 GiB
        Assert.Contains(plan.Warnings, w => w.StartsWith("raid.aviso.desparejos"));
    }

    [Fact]
    public void DobleParidadUsaSieteColumnas()
    {
        var plan = Plan(ResiliencyKind.Parity, 3, 50, 50, 50, 50, 50, 50, 50);
        Assert.Equal(7, plan.Columns);
        Assert.Equal(3, plan.DataCopies);
        Assert.Equal(5 * 48 * GiB, plan.UsableBytes);   // 48 GB por disco * (7 - 2)
    }

    [Fact]
    public void SimpleOcupaElTamanoMasMediaGiBPorDiscoUsado()
    {
        var plan = Plan(ResiliencyKind.Simple, 0, 8, 12);
        Assert.Equal(13 * GiB, plan.FootprintBytes);   // medido: 12 GiB + 0,5 GiB por cada uno de los 2 discos
        Assert.DoesNotContain(plan.Warnings, w => w.StartsWith("raid.aviso.footprint"));
    }

    [Fact]
    public void ElTamanoPedidoQueNoEntraSeRechazaPeroConThinSeAcepta()
    {
        Assert.StartsWith("raid.err.tamano.mayor", Rechazo(ResiliencyKind.Mirror, 0, new[] { 100L, 100 }, size: 99 * GiB));
        var plan = P.Plan(new SpaceSpec("E", ResiliencyKind.Mirror, 99 * GiB, true), new[] { Disk(1, 100), Disk(2, 100) });
        Assert.Equal(99 * GiB, plan.SizeBytes);
        Assert.Contains(plan.Warnings, w => w.StartsWith("raid.aviso.thin"));
    }

    [Fact]
    public void ElTamanoMinimoEsUnSlab()
    {
        Assert.StartsWith("raid.err.tamano.minimo", Rechazo(ResiliencyKind.Simple, 0, new[] { 10L }, size: 1024));
    }

    [Fact]
    public void RechazaDiscoDeSistemaConParticionesSinIdentidadYRepetido()
    {
        var spec = new SpaceSpec("E", ResiliencyKind.Mirror);
        Assert.StartsWith("raid.err.sistema", Assert.Throws<InvalidOperationException>(() => P.Plan(spec, new[] { Disk(1, 10), Disk(0, 10, boot: true) })).Message);
        var conParticion = Disk(2, 10, new[] { NebulaDirector.Tests.DiskOps.DiskOpsData.Part(1, 1, 100) });
        Assert.StartsWith("raid.err.particiones", Assert.Throws<InvalidOperationException>(() => P.Plan(spec, new[] { Disk(1, 10), conParticion })).Message);
        var sinSerie = Disk(3, 10) with { Serial = null, UniqueId = null };
        Assert.StartsWith("raid.err.sinidentidad", Assert.Throws<InvalidOperationException>(() => P.Plan(spec, new[] { Disk(1, 10), sinSerie })).Message);
        Assert.StartsWith("raid.err.duplicado", Assert.Throws<InvalidOperationException>(() => P.Plan(spec, new[] { Disk(1, 10), Disk(1, 10) })).Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" x")]
    [InlineData("a\"b")]
    [InlineData("a\\b")]
    [InlineData("a*")]
    public void RechazaNombresInvalidos(string nombre)
    {
        Assert.False(SpacePlanner.ValidName(nombre));
        Assert.StartsWith("raid.err.nombre", Assert.Throws<InvalidOperationException>(() =>
            P.Plan(new SpaceSpec(nombre, ResiliencyKind.Simple), new[] { Disk(1, 10) })).Message);
    }

    [Fact]
    public void RechazaCopiasInvalidasYLetraInvalida()
    {
        Assert.StartsWith("raid.err.copias", Rechazo(ResiliencyKind.Simple, 2, new[] { 10L }));
        Assert.StartsWith("raid.err.copias", Rechazo(ResiliencyKind.Mirror, 4, new[] { 10L, 10 }));
        Assert.StartsWith("raid.err.letra", Assert.Throws<InvalidOperationException>(() =>
            P.Plan(new SpaceSpec("E", ResiliencyKind.Simple, Letter: '1'), new[] { Disk(1, 10) })).Message);
    }
}
