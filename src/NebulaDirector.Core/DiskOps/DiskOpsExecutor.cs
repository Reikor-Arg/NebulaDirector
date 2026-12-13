// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Native;

namespace NebulaDirector.Core.DiskOps;

/// <summary>
/// Aplica una operación de disco. Justo antes de cada cambio revalida (1) por WMI la identidad del disco, el offset y el GUID de la
/// partición y (2) las reglas del plan contra el layout de ahora. Al terminar (bien o mal) pide a Windows que relea el almacenamiento.
/// </summary>
public sealed class DiskOpsExecutor
{
    private readonly IStorageApi _api;
    private readonly DiskOpsPlanner _planner;
    private readonly IDiskLayout _layout;
    private readonly IProcessRunner _runner;
    private readonly DiskText _t;
    private readonly string _systemDir;

    public DiskOpsExecutor(IStorageApi api, DiskOpsPlanner planner, IDiskLayout layout, IProcessRunner runner, DiskText t,
                           string? systemDir = null)
    {
        _api = api; _planner = planner; _layout = layout; _runner = runner; _t = t;
        _systemDir = systemDir ?? Environment.SystemDirectory;
    }

    public Task<Report> ApplyAsync(DiskOpPlan plan, IProgressSink progress, CancellationToken ct) =>
        Task.Run(() => Apply(plan, progress, ct), ct);

    private Report Apply(DiskOpPlan plan, IProgressSink progress, CancellationToken ct)
    {
        var report = new Report
        {
            Operation = _t("discos.informe.operacion"),
            Source = plan.Summary,
            Destination = "",
            StartedUtc = DateTime.UtcNow,
        };
        try
        {
            ct.ThrowIfCancellationRequested();
            Run(plan, progress, report, ct);
        }
        catch (OperationCanceledException) { report.Aborted = true; report.AbortReason = _t("discos.informe.cancelado"); }
        catch (Exception e)
        {
            report.Aborted = true;
            report.AbortReason = e.Message;
            report.Add(new ReportEntry(plan.Summary, ReportStatus.Failed, e.Message));
            progress.Log(LogLevel.Error, e.Message);
        }
        finally
        {
            try { _api.Refresh(); } catch { }
            report.FinishedUtc = DateTime.UtcNow;
        }
        return report;
    }

    private void Done(IProgressSink progress, Report report, string step)
    {
        progress.Log(LogLevel.Info, step);
        report.Add(new ReportEntry(step, ReportStatus.Ok, null));
    }

    /// <summary>Identidad en vivo (WMI) y reglas del plan contra el layout actual, siempre antes de tocar.</summary>
    private DiskOpPlan Revalidate(DiskOpPlan plan, PartitionRef? partition, DiskInfo? disk)
    {
        if (partition is not null) _api.AssertPartition(partition); else _api.AssertDisk(disk!);
        var fresh = _planner.Plan(plan.Request);
        if (fresh.Destructive != plan.Destructive) throw new InvalidOperationException(_t("discos.err.plan.cambio"));
        return fresh;
    }

