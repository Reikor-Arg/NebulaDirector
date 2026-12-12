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

public class MapPathVssTests
{
    private const string Shadow = @"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy9";

    private static DiskSavior.Core.Contracts.ISnapshot Crear(string volumen)
    {
        var t = typeof(VssSnapshotProvider).GetNestedType("VssSnapshot", System.Reflection.BindingFlags.NonPublic)!;
        var reg = new ShadowRegistry(Path.Combine(Path.GetTempPath(), "ds-map-" + Guid.NewGuid().ToString("N")));
        var snap = (DiskSavior.Core.Contracts.ISnapshot)Activator.CreateInstance(t, volumen, Shadow, "id-que-no-existe", reg)!;
        GC.SuppressFinalize(snap);
        return snap;
    }

    [Fact]
    public void ElVolumenPorGuidMapeaConElPrefijoIncluido()
    {
        const string v = @"\\?\Volume{cbee0e17-cf67-4d05-9924-afdeadcb7b7e}\";
        var s = Crear(v);
        Assert.Equal(Shadow + @"\", s.MapPath(v));
        Assert.Equal(Shadow + @"\a\b.txt", s.MapPath(v + @"a\b.txt"));
        Assert.Throws<ArgumentException>(() => s.MapPath(@"\\?\Volume{00000000-0000-0000-0000-000000000000}\a"));
    }

    [Fact]
    public void ElVolumenConLetraSigueMapeandoConOSinPrefijo()
    {
        var s = Crear(@"D:\");
        Assert.Equal(Shadow + @"\x", s.MapPath(@"D:\x"));
        Assert.Equal(Shadow + @"\x", s.MapPath(@"\\?\D:\x"));
    }
}
