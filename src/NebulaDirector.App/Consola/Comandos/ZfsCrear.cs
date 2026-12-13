// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Zfs;

namespace NebulaDirector.App.Consola.Comandos;

/// <summary>zfs create: pool nuevo sobre particiones. Borra lo que haya en ellas: pide BORRAR y la serie de cada disco.</summary>
internal static class ZfsCrear
{
    public static int Ejecutar(Servicios s, ComandoZfsCrear c, CancellationToken ct)
    {
        DiskText t = (k, a) => Textos.T(k, a);
        return Ejecutar(s.Discos, new LayoutReader(), ZpoolCli.CreateDefault(t), ZfsInstaller.CreateDefault(t).GetState, c, Console.Out, Console.Error, ct, EsperarLetra);
    }

    /// <summary>Separado para probarlo con fakes. Código de salida: 0 = OK, 2 = rechazado o abortado. <paramref name="layout"/> da las marcas (sistema, pagefile, BitLocker, miembros de ZFS/Espacio/dinámicos).</summary>
    internal static int Ejecutar(IDiskEnumerator discos, IDiskLayout layout, IZfs zfs, Func<ZfsInstallState> estado, ComandoZfsCrear c, TextWriter o, TextWriter e, CancellationToken ct, Func<char, bool>? letraLista = null)
    {
        try
        {
            if (estado() != ZfsInstallState.Installed) { e.WriteLine(Textos.T("zfs.cli.noinstalado")); return 2; }
            var todos = discos.GetDisks();
            var vistas = layout.Read();
            var targets = new List<VdevTarget>();
            var usados = new List<DiskInfo>();
            foreach (var (nd, np) in c.Miembros)
            {
                var d = todos.FirstOrDefault(x => x.Number == nd);
                if (d is null) { e.WriteLine(Textos.T("zfs.cli.noexiste.disco", nd)); return 2; }
                var p = d.Partitions.FirstOrDefault(x => x.Number == np);
                if (p is null) { e.WriteLine(Textos.T("zfs.cli.noexiste.part", nd, np)); return 2; }
                if (d.IsBoot || d.IsSystem) { e.WriteLine(Textos.T("zfs.cli.sistema", nd)); return 2; }
                var dv = vistas.FirstOrDefault(x => x.Disk.Number == nd);
                var pv = dv?.Partitions.FirstOrDefault(x => x.Info.Number == np);
                if (dv is null || pv is null) { e.WriteLine(Textos.T("zfs.cli.noexiste.part", nd, np)); return 2; }
                if (Rechazo(dv, pv) is { } clave) { e.WriteLine(Textos.T(clave, nd, np)); return 2; }
                if (p.GptId is not { } g) { e.WriteLine(Textos.T("zfs.cli.singpt", nd, np)); return 2; }
                targets.Add(new VdevTarget(d, g));
                if (!usados.Any(x => x.Number == d.Number)) usados.Add(d);
                o.WriteLine(Textos.T("zfs.cli.plan.miembro", nd, np, d.Model, Formato.Bytes(p.Length), p.FileSystem ?? "-"));
            }
            o.WriteLine(Textos.T("zfs.cli.plan.crear", c.Pool, c.Layout.ToString().ToLowerInvariant(), targets.Count, c.Letra?.ToString() ?? "-"));
            if (c.Layout == ZpoolLayout.Stripe && targets.Count > 1) o.WriteLine(Textos.T("zfs.cli.plan.sinredundancia"));
            o.WriteLine(Textos.T("zfs.cli.plan.borra"));

            if (c.Confirmar is not ("BORRAR" or "ERASE") || c.Series.Count == 0) { e.WriteLine(Textos.T("zfs.cli.err.confirm")); return 2; }
            if (!SeriesCubren(usados, c.Series, e)) return 2;

            zfs.CreateAsync(new ZpoolSpec(c.Pool, c.Layout, targets, true, 12, c.Letra), ct).GetAwaiter().GetResult();
            o.WriteLine(Textos.T("zfs.cli.creado", c.Pool));
            // zpool devuelve 0 aunque Windows no llegue a montar la letra (Server 2019 tras particionar discos con OpenZFS ya instalado: la letra existe pero
            // sin sistema de archivos hasta reiniciar). Se comprueba y se avisa; no cambia el código de salida porque el pool sí quedó creado.
            if (c.Letra is { } l && letraLista is not null && !letraLista(l)) o.WriteLine(Textos.T("zfs.cli.letra.nomonta", c.Pool, char.ToUpperInvariant(l)));
            return 0;
        }
        catch (InvalidOperationException ex) { e.WriteLine(ex.Message); return 2; }
    }

    /// <summary>Espera hasta 20 s a que la letra se pueda abrir como carpeta (el volumen ZFS tarda en aparecer).</summary>
    internal static bool EsperarLetra(char letra)
    {
        var raiz = char.ToUpperInvariant(letra) + @":\";
        for (var i = 0; i < 20; i++)
        {
            if (Directory.Exists(raiz)) return true;
            Thread.Sleep(1000);
        }
        return Directory.Exists(raiz);
    }

    /// <summary>Clave del texto por la que una partición no puede ser miembro de un pool nuevo, o null si sirve. Las mismas reglas que la ventana (EstadoRaid).</summary>
    internal static string? Rechazo(DiskView dv, PartitionView p)
    {
        var d = dv.Disk;
        if (d.IsBoot || d.IsSystem || dv.Marks.HasFlag(LayoutMarks.System) || p.Marks.HasFlag(LayoutMarks.System)) return "zfs.cli.marca.sistema";
        if (dv.Marks.HasFlag(LayoutMarks.Dynamic) || p.Marks.HasFlag(LayoutMarks.Dynamic)) return "zfs.cli.marca.dinamico";
        if (dv.Marks.HasFlag(LayoutMarks.PoolMember) || p.Marks.HasFlag(LayoutMarks.PoolMember)) return "zfs.cli.marca.pool";
        if (dv.Marks.HasFlag(LayoutMarks.ZfsMember) || p.Marks.HasFlag(LayoutMarks.ZfsMember)) return "zfs.cli.marca.zfs";
        if (p.Marks.HasFlag(LayoutMarks.BitLocker)) return "zfs.cli.marca.bitlocker";
        if (p.Kind is PartitionKind.Efi or PartitionKind.Msr or PartitionKind.Recovery or PartitionKind.System or PartitionKind.Unknown) return "zfs.cli.marca.reservada";
        return null;
    }

    /// <summary>Cada disco tiene que estar confirmado por su serie (o UniqueId si no tiene). Si falta uno, dice cuál y qué pasar.</summary>
    internal static bool SeriesCubren(IEnumerable<DiskInfo> discos, IReadOnlyList<string> series, TextWriter e)
    {
        foreach (var d in discos)
        {
            if (series.Any(s => SerieDestino.Coincide(d, s))) continue;
            e.WriteLine(Textos.T("cli.err.serie", d.Number, d.Model, Formato.Bytes(d.SizeBytes), SerieDestino.Esperada(d) ?? "-",
                Textos.T(SerieDestino.UsaUniqueId(d) ? "cli.err.serie.uid" : "cli.err.serie.serial"), string.Join(",", series)));
            return false;
        }
        return true;
    }
}
