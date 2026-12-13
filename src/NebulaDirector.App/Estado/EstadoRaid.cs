// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Consola;
using NebulaDirector.App.Ventana.Controles;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;

namespace NebulaDirector.App.Estado;

/// <summary>Los tres mundos de RAID que ofrece el asistente.</summary>
public enum FamiliaRaid { Zfs, Espacio, Dinamico }

public enum TipoRaid
{
    ZfsStripe, ZfsMirror, ZfsRaidZ1, ZfsRaidZ2, ZfsRaidZ3,
    EspacioSimple, EspacioEspejo, EspacioParidad,
    DinamicoStripe, DinamicoEspejo, DinamicoSpan, DinamicoRaid5,
}

/// <summary>Por qué un disco o una partición no se puede elegir (clave de texto: <c>ui.raid.motivo.&lt;nombre en minúsculas&gt;</c>).</summary>
public enum MotivoRaid { Sistema, Dinamico, Pool, Zfs, BitLocker, ConParticiones, SinIdentidad, Reservada, SinGpt, NoNtfs, SinLetra, Externo }

/// <summary>Algo que se puede tildar: un disco entero (Espacios, dinámicos) o una partición (ZFS). <see cref="Motivo"/> null = se puede elegir.</summary>
internal sealed record CandidatoRaid(DiskInfo Disco, PartitionInfo? Particion, string Titulo, string Detalle, MotivoRaid? Motivo)
{
    public bool Habilitado => Motivo is null;
    public string? TextoMotivo => Motivo is { } m ? Textos.T("ui.raid.motivo." + m.ToString().ToLowerInvariant()) : null;
    public string Clave => Particion is null ? $"d{Disco.Number}" : $"d{Disco.Number}p{Particion.Number}";
}

/// <summary>Reglas puras de qué se puede armar en cada tipo de RAID y cuántos miembros pide. No toca Windows.</summary>
internal static class ReglasRaid
{
    public static FamiliaRaid Familia(TipoRaid t) => t switch
    {
        <= TipoRaid.ZfsRaidZ3 => FamiliaRaid.Zfs,
        <= TipoRaid.EspacioParidad => FamiliaRaid.Espacio,
        _ => FamiliaRaid.Dinamico,
    };

    public static ZpoolLayout LayoutZfs(TipoRaid t) => t switch
    {
        TipoRaid.ZfsMirror => ZpoolLayout.Mirror, TipoRaid.ZfsRaidZ1 => ZpoolLayout.RaidZ1,
        TipoRaid.ZfsRaidZ2 => ZpoolLayout.RaidZ2, TipoRaid.ZfsRaidZ3 => ZpoolLayout.RaidZ3, _ => ZpoolLayout.Stripe,
    };

    public static TipoRaid TipoDeLayout(ZpoolLayout l) => l switch
    {
        ZpoolLayout.Mirror => TipoRaid.ZfsMirror, ZpoolLayout.RaidZ1 => TipoRaid.ZfsRaidZ1, ZpoolLayout.RaidZ2 => TipoRaid.ZfsRaidZ2,
        ZpoolLayout.RaidZ3 => TipoRaid.ZfsRaidZ3, _ => TipoRaid.ZfsStripe,
    };

    public static ResiliencyKind Resiliencia(TipoRaid t) => t switch
    {
        TipoRaid.EspacioEspejo => ResiliencyKind.Mirror, TipoRaid.EspacioParidad => ResiliencyKind.Parity, _ => ResiliencyKind.Simple,
    };

    public static DynamicVolumeKind VolumenDinamico(TipoRaid t) => t switch
    {
        TipoRaid.DinamicoStripe => DynamicVolumeKind.Striped, TipoRaid.DinamicoEspejo => DynamicVolumeKind.Mirrored, TipoRaid.DinamicoRaid5 => DynamicVolumeKind.Raid5, _ => DynamicVolumeKind.Spanned,
    };

    /// <summary>Los mismos mínimos que valida el motor (ZFS: ZpoolCli; Espacios: SpacePlanner; dinámicos: DynamicDisks).</summary>
    public static int Minimo(TipoRaid t) => t switch
    {
        TipoRaid.ZfsStripe => 1, TipoRaid.ZfsMirror => 2, TipoRaid.ZfsRaidZ1 => 2, TipoRaid.ZfsRaidZ2 => 3, TipoRaid.ZfsRaidZ3 => 4,
        TipoRaid.EspacioSimple => 1, TipoRaid.EspacioEspejo => 2, TipoRaid.EspacioParidad => 3, TipoRaid.DinamicoRaid5 => 3,
        _ => 2,
    };

