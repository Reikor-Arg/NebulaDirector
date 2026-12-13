// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.Core.DiskOps;

/// <summary>Texto para el usuario por clave (<c>discos.*</c>): la App lo resuelve con sus .resx; en los tests se usa <see cref="Keys"/>.</summary>
public delegate string DiskText(string key, params object?[] args);

public static class DiskTexts
{
    /// <summary>Devuelve la clave con sus argumentos ("clave|a|b"), para probar sin recursos.</summary>
    public static readonly DiskText Keys = (k, a) => a.Length == 0 ? k : k + "|" + string.Join("|", a.Select(x => x?.ToString()));
}

/// <summary>Partición recién creada tal como la ve Windows.</summary>
public sealed record CreatedPartition(int Number, long Offset);

/// <summary>
/// Todo lo que toca Windows (WMI de Storage, diskpart, format.com). Cada método que modifica algo se llama DESPUÉS de
/// <see cref="AssertDisk"/> / <see cref="AssertPartition"/>, que el ejecutor invoca justo antes. Se reemplaza por un fake en los tests.
/// </summary>
public interface IStorageApi
{
    /// <summary>Lanza si el número de disco ya no es el disco del plan (modelo, serie, UniqueId, tamaño).</summary>
    void AssertDisk(DiskInfo disk);

    /// <summary>Además del disco: la partición número N empieza en el offset del plan y, si el plan trae GUID GPT, es esa.</summary>
    void AssertPartition(PartitionRef partition);

    CreatedPartition CreatePartition(DiskInfo disk, long offset, long length, VolumeFileSystem? fs);
    void DeletePartition(PartitionRef partition);

    /// <summary>MSFT_Volume.Format. Espera a que aparezca el volumen de la partición.</summary>
    void FormatVolume(PartitionRef partition, VolumeFileSystem fs, string? label, bool full, bool integrity);

    /// <summary>Dev Drive: format.com /DevDrv (WMI no trae el parámetro). La partición tiene que tener letra.</summary>
    void FormatDevDrive(PartitionRef partition, char letter, string? label);

    /// <summary>Letra actual de la partición (null = sin letra).</summary>
    char? CurrentLetter(PartitionRef partition);

    /// <summary>Volumen de la partición (\?\Volume{guid}\), null si no tiene.</summary>
    string? CurrentVolumePath(PartitionRef partition);

    /// <summary>Letras de unidad en uso ahora mismo (para no pisar una).</summary>
    IReadOnlySet<char> LettersInUse();

    void AssignLetter(PartitionRef partition, char letter);
    void RemoveLetter(PartitionRef partition, char letter);
    void SetLabel(PartitionRef partition, string label);

    (long Min, long Max) GetSupportedSize(PartitionRef partition);
    void ResizePartition(PartitionRef partition, long newLength);

    void Initialize(DiskInfo disk, PartitionStyleKind style);
    void Clean(DiskInfo disk);

    /// <summary>Disco sin particiones: limpia (si hace falta) e inicializa con el estilo pedido.</summary>
    void ConvertEmpty(DiskInfo disk, PartitionStyleKind target);

    void SetActive(PartitionRef partition);

    /// <summary>Pide a Windows que relea el almacenamiento. No lanza.</summary>
    void Refresh();
}
