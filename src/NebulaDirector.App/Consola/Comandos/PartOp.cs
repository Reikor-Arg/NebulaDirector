// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;

namespace NebulaDirector.App.Consola.Comandos;

/// <summary>Todos los subcomandos de part que cambian algo: arma la operación, muestra el plan, exige la confirmación si borra y aplica.</summary>
internal static class PartOp
{
    public static int Ejecutar(Servicios s, ComandoPartOp c, CancellationToken ct)
    {
        DiskText t = (k, a) => Textos.T(k, a);
        return Ejecutar(new LayoutReader(), DiskOpsService.CreateDefault(t), c, Console.Out, Console.Error, ct);
    }

    /// <summary>Separado para probarlo con fakes. Código de salida: 0 = OK, 2 = rechazado o abortado.</summary>
    internal static int Ejecutar(IDiskLayout layout, IDiskOps ops, ComandoPartOp c, TextWriter o, TextWriter e, CancellationToken ct)
    {
        try
        {
            var discos = layout.Read();
            var dv = discos.FirstOrDefault(d => d.Disk.Number == c.Disco);
            if (dv is null) { e.WriteLine(Textos.T("discos.cli.noexiste.disco", c.Disco)); return 2; }
            var req = Armar(dv, c, e);
            if (req is null) return 2;

            var plan = ops.Plan(req);
            o.WriteLine(Textos.T("discos.cli.plan", plan.Summary));
            foreach (var p in plan.Steps) o.WriteLine(Textos.T("discos.cli.plan.paso", p));
            foreach (var w in plan.Warnings) o.WriteLine(Textos.T("discos.cli.plan.aviso", w));

            if (plan.Destructive)
            {
                if (c.Confirmar is not ("BORRAR" or "ERASE") || string.IsNullOrWhiteSpace(c.Serie)) { e.WriteLine(Textos.T("discos.cli.confirm")); return 2; }
                if (!SerieDestino.Coincide(dv.Disk, c.Serie))
                {
                    var d = dv.Disk;
                    e.WriteLine(Textos.T("cli.err.serie", d.Number, d.Model, Formato.Bytes(d.SizeBytes), SerieDestino.Esperada(d) ?? "-",
                        Textos.T(SerieDestino.UsaUniqueId(d) ? "cli.err.serie.uid" : "cli.err.serie.serial"), c.Serie));
                    return 2;
                }
            }

            var progreso = new ProgresoConsola(sinErrores: true);
            var informe = ops.ApplyAsync(plan, progreso, ct).GetAwaiter().GetResult();
            progreso.Terminar();
            o.WriteLine(Operaciones.Resumen(informe));
            // Abortada: el motivo ya va en el resumen ("Operación abortada: ...") y en la falla; no se repite.
            if (!informe.Aborted)
            {
                foreach (var l in Operaciones.Fallas(informe)) e.WriteLine("  " + l);
                o.WriteLine(Textos.T("discos.cli.hecho"));
            }
            return informe.Aborted ? 2 : Operaciones.CodigoSalida(informe);
        }
        catch (InvalidOperationException ex) { e.WriteLine(ex.Message); return 2; }
    }

    private static PartitionRef? Ref(DiskView dv, ComandoPartOp c, TextWriter e)
    {
        var p = dv.Partitions.FirstOrDefault(x => x.Info.Number == c.Particion);
        if (p is null) { e.WriteLine(Textos.T("discos.cli.noexiste.part", c.Disco, c.Particion)); return null; }
        return new PartitionRef(dv.Disk, p.Info.Number, p.Info.Offset, p.Info.GptId);
    }

    internal static DiskOpRequest? Armar(DiskView dv, ComandoPartOp c, TextWriter e)
    {
        switch (c.Sub)
        {
            case "create":
            {
                // Sin --offset: el primer espacio sin asignar donde entra el tamaño (o el más grande si no se dio tamaño).
                long offset, largo;
                if (c.Offset is { } off)
                {
                    var hueco = dv.Unallocated.FirstOrDefault(u => off >= u.Offset && off < u.Offset + u.Length);
                    if (hueco is null) { e.WriteLine(Textos.T("discos.cli.sinhueco", c.Disco)); return null; }
                    offset = off; largo = c.Largo ?? hueco.Offset + hueco.Length - off;
                }
                else
                {
                    var hueco = c.Largo is { } want ? dv.Unallocated.FirstOrDefault(u => u.Length >= want)
                                                    : dv.Unallocated.OrderByDescending(u => u.Length).FirstOrDefault();
                    if (hueco is null) { e.WriteLine(Textos.T("discos.cli.sinhueco", c.Disco)); return null; }
                    offset = hueco.Offset; largo = c.Largo ?? hueco.Length;
                }
                return new CreatePartition(dv.Disk, offset, largo, c.Fs, c.Etiqueta, c.Letra);
            }
            case "init": return new InitializeDisk(dv.Disk, c.Estilo!.Value);
            case "clean": return new CleanDisk(dv.Disk);
            case "convert": return new ConvertStyle(dv.Disk, c.Estilo!.Value);
        }

        var r = Ref(dv, c, e);
        if (r is null) return null;
        return c.Sub switch
        {
            "delete" => new DeletePartition(r),
            "format" => new FormatPartition(r, c.Fs!.Value, c.Etiqueta, !c.Completo, c.DevDrive, c.Integridad),
            "letter" => new ChangeLetter(r, c.QuitarLetra ? null : c.Letra),
            "label" => new ChangeLabel(r, c.Etiqueta ?? ""),
            "resize" => new ResizePartition(r, c.Largo!.Value),
            "active" => new SetActive(r),
            _ => null,
        };
    }
}
