using DiskSavior.Core.Contracts;

namespace DiskSavior.App.Consola.Comandos;

internal static class Salud
{
    public static int Ejecutar(Servicios s, ComandoSalud c, CancellationToken ct)
    {
        var h = Operaciones.ChequearSalud(s, new[] { c.Disco })[0];
        Console.WriteLine(Operaciones.TextoSalud(h));
        return h.Status == HealthStatus.Ok ? 0 : 1;
    }
}
