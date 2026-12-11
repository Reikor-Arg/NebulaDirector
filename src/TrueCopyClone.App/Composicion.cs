using TrueCopyClone.Core.Clone;
using TrueCopyClone.Core.Contracts;
using TrueCopyClone.Core.Copy;
using TrueCopyClone.Core.Disks;
using TrueCopyClone.Core.Health;
using TrueCopyClone.Core.Reporting;
using TrueCopyClone.Core.Snapshots;

namespace TrueCopyClone.App;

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
