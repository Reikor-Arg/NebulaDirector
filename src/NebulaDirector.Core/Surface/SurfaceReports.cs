// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.Core.Surface;

/// <summary>Arma el <see cref="Report"/> (para HtmlReportWriter) de la Prueba de superficie y del Chequeo.</summary>
public static class SurfaceReports
{
    public static Report FromSurface(DiskInfo disk, SurfaceResult r, SurfaceDetail d, DateTime startedUtc)
    {
        var rep = new Report
        {
            Operation = "Prueba de superficie",
            Source = $"Disco {disk.Number} - {disk.Model} ({disk.SizeBytes:N0} bytes)",
            Destination = "-",
            StartedUtc = startedUtc, FinishedUtc = startedUtc + d.Elapsed,
            Aborted = !r.Completed, AbortReason = r.Completed ? null : "Cancelada por el usuario",
        };
        var inv = CultureInfo.InvariantCulture;
        long bs = r.Map.BlockSize, ok = 0;
        for (int i = 0; i < r.Map.Blocks.Count; i++)
        {
            long off = i * bs;
            switch (r.Map.Blocks[i])
            {
                case SurfaceBlockState.Error:
                    var sectores = d.BadSectorOffsets.Where(o => o >= off && o < off + bs).ToList();
                    rep.Add(new ReportEntry($"Bloque {i} (byte {off})", ReportStatus.Failed,
                        sectores.Count > 0 ? "Ilegible. Sectores malos en bytes: " + string.Join(", ", sectores.Select(s => s.ToString(inv))) : "Ilegible"));
                    break;
                case SurfaceBlockState.Slow:
                    rep.Add(new ReportEntry($"Bloque {i} (byte {off})", ReportStatus.Skipped, $"Lento: {d.BlockMs[i].ToString("0", inv)} ms"));
                    break;
                case SurfaceBlockState.Ok: ok++; break;
            }
        }
        if (d.BadSectorListTruncated) rep.Add(new ReportEntry("Lista de sectores malos", ReportStatus.Skipped, "Recortada: había demasiados sectores ilegibles"));
        rep.Add(new ReportEntry($"{ok} bloque(s) leído(s) bien", ReportStatus.Ok,
            $"Promedio {d.AverageMs.ToString("0.0", inv)} ms, máximo {d.MaxMs.ToString("0", inv)} ms por bloque de {bs / 1024} KB"));
        rep.BytesVerified = ok * bs;
        return rep;
    }

    public static Report FromCheck(string target, VolumeCheckMode mode, VolumeCheckResult r, DateTime startedUtc, DateTime finishedUtc)
    {
        var s = ChkdskOutput.Parse(r.Output, r.ExitCode);
        var rep = new Report
        {
            Operation = "Chequeo", Source = $"{target} (chkdsk {mode})", Destination = "-",
            StartedUtc = startedUtc, FinishedUtc = finishedUtc,
        };
        var (st, motivo) = s.Outcome switch
        {
            ChkdskOutcome.Clean => (ReportStatus.Ok, s.NoRecordsNote ? "Sin problemas (chkdsk /spotfix salió con código 3 pero procesó 0 registros de corrupción)" : "Sin problemas"),
            ChkdskOutcome.Repaired => (ReportStatus.Ok, "Se corrigieron problemas"),
            ChkdskOutcome.ScheduledOnRestart => (ReportStatus.Skipped, "Queda programado para el próximo reinicio"),
            ChkdskOutcome.ErrorsFound => (ReportStatus.Failed, "Hay errores sin corregir"),
            _ => (ReportStatus.Failed, "chkdsk no pudo terminar"),
        };
        rep.Add(new ReportEntry($"chkdsk, código de salida {r.ExitCode}", st, motivo));
        if (s.BadSectorKb > 0) rep.Add(new ReportEntry("Sectores defectuosos", ReportStatus.Failed, $"{s.BadSectorKb} KB"));
        rep.Add(new ReportEntry("Salida de chkdsk", ReportStatus.Identical, r.Output));
        return rep;
    }
}
