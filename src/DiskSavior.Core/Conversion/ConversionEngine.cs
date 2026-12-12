using DiskSavior.Core.Clone;
using DiskSavior.Core.Contracts;
using DiskSavior.Core.DiskOps;
using DiskSavior.Core.Native;
using DiskSavior.Core.Snapshots;
using DiskSavior.Core.Zfs;

namespace DiskSavior.Core.Conversion;

/// <summary>
/// Conversión de una partición NTFS a ZFS (lz4) o Dev Drive en el mismo disco, con UNA sola copia (validado en VM: zpool add + zpool remove).
/// Máquina de estados con diario: cada paso completo se anota (fsync) y al retomar se saltea. Cada paso revalida la identidad del disco y de
/// la partición (IStorageApi.AssertDisk/AssertPartition) justo antes de tocar. Hasta borrar A todo se puede revertir; después solo se retoma.
/// </summary>
public sealed class ConversionEngine : IConversion
{
    private readonly IStorageApi _api;
    private readonly IDiskLayout _layout;
    private readonly ConversionPlanner _planner;
    private readonly IZfs _zfs;
    private readonly IZfsInstaller _installer;
    private readonly ICopyEngine _copy;
    private readonly ITreeVerifier _verifier;
    private readonly IPoolLetter _poolLetter;
    private readonly DiskText _t;
    private readonly string? _journalDir;

    public ConversionEngine(IStorageApi api, IDiskLayout layout, ConversionPlanner planner, IZfs zfs, IZfsInstaller installer,
                            ICopyEngine copy, ITreeVerifier verifier, IPoolLetter poolLetter, DiskText t, string? journalDir = null)
    {
        _api = api; _layout = layout; _planner = planner; _zfs = zfs; _installer = installer; _copy = copy;
        _verifier = verifier; _poolLetter = poolLetter; _t = t; _journalDir = journalDir;
    }

    /// <summary>Arma todo con Windows real.</summary>
    public static ConversionEngine CreateDefault(DiskText t)
    {
        var layout = new LayoutReader();
        var api = new WmiStorageApi(ProcessRunner.Default);
        var zfs = ZpoolCli.CreateDefault(t);
        var planner = new ConversionPlanner(layout, t, api.GetSupportedSize, () => zfs.ListPools().Select(p => p.Name).ToList());
        return new ConversionEngine(api, layout, planner, zfs, ZfsInstaller.CreateDefault(t), new Copy.CopyEngine(new VssSnapshotProvider()),
            new TreeVerifier(), ZfsPoolLetter.CreateDefault(t), t);
    }

    private Exception Err(string key, params object?[] args) => new InvalidOperationException(_t(key, args));

    public ConversionPlan Plan(PartitionRef source, ConversionTarget target) => _planner.Plan(source, target);

    public ConversionPlan? FindPending(DiskInfo disk) => ConversionJournal.ReadPlan(ConversionPlanner.JournalPathFor(disk, _journalDir));

    // ------------------------------------------------------------ corrida

    public Task<Report> RunAsync(ConversionPlan plan, ConversionConfirmer confirm, IProgressSink progress, CancellationToken ct) =>
        Task.Run(() => new Execution(this, plan, confirm, progress, ct).RunAsync(), CancellationToken.None);

    /// <summary>Resolver sin preguntas: el Destino de la conversión empieza vacío; si se retoma una copia, el archivo del Origen manda.</summary>
    private sealed class OverwriteResolver : IConflictResolver
    {
        public ConflictDecision Resolve(ConflictInfo info) => new(ConflictAction.Overwrite, true);
    }

    private sealed class NotConfirmedException : Exception { }

    private sealed class Execution
    {
        private readonly ConversionEngine _e;
        private readonly ConversionPlan _plan;
        private readonly ConversionConfirmer _confirm;
        private readonly IProgressSink _progress;
        private readonly CancellationToken _ct;
        private readonly Report _report;
        private ConversionJournal _j = null!;

