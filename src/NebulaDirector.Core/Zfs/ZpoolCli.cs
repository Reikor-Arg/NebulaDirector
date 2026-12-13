// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.RegularExpressions;
using NebulaDirector.Core.Clone;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Native;

namespace NebulaDirector.Core.Zfs;

/// <summary>
/// IZfs sobre zpool.exe. Las rutas salen de InstallLocation (registro), nunca del PATH. Los vdevs se resuelven por GUID de partición
/// justo antes de cada comando. Todo lo que modifica algo corre en el hilo del pool de hilos (IProcessRunner es síncrono).
/// </summary>
public sealed partial class ZpoolCli : IZfs
{
    private readonly IProcessRunner _runner;
    private readonly IZfsRegistry _registry;
    private readonly VdevResolver _vdevs;
    private readonly DiskText _t;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly ZfsKnownPools _known;

    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(2);
    private const int MaxSinArrancar = 5;

    public ZpoolCli(IProcessRunner runner, IZfsRegistry registry, VdevResolver vdevs, DiskText t, Func<TimeSpan, CancellationToken, Task>? delay = null,
                    ZfsKnownPools? known = null)
    {
        _runner = runner; _registry = registry; _vdevs = vdevs; _t = t;
        _delay = delay ?? ((d, ct) => Task.Delay(d, ct));
        _known = known ?? new ZfsKnownPools();
    }

    public static ZpoolCli CreateDefault(DiskText t) =>
        new(ProcessRunner.Default, new WindowsZfsRegistry(), new VdevResolver(new WmiPartitionLookup(), t, DiskTools.AssertDisk), t);

    private Exception Err(string key, params object?[] args) => new InvalidOperationException(_t(key, args));

