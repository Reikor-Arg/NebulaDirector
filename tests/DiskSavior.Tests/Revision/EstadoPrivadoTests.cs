using DiskSavior.Core.Snapshots;
using DiskSavior.Core.Zfs;

namespace DiskSavior.Tests.Revision;

public class EstadoPrivadoTests
{
    [Fact]
    public void ElEstadoPorDefectoNoTiraAunqueNoHayaCarpetaSegura()
    {
        // Sin permisos de administrador la carpeta privada no se puede crear: leer devuelve vacío y anotar no rompe.
        var pools = new ZfsKnownPools();
        _ = pools.Read();
        var n = "zz-prueba-" + Guid.NewGuid().ToString("N")[..6];
        pools.Remember(n);
        pools.Forget(n);
        var reg = new ShadowRegistry(null);
        _ = reg.Orphans();
    }
}
