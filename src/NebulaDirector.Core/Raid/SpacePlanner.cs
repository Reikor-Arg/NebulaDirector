// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using NebulaDirector.Core.Clone;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;

namespace NebulaDirector.Core.Raid;

/// <summary>
/// Plan puro de un Espacio de almacenamiento: mínimos de discos, capacidad útil y footprint estimados. No toca nada.
/// Lanza InvalidOperationException con un texto claro (clave <c>raid.err.*</c>) si no se puede.
/// </summary>
public sealed class SpacePlanner
{
    public const long MiB = 1024 * 1024;
    public const long GiB = 1024 * MiB;
    /// <summary>Granularidad de los discos virtuales de Windows (slab).</summary>
    public const long Slab = 256 * MiB;
    /// <summary>
    /// Estimación (conservadora) de lo que Windows reserva por disco para los metadatos del pool y la caché de escritura.
    /// Medido en la VM: con 1 GiB un espejo de 7 GB sobre discos de 8 y 12 GB y una paridad de 10 GB sobre 8+12+6 GB fallaban
    /// (CreateVirtualDisk devolvió 1). El máximo exacto lo informa Windows (GetSupportedSize) al crear el disco virtual.
    /// </summary>
    public const long ReservePerDisk = 2 * GiB;
    public const int MaxNameLength = 64;
    /// <summary>Medido en la VM: un espejo de dos copias ocupa en el pool unas 2,5 veces su tamaño (caché de escritura).</summary>
    public const double MirrorFootprint = 2.5;

    private readonly DiskText _t;
    public SpacePlanner(DiskText t) { _t = t; }

    private Exception Err(string key, params object?[] args) => new InvalidOperationException(_t(key, args));

    /// <summary>Copias de datos por defecto del tipo.</summary>
    public static int DefaultCopies(ResiliencyKind k) => k switch { ResiliencyKind.Simple => 1, _ => 2 };

    /// <summary>Mínimo de discos: simple 1, espejo 2, espejo de tres vías 5, paridad 3, doble paridad 7.</summary>
    public static int MinDisks(ResiliencyKind k, int copies) => (k, copies) switch
    {
        (ResiliencyKind.Simple, _) => 1,
        (ResiliencyKind.Mirror, 2) => 2,
        (ResiliencyKind.Mirror, _) => 5,
        (ResiliencyKind.Parity, 2) => 3,
        _ => 7,
    };

    public static string Fmt(long bytes) => ByteFormat.Format(bytes);

    public static bool ValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= MaxNameLength && name == name.Trim()
        && !name.Any(c => char.IsControl(c) || c is '"' or '\'' or '\\' or '%' or '*' or '?');

    /// <summary>Un disco no puede entrar a un Espacio si es de sistema/arranque, tiene particiones o no se lo puede identificar.</summary>
    public void CheckDisk(DiskInfo d)
    {
        if (d.IsBoot || d.IsSystem) throw Err("raid.err.sistema", d.Number);
        if (!DiskOpsPlanner.OnlyMsr(d.Partitions)) throw Err("raid.err.particiones", d.Number, d.Partitions.Count);
        if (!CloneSafety.HasIdentity(d)) throw Err("raid.err.sinidentidad", d.Number);
    }

    public static IReadOnlyList<DiskInfo> DistinctOrThrow(IReadOnlyList<DiskInfo> disks, Func<int, Exception> dup)
    {
        var seen = new HashSet<int>();
        foreach (var d in disks) if (!seen.Add(d.Number)) throw dup(d.Number);
        return disks;
    }

    public SpacePlan Plan(SpaceSpec spec, IReadOnlyList<DiskInfo> disks)
    {
        if (!ValidName(spec.Name)) throw Err("raid.err.nombre", MaxNameLength);
        if (spec.Letter is { } l && char.ToUpperInvariant(l) is < 'A' or > 'Z') throw Err("raid.err.letra", l);
        if (disks.Count == 0) throw Err("raid.err.sindiscos");
        DistinctOrThrow(disks, n => Err("raid.err.duplicado", n));

        int copies = spec.DataCopies == 0 ? DefaultCopies(spec.Resiliency) : spec.DataCopies;
        bool copiesOk = spec.Resiliency switch
        {
            ResiliencyKind.Simple => copies == 1,
            _ => copies is 2 or 3,
        };
        if (!copiesOk) throw Err("raid.err.copias", copies, spec.Resiliency);

        int min = MinDisks(spec.Resiliency, copies);
        if (disks.Count < min) throw Err("raid.err.minimo", Describe(spec.Resiliency, copies), min, disks.Count);

        foreach (var d in disks) CheckDisk(d);

        // Capacidad: cada disco menos la reserva de metadatos.
        var sizes = disks.Select(d => Math.Max(0, d.SizeBytes - ReservePerDisk)).OrderBy(x => x).ToList();
        long raw = sizes.Sum(), biggest = sizes[^1], smallest = sizes[0];
        if (raw <= 0) throw Err("raid.err.chico");

        int columns = spec.Resiliency == ResiliencyKind.Parity ? (copies == 2 ? 3 : 7) : 0;
        int parity = copies - 1;
        long usable; double factor;
        switch (spec.Resiliency)
        {
            case ResiliencyKind.Mirror:
                // Cada bloque va en `copies` discos distintos: ni más que raw/copies, ni más que lo que dejan los otros discos al más grande.
                usable = Math.Min(raw / copies, (raw - biggest) / (copies - 1));
                factor = copies == 2 ? MirrorFootprint : copies + 0.5;
                break;
            case ResiliencyKind.Parity:
                usable = disks.Count == columns ? smallest * (columns - parity) : raw * (columns - parity) / columns;
                factor = columns / (double)(columns - parity);
                break;
            default:
                usable = raw; factor = 1;
                break;
        }
        long max = Math.Min(usable, (long)(raw / factor)) / Slab * Slab;

        long size;
        var warnings = new List<string>();
        if (spec.SizeBytes is { } want)
        {
            if (want < Slab) throw Err("raid.err.tamano.minimo", Fmt(Slab));
            size = want;
            if (!spec.Thin && want > max) throw Err("raid.err.tamano.mayor", Fmt(want), Fmt(max));
        }
        else
        {
            if (max < Slab) throw Err("raid.err.chico");
            size = max;
        }
        long footprint = (long)(size * factor);

        if (spec.Resiliency == ResiliencyKind.Mirror)
            warnings.Add(_t("raid.aviso.footprint", Fmt(size), Fmt(footprint), factor.ToString("0.#", CultureInfo.InvariantCulture)));
        if (spec.Thin)
            warnings.Add(_t("raid.aviso.thin", Fmt(raw)));
        if (spec.Resiliency != ResiliencyKind.Simple && disks.Select(d => d.SizeBytes).Distinct().Count() > 1)
            warnings.Add(_t("raid.aviso.desparejos", Fmt(usable), Fmt(raw)));
        warnings.Add(_t("raid.aviso.estimado"));
        return new SpacePlan(spec, copies, columns, raw, usable, size, footprint, warnings);
    }

    public string Describe(ResiliencyKind k, int copies) => (k, copies) switch
    {
        (ResiliencyKind.Simple, _) => _t("raid.tipo.simple"),
        (ResiliencyKind.Mirror, 2) => _t("raid.tipo.espejo"),
        (ResiliencyKind.Mirror, _) => _t("raid.tipo.espejo3"),
        (ResiliencyKind.Parity, 2) => _t("raid.tipo.paridad"),
        _ => _t("raid.tipo.paridad2"),
    };
}
