// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Estado;

/// <summary>Cuántos bloques hay de cada estado.</summary>
internal readonly record struct ConteoBloques(long Pendientes, long Ok, long Lentos, long Ilegibles);

/// <summary>
/// Pasa el mapa de bloques de un disco (puede tener millones) a las pocas celdas que se dibujan.
/// Cada celda toma el peor estado de sus bloques: ilegible, lento, leído y, si no se leyó ninguno, pendiente.
/// </summary>
internal static class GrillaSuperficie
{
    public static SurfaceBlockState[] Agregar(IReadOnlyList<SurfaceBlockState> bloques, int celdas)
    {
        int n = bloques.Count;
        if (n == 0 || celdas <= 0) return Array.Empty<SurfaceBlockState>();
        int c = Math.Min(celdas, n);
        var res = new SurfaceBlockState[c];
        for (int i = 0; i < c; i++)
        {
            long a = (long)i * n / c, b = (long)(i + 1) * n / c;
            bool error = false, lento = false, ok = false;
            for (long k = a; k < b; k++)
            {
                switch (bloques[(int)k])
                {
                    case SurfaceBlockState.Error: error = true; break;
                    case SurfaceBlockState.Slow: lento = true; break;
                    case SurfaceBlockState.Ok: ok = true; break;
                }
            }
            res[i] = error ? SurfaceBlockState.Error : lento ? SurfaceBlockState.Slow : ok ? SurfaceBlockState.Ok : SurfaceBlockState.Pending;
        }
        return res;
    }

    /// <summary>
    /// Mapa durante la prueba: el Core entrega el mapa recién al final, así que acá se arma con lo que se sabe:
    /// los primeros <paramref name="hechos"/> bloques ya se leyeron y los ilegibles salen del registro.
    /// </summary>
    public static SurfaceBlockState[] Parcial(long total, long hechos, IReadOnlyCollection<long> ilegibles, int celdas)
    {
        if (total <= 0 || celdas <= 0) return Array.Empty<SurfaceBlockState>();
        int c = (int)Math.Min(celdas, total);
        var malos = ilegibles.OrderBy(x => x).ToArray();
        int p = 0;
        var res = new SurfaceBlockState[c];
        for (int i = 0; i < c; i++)
        {
            long a = (long)i * total / c, b = (long)(i + 1) * total / c;
            while (p < malos.Length && malos[p] < a) p++;
            bool error = p < malos.Length && malos[p] < b;
            res[i] = error ? SurfaceBlockState.Error : hechos > a ? SurfaceBlockState.Ok : SurfaceBlockState.Pending;
        }
        return res;
    }

    public static ConteoBloques Contar(IReadOnlyList<SurfaceBlockState> bloques)
    {
        long p = 0, o = 0, l = 0, e = 0;
        foreach (var s in bloques)
            switch (s) { case SurfaceBlockState.Ok: o++; break; case SurfaceBlockState.Slow: l++; break; case SurfaceBlockState.Error: e++; break; default: p++; break; }
        return new ConteoBloques(p, o, l, e);
    }

    /// <summary>Cantidad de columnas y filas de la grilla para un área en píxeles, con celdas cuadradas de <paramref name="lado"/> (más <paramref name="hueco"/> entre celdas).</summary>
    public static (int Columnas, int Filas) Dimensiones(int ancho, int alto, int lado, int hueco)
    {
        int paso = Math.Max(1, lado + hueco);
        return (Math.Max(1, (ancho + hueco) / paso), Math.Max(1, (alto + hueco) / paso));
    }
}
