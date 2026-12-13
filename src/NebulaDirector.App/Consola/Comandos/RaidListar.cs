// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Raid;

namespace NebulaDirector.App.Consola.Comandos;

/// <summary>raid list: pools de Espacios de almacenamiento con sus discos virtuales, y los discos dinámicos.</summary>
internal static class RaidListar
{
    public static int Ejecutar(Servicios s, ComandoRaidListar c, CancellationToken ct)
    {
        if (c.Ayuda) { Console.WriteLine(Textos.T("raid.cli.ayuda")); return 0; }
        return Ejecutar(StorageSpaces.CreateDefault((k, a) => Textos.T(k, a)), new LayoutReader(), Console.Out, Console.Error);
    }

    /// <summary>Separado para probarlo con fakes.</summary>
    internal static int Ejecutar(IStorageSpaces espacios, IDiskLayout layout, TextWriter o, TextWriter e)
    {
        IReadOnlyList<StoragePoolInfo> pools;
        IReadOnlyList<DiskView> dinamicos;
        try
        {
            pools = espacios.ListPools();
            dinamicos = layout.Read().Where(d => d.Marks.HasFlag(LayoutMarks.Dynamic)).ToList();
        }
        catch (Exception ex) when (ex is IOException or System.Management.ManagementException or UnauthorizedAccessException)
        {
            e.WriteLine(Textos.T("raid.cli.err.leer", ex.Message));
            return 2;
        }

        foreach (var p in pools)
        {
            o.WriteLine(Textos.T("raid.cli.pool", p.Name, Formato.Bytes(p.SizeBytes), Formato.Bytes(p.AllocatedBytes),
                string.Join(", ", p.DiskNumbers)));
            foreach (var v in p.VirtualDisks ?? Array.Empty<VirtualDiskInfo>())
                o.WriteLine(Textos.T("raid.cli.vdisk", v.Name, Textos.T(Clave(v.Resiliency, v.DataCopies)), Formato.Bytes(v.SizeBytes),
                    Formato.Bytes(v.FootprintBytes), Textos.T(v.Thin ? "raid.cli.thin" : "raid.cli.fijo"), v.Health, v.Operational,
                    v.DiskNumber?.ToString() ?? "-"));
        }
        foreach (var dv in dinamicos)
        {
            var d = dv.Disk;
            o.WriteLine(Textos.T("raid.cli.dinamico", d.Number, d.Model, Formato.Bytes(d.SizeBytes)));
            foreach (var p in dv.Partitions)
                o.WriteLine(Textos.T("raid.cli.dinamico.vol", p.Info.DriveLetter is { Length: > 0 } l ? l + ":" : "-",
                    p.Label ?? "", p.Info.FileSystem ?? "", Formato.Bytes(p.Info.Length)));
        }
        if (pools.Count == 0 && dinamicos.Count == 0) o.WriteLine(Textos.T("raid.cli.nada"));
        return 0;
    }

    internal static string Clave(ResiliencyKind k, int copies) => (k, copies) switch
    {
        (ResiliencyKind.Simple, _) => "raid.tipo.simple",
        (ResiliencyKind.Mirror, 2) => "raid.tipo.espejo",
        (ResiliencyKind.Mirror, _) => "raid.tipo.espejo3",
        (ResiliencyKind.Parity, <= 2) => "raid.tipo.paridad",
        _ => "raid.tipo.paridad2",
    };
}
