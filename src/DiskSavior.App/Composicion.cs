using DiskSavior.Core.Clone;
using DiskSavior.Core.Contracts;
using DiskSavior.Core.Copy;
using DiskSavior.Core.Disks;
using DiskSavior.Core.Health;
using DiskSavior.Core.Reporting;
using DiskSavior.Core.Snapshots;

namespace DiskSavior.App;

/// <summary>Los servicios que usa la App (interfaces del contrato).</summary>
internal sealed record Servicios(ICopyEngine Copia, ICloneEngine Clon, IHealthChecker Salud, IDiskEnumerator Discos, IReportWriter Informes);

/// <summary>Único lugar donde se crean las instancias concretas.</summary>
internal static class Composicion
{
    public static Servicios Crear()
    {
        var discos = new DiskEnumerator();
        var instantaneas = new VssSnapshotProvider();
        var copia = new CopyEngine(instantaneas);
        var clon = new CloneEngine(discos, instantaneas, copia);
        return new Servicios(copia, clon, new SmartHealthChecker(), discos, new HtmlReportWriter());
    }
}
