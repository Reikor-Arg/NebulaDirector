// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App;

/// <summary>Pasos comunes a la ventana y a la consola.</summary>
internal static class Operaciones
{
    public static string DirInformes => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "NebulaDirector", "Informes");

    /// <summary>Números de disco (sin repetir) a los que pertenecen las rutas; las que no se pueden resolver se ignoran.</summary>
    public static IReadOnlyList<int> DiscosDeRutas(Servicios s, params string[] rutas)
    {
        var res = new List<int>();
        foreach (var r in rutas)
        {
            try
            {
                var n = s.Discos.GetDiskNumberForPath(r);
                if (n >= 0 && !res.Contains(n)) res.Add(n);
            }
            catch { /* ruta de red u otra sin disco local: no hay nada que chequear */ }
        }
        return res;
    }

    public static IReadOnlyList<DiskHealth> ChequearSalud(Servicios s, IEnumerable<int> discos)
    {
        var res = new List<DiskHealth>();
        foreach (var n in discos.Distinct())
        {
            try { res.Add(s.Salud.Check(n)); }
            catch (Exception e)
            {
                res.Add(new DiskHealth(n, "?", null, HealthStatus.Unknown, new[] { new HealthFinding(HealthFindingCodes.Error, e.Message) }));
            }
        }
        return res;
    }

    /// <summary>Texto de un hallazgo de salud en el idioma elegido (clave <c>salud.hallazgo.&lt;código&gt;</c>; los valores numéricos van con separador de miles).</summary>
    public static string TextoHallazgo(HealthFinding f)
    {
        var args = f.Args.Select(a => a is long or int ? Formato.Numero(Convert.ToInt64(a)) : a).ToArray();
        return f.Code == HealthFindingCodes.Error ? Textos.T("error.generico", args) : Textos.T("salud.hallazgo." + f.Code, args);
    }

    public static bool HayProblemas(IEnumerable<DiskHealth> salud) => salud.Any(h => h.Status != HealthStatus.Ok);

    public static string TextoSalud(DiskHealth h)
    {
        var estado = Textos.TOValor("estado." + h.Status, h.Status.ToString());
        var sb = new System.Text.StringBuilder();
        sb.Append(Textos.T("salud.disco", h.DiskNumber, h.Model, estado));
        foreach (var f in h.Findings) sb.Append(Environment.NewLine).Append("    - ").Append(TextoHallazgo(f));
        return sb.ToString();
    }

    /// <summary>Agrega la salud al Informe (si el motor no la puso) y lo escribe. Devuelve la ruta.</summary>
    public static string EscribirInforme(Servicios s, Report r, IReadOnlyList<DiskHealth> salud)
    {
        if (r.Health.Count == 0) r.Health.AddRange(salud);
        return s.Informes.WriteHtml(r, DirInformes);
    }

    /// <summary>0 = todo OK, 1 = hubo fallas, 2 = abortado.</summary>
    public static int CodigoSalida(Report r) =>
        r.Aborted ? 2 : r.Entries.Any(e => e.Status == ReportStatus.Failed) ? 1 : 0;

    public static string Resumen(Report r)
    {
        int Cuenta(ReportStatus st) => r.Entries.Count(e => e.Status == st);
        var txt = Textos.T("fin.resumen", Cuenta(ReportStatus.Ok), Cuenta(ReportStatus.Identical),
            Cuenta(ReportStatus.Skipped), Cuenta(ReportStatus.Failed), Formato.Bytes(r.BytesCopied), Formato.Bytes(r.BytesVerified));
        if (r.Aborted) txt += Environment.NewLine + Textos.T("fin.abortado", r.AbortReason ?? "?");
        return txt;
    }

    /// <summary>Los ítems con falla (hasta <paramref name="max"/>) con el mismo motivo que va al informe, y "…y N más" si hay más.</summary>
    public static IReadOnlyList<string> Fallas(Report r, int max = 20)
    {
        var fallas = r.Entries.Where(e => e.Status == ReportStatus.Failed).ToList();
        var lineas = fallas.Take(max).Select(e => string.IsNullOrEmpty(e.Reason) ? e.Item : $"{e.Item}: {e.Reason}").ToList();
        if (fallas.Count > max) lineas.Add(Textos.T("fin.fallas.mas", fallas.Count - max));
        return lineas;
    }

    public static string DescripcionDisco(DiskInfo d)
    {
        var letras = string.Join(", ", d.Partitions.Where(p => !string.IsNullOrEmpty(p.DriveLetter)).Select(p => p.DriveLetter + ":"));
        var marca = d.IsBoot || d.IsSystem ? " [" + Textos.T("disco.sistema") + "]" : "";
        return Textos.T("disco.desc", d.Number, d.Model, Formato.Bytes(d.SizeBytes),
            letras.Length > 0 ? " - " + letras : "") + marca;
    }

    public static string TextoPlan(ClonePlan p)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(Textos.T("plan.origen", DescripcionDisco(p.Source)));
        sb.AppendLine(Textos.T("plan.destino", DescripcionDisco(p.Destination)));
        sb.AppendLine(Textos.T("plan.tipo", Textos.T(p.IsSystemClone ? "plan.tipo.sistema" : "plan.tipo.clon")));
        var conv = p.Source.Style != p.TargetStyle ? $"{p.Source.Style} -> {p.TargetStyle}" : p.TargetStyle.ToString();
        sb.AppendLine(Textos.T("plan.tabla", conv.ToUpperInvariant()));
        sb.AppendLine(Textos.T("plan.particiones"));
        foreach (var pp in p.Partitions)
        {
            sb.AppendLine("  " + Textos.T("plan.particion", pp.Source.Number, pp.Source.FileSystem ?? "RAW",
                Formato.Bytes(pp.Method == "Nueva" ? pp.NewLength : pp.Source.Length), Formato.Bytes(pp.NewOffset), Formato.Bytes(pp.NewLength),
                Textos.TOValor("metodo." + pp.Method, pp.Method),
                (pp.Grow ? Textos.T("plan.crece") : "") + (pp.Shrink ? Textos.T("plan.achica") : "")));
        }
        if (p.Warnings.Count > 0)
        {
            sb.AppendLine(Textos.T("plan.advertencias"));
            foreach (var w in p.Warnings) sb.AppendLine("  - " + w);
        }
        return sb.ToString().TrimEnd();
    }

    public static string PalabraConfirmacion => Textos.T("palabra.borrar");
}