    /// <summary>El espejo dinámico es de exactamente dos discos.</summary>
    public static int? Maximo(TipoRaid t) => t == TipoRaid.DinamicoEspejo ? 2 : null;

    /// <summary>Clave de texto del error si la cantidad de elegidos no sirve, o null.</summary>
    public static string? ErrorCantidad(TipoRaid t, int elegidos)
    {
        if (elegidos < Minimo(t)) return "ui.raid.val.minimo";
        if (Maximo(t) is { } max && elegidos > max) return "ui.raid.val.maximo";
        return null;
    }

    /// <summary>RAID-5 dinámico solo se ofrece en Windows Server (<paramref name="raid5"/>); en Home y Pro diskpart lo rechaza.</summary>
    public static IReadOnlyList<TipoRaid> Tipos(bool dinamicosSoportados, bool raid5 = false, bool zfs = true) =>
        Enum.GetValues<TipoRaid>().Where(t => (dinamicosSoportados || Familia(t) != FamiliaRaid.Dinamico) && (raid5 || t != TipoRaid.DinamicoRaid5)
                                              && (zfs || Familia(t) != FamiliaRaid.Zfs)).ToList();

    /// <summary>Capacidad útil estimada de un pool ZFS (los miembros desparejos aportan lo del más chico).</summary>
    public static long CapacidadZfs(ZpoolLayout layout, IReadOnlyList<long> tamanos)
    {
        if (tamanos.Count == 0) return 0;
        long min = tamanos.Min();
        return layout switch
        {
            ZpoolLayout.Stripe => tamanos.Sum(),
            ZpoolLayout.Mirror => min,
            ZpoolLayout.RaidZ1 => Math.Max(0, tamanos.Count - 1) * min,
            ZpoolLayout.RaidZ2 => Math.Max(0, tamanos.Count - 2) * min,
            _ => Math.Max(0, tamanos.Count - 3) * min,
        };
    }

    // ---------- candidatos ----------

    private static bool TieneIdentidad(DiskInfo d) => !string.IsNullOrWhiteSpace(d.Serial) || !string.IsNullOrWhiteSpace(d.UniqueId);

    private static MotivoRaid? MotivoMarcas(LayoutMarks m) =>
        m.HasFlag(LayoutMarks.Dynamic) ? MotivoRaid.Dinamico :
        m.HasFlag(LayoutMarks.PoolMember) ? MotivoRaid.Pool :
        m.HasFlag(LayoutMarks.ZfsMember) ? MotivoRaid.Zfs : null;

    private static string Serie(DiskInfo d) => SerieDestino.Esperada(d) ?? "-";

    /// <summary>
    /// ZFS usa particiones (una por miembro, ya creadas con GUID GPT); Espacios y dinámicos usan discos enteros y vacíos.
    /// Se devuelven todos, también los que no sirven (con su motivo), para mostrarlos deshabilitados.
    /// </summary>
    public static IReadOnlyList<CandidatoRaid> Candidatos(FamiliaRaid familia, IReadOnlyList<DiskView> discos)
    {
        var lista = new List<CandidatoRaid>();
        foreach (var dv in discos.OrderBy(d => d.Disk.Number))
        {
            var d = dv.Disk;
            if (familia == FamiliaRaid.Zfs)
            {
                foreach (var p in dv.Partitions.OrderBy(x => x.Info.Offset)) lista.Add(DePart(dv, p));
            }
            else
            {
                var motivo = d.IsBoot || d.IsSystem || dv.Marks.HasFlag(LayoutMarks.System) ? MotivoRaid.Sistema
                    : MotivoMarcas(dv.Marks) ?? (d.Partitions.Count > 0 || dv.Partitions.Count > 0 ? MotivoRaid.ConParticiones
                    : !TieneIdentidad(d) ? MotivoRaid.SinIdentidad : (MotivoRaid?)null);
                lista.Add(new CandidatoRaid(d, null, Textos.T("ui.raid.cand.disco", d.Number, d.Model, Formato.Bytes(d.SizeBytes)),
                    Textos.T("ui.raid.cand.det.disco", Descripciones.Estilo(d.Style), Serie(d)), motivo));
            }
        }
        return Ordenar(lista);
    }

    /// <summary>Los que se pueden elegir van primero (así no hay que buscarlos debajo de los deshabilitados); dentro de cada grupo, por disco y partición.</summary>
    internal static IReadOnlyList<CandidatoRaid> Ordenar(IEnumerable<CandidatoRaid> c) =>
        c.OrderByDescending(x => x.Habilitado).ThenBy(x => x.Disco.Number).ThenBy(x => x.Particion?.Number ?? 0).ToList();

