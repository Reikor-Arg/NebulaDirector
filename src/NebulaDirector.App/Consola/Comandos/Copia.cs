// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Consola.Comandos;

internal static class Copia
{
    public static int Ejecutar(Servicios s, ComandoCopia c, CancellationToken ct)
    {
        var (seguir, salud) = AyudasConsola.ChequeoPrevio(s, Operaciones.DiscosDeRutas(s, c.Origen, c.Destino));
        if (!seguir) { Console.WriteLine(Textos.T("fin.cancelado")); return 2; }

        var progreso = new ProgresoConsola();
        var opciones = new CopyOptions(c.Origen, c.Destino, c.Conflictos, c.UsarInstantanea);
        var informe = s.Copia.RunAsync(opciones, new ResolverConsola(progreso), progreso, ct).GetAwaiter().GetResult();
        progreso.Terminar();
        return AyudasConsola.Cerrar(s, informe, salud);
    }
}
