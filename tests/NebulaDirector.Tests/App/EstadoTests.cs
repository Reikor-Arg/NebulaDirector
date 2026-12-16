// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Estado;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.Tests.App;

public class EstadoTests
{
    private static IReadOnlyList<DiskView> Discos() => new DiscosDeEjemplo().Read();

    private static Seleccion Elegir(IReadOnlyList<DiskView> d, int disco, int? particion = null, long? libre = null)
    {
        var e = new EstadoDiscos();
        e.Cargar(d);
        e.Seleccionar(new ElementoRef(disco, particion, libre));
        return e.Seleccion;
    }

    private static Accion A(Seleccion s, AccionId id) => AccionesDisponibles.Para(s).Single(a => a.Id == id);

    [Fact]
    public void SinSeleccionSoloHayAsistentesDeCopiaYClon()
    {
        var acciones = AccionesDisponibles.Para(Seleccion.Ninguna);
        Assert.True(A(Seleccion.Ninguna, AccionId.AsistenteCopia).Habilitada);
        Assert.True(A(Seleccion.Ninguna, AccionId.AsistenteClon).Habilitada);
        Assert.All(acciones.Where(a => a.Grupo != GrupoAccion.Asistentes && a.Id != AccionId.AsistenteZfs), a => Assert.Equal(Motivo.SinSeleccion, a.NoDisponible));
    }

    [Fact]
    public void ElDiscoDeSistemaNoSePuedeBorrarNiConvertir()
    {
        var s = Elegir(Discos(), 0);
        Assert.Equal(Motivo.Sistema, A(s, AccionId.DiscoLimpiar).NoDisponible);
        Assert.Equal(Motivo.Sistema, A(s, AccionId.AsistenteZfs).NoDisponible);
        Assert.True(A(s, AccionId.DiscoSalud).Habilitada);
        Assert.True(A(s, AccionId.DiscoSuperficie).Habilitada);
    }

    [Fact]
    public void ElDiscoDeSistemaMbrSePuedeConvertirAGptConMbr2gpt()
    {
        // MBR -> GPT del disco de sistema (el planificador lo hace con mbr2gpt); el de sistema ya en GPT no tiene conversion posible.
        Assert.True(A(Elegir(Discos(), 0), AccionId.DiscoConvertirEstilo).Habilitada);
        var gpt = Discos()[0];
        gpt = gpt with { Disk = gpt.Disk with { Style = PartitionStyleKind.Gpt } };
        var e = new EstadoDiscos(); e.Cargar(new[] { gpt }); e.Seleccionar(new ElementoRef(0, null, null));
        Assert.Equal(Motivo.Sistema, A(e.Seleccion, AccionId.DiscoConvertirEstilo).NoDisponible);
    }

    [Fact]
    public void SoloUnDiscoSinInicializarSeInicializa()
    {
        Assert.True(A(Elegir(Discos(), 4), AccionId.DiscoInicializar).Habilitada);
        Assert.Equal(Motivo.YaInicializado, A(Elegir(Discos(), 1), AccionId.DiscoInicializar).NoDisponible);
        Assert.Equal(Motivo.NoAplica, A(Elegir(Discos(), 4), AccionId.DiscoConvertirEstilo).NoDisponible);
        Assert.True(A(Elegir(Discos(), 1), AccionId.DiscoConvertirEstilo).Habilitada);
    }

    [Fact]
    public void LosDiscosConZfsOPoolNoSeTocan()
    {
        var s = Elegir(Discos(), 2);
        Assert.Equal(Motivo.Zfs, A(s, AccionId.DiscoLimpiar).NoDisponible);
        Assert.Equal(Motivo.Zfs, A(Elegir(Discos(), 2, 1), AccionId.ParticionBorrar).NoDisponible);
    }

    [Fact]
    public void LasParticionesDeSistemaNoSeBorranNiFormatean()
    {
        foreach (var n in new[] { 1, 2 })
        {
            var s = Elegir(Discos(), 0, n);
            Assert.Equal(Motivo.Sistema, A(s, AccionId.ParticionBorrar).NoDisponible);
            Assert.Equal(Motivo.Sistema, A(s, AccionId.ParticionFormatear).NoDisponible);
        }
        var datos = Elegir(Discos(), 0, 3);
        Assert.True(A(datos, AccionId.ParticionBorrar).Habilitada);
        Assert.True(A(datos, AccionId.ParticionFormatear).Habilitada);
        Assert.True(A(datos, AccionId.ParticionRedimensionar).Habilitada);
        Assert.True(A(datos, AccionId.ParticionVerificar).Habilitada);
        Assert.Equal(Motivo.Sistema, A(datos, AccionId.ParticionActiva).NoDisponible);                     // disco de arranque MBR: otra activa = la PC no arranca
        Assert.Equal(Motivo.NoAplica, A(Elegir(Discos(), 0, 1), AccionId.ParticionActiva).NoDisponible);   // ya es la activa
        Assert.Equal(Motivo.Sistema, A(Elegir(Discos(), 0, 2), AccionId.ParticionActiva).NoDisponible);    // C: es del sistema
    }