        public Execution(ConversionEngine e, ConversionPlan plan, ConversionConfirmer confirm, IProgressSink progress, CancellationToken ct)
        {
            _e = e; _plan = plan; _confirm = confirm; _progress = progress; _ct = ct;
            var d = plan.Source.Disk;
            _report = new Report
            {
                Operation = e._t("discos.conv.informe.operacion"),
                Source = e._t("discos.conv.informe.origen", plan.SourceLetter, d.Number, d.Model, plan.Source.Number),
                Destination = e._t(plan.Target == ConversionTarget.Zfs ? "discos.conv.informe.destino.zfs" : "discos.conv.informe.destino.devdrive", plan.PoolName),
                StartedUtc = DateTime.UtcNow,
            };
        }

        private DiskText T => _e._t;
        private IStorageApi Api => _e._api;
        private Exception Err(string key, params object?[] args) => _e.Err(key, args);
        private bool Zfs => _plan.Target == ConversionTarget.Zfs;
        private bool SourceDeleted => _j.IsDone(ConversionStep.DeleteSource);
        private long End => ConversionPlanner.AlignDown(_plan.Source.Offset + _plan.SourceLength);

        public async Task<Report> RunAsync()
        {
            try
            {
                _j = new ConversionJournal(_plan);
                if (_j.OtherPlan) throw Err("discos.conv.err.pendiente", _plan.JournalPath);
            }
            catch (Exception e) when (e is not InvalidOperationException)
            {
                return Fail(e);
            }
            catch (InvalidOperationException e) { return Fail(e); }

            using (_j)
            {
                try
                {
                    _ct.ThrowIfCancellationRequested();
                    if (!_j.Resumed)
                    {
                        // Corrida nueva: el plan tiene que seguir siendo el de ahora (nada cambió desde que se mostró).
                        var fresh = _e._planner.Plan(_plan.Source, _plan.Target);
                        if (fresh.Fingerprint != _plan.Fingerprint) throw Err("discos.conv.err.plancambio");
                    }
                    else _progress.Log(LogLevel.Info, T("discos.conv.retomando", _j.Path));

                    await StepsAsync().ConfigureAwait(false);
                    _j.Complete();
                    _report.FinishedUtc = DateTime.UtcNow;
                    return _report;
                }
                catch (Exception e)
                {
                    bool cancelled = e is OperationCanceledException;
                    bool declined = e is NotConfirmedException;
                    _report.Aborted = true;
                    _report.AbortReason = cancelled ? T("discos.conv.informe.cancelado") : declined ? T("discos.conv.informe.noconfirmado") : e.Message;
                    if (!cancelled && !declined) { _report.Add(new ReportEntry(T("discos.conv.informe.operacion"), ReportStatus.Failed, e.Message)); _progress.Log(LogLevel.Error, e.Message); }

                    if (!SourceDeleted)
                    {
                        var ok = await RollbackAsync().ConfigureAwait(false);
                        _report.Add(new ReportEntry(T("discos.conv.informe.revertir"), ok ? ReportStatus.Ok : ReportStatus.Failed,
                            ok ? T("discos.conv.informe.revertido", _plan.SourceLetter) : T("discos.conv.informe.revertir.mal", _plan.SourceLetter)));
                        if (ok) _j.Complete();
                    }
                    else
                    {
                        _progress.Log(LogLevel.Warning, T("discos.conv.informe.retomar", _plan.SourceLetter));
                        _report.AbortReason += " " + T("discos.conv.informe.retomar", _plan.SourceLetter);
                    }
                    _report.FinishedUtc = DateTime.UtcNow;
                    try { Api.Refresh(); } catch (Exception) { /* mejor esfuerzo */ }
                    return _report;
                }
            }
        }

        private Report Fail(Exception e)
        {
            _report.Aborted = true; _report.AbortReason = e.Message; _report.FinishedUtc = DateTime.UtcNow;
            _report.Add(new ReportEntry(T("discos.conv.informe.operacion"), ReportStatus.Failed, e.Message));
            return _report;
        }

        // ---------------------------------------------------------- pasos

