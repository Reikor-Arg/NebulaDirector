// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.Core.Raid;

/// <summary>Disco físico tal como lo ve MSFT_PhysicalDisk (Number = DeviceId).</summary>
public sealed record PhysicalDiskState(int Number, string Model, string? Serial, string? UniqueId, long SizeBytes, bool CanPool, string? CannotPoolReason);

/// <summary>Disco virtual recién creado: el número de disco de Windows y el tamaño que Windows le dio de verdad (puede ser menor al pedido en Fixed).</summary>
public sealed record VirtualDiskCreated(int DiskNumber, long SizeBytes);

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

    /// <summary>Crea el disco virtual y devuelve el número de disco de Windows que le tocó y su tamaño real. <paramref name="poolId"/> (si se conoce) evita confundir dos pools con el mismo nombre.</summary>
    VirtualDiskCreated CreateVirtualDisk(string pool, string? poolId, string name, ResiliencyKind resiliency, int dataCopies, int columns, long sizeBytes, bool thin);

    /// <summary>Inicializa GPT, crea una partición del tamaño máximo (con letra) y la formatea.</summary>
    void InitializeAndFormat(int diskNumber, VolumeFileSystem fs, string label, char? letter);

    /// <summary>Se borra por Id (UniqueId/ObjectId), no por nombre: dos pools pueden llamarse igual.</summary>
    void DeleteVirtualDisk(StoragePoolInfo pool, VirtualDiskInfo disk);
    void DeletePool(StoragePoolInfo pool);
}
