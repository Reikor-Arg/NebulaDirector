namespace DiskSavior.Core.Contracts;

public enum ZfsInstallState { NotInstalled, Installed, NeedsReboot }

public interface IZfsInstaller
{
    ZfsInstallState GetState();
    Task InstallAsync(IProgressSink progress, CancellationToken ct);
}

public enum ZpoolLayout { Stripe, Mirror, RaidZ1, RaidZ2, RaidZ3 }

/// <summary>
/// Partición miembro de un pool. HarddiskXPartitionY se resuelve por el GUID de la partición
/// justo antes de cada comando (la numeración cambia tras reiniciar, issue #220).
/// </summary>
public sealed record VdevTarget(DiskInfo Disk, Guid PartitionGptId);

public sealed record ZpoolSpec(string Name, ZpoolLayout Layout, IReadOnlyList<VdevTarget> Targets,
                               bool Lz4 = true, int Ashift = 12, char? DriveLetter = null);

public sealed record ZpoolInfo(string Name, string Health, long SizeBytes, long AllocatedBytes, ZpoolLayout? Layout,
                               IReadOnlyList<string> Vdevs);

public interface IZfs
{
    IReadOnlyList<ZpoolInfo> ListPools();
    Task CreateAsync(ZpoolSpec spec, CancellationToken ct);
    Task AddAsync(string pool, VdevTarget target, CancellationToken ct);
    Task RemoveAsync(string pool, VdevTarget target, CancellationToken ct);
    Task OnlineExpandAsync(string pool, VdevTarget target, CancellationToken ct);
    Task ScrubAsync(string pool, IProgressSink progress, CancellationToken ct);
    Task ExportAsync(string pool, CancellationToken ct);
    Task ImportAsync(string pool, CancellationToken ct);
    Task DestroyAsync(string pool, CancellationToken ct);
}
