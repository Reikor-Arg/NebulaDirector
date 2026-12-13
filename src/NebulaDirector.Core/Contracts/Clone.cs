// SPDX-License-Identifier: GPL-3.0-or-later
namespace NebulaDirector.Core.Contracts;

public sealed record CloneOptions(int SourceDisk, int DestinationDisk, PartitionStyleKind? ConvertTo);

// Method: "Bloques" (sectores usados) | "Raw" (todos los sectores) | "Archivos" (copia a nivel archivo, para achicar)
public sealed record PlannedPartition(PartitionInfo Source, long NewOffset, long NewLength, string Method, bool Grow, bool Shrink);

public sealed record ClonePlan(CloneOptions Options, DiskInfo Source, DiskInfo Destination, bool IsSystemClone,
                               PartitionStyleKind TargetStyle, IReadOnlyList<PlannedPartition> Partitions,
                               IReadOnlyList<string> Warnings);

public interface ICloneEngine
{
    ClonePlan Plan(CloneOptions options);   // valida y explica; lanza InvalidOperationException con mensaje claro si no se puede
    Task<Report> RunAsync(ClonePlan plan, IProgressSink progress, CancellationToken ct);
}
