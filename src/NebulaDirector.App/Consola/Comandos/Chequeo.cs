// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Surface;

namespace NebulaDirector.App.Consola
{
    public sealed record ComandoChequeo(char Letra, VolumeCheckMode Modo) : ComandoConsola;
}

namespace NebulaDirector.App.Consola.Comandos
{
    internal static class Chequeo
    {
        public static int Ejecutar(Servicios s, ComandoChequeo c, CancellationToken ct)
        {
            if (!char.IsAsciiLetter(c.Letra)) { Console.Error.WriteLine(Textos.T("superficie.chk.noletra", c.Letra)); return 2; }
            var letra = char.ToUpperInvariant(c.Letra).ToString();
            PartitionRef? part = null;
            foreach (var d in s.Discos.GetDisks())
                foreach (var p in d.Partitions.Where(p => string.Equals(p.DriveLetter?.TrimEnd(':'), letra, StringComparison.OrdinalIgnoreCase)))
                    part = new PartitionRef(d, p.Number, p.Offset, p.GptId);
            if (part is null) { Console.Error.WriteLine(Textos.T("superficie.chk.novolumen", letra)); return 2; }

            var chk = new VolumeCheck();
            Console.WriteLine(Textos.T("superficie.chk.empezando", letra + ":", c.Modo));
            if (chk.WaitsForRestart(part, c.Modo)) Console.WriteLine(Textos.T("superficie.chk.sistema", letra + ":"));
            var inicio = DateTime.UtcNow;
            var r = chk.RunAsync(part, c.Modo, new ProgresoConsola(), ct).GetAwaiter().GetResult();
            Console.WriteLine(r.Output);

            var res = ChkdskOutput.Parse(r.Output, r.ExitCode);
            Console.WriteLine(Textos.T("superficie.chk." + res.Outcome, r.ExitCode));
            if (res.NoRecordsNote) Console.WriteLine(Textos.T("superficie.chk.nota.spotfix"));
            if (res.BadSectorKb > 0) Console.WriteLine(Textos.T("superficie.chk.sectores", res.BadSectorKb));
            var informe = SurfaceReports.FromCheck(letra + ":", c.Modo, r, inicio, DateTime.UtcNow);
            try { Console.WriteLine(Textos.T("superficie.informe", s.Informes.WriteHtml(informe, Operaciones.DirInformes))); }
            catch (Exception e) { Console.Error.WriteLine(Textos.T("superficie.informe.error", e.Message)); }
            return res.Outcome is ChkdskOutcome.Clean or ChkdskOutcome.Repaired or ChkdskOutcome.ScheduledOnRestart ? 0 : 1;
        }
    }
}
