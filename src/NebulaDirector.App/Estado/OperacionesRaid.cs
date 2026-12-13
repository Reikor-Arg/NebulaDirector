// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Estado;

/// <summary>Base de las operaciones de ZFS, Espacios, dinámicos y Conversión: el motor lanza InvalidOperationException/IOException con texto claro.</summary>
internal abstract class OperacionRaidBase : IOperacionUi, IConfirmaSeries
{
    protected string Palabra { get; private set; } = "";
    protected IReadOnlyList<string> Series { get; private set; } = Array.Empty<string>();

    /// <summary>Los discos que se borran enteros, para pedir la serie de cada uno. Vacío = solo la palabra.</summary>
    public virtual IReadOnlyList<DiskInfo> DiscosAConfirmar => Array.Empty<DiskInfo>();

    public void GuardarConfirmacion(string palabra, IReadOnlyList<string> series) { Palabra = palabra; Series = series; }

    protected static IReadOnlyList<DiskInfo> DiscosDe(IEnumerable<CandidatoRaid> miembros) =>
        miembros.Select(m => m.Disco).GroupBy(d => d.Number).Select(g => g.First()).OrderBy(d => d.Number).ToList();

    public abstract Task<PlanVista> PlanearAsync();
    protected abstract Task<ResultadoOp> EjecutarAsync(IProgressSink progreso, CancellationToken ct);

    public async Task<ResultadoOp> AplicarAsync(IProgressSink progreso, CancellationToken ct)
    {
        try { return await Task.Run(() => EjecutarAsync(progreso, ct), CancellationToken.None).ConfigureAwait(false); }
        catch (OperationCanceledException) { return new ResultadoOp(false, Textos.T("fin.cancelado")); }
        catch (Exception e) { return new ResultadoOp(false, Textos.T("error.generico", e.Message)); }
    }

    protected static ResultadoOp Ok(string texto) => new(true, texto);
}

internal sealed class OperacionZfsCrear : OperacionRaidBase
{
    private readonly IZfs _zfs; private readonly string _nombre; private readonly TipoRaid _tipo; private readonly char? _letra;
    private readonly IReadOnlyList<CandidatoRaid> _miembros;

    public OperacionZfsCrear(IZfs zfs, string nombre, TipoRaid tipo, char? letra, IReadOnlyList<CandidatoRaid> miembros)
    { _zfs = zfs; _nombre = nombre; _tipo = tipo; _letra = letra; _miembros = miembros; }

    public override IReadOnlyList<DiskInfo> DiscosAConfirmar => DiscosDe(_miembros);

    public override Task<PlanVista> PlanearAsync() => Task.FromResult(PlanesRaid.Zfs(_nombre, _tipo, _letra, _miembros));

    protected override async Task<ResultadoOp> EjecutarAsync(IProgressSink progreso, CancellationToken ct)
    {
        var targets = _miembros.Select(m => new VdevTarget(m.Disco, m.Particion!.GptId!.Value)).ToList();
        await _zfs.CreateAsync(new ZpoolSpec(_nombre, ReglasRaid.LayoutZfs(_tipo), targets, true, 12, _letra), ct).ConfigureAwait(false);
        return Ok(Textos.T("ui.raid.ok.zfs", _nombre));
    }
}

internal sealed class OperacionEspacioCrear : OperacionRaidBase
{
    private readonly IStorageSpaces _espacios; private readonly SpaceSpec _spec; private readonly IReadOnlyList<CandidatoRaid> _miembros;

    public OperacionEspacioCrear(IStorageSpaces espacios, SpaceSpec spec, IReadOnlyList<CandidatoRaid> miembros)
    { _espacios = espacios; _spec = spec; _miembros = miembros; }

    private IReadOnlyList<DiskInfo> Discos => _miembros.Select(m => m.Disco).ToList();
    public override IReadOnlyList<DiskInfo> DiscosAConfirmar => DiscosDe(_miembros);

    public override async Task<PlanVista> PlanearAsync()
    {
        var plan = await Task.Run(() => _espacios.Plan(_spec, Discos)).ConfigureAwait(false);
        return PlanesRaid.Espacio(_spec, plan, _miembros);
    }

    protected override async Task<ResultadoOp> EjecutarAsync(IProgressSink progreso, CancellationToken ct)
    {
        var avisos = new List<string>();
        Action<string> alAviso = avisos.Add;
        var ss = _espacios as NebulaDirector.Core.Raid.StorageSpaces;
        if (ss is not null) ss.Notice += alAviso;
        try { await _espacios.CreateSpaceAsync(_spec, Discos, ct).ConfigureAwait(false); }
        finally { if (ss is not null) ss.Notice -= alAviso; }
        return Ok(string.Join(Environment.NewLine, avisos.Prepend(Textos.T("ui.raid.ok.espacio", _spec.Name))));
    }
}

