using DiskSavior.Core.Clone;
using DiskSavior.Core.Contracts;
using DiskSavior.Core.Copy;
using DiskSavior.Core.DiskOps;
using DiskSavior.Core.Disks;
using DiskSavior.Core.Health;
using DiskSavior.Core.Reporting;
using DiskSavior.Core.Native;
using DiskSavior.Core.Snapshots;
using DiskSavior.Core.Surface;

namespace DiskSavior.App;

/// <summary>Los servicios que usa la App (interfaces del contrato).</summary>
internal sealed record Servicios(ICopyEngine Copia, ICloneEngine Clon, IHealthChecker Salud, IDiskEnumerator Discos, IReportWriter Informes,
                                 IDiskOps? Ops = null, IHealthInspector? Inspector = null, ISurfaceTest? Superficie = null, IVolumeCheck? Chequeo = null,
                                 Func<PartitionRef, (long Min, long Max)>? TamanoSoportado = null);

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
        return new Servicios(copia, clon, new SmartHealthChecker(), discos, new HtmlReportWriter(),
            DiskOpsService.CreateDefault((k, a) => Textos.T(k, a)), new InspectorConIdioma(), new SurfaceTest(), new VolumeCheck(), api.GetSupportedSize);
    }
}
