// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Native;
using NebulaDirector.Core.Raid;

namespace NebulaDirector.App.Consola.Comandos;

/// <summary>raid create-space, delete-space y create-dynamic: muestra el plan, exige BORRAR y una serie por disco, y aplica.</summary>
internal static class RaidOp
{
    public static int Ejecutar(Servicios s, ComandoRaidOp c, CancellationToken ct)
    {
        DiskText t = (k, a) => Textos.T(k, a);
        return Ejecutar(StorageSpaces.CreateDefault(t), DynamicDisks.CreateDefault(t),
            s.Discos.GetDisks(), WindowsEdition.Current(), c, Console.Out, Console.Error, ct);
    }

    /// <summary>Separado para probarlo con fakes. Código de salida: 0 = OK, 2 = rechazado o abortado.</summary>
    internal static int Ejecutar(IStorageSpaces espacios, IDynamicDisks dinamicos, IReadOnlyList<DiskInfo> discos, WindowsEditionKind edicion,
                                 ComandoRaidOp c, TextWriter o, TextWriter e, CancellationToken ct)
    {
        try
        {
            switch (c.Sub)
            {
                case "create-space": return CrearEspacio(espacios, discos, c, o, e, ct);
                case "delete-space": return BorrarEspacio(espacios, c, o, e, ct);
                case "create-dynamic": return CrearDinamico(dinamicos, discos, edicion, c, o, e, ct);
                default: e.WriteLine(Textos.T("raid.cli.err.sub", c.Sub)); return 2;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            e.WriteLine(ex.Message);
            return 2;
        }
    }

    private static List<DiskInfo>? Resolver(IReadOnlyList<DiskInfo> todos, IReadOnlyList<int> numeros, TextWriter e)
    {
        var lista = new List<DiskInfo>();
        foreach (var n in numeros)
        {
            var d = todos.FirstOrDefault(x => x.Number == n);
            if (d is null) { e.WriteLine(Textos.T("raid.cli.noexiste.disco", n)); return null; }
            lista.Add(d);
        }
        return lista;
    }

    /// <summary>Una serie (o UniqueId si no tiene serie) por cada disco, y ninguna serie que no sea de esos discos.</summary>
    internal static bool SeriesOk(IReadOnlyList<DiskInfo> discos, IReadOnlyList<string> series, TextWriter e)
    {
        foreach (var d in discos)
            if (!series.Any(s => SerieDestino.Coincide(d, s)))
            {
                e.WriteLine(Textos.T("cli.err.serie", d.Number, d.Model, Formato.Bytes(d.SizeBytes), SerieDestino.Esperada(d) ?? "-",
                    Textos.T(SerieDestino.UsaUniqueId(d) ? "cli.err.serie.uid" : "cli.err.serie.serial"), string.Join(", ", series)));
                return false;
            }
        var sobra = series.FirstOrDefault(s => !discos.Any(d => SerieDestino.Coincide(d, s)));
        if (sobra is not null) { e.WriteLine(Textos.T("raid.cli.err.serie.sobra", sobra)); return false; }
        return true;
    }

    private static int CrearEspacio(IStorageSpaces espacios, IReadOnlyList<DiskInfo> todos, ComandoRaidOp c, TextWriter o, TextWriter e, CancellationToken ct)
    {
        var discos = Resolver(todos, c.Discos, e);
        if (discos is null) return 2;
        var spec = new SpaceSpec(c.Nombre!, c.Tipo!.Value, c.Tamano, c.Delgado);
        var plan = espacios.Plan(spec, discos);
        o.WriteLine(Textos.T("raid.cli.plan", Textos.T("raid.plan.espacio", spec.Name, Textos.T(RaidListar.Clave(spec.Resiliency, plan.DataCopies)), discos.Count,
            Formato.Bytes(plan.SizeBytes), Formato.Bytes(plan.FootprintBytes), Formato.Bytes(plan.UsableBytes))));
        foreach (var w in plan.Warnings) o.WriteLine(Textos.T("raid.cli.plan.aviso", w));
        if (c.Confirmar is not ("BORRAR" or "ERASE")) { e.WriteLine(Textos.T("raid.cli.confirm")); return 2; }
        if (!SeriesOk(discos, c.Series, e)) return 2;
        Action<string> alAviso = m => o.WriteLine(Textos.T("raid.cli.plan.aviso", m));
        var ss = espacios as StorageSpaces;
        if (ss is not null) ss.Notice += alAviso;
        try { espacios.CreateSpaceAsync(spec, discos, ct).GetAwaiter().GetResult(); }
        finally { if (ss is not null) ss.Notice -= alAviso; }
        o.WriteLine(Textos.T("raid.cli.hecho"));
        return 0;
    }

    private static int BorrarEspacio(IStorageSpaces espacios, ComandoRaidOp c, TextWriter o, TextWriter e, CancellationToken ct)
    {
        var pool = espacios.ListPools().FirstOrDefault(p => string.Equals(p.Name, c.Nombre, StringComparison.OrdinalIgnoreCase));
        if (pool is null) { e.WriteLine(Textos.T("raid.cli.noexiste.pool", c.Nombre)); return 2; }
        // Los miembros del pool se confirman con su serie, como cualquier disco que se va a borrar.
        var miembros = (pool.Members ?? Array.Empty<PoolMemberInfo>())
            .Select(m => new DiskInfo(m.DiskNumber, m.Model, m.Serial, m.SizeBytes, 0, 0, PartitionStyleKind.Raw, false, false,
                                      Array.Empty<PartitionInfo>(), m.UniqueId)).ToList();
        o.WriteLine(Textos.T("raid.cli.plan", Textos.T("raid.plan.borrar", pool.Name, miembros.Count, pool.VirtualDisks?.Count ?? 0)));
        o.WriteLine(Textos.T("raid.cli.plan.aviso", Textos.T("raid.aviso.borrar.datos")));
        if (c.Confirmar is not ("BORRAR" or "ERASE")) { e.WriteLine(Textos.T("raid.cli.confirm")); return 2; }
        if (!SeriesOk(miembros, c.Series, e)) return 2;
        espacios.DeleteAsync(pool, ct).GetAwaiter().GetResult();
        o.WriteLine(Textos.T("raid.cli.hecho"));
        return 0;
    }

    private static int CrearDinamico(IDynamicDisks dinamicos, IReadOnlyList<DiskInfo> todos, WindowsEditionKind edicion, ComandoRaidOp c,
                                     TextWriter o, TextWriter e, CancellationToken ct)
    {
        var discos = Resolver(todos, c.Discos, e);
        if (discos is null) return 2;
        var kind = c.Dinamico!.Value;
        var plan = dinamicos.Plan(kind, discos, edicion);
        o.WriteLine(Textos.T("raid.cli.plan", Textos.T("raid.plan.dinamico", Textos.T("raid.dinamico." + kind), discos.Count, Formato.Bytes(plan.UsableBytes))));
        foreach (var w in plan.Warnings) o.WriteLine(Textos.T("raid.cli.plan.aviso", w));
        if (c.Confirmar is not ("BORRAR" or "ERASE")) { e.WriteLine(Textos.T("raid.cli.confirm")); return 2; }
        if (!SeriesOk(discos, c.Series, e)) return 2;
        dinamicos.CreateAsync(kind, discos, ct).GetAwaiter().GetResult();
        o.WriteLine(Textos.T("raid.cli.hecho"));
        return 0;
    }
}
