// SPDX-License-Identifier: GPL-3.0-or-later
namespace NebulaDirector.Core.Contracts;

public enum VolumeFileSystem { Ntfs, ReFS, Fat32, ExFat }

/// <summary>Partición identificada de forma que se pueda revalidar justo antes de tocarla.</summary>
public sealed record PartitionRef(DiskInfo Disk, int Number, long Offset, Guid? GptId);

/// <summary>Operación de disco pedida por el usuario. Todas se aplican al momento (sin cola).</summary>
public abstract record DiskOpRequest;
public sealed record CreatePartition(DiskInfo Disk, long Offset, long Length, VolumeFileSystem? Format = null, string? Label = null, char? Letter = null) : DiskOpRequest;
public sealed record DeletePartition(PartitionRef Partition) : DiskOpRequest;
public sealed record FormatPartition(PartitionRef Partition, VolumeFileSystem FileSystem, string? Label, bool Quick = true,
                                     bool DevDrive = false, bool Integrity = false) : DiskOpRequest;
public sealed record ChangeLetter(PartitionRef Partition, char? NewLetter) : DiskOpRequest;   // null = quitar la letra
public sealed record ChangeLabel(PartitionRef Partition, string Label) : DiskOpRequest;
public sealed record ResizePartition(PartitionRef Partition, long NewLength) : DiskOpRequest;
public sealed record ConvertStyle(DiskInfo Disk, PartitionStyleKind Target) : DiskOpRequest;
public sealed record InitializeDisk(DiskInfo Disk, PartitionStyleKind Style) : DiskOpRequest;
public sealed record CleanDisk(DiskInfo Disk) : DiskOpRequest;
public sealed record SetActive(PartitionRef Partition) : DiskOpRequest;   // solo MBR

/// <summary>Lo que se va a hacer, explicado, antes de hacerlo.</summary>
public sealed record DiskOpPlan(DiskOpRequest Request, string Summary, IReadOnlyList<string> Steps,
                                IReadOnlyList<string> Warnings, bool Destructive);

public interface IDiskOps
{
    /// <summary>Valida y explica; lanza InvalidOperationException con mensaje claro si no se puede.</summary>
    DiskOpPlan Plan(DiskOpRequest request);

    /// <summary>Revalida la identidad del disco y de la partición justo antes de tocar, y aplica.</summary>
    Task<Report> ApplyAsync(DiskOpPlan plan, IProgressSink progress, CancellationToken ct);
}