    // ---- nombres ----

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_.:-]{0,63}$")]
    private static partial Regex PoolNameRx();

    [GeneratedRegex(@"^\d{1,20}$")]
    private static partial Regex PoolIdRx();

    private static readonly Regex Reserved = new(@"^(mirror|raidz\d?|draid\S*|spare|log|cache|special|dedup|replacing|indirect|c\d+.*)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Nombre de pool válido para zpool y que no se confunde con una palabra reservada.</summary>
    public static bool IsValidPoolName(string? s) => s is not null && PoolNameRx().IsMatch(s) && !Reserved.IsMatch(s);

    private string CheckPool(string? name) => IsValidPoolName(name) ? name! : throw Err("zfs.err.nombre", name ?? "");

    // ---- ejecución ----

    private string Exe(string name)
    {
        var i = _registry.Read();
        if (!i.Installed || string.IsNullOrWhiteSpace(i.InstallLocation)) throw Err("zfs.err.noinstalado");
        return Path.Combine(i.InstallLocation, name);
    }

    private Task<ProcessResult> RunAsync(string args, int timeoutMs = 600_000) =>
        Task.Run(() => _runner.Run(Exe("zpool.exe"), args, null, timeoutMs));

    private ProcessResult RunSync(string args, int timeoutMs = 600_000) => _runner.Run(Exe("zpool.exe"), args, null, timeoutMs);

    /// <summary>Exige código 0. (stderr trae avisos normales como "sending mountpoint": solo el código decide.)</summary>
    private ProcessResult Ok(ProcessResult r, string what)
    {
        if (r.ExitCode != 0) throw Err("zfs.err.cmd", what, r.ExitCode, r.Output.Trim());
        return r;
    }

    // ---- lectura ----

    public IReadOnlyList<ZpoolInfo> ListPools()
    {
        if (!_registry.Read().Installed) return Array.Empty<ZpoolInfo>();
        var r = RunSync("list -v -Hp", 120_000);
        if (r.ExitCode != 0 && r.Output.Contains("no pools available", StringComparison.OrdinalIgnoreCase)) return Array.Empty<ZpoolInfo>();
        Ok(r, "list");
        return ZpoolParsers.ParseListFull(r.StdOut).Select(p => new ZpoolInfo(
            p.Pool.Name, p.Pool.Health, p.Pool.Size, p.Pool.Allocated, ZpoolParsers.InferLayout(p.Vdevs),
            p.Vdevs.Where(v => !v.IsGroup).Select(v => v.Name).ToList())).ToList();
    }

    public ZpoolStatus GetStatus(string pool)
    {
        var r = Ok(RunSync($"status -P {CheckPool(pool)}", 120_000), "status");
        return ZpoolParsers.ParseStatus(r.StdOut);
    }

    /// <summary>zpool import sin argumentos: lista los pools que se pueden importar (no importa nada).</summary>
    public IReadOnlyList<ZpoolImportable> DiscoverImportable()
    {
        var r = RunSync("import", 300_000);
        if (r.Output.Contains("no pools available", StringComparison.OrdinalIgnoreCase)) return Array.Empty<ZpoolImportable>();
        Ok(r, "import");
        return ZpoolParsers.ParseImport(r.StdOut);
    }

    // ---- escritura ----

    private static int MinTargets(ZpoolLayout l) => l switch
    {
        ZpoolLayout.Stripe => 1, ZpoolLayout.Mirror => 2, ZpoolLayout.RaidZ1 => 2, ZpoolLayout.RaidZ2 => 3, _ => 4,
    };

    private static string LayoutWord(ZpoolLayout l) => l switch
    {
        ZpoolLayout.Stripe => "", ZpoolLayout.Mirror => "mirror ", ZpoolLayout.RaidZ1 => "raidz1 ", ZpoolLayout.RaidZ2 => "raidz2 ", _ => "raidz3 ",
    };

    /// <summary>Los argumentos de zpool create (separado para probarlo). Devuelve también la línea sin resolver nada si no hay targets.</summary>
    internal string BuildCreateArgs(ZpoolSpec spec)
    {
        var name = CheckPool(spec.Name);
        if (spec.Targets.Count < MinTargets(spec.Layout)) throw Err("zfs.err.pocosdiscos", spec.Layout, MinTargets(spec.Layout));
        if (spec.Targets.Select(x => x.PartitionGptId).Distinct().Count() != spec.Targets.Count) throw Err("zfs.err.repetidos");
        if (spec.Targets.Any(x => x.Disk.IsBoot || x.Disk.IsSystem)) throw Err("zfs.err.sistema");
        if (spec.Ashift is < 9 or > 16) throw Err("zfs.err.ashift", spec.Ashift);
        if (spec.DriveLetter is { } l && !char.IsAsciiLetter(l)) throw Err("zfs.err.letra", l);

        var devs = spec.Targets.Select(_vdevs.Resolve).ToList();
        var a = $"create -o ashift={spec.Ashift}" + (spec.Lz4 ? " -O compression=lz4" : "") +
                " -O casesensitivity=insensitive -O normalization=formD -O atime=off" +
                (spec.DriveLetter is { } dl ? $" -O driveletter={char.ToUpperInvariant(dl)}" : "");
        return $"{a} {name} {LayoutWord(spec.Layout)}{string.Join(' ', devs)}";
    }

    public async Task CreateAsync(ZpoolSpec spec, CancellationToken ct)
    {
        var args = BuildCreateArgs(spec);
        ct.ThrowIfCancellationRequested();
        Ok(await RunAsync(args).ConfigureAwait(false), "create");
    }

    public async Task AddAsync(string pool, VdevTarget target, CancellationToken ct)
    {
        var p = CheckPool(pool);
        if (target.Disk.IsBoot || target.Disk.IsSystem) throw Err("zfs.err.sistema");
        var dev = _vdevs.Resolve(target);
        ct.ThrowIfCancellationRequested();
        // Retomar: si el vdev ya es parte del pool (el add terminó y el proceso murió antes de anotarlo), no se repite.
        var path = "//?/" + dev;
        var st = ZpoolParsers.ParseStatus(Ok(await RunAsync($"status -P {p}", 120_000).ConfigureAwait(false), "status").StdOut);
        if (st.Leaves.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
        Ok(await RunAsync($"add {p} {dev}").ConfigureAwait(false), "add");
    }

    public async Task RemoveAsync(string pool, VdevTarget target, CancellationToken ct)
    {
        var p = CheckPool(pool);
        var path = _vdevs.ResolvePath(target);
        ct.ThrowIfCancellationRequested();
        // Retomar: si el remove ya está en curso solo se espera; si el vdev ya no es hoja (ya se sacó) está dado por hecho.
        var antes = ZpoolParsers.ParseStatus(Ok(await RunAsync($"status -P {p}", 120_000).ConfigureAwait(false), "status").StdOut);
        if (!antes.RemoveInProgress)
        {
            if (!antes.Leaves.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
            Ok(await RunAsync($"remove {p} {path}").ConfigureAwait(false), "remove");
        }
        // zpool remove vuelve enseguida; la evacuación (copiar los datos al otro vdev) sigue en segundo plano.
        while (true)
        {
            var st = ZpoolParsers.ParseStatus(Ok(await RunAsync($"status -P {p}", 120_000).ConfigureAwait(false), "status").StdOut);
            if (!st.RemoveInProgress)
            {
                if (st.Leaves.Contains(path, StringComparer.OrdinalIgnoreCase)) throw Err("zfs.err.remove.sigue", path);
                return;
            }
            await _delay(Poll, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Flujo que anda (validado en VM): la partición ya se agrandó con Resize-Partition; export, import y recién ahí
    /// <c>online -e pool //?/HarddiskNPartitionM</c> (autoexpand=on no crece solo y online -e sin el export/import no hace nada).
    /// El vdev se resuelve DESPUÉS del import porque la numeración pudo cambiar.
    /// </summary>
    public async Task OnlineExpandAsync(string pool, VdevTarget target, CancellationToken ct)
    {
        var p = CheckPool(pool);
        await ExportAsync(p, ct).ConfigureAwait(false);
        await ImportAsync(p, ct).ConfigureAwait(false);
        var path = _vdevs.ResolvePath(target);
        ct.ThrowIfCancellationRequested();
        Ok(await RunAsync($"online -e {p} {path}").ConfigureAwait(false), "online");
    }

    public async Task ScrubAsync(string pool, IProgressSink progress, CancellationToken ct)
    {
        var p = CheckPool(pool);
        var statusAntes = ZpoolParsers.ParseStatus(Ok(await RunAsync($"status {p}", 120_000).ConfigureAwait(false), "status").StdOut).Scan;
        var antes = statusAntes.Raw;
        // Retomar: si ya hay un scrub corriendo (de la corrida anterior) no se lanza otro: solo se espera.
        bool yaCorre = statusAntes.Kind == ZpoolScanKind.ScrubInProgress;
        if (!yaCorre) Ok(await RunAsync($"scrub {p}").ConfigureAwait(false), "scrub");
        bool visto = yaCorre; int sinArrancar = 0;
        try
        {
            while (true)
            {
                var st = ZpoolParsers.ParseStatus(Ok(await RunAsync($"status {p}", 120_000).ConfigureAwait(false), "status").StdOut);
                var s = st.Scan;
                if (s.Kind == ZpoolScanKind.ScrubInProgress)
                {
                    visto = true;
                    var pct = s.PercentDone ?? 0;
                    progress.Report(new ProgressInfo(_t("zfs.scrub.fase"), p, (long)(pct * 10), 1000, 0, 0, 0));
                }
                else if (s.Kind == ZpoolScanKind.ScrubCanceled && (visto || s.Raw != antes)) throw Err("zfs.err.scrub.cancelado", p);
                else if (s.Kind == ZpoolScanKind.ScrubFinished && (visto || s.Raw != antes))
                {
                    progress.Report(new ProgressInfo(_t("zfs.scrub.fase"), p, 1000, 1000, 0, 0, 0));
                    if (s.Errors > 0 || !(st.ErrorsText ?? "").StartsWith("No known data errors", StringComparison.OrdinalIgnoreCase))
                        throw Err("zfs.err.scrub.errores", p, s.Errors, st.ErrorsText ?? "");
                    progress.Log(Contracts.LogLevel.Info, _t("zfs.scrub.ok", p, s.Raw));
                    return;
                }
                else if (!visto && ++sinArrancar >= MaxSinArrancar) throw Err("zfs.err.scrub.noempezo", p);
                await _delay(Poll, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Si se cancela, el scrub sigue corriendo dentro de ZFS: se lo frena.
            try { RunSync($"scrub -s {p}", 60_000); } catch (Exception) { /* mejor esfuerzo */ }
            throw;
        }
    }

    public async Task ExportAsync(string pool, CancellationToken ct)
    {
        var p = CheckPool(pool);
        ct.ThrowIfCancellationRequested();
        Ok(await RunAsync($"export {p}").ConfigureAwait(false), "export");
    }

    /// <summary><paramref name="pool"/> es el nombre o el id numérico que muestra <see cref="DiscoverImportable"/>.</summary>
    public async Task ImportAsync(string pool, CancellationToken ct)
    {
        var arg = PoolIdRx().IsMatch(pool ?? "") ? pool! : CheckPool(pool);
        ct.ThrowIfCancellationRequested();
        Ok(await RunAsync($"import {arg}").ConfigureAwait(false), "import");
    }

    public async Task DestroyAsync(string pool, CancellationToken ct)
    {
        var p = CheckPool(pool);
        ct.ThrowIfCancellationRequested();
        Ok(await RunAsync($"destroy -f {p}").ConfigureAwait(false), "destroy");
        _known.Forget(p);
    }

    /// <summary>
    /// Deja el pool listo para volver a importarse solo: <c>zpool set cachefile= pool</c> (valor por defecto) y lo anota en la lista de pools conocidos
    /// de Nebula Director (<see cref="ZfsKnownPools"/>). Validado en VM (Windows 11 Pro, OpenZFS 2.4.4p1): acepta cachefile vacío (código 0, queda "-  default") y el pool convertido volvió solo tras reiniciar el invitado; si no vuelve, lo importa ImportKnownPoolsAsync al arrancar la app.
    /// </summary>
    public async Task PersistAsync(string pool, CancellationToken ct)
    {
        var p = CheckPool(pool);
        ct.ThrowIfCancellationRequested();
        Ok(await RunAsync($"set cachefile= {p}").ConfigureAwait(false), "set cachefile");
        _known.Remember(p);
    }

    /// <summary>Importa los pools conocidos que no están importados (tras reiniciar, la numeración HarddiskXPartitionY cambia y no hay auto-import). Devuelve los que importó.</summary>
    public async Task<IReadOnlyList<string>> ImportKnownPoolsAsync(CancellationToken ct)
    {
        var wanted = _known.Read();
        var done = new List<string>();
        if (wanted.Count == 0 || !_registry.Read().Installed) return done;
        var imported = ListPools().Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = wanted.Where(n => !imported.Contains(n)).ToList();
        if (missing.Count == 0) return done;
        var found = DiscoverImportable().Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var n in missing)
        {
            if (!found.Contains(n) || !IsValidPoolName(n)) continue;
            ct.ThrowIfCancellationRequested();
            await ImportAsync(n, ct).ConfigureAwait(false);
            done.Add(n);
        }
        return done;
    }
}
