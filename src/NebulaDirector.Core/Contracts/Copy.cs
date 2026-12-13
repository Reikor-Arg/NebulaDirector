// SPDX-License-Identifier: GPL-3.0-or-later
namespace NebulaDirector.Core.Contracts;

public enum ConflictMode { Ask, Automatic }

public enum ConflictAction { Overwrite, Skip, CreateNumbered }

public sealed record ConflictInfo(string RelativePath, long SourceSize, DateTime SourceModifiedUtc, long DestinationSize, DateTime DestinationModifiedUtc);

public sealed record ConflictDecision(ConflictAction Action, bool ApplyToAll);

public interface IConflictResolver
{
    ConflictDecision Resolve(ConflictInfo info);
}

/// <summary>
/// Sistema de archivos del Destino: lo que no soporta se informa como nota en el ítem, no como Failed.
/// Auto (por defecto) lo detecta del volumen del Destino; Generic = sin streams, EFS ni compresión (p. ej. FAT/exFAT).
/// </summary>
public enum DestinationProfile { Ntfs, Zfs, ReFS, Auto, Generic }

public sealed record CopyOptions(string Source, string Destination, ConflictMode ConflictMode,
                                 bool UseSnapshot = true, int ReadRetries = 3, int WriteRetries = 3,
                                 DestinationProfile DestinationProfile = DestinationProfile.Auto);

public interface ICopyEngine
{
    Task<Report> RunAsync(CopyOptions options, IConflictResolver resolver, IProgressSink progress, CancellationToken ct);
}
