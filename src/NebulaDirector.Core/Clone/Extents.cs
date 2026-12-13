// SPDX-License-Identifier: GPL-3.0-or-later
namespace NebulaDirector.Core.Clone;

/// <summary>Tramo a copiar: posición en el Origen, posición en el Destino y largo (todo múltiplo del sector).</summary>
public readonly record struct CloneExtent(long SrcPos, long DstPos, long Length);

/// <summary>Lógica pura del bitmap de clústeres de NTFS (se prueba sin admin).</summary>
public static class BitmapRuns
{
    /// <summary>Tramos [inicio, cantidad] de clústeres usados (bit en 1) dentro de totalClusters.</summary>
    public static List<(long Start, long Count)> FromBitmap(ReadOnlySpan<byte> bitmap, long totalClusters)
    {
        var runs = new List<(long, long)>();
        long runStart = -1;
        long limit = Math.Min(totalClusters, (long)bitmap.Length * 8);
        for (long c = 0; c < limit;)
        {
            byte b = bitmap[(int)(c >> 3)];
            if ((c & 7) == 0 && c + 8 <= limit)
            {
                if (b == 0xFF) { if (runStart < 0) runStart = c; c += 8; continue; }
                if (b == 0x00) { if (runStart >= 0) { runs.Add((runStart, c - runStart)); runStart = -1; } c += 8; continue; }
            }
            bool used = (b & (1 << (int)(c & 7))) != 0;
            if (used) { if (runStart < 0) runStart = c; }
            else if (runStart >= 0) { runs.Add((runStart, c - runStart)); runStart = -1; }
            c++;
        }
        if (runStart >= 0) runs.Add((runStart, limit - runStart));
        return runs;
    }

    /// <summary>
    /// Pasa tramos de clústeres a tramos de bytes, uniendo huecos chicos (copiar unos clústeres libres de más es inofensivo
    /// y evita miles de lecturas diminutas). Cada tramo se limita a maxLen.
    /// </summary>
    public static List<CloneExtent> ToExtents(IEnumerable<(long Start, long Count)> runs, long clusterSize, long dstBase,
                                              long gapMerge = 128 * 1024, long maxLen = 4L * 1024 * 1024)
    {
        var res = new List<CloneExtent>();
        long curStart = -1, curEnd = -1;
        void Flush()
        {
            if (curStart < 0) return;
            for (long p = curStart; p < curEnd; p += maxLen)
                res.Add(new CloneExtent(p, dstBase + p, Math.Min(maxLen, curEnd - p)));
        }
        foreach (var (s, n) in runs)
        {
            long a = s * clusterSize, b = (s + n) * clusterSize;
            if (curStart >= 0 && a - curEnd <= gapMerge) { curEnd = b; continue; }
            Flush();
            curStart = a; curEnd = b;
        }
        Flush();
        return res;
    }
}
