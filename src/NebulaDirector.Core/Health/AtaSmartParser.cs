// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.Core.Health;

/// <summary>
/// Parser del bloque de atributos SMART ATA (VendorSpecific de MSStorageDriver_FailurePredictData, 512 bytes)
/// y del bloque de umbrales (VendorSpecific de MSStorageDriver_FailurePredictThresholds, mismo formato).
/// Formato: 2 bytes de revisión y hasta 30 entradas de 12 bytes: id, flags (2, little-endian), valor actual,
/// peor valor, crudo (6 bytes, little-endian = 48 bits), reservado. En el bloque de umbrales: id, umbral, 10 reservados.
/// </summary>
internal static class AtaSmartParser
{
    public const int EntrySize = 12;
    public const int FirstEntry = 2;
    public const int MaxEntries = 30;

    /// <summary>Atributos del bloque. Si hay <paramref name="thresholds"/>, completa el umbral de cada id (0 si no figura).</summary>
    public static IReadOnlyList<SmartAttribute> Parse(byte[]? block, byte[]? thresholds = null, bool english = false)
    {
        var list = new List<SmartAttribute>();
        if (block is null) return list;
        var limits = ParseThresholds(thresholds);
        for (int n = 0, i = FirstEntry; n < MaxEntries && i + EntrySize <= block.Length; n++, i += EntrySize)
        {
            int id = block[i];
            if (id == 0) continue;
            int flags = block[i + 1] | (block[i + 2] << 8);
            long raw = 0;
            for (int b = 5; b >= 0; b--) raw = (raw << 8) | block[i + 5 + b];
            limits.TryGetValue(id, out var limit);
            list.Add(new SmartAttribute(id, SmartNames.Get(id, english), block[i + 3], block[i + 4], limit, raw, flags));
        }
        return list;
    }

    public static Dictionary<int, int> ParseThresholds(byte[]? block)
    {
        var map = new Dictionary<int, int>();
        if (block is null) return map;
        for (int n = 0, i = FirstEntry; n < MaxEntries && i + EntrySize <= block.Length; n++, i += EntrySize)
            if (block[i] != 0) map[block[i]] = block[i + 1];
        return map;
    }

    /// <summary>Vuelca a <see cref="SmartData"/> los atributos que usa el clasificador (los 32 bits bajos del crudo).</summary>
    public static void ApplyTo(IEnumerable<SmartAttribute> attributes, SmartData data)
    {
        foreach (var a in attributes)
            switch (a.Id)
            {
                case 5: data.Reallocated = a.Raw & 0xFFFFFFFF; break;
                case 187: data.ReportedUncorrectable = a.Raw & 0xFFFFFFFF; break;
                case 197: data.Pending = a.Raw & 0xFFFFFFFF; break;
                case 198: data.Uncorrectable = a.Raw & 0xFFFFFFFF; break;
            }
    }
}
