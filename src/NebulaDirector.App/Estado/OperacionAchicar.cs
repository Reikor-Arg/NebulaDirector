// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;

namespace NebulaDirector.App.Estado;

/// <summary>
/// Achicar la partición de Windows y, si se pidió, crear la partición nueva. Con partición nueva el plan pide BORRAR y la serie del disco,
/// igual que la consola (--confirm / --confirm-serial).
/// </summary>
internal sealed class OperacionAchicar : IOperacionUi, IConfirmaSeries
{
    private readonly ShrinkSystemService _svc;
    private readonly ShrinkSystemRequest _pedido;
    private ShrinkSystemPlan? _plan;

    public OperacionAchicar(ShrinkSystemService svc, ShrinkSystemRequest pedido) { _svc = svc; _pedido = pedido; }

    public IReadOnlyList<DiskInfo> DiscosAConfirmar => new[] { _pedido.System.Disk };

    public void GuardarConfirmacion(string palabra, IReadOnlyList<string> series) { }   // la ventana ya comprobó la palabra y la serie; el ejecutor revalida la identidad al aplicar

    public async Task<PlanVista> PlanearAsync()
    {
        _plan = await Task.Run(() => _svc.Plan(_pedido)).ConfigureAwait(false);
        return new PlanVista(_plan.Summary, _plan.Steps, _plan.Warnings, _plan.Destructive);
    }

    public async Task<ResultadoOp> AplicarAsync(IProgressSink progreso, CancellationToken ct)
    {
        if (_plan is null) throw new InvalidOperationException("Falta planear antes de aplicar.");
        var plan = _plan;
        try
        {
            var r = await Task.Run(() => _svc.ApplyAsync(plan, progreso, ct), CancellationToken.None).ConfigureAwait(false);
            var texto = Convertir(plan, r);
            if (texto.Ok && _svc.Pending().Count > 0) texto = texto with { Texto = texto.Texto + Environment.NewLine + Textos.T("achicar.res.recordar") };
            return texto;
        }
        catch (OperationCanceledException) { return new ResultadoOp(false, Textos.T("fin.cancelado")); }
        catch (Exception e) { return new ResultadoOp(false, Textos.T("error.generico", e.Message)); }
    }

    internal static ResultadoOp Convertir(ShrinkSystemPlan plan, Report r)
    {
        bool ok = !r.Aborted && !r.Entries.Any(e => e.Status == ReportStatus.Failed);
        if (ok) return new ResultadoOp(true, Textos.T("ui.op.ok", plan.Summary));
        var lineas = new List<string> { Textos.T("ui.op.fallo", plan.Summary) };
        if (r.Aborted) lineas.Add(Textos.T("fin.abortado", r.AbortReason ?? "?"));
        lineas.AddRange(Operaciones.Fallas(r));
        return new ResultadoOp(false, string.Join(Environment.NewLine, lineas));
    }
}
