// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Estado;

public enum GrupoAccion { Asistentes, Disco, Particion }

public enum AccionId
{
    AsistenteCopia, AsistenteClon, AsistenteZfs, AsistenteAchicarWindows,
    DiscoInicializar, DiscoConvertirEstilo, DiscoLimpiar, DiscoSalud, DiscoSuperficie,
    ParticionCrear, ParticionBorrar, ParticionFormatear, ParticionLetra, ParticionEtiqueta,
    ParticionRedimensionar, ParticionAchicarWindows, ParticionActiva, ParticionVerificar,
}

/// <summary>Por qué una acción no está disponible (clave de texto: <c>ui.motivo.&lt;nombre en minúsculas&gt;</c>).</summary>
public enum Motivo { SinSeleccion, SinParticion, SinLibre, Sistema, Dinamico, Pool, Zfs, BitLocker, NoAplica, SoloMbr, YaInicializado, SinInicializar }

public sealed record Accion(AccionId Id, GrupoAccion Grupo, Motivo? NoDisponible)
{
    public bool Habilitada => NoDisponible is null;
}

/// <summary>Qué operaciones se pueden ofrecer para una selección. Pura: no toca Windows.</summary>
public static class AccionesDisponibles
{
    public static IReadOnlyList<Accion> Para(Seleccion s)
    {
        var lista = new List<Accion>
        {
            new(AccionId.AsistenteCopia, GrupoAccion.Asistentes, null),
            new(AccionId.AsistenteClon, GrupoAccion.Asistentes, null),
            new(AccionId.AsistenteZfs, GrupoAccion.Asistentes, ZfsMotivo(s)),
            new(AccionId.AsistenteAchicarWindows, GrupoAccion.Asistentes, null),   // busca la partición de Windows solo
        };
        lista.Add(D(AccionId.DiscoInicializar, s, Inicializar(s)));
        lista.Add(D(AccionId.DiscoConvertirEstilo, s, Convertir(s)));
        lista.Add(D(AccionId.DiscoLimpiar, s, Destructiva(s)));
        lista.Add(D(AccionId.DiscoSalud, s, null));
        lista.Add(D(AccionId.DiscoSuperficie, s, null));

        lista.Add(P(AccionId.ParticionCrear, s, Crear(s)));
        lista.Add(P(AccionId.ParticionBorrar, s, Modificable(s)));
        lista.Add(P(AccionId.ParticionFormatear, s, Modificable(s)));
        lista.Add(P(AccionId.ParticionLetra, s, ConVolumen(s)));
        lista.Add(P(AccionId.ParticionEtiqueta, s, ConVolumen(s)));
        lista.Add(P(AccionId.ParticionRedimensionar, s, ConVolumen(s, tamano: true)));
        lista.Add(P(AccionId.ParticionAchicarWindows, s, ConVolumen(s, tamano: true) ?? (s.Particion is { } w && !w.Marks.HasFlag(LayoutMarks.System) ? Motivo.NoAplica : null)));
        lista.Add(P(AccionId.ParticionActiva, s, Activa(s)));
        lista.Add(P(AccionId.ParticionVerificar, s, Verificar(s)));
        return lista;
    }

    private static Accion D(AccionId id, Seleccion s, Motivo? motivo) =>
        new(id, GrupoAccion.Disco, s.Disco is null ? Motivo.SinSeleccion : motivo);

    private static Accion P(AccionId id, Seleccion s, Motivo? motivo) =>
        new(id, GrupoAccion.Particion, s.Disco is null ? Motivo.SinSeleccion : motivo);

    private static Motivo? Marcas(LayoutMarks m) =>
        m.HasFlag(LayoutMarks.Dynamic) ? Motivo.Dinamico :
        m.HasFlag(LayoutMarks.PoolMember) ? Motivo.Pool :
        m.HasFlag(LayoutMarks.ZfsMember) ? Motivo.Zfs :
        m.HasFlag(LayoutMarks.System) ? Motivo.Sistema : null;