    [Fact]
    public void BitLockerImpideCambiarLaParticion()
    {
        var s = Elegir(Discos(), 1, 3);
        Assert.Equal(Motivo.BitLocker, A(s, AccionId.ParticionBorrar).NoDisponible);
        Assert.Equal(Motivo.BitLocker, A(s, AccionId.ParticionRedimensionar).NoDisponible);
    }

    [Fact]
    public void CrearParticionPideEspacioSinAsignar()
    {
        var d = Discos();
        var libre = d.Single(x => x.Disk.Number == 0).Unallocated[0];
        Assert.Equal(Motivo.Sistema, A(Elegir(d, 0, null, libre.Offset), AccionId.ParticionCrear).NoDisponible);   // disco de arranque: no se toca
        Assert.True(A(Elegir(d, 1, null, d.Single(x => x.Disk.Number == 1).Unallocated[0].Offset), AccionId.ParticionCrear).Habilitada);
        Assert.Equal(Motivo.SinLibre, A(Elegir(d, 3), AccionId.ParticionCrear).NoDisponible);
    }

    [Fact]
    public void ActivarSoloEnMbr()
    {
        Assert.Equal(Motivo.SoloMbr, A(Elegir(Discos(), 1, 4), AccionId.ParticionActiva).NoDisponible);
    }

    [Fact]
    public void CambiarLetraYEtiquetaPideVolumen()
    {
        Assert.Equal(Motivo.NoAplica, A(Elegir(Discos(), 1, 2), AccionId.ParticionLetra).NoDisponible);   // MSR
        Assert.True(A(Elegir(Discos(), 1, 4), AccionId.ParticionLetra).Habilitada);
        Assert.True(A(Elegir(Discos(), 1, 4), AccionId.ParticionEtiqueta).Habilitada);
    }

    [Fact]
    public void LaSeleccionSobrevivePeroSiDesapareceElDiscoSeLimpia()
    {
        var e = new EstadoDiscos();
        int cambios = 0;
        e.Cambio += (_, _) => cambios++;
        e.Cargar(Discos());
        e.Seleccionar(new ElementoRef(1, 3));
        Assert.Equal(3, e.Seleccion.Particion!.Info.Number);
        e.Seleccionar(new ElementoRef(1, 3));            // igual: no avisa
        Assert.Equal(2, cambios);
        e.Cargar(Discos());
        Assert.NotNull(e.Seleccion.Particion);
        e.Cargar(Discos().Where(d => d.Disk.Number != 1).ToList());
        Assert.Null(e.Elegido);
        Assert.Null(e.Seleccion.Disco);
    }

    [Fact]
    public void SiDesapareceLaParticionQuedaElDisco()
    {
        var e = new EstadoDiscos();
        e.Cargar(Discos());
        e.Seleccionar(new ElementoRef(1, 5));
        var sin = Discos().Select(d => d.Disk.Number == 1 ? d with { Partitions = d.Partitions.Where(p => p.Info.Number != 5).ToList() } : d).ToList();
        e.Cargar(sin);
        Assert.Equal(new ElementoRef(1), e.Elegido);
        Assert.Equal(1, e.Seleccion.Disco!.Disk.Number);
    }

    [Fact]
    public void LaTablaAgrupaPorDiscoYMantieneElOrdenDePosicion()
    {
        var filas = Filas.Construir(Discos());
        Assert.Equal(TipoFila.Disco, filas[0].Tipo);
        Assert.Equal(5, filas.Count(f => f.Tipo == TipoFila.Disco));
        foreach (var g in filas.GroupBy(f => f.Disco.Disk.Number))
        {
            Assert.Equal(TipoFila.Disco, g.First().Tipo);
            var offsets = g.Skip(1).Select(f => f.Particion?.Info.Offset ?? f.Libre!.Offset).ToList();
            Assert.Equal(offsets.OrderBy(x => x), offsets);
        }
        Assert.Contains(filas, f => f.Tipo == TipoFila.SinAsignar);
    }

    [Fact]
    public void ElRepartoRespetaElMinimoYElTotal()
    {
        var a = Reparto.Anchos(new long[] { 1000, 10, 10, 1000 }, 800, 100);
        Assert.All(a, x => Assert.True(x >= 99.999));
        Assert.Equal(800, a.Sum(), 3);
        Assert.True(a[0] > a[1]);

        var parejo = Reparto.Anchos(new long[] { 1, 1, 1, 1, 1 }, 300, 100);   // no entra el mínimo: parejo
        Assert.All(parejo, x => Assert.Equal(60, x, 3));
        Assert.Empty(Reparto.Anchos(Array.Empty<long>(), 100, 10));
    }
}