internal sealed class OperacionDinamicoCrear : OperacionRaidBase
{
    private readonly IDynamicDisks _dinamicos; private readonly DynamicVolumeKind _kind; private readonly WindowsEditionKind _edicion;
    private readonly IReadOnlyList<CandidatoRaid> _miembros;

    public OperacionDinamicoCrear(IDynamicDisks dinamicos, DynamicVolumeKind kind, WindowsEditionKind edicion, IReadOnlyList<CandidatoRaid> miembros)
    { _dinamicos = dinamicos; _kind = kind; _edicion = edicion; _miembros = miembros; }

    private IReadOnlyList<DiskInfo> Discos => _miembros.Select(m => m.Disco).ToList();
    public override IReadOnlyList<DiskInfo> DiscosAConfirmar => DiscosDe(_miembros);

    public override async Task<PlanVista> PlanearAsync()
    {
        var plan = await Task.Run(() => _dinamicos.Plan(_kind, Discos, _edicion)).ConfigureAwait(false);
        return PlanesRaid.Dinamico(_kind, plan, _miembros);
    }

    protected override async Task<ResultadoOp> EjecutarAsync(IProgressSink progreso, CancellationToken ct)
    {
        await _dinamicos.CreateAsync(_kind, Discos, ct).ConfigureAwait(false);
        return Ok(Textos.T("ui.raid.ok.dinamico"));
    }
}

public enum AccionPoolZfs { Scrub, Exportar, Importar, Destruir }

/// <summary>Scrub, exportar, importar y destruir un pool ZFS. Solo destruir borra datos.</summary>
internal sealed class OperacionZfsPool : OperacionRaidBase
{
    private readonly IZfs _zfs; private readonly AccionPoolZfs _accion; private readonly string _pool; private readonly IReadOnlyList<string> _vdevs;
    private readonly IReadOnlyList<DiskInfo> _discos;

    /// <param name="discos">Los discos que tienen miembros del pool: al destruirlo se pide la serie de cada uno.</param>
    public OperacionZfsPool(IZfs zfs, AccionPoolZfs accion, string pool, IReadOnlyList<string>? vdevs = null, IReadOnlyList<DiskInfo>? discos = null)
    { _zfs = zfs; _accion = accion; _pool = pool; _vdevs = vdevs ?? Array.Empty<string>(); _discos = discos ?? Array.Empty<DiskInfo>(); }

    public override IReadOnlyList<DiskInfo> DiscosAConfirmar => _accion == AccionPoolZfs.Destruir ? _discos : Array.Empty<DiskInfo>();

    private string K => _accion.ToString().ToLowerInvariant();

    public override Task<PlanVista> PlanearAsync()
    {
        var pasos = new List<string> { Textos.T("ui.zfs.paso." + K, _pool) };
        var avisos = new List<string>();
        if (_accion == AccionPoolZfs.Destruir)
        {
            pasos.AddRange(_vdevs.Select(v => Textos.T("ui.zfs.destruir.vdev", v)));
            avisos.Add(Textos.T("ui.zfs.aviso.destruir"));
        }
        if (_accion == AccionPoolZfs.Exportar) avisos.Add(Textos.T("ui.zfs.aviso.exportar"));
        if (_accion == AccionPoolZfs.Scrub) avisos.Add(Textos.T("ui.zfs.aviso.scrub"));
        return Task.FromResult(new PlanVista(Textos.T("ui.zfs.plan." + K, _pool), pasos, avisos, _accion == AccionPoolZfs.Destruir));
    }

    protected override async Task<ResultadoOp> EjecutarAsync(IProgressSink progreso, CancellationToken ct)
    {
        switch (_accion)
        {
            case AccionPoolZfs.Scrub: await _zfs.ScrubAsync(_pool, progreso, ct).ConfigureAwait(false); break;
            case AccionPoolZfs.Exportar: await _zfs.ExportAsync(_pool, ct).ConfigureAwait(false); break;
            case AccionPoolZfs.Importar: await _zfs.ImportAsync(_pool, ct).ConfigureAwait(false); break;
            default: await _zfs.DestroyAsync(_pool, ct).ConfigureAwait(false); break;
        }
        return Ok(Textos.T("ui.zfs.ok." + K, _pool));
    }
}

