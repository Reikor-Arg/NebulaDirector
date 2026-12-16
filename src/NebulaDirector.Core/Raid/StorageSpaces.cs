// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Clone;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Disks;
using NebulaDirector.Core.DiskOps;

namespace NebulaDirector.Core.Raid;

/// <summary>
/// Espacios de almacenamiento: valida con <see cref="SpacePlanner"/>, revalida la identidad de cada disco justo antes de tocar
/// y deja lo bajo (WMI) en <see cref="ISpacesApi"/>.
/// </summary>
public sealed class StorageSpaces : IStorageSpaces
{
    private readonly ISpacesApi _api;
    private readonly DiskText _t;
    private readonly SpacePlanner _planner;
    private readonly Func<IReadOnlyList<DiskInfo>> _readDisks;
    private readonly Action<DiskInfo> _assertDisk;
    private readonly Func<IReadOnlySet<char>> _letters;

    public StorageSpaces(ISpacesApi api, DiskText t, Func<IReadOnlyList<DiskInfo>> readDisks, Action<DiskInfo> assertDisk,
                         Func<IReadOnlySet<char>>? lettersInUse = null, int windowsBuild = 0)
    {
        _api = api; _t = t; _planner = new SpacePlanner(t, windowsBuild); _readDisks = readDisks; _assertDisk = assertDisk;
        _letters = lettersInUse ?? (() => DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet());
    }

    public static StorageSpaces CreateDefault(DiskText t) =>
        new(new CimSpacesApi(), t, () => new DiskEnumerator().GetDisks(), DiskTools.AssertDisk, windowsBuild: Native.WindowsEdition.CurrentBuild());

    private Exception Err(string key, params object?[] args) => new InvalidOperationException(_t(key, args));

    public IReadOnlyList<StoragePoolInfo> ListPools() => _api.Pools();

    public SpacePlan Plan(SpaceSpec spec, IReadOnlyList<DiskInfo> disks)
    {
        var plan = _planner.Plan(spec, disks);
        if (spec.Letter is { } l && _letters().Contains(char.ToUpperInvariant(l))) throw Err("raid.err.letra.usada", char.ToUpperInvariant(l));
        if (_api.Pools().Any(p => string.Equals(p.Name, spec.Name, StringComparison.OrdinalIgnoreCase))) throw Err("raid.err.pool.existe", spec.Name);
        return plan;
    }

    /// <summary>
    /// Revalida cada disco: la identidad por WMI (modelo, serie, UniqueId, tamaño), que siga sin particiones ni marca de sistema,
    /// y que su disco físico siga siendo el mismo y CanPool. Devuelve los discos físicos para el pool.
    /// </summary>
    private List<PhysicalDiskState> Revalidate(IReadOnlyList<DiskInfo> disks)
    {
        SpacePlanner.DistinctOrThrow(disks, n => Err("raid.err.duplicado", n));
        var fresh = _readDisks();
        var physical = _api.PhysicalDisks();
        var result = new List<PhysicalDiskState>();
        foreach (var d in disks)
        {
            _planner.CheckDisk(d);
            _assertDisk(d);
            var now = fresh.FirstOrDefault(x => x.Number == d.Number) ?? throw Err("raid.err.disco.noexiste", d.Number);
            if (!CloneSafety.Same(now, d)) throw Err("raid.err.disco.cambio", d.Number);
            _planner.CheckDisk(now);
            var pd = physical.FirstOrDefault(x => x.Number == d.Number) ?? throw Err("raid.err.fisico.noexiste", d.Number);
            if (pd.SizeBytes != d.SizeBytes || SerialMismatch(pd.Serial, d.Serial)) throw Err("raid.err.disco.cambio", d.Number);
            if (!pd.CanPool) throw Err("raid.err.nopool", d.Number, pd.CannotPoolReason ?? "-");
            result.Add(pd);
        }
        return result;
    }

    private static bool SerialMismatch(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) && !string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Avisos de una creación que anduvo pero no salió exactamente como se pidió (p. ej. el disco Fixed quedó más chico).</summary>
    public event Action<string>? Notice;

