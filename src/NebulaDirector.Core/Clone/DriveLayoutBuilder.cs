// SPDX-License-Identifier: GPL-3.0-or-later
using System.Buffers.Binary;
using System.Text;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.Core.Clone;

/// <summary>
/// Arma el buffer de DRIVE_LAYOUT_INFORMATION_EX para IOCTL_DISK_SET_DRIVE_LAYOUT_EX. Código puro (se prueba sin admin).
/// Cabecera de 48 bytes (estilo, cantidad, unión de 40) + PARTITION_INFORMATION_EX de 144 bytes cada una.
/// </summary>
public static class DriveLayoutBuilder
{
    public const int HeaderSize = 48;
    public const int EntrySize = 144;
    private const ulong GptRecoveryAttributes = 0x8000000000000001UL;

    /// <summary>Índice (en plan.Partitions) de la partición activa en MBR; -1 si no hay.</summary>
    public static int ActiveIndex(ClonePlan plan)
    {
        if (plan.TargetStyle != PartitionStyleKind.Mbr) return -1;
        var parts = plan.Partitions;
        int i = IndexWhere(parts, p => p.Method == ClonePlanner.MethodNew);
        if (i >= 0) return i;
        i = IndexWhere(parts, p => p.Source.IsActive);
        if (i >= 0) return i;
        // MBR sin partición activa y sin "System Reserved": la que tiene Windows no se sabe acá; la primera NTFS.
        return IndexWhere(parts, p => ClonePlanner.IsMountedNtfs(p.Source));
    }

    /// <summary>Índice de la partición EFI del Destino GPT; -1 si no hay.</summary>
    public static int EfiIndex(ClonePlan plan)
    {
        if (plan.TargetStyle != PartitionStyleKind.Gpt) return -1;
        return IndexWhere(plan.Partitions, p => p.Source.GptType == ClonePlanner.GptEfi);
    }

    private static int IndexWhere(IReadOnlyList<PlannedPartition> l, Func<PlannedPartition, bool> f)
    {
        for (int i = 0; i < l.Count; i++) if (f(l[i])) return i;
        return -1;
    }

    public static Guid GptTypeFor(PlannedPartition p)
    {
        if (p.Source.GptType is Guid g) return g;
        return p.Source.MbrType switch
        {
            0x27 => ClonePlanner.GptRecovery,
            0xEF => ClonePlanner.GptEfi,
            _ => ClonePlanner.GptBasicData,
        };
    }

    public static byte MbrTypeFor(PlannedPartition p)
    {
        if (p.Method == ClonePlanner.MethodNew) return 0x07;
        if (p.Source.MbrType is byte b) return b;
        if (p.Source.GptType == ClonePlanner.GptRecovery) return 0x27;
        if (string.Equals(p.Source.FileSystem, "FAT32", StringComparison.OrdinalIgnoreCase)) return 0x0C;
        if (string.Equals(p.Source.FileSystem, "FAT", StringComparison.OrdinalIgnoreCase)) return 0x06;
        return 0x07;
    }

    public static string GptNameFor(PlannedPartition p)
    {
        var t = GptTypeFor(p);
        if (t == ClonePlanner.GptEfi) return "EFI system partition";
        if (t == ClonePlanner.GptMsr) return "Microsoft reserved partition";
        if (t == ClonePlanner.GptRecovery) return "Windows recovery environment";
        return "Basic data partition";
    }

