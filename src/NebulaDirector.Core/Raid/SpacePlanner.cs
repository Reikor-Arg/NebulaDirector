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
    /// <summary>Reserva por disco de un espejo (medido: 8+12 GiB dan 5 GiB, 6+8 dan 3, 6+8+12 dan 9).</summary>
    public const long MirrorReservePerDisk = 3 * GiB;

    /// <summary>
    /// Compilacion desde la que valen las cifras medidas en Windows 11 Pro 26200 y Server 2025 (26100). Server 2019 y 2022 (y lo que no se midio)
    /// crean menos en paridad y reservan mas en el pool: ahi el plan usa una regla mas estricta para no mostrar nunca mas de lo que Windows crea.
    /// </summary>
    public const int ModernBuild = 26100;
    /// <summary>Reserva por disco de la paridad en builds viejos (medido: con 2,5 GiB ningun juego de 3 a 7 discos pasa de lo que crean 2019 y 2022).</summary>
    public const long LegacyParityReservePerDisk = 5 * GiB / 2;

    private readonly DiskText _t;
    private readonly int _build;
    /// <param name="windowsBuild">CurrentBuildNumber de Windows; 0 = desconocido (se usa la regla conservadora).</param>
    public SpacePlanner(DiskText t, int windowsBuild = 0) { _t = t; _build = windowsBuild; }

    private bool Legacy => _build < ModernBuild;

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

        // Capacidad, según lo que Windows crea de verdad (VM Pro, New-VirtualDisk -UseMaximumSize, ver validacion-resultados.md):
        // - Simple y paridad: cada columna entra en un disco distinto y mide GiB enteros: tamaño del disco - 2 GiB, redondeado hacia abajo.
        //   Con las columnas por defecto (una por disco) manda el disco más chico: 8+12 da 12 GiB, no 16 ni 20.
        // - Espejo: cada disco aporta tamaño - 3 GiB; cada bloque va en `copies` discos distintos y el resultado se redondea a GiB enteros.
        int columns = spec.Resiliency == ResiliencyKind.Parity ? (copies == 2 ? 3 : 7) : 0;
        int parity = copies - 1;
        long raw, usable;
        if (spec.Resiliency == ResiliencyKind.Mirror)
        {
            var c = disks.Select(d => Math.Max(0, d.SizeBytes - MirrorReservePerDisk)).ToList();
            raw = c.Sum();
            long biggest = c.Max();
            usable = Math.Min(raw / copies, (raw - biggest) / (copies - 1)) / GiB * GiB;
        }
        else if (spec.Resiliency == ResiliencyKind.Parity)
        {
            // Cada columna va a un disco distinto: un disco no puede tener mas de 1/(columnas de datos) de lo escrito.
            
            long reserve = Legacy ? LegacyParityReservePerDisk : ReservePerDisk;
            var u = disks.Select(d => Math.Max(0, d.SizeBytes - reserve)).ToList();
            raw = u.Sum();
            usable = ParityUsable(u, columns, parity);
        }
        else
        {
            var g = disks.Select(d => Math.Max(0, d.SizeBytes / GiB * GiB - ReservePerDisk)).ToList();
            raw = g.Sum();
            usable = g.Min() * disks.Count;
        }
        if (raw <= 0 || usable <= 0) throw Err("raid.err.chico");
        long max = usable / Slab * Slab;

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
        // Lo que ocupa en el pool (medido): espejo = copias * tamaño + 2,5 GiB; paridad = columnas de datos+paridad + 2,5 GiB;
        // simple = tamaño + 0,5 GiB por disco usado.
        long footprint = spec.Resiliency switch
        {
            ResiliencyKind.Mirror => copies * size + (Legacy ? 4 * GiB : 5 * GiB / 2),
            ResiliencyKind.Parity => size * columns / (columns - parity) + ParityOverhead(parity, disks.Count),
            _ => size + disks.Count * (disks.Count <= 3 ? GiB / 2 : GiB / 4),   // medido: 0,5 GiB por disco con 2-3 discos, 0,25 con 4-5
        };
        double factor = footprint / (double)size;

        if (spec.Resiliency == ResiliencyKind.Mirror)
            warnings.Add(_t("raid.aviso.footprint", Fmt(size), Fmt(footprint), factor.ToString("0.#", CultureInfo.InvariantCulture)));
        if (spec.Thin)
            warnings.Add(_t("raid.aviso.thin", Fmt(raw)));
        if (spec.Resiliency != ResiliencyKind.Simple && disks.Select(d => d.SizeBytes).Distinct().Count() > 1)
            warnings.Add(_t("raid.aviso.desparejos", Fmt(usable), Fmt(raw)));
        warnings.Add(_t("raid.aviso.estimado"));
        return new SpacePlan(spec, copies, columns, raw, usable, size, footprint, warnings);
    }

    /// <summary>
    /// Datos maximos (GiB enteros, multiplo de las columnas de datos) de una paridad: el mayor c (parte de cada columna) con
    /// suma(min(u_i, c)) &gt;= columnas * c, porque cada disco aporta a lo sumo c y hacen falta `columnas` discos por franja.
    /// </summary>
    private static long ParityUsable(IReadOnlyList<long> u, int columns, int parity)
    {
        int dataCols = columns - parity;
        long lo = 0, hi = u.Sum() / GiB;   // datos en GiB
        while (lo < hi)
        {
            long mid = (lo + hi + 1) / 2, d = mid * GiB;   // c = d / dataCols; se compara multiplicado por dataCols para no perder bytes
            if (u.Sum(x => Math.Min(x * dataCols, d)) >= d * columns) lo = mid; else hi = mid - 1;
        }
        return lo / dataCols * dataCols * GiB;
    }

    /// <summary>Lo que ocupa de mas la paridad en el pool (medido: Pro/2025 2,5 GiB hasta 5 discos y 3,5 con 6-7; Server 2019/2022 4 GiB; doble paridad 3,75 y 6).</summary>
    private long ParityOverhead(int parity, int disks) =>
        parity == 1 ? (Legacy ? 4 * GiB : disks >= 6 ? 7 * GiB / 2 : 5 * GiB / 2) : (Legacy ? 6 * GiB : 15 * GiB / 4);

    public string Describe(ResiliencyKind k, int copies) => (k, copies) switch
    {
        (ResiliencyKind.Simple, _) => _t("raid.tipo.simple"),
        (ResiliencyKind.Mirror, 2) => _t("raid.tipo.espejo"),
        (ResiliencyKind.Mirror, _) => _t("raid.tipo.espejo3"),
        (ResiliencyKind.Parity, 2) => _t("raid.tipo.paridad"),
        _ => _t("raid.tipo.paridad2"),
    };
}
