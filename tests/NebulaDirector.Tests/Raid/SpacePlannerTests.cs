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

    [Fact]
    public void EspejoDeOchoYDoceGiBUsaLoQueDejaElMasChico()
    {
        var plan = Plan(ResiliencyKind.Mirror, 0, 8, 12);
        // En bruto 6 + 10 GB (2 GB de reserva por disco; con 1 GB un espejo de 7 GB no entró en la VM): útil = min(16 / 2, 16 - 10) = 6 GB.
        Assert.Equal(16 * GiB, plan.RawBytes);
        Assert.Equal(6 * GiB, plan.UsableBytes);
        Assert.Equal(6 * GiB, plan.SizeBytes);
        Assert.Equal(2, plan.DataCopies);
    }

    [Fact]
    public void EspejoAvisaDelFootprintDeDosCincoVeces()
    {
        var plan = Plan(ResiliencyKind.Mirror, 0, 100, 100);
        Assert.Contains(plan.Warnings, w => w.StartsWith("raid.aviso.footprint"));
        Assert.Equal((long)(plan.SizeBytes * 2.5), plan.FootprintBytes);
        // Con footprint 2,5x el tamaño máximo es el 40 % del bruto, no el 50 %.
        Assert.True(plan.SizeBytes <= (long)(plan.RawBytes / 2.5));
        Assert.Contains(plan.Warnings, w => w.StartsWith("raid.aviso.estimado"));
    }

    [Fact]
    public void ParidadDeOchoDocePlusSeisGiBUsaTresColumnas()
    {
        var plan = Plan(ResiliencyKind.Parity, 0, 8, 12, 6);
        Assert.Equal(3, plan.Columns);
        Assert.Equal(2, plan.DataCopies);
        Assert.Equal(8 * GiB, plan.UsableBytes);   // 4 GB del más chico * (3 - 1); con 10 GB CreateVirtualDisk falló en la VM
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
    public void SimpleUsaTodoSinFootprintExtra()
    {
        var plan = Plan(ResiliencyKind.Simple, 0, 10, 20);
        Assert.Equal(26 * GiB, plan.UsableBytes);
        Assert.Equal(plan.SizeBytes, plan.FootprintBytes);
        Assert.DoesNotContain(plan.Warnings, w => w.StartsWith("raid.aviso.footprint"));
    }

    [Fact]
    public void ElTamanoPedidoQueNoEntraSeRechazaPeroConThinSeAcepta()
    {
        Assert.StartsWith("raid.err.tamano.mayor", Rechazo(ResiliencyKind.Mirror, 0, new[] { 100L, 100 }, size: 90 * GiB));
        var plan = P.Plan(new SpaceSpec("E", ResiliencyKind.Mirror, 90 * GiB, true), new[] { Disk(1, 100), Disk(2, 100) });
        Assert.Equal(90 * GiB, plan.SizeBytes);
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
