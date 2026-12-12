using DiskSavior.Core.Contracts;

namespace DiskSavior.Core.Raid;

/// <summary>Disco físico tal como lo ve MSFT_PhysicalDisk (Number = DeviceId).</summary>
public sealed record PhysicalDiskState(int Number, string Model, string? Serial, string? UniqueId, long SizeBytes, bool CanPool, string? CannotPoolReason);

/// <summary>Seam de bajo nivel hacia la WMI de Espacios de almacenamiento (se reemplaza por un fake en los tests).</summary>
public interface ISpacesApi
{
    IReadOnlyList<PhysicalDiskState> PhysicalDisks();

    /// <summary>Pools que no son el primordial, con sus discos virtuales y miembros.</summary>
    IReadOnlyList<StoragePoolInfo> Pools();

    /// <summary>
    /// Crea el pool. Vuelve a leer cada disco físico en el mismo llamado y exige que siga siendo el mismo (UniqueId, tamaño) y CanPool.
    /// </summary>
    void CreatePool(string name, IReadOnlyList<PhysicalDiskState> disks);

    /// <summary>Crea el disco virtual y devuelve el número de disco de Windows que le tocó.</summary>
    int CreateVirtualDisk(string pool, string name, ResiliencyKind resiliency, int dataCopies, int columns, long sizeBytes, bool thin);

    /// <summary>Inicializa GPT, crea una partición del tamaño máximo (con letra) y la formatea.</summary>
    void InitializeAndFormat(int diskNumber, VolumeFileSystem fs, string label, char? letter);

    void DeleteVirtualDisk(string pool, string name);
    void DeletePool(string name);
}
