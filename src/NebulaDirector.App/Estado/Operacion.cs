// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Concurrent;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Surface;
using LogLevel = NebulaDirector.Core.Contracts.LogLevel;

namespace NebulaDirector.App.Estado;

/// <summary>Lo que el diálogo muestra antes de aplicar: qué se va a hacer, los pasos y las advertencias.</summary>
internal sealed record PlanVista(string Resumen, IReadOnlyList<string> Pasos, IReadOnlyList<string> Avisos, bool Destructivo);

/// <summary>Cómo terminó. <see cref="Detalle"/> es texto largo (la salida de chkdsk); <see cref="RutaInforme"/> abre el informe HTML.</summary>
internal sealed record ResultadoOp(bool Ok, string Texto, string? Detalle = null, string? RutaInforme = null);

/// <summary>El valor que cargó el usuario no sirve (el mensaje ya está en su idioma).</summary>
internal sealed class ValidacionOp : Exception
{
    public ValidacionOp(string mensaje) : base(mensaje) { }
}

/// <summary>Una operación lista para planear y aplicar. Nada de esto debe correr en el hilo de la UI.</summary>
internal interface IOperacionUi
{
    Task<PlanVista> PlanearAsync();
    Task<ResultadoOp> AplicarAsync(IProgressSink progreso, CancellationToken ct);
}

/// <summary>Operación que borra discos enteros: antes de aplicar se pide, además de la palabra, la serie de cada uno (o su UniqueId si no tiene serie).</summary>
internal interface IConfirmaSeries
{
    IReadOnlyList<DiskInfo> DiscosAConfirmar { get; }

    /// <summary>La palabra y las series escritas, en el orden de <see cref="DiscosAConfirmar"/>. Se llama justo antes de aplicar.</summary>
    void GuardarConfirmacion(string palabra, IReadOnlyList<string> series);
}

/// <summary>Operación de disco o de partición: IDiskOps.Plan, y después ApplyAsync con el plan revalidado por el ejecutor.</summary>
internal sealed class OperacionDisco : IOperacionUi, IConfirmaSeries
{
    private readonly IDiskOps _ops;
    private readonly DiskOpRequest _pedido;
    private DiskOpPlan? _plan;

    public OperacionDisco(IDiskOps ops, DiskOpRequest pedido) { _ops = ops; _pedido = pedido; }

    /// <summary>El disco que toca la operación: si el plan es destructivo se pide su serie, igual que la consola (--confirm-serial).</summary>
    public IReadOnlyList<DiskInfo> DiscosAConfirmar => new[] { DiscoDe(_pedido) };

    public void GuardarConfirmacion(string palabra, IReadOnlyList<string> series) { }   // la ventana ya comprobó la palabra y la serie; el ejecutor revalida la identidad al aplicar

    internal static DiskInfo DiscoDe(DiskOpRequest r) => r switch
    {
        CreatePartition c => c.Disk, ConvertStyle c => c.Disk, InitializeDisk c => c.Disk, CleanDisk c => c.Disk,
        DeletePartition c => c.Partition.Disk, FormatPartition c => c.Partition.Disk, ChangeLetter c => c.Partition.Disk,
        ChangeLabel c => c.Partition.Disk, ResizePartition c => c.Partition.Disk, SetActive c => c.Partition.Disk,
        _ => throw new InvalidOperationException("Operación de disco desconocida: " + r.GetType().Name),
    };

    public async Task<PlanVista> PlanearAsync()
    {
        _plan = await Task.Run(() => _ops.Plan(_pedido)).ConfigureAwait(false);
        return new PlanVista(_plan.Summary, _plan.Steps, _plan.Warnings, _plan.Destructive);
    }

    public async Task<ResultadoOp> AplicarAsync(IProgressSink progreso, CancellationToken ct)
    {
        if (_plan is null) throw new InvalidOperationException("Falta planear antes de aplicar.");
        var plan = _plan;
        try
        {
            var r = await Task.Run(() => _ops.ApplyAsync(plan, progreso, ct), CancellationToken.None).ConfigureAwait(false);
            return Convertir(plan, r);
        }
        catch (OperationCanceledException) { return new ResultadoOp(false, Textos.T("fin.cancelado")); }
        catch (Exception e) { return new ResultadoOp(false, Textos.T("error.generico", e.Message)); }
    }

    internal static ResultadoOp Convertir(DiskOpPlan plan, Report r)
    {
        var fallas = Operaciones.Fallas(r);
        bool ok = !r.Aborted && !r.Entries.Any(e => e.Status == ReportStatus.Failed);
        if (ok) return new ResultadoOp(true, Textos.T("ui.op.ok", plan.Summary));
        var lineas = new List<string> { Textos.T("ui.op.fallo", plan.Summary) };
        if (r.Aborted) lineas.Add(Textos.T("fin.abortado", r.AbortReason ?? "?"));
        // Si la operacion se abortó por una falla, el motivo ya está en la línea de arriba: no se repite.
        lineas.AddRange(r.Aborted && r.AbortReason is { Length: > 0 } motivo ? fallas.Where(f => !f.Contains(motivo)) : fallas);
        return new ResultadoOp(false, string.Join(Environment.NewLine, lineas));
    }
}

