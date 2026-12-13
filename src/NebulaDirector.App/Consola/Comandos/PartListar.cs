// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;

namespace NebulaDirector.App.Consola.Comandos;

internal static class PartListar
{
    public static int Ejecutar(Servicios s, ComandoPartListar c, CancellationToken ct)
    {
        if (c.Ayuda) { Console.WriteLine(Textos.T("discos.cli.ayuda")); return 0; }
        return Escribir(new LayoutReader().Read(), Console.Out);
    }

    public static string Marcas(LayoutMarks m)
    {
        var l = new List<string>();
        if (m.HasFlag(LayoutMarks.System)) l.Add(Textos.T("discos.marca.sistema"));
        if (m.HasFlag(LayoutMarks.Dynamic)) l.Add(Textos.T("discos.marca.dinamico"));
        if (m.HasFlag(LayoutMarks.PoolMember)) l.Add(Textos.T("discos.marca.pool"));
        if (m.HasFlag(LayoutMarks.ZfsMember)) l.Add(Textos.T("discos.marca.zfs"));
        if (m.HasFlag(LayoutMarks.BitLocker)) l.Add(Textos.T("discos.marca.bitlocker"));
        return l.Count == 0 ? "" : " [" + string.Join(", ", l) + "]";
    }

    public static int Escribir(IReadOnlyList<DiskView> discos, TextWriter o)
    {
        foreach (var dv in discos)
        {
            var d = dv.Disk;
            o.WriteLine(Textos.T("discos.cli.lista.disco", d.Number, d.Model, Formato.Bytes(d.SizeBytes), d.Style.ToString().ToUpperInvariant(),
                SerieDestino.Esperada(d) ?? "-", Marcas(dv.Marks)));
            if (dv.Partitions.Count == 0 && dv.Unallocated.Count == 0) o.WriteLine(Textos.T("discos.cli.lista.vacio"));
            // Particiones y huecos en orden de offset.
            var filas = dv.Partitions.Select(p => (p.Info.Offset, Texto: Textos.T("discos.cli.lista.part", p.Info.Number, p.Info.Offset,
                              Formato.Bytes(p.Info.Length), p.Kind, p.Info.FileSystem ?? "RAW", p.Info.DriveLetter is { Length: > 0 } l ? l + ":" : "-",
                              p.Label ?? "-", p.UsedBytes is { } u ? Formato.Bytes(u) : "-", Marcas(p.Marks))))
                .Concat(dv.Unallocated.Select(u => (u.Offset, Texto: Textos.T("discos.cli.lista.libre", u.Offset, Formato.Bytes(u.Length)))))
                .OrderBy(x => x.Offset);
            foreach (var f in filas) o.WriteLine(f.Texto);
        }
        return 0;
    }
}
