// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Surface;

namespace NebulaDirector.App.Consola
{
    public sealed record ComandoSuperficie(int Disco) : ComandoConsola;
}

namespace NebulaDirector.App.Consola.Comandos
{
    internal static class Superficie
    {
        private const int MaxSectoresEnPantalla = 20;

        public static int Ejecutar(Servicios s, ComandoSuperficie c, CancellationToken ct)
        {
            var disco = s.Discos.GetDisks().FirstOrDefault(d => d.Number == c.Disco);
            if (disco is null) { Console.Error.WriteLine(Textos.T("superficie.disco.noexiste", c.Disco)); return 2; }

            Console.WriteLine(Textos.T("superficie.empezando", disco.Number, disco.Model));
            var progreso = new ProgresoConsola();
            var inicio = DateTime.UtcNow;
            var (r, d) = new SurfaceTest().RunDetailedAsync(disco, progreso, ct).GetAwaiter().GetResult();
            progreso.Terminar();

            int total = r.Map.Blocks.Count;
            int leidos = r.Map.Blocks.Count(b => b != SurfaceBlockState.Pending);
            if (!r.Completed) Console.WriteLine(Textos.T("superficie.cancelada", Formato.Numero(leidos), Formato.Numero(total)));
            Console.WriteLine(Textos.T("superficie.resumen", Formato.Numero(total), Formato.Numero(leidos - r.BadBlocks - r.SlowBlocks), Formato.Numero(r.SlowBlocks), Formato.Numero(r.BadBlocks),
                Formato.Decimal1(d.AverageMs), Formato.Numero((long)d.MaxMs)));
            foreach (var o in d.BadSectorOffsets.Take(MaxSectoresEnPantalla)) Console.WriteLine(Textos.T("superficie.sector.malo", o));
            if (d.BadSectorOffsets.Count > MaxSectoresEnPantalla) Console.WriteLine(Textos.T("superficie.sectores.mas", d.BadSectorOffsets.Count - MaxSectoresEnPantalla));

            var informe = SurfaceReports.FromSurface(disco, r, d, inicio);
            try { Console.WriteLine(Textos.T("superficie.informe", s.Informes.WriteHtml(informe, Operaciones.DirInformes))); }
            catch (Exception e) { Console.Error.WriteLine(Textos.T("superficie.informe.error", e.Message)); }
            return !r.Completed ? 2 : r.BadBlocks > 0 ? 1 : 0;
        }
    }
}