    private static CandidatoRaid DePart(DiskView dv, PartitionView p)
    {
        var d = dv.Disk;
        MotivoRaid? motivo =
            d.IsBoot || d.IsSystem || dv.Marks.HasFlag(LayoutMarks.System) || p.Marks.HasFlag(LayoutMarks.System) ? MotivoRaid.Sistema
            : MotivoMarcas(dv.Marks) ?? MotivoMarcas(p.Marks)
            ?? (p.Marks.HasFlag(LayoutMarks.BitLocker) ? MotivoRaid.BitLocker
            : p.Kind is PartitionKind.Efi or PartitionKind.Msr or PartitionKind.Recovery or PartitionKind.System or PartitionKind.Unknown ? MotivoRaid.Reservada
            : p.Info.GptId is null ? MotivoRaid.SinGpt
            : !TieneIdentidad(d) ? MotivoRaid.SinIdentidad : (MotivoRaid?)null);
        return new CandidatoRaid(d, p.Info, Textos.T("ui.raid.cand.part", d.Number, p.Info.Number, Formato.Bytes(p.Info.Length)),
            Textos.T("ui.raid.cand.det.part", d.Model, Descripciones.Sistema(p), Descripciones.Nombre(p), Serie(d)), motivo);
    }
}

/// <summary>Arma los planes que se muestran antes de borrar (los de Espacios y dinámicos los calcula el motor).</summary>
internal static class PlanesRaid
{
    /// <summary>Una línea por disco que se borra, con su serie para comprobarlo antes de escribir la palabra.</summary>
    public static IEnumerable<string> LineasMiembros(IEnumerable<CandidatoRaid> miembros) =>
        miembros.Select(m => m.Particion is { } p
            ? Textos.T("ui.raid.plan.miembro.part", m.Disco.Number, m.Disco.Model, SerieDestino.Esperada(m.Disco) ?? "-", p.Number, Formato.Bytes(p.Length))
            : Textos.T("ui.raid.plan.miembro.disco", m.Disco.Number, m.Disco.Model, SerieDestino.Esperada(m.Disco) ?? "-", Formato.Bytes(m.Disco.SizeBytes)));

    public static PlanVista Zfs(string nombre, TipoRaid tipo, char? letra, IReadOnlyList<CandidatoRaid> miembros)
    {
        var layout = ReglasRaid.LayoutZfs(tipo);
        var capacidad = ReglasRaid.CapacidadZfs(layout, miembros.Select(m => m.Particion!.Length).ToList());
        var resumen = Textos.T("ui.raid.plan.zfs", nombre, Textos.T("ui.raid.tipo." + tipo.ToString().ToLowerInvariant()), miembros.Count, Formato.Bytes(capacidad));
        var pasos = new List<string> { Textos.T("ui.raid.plan.zfs.paso1", letra is { } l ? Textos.T("ui.raid.plan.letra", l) : Textos.T("ui.raid.plan.sinletra")) };
        pasos.AddRange(LineasMiembros(miembros));
        var avisos = new List<string> { Textos.T("ui.raid.aviso.zfs.beta"), Textos.T("ui.raid.aviso.borra.part") };
        if (layout == ZpoolLayout.Stripe && miembros.Count > 1) avisos.Add(Textos.T("ui.raid.aviso.sinredundancia"));
        var tam = miembros.Select(m => m.Particion!.Length).Distinct().Count();
        if (tam > 1 && layout != ZpoolLayout.Stripe) avisos.Add(Textos.T("ui.raid.aviso.desparejos"));
        return new PlanVista(resumen, pasos, avisos, true);
    }

    public static PlanVista Espacio(SpaceSpec spec, SpacePlan plan, IReadOnlyList<CandidatoRaid> miembros)
    {
        var resumen = Textos.T("raid.plan.espacio", spec.Name, Textos.T(Clave(spec.Resiliency, plan.DataCopies)), miembros.Count,
            Formato.Bytes(plan.SizeBytes), Formato.Bytes(plan.FootprintBytes), Formato.Bytes(plan.UsableBytes));
        var pasos = new List<string> { Textos.T("ui.raid.plan.espacio.paso1", spec.Name), Textos.T("ui.raid.plan.espacio.paso2") };
        pasos.AddRange(LineasMiembros(miembros));
        var avisos = new List<string>(plan.Warnings);
        avisos.Add(Textos.T("ui.raid.aviso.borra.disco"));
        return new PlanVista(resumen, pasos, avisos, true);
    }

