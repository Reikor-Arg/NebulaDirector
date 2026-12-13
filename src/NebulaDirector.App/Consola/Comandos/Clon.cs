// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Consola.Comandos;

internal static class Clon
{
    public static int Ejecutar(Servicios s, ComandoClon c, CancellationToken ct)
    {
        var plan = s.Clon.Plan(new CloneOptions(c.DiscoOrigen, c.DiscoDestino, c.Convertir));
        Console.WriteLine(Operaciones.TextoPlan(plan));
        if (!SerieDestino.Coincide(plan.Destination, c.ConfirmarSerie))
        {
            var d = plan.Destination;
            Console.Error.WriteLine(Textos.T("cli.err.serie", d.Number, d.Model, Formato.Bytes(d.SizeBytes),
                SerieDestino.Esperada(d) ?? "-", Textos.T(SerieDestino.UsaUniqueId(d) ? "cli.err.serie.uid" : "cli.err.serie.serial"), c.ConfirmarSerie));
            return 2;
        }
        var (seguir, salud) = AyudasConsola.ChequeoPrevio(s, new[] { c.DiscoOrigen, c.DiscoDestino });
        if (!seguir) { Console.WriteLine(Textos.T("fin.cancelado")); return 2; }

        var progreso = new ProgresoConsola();
        var informe = s.Clon.RunAsync(plan, progreso, ct).GetAwaiter().GetResult();
        progreso.Terminar();
        return AyudasConsola.Cerrar(s, informe, salud);
    }
}
