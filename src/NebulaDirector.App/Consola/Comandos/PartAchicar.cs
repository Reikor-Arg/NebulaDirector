// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;

namespace NebulaDirector.App.Consola.Comandos;

/// <summary>part shrink-info (<see cref="Info"/>) y part shrink-system: achicar la partición de Windows en caliente y, si se pide, crear otra con el espacio liberado.</summary>
public sealed record ComandoPartAchicar(bool Info, long? A = null, VolumeFileSystem? CrearFs = null, string? Etiqueta = null, char? Letra = null,
                                        string? Confirmar = null, string? Serie = null) : ComandoConsola;

internal static class PartAchicar
{
    public static int Ejecutar(Servicios s, ComandoPartAchicar c, CancellationToken ct)
    {
        if (s.Achicar is null) { Console.Error.WriteLine(Textos.T("ui.op.sinservicio")); return 2; }
        return Ejecutar(s.Achicar, c, Console.Out, Console.Error, ct);
    }

    /// <summary>Separado para probarlo con fakes. Código de salida: 0 = OK, 2 = rechazado o abortado.</summary>
    internal static int Ejecutar(ShrinkSystemService svc, ComandoPartAchicar c, TextWriter o, TextWriter e, CancellationToken ct)
    {
        try
        {
            var sys = svc.FindSystemPartition();
            if (sys is null) { e.WriteLine(Textos.T("achicar.err.sinsistema")); return 2; }
            if (c.Info) return Info(svc.Info(sys), o);

            var req = new ShrinkSystemRequest(sys, c.A!.Value, c.CrearFs is { } fs ? new NewPartitionSpec(fs, c.Etiqueta, c.Letra) : null);
            var plan = svc.Plan(req);
            o.WriteLine(Textos.T("discos.cli.plan", plan.Summary));
            foreach (var p in plan.Steps) o.WriteLine(Textos.T("discos.cli.plan.paso", p));
            foreach (var w in plan.Warnings) o.WriteLine(Textos.T("discos.cli.plan.aviso", w));

            if (plan.Destructive)
            {
                if (c.Confirmar is not ("BORRAR" or "ERASE") || string.IsNullOrWhiteSpace(c.Serie)) { e.WriteLine(Textos.T("discos.cli.confirm")); return 2; }
                var d = sys.Disk;
                if (!SerieDestino.Coincide(d, c.Serie))
                {
                    e.WriteLine(Textos.T("cli.err.serie", d.Number, d.Model, Formato.Bytes(d.SizeBytes), SerieDestino.Esperada(d) ?? "-",
                        Textos.T(SerieDestino.UsaUniqueId(d) ? "cli.err.serie.uid" : "cli.err.serie.serial"), c.Serie));
                    return 2;
                }
            }

            var progreso = new ProgresoConsola();
            var informe = svc.ApplyAsync(plan, progreso, ct).GetAwaiter().GetResult();
            progreso.Terminar();
            o.WriteLine(Operaciones.Resumen(informe));
            foreach (var l in Operaciones.Fallas(informe)) e.WriteLine("  " + l);
            if (!informe.Aborted) o.WriteLine(Textos.T("discos.cli.hecho"));
            else e.WriteLine(informe.AbortReason);
            if (svc.Pending().Count > 0) o.WriteLine(Textos.T("achicar.cli.pendientes"));
            return informe.Aborted ? 2 : Operaciones.CodigoSalida(informe);
        }
        catch (InvalidOperationException ex) { e.WriteLine(ex.Message); return 2; }
    }

    internal static int Info(ShrinkInfo i, TextWriter o)
    {
        o.WriteLine(Textos.T("achicar.cli.particion", i.Letter is { } l ? l + ":" : "-", i.Partition.Disk.Number, i.Partition.Number));
        o.WriteLine(Textos.T("achicar.cli.actual", Formato.Bytes(i.Current)));
        o.WriteLine(Textos.T("achicar.cli.usado", i.Used is { } u ? Formato.Bytes(u) : "-"));
        o.WriteLine(Textos.T("achicar.cli.minimo", Formato.Bytes(i.Min)));
        o.WriteLine(Textos.T("achicar.cli.maximo", Formato.Bytes(i.Max)));
        if (i.MinMuchAboveUsed) o.WriteLine(Textos.T("achicar.cli.muyarriba", Formato.Bytes(i.Min - (i.Used ?? 0))));
        foreach (var lim in i.Limiters)
            o.WriteLine(Textos.T("achicar.cli.limita." + lim.Kind.ToString().ToLowerInvariant(), lim.Bytes is { } b ? Formato.Bytes(b) : "-"));
        if (i.Limiters.Count == 0) o.WriteLine(Textos.T("achicar.cli.sinlimites"));
        return 0;
    }
}
