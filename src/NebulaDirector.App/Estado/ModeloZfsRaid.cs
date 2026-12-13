// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Ventana;
using NebulaDirector.App.Ventana.Controles;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Estado;

/// <summary>Lo que muestra la vista ZFS / RAID, ya leído. Cada fuente puede fallar sola: su error queda en su campo y las demás se muestran.</summary>
internal sealed record ModeloZfsRaid(
    ZfsInstallState? Zfs, IReadOnlyList<ZpoolInfo> PoolsZfs, string? ErrorZfs,
    IReadOnlyList<StoragePoolInfo> Espacios, string? ErrorEspacios,
    IReadOnlyList<DiskView> Dinamicos, bool? DinamicosSoportados)
{
    public static ModeloZfsRaid Vacio { get; } = new(null, Array.Empty<ZpoolInfo>(), null, Array.Empty<StoragePoolInfo>(), null, Array.Empty<DiskView>(), null);

    /// <summary>Lee todo (bloquea: va en un hilo aparte). Si falta un servicio, esa parte queda vacía sin error.</summary>
    public static ModeloZfsRaid Leer(Servicios s, IReadOnlyList<DiskView> discos)
    {
        ZfsInstallState? zfs = null; var pools = (IReadOnlyList<ZpoolInfo>)Array.Empty<ZpoolInfo>(); string? errZfs = null;
        if (!s.ZfsSoportado) errZfs = Textos.T("zfs.err.version");
        else try
        {
            zfs = s.ZfsInstalador?.GetState();
            if (zfs == ZfsInstallState.Installed && s.Zfs is not null) pools = s.Zfs.ListPools();
        }
        catch (Exception e) { errZfs = e.Message; }

        var espacios = (IReadOnlyList<StoragePoolInfo>)Array.Empty<StoragePoolInfo>(); string? errEsp = null;
        try { if (s.Espacios is not null) espacios = s.Espacios.ListPools(); }
        catch (Exception e) { errEsp = e.Message; }

        bool? soportado = s.Dinamicos is null ? null : s.Dinamicos.Supported(s.Edicion?.Invoke() ?? WindowsEditionKind.Other);
        return new ModeloZfsRaid(zfs, pools, errZfs, espacios, errEsp, discos.Where(d => d.Marks.HasFlag(LayoutMarks.Dynamic)).ToList(), soportado);
    }

    // ---------- filas de las tres tablas ----------

    public static Color ColorZfs(string salud) => salud.ToUpperInvariant() switch
    {
        "ONLINE" => ColoresEstado.Bueno, "DEGRADED" => ColoresEstado.Precaucion, _ => ColoresEstado.Malo,
    };

    public static Color ColorEspacio(string salud) => salud.ToUpperInvariant() switch
    {
        "HEALTHY" or "OK" => ColoresEstado.Bueno, "WARNING" => ColoresEstado.Precaucion, _ => ColoresEstado.Malo,
    };

    public static string TextoLayout(ZpoolLayout? l) => l is { } v ? Textos.T("ui.zfsraid.layout." + v.ToString().ToLowerInvariant()) : "-";

    private static readonly System.Text.RegularExpressions.Regex VdevRx = new(@"Harddisk(\d+)Partition(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>"Harddisk7Partition1" se muestra como "Disco 7, partición 1"; lo que no tenga esa forma se deja como viene.</summary>
    public static string NombreMiembro(string vdev) =>
        VdevRx.Match(vdev) is { Success: true } m ? Textos.T("ui.zfsraid.miembro", m.Groups[1].Value, m.Groups[2].Value) : vdev;

    public IReadOnlyList<CeldaSimple[]> FilasZfs() => PoolsZfs.Select(p => new[]
    {
        new CeldaSimple(p.Name, null, true), new CeldaSimple(p.Health, ColorZfs(p.Health), true), new CeldaSimple(Formato.Bytes(p.SizeBytes)),
        new CeldaSimple(Formato.Bytes(p.AllocatedBytes)), new CeldaSimple(TextoLayout(p.Layout)), new CeldaSimple(string.Join(", ", p.Vdevs.Select(NombreMiembro)), Tema.TextoSuave),
    }).ToList();

    public IReadOnlyList<CeldaSimple[]> FilasEspacios()
    {
        var filas = new List<CeldaSimple[]>();
        foreach (var p in Espacios)
        {
            var discos = string.Join(", ", p.DiskNumbers);
            if (p.VirtualDisks is not { Count: > 0 })
            {
                filas.Add(new[] { new CeldaSimple(p.Name, null, true), new CeldaSimple("-"), new CeldaSimple("-"), new CeldaSimple("-"),
                    new CeldaSimple(Formato.Bytes(p.SizeBytes)), new CeldaSimple(Formato.Bytes(p.AllocatedBytes)), new CeldaSimple(discos, Tema.TextoSuave) });
                continue;
            }
            foreach (var v in p.VirtualDisks)
            {
                var col = ColorEspacio(v.Health);
                filas.Add(new[]
                {
                    new CeldaSimple(p.Name, null, true), new CeldaSimple(v.Name), new CeldaSimple(Textos.T(PlanesRaid.Clave(v.Resiliency, v.DataCopies))),
                    new CeldaSimple(v.Health + (string.Equals(v.Operational, "OK", StringComparison.OrdinalIgnoreCase) ? "" : " / " + v.Operational), col, true),
                    new CeldaSimple(Formato.Bytes(v.SizeBytes)), new CeldaSimple(Formato.Bytes(v.FootprintBytes)), new CeldaSimple(discos, Tema.TextoSuave),
                });
            }
        }
        return filas;
    }

    public IReadOnlyList<CeldaSimple[]> FilasDinamicos()
    {
        var filas = new List<CeldaSimple[]>();
        foreach (var dv in Dinamicos)
        {
            if (dv.Partitions.Count == 0)
                filas.Add(new[] { new CeldaSimple(dv.Disk.Number.ToString(), null, true), new CeldaSimple(dv.Disk.Model), new CeldaSimple("-"), new CeldaSimple("-"), new CeldaSimple("-"), new CeldaSimple(Formato.Bytes(dv.Disk.SizeBytes)) });
            foreach (var p in dv.Partitions)
                filas.Add(new[]
                {
                    new CeldaSimple(dv.Disk.Number.ToString(), null, true), new CeldaSimple(dv.Disk.Model),
                    new CeldaSimple(string.IsNullOrEmpty(p.Info.DriveLetter) ? "-" : Descripciones.Letra(p.Info.DriveLetter!)),
                    new CeldaSimple(p.Info.FileSystem ?? "-"), new CeldaSimple(string.IsNullOrEmpty(p.Label) ? "-" : p.Label), new CeldaSimple(Formato.Bytes(p.Info.Length)),
                });
        }
        return filas;
    }

}