internal sealed class OperacionZfsInstalar : OperacionRaidBase
{
    private readonly IZfsInstaller _instalador;
    public OperacionZfsInstalar(IZfsInstaller instalador) { _instalador = instalador; }

    public override Task<PlanVista> PlanearAsync() => Task.FromResult(new PlanVista(
        Textos.T("ui.zfs.instalar.resumen"),
        new[] { Textos.T("ui.zfs.instalar.paso1"), Textos.T("ui.zfs.instalar.paso2"), Textos.T("ui.zfs.instalar.paso3") },
        new[] { Textos.T("ui.zfs.instalar.aviso.beta"), Textos.T("ui.zfs.instalar.aviso.licencia"), Textos.T("ui.zfs.instalar.aviso.reinicio") },
        false));

    protected override async Task<ResultadoOp> EjecutarAsync(IProgressSink progreso, CancellationToken ct)
    {
        await _instalador.InstallAsync(progreso, ct).ConfigureAwait(false);
        return Ok(Textos.T(_instalador.GetState() == ZfsInstallState.NeedsReboot ? "ui.zfs.instalar.ok.reinicio" : "ui.zfs.instalar.ok"));
    }
}

internal sealed class OperacionEspacioBorrar : OperacionRaidBase
{
    private readonly IStorageSpaces _espacios; private readonly StoragePoolInfo _pool;
    public OperacionEspacioBorrar(IStorageSpaces espacios, StoragePoolInfo pool) { _espacios = espacios; _pool = pool; }

    /// <summary>Los miembros del pool como discos (la serie es la que informa el pool, o su UniqueId).</summary>
    public override IReadOnlyList<DiskInfo> DiscosAConfirmar => (_pool.Members ?? Array.Empty<PoolMemberInfo>())
        .Select(m => new DiskInfo(m.DiskNumber, m.Model, m.Serial, m.SizeBytes, 0, 0, PartitionStyleKind.Raw, false, false, Array.Empty<PartitionInfo>(), m.UniqueId)).ToList();

    public override Task<PlanVista> PlanearAsync()
    {
        var pasos = (_pool.VirtualDisks ?? Array.Empty<VirtualDiskInfo>())
            .Select(v => Textos.T("ui.raid.borrar.vdisk", v.Name, Textos.T(PlanesRaid.Clave(v.Resiliency, v.DataCopies)), Formato.Bytes(v.SizeBytes))).ToList();
        pasos.AddRange((_pool.Members ?? Array.Empty<PoolMemberInfo>())
            .Select(m => Textos.T("ui.raid.plan.miembro.disco", m.DiskNumber, m.Model, m.Serial ?? m.UniqueId ?? "-", Formato.Bytes(m.SizeBytes))));
        return Task.FromResult(new PlanVista(Textos.T("raid.plan.borrar", _pool.Name, _pool.DiskNumbers.Count, _pool.VirtualDisks?.Count ?? 0),
            pasos, new[] { Textos.T("raid.aviso.borrar.datos") }, true));
    }

    protected override async Task<ResultadoOp> EjecutarAsync(IProgressSink progreso, CancellationToken ct)
    {
        await _espacios.DeleteAsync(_pool, ct).ConfigureAwait(false);
        return Ok(Textos.T("ui.raid.ok.borrar", _pool.Name));
    }
}

/// <summary>Conversión de una partición NTFS a ZFS o Dev Drive en el mismo disco. Termina con el informe HTML.</summary>
internal sealed class OperacionConversion : OperacionRaidBase
{
    private readonly IConversion _conversion; private readonly IReportWriter? _informes; private readonly PartitionRef _origen;
    private readonly ConversionTarget _destino; private readonly Func<ConversionPlan, Task<(string Palabra, string Serie)?>> _preguntar;
    private ConversionPlan? _plan; private bool _retoma; private readonly ConversionPlan? _pendiente;

    /// <param name="preguntar">Se llama cuando el motor va a borrar el NTFS (copia hecha y verificada): devuelve la palabra y la serie, o null si no se confirma.</param>
    public OperacionConversion(IConversion conversion, IReportWriter? informes, PartitionRef origen, ConversionTarget destino,
                               Func<ConversionPlan, Task<(string Palabra, string Serie)?>> preguntar)
    { _conversion = conversion; _informes = informes; _origen = origen; _destino = destino; _preguntar = preguntar; }