        private async Task StepsAsync()
        {
            for (int i = 0; i < _plan.StepIds.Count; i++)
            {
                var step = _plan.StepIds[i];
                // La confirmación nunca queda anotada: se vuelve a pedir hasta que A esté borrada.
                if (step == ConversionStep.Confirm ? SourceDeleted : _j.IsDone(step)) continue;
                _ct.ThrowIfCancellationRequested();
                var text = i < _plan.Steps.Count ? _plan.Steps[i] : step.ToString();
                _progress.Report(new ProgressInfo(text, null, 0, 0, i, _plan.StepIds.Count, 0));
                _progress.Log(LogLevel.Info, T("discos.conv.paso.n", i + 1, _plan.StepIds.Count, text));
                if (Zfs && step is ConversionStep.Verify or ConversionStep.AddFront or ConversionStep.RemoveTemp or ConversionStep.OnlineExpand
                                or ConversionStep.AssignLetter or ConversionStep.FinalScrub)
                    await EnsureImportedAsync().ConfigureAwait(false);
                await RunStepAsync(step).ConfigureAwait(false);
                if (step != ConversionStep.Confirm) _j.MarkDone(step);
                _report.Add(new ReportEntry(text, ReportStatus.Ok, null));
            }
            _progress.Report(new ProgressInfo(T("discos.conv.fase.listo"), null, 0, 0, _plan.StepIds.Count, _plan.StepIds.Count, 0));
        }

        private async Task RunStepAsync(ConversionStep step)
        {
            switch (step)
            {
                case ConversionStep.InstallZfs: await InstallZfsAsync().ConfigureAwait(false); break;
                case ConversionStep.ShrinkSource: ShrinkSource(); break;
                case ConversionStep.CreateTemp: CreateTemp(); break;
                case ConversionStep.CreatePool: await CreatePoolAsync().ConfigureAwait(false); break;
                case ConversionStep.FormatTemp: FormatTemp(); break;
                case ConversionStep.Copy: await CopyAsync().ConfigureAwait(false); break;
                case ConversionStep.Verify: await VerifyAsync().ConfigureAwait(false); break;
                case ConversionStep.Confirm: await ConfirmAsync().ConfigureAwait(false); break;
                case ConversionStep.DeleteSource: DeleteSource(); break;
                case ConversionStep.CreateFront: CreateFront(); break;
                case ConversionStep.AddFront: await _e._zfs.AddAsync(_plan.PoolName, FrontTarget(), _ct).ConfigureAwait(false); break;
                case ConversionStep.RemoveTemp: await _e._zfs.RemoveAsync(_plan.PoolName, TempTarget(), _ct).ConfigureAwait(false); break;
                case ConversionStep.DeleteTemp: DeleteTemp(); break;
                case ConversionStep.GrowFront: GrowFront(); break;
                case ConversionStep.OnlineExpand: await _e._zfs.OnlineExpandAsync(_plan.PoolName, FrontTarget(), _ct).ConfigureAwait(false); break;
                case ConversionStep.AssignLetter: await AssignLetterAsync().ConfigureAwait(false); break;
                case ConversionStep.FinalScrub: await _e._zfs.ScrubAsync(_plan.PoolName, _progress, _ct).ConfigureAwait(false); break;
                default: throw Err("discos.conv.err.paso", step);
            }
        }

        // ---------------------------------------------------------- lectura del layout

        private DiskView ReadDisk()
        {
            var dv = _e._layout.Read().FirstOrDefault(d => d.Disk.Number == _plan.Source.Disk.Number)
                     ?? throw Err("discos.err.disco.noexiste", _plan.Source.Disk.Number);
            if (!CloneSafety.Same(dv.Disk, _plan.Source.Disk)) throw Err("discos.err.disco.cambio", _plan.Source.Disk.Number);
            return dv;
        }

        private static PartitionView? At(DiskView dv, long offset) => dv.Partitions.FirstOrDefault(p => p.Info.Offset == offset);

        private static PartitionRef Ref(DiskView dv, PartitionView pv) => new(dv.Disk, pv.Info.Number, pv.Info.Offset, pv.Info.GptId);

        private PartitionView? FindSource(DiskView dv)
        {
            var pv = At(dv, _plan.Source.Offset);
            if (pv is null) return null;
            if (_plan.Source.GptId is { } g && pv.Info.GptId is { } cur && g != cur) return null;   // otra partición en el mismo lugar
            return pv;
        }

        private PartitionView? FindTemp(DiskView dv)
        {
            if (_j.FactLong("tempOffset") is not { } off) return null;
            var pv = At(dv, off);
            if (pv is null) return null;
            if (_j.FactGuid("tempGpt") is { } g && pv.Info.GptId is { } cur && g != cur) return null;
            return pv;
        }

