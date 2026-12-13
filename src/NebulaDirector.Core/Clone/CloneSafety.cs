// SPDX-License-Identifier: GPL-3.0-or-later
using System.Buffers.Binary;
using System.Text;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.Core.Clone;

/// <summary>Un tramo de disco de un volumen (DISK_EXTENT).</summary>
internal readonly record struct VolumeExtent(int DiskNumber, long Offset, long Length);

/// <summary>
/// Lógica pura de seguridad del Clon (se prueba sin admin): identidad de discos, saneado de lo que entra a diskpart,
/// comprobación de que un volumen es la partición esperada, y manejo de sectores de arranque.
/// </summary>
internal static class CloneSafety
{
    // ------------------------------------------------------------ Identidad de disco

    /// <summary>El disco tiene algo con qué distinguirlo de otro del mismo número: serie o UniqueId.</summary>
    public static bool HasIdentity(DiskInfo d) =>
        !string.IsNullOrWhiteSpace(d.Serial) || !string.IsNullOrWhiteSpace(d.UniqueId);

    private static string Norm(string? s) => (s ?? "").Trim();

    /// <summary>Mismo disco: tamaño, modelo, serie y UniqueId (vacío = vacío).</summary>
    public static bool Same(DiskInfo a, DiskInfo b) =>
        a.SizeBytes == b.SizeBytes
        && string.Equals(Norm(a.Model), Norm(b.Model), StringComparison.OrdinalIgnoreCase)
        && string.Equals(Norm(a.Serial), Norm(b.Serial), StringComparison.OrdinalIgnoreCase)
        && string.Equals(Norm(a.UniqueId), Norm(b.UniqueId), StringComparison.OrdinalIgnoreCase);

    public static string Describe(DiskInfo d) =>
        $"{d.Model} / serie {Norm(d.Serial)} / UniqueId {Norm(d.UniqueId)} / {d.SizeBytes} bytes";

    /// <summary>Las particiones del disco son las mismas (número, offset y largo) que en el plan.</summary>
    public static bool SamePartitions(IReadOnlyList<PartitionInfo> a, IReadOnlyList<PartitionInfo> b)
    {
        if (a.Count != b.Count) return false;
        var x = a.OrderBy(p => p.Offset).ToList();
        var y = b.OrderBy(p => p.Offset).ToList();
        for (int i = 0; i < x.Count; i++)
            if (x[i].Number != y[i].Number || x[i].Offset != y[i].Offset || x[i].Length != y[i].Length) return false;
        return true;
    }

    // ------------------------------------------------------------ Entradas a diskpart