    /// <summary>Offsets de las particiones (largo mayor que 0) de un DRIVE_LAYOUT_INFORMATION_EX leído del disco, en orden.</summary>
    public static List<long> ReadOffsets(byte[] buf, int returned)
    {
        var res = new List<long>();
        if (returned < HeaderSize) return res;
        long count = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(4));
        for (long i = 0; i < count; i++)
        {
            long pos = HeaderSize + i * EntrySize;
            if (pos + EntrySize > Math.Min(returned, buf.Length)) break;
            var e = buf.AsSpan((int)pos, EntrySize);
            if (BinaryPrimitives.ReadInt64LittleEndian(e[16..]) > 0) res.Add(BinaryPrimitives.ReadInt64LittleEndian(e[8..]));
        }
        return res;
    }

    /// <summary>Compara los offsets del plan con los del layout leído. Devuelve null si coinciden, o un mensaje con esperado vs real.</summary>
    public static string? VerifyOffsets(ClonePlan plan, byte[] buf, int returned)
    {
        var expected = plan.Partitions.Select(p => p.NewOffset).OrderBy(x => x).ToList();
        var actual = ReadOffsets(buf, returned).OrderBy(x => x).ToList();
        if (expected.SequenceEqual(actual)) return null;
        return $"El layout escrito en el Destino no coincide con el plan. Offsets esperados: [{string.Join(", ", expected)}]; offsets reales: [{string.Join(", ", actual)}].";
    }

    /// <summary>Buffer de layout MBR. Siempre múltiplo de 4 entradas (lo exige el IOCTL).</summary>
    public static byte[] BuildMbr(ClonePlan plan, uint signature)
    {
        int ss = plan.Destination.LogicalSectorSize;
        int count = (plan.Partitions.Count + 3) / 4 * 4;
        var buf = new byte[HeaderSize + count * EntrySize];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0), 0);          // PARTITION_STYLE_MBR
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4), (uint)count);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8), signature);
        int active = ActiveIndex(plan);
        for (int i = 0; i < count; i++)
        {
            var e = buf.AsSpan(HeaderSize + i * EntrySize, EntrySize);
            BinaryPrimitives.WriteUInt32LittleEndian(e, 0);                  // estilo MBR
            e[28] = 1;                                                       // RewritePartition
            if (i >= plan.Partitions.Count) continue;                        // entrada vacía
            var p = plan.Partitions[i];
            BinaryPrimitives.WriteInt64LittleEndian(e[8..], p.NewOffset);
            BinaryPrimitives.WriteInt64LittleEndian(e[16..], p.NewLength);
            BinaryPrimitives.WriteUInt32LittleEndian(e[24..], (uint)(i + 1));
            e[32] = MbrTypeFor(p);
            e[33] = (byte)(i == active ? 1 : 0);                             // BootIndicator
            e[34] = 1;                                                       // RecognizedPartition
            BinaryPrimitives.WriteUInt32LittleEndian(e[36..], (uint)(p.NewOffset / ss)); // HiddenSectors
        }
        return buf;
    }

    /// <summary>Buffer de layout GPT con DiskId y GUIDs de partición nuevos. Los límites usables salen del layout recién inicializado.</summary>
    public static byte[] BuildGpt(ClonePlan plan, Guid diskId, long startingUsable, long usableLength, uint maxPartitions, Func<Guid>? newGuid = null)
    {
        newGuid ??= Guid.NewGuid;
        var buf = new byte[HeaderSize + plan.Partitions.Count * EntrySize];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0), 1);          // PARTITION_STYLE_GPT
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4), (uint)plan.Partitions.Count);
        diskId.TryWriteBytes(buf.AsSpan(8));
        BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(24), startingUsable);
        BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(32), usableLength);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(40), maxPartitions);
        for (int i = 0; i < plan.Partitions.Count; i++)
        {
            var p = plan.Partitions[i];
            var e = buf.AsSpan(HeaderSize + i * EntrySize, EntrySize);
            BinaryPrimitives.WriteUInt32LittleEndian(e, 1);                  // estilo GPT
            BinaryPrimitives.WriteInt64LittleEndian(e[8..], p.NewOffset);
            BinaryPrimitives.WriteInt64LittleEndian(e[16..], p.NewLength);
            BinaryPrimitives.WriteUInt32LittleEndian(e[24..], (uint)(i + 1));
            e[28] = 1;                                                       // RewritePartition
            var type = GptTypeFor(p);
            type.TryWriteBytes(e[32..]);
            newGuid().TryWriteBytes(e[48..]);
            ulong attr = type == ClonePlanner.GptRecovery ? GptRecoveryAttributes : 0;
            BinaryPrimitives.WriteUInt64LittleEndian(e[64..], attr);
            var name = Encoding.Unicode.GetBytes(GptNameFor(p));
            name.AsSpan(0, Math.Min(name.Length, 70)).CopyTo(e[72..]);       // 36 WCHAR, con terminador
        }
        return buf;
    }
}
