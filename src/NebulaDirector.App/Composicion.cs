// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Clone;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Conversion;
using NebulaDirector.Core.Copy;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Disks;
using NebulaDirector.Core.Health;
using NebulaDirector.Core.Reporting;
using NebulaDirector.Core.Native;
using NebulaDirector.Core.Snapshots;
using NebulaDirector.Core.Raid;
using NebulaDirector.Core.Surface;
using NebulaDirector.Core.Zfs;

namespace NebulaDirector.App;

/// <summary>Los servicios que usa la App (interfaces del contrato).</summary>
internal sealed record Servicios(ICopyEngine Copia, ICloneEngine Clon, IHealthChecker Salud, IDiskEnumerator Discos, IReportWriter Informes,
                                 IDiskOps? Ops = null, IHealthInspector? Inspector = null, ISurfaceTest? Superficie = null, IVolumeCheck? Chequeo = null,
                                 Func<PartitionRef, (long Min, long Max)>? TamanoSoportado = null,
                                 IZfs? Zfs = null, IZfsInstaller? ZfsInstalador = null, Func<IReadOnlyList<ZpoolImportable>>? ZfsImportables = null,
                                 IStorageSpaces? Espacios = null, IDynamicDisks? Dinamicos = null, IConversion? Conversion = null,
                                 Func<WindowsEditionKind>? Edicion = null, ShrinkSystemService? Achicar = null,
                                 bool ZfsSoportado = true);

/// <summary>Salud en detalle con los textos en el idioma que tenga la App en cada lectura (la ventana se recrea al cambiar de idioma).</summary>
internal sealed class InspectorConIdioma : IHealthInspector
{
    public HealthDetail Inspect(int diskNumber) => new HealthInspector(Textos.Idioma).Inspect(diskNumber);
}

/// <summary>Único lugar donde se crean las instancias concretas.</summary>
internal static class Composicion
{
    public static Servicios Crear()
    {
        var discos = new DiskEnumerator();
        var instantaneas = new VssSnapshotProvider();
        var copia = new CopyEngine(instantaneas);
        var clon = new CloneEngine(discos, instantaneas, copia);
        var api = new WmiStorageApi(ProcessRunner.Default);
        DiskText t = (k, a) => Textos.T(k, a);
        var zpool = ZpoolCli.CreateDefault(t);
        var ops = DiskOpsService.CreateDefault(t);
        var achicar = new ShrinkSystemService(ops, new LayoutReader(), api.GetSupportedSize, new WindowsSystemTweaks(ProcessRunner.Default),
            new ShrinkStateStore(), t, WindowsEdition.Current(),
            lettersInUse: () => DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet());
        return new Servicios(copia, clon, new SmartHealthChecker(), discos, new HtmlReportWriter(Operaciones.TextoHallazgo),
            ops, new InspectorConIdioma(), new SurfaceTest(), new VolumeCheck(), api.GetSupportedSize,
            zpool, ZfsInstaller.CreateDefault(t), zpool.DiscoverImportable,
            StorageSpaces.CreateDefault(t), DynamicDisks.CreateDefault(t), ConversionEngine.CreateDefault(t), WindowsEdition.Current, achicar, WindowsEdition.ZfsAvailable());
    }
}
