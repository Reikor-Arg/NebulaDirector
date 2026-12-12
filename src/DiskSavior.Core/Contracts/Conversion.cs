namespace DiskSavior.Core.Contracts;

public enum ConversionTarget { Zfs, DevDrive, ReFS }

/// <summary>Estados de la conversión en el mismo disco; se guardan en el diario para poder retomar.</summary>
public enum ConversionState
{
    Planned, Shrunk, TempCreated, Copied, Verified, SourceDeleted, TargetCreated, Moved, Expanded, Done,
}

public sealed record ConversionPlan(PartitionRef Source, ConversionTarget Target, IReadOnlyList<string> Steps,
                                    IReadOnlyList<string> Warnings, bool NeedsDoubleCopy, string JournalPath);

/// <summary>Conversión de una partición NTFS a ZFS, Dev Drive o ReFS sin cambiar de disco. Diario en %LOCALAPPDATA%\DiskSavior\conversion-&lt;serie&gt;.tsv.</summary>
public interface IConversion
{
    ConversionPlan Plan(PartitionRef source, ConversionTarget target);
    Task<Report> RunAsync(ConversionPlan plan, IProgressSink progress, CancellationToken ct);
}
