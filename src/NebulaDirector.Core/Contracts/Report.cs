// SPDX-License-Identifier: GPL-3.0-or-later
namespace NebulaDirector.Core.Contracts;

public enum ReportStatus { Ok, Identical, Skipped, Failed }

public sealed record ReportEntry(string Item, ReportStatus Status, string? Reason);

public sealed class Report
{
    private readonly object _lock = new();

    public required string Operation { get; init; }            // "Copia" | "Clon" | "Clon de sistema"
    public required string Source { get; init; }
    public required string Destination { get; init; }
    public DateTime StartedUtc { get; init; }
    public DateTime FinishedUtc { get; set; }
    public bool Aborted { get; set; }
    public string? AbortReason { get; set; }
    public List<DiskHealth> Health { get; } = new();
    public List<ReportEntry> Entries { get; } = new();         // thread-safe al agregar (lock)
    public long BytesCopied { get; set; }
    public long BytesVerified { get; set; }

    public void Add(ReportEntry entry)
    {
        lock (_lock) Entries.Add(entry);
    }
}

public interface IReportWriter
{
    string WriteHtml(Report report, string directory); // devuelve ruta
}
