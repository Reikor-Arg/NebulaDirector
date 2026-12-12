namespace DiskSavior.Core.Contracts;

public enum ResiliencyKind { Simple, Mirror, Parity }

public sealed record StoragePoolInfo(string Name, long SizeBytes, long AllocatedBytes, IReadOnlyList<int> DiskNumbers);

/// <summary>Espacios de almacenamiento de Windows (WMI). Solo con discos que CanPool.</summary>
public interface IStorageSpaces
{
    IReadOnlyList<StoragePoolInfo> ListPools();
    Task CreatePoolAsync(string name, IReadOnlyList<DiskInfo> disks, CancellationToken ct);
    Task CreateVirtualDiskAsync(string pool, string name, ResiliencyKind resiliency, long sizeBytes, CancellationToken ct);
    Task DeleteAsync(string pool, CancellationToken ct);
}

public enum DynamicVolumeKind { Spanned, Striped }

/// <summary>Discos dinámicos (diskpart). Windows Home no los trae.</summary>
public interface IDynamicDisks
{
    bool Supported(WindowsEditionKind edition);
    Task CreateAsync(DynamicVolumeKind kind, IReadOnlyList<DiskInfo> disks, CancellationToken ct);
}

/// <summary>Edición de Windows, según EditionID del registro.</summary>
public enum WindowsEditionKind { Core, Professional, Enterprise, Education, Other }