        private PartitionView? FindFront(DiskView dv)
        {
            if (_j.FactLong("frontOffset") is not { } off) return null;
            var pv = At(dv, off);
            if (pv is null) return null;
            if (_j.FactGuid("frontGpt") is { } g && pv.Info.GptId is { } cur && g != cur) return null;
            return pv;
        }

        private VdevTarget TempTarget()
        {
            var dv = ReadDisk();
            var g = _j.FactGuid("tempGpt") ?? throw Err("discos.conv.err.singuid.temp");
            return new VdevTarget(dv.Disk, g);
        }

        private VdevTarget FrontTarget()
        {
            var dv = ReadDisk();
            var g = _j.FactGuid("frontGpt") ?? throw Err("discos.conv.err.singuid.temp");
            return new VdevTarget(dv.Disk, g);
        }

        private char FreeLetter()
        {
            var used = Api.LettersInUse();
            for (char c = 'Z'; c >= 'D'; c--)
                if (!used.Contains(c) && c != _plan.SourceLetter) return c;
            throw Err("discos.conv.err.sinletras");
        }

        private string Root(char letter) => letter + @":\";

        // ---------------------------------------------------------- pasos concretos

        private async Task InstallZfsAsync()
        {
            if (_e._installer.GetState() == ZfsInstallState.Installed) return;
            await _e._installer.InstallAsync(_progress, _ct).ConfigureAwait(false);
            var st = _e._installer.GetState();
            if (st == ZfsInstallState.NeedsReboot) throw Err("discos.conv.err.reiniciar");
            if (st != ZfsInstallState.Installed) throw Err("discos.conv.err.zfsnoinstalo");
        }

        private void ShrinkSource()
        {
            var dv = ReadDisk();
            var a = FindSource(dv) ?? throw Err("discos.err.part.noexiste", _plan.Source.Disk.Number, _plan.Source.Number);
            if (a.Info.Length > _plan.ShrunkLength)
            {
                var r = Ref(dv, a);
                Api.AssertPartition(r);
                var (min, _) = Api.GetSupportedSize(r);
                if (_plan.ShrunkLength < min) throw Err("discos.conv.err.minimo", ConversionPlanner.Size(min), ConversionPlanner.Size(_plan.ShrunkLength));
                Api.AssertPartition(r);
                Api.ResizePartition(r, _plan.ShrunkLength);
            }
            dv = ReadDisk();
            if (!dv.Unallocated.Any(u => u.Offset <= _plan.TempOffset && u.Offset + u.Length >= _plan.TempOffset + _plan.TempLength))
                throw Err("discos.err.sinhueco", ConversionPlanner.Size(_plan.TempLength), _plan.Source.Disk.Number);
        }

        private void CreateTemp()
        {
            var dv = ReadDisk();
            var pv = At(dv, _plan.TempOffset);
            long offset = _plan.TempOffset;
            if (pv is null)
            {
                Api.AssertDisk(dv.Disk);
                var created = Api.CreatePartition(dv.Disk, _plan.TempOffset, _plan.TempLength, null);
                offset = created.Offset;
                _j.SetFact("tempOffset", offset);
                if (offset != _plan.TempOffset) _progress.Log(LogLevel.Warning, T("discos.aviso.offset", offset, _plan.TempOffset));
                dv = ReadDisk();
                pv = At(dv, offset) ?? throw Err("discos.conv.err.notemp");
            }
            else _j.SetFact("tempOffset", offset);
            _j.SetFact("tempNumber", pv.Info.Number);
            if (pv.Info.GptId is { } g) _j.SetFact("tempGpt", g);
            else if (Zfs) throw Err("discos.conv.err.singuid.temp");
        }

        private async Task CreatePoolAsync()
        {
            var letter = FreeLetter();
            _j.SetFact("poolLetter", letter);
            if (_e._zfs.ListPools().Any(p => string.Equals(p.Name, _plan.PoolName, StringComparison.OrdinalIgnoreCase)))
                throw Err("discos.conv.err.pool.existe", _plan.PoolName);
            _j.SetFact("poolStarted", _plan.PoolName);
            var spec = new ZpoolSpec(_plan.PoolName, ZpoolLayout.Stripe, new[] { TempTarget() }, true, 12, letter);
            await _e._zfs.CreateAsync(spec, _ct).ConfigureAwait(false);
        }