    /// <summary>Retoma una conversión que quedó a medias, tal como la guarda su diario (la partición NTFS puede que ya no exista). El disco se ubica por su serie.</summary>
    public OperacionConversion(IConversion conversion, IReportWriter? informes, ConversionPlan pendiente,
                               Func<ConversionPlan, Task<(string Palabra, string Serie)?>> preguntar)
        : this(conversion, informes, pendiente.Source, pendiente.Target, preguntar)
    { _pendiente = pendiente; }

    /// <summary>Las conversiones que quedaron a medias en cualquier disco (para ofrecer retomarlas aunque la partición NTFS ya no exista).</summary>
    public static IReadOnlyList<ConversionPlan> Pendientes(IConversion conversion) => conversion.ListPending();

    public override async Task<PlanVista> PlanearAsync()
    {
        var plan = await Task.Run(() =>
        {
            // Una conversión a medias de esta misma partición y destino se retoma; si no, se arma el plan de cero.
            if (_pendiente is not null) { _retoma = true; return _pendiente; }
            var pendiente = _conversion.FindPending(_origen.Disk);
            // Misma partición: número y offset (como en la consola); un diario de otra partición del mismo disco no se retoma.
            if (pendiente is not null && pendiente.Target == _destino && pendiente.Source.Number == _origen.Number
                && pendiente.Source.Offset == _origen.Offset) { _retoma = true; return pendiente; }
            return _conversion.Plan(_origen, _destino);
        }).ConfigureAwait(false);
        _plan = plan;
        var resumen = Textos.T("ui.conv.plan.resumen", _origen.Disk.Number, _origen.Number, Formato.Bytes(plan.SourceLength),
            Textos.T("ui.conv.destino." + _destino.ToString().ToLowerInvariant()));
        var pasos = new List<string> { Textos.T("ui.conv.plan.espacio", Formato.Bytes(plan.UsedBytes),
            Textos.T(plan.NeedsDoubleCopy ? "ui.conv.plan.copia2" : "ui.conv.plan.copia1")) };
        for (int i = 0; i < plan.Steps.Count; i++) pasos.Add($"{i + 1}. {plan.Steps[i]}");
        var avisos = new List<string>();
        if (_retoma) avisos.Add(Textos.T("ui.conv.aviso.retoma"));
        avisos.AddRange(plan.Warnings);
        if (plan.NeedsDoubleCopy) avisos.Add(Textos.T("ui.conv.aviso.doble"));
        avisos.AddRange(ReglasConversion.Limitaciones(_destino));
        avisos.Add(Textos.T("ui.conv.aviso.confirma"));
        avisos.Add(Textos.T("ui.conv.aviso.diario"));
        // No pide BORRAR acá: el motor lo pide después de copiar y verificar, justo antes de borrar el NTFS.
        return new PlanVista(resumen, pasos, avisos, false);
    }

    protected override async Task<ResultadoOp> EjecutarAsync(IProgressSink progreso, CancellationToken ct)
    {
        var plan = _plan ?? throw new InvalidOperationException("Falta planear antes de aplicar.");
        NebulaDirector.Core.DiskOps.DiskText t = (k, a) => Textos.T(k, a);
        // El motor pide la confirmación justo antes de borrar el NTFS; la palabra y la serie ya se pidieron en el plan.
        var r = await _conversion.RunAsync(plan,
            async (p, _) =>
            {
                var r = await _preguntar(p).ConfigureAwait(false);
                return r is { } v ? ConversionConfirmation.Create(p, v.Palabra, v.Serie, t) : null;
            }, progreso, ct).ConfigureAwait(false);
        string? ruta = null;
        string extra = "";
        if (_informes is not null)
        {
            try { ruta = _informes.WriteHtml(r, Operaciones.DirInformes); }
            catch (Exception e) { extra = Environment.NewLine + Textos.T("fin.informe.error", e.Message); }
        }
        bool ok = !r.Aborted && !r.Entries.Any(e => e.Status == ReportStatus.Failed);
        if (ok) return new ResultadoOp(true, Textos.T("ui.conv.ok", _origen.Disk.Number, _origen.Number) + extra, null, ruta);
        var lineas = new List<string> { Textos.T("ui.conv.fallo", _origen.Disk.Number, _origen.Number) };
        if (r.Aborted) lineas.Add(Textos.T("fin.abortado", r.AbortReason ?? "?"));
        lineas.AddRange(Operaciones.Fallas(r));
        lineas.Add(Textos.T("ui.conv.fallo.diario", plan.JournalPath));
        return new ResultadoOp(false, string.Join(Environment.NewLine, lineas) + extra, null, ruta);
    }
}
