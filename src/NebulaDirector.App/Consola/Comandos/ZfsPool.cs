// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.RegularExpressions;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Zfs;
using LogLevel = NebulaDirector.Core.Contracts.LogLevel;

namespace NebulaDirector.App.Consola.Comandos;

/// <summary>Progreso de scrub: una línea por cada cambio de porcentaje entero.</summary>
internal sealed class ProgresoScrub : IProgressSink
{
    private readonly TextWriter _o; private int _ultimo = -1;
    public ProgresoScrub(TextWriter o) { _o = o; }
    public void Report(ProgressInfo p)
    {
        var pct = p.BytesTotal == 0 ? 0 : (int)(p.BytesDone * 100 / p.BytesTotal);
        if (pct == _ultimo) return;
        _ultimo = pct;
        _o.WriteLine($"{p.Phase} {p.CurrentItem}: {pct}%");
    }
    public void Log(LogLevel level, string message) => _o.WriteLine($"[{level}] {message}");
}

/// <summary>zfs scrub, export, import y destroy.</summary>
internal static partial class ZfsPool
{
    [GeneratedRegex(@"Harddisk(\d+)Partition(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex VdevRx();

    public static int Ejecutar(Servicios s, ComandoZfsPool c, CancellationToken ct)
    {
        DiskText t = (k, a) => Textos.T(k, a);
        var zfs = ZpoolCli.CreateDefault(t);
        return Ejecutar(s.Discos, zfs, ZfsInstaller.CreateDefault(t).GetState, c, Console.Out, Console.Error, ct);
    }

    /// <summary>Separado para probarlo con fakes. Código de salida: 0 = OK, 2 = rechazado o abortado.</summary>
    internal static int Ejecutar(IDiskEnumerator discos, ZpoolCli zfs, Func<ZfsInstallState> estado, ComandoZfsPool c, TextWriter o, TextWriter e, CancellationToken ct)
    {
        try
        {
            if (estado() != ZfsInstallState.Installed) { e.WriteLine(Textos.T("zfs.cli.noinstalado")); return 2; }
            switch (c.Sub)
            {
                case "scrub":
                    o.WriteLine(Textos.T("zfs.cli.scrub.empieza", c.Pool!));
                    zfs.ScrubAsync(c.Pool!, new ProgresoScrub(o), ct).GetAwaiter().GetResult();
                    o.WriteLine(Textos.T("zfs.cli.scrub.listo", c.Pool!));
                    return 0;
                case "export":
                    zfs.ExportAsync(c.Pool!, ct).GetAwaiter().GetResult();
                    o.WriteLine(Textos.T("zfs.cli.exportado", c.Pool!));
                    return 0;
                case "import":
                    if (c.Pool is null) return Listar(zfs, o);
                    zfs.ImportAsync(c.Pool, ct).GetAwaiter().GetResult();
                    o.WriteLine(Textos.T("zfs.cli.importado", c.Pool));
                    return 0;
                case "destroy":
                    return Destruir(discos, zfs, c, o, e, ct);
            }
            return 2;
        }
        catch (InvalidOperationException ex) { e.WriteLine(ex.Message); return 2; }
    }

    private static int Listar(ZpoolCli zfs, TextWriter o)
    {
        var l = zfs.DiscoverImportable();
        if (l.Count == 0) { o.WriteLine(Textos.T("zfs.cli.import.ninguno")); return 0; }
        foreach (var p in l) o.WriteLine(Textos.T("zfs.cli.import.item", p.Name, p.Id, p.State, string.Join(", ", p.Vdevs)));
        return 0;
    }

    /// <summary>Borra el pool. Exige BORRAR y la serie de cada disco que tenga un vdev del pool.</summary>
    private static int Destruir(IDiskEnumerator discos, ZpoolCli zfs, ComandoZfsPool c, TextWriter o, TextWriter e, CancellationToken ct)
    {
        var info = zfs.ListPools().FirstOrDefault(p => string.Equals(p.Name, c.Pool, StringComparison.Ordinal));
        if (info is null) { e.WriteLine(Textos.T("zfs.cli.nopool", c.Pool!)); return 2; }
        var todos = discos.GetDisks();
        var miembros = new List<DiskInfo>();
        foreach (var v in info.Vdevs)
        {
            var m = VdevRx().Match(v);
            var d = m.Success ? todos.FirstOrDefault(x => x.Number == int.Parse(m.Groups[1].Value)) : null;
            if (d is null) { e.WriteLine(Textos.T("zfs.cli.vdev.desconocido", v)); return 2; }
            if (!miembros.Any(x => x.Number == d.Number)) miembros.Add(d);
        }
        o.WriteLine(Textos.T("zfs.cli.plan.destruir", info.Name, string.Join(", ", miembros.Select(d => $"{d.Number} ({d.Model})"))));
        if (c.Confirmar is not ("BORRAR" or "ERASE") || c.Series is not { Count: > 0 }) { e.WriteLine(Textos.T("zfs.cli.err.confirm")); return 2; }
        if (!ZfsCrear.SeriesCubren(miembros, c.Series, e)) return 2;
        zfs.DestroyAsync(info.Name, ct).GetAwaiter().GetResult();
        o.WriteLine(Textos.T("zfs.cli.destruido", info.Name));
        return 0;
    }
}