    /// <summary>Etiqueta de volumen segura para el guion de diskpart: solo [A-Za-z0-9 _-], máximo 32.</summary>
    public static string SanitizeLabel(string? label)
    {
        var sb = new StringBuilder();
        foreach (char c in label ?? "")
        {
            if (sb.Length >= 32) break;
            if (c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or ' ' or '_' or '-') sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    public static string CheckFs(string fs) =>
        fs is "ntfs" or "fat32" ? fs : throw new ArgumentException($"Sistema de archivos no permitido: {fs}");

    public static string CheckLetter(string letter) =>
        letter.Length == 1 && letter[0] is >= 'A' and <= 'Z' ? letter : throw new ArgumentException($"Letra de unidad inválida: {letter}");

    // ------------------------------------------------------------ Volumen del Origen

    /// <summary>Ruta de dispositivo de un volumen: \\?\Volume{guid}\ y X:\ pasan a \\.\Volume{guid} y \\.\X:.</summary>
    public static string ToDevicePath(string root)
    {
        var r = root.TrimEnd('\\');
        if (r.StartsWith(@"\\?\", StringComparison.Ordinal)) return @"\\.\" + r.Substring(4);
        if (r.Length == 2 && r[1] == ':') return @"\\." + @"\" + r;
        return r;
    }

    /// <summary>Interpreta un VOLUME_DISK_EXTENTS (cantidad en 0; cada DISK_EXTENT de 24 bytes desde el 8).</summary>
    public static List<VolumeExtent> ParseExtents(byte[] buf, int returned)
    {
        var res = new List<VolumeExtent>();
        if (returned < 8) return res;
        uint n = BinaryPrimitives.ReadUInt32LittleEndian(buf);
        for (int i = 0; i < n; i++)
        {
            int pos = 8 + i * 24;
            if (pos + 24 > Math.Min(returned, buf.Length)) break;
            res.Add(new VolumeExtent(BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(pos)),
                                     BinaryPrimitives.ReadInt64LittleEndian(buf.AsSpan(pos + 8)),
                                     BinaryPrimitives.ReadInt64LittleEndian(buf.AsSpan(pos + 16))));
        }
        return res;
    }

    /// <summary>null si el volumen empieza en el disco y offset esperados de la partición; si no, el motivo.</summary>
    public static string? CheckVolumeIsPartition(IReadOnlyList<VolumeExtent> ext, int disk, long offset)
    {
        if (ext.Count != 1) return $"el volumen tiene {ext.Count} tramos de disco (se esperaba 1)";
        var e = ext[0];
        if (e.DiskNumber != disk) return $"el volumen está en el disco {e.DiskNumber}, no en el {disk}";
        if (e.Offset != offset) return $"el volumen empieza en {e.Offset}, no en {offset}";
        return null;
    }

    /// <summary>El sistema de archivos del volumen (clústeres por tamaño) entra en la partición del Destino.</summary>
    public static bool FitsInPartition(long clusters, long clusterSize, long newLength) =>
        clusters > 0 && clusterSize > 0 && clusters <= newLength / clusterSize;

    // ------------------------------------------------------------ Sectores de arranque

    private static readonly byte[] NtfsOem = "NTFS    "u8.ToArray();
    private static readonly byte[] FveOem = "-FVE-FS-"u8.ToArray();

    public static bool IsNtfsBoot(ReadOnlySpan<byte> sector) => sector.Length >= 512 && sector.Slice(3, 8).SequenceEqual(NtfsOem);

    /// <summary>Sector de arranque de un volumen BitLocker (cifrado o bloqueado).</summary>
    public static bool IsBitLockerBoot(ReadOnlySpan<byte> sector) => sector.Length >= 512 && sector.Slice(3, 8).SequenceEqual(FveOem);

    /// <summary>Pone HiddenSectors (offset 0x1C) de un sector de arranque NTFS. false si no es NTFS o no cambia nada.</summary>
    public static bool PatchHiddenSectors(Span<byte> sector, long hiddenSectors)
    {
        if (!IsNtfsBoot(sector) || hiddenSectors < 0 || hiddenSectors > uint.MaxValue) return false;
        uint cur = BinaryPrimitives.ReadUInt32LittleEndian(sector[0x1C..]);
        if (cur == (uint)hiddenSectors) return false;
        BinaryPrimitives.WriteUInt32LittleEndian(sector[0x1C..], (uint)hiddenSectors);
        return true;
    }

    /// <summary>Saca de los tramos el primer sector (el de arranque) para escribirlo al final. Los tramos vienen ordenados.</summary>
    public static List<CloneExtent> WithoutFirstSector(IReadOnlyList<CloneExtent> extents, long srcStart, int sectorSize)
    {
        var res = new List<CloneExtent>(extents.Count);
        foreach (var e in extents)
        {
            long a = e.SrcPos, b = e.SrcPos + e.Length;
            long bootEnd = srcStart + sectorSize;
            if (b <= bootEnd && a >= srcStart) continue;                  // todo el tramo es el sector de arranque
            if (a < bootEnd && b > srcStart)                               // lo solapa: se recorta el principio
            {
                long cut = bootEnd - a;
                if (cut > 0 && cut < e.Length) { res.Add(new CloneExtent(e.SrcPos + cut, e.DstPos + cut, e.Length - cut)); continue; }
            }
            res.Add(e);
        }
        return res;
    }
}
