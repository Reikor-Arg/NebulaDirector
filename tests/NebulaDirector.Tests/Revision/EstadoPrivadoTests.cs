// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Snapshots;
using NebulaDirector.Core.Zfs;

namespace NebulaDirector.Tests.Revision;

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

public class ChkdskContestadoTests
{
    [Fact]
    public void UnaPreguntaContestadaYSeguidaDeLasEtapasNoEsCouldNotRun()
    {
        // Salida real de la VM (Windows 11 Pro, en-US): /f /r sobre un volumen en uso, contestada con Y; sale con 0.
        var salida = "The type of the file system is NTFS.\r\n\r\nChkdsk cannot run because the volume is in use by another\r\nprocess.  Chkdsk may run if this volume is dismounted first.\r\n" +
                     "ALL OPENED HANDLES TO THIS VOLUME WOULD THEN BE INVALID.\r\nWould you like to force a dismount on this volume? (Y/N) Y\r\nVolume dismounted.  All opened handles to this volume are now invalid.\r\n" +
                     "Stage 1: Examining basic file system structure ...\r\nWindows has scanned the file system and found no problems.\r\nNo further action is required.\r\n";
        Assert.False(NebulaDirector.Core.Surface.ChkdskOutput.UnansweredQuestion(salida));
        Assert.Equal(NebulaDirector.Core.Surface.ChkdskOutcome.Clean, NebulaDirector.Core.Surface.ChkdskOutput.Parse(salida, 0).Outcome);
    }

    [Fact]
    public void UnaPreguntaSinContestarOConSuNotaSigueSiendoCouldNotRun()
    {
        var pregunta = "Chkdsk cannot run because the volume is in use by another\r\nprocess.  Would you like to schedule this volume to be\r\nchecked the next time the system restarts? (Y/N) ";
        Assert.True(NebulaDirector.Core.Surface.ChkdskOutput.UnansweredQuestion(pregunta));
        Assert.True(NebulaDirector.Core.Surface.ChkdskOutput.UnansweredQuestion(pregunta + "\r\n" + NebulaDirector.Core.Surface.ChkdskOutput.NoLockNote));
        Assert.Equal(NebulaDirector.Core.Surface.ChkdskOutcome.CouldNotRun, NebulaDirector.Core.Surface.ChkdskOutput.Parse(pregunta + "\r\n" + NebulaDirector.Core.Surface.ChkdskOutput.NoLockNote, 0).Outcome);
    }
}

public class MapPathVssTests
{
    private const string Shadow = @"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy9";

    private static NebulaDirector.Core.Contracts.ISnapshot Crear(string volumen)
    {
        var t = typeof(VssSnapshotProvider).GetNestedType("VssSnapshot", System.Reflection.BindingFlags.NonPublic)!;
        var reg = new ShadowRegistry(Path.Combine(Path.GetTempPath(), "nd-map-" + Guid.NewGuid().ToString("N")));
        var snap = (NebulaDirector.Core.Contracts.ISnapshot)Activator.CreateInstance(t, volumen, Shadow, "id-que-no-existe", reg)!;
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