        private void FormatTemp()
        {
            var dv = ReadDisk();
            var pv = FindTemp(dv) ?? throw Err("discos.conv.err.notemp");
            var r = Ref(dv, pv);
            var letter = FreeLetter();
            Api.AssertPartition(r);
            Api.AssignLetter(r, letter);
            _j.SetFact("tempLetter", letter);
            Api.AssertPartition(r);
            Api.FormatDevDrive(r, letter, string.IsNullOrEmpty(_plan.Label) ? null : _plan.Label);
        }

        private char DestLetter() =>
            (Zfs ? _j.Fact("poolLetter") : _j.Fact("tempLetter")) is { Length: 1 } s ? s[0] : throw Err("discos.conv.err.sinletradestino");

        private async Task CopyAsync()
        {
            var opts = new CopyOptions(Root(_plan.SourceLetter), Root(DestLetter()), ConflictMode.Automatic, true, 3, 3, DestinationProfile.Auto);
            var rep = await _e._copy.RunAsync(opts, new OverwriteResolver(), _progress, _ct).ConfigureAwait(false);
            _report.BytesCopied = rep.BytesCopied;
            _report.BytesVerified = rep.BytesVerified;
            if (rep.Aborted) throw Err("discos.conv.err.copia.aborto", rep.AbortReason ?? "?");
            var fallas = rep.Entries.Where(x => x.Status == ReportStatus.Failed).ToList();
            if (fallas.Count > 0)
                throw Err("discos.conv.err.copia.fallas", fallas.Count, fallas[0].Item, fallas[0].Reason ?? "");
        }

        private bool PoolImported() =>
            _e._zfs.ListPools().Any(p => string.Equals(p.Name, _plan.PoolName, StringComparison.OrdinalIgnoreCase));

        /// <summary>Al retomar, el proceso pudo morir entre un export y su import: el pool tiene que estar importado antes de seguir.</summary>
        private async Task EnsureImportedAsync()
        {
            if (!PoolImported()) await _e._zfs.ImportAsync(_plan.PoolName, _ct).ConfigureAwait(false);
        }

        private async Task VerifyAsync()
        {
            if (Zfs)
            {
                // El ARC puede contestar la relectura: export + import vacían la caché para que el hash salga del disco.
                await _e._zfs.ExportAsync(_plan.PoolName, _ct).ConfigureAwait(false);
                await _e._zfs.ImportAsync(_plan.PoolName, _ct).ConfigureAwait(false);
            }
            var res = await _e._verifier.VerifyAsync(Root(_plan.SourceLetter), Root(DestLetter()), T("discos.conv.fase.verificar"), _progress, _ct).ConfigureAwait(false);
            if (res.Differences.Count > 0)
                throw Err("discos.conv.err.verificar", res.Differences.Count, string.Join("; ", res.Differences.Take(5)));
            _progress.Log(LogLevel.Info, T("discos.conv.verificado", res.Files, res.Bytes));
            if (Zfs) await _e._zfs.ScrubAsync(_plan.PoolName, _progress, _ct).ConfigureAwait(false);
        }

        private async Task ConfirmAsync()
        {
            var token = await _confirm(_plan, _ct).ConfigureAwait(false);
            if (token is null || token.Fingerprint != _plan.Fingerprint) throw new NotConfirmedException();
            _ct.ThrowIfCancellationRequested();
        }

        private void DeleteSource()
        {
            var dv = ReadDisk();
            var a = FindSource(dv);
            if (a is null) return;   // retomando: ya estaba borrada
            var r = Ref(dv, a);
            Api.AssertPartition(r);
            Api.DeletePartition(r);
        }

        private void CreateFront()
        {
            var dv = ReadDisk();
            long offset = _plan.Source.Offset;
            var existing = At(dv, offset);
            if (existing is null)
            {
                long tempOff = _j.FactLong("tempOffset") ?? _plan.TempOffset;
                long len = ConversionPlanner.AlignDown(tempOff - offset);
                var hueco = dv.Unallocated.FirstOrDefault(u => u.Offset <= offset && u.Offset + u.Length > offset)
                            ?? throw Err("discos.err.sinhueco", ConversionPlanner.Size(len), _plan.Source.Disk.Number);
                len = Math.Min(len, hueco.Offset + hueco.Length - offset);
                if (len < ConversionPlanner.MiB) throw Err("discos.err.sinhueco", ConversionPlanner.Size(len), _plan.Source.Disk.Number);
                Api.AssertDisk(dv.Disk);
                var created = Api.CreatePartition(dv.Disk, offset, len, null);
                offset = created.Offset;
                dv = ReadDisk();
                existing = At(dv, offset) ?? throw Err("discos.conv.err.nofrente");
            }
            _j.SetFact("frontOffset", offset);
            _j.SetFact("frontNumber", existing.Info.Number);
            _j.SetFact("frontLength", existing.Info.Length);
            _j.SetFact("frontGpt", existing.Info.GptId ?? throw Err("discos.conv.err.singuid.temp"));
        }