    private void Run(DiskOpPlan plan, IProgressSink progress, Report report, CancellationToken ct)
    {
        switch (plan.Request)
        {
            case CreatePartition r:
            {
                Revalidate(plan, null, r.Disk);
                var created = _api.CreatePartition(r.Disk, r.Offset, r.Length, r.Format);
                if (created.Offset != r.Offset) progress.Log(LogLevel.Warning, _t("discos.aviso.offset", ByteFormat.Format(created.Offset), ByteFormat.Format(r.Offset)));
                Done(progress, report, plan.Steps[0]);
                var p = new PartitionRef(r.Disk, created.Number, created.Offset, null);
                int i = 1;
                if (r.Format is { } fs)
                {
                    ct.ThrowIfCancellationRequested();
                    _api.AssertPartition(p);
                    _api.FormatVolume(p, fs, r.Label, full: false, integrity: false);
                    Done(progress, report, plan.Steps[i++]);
                }
                if (r.Letter is { } l)
                {
                    ct.ThrowIfCancellationRequested();
                    _api.AssertPartition(p);
                    _api.AssignLetter(p, char.ToUpperInvariant(l));
                    Done(progress, report, plan.Steps[i]);
                }
                break;
            }
            case DeletePartition r:
                Revalidate(plan, r.Partition, null);
                _api.DeletePartition(r.Partition);
                Done(progress, report, plan.Steps[0]);
                break;

            case FormatPartition r:
            {
                Revalidate(plan, r.Partition, null);
                if (r.DevDrive)
                {
                    var letter = _api.CurrentLetter(r.Partition);
                    if (letter is null)
                    {
                        letter = FreeLetter(_api.LettersInUse());
                        _api.AssertPartition(r.Partition);
                        _api.AssignLetter(r.Partition, letter.Value);
                    }
                    _api.AssertPartition(r.Partition);
                    _api.FormatDevDrive(r.Partition, letter.Value, r.Label);
                }
                else _api.FormatVolume(r.Partition, r.FileSystem, r.Label, full: !r.Quick, integrity: r.Integrity);
                foreach (var s in plan.Steps) Done(progress, report, s);
                break;
            }
            case ChangeLetter r:
            {
                Revalidate(plan, r.Partition, null);
                var current = _api.CurrentLetter(r.Partition);
                if (current is { } old) { _api.RemoveLetter(r.Partition, old); }
                if (r.NewLetter is { } nl)
                {
                    try
                    {
                        _api.AssertPartition(r.Partition);
                        _api.AssignLetter(r.Partition, char.ToUpperInvariant(nl));
                    }
                    catch
                    {
                        // Que no quede sin letra: se devuelve la anterior.
                        if (current is { } back) { try { _api.AssignLetter(r.Partition, back); } catch { } }
                        throw;
                    }
                }
                foreach (var s in plan.Steps) Done(progress, report, s);
                break;
            }
            case ChangeLabel r:
                Revalidate(plan, r.Partition, null);
                _api.SetLabel(r.Partition, r.Label);
                Done(progress, report, plan.Steps[0]);
                break;

            case ResizePartition r:
            {
                Revalidate(plan, r.Partition, null);
                var (min, max) = _api.GetSupportedSize(r.Partition);
                if (r.NewLength < min || r.NewLength > max)
                    throw new InvalidOperationException(_t("discos.err.tamano.rango", r.NewLength, min, max));
                _api.AssertPartition(r.Partition);
                _api.ResizePartition(r.Partition, r.NewLength);
                Done(progress, report, plan.Steps[0]);
                break;
            }
            case InitializeDisk r:
                Revalidate(plan, null, r.Disk);
                _api.Initialize(r.Disk, r.Style);
                Done(progress, report, plan.Steps[0]);
                break;

            case CleanDisk r:
                Revalidate(plan, null, r.Disk);
                _api.Clean(r.Disk);
                Done(progress, report, plan.Steps[0]);
                break;

            case ConvertStyle r:
            {
                Revalidate(plan, null, r.Disk);
                bool empty = _layout.Read().FirstOrDefault(d => d.Disk.Number == r.Disk.Number) is { } cur && DiskOpsPlanner.IsEmptyDisk(cur);
                if (empty)
                {
                    _api.ConvertEmpty(r.Disk, r.Target);
                    foreach (var s in plan.Steps) Done(progress, report, s);
                }
                else
                {
                    var exe = Path.Combine(_systemDir, "mbr2gpt.exe");
                    var v = _runner.Run(exe, $"/validate /disk:{r.Disk.Number} /allowFullOS");
                    if (v.ExitCode != 0) throw new InvalidOperationException(_t("discos.err.mbr2gpt.validar", v.ExitCode, v.Output.Trim()));
                    Done(progress, report, plan.Steps[0]);
                    ct.ThrowIfCancellationRequested();
                    _api.AssertDisk(r.Disk);
                    var c = _runner.Run(exe, $"/convert /disk:{r.Disk.Number} /allowFullOS");
                    if (c.ExitCode != 0) throw new InvalidOperationException(_t("discos.err.mbr2gpt.convertir", c.ExitCode, c.Output.Trim()));
                    Done(progress, report, plan.Steps[1]);
                }
                break;
            }
            case SetActive r:
                Revalidate(plan, r.Partition, null);
                _api.SetActive(r.Partition);
                Done(progress, report, plan.Steps[0]);
                break;

            default:
                throw new InvalidOperationException(_t("discos.err.operacion", plan.Request.GetType().Name));
        }
    }

    private static char FreeLetter(IReadOnlySet<char> used)
    {
        for (char c = 'Z'; c >= 'D'; c--) if (!used.Contains(c)) return c;
        throw new IOException("No quedan letras de unidad libres.");
    }
}

/// <summary>El contrato IDiskOps: planificador + ejecutor.</summary>
public sealed class DiskOpsService : IDiskOps
{
    private readonly DiskOpsPlanner _planner;
    private readonly DiskOpsExecutor _executor;

    public DiskOpsService(DiskOpsPlanner planner, DiskOpsExecutor executor) { _planner = planner; _executor = executor; }

    /// <summary>Arma todo con WMI real: layout, API de Storage y el runner de procesos por defecto.</summary>
    public static DiskOpsService CreateDefault(DiskText t)
    {
        var layout = new LayoutReader();
        var api = new WmiStorageApi(ProcessRunner.Default);
        var planner = new DiskOpsPlanner(layout, t, WindowsEdition.Current(), api.GetSupportedSize);
        return new DiskOpsService(planner, new DiskOpsExecutor(api, planner, layout, ProcessRunner.Default, t));
    }

    public DiskOpPlan Plan(DiskOpRequest request) => _planner.Plan(request);

    public Task<Report> ApplyAsync(DiskOpPlan plan, IProgressSink progress, CancellationToken ct) =>
        _executor.ApplyAsync(plan, progress, ct);
}