/// <summary>chkdsk sobre una partición con letra o volumen. No borra nada: no pide la palabra de confirmación.</summary>
internal sealed class OperacionChequeo : IOperacionUi
{
    private readonly IVolumeCheck _chk;
    private readonly PartitionRef _particion;
    private readonly VolumeCheckMode _modo;
    private readonly string _objetivo;
    private readonly bool _esperaReinicio;
    private readonly IReportWriter? _informes;
    private readonly string _dirInformes;
    private readonly Func<string?>? _revalidar;

    /// <param name="revalidar">Relee el layout y devuelve el motivo por el que el disco o la partición ya no son los elegidos, o null si siguen igual. Se llama al planear y justo antes de lanzar chkdsk.</param>
    public OperacionChequeo(IVolumeCheck chk, PartitionRef particion, VolumeCheckMode modo, string objetivo, bool esperaReinicio,
                            IReportWriter? informes, string dirInformes, Func<string?>? revalidar = null)
    {
        _chk = chk; _particion = particion; _modo = modo; _objetivo = objetivo; _esperaReinicio = esperaReinicio;
        _informes = informes; _dirInformes = dirInformes; _revalidar = revalidar;
    }

    public async Task<PlanVista> PlanearAsync()
    {
        if (_revalidar is not null && await Task.Run(_revalidar).ConfigureAwait(false) is { } motivo) throw new InvalidOperationException(motivo);
        var avisos = new List<string>();
        if (_modo == VolumeCheckMode.Fix) avisos.Add(Textos.T("ui.op.chk.aviso.fix"));
        if (_esperaReinicio) avisos.Add(Textos.T("superficie.chk.sistema", _objetivo));
        var pasos = new[] { Textos.T("ui.op.chk.paso." + _modo.ToString().ToLowerInvariant(), _objetivo) };
        return new PlanVista(Textos.T("ui.op.chk.plan", _objetivo, Textos.T("ui.op.chk.modo." + _modo.ToString().ToLowerInvariant())),
                             pasos, avisos, false);
    }

    public async Task<ResultadoOp> AplicarAsync(IProgressSink progreso, CancellationToken ct)
    {
        var inicio = DateTime.UtcNow;
        try
        {
            // Antes de lanzar chkdsk (que puede desmontar el volumen) se relee el layout: si el disco o la partición cambiaron, no se corre nada.
            if (_revalidar is not null && await Task.Run(_revalidar, CancellationToken.None).ConfigureAwait(false) is { } motivo)
                return new ResultadoOp(false, motivo);
            var r = await Task.Run(() => _chk.RunAsync(_particion, _modo, progreso, ct), CancellationToken.None).ConfigureAwait(false);
            var res = ChkdskOutput.Parse(r.Output, r.ExitCode);
            var texto = Textos.T("superficie.chk." + res.Outcome, r.ExitCode);
            if (res.NoRecordsNote) texto += Environment.NewLine + Textos.T("superficie.chk.nota.spotfix");
            if (res.BadSectorKb > 0) texto += Environment.NewLine + Textos.T("superficie.chk.sectores", res.BadSectorKb);
            string? ruta = null;
            if (_informes is not null)
            {
                try { ruta = _informes.WriteHtml(SurfaceReports.FromCheck(_objetivo, _modo, r, inicio, DateTime.UtcNow), _dirInformes); }
                catch (Exception e) { texto += Environment.NewLine + Textos.T("superficie.informe.error", e.Message); }
            }
            bool ok = res.Outcome is ChkdskOutcome.Clean or ChkdskOutcome.Repaired or ChkdskOutcome.ScheduledOnRestart;
            return new ResultadoOp(ok, texto, r.Output, ruta);
        }
        catch (OperationCanceledException) { return new ResultadoOp(false, Textos.T("fin.cancelado")); }
        catch (Exception e) { return new ResultadoOp(false, Textos.T("error.generico", e.Message)); }
    }
}

/// <summary>Progreso y registro que se escriben desde otros hilos y se leen desde el timer de la UI.</summary>
internal sealed class ProgresoAcumulado : IProgressSink
{
    private readonly ConcurrentQueue<string> _log = new();
    private volatile ProgressInfo? _ultimo;

    public ProgressInfo? Ultimo => _ultimo;

    /// <summary>Se llama en el hilo que registra (no en el de la UI).</summary>
    public Action<LogLevel, string>? AlRegistrar { get; set; }

    public void Report(ProgressInfo p) => _ultimo = p;

    public void Log(LogLevel level, string message)
    {
        _log.Enqueue($"{DateTime.Now:HH:mm:ss} [{level}] {message}");
        AlRegistrar?.Invoke(level, message);
    }

    public IReadOnlyList<string> TomarLog()
    {
        var l = new List<string>();
        while (_log.TryDequeue(out var s)) l.Add(s);
        return l;
    }
}
