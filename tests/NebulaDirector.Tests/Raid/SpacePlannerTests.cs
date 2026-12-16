// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Raid;
using static NebulaDirector.Tests.Raid.RaidData;

namespace NebulaDirector.Tests.Raid;

public class SpacePlannerTests
{
    // Las cifras de abajo se midieron en Windows 11 Pro 26200 y Server 2025 (compilacion >= 26100).
    private static readonly SpacePlanner P = new(DiskTexts.Keys, 26100);
    // Server 2019/2022 (17763/20348): paridad mas estricta, footprint mayor. Sin compilacion conocida (0) se usa la regla conservadora.
    private static readonly SpacePlanner L = new(DiskTexts.Keys, 17763);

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
    [InlineData(new long[] { 6, 8, 12 }, 8)]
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


    // Medido en la VM Pro (2026-12-16, New-VirtualDisk Fixed, 3 columnas, redundancia 1): con 4+ discos el maximo sale de repartir
    // las columnas entre discos de distinto tamano (cada disco aporta tamano - 2 GiB y no puede tener mas de 1/2 de los datos).
    [Theory]
    [InlineData(new long[] { 6, 8, 10, 12 }, 18, 29.5)]
    [InlineData(new long[] { 5, 7, 9, 12 }, 14, 23.5)]
    [InlineData(new long[] { 7, 9, 10, 12 }, 20, 32.5)]
    [InlineData(new long[] { 5, 6, 7, 8 }, 12, 20.5)]
    [InlineData(new long[] { 5, 7, 8, 10, 12 }, 20, 32.5)]   // borde: Windows crea 22 o 20 segun la corrida; la reserva de 2 GiB da 20
    [InlineData(new long[] { 6, 7, 9, 10, 12 }, 22, 35.5)]
    [InlineData(new long[] { 5, 6, 7, 8, 9 }, 16, 26.5)]
    [InlineData(new long[] { 5, 6, 7, 8, 9, 10, 12 }, 28, 45.5)]
    [InlineData(new long[] { 5, 6, 7, 8, 9, 10 }, 22, 36.5)]
    public void ParidadConCuatroOMasDiscosCoincideConElMaximoQueCreaWindows(long[] discos, long esperadoGiB, double footprintGiB)
    {
        var plan = Plan(ResiliencyKind.Parity, 0, discos);
        Assert.Equal(esperadoGiB * GiB, plan.UsableBytes);
        Assert.Equal(esperadoGiB * GiB, plan.SizeBytes);
        Assert.Equal(3, plan.Columns);
        Assert.Equal((long)(footprintGiB * GiB), plan.FootprintBytes);
    }

    [Fact]
    public void DobleParidadConSieteDiscosDesparejosCoincideConWindows()
    {
        // 5+6+7+8+9+10+12 GiB: Windows crea 15 GiB (7 columnas, footprint 24,75 GiB).
        var plan = Plan(ResiliencyKind.Parity, 3, 5, 6, 7, 8, 9, 10, 12);
        Assert.Equal(15 * GiB, plan.SizeBytes);
        Assert.Equal(7, plan.Columns);
        Assert.Equal(24 * GiB + 3 * GiB / 4, plan.FootprintBytes);
    }

    // Medido: con 4 o 5 columnas Windows reserva 0,25 GiB por disco (con 2 o 3 discos, 0,5).
    [Theory]
    [InlineData(new long[] { 6, 8, 10, 12 }, 16, 17.0)]
    [InlineData(new long[] { 5, 7, 9, 12 }, 12, 13.0)]
    [InlineData(new long[] { 5, 6, 7, 8, 12 }, 15, 16.25)]
    [InlineData(new long[] { 6, 8, 9, 10, 12 }, 20, 21.25)]
    public void SimpleConCuatroOCincoDiscosCoincideConWindows(long[] discos, long esperadoGiB, double footprintGiB)
    {
        var plan = Plan(ResiliencyKind.Simple, 0, discos);
        Assert.Equal(esperadoGiB * GiB, plan.SizeBytes);
        Assert.Equal((long)(footprintGiB * GiB), plan.FootprintBytes);
    }


    // Medido en Server 2019 (17763) y Server 2022 (20348): el plan nunca debe pasar de lo que crea Windows (el menor de los dos).
    // Windows crea (2019/2022): 6+8+12 = 6/6, 6+8+10+12 = 16/18, 5+7+9+12 = 14/14, 7+9+10+12 = 18/20, 5+6+7+8 = 12/10,
    // 5+7+8+10+12 = 20/22, 6+7+9+10+12 = 22/22, 5+6+7+8+9 = 16/16, 5..10 = 22/22, 5..10+12 = 28/28.
    [Theory]
    [InlineData(new long[] { 6, 8, 12 }, 6, 6)]
    [InlineData(new long[] { 6, 8, 10, 12 }, 16, 16)]
    [InlineData(new long[] { 5, 7, 9, 12 }, 14, 12)]
    [InlineData(new long[] { 7, 9, 10, 12 }, 18, 18)]
    [InlineData(new long[] { 5, 6, 7, 8 }, 10, 10)]
    [InlineData(new long[] { 5, 7, 8, 10, 12 }, 20, 18)]
    [InlineData(new long[] { 6, 7, 9, 10, 12 }, 22, 20)]
    [InlineData(new long[] { 5, 6, 7, 8, 9 }, 16, 14)]
    [InlineData(new long[] { 5, 6, 7, 8, 9, 10 }, 22, 20)]
    [InlineData(new long[] { 5, 6, 7, 8, 9, 10, 12 }, 28, 26)]
    public void ParidadEnBuildsViejosNuncaPasaDeLoQueCreaWindows(long[] discos, long creaWindowsGiB, long planGiB)
    {
        var plan = L.Plan(new SpaceSpec("E", ResiliencyKind.Parity), discos.Select((g, i) => Disk(i + 1, g)).ToList());
        Assert.Equal(planGiB * GiB, plan.SizeBytes);
        Assert.True(plan.SizeBytes <= creaWindowsGiB * GiB);
    }

    [Fact]
    public void SinCompilacionConocidaSeUsaLaReglaConservadora()
    {
        var discos = new[] { 6L, 8, 10, 12 }.Select((g, i) => Disk(i + 1, g)).ToList();
        var spec = new SpaceSpec("E", ResiliencyKind.Parity);
        Assert.Equal(16 * GiB, new SpacePlanner(DiskTexts.Keys).Plan(spec, discos).SizeBytes);   // sin dato: como Server 2019/2022
        Assert.Equal(16 * GiB, new SpacePlanner(DiskTexts.Keys, 22631).Plan(spec, discos).SizeBytes);   // Windows 11 23H2: no medido, conservador
        Assert.Equal(18 * GiB, P.Plan(spec, discos).SizeBytes);
    }

    [Fact]
    public void EnBuildsViejosElFootprintDelEspejoYDeLaParidadEsMayor()
    {
        // 2019: espejo 8+12 = 5 GiB ocupa 14 GiB (2 x 5 + 4); 6+8+10+12 en paridad = 16 GiB ocupa 28 (1,5 x 16 + 4).
        Assert.Equal(14 * GiB, L.Plan(new SpaceSpec("E", ResiliencyKind.Mirror), new[] { Disk(1, 8), Disk(2, 12) }).FootprintBytes);
        var par = L.Plan(new SpaceSpec("E", ResiliencyKind.Parity), new[] { 6L, 8, 10, 12 }.Select((g, i) => Disk(i + 1, g)).ToList());
        Assert.Equal(28 * GiB, par.FootprintBytes);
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
