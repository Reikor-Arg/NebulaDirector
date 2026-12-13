// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Zfs;

namespace NebulaDirector.App.Consola.Comandos;

/// <summary>zfs status: si OpenZFS está instalado y qué pools hay.</summary>
internal static class ZfsEstado
{
    public static int Ejecutar(Servicios s, ComandoZfsEstado c, CancellationToken ct)
    {
        if (c.Ayuda) { Console.WriteLine(Textos.T("zfs.cli.ayuda")); return 0; }
        DiskText t = (k, a) => Textos.T(k, a);
        var inst = ZfsInstaller.CreateDefault(t);
        return Ejecutar(inst.GetState(), inst.Info(), ZpoolCli.CreateDefault(t), Console.Out, Console.Error);
    }

    internal static int Ejecutar(ZfsInstallState estado, ZfsInstallInfo info, ZpoolCli zfs, TextWriter o, TextWriter e)
    {
        if (estado == ZfsInstallState.NotInstalled) { o.WriteLine(Textos.T("zfs.cli.estado.noinstalado")); return 0; }
        o.WriteLine(Textos.T(estado == ZfsInstallState.NeedsReboot ? "zfs.cli.estado.reinicio" : "zfs.cli.estado.instalado", info.Version ?? "?", info.InstallLocation ?? "?"));
        try
        {
            var pools = zfs.ListPools();
            if (pools.Count == 0) { o.WriteLine(Textos.T("zfs.cli.estado.sinpools")); return 0; }
            foreach (var p in pools)
            {
                o.WriteLine(Textos.T("zfs.cli.estado.pool", p.Name, p.Health, Formato.Bytes(p.SizeBytes), Formato.Bytes(p.AllocatedBytes),
                    p.Layout is { } l ? l.ToString().ToLowerInvariant() : "-", string.Join(", ", p.Vdevs)));
                var st = zfs.GetStatus(p.Name);
                if (st.Scan.Kind != ZpoolScanKind.None) o.WriteLine(Textos.T("zfs.cli.estado.scan", st.Scan.Raw));
                if (st.RemoveText is not null) o.WriteLine(Textos.T("zfs.cli.estado.remove", st.RemoveText));
            }
            return 0;
        }
        catch (InvalidOperationException ex) { e.WriteLine(ex.Message); return 2; }
    }
}
