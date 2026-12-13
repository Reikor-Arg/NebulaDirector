// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.RegularExpressions;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Estado;

/// <summary>Los discos que tienen un vdev de un pool ZFS (los vdevs se llaman <c>HarddiskNPartitionM</c>). Para pedir la serie de cada uno antes de destruirlo.</summary>
internal static partial class DiscosDePool
{
    [GeneratedRegex(@"Harddisk(\d+)Partition(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex VdevRx();

    /// <summary>Un disco por cada número, sin repetir. Si algún vdev no se puede asociar a un disco, devuelve null y el nombre en <paramref name="desconocido"/> (no se destruye nada a ciegas).</summary>
    public static IReadOnlyList<DiskInfo>? Resolver(IEnumerable<string> vdevs, IReadOnlyList<DiskInfo> todos, out string? desconocido)
    {
        desconocido = null;
        var res = new List<DiskInfo>();
        foreach (var v in vdevs)
        {
            var m = VdevRx().Match(v);
            var d = m.Success && int.TryParse(m.Groups[1].Value, out var n) ? todos.FirstOrDefault(x => x.Number == n) : null;
            if (d is null) { desconocido = v; return null; }
            if (!res.Any(x => x.Number == d.Number)) res.Add(d);
        }
        return res;
    }
}
