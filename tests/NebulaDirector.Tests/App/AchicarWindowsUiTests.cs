// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Estado;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.Tests.App;

/// <summary>Qué acciones se ofrecen sobre la partición de Windows: cambiar tamaño sí, borrar y formatear no.</summary>
public class AchicarWindowsUiTests
{
    private static Seleccion Elegir(int disco, int? particion)
    {
        var e = new EstadoDiscos();
        e.Cargar(new DiscosDeEjemplo().Read());
        e.Seleccionar(new ElementoRef(disco, particion, null));
        return e.Seleccion;
    }

    private static Accion A(Seleccion s, AccionId id) => AccionesDisponibles.Para(s).Single(a => a.Id == id);

    [Fact]
    public void CambiarTamanoYAchicarWindowsSeOfrecenEnLaParticionDeWindows()
    {
        var c = Elegir(0, 2);   // C: Windows, marca Sistema
        Assert.True(A(c, AccionId.ParticionRedimensionar).Habilitada);
        Assert.True(A(c, AccionId.ParticionAchicarWindows).Habilitada);
        Assert.Equal(Motivo.Sistema, A(c, AccionId.ParticionBorrar).NoDisponible);
        Assert.Equal(Motivo.Sistema, A(c, AccionId.ParticionFormatear).NoDisponible);
    }

    [Fact]
    public void LaReservadaDelSistemaNoSeRedimensionaNiSeAchica()
    {
        var r = Elegir(0, 1);
        Assert.Equal(Motivo.NoAplica, A(r, AccionId.ParticionRedimensionar).NoDisponible);
        Assert.Equal(Motivo.NoAplica, A(r, AccionId.ParticionAchicarWindows).NoDisponible);
    }

    [Fact]
    public void AchicarWindowsSoloEnLaParticionDeWindowsPeroElAsistenteSiempreEsta()
    {
        Assert.Equal(Motivo.NoAplica, A(Elegir(0, 3), AccionId.ParticionAchicarWindows).NoDisponible);   // partición de datos
        Assert.True(A(Elegir(0, 3), AccionId.ParticionRedimensionar).Habilitada);
        Assert.Equal(Motivo.SinParticion, A(Elegir(0, null), AccionId.ParticionAchicarWindows).NoDisponible);
        Assert.True(A(Seleccion.Ninguna, AccionId.AsistenteAchicarWindows).Habilitada);
        Assert.Equal(Motivo.BitLocker, A(Elegir(1, 3), AccionId.ParticionRedimensionar).NoDisponible);
    }
}
