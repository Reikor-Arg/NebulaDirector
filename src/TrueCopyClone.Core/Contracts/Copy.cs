namespace TrueCopyClone.Core.Contracts;

public enum ConflictMode { Ask, Automatic }

public enum ConflictAction { Overwrite, Skip, CreateNumbered }

public sealed record ConflictInfo(string RelativePath, long SourceSize, DateTime SourceModifiedUtc, long DestinationSize, DateTime DestinationModifiedUtc);

public sealed record ConflictDecision(ConflictAction Action, bool ApplyToAll);

public interface IConflictResolver
{
    ConflictDecision Resolve(ConflictInfo info);
}

public sealed record CopyOptions(string Source, string Destination, ConflictMode ConflictMode,
                                 bool UseSnapshot = true, int ReadRetries = 3, int WriteRetries = 3);

public interface ICopyEngine
{
    Task<Report> RunAsync(CopyOptions options, IConflictResolver resolver, IProgressSink progress, CancellationToken ct);
}