    public static PlanVista Dinamico(DynamicVolumeKind kind, DynamicPlan plan, IReadOnlyList<CandidatoRaid> miembros)
    {
        var resumen = Textos.T("raid.plan.dinamico", Textos.T("raid.dinamico." + kind), miembros.Count, Formato.Bytes(plan.UsableBytes));
        var pasos = new List<string> { Textos.T("ui.raid.plan.dinamico.paso1") };
        pasos.AddRange(LineasMiembros(miembros));
        var avisos = new List<string>(plan.Warnings) { Textos.T("ui.raid.aviso.borra.disco") };
        return new PlanVista(resumen, pasos, avisos, true);
    }

    public static string Clave(ResiliencyKind k, int copies) => (k, copies) switch
    {
        (ResiliencyKind.Simple, _) => "raid.tipo.simple",
        (ResiliencyKind.Mirror, 2) => "raid.tipo.espejo",
        (ResiliencyKind.Mirror, _) => "raid.tipo.espejo3",
        (ResiliencyKind.Parity, <= 2) => "raid.tipo.paridad",
        _ => "raid.tipo.paridad2",
    };
}

/// <summary>Reglas de la Conversión: qué particiones se pueden elegir y qué límites tiene cada destino.</summary>
internal static class ReglasConversion
{
    /// <summary>Dev Drive pide un volumen ReFS de al menos 50 GB.</summary>
    public const long DevDriveMinBytes = OpcionesFormato.DevDriveMinBytes;

    public static IReadOnlyList<CandidatoRaid> Candidatos(IReadOnlyList<DiskView> discos)
    {
        var lista = new List<CandidatoRaid>();
        foreach (var dv in discos.OrderBy(d => d.Disk.Number))
        {
            var d = dv.Disk;
            foreach (var p in dv.Partitions.Where(p => p.Kind is PartitionKind.Basic).OrderBy(x => x.Info.Offset))
            {
                MotivoRaid? motivo =
                    d.IsBoot || d.IsSystem || dv.Marks.HasFlag(LayoutMarks.System) || p.Marks.HasFlag(LayoutMarks.System) ? MotivoRaid.Sistema
                    : MotivoMarcas(dv.Marks) ?? MotivoMarcas(p.Marks)
                    ?? (p.Marks.HasFlag(LayoutMarks.BitLocker) ? MotivoRaid.BitLocker
                    : !string.Equals(p.Info.FileSystem, "NTFS", StringComparison.OrdinalIgnoreCase) ? MotivoRaid.NoNtfs
                    : string.IsNullOrEmpty(p.Info.DriveLetter) ? MotivoRaid.SinLetra : (MotivoRaid?)null);
                var usado = p.UsedBytes is { } u ? Textos.T("ui.conv.cand.usado", Formato.Bytes(u)) : "";
                lista.Add(new CandidatoRaid(d, p.Info, Textos.T("ui.conv.cand.part", d.Number, p.Info.Number, Descripciones.Nombre(p), Formato.Bytes(p.Info.Length)),
                    Textos.T("ui.conv.cand.det", d.Model, Descripciones.Sistema(p), usado), motivo));
            }
        }
        return ReglasRaid.Ordenar(lista);
    }

    private static MotivoRaid? MotivoMarcas(LayoutMarks m) =>
        m.HasFlag(LayoutMarks.Dynamic) ? MotivoRaid.Dinamico :
        m.HasFlag(LayoutMarks.PoolMember) ? MotivoRaid.Pool :
        m.HasFlag(LayoutMarks.ZfsMember) ? MotivoRaid.Zfs : null;

    /// <summary>Clave de texto del error del destino elegido para esa partición, o null.</summary>
    public static string? ErrorDestino(ConversionTarget destino, PartitionInfo p, PartitionStyleKind estilo)
    {
        if (destino == ConversionTarget.Zfs && estilo != PartitionStyleKind.Gpt) return "ui.conv.val.zfs.gpt";
        if (destino == ConversionTarget.DevDrive && p.Length < DevDriveMinBytes) return "ui.conv.val.devdrive.tamano";
        return null;
    }

    /// <summary>Lo que no se conserva al pasar a cada destino (validado en VM para ZFS).</summary>
    public static IReadOnlyList<string> Limitaciones(ConversionTarget destino) => destino switch
    {
        ConversionTarget.Zfs => new[] { Textos.T("ui.conv.lim.zfs.adsdir"), Textos.T("ui.conv.lim.zfs.efs"), Textos.T("ui.conv.lim.zfs.83"), Textos.T("ui.conv.lim.zfs.beta") },
        _ => new[] { Textos.T("ui.conv.lim.devdrive.refs"), Textos.T("ui.conv.lim.devdrive.nolectura") },
    };
}
