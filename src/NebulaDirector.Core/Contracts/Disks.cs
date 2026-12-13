// SPDX-License-Identifier: GPL-3.0-or-later
namespace NebulaDirector.Core.Contracts;

public enum PartitionStyleKind { Mbr, Gpt, Raw }

public sealed record PartitionInfo(int Number, long Offset, long Length, Guid? GptType, Guid? GptId, byte? MbrType,
                                   bool IsActive, string? DriveLetter, string? FileSystem, string? VolumePath);

public sealed record DiskInfo(int Number, string Model, string? Serial, long SizeBytes, int LogicalSectorSize,
                              int PhysicalSectorSize, PartitionStyleKind Style, bool IsBoot, bool IsSystem,
                              IReadOnlyList<PartitionInfo> Partitions, string? UniqueId = null);

public interface IDiskEnumerator
{
    IReadOnlyList<DiskInfo> GetDisks();
    int GetDiskNumberForPath(string path);
}
