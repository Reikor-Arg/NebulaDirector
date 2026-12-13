// SPDX-License-Identifier: GPL-3.0-or-later
namespace NebulaDirector.Core.Contracts;

public enum ResiliencyKind { Simple, Mirror, Parity }

/// <summary>Miembro de un pool de Espacios de almacenamiento (MSFT_PhysicalDisk).</summary>
public sealed record PoolMemberInfo(int DiskNumber, string Model, string? Serial, string? UniqueId, long SizeBytes);

/// <summary>Disco virtual de un pool. FootprintBytes = lo que ocupa de verdad en el pool (en espejo ronda 2,5 veces el tamaño por la caché).</summary>
public sealed record VirtualDiskInfo(string Name, ResiliencyKind Resiliency, int DataCopies, long SizeBytes, long FootprintBytes, bool Thin,
                                     string Health, string Operational, int? DiskNumber, string? Id = null);

public sealed record StoragePoolInfo(string Name, long SizeBytes, long AllocatedBytes, IReadOnlyList<int> DiskNumbers,
                                     IReadOnlyList<VirtualDiskInfo>? VirtualDisks = null, IReadOnlyList<PoolMemberInfo>? Members = null, string? Id = null);

/// <summary>
/// Qué Espacio crear. DataCopies = NumberOfDataCopies de Windows: 1 simple; 2 o 3 espejo (3 = tres vías); 2 o 3 paridad (3 = doble paridad).
/// 0 = el valor por defecto del tipo (simple 1, espejo 2, paridad 2). SizeBytes null = el máximo posible.
/// </summary>
public sealed record SpaceSpec(string Name, ResiliencyKind Resiliency, long? SizeBytes = null, bool Thin = false, int DataCopies = 0,
                               VolumeFileSystem FileSystem = VolumeFileSystem.Ntfs, char? Letter = null);

/// <summary>Plan puro de un Espacio. Los números son estimaciones: Windows redondea y reserva metadatos.</summary>
public sealed record SpacePlan(SpaceSpec Spec, int DataCopies, int Columns, long RawBytes, long UsableBytes, long SizeBytes,
                               long FootprintBytes, IReadOnlyList<string> Warnings);

/// <summary>Espacios de almacenamiento de Windows (WMI). Solo con discos que CanPool.</summary>
public interface IStorageSpaces
{
    IReadOnlyList<StoragePoolInfo> ListPools();

    /// <summary>Valida los mínimos y calcula capacidad útil y footprint. No toca nada; lanza InvalidOperationException si no se puede.</summary>
    SpacePlan Plan(SpaceSpec spec, IReadOnlyList<DiskInfo> disks);

    /// <summary>Pool nuevo. Revalida la identidad de cada disco justo antes; rechaza discos de sistema, con particiones o que no sean CanPool.</summary>
    Task CreatePoolAsync(string name, IReadOnlyList<DiskInfo> disks, CancellationToken ct);

    /// <summary>Disco virtual en un pool existente, inicializado GPT, con una partición y formateado.</summary>
    Task CreateVirtualDiskAsync(string pool, SpaceSpec spec, long sizeBytes, CancellationToken ct);

    /// <summary>Pool + disco virtual + formato, de una vez (el pool y el disco virtual se llaman como spec.Name).</summary>
    Task CreateSpaceAsync(SpaceSpec spec, IReadOnlyList<DiskInfo> disks, CancellationToken ct);

    /// <summary>Borra los discos virtuales y después el pool. Comprueba que el pool siga teniendo los mismos miembros que <paramref name="expected"/>.</summary>
    Task DeleteAsync(StoragePoolInfo expected, CancellationToken ct);
}

public enum DynamicVolumeKind { Spanned, Striped, Mirrored, Raid5 }

/// <summary>Discos dinámicos (diskpart). Windows Home no los trae; están obsoletos (Microsoft recomienda Espacios).</summary>
public interface IDynamicDisks
{
    /// <summary>Home: no. Los demás sí. RAID-5 (<see cref="DynamicVolumeKind.Raid5"/>) solo existe en Windows Server: en Home y Pro diskpart contesta "not available with this version of Windows".</summary>
    bool Supported(WindowsEditionKind edition);

    /// <summary>Texto del plan y avisos; lanza InvalidOperationException si no se puede. No toca nada.</summary>
    DynamicPlan Plan(DynamicVolumeKind kind, IReadOnlyList<DiskInfo> disks, WindowsEditionKind edition);

    /// <summary>Revalida la identidad de cada disco, los convierte a dinámicos y crea el volumen.</summary>
    Task CreateAsync(DynamicVolumeKind kind, IReadOnlyList<DiskInfo> disks, CancellationToken ct);
}

public sealed record DynamicPlan(DynamicVolumeKind Kind, long UsableBytes, IReadOnlyList<string> Warnings);

/// <summary>Edición de Windows, según EditionID del registro.</summary>
public enum WindowsEditionKind { Core, Professional, Enterprise, Education, Server, Other }