        private void DeleteTemp()
        {
            var dv = ReadDisk();
            var b = FindTemp(dv);
            if (b is null) return;   // retomando: ya estaba borrada
            var r = Ref(dv, b);
            Api.AssertPartition(r);
            Api.DeletePartition(r);
        }

        private void GrowFront()
        {
            var dv = ReadDisk();
            var c = FindFront(dv) ?? throw Err("discos.conv.err.nofrente");
            var r = Ref(dv, c);
            long target = ConversionPlanner.AlignDown(End - c.Info.Offset);
            Api.AssertPartition(r);
            try { var (_, max) = Api.GetSupportedSize(r); if (max > 0 && max < target) target = ConversionPlanner.AlignDown(max); }
            catch (Exception e) when (e is not OperationCanceledException) { _progress.Log(LogLevel.Warning, T("discos.conv.aviso.sinmax", e.Message)); }
            if (target <= c.Info.Length) return;
            Api.AssertPartition(r);
            Api.ResizePartition(r, target);
        }

        private async Task AssignLetterAsync()
        {
            if (Zfs)
            {
                await _e._poolLetter.SetAsync(_plan.PoolName, _plan.SourceLetter, _ct).ConfigureAwait(false);
                return;
            }
            var dv = ReadDisk();
            var b = FindTemp(dv) ?? throw Err("discos.conv.err.notemp");
            var r = Ref(dv, b);
            Api.AssertPartition(r);
            if (Api.CurrentLetter(r) is { } cur)
            {
                if (cur == _plan.SourceLetter) return;
                Api.RemoveLetter(r, cur);
            }
            Api.AssertPartition(r);
            Api.AssignLetter(r, _plan.SourceLetter);
        }

        // ---------------------------------------------------------- revertir (solo antes de borrar A)

        /// <summary>Deshace lo creado: pool, partición B y el achique de A. Cada paso es de mejor esfuerzo y no se cancela. true = todo bien.</summary>
        private async Task<bool> RollbackAsync()
        {
            bool ok = true;
            _progress.Log(LogLevel.Warning, T("discos.conv.revirtiendo", _plan.SourceLetter));
            void Mal(Exception e) { ok = false; _progress.Log(LogLevel.Error, T("discos.conv.revertir.error", e.Message)); }

            if (Zfs && _j.Fact("poolStarted") is { } pool)
            {
                try
                {
                    if (_e._zfs.ListPools().Any(p => string.Equals(p.Name, pool, StringComparison.OrdinalIgnoreCase)))
                        await _e._zfs.DestroyAsync(pool, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception e) { Mal(e); }
            }
            try
            {
                var dv = ReadDisk();
                if (FindTemp(dv) is { } b)
                {
                    var r = Ref(dv, b);
                    Api.AssertPartition(r);
                    Api.DeletePartition(r);
                    try { Api.Refresh(); } catch (Exception) { /* mejor esfuerzo */ }
                }
            }
            catch (Exception e) { Mal(e); }
            try
            {
                var dv = ReadDisk();
                if (FindSource(dv) is { } a && a.Info.Length < _plan.SourceLength)
                {
                    var r = Ref(dv, a);
                    Api.AssertPartition(r);
                    long target = _plan.SourceLength;
                    try { var (_, max) = Api.GetSupportedSize(r); if (max > 0 && max < target) target = max; }
                    catch (Exception e) when (e is not OperationCanceledException) { /* se intenta con el largo original */ }
                    Api.AssertPartition(r);
                    Api.ResizePartition(r, target);
                }
            }
            catch (Exception e) { Mal(e); }
            return ok;
        }
    }
}
