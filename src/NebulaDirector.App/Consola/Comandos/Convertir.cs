// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.RegularExpressions;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Conversion;
using NebulaDirector.Core.DiskOps;

namespace NebulaDirector.App.Consola.Comandos;

/// <summary>convert &lt;disco&gt;:&lt;partición&gt; --to zfs|devdrive: la partición NTFS pasa a ZFS (lz4) o Dev Drive en el mismo disco.</summary>
public sealed record ComandoConvertir(int Disco, int Particion, ConversionTarget Destino, string Confirmar, string Serie) : ComandoConsola;

public static partial class ParserConvertir
{
    [GeneratedRegex(@"^(\d+):(\d+)$")]
    private static partial Regex ParticionRx();

    /// <summary>args = lo que viene después de "convert" (las opciones ya separadas por el parser general).</summary>
    public static ResultadoArgumentos Parsear(IReadOnlyList<string> posicionales, IReadOnlyDictionary<string, string?> opciones)
    {
        if (posicionales.Count < 1) return Error("cli.err.faltan", "convert");
        if (posicionales.Count > 1) return Error("cli.err.sobran", string.Join(' ', posicionales.Skip(1)));
        var m = ParticionRx().Match(posicionales[0]);
        if (!m.Success || !int.TryParse(m.Groups[1].Value, out var d) || !int.TryParse(m.Groups[2].Value, out var p) || p < 1)
            return Error("discos.conv.cli.err.particion", posicionales[0]);

        if (!opciones.TryGetValue("--to", out var to) || string.IsNullOrWhiteSpace(to)) return Error("discos.conv.cli.err.to");
        ConversionTarget destino;
        if (string.Equals(to, "zfs", StringComparison.OrdinalIgnoreCase)) destino = ConversionTarget.Zfs;
        else if (string.Equals(to, "devdrive", StringComparison.OrdinalIgnoreCase)) destino = ConversionTarget.DevDrive;
        else if (string.Equals(to, "refs", StringComparison.OrdinalIgnoreCase)) return Error("discos.conv.err.refs");
        else return Error("cli.err.valor", "--to", to);

        if (!opciones.TryGetValue("--confirm", out var conf) || conf is not ("BORRAR" or "ERASE")) return Error("discos.conv.cli.err.confirm");
        if (!opciones.TryGetValue("--confirm-serial", out var serie) || string.IsNullOrWhiteSpace(serie)) return Error("discos.conv.cli.err.confirm");
        return new(new ComandoConvertir(d, p, destino, conf, serie.Trim()));
    }

    private static ResultadoArgumentos Error(string clave, params object[] args) => new(null, clave, args);
}

internal static class Convertir
{
    public static int Ejecutar(Servicios s, ComandoConvertir c, CancellationToken ct)
    {
        DiskText t = (k, a) => Textos.T(k, a);
        return Ejecutar(new LayoutReader(), ConversionEngine.CreateDefault(t), t, s.Informes, c, Console.Out, Console.Error, ct);
    }

    private static bool MismoDisco(DiskInfo a, DiskInfo b) =>
        a.SizeBytes == b.SizeBytes
        && string.Equals((a.Model ?? "").Trim(), (b.Model ?? "").Trim(), StringComparison.OrdinalIgnoreCase)
        && string.Equals((a.Serial ?? "").Trim(), (b.Serial ?? "").Trim(), StringComparison.OrdinalIgnoreCase)
        && string.Equals((a.UniqueId ?? "").Trim(), (b.UniqueId ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Separado para probarlo con fakes. Código de salida: 0 = OK, 1 = hubo fallas, 2 = rechazado o abortado.</summary>
    internal static int Ejecutar(IDiskLayout layout, IConversion conv, DiskText t, IReportWriter? informes, ComandoConvertir c,
                                 TextWriter o, TextWriter e, CancellationToken ct, IProgressSink? progreso = null)
    {
        try
        {
            var dv = layout.Read().FirstOrDefault(d => d.Disk.Number == c.Disco);
            var pv = dv?.Partitions.FirstOrDefault(p => p.Info.Number == c.Particion);

            // Una conversión a medias de este disco se retoma (la partición NTFS puede que ya no exista si ya se borró). El disco se ubica por su
            // serie: si cambió de número desde que quedó a medias, el diario lo encuentra igual (el número que vale es el que tiene ahora).
            bool Coincide(ConversionPlan p) => p.Target == c.Destino && p.Source.Number == c.Particion
                && (dv is not null && MismoDisco(dv.Disk, p.Source.Disk) ? pv is null || pv.Info.Offset == p.Source.Offset : p.Source.Disk.Number == c.Disco);
            var pendiente = dv is null ? null : conv.FindPending(dv.Disk);
            if (pendiente is null || !Coincide(pendiente)) pendiente = conv.ListPending().FirstOrDefault(Coincide);
            ConversionPlan plan;
            if (pendiente is not null)
            {
                plan = pendiente;
                o.WriteLine(Textos.T("discos.conv.cli.retomar", c.Disco, c.Particion));
            }
            else
            {
                if (dv is null) { e.WriteLine(Textos.T("discos.cli.noexiste.disco", c.Disco)); return 2; }
                if (pv is null) { e.WriteLine(Textos.T("discos.cli.noexiste.part", c.Disco, c.Particion)); return 2; }
                plan = conv.Plan(new PartitionRef(dv.Disk, pv.Info.Number, pv.Info.Offset, pv.Info.GptId), c.Destino);
            }

            o.WriteLine(Textos.T("discos.conv.cli.plan", plan.SourceLetter, c.Disco, c.Particion, plan.Target == ConversionTarget.Zfs ? "ZFS (lz4)" : "Dev Drive (ReFS)"));
            for (int i = 0; i < plan.Steps.Count; i++) o.WriteLine(Textos.T("discos.cli.plan.paso", $"{i + 1}. {plan.Steps[i]}"));
            foreach (var w in plan.Warnings) o.WriteLine(Textos.T("discos.cli.plan.aviso", w));

            // La palabra y la serie se validan ANTES de tocar nada; el motor recibe la prueba y la usa recién al borrar el NTFS.
            var token = ConversionConfirmation.Create(plan, c.Confirmar, c.Serie, t);

            var sink = progreso ?? new ProgresoConsola();
            var informe = conv.RunAsync(plan, (_, _) => Task.FromResult<ConversionConfirmation?>(token), sink, ct).GetAwaiter().GetResult();
            (sink as ProgresoConsola)?.Terminar();

            o.WriteLine(Operaciones.Resumen(informe));
            foreach (var l in Operaciones.Fallas(informe)) e.WriteLine("  " + l);
            if (informes is not null)
            {
                try { o.WriteLine(Textos.T("fin.informe", informes.WriteHtml(informe, Operaciones.DirInformes))); }
                catch (Exception ex) { e.WriteLine(Textos.T("fin.informe.error", ex.Message)); }
            }
            if (!informe.Aborted) o.WriteLine(Textos.T("discos.conv.cli.hecho", plan.SourceLetter));
            return Operaciones.CodigoSalida(informe);
        }
        catch (InvalidOperationException ex) { e.WriteLine(ex.Message); return 2; }
    }
}
