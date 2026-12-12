using System.Globalization;
using System.Net;
using System.Text;
using DiskSavior.Core.Contracts;

namespace DiskSavior.Core.Reporting;

/// <summary>Escribe el Informe como un HTML autocontenido (CSS inline, sin recursos externos).</summary>
public sealed class HtmlReportWriter : IReportWriter
{
    private readonly Func<HealthFinding, string>? _findingText;

    /// <param name="findingText">Traduce un hallazgo de salud a texto (lo pone la aplicación, en su idioma). Sin él se escribe el código y sus valores.</param>
    public HtmlReportWriter(Func<HealthFinding, string>? findingText = null) => _findingText = findingText;

    public string WriteHtml(Report report, string directory)
    {
        Directory.CreateDirectory(directory);
        var when = report.StartedUtc == default ? DateTime.Now : report.StartedUtc.ToLocalTime();
        string path = Path.Combine(directory, $"informe-{when:yyyyMMdd-HHmmss}.html");
        File.WriteAllText(path, Render(report, _findingText), new UTF8Encoding(false));
        return path;
    }

    internal static string Render(Report r, Func<HealthFinding, string>? findingText = null)
    {
        var sb = new StringBuilder();
        var dur = r.FinishedUtc > r.StartedUtc ? r.FinishedUtc - r.StartedUtc : TimeSpan.Zero;
        sb.Append("<!DOCTYPE html>\n<html lang=\"es\"><head><meta charset=\"utf-8\">")
          .Append("<title>Informe de ").Append(E(r.Operation)).Append("</title><style>")
          .Append("body{font-family:Segoe UI,Arial,sans-serif;margin:24px;color:#1b1b1b}")
          .Append("h1{font-size:22px}h2{font-size:17px;margin-top:28px}")
          .Append("table{border-collapse:collapse;width:100%;margin-top:8px}")
          .Append("th,td{border:1px solid #ccc;padding:5px 8px;text-align:left;vertical-align:top;word-break:break-all}")
          .Append("th{background:#f0f0f0}.res td{border:0;padding:2px 12px 2px 0;width:auto}")
          .Append(".Failed{background:#fde2e2}.Skipped{background:#fff3cd}.Identical{background:#eef}.Ok{background:#e6f4ea}")
          .Append(".Bad{color:#b00020;font-weight:bold}.Warning{color:#9a6700;font-weight:bold}.abort{color:#b00020;font-weight:bold}")
          .Append("</style></head><body>");
        sb.Append("<h1>Informe de ").Append(E(r.Operation)).Append("</h1><h2>Resumen</h2><table class=\"res\">");
        Row(sb, "Operación", r.Operation);
        Row(sb, "Origen", r.Source);
        Row(sb, "Destino", r.Destination);
        Row(sb, "Inicio", r.StartedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        Row(sb, "Duración", dur.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture));
        Row(sb, "Bytes copiados", Bytes(r.BytesCopied));
        Row(sb, "Bytes verificados", Bytes(r.BytesVerified));
        sb.Append("<tr><td><b>Abortado</b></td><td")
          .Append(r.Aborted ? " class=\"abort\"" : "").Append('>')
          .Append(r.Aborted ? "Sí. Motivo: " + E(r.AbortReason ?? "no informado") : "No").Append("</td></tr>");
        int failed = r.Entries.Count(x => x.Status == ReportStatus.Failed);
        int skipped = r.Entries.Count(x => x.Status == ReportStatus.Skipped);
        Row(sb, "Entradas", $"{r.Entries.Count} (fallidas: {failed}, salteadas: {skipped})");
        sb.Append("</table>");

        sb.Append("<h2>Salud de los discos</h2>");
        if (r.Health.Count == 0) sb.Append("<p>Sin datos de salud.</p>");
        else
        {
            sb.Append("<table><tr><th>Disco</th><th>Modelo</th><th>Serie</th><th>Estado</th><th>Hallazgos</th></tr>");
            foreach (var h in r.Health)
            {
                sb.Append("<tr><td>").Append(h.DiskNumber).Append("</td><td>").Append(E(h.Model)).Append("</td><td>")
                  .Append(E(h.Serial ?? "")).Append("</td><td class=\"").Append(h.Status).Append("\">").Append(h.Status)
                  .Append("</td><td>").Append(string.Join("<br>", h.Findings.Select(f => E(findingText?.Invoke(f) ?? DefaultText(f))))).Append("</td></tr>");
            }
            sb.Append("</table>");
        }

        sb.Append("<h2>Entradas</h2>");
        List<ReportEntry> entries;
        lock (r) entries = r.Entries.ToList();
        var ordered = entries.OrderBy(e => e.Status switch { ReportStatus.Failed => 0, ReportStatus.Skipped => 1, _ => 2 }).ToList();
        if (ordered.Count == 0) sb.Append("<p>Sin entradas.</p>");
        else
        {
            sb.Append("<table><tr><th>Ítem</th><th>Estado</th><th>Motivo</th></tr>");
            foreach (var e in ordered)
                sb.Append("<tr class=\"").Append(e.Status).Append("\"><td>").Append(E(e.Item)).Append("</td><td>")
                  .Append(e.Status).Append("</td><td>").Append(E(e.Reason ?? "")).Append("</td></tr>");
            sb.Append("</table>");
        }
        sb.Append("</body></html>");
        return sb.ToString();
    }

    private static void Row(StringBuilder sb, string k, string v) =>
        sb.Append("<tr><td><b>").Append(E(k)).Append("</b></td><td>").Append(E(v)).Append("</td></tr>");

    private static string E(string s) => WebUtility.HtmlEncode(s);

    private static string DefaultText(HealthFinding f) => f.Args.Count == 0 ? f.Code : f.Code + ": " + string.Join(", ", f.Args);

    private static string Bytes(long b) => $"{b.ToString("N0", CultureInfo.InvariantCulture)} ({Human(b)})";

    private static string Human(long b)
    {
        string[] u = { "B", "KiB", "MiB", "GiB", "TiB" };
        double v = b; int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return v.ToString(i == 0 ? "0" : "0.##", CultureInfo.InvariantCulture) + " " + u[i];
    }
}
