// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Estado;

public enum TipoFila { Disco, Particion, SinAsignar }

/// <summary>Una fila de la tabla de discos. Tamaños en bytes; el formato de texto lo pone la vista.</summary>
public sealed record Fila(TipoFila Tipo, ElementoRef Ref, DiskView Disco, PartitionView? Particion, UnallocatedSpace? Libre)
{
    public long Capacidad => Tipo switch { TipoFila.Disco => Disco.Disk.SizeBytes, TipoFila.Particion => Particion!.Info.Length, _ => Libre!.Length };
}

public enum TipoSegmento { Particion, SinAsignar }

/// <summary>Un tramo del mapa de un disco, en orden de posición.</summary>
public sealed record Segmento(TipoSegmento Tipo, ElementoRef Ref, long Offset, long Length, PartitionView? Particion);

public static class Filas
{
    /// <summary>Filas de la tabla: cada disco seguido de sus particiones y huecos, en orden de posición.</summary>
    public static IReadOnlyList<Fila> Construir(IEnumerable<DiskView> discos)
    {
        var filas = new List<Fila>();
        foreach (var d in discos.OrderBy(x => x.Disk.Number))
        {
            filas.Add(new Fila(TipoFila.Disco, new ElementoRef(d.Disk.Number), d, null, null));
            foreach (var s in Segmentos(d))
                filas.Add(s.Particion is { } p
                    ? new Fila(TipoFila.Particion, s.Ref, d, p, null)
                    : new Fila(TipoFila.SinAsignar, s.Ref, d, null, new UnallocatedSpace(s.Offset, s.Length)));
        }
        return filas;
    }

    /// <summary>Particiones y huecos de un disco ordenados por offset (lo que dibuja el Mapa de discos).</summary>
    public static IReadOnlyList<Segmento> Segmentos(DiskView d)
    {
        var l = new List<Segmento>();
        foreach (var p in d.Partitions)
            l.Add(new Segmento(TipoSegmento.Particion, new ElementoRef(d.Disk.Number, p.Info.Number), p.Info.Offset, p.Info.Length, p));
        foreach (var u in d.Unallocated)
            l.Add(new Segmento(TipoSegmento.SinAsignar, new ElementoRef(d.Disk.Number, null, u.Offset), u.Offset, u.Length, null));
        return l.OrderBy(x => x.Offset).ToList();
    }
}

/// <summary>Reparto de ancho entre segmentos: proporcional al tamaño pero nunca menor que un mínimo legible.</summary>
public static class Reparto
{
    public static double[] Anchos(IReadOnlyList<long> tamanos, double total, double minimo)
    {
        int n = tamanos.Count;
        var res = new double[n];
        if (n == 0) return res;
        if (minimo * n >= total) { Array.Fill(res, total / n); return res; }   // ni el mínimo entra: parejo
        var fijo = new bool[n];
        while (true)
        {
            double libre = total - fijo.Count(f => f) * minimo;
            double pesos = 0;
            for (int i = 0; i < n; i++) if (!fijo[i]) pesos += Math.Max(tamanos[i], 1);
            bool cambio = false;
            for (int i = 0; i < n; i++)
            {
                if (fijo[i]) { res[i] = minimo; continue; }
                res[i] = libre * Math.Max(tamanos[i], 1) / pesos;
                if (res[i] < minimo) { fijo[i] = true; cambio = true; }
            }
            if (!cambio) break;
        }
        return res;
    }
}
