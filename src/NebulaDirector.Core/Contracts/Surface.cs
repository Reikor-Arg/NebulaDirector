// SPDX-License-Identifier: GPL-3.0-or-later
namespace NebulaDirector.Core.Contracts;

public enum SurfaceBlockState { Pending, Ok, Slow, Error }

/// <summary>Mapa de la superficie: un estado por bloque de <see cref="BlockSize"/> bytes.</summary>
public sealed record SurfaceMap(long BlockSize, IReadOnlyList<SurfaceBlockState> Blocks);

public sealed record SurfaceResult(SurfaceMap Map, long BadBlocks, long SlowBlocks, bool Completed);

/// <summary>Prueba de superficie: solo lectura, nunca escribe.</summary>
public interface ISurfaceTest
{
    Task<SurfaceResult> RunAsync(DiskInfo disk, IProgressSink progress, CancellationToken ct);
}

public enum VolumeCheckMode { Scan, SpotFix, Fix }

public sealed record VolumeCheckResult(int ExitCode, string Output);

/// <summary>chkdsk: /scan, /spotfix o /f /r.</summary>
public interface IVolumeCheck
{
    Task<VolumeCheckResult> RunAsync(PartitionRef partition, VolumeCheckMode mode, IProgressSink progress, CancellationToken ct);
}