    /// <summary>Operaciones sobre el disco entero que borran: nunca sobre arranque/sistema, dinámicos, pools ni ZFS.</summary>
    private static Motivo? Destructiva(Seleccion s)
    {
        if (s.Disco is not { } d) return null;
        if (d.Disk.IsBoot || d.Disk.IsSystem) return Motivo.Sistema;
        return Marcas(d.Marks);
    }

    /// <summary>Convertir MBR/GPT: en un disco vacio y, en el disco de sistema, solo MBR a GPT (con mbr2gpt; el planificador valida el resto).</summary>
    private static Motivo? Convertir(Seleccion s)
    {
        if (s.Disco is not { } d) return null;
        if (d.Disk.Style == PartitionStyleKind.Raw) return Motivo.NoAplica;
        if ((d.Disk.IsBoot || d.Disk.IsSystem) && d.Disk.Style == PartitionStyleKind.Mbr)
            return Marcas(d.Marks & ~LayoutMarks.System);
        return Destructiva(s);
    }

    private static Motivo? Inicializar(Seleccion s)
    {
        if (s.Disco is not { } d) return null;
        if (d.Disk.Style != PartitionStyleKind.Raw) return Motivo.YaInicializado;
        return Destructiva(s);
    }

    private static Motivo? ZfsMotivo(Seleccion s) => s.Disco is null ? null : Destructiva(s);

    private static Motivo? Crear(Seleccion s)
    {
        if (s.Disco is not { } d) return null;
        if (Destructiva(s) is { } m) return m;
        if (d.Disk.Style == PartitionStyleKind.Raw) return Motivo.SinInicializar;   // hay que inicializarlo antes: "Inicializar disco" sí está habilitado
        var hayLibre = s.Libre is not null || (s.Particion is null && d.Unallocated.Count > 0);
        return hayLibre ? null : Motivo.SinLibre;
    }

    /// <summary>Operaciones que cambian una partición existente.</summary>
    private static Motivo? Modificable(Seleccion s, bool tamano = false)
    {
        if (s.Disco is not { } d) return null;
        if (s.Particion is not { } p) return Motivo.SinParticion;
        if (p.Marks.HasFlag(LayoutMarks.System) && !tamano) return Motivo.Sistema;   // cambiar tamaño sí se permite en la partición de Windows (en caliente, con aviso)
        return Marcas(d.Marks & ~LayoutMarks.System) ?? Marcas(p.Marks & ~LayoutMarks.System)
               ?? (p.Marks.HasFlag(LayoutMarks.BitLocker) ? Motivo.BitLocker : null);
    }

    /// <summary>Letra, etiqueta y tamaño piden un volumen con sistema de archivos reconocido.</summary>
    private static Motivo? ConVolumen(Seleccion s, bool tamano = false)
    {
        if (s.Disco is null) return null;
        if (s.Particion is not { } p) return Motivo.SinParticion;
        if (p.Kind != PartitionKind.Basic || string.IsNullOrEmpty(p.Info.FileSystem)) return Motivo.NoAplica;
        return Modificable(s, tamano);
    }

    private static Motivo? Activa(Seleccion s)
    {
        if (s.Disco is not { } d) return null;
        if (s.Particion is not { } p) return Motivo.SinParticion;
        if (d.Disk.Style != PartitionStyleKind.Mbr) return Motivo.SoloMbr;
        if (p.Info.IsActive || p.Kind != PartitionKind.Basic) return Motivo.NoAplica;
        if (d.Disk.IsBoot || d.Disk.IsSystem) return Motivo.Sistema;
        return p.Marks.HasFlag(LayoutMarks.System) ? Motivo.Sistema : null;
    }

    private static Motivo? Verificar(Seleccion s)
    {
        if (s.Disco is null) return null;
        if (s.Particion is not { } p) return Motivo.SinParticion;
        return string.IsNullOrEmpty(p.Info.DriveLetter) || string.IsNullOrEmpty(p.Info.FileSystem) ? Motivo.NoAplica : null;
    }
}