    public Task CreatePoolAsync(string name, IReadOnlyList<DiskInfo> disks, CancellationToken ct) => Task.Run(() =>
    {
        if (!SpacePlanner.ValidName(name)) throw Err("raid.err.nombre", SpacePlanner.MaxNameLength);
        if (disks.Count == 0) throw Err("raid.err.sindiscos");
        if (_api.Pools().Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))) throw Err("raid.err.pool.existe", name);
        ct.ThrowIfCancellationRequested();
        _api.CreatePool(name, Revalidate(disks));
    }, ct);

    public Task CreateVirtualDiskAsync(string pool, SpaceSpec spec, long sizeBytes, CancellationToken ct) => Task.Run(() =>
    {
        if (!SpacePlanner.ValidName(spec.Name)) throw Err("raid.err.nombre", SpacePlanner.MaxNameLength);
        int copies = spec.DataCopies == 0 ? SpacePlanner.DefaultCopies(spec.Resiliency) : spec.DataCopies;
        var p = _api.Pools().FirstOrDefault(x => string.Equals(x.Name, pool, StringComparison.OrdinalIgnoreCase)) ?? throw Err("raid.err.pool.noexiste", pool);
        int min = SpacePlanner.MinDisks(spec.Resiliency, copies);
        int have = p.Members?.Count ?? p.DiskNumbers.Count;
        if (have < min) throw Err("raid.err.minimo", _planner.Describe(spec.Resiliency, copies), min, have);
        if (spec.Letter is { } l && _letters().Contains(char.ToUpperInvariant(l))) throw Err("raid.err.letra.usada", char.ToUpperInvariant(l));
        if (p.VirtualDisks?.Any(v => string.Equals(v.Name, spec.Name, StringComparison.OrdinalIgnoreCase)) == true) throw Err("raid.err.vdisk.existe", spec.Name);
        ct.ThrowIfCancellationRequested();
        int columns = spec.Resiliency == ResiliencyKind.Parity ? (copies == 2 ? 3 : 7) : 0;
        var made = _api.CreateVirtualDisk(pool, p.Id, spec.Name, spec.Resiliency, copies, columns, sizeBytes, spec.Thin);
        int n = made.DiskNumber;
        // Un Fixed puede salir más chico que lo pedido (Windows recorta al máximo que soporta el pool): se avisa, no se calla.
        if (!spec.Thin && made.SizeBytes > 0 && made.SizeBytes < sizeBytes - 16L * 1024 * 1024)
            Notice?.Invoke(_t("raid.aviso.tamano.menor", spec.Name, SpacePlanner.Fmt(sizeBytes), SpacePlanner.Fmt(made.SizeBytes)));
        try { _api.InitializeAndFormat(n, spec.FileSystem, spec.Name, spec.Letter); }
        catch (Exception ex) { throw new IOException(_t("raid.err.formato", spec.Name, n, ex.Message), ex); }
    }, ct);

    public Task CreateSpaceAsync(SpaceSpec spec, IReadOnlyList<DiskInfo> disks, CancellationToken ct) => Task.Run(async () =>
    {
        var plan = Plan(spec, disks);
        await CreatePoolAsync(spec.Name, disks, ct).ConfigureAwait(false);
        try { await CreateVirtualDiskAsync(spec.Name, spec, plan.SizeBytes, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new IOException(_t("raid.err.pool.sinvdisk", spec.Name, ex.Message), ex);
        }
    }, ct);

    public Task DeleteAsync(StoragePoolInfo expected, CancellationToken ct) => Task.Run(() =>
    {
        var pools = _api.Pools();
        var cur = (expected.Id is not null ? pools.FirstOrDefault(p => string.Equals(p.Id, expected.Id, StringComparison.OrdinalIgnoreCase))
                                          : pools.FirstOrDefault(p => string.Equals(p.Name, expected.Name, StringComparison.OrdinalIgnoreCase)))
                  ?? throw Err("raid.err.pool.noexiste", expected.Name);
        if (!SameMembers(cur, expected)) throw Err("raid.err.pool.cambio", expected.Name);
        ct.ThrowIfCancellationRequested();
        foreach (var v in cur.VirtualDisks ?? Array.Empty<VirtualDiskInfo>()) _api.DeleteVirtualDisk(cur, v);
        _api.DeletePool(cur);
    }, ct);

    private static string Key(PoolMemberInfo m) => $"{m.DiskNumber}|{m.UniqueId}|{m.SizeBytes}";

    private static bool SameMembers(StoragePoolInfo a, StoragePoolInfo b)
    {
        if (a.Members is null || b.Members is null) return a.DiskNumbers.OrderBy(x => x).SequenceEqual(b.DiskNumbers.OrderBy(x => x));
        return a.Members.Select(Key).OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .SequenceEqual(b.Members.Select(Key).OrderBy(x => x, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
    }
}
