// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Hashing;
using NebulaDirector.Core.Native;

namespace NebulaDirector.Core.Copy;

/// <summary>Una corrida de Copia (todo el estado vive acá).</summary>
internal sealed class CopyRun
{
    private readonly CopyEngine _engine;
    private readonly CopyOptions _o;
    private readonly IConflictResolver _resolver;
    private readonly IProgressSink _progress;
    private readonly CancellationToken _userCt;
    private readonly CancellationTokenSource _abortCts = new();
    private readonly Report _report;

    private string _srcRoot = "", _origRoot = "", _dstRoot = "";
    private Journal? _journal;
    private string? _abortReason;
    private string _phase = "Preparando";
    private long _bytesDone, _bytesTotal, _itemsDone, _itemsTotal, _lastTick, _copied, _verified;
    private readonly Stopwatch _sw = Stopwatch.StartNew();
    private readonly object _progressLock = new(), _conflictLock = new();
    private ConflictDecision? _applyToAll;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<string?>> _links = new();
    private readonly List<string> _skippedDirs = new();
    private DestGuard _guard = null!;
    private ProtectedDacl? _protect;
    private DestinationProfile _profile;

    public CopyRun(CopyEngine engine, CopyOptions o, IConflictResolver resolver, IProgressSink progress, CancellationToken ct)
    {
        _engine = engine; _o = o; _resolver = resolver; _progress = progress; _userCt = ct;
        _report = new Report { Operation = "Copia", Source = o.Source, Destination = o.Destination, StartedUtc = DateTime.UtcNow };
    }

    public Report Execute()
    {
        ISnapshot? snap = null;
        bool finishedClean = false;
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_userCt, _abortCts.Token);
            var ct = linked.Token;
            string full = LongPath.Normalize(_o.Source);
            string destFull = LongPath.Normalize(_o.Destination);
            if (!Directory.Exists(full)) throw new AbortException($"El Origen no existe o no es una carpeta: {_o.Source}");
            if (string.Equals(full.TrimEnd('\\'), destFull.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                throw new AbortException("El Origen y el Destino son la misma carpeta.");

            _origRoot = LongPath.ToExtended(full).TrimEnd('\\');
            _dstRoot = LongPath.ToExtended(destFull).TrimEnd('\\');
            string? skipOriginal = _dstRoot.StartsWith(_origRoot + "\\", StringComparison.OrdinalIgnoreCase) ? _dstRoot : null;

            try { EnsureDirectory(_dstRoot); }
            catch (IOException e) { throw new AbortException($"No se pudo crear el Destino: {e.Message}"); }
            try { _guard = DestGuard.For(_dstRoot); }
            catch (IOException e) { throw new AbortException($"No se pudo resolver el Destino: {e.Message}"); }
            _profile = DestinationProfiles.Resolve(_o.DestinationProfile, _dstRoot);
            _protect = ProtectedDacl.CreateIfAdministrator();   // las carpetas nuevas nacen solo para admin+SYSTEM hasta la fase "Carpetas"

            _srcRoot = _origRoot;
            if (_o.UseSnapshot)
            {
                SetPhase("Instantánea");
                try
                {
                    snap = _engine.Snapshots.Create(Path.GetPathRoot(full)!);
                    _srcRoot = snap.MapPath(full).TrimEnd('\\');
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    throw new AbortException($"No se pudo crear la Instantánea del Origen: {e.Message}");
                }
            }

            SetPhase("Enumeración");
            var items = Scanner.Scan(_srcRoot, _origRoot, skipOriginal, _o.ReadRetries, _report, _progress, ct);
            _itemsTotal = items.Count;
            _bytesTotal = items.Where(i => i.Kind == ItemKind.File).Sum(i => i.Work);

            _journal = new Journal(_dstRoot);
            _journal.Open(full.TrimEnd('\\'));
            CheckFreeSpace(items);

            SetPhase("Copia");
            foreach (var it in items)
            {
                ct.ThrowIfCancellationRequested();
                if (it.Kind == ItemKind.File || UnderSkipped(it.Rel)) continue;
                if (it.Kind == ItemKind.Directory) Guard(it, () => ProcessDirectory(it, ct));
                else Guard(it, () => ProcessReparse(it, ct));
            }

            var files = items.Where(i => i.Kind == ItemKind.File && !UnderSkipped(i.Rel)).ToList();
            var po = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, _engine.MaxParallelFiles), CancellationToken = ct };
            Parallel.ForEach(files, po, it => Guard(it, () => ProcessFile(it, ct)));

            SetPhase("Carpetas");
            for (int i = items.Count - 1; i >= 0; i--)
            {
                var it = items[i];
                if (it.Kind != ItemKind.Directory || UnderSkipped(it.Rel) || _skippedDirs.Contains(it.Rel)) continue;
                ct.ThrowIfCancellationRequested();
                FinishDirectory(it);
            }
            finishedClean = true;
        }
        catch (OperationCanceledException)
        {
            _report.Aborted = true;
            _report.AbortReason = _abortReason ?? "Cancelado por el usuario";
        }
        catch (AggregateException ae) when (ae.InnerExceptions.All(x => x is OperationCanceledException))
        {
            _report.Aborted = true;
            _report.AbortReason = _abortReason ?? "Cancelado por el usuario";
        }
        catch (AbortException e)
        {
            _report.Aborted = true;
            _report.AbortReason = _abortReason ?? e.Message;
        }
        catch (Exception e)
        {
            _report.Aborted = true;
            _report.AbortReason = _abortReason ?? $"Error inesperado: {e.Message}";
        }
        finally
        {
            _protect?.Dispose();
            try { snap?.Dispose(); } catch (Exception e) { _progress.Log(LogLevel.Warning, $"No se pudo borrar la Instantánea: {e.Message}"); }
        }

        if (_abortReason is not null) { _report.Aborted = true; _report.AbortReason = _abortReason; }
        if (_report.Aborted) _progress.Log(LogLevel.Error, $"Copia abortada: {_report.AbortReason}");
        if (_journal is not null)
        {
            if (finishedClean && !_report.Aborted) _journal.Delete(); else _journal.Dispose();
        }
        _report.BytesCopied = Interlocked.Read(ref _copied);
        _report.BytesVerified = Interlocked.Read(ref _verified);
        _report.FinishedUtc = DateTime.UtcNow;
        SetPhase(_report.Aborted ? "Abortado" : "Terminado");
        Tick(null, true);
        return _report;
    }

    // ---- Utilidades de estado ----

    private void SetPhase(string phase) { _phase = phase; Tick(null, true); }

    private void Tick(string? current, bool force = false)
    {
        long now = Stopwatch.GetTimestamp();
        long last = Interlocked.Read(ref _lastTick);
        if (!force && now - last < Stopwatch.Frequency / 10) return;
        if (!force && Interlocked.CompareExchange(ref _lastTick, now, last) != last) return;
        double secs = Math.Max(_sw.Elapsed.TotalSeconds, 0.001);
        long done = Interlocked.Read(ref _bytesDone), total = Interlocked.Read(ref _bytesTotal);
        lock (_progressLock)
            _progress.Report(new ProgressInfo(_phase, current, Math.Min(done, total > 0 ? total : done), total,
                Interlocked.Read(ref _itemsDone), _itemsTotal, done / secs));
    }

    private void Warn(string m) => _progress.Log(LogLevel.Warning, m);

    private void SetAbort(string reason)
    {
        Interlocked.CompareExchange(ref _abortReason, reason, null);
        try { _abortCts.Cancel(); } catch (ObjectDisposedException) { }
    }

    private bool UnderSkipped(string rel)
    {
        if (_skippedDirs.Count == 0) return false;
        lock (_skippedDirs) return _skippedDirs.Any(d => rel.StartsWith(d + "\\", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Ejecuta un ítem: cualquier error inesperado queda como Failed; el aborto y la cancelación suben.</summary>
    private void Guard(Item it, Action action)
    {
        try { action(); }
        catch (OperationCanceledException) { throw; }
        catch (AbortException e) { SetAbort(e.Message); throw new OperationCanceledException(e.Message); }
        catch (Exception e)
        {
            _report.Add(new ReportEntry(it.Rel, ReportStatus.Failed, e.Message));
            _progress.Log(LogLevel.Error, $"{it.Rel}: {e.Message}");
        }
    }

    private void Delay(CancellationToken ct)
    {
        if (ct.WaitHandle.WaitOne(_engine.RetryDelayMs)) ct.ThrowIfCancellationRequested();
    }

    /// <summary>Reintenta según el tipo de error. true = hecho; false = falló la lectura del Origen (motivo en failReason); error de escritura = AbortException.</summary>
    private bool WithRetries(string item, Action attempt, CancellationToken ct, out string? failReason)
    {
        int r = 0, w = 0;
        failReason = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try { attempt(); return true; }
            catch (SourceReadException e)
            {
                if (r++ >= _o.ReadRetries) { failReason = e.Message; return false; }
                Warn($"{item}: {e.Message} (reintento {r}/{_o.ReadRetries})");
            }
            catch (DestWriteException e)
            {
                if (w++ >= _o.WriteRetries) throw new AbortException($"Error de escritura o Verificación en {item}: {e.Message}");
                Warn($"{item}: {e.Message} (reintento {w}/{_o.WriteRetries})");
            }
            Delay(ct);
        }
    }

    // ---- Espacio libre ----

    private void CheckFreeSpace(List<Item> items)
    {
        long need = 0;
        var seen = new HashSet<string>();
        foreach (var it in items.Where(i => i.Kind == ItemKind.File))
        {
            if (it.LinkKey is not null && !seen.Add(it.LinkKey)) continue;   // enlaces duros: una sola vez
            if (_journal!.Previous.TryGetValue(it.Rel, out var je) && je.Size == it.Size && je.SourceWrite == it.Write) continue;
            long size = (it.Attributes & (Win32.ATTR_SPARSE | Win32.ATTR_COMPRESSED)) != 0 ? Math.Min(it.Work, it.Size) : it.Size;
            var existing = Win32.TryGetAttributes(_dstRoot + "\\" + it.Rel);
            if (existing.HasValue && (existing.Value.dwFileAttributes & Win32.ATTR_DIRECTORY) == 0)
                size = Math.Max(0, size - Win32.Size(existing.Value));      // si ya hay algo del mismo tamaño no ocupa de más
            need += size;
        }
        if (!Win32.GetDiskFreeSpaceExW(_dstRoot + "\\", out ulong free, out _, out _))
        {
            Warn("No se pudo consultar el espacio libre del Destino; se sigue sin chequearlo.");
            return;
        }
        if ((ulong)need > free)
            throw new AbortException($"No hay espacio libre suficiente en el Destino: hacen falta {need:N0} bytes y hay {free:N0}.");
    }

    // ---- Carpetas ----

    public static void EnsureDirectory(string path, IntPtr security = default)
    {
        if (LongPath.IsVolumeRoot(path))
        {
            // Una raíz de volumen no se crea: tiene que existir (y se consulta con la barra final, "\\?\H:" sin barra es el dispositivo).
            if (Win32.TryGetAttributes(path.TrimEnd('\\') + "\\") is { } r && (r.dwFileAttributes & Win32.ATTR_DIRECTORY) != 0) return;
            throw new IOException($"No existe la raíz del volumen {path}");
        }
        if (Win32.TryGetAttributes(path) is { } a)
        {
            if ((a.dwFileAttributes & Win32.ATTR_DIRECTORY) != 0) return;
            throw new IOException($"Existe un archivo con el nombre de la carpeta {path}");
        }
        int cut = path.LastIndexOf('\\');
        if (cut > 6) EnsureDirectory(path[..cut], security);
        if (!Win32.CreateDirectoryW(path, security))
        {
            int err = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            if (err != Win32.ERROR_ALREADY_EXISTS) throw Win32.Error(err, $"No se pudo crear la carpeta {path}");
        }
    }

    private void ProcessDirectory(Item it, CancellationToken ct)
    {
        string src = Win32.Combine(_srcRoot, it.Rel), dst = Win32.Combine(_dstRoot, it.Rel);
        try
        {
            if (Win32.TryGetAttributes(dst) is { } a)
            {
                if ((a.dwFileAttributes & Win32.ATTR_DIRECTORY) == 0)
                {
                    lock (_skippedDirs) _skippedDirs.Add(it.Rel);
                    _report.Add(new ReportEntry(it.Rel, ReportStatus.Failed, "En el Destino hay un archivo con el nombre de esta carpeta; no se copia su contenido"));
                    return;
                }
                if ((a.dwFileAttributes & Win32.ATTR_REPARSE) != 0)
                {
                    // Una carpeta de reanálisis (junction/symlink) que ya estaba: no se entra ni se escribe a través de ella.
                    lock (_skippedDirs) _skippedDirs.Add(it.Rel);
                    _report.Add(new ReportEntry(it.Rel, ReportStatus.Failed, "Conflicto: en el Destino hay un enlace (junction o symlink) con el nombre de esta carpeta; no se entra ni se copia su contenido"));
                    return;
                }
            }
            if (!WithRetries(it.Rel, () =>
                {
                    try { EnsureDirectory(dst, _protect?.Attributes ?? IntPtr.Zero); }
                    catch (IOException e) { throw new DestWriteException(e.Message, e); }
                }, ct, out _)) return;
            try { _guard.VerifyPath(dst); }
            catch (UnsafeDestinationException) { lock (_skippedDirs) _skippedDirs.Add(it.Rel); throw; }
            if ((it.Attributes & Win32.ATTR_ENCRYPTED) != 0)
            {
                if (!DestinationProfiles.SupportsEfs(_profile))
                    _report.Add(new ReportEntry(it.Rel, ReportStatus.Ok, DestinationProfiles.Note(_profile, "cifrado EFS")));
                else if (!Win32.EncryptFileW(dst))
                    Warn($"No se pudo cifrar la carpeta {it.Rel} en el Destino.");
            }
            CopyAds(it.Rel, src, dst, ct);
        }
        finally { System.Threading.Interlocked.Increment(ref _itemsDone); Tick(it.Rel); }
    }

    private void CopyAds(string rel, string src, string dst, CancellationToken ct)
    {
        List<string> streams;
        try { streams = FileCopier.ListStreams(src); }
        catch (Exception e) { _report.Add(new ReportEntry(rel, ReportStatus.Failed, $"No se pudieron listar los streams: {e.Message}")); return; }
        foreach (var s in streams)
        {
            string item = rel + ":" + s;
            if (!DestinationProfiles.SupportsDirectoryAds(_profile))
            {
                _report.Add(new ReportEntry(item, ReportStatus.Ok, DestinationProfiles.Note(_profile, "stream alternativo (ADS) de carpeta")));
                continue;
            }
            try
            {
                bool ok = WithRetries(item, () =>
                    FileCopier.CopyStreamAds(src, dst, s, n => { }, n => Interlocked.Add(ref _verified, n), _engine.AfterWrite, Warn, _guard, ct),
                    ct, out string? reason);
                if (!ok)
                {
                    DeleteBestEffort(dst + ":" + s);
                    _report.Add(new ReportEntry(item, ReportStatus.Failed, reason));
                }
            }
            catch (FsLimitationException e)
            {
                // El Destino rechazó el stream de carpeta ("Incorrect function"): solo ese ítem, la corrida sigue.
                DeleteBestEffort(dst + ":" + s);
                _report.Add(_profile == DestinationProfile.Ntfs
                    ? new ReportEntry(item, ReportStatus.Failed, e.Message)
                    : new ReportEntry(item, ReportStatus.Ok, DestinationProfiles.Note(_profile, "stream alternativo (ADS) de carpeta") + ": " + e.Message));
            }
        }
    }

    private void FinishDirectory(Item it)
    {
        string src = Win32.Combine(_srcRoot, it.Rel), dst = Win32.Combine(_dstRoot, it.Rel);
        try
        {
            var meta = Win32.QueryMetaPath(src, false);
            string? note = Metadata.Apply(src, dst, false, meta, _guard);
            if (note is not null) Warn($"{it.Rel}: {note}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _report.Add(new ReportEntry(it.Rel, ReportStatus.Failed, $"No se pudieron copiar los metadatos de la carpeta: {e.Message}"));
        }
    }

    // ---- Conflictos ----

    private ConflictAction Decide(ConflictInfo info)
    {
        if (_o.ConflictMode == ConflictMode.Automatic) return ConflictAction.CreateNumbered;
        lock (_conflictLock)
        {
            if (_applyToAll is not null) return _applyToAll.Action;
            var d = _resolver.Resolve(info);
            if (d.ApplyToAll) _applyToAll = d;
            return d.Action;
        }
    }

    private static string NumberedPath(string path)
    {
        int cut = path.LastIndexOf('\\');
        string dir = path[..cut], name = path[(cut + 1)..];
        string ext = Path.GetExtension(name), stem = name[..^ext.Length];
        if (stem.Length == 0) { stem = name; ext = ""; }
        for (int n = 1; ; n++)
        {
            string candidate = $"{dir}\\{stem} ({n}){ext}";
            if (Win32.TryGetAttributes(candidate) is null) return candidate;
        }
    }

    private string RelOf(string dst) => dst[(_dstRoot.Length + 1)..];

    // ---- Archivos ----

    private void ProcessFile(Item it, CancellationToken ct)
    {
        string rel = it.Rel, src = Win32.Combine(_srcRoot, rel), dst = Win32.Combine(_dstRoot, rel);
        long counted = 0;
        void OnBytes(long n) { counted += n; Interlocked.Add(ref _bytesDone, n); Tick(rel); }
        long pendingVerified = 0;   // lo verificado en el intento en curso: se suma recién cuando el archivo entero salió bien
        void OnVerified(long n) => pendingVerified += n;
        TaskCompletionSource<string?>? claim = null;
        string? claimResult = null;
        bool started = false;
        try
        {
            // Retomar: lo verificado y sin cambios en el Origen se saltea.
            _journal!.Previous.TryGetValue(rel, out var je);
            if (je is not null && je.Size == it.Size && je.SourceWrite == it.Write
                && Win32.TryGetAttributes(Win32.Combine(_dstRoot, je.DestRel)) is { } pa
                && (pa.dwFileAttributes & Win32.ATTR_DIRECTORY) == 0 && Win32.Size(pa) == it.Size)
            {
                claimResult = Win32.Combine(_dstRoot, je.DestRel);
                _report.Add(new ReportEntry(rel, ReportStatus.Skipped, "Ya copiado y verificado en una corrida anterior (retomado)"));
                return;
            }

            // Enlaces duros: el primero copia, los demás esperan y se enlazan.
            string? firstDst = null;
            if (it.LinkKey is not null)
            {
                var mine = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
                var existing = _links.GetOrAdd(it.LinkKey, mine);
                if (ReferenceEquals(existing, mine)) claim = mine;
                else firstDst = existing.Task.GetAwaiter().GetResult();
            }

            bool replace = false;
            bool ours = _journal.Last.TryGetValue(rel, out var last) && last.State != "CONFLICTO"
                        && string.Equals(last.DestRel, rel, StringComparison.OrdinalIgnoreCase);
            if (Win32.TryGetAttributes(dst) is { } d1 && ours
                && (d1.dwFileAttributes & (Win32.ATTR_DIRECTORY | Win32.ATTR_REPARSE)) == 0)
                replace = true;   // lo escribió una corrida anterior nuestra (cambió el Origen o quedó a medias): se vuelve a copiar
            else if (Win32.TryGetAttributes(dst) is { } da)
            {
                bool dstIsDir = (da.dwFileAttributes & Win32.ATTR_DIRECTORY) != 0;
                bool dstIsLink = (da.dwFileAttributes & Win32.ATTR_REPARSE) != 0;   // un enlace del Destino nunca es "idéntico" ni se lee a través
                if (!dstIsDir && !dstIsLink && Win32.Size(da) == it.Size && SameContent(src, dst, ct))
                {
                    claimResult = dst;
                    _report.Add(new ReportEntry(rel, ReportStatus.Identical, "Ya existe en el Destino con el mismo contenido"));
                    return;
                }
                var action = Decide(new ConflictInfo(rel, it.Size, Win32.ToUtc(it.Write), Win32.Size(da), Win32.ToUtc(da.ftLastWriteTime.ToLong())));
                if (action == ConflictAction.Skip)
                {
                    _report.Add(new ReportEntry(rel, ReportStatus.Skipped, "Conflicto: ya existe en el Destino con distinto contenido; se salteó"));
                    return;
                }
                if (action == ConflictAction.Overwrite)
                {
                    if (dstIsDir)
                    {
                        _report.Add(new ReportEntry(rel, ReportStatus.Failed, "Conflicto: en el Destino hay una carpeta con ese nombre, no se puede pisar"));
                        return;
                    }
                    replace = true;
                }
                else dst = NumberedPath(dst);
            }
            string reasonSuffix = dst != Win32.Combine(_dstRoot, rel) ? $"Conflicto: se copió como {RelOf(dst)}" : "";

            if (firstDst is not null && TryHardLink(dst, firstDst, replace))
            {
                claimResult = dst;
                _report.Add(new ReportEntry(rel, ReportStatus.Ok, $"Enlace duro a {RelOf(firstDst)}"));
                _journal.Append(new JournalEntry(rel, it.Size, it.Write, "link", "OK", RelOf(dst)));
                return;
            }

            var profile = _profile;
            var profileNotes = new List<string>();
            var streamFailures = new List<string>();
            bool encrypted = (it.Attributes & Win32.ATTR_ENCRYPTED) != 0;
            if (encrypted && !DestinationProfiles.SupportsEfs(profile))
            {
                encrypted = false;
                profileNotes.Add(DestinationProfiles.Note(profile, "cifrado EFS") + "; se copió sin cifrar");
            }
            _journal.Append(new JournalEntry(rel, it.Size, it.Write, "", "INICIO", RelOf(dst)));
            started = true;
            FileMeta meta = default;
            string hash = "";
            bool deleteFirst = replace;   // reemplazar y reintentar = borrar lo que haya y crear de nuevo, nunca truncar
            bool copied;
            try
            {
                copied = WithRetries(rel, () =>
                {
                    pendingVerified = 0;
                    streamFailures.Clear();
                    try { meta = Win32.QueryMetaPath(src, false); }
                    catch (IOException e) { throw new SourceReadException(e.Message, e); }
                    if (!DestinationProfiles.SupportsNtfsCompression(profile) && (meta.Attributes & Win32.ATTR_COMPRESSED) != 0)
                    {
                        meta = meta with { Attributes = meta.Attributes & ~Win32.ATTR_COMPRESSED };
                        profileNotes.Add(DestinationProfiles.Note(profile, "compresión NTFS"));
                    }
                    if (encrypted)
                        hash = FileCopier.CopyEncrypted(src, dst, _journal.Directory, OnBytes, OnVerified, _engine.AfterWrite, _guard, ct);
                    else
                    {
                        bool del = deleteFirst;
                        deleteFirst = true;
                        hash = FileCopier.CopyData(src, dst, meta, del, OnBytes, OnVerified, _engine.AfterWrite, Warn, _guard, ct);
                        foreach (var s in FileCopier.ListStreams(src))
                        {
                            if (!DestinationProfiles.SupportsAds(profile))
                            {
                                profileNotes.Add(DestinationProfiles.Note(profile, "stream alternativo (ADS) " + s));
                                continue;
                            }
                            try { FileCopier.CopyStreamAds(src, dst, s, OnBytes, OnVerified, _engine.AfterWrite, Warn, _guard, ct); }
                            catch (FsLimitationException e)
                            {
                                // El Destino rechazó el stream: los datos del archivo quedan; con perfil Ntfs es un Failed de este ítem, con otro una nota.
                                DeleteBestEffort(dst + ":" + s);
                                if (profile == DestinationProfile.Ntfs) streamFailures.Add($"{s}: {e.Message}");
                                else profileNotes.Add(DestinationProfiles.Note(profile, "stream alternativo (ADS) " + s));
                            }
                        }
                    }
                }, ct, out string? failReason0);
                if (!copied)
                {
                    DeleteBestEffort(dst);
                    _report.Add(new ReportEntry(rel, ReportStatus.Failed, $"Error de lectura del Origen: {failReason0}"));
                    _progress.Log(LogLevel.Error, $"{rel}: {failReason0}");
                    return;
                }
            }
            catch (FsLimitationException e)
            {
                // Archivo cifrado en un Destino sin EFS (perfil Ntfs pero el volumen lo rechaza): Failed de ESTE ítem, la corrida sigue.
                DeleteBestEffort(dst);
                _report.Add(new ReportEntry(rel, ReportStatus.Failed, e.Message));
                _progress.Log(LogLevel.Error, $"{rel}: {e.Message}");
                return;
            }
            catch (DestExistsException)
            {
                // Otro ítem del Origen (nombres que solo difieren en mayúsculas) ya escribió este mismo nombre en el Destino: Conflicto, no se pisa.
                started = false;
                _journal.Append(new JournalEntry(rel, it.Size, it.Write, "", "CONFLICTO", ""));
                _report.Add(new ReportEntry(rel, ReportStatus.Failed, "Conflicto: ya existe en el Destino un archivo con ese nombre (otro ítem del Origen difiere solo en mayúsculas); no se copió"));
                return;
            }
            Interlocked.Add(ref _verified, pendingVerified);

            string? note;
            try { note = Metadata.Apply(src, dst, false, meta, _guard); }
            catch (UnsafeDestinationException) { DeleteBestEffort(dst); throw; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                claimResult = dst;
                Interlocked.Add(ref _copied, it.Size);
                _report.Add(new ReportEntry(rel, ReportStatus.Failed, $"Copiado y verificado, pero no se pudieron copiar los metadatos: {e.Message}"));
                return;
            }
            claimResult = dst;
            Interlocked.Add(ref _copied, it.Size);
            _journal.Append(new JournalEntry(rel, it.Size, it.Write, hash, "OK", RelOf(dst)));
            string? reason = string.Join("; ", new[] { reasonSuffix, note ?? "", string.Join("; ", profileNotes.Distinct()) }.Where(x => x.Length > 0));
            if (streamFailures.Count > 0)
                _report.Add(new ReportEntry(rel, ReportStatus.Failed, "Copiado y verificado, pero el Destino no soporta streams alternativos (ADS): " + string.Join("; ", streamFailures)));
            else
                _report.Add(new ReportEntry(rel, ReportStatus.Ok, reason.Length == 0 ? null : reason));
        }
        catch (UnsafeDestinationException) { if (started) DeleteBestEffort(dst); throw; }
        catch (Exception e) when (e is AbortException or OperationCanceledException) { if (started) DeleteBestEffort(dst); throw; }
        finally
        {
            claim?.TrySetResult(claimResult);
            if (counted < it.Work) Interlocked.Add(ref _bytesDone, it.Work - counted);
            Interlocked.Increment(ref _itemsDone);
            Tick(rel);
        }
    }

    private bool SameContent(string src, string dst, CancellationToken ct)
    {
        string a;
        try { a = FileHasher.HashFile(src, null, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) { throw new SourceReadException($"No se pudo leer el Origen para comparar: {e.Message}", e); }
        try { return a == FileHasher.HashFile(dst, null, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return false; }   // Destino ilegible: se trata como Conflicto
    }

    private bool TryHardLink(string dst, string first, bool replace)
    {
        if (replace) { Win32.SetFileAttributesW(dst, Win32.ATTR_NORMAL); Win32.DeleteFileW(dst); }
        if (Win32.CreateHardLinkW(dst, first, IntPtr.Zero))
        {
            try { _guard.VerifyPath(dst); }
            catch (UnsafeDestinationException) { DeleteBestEffort(dst); throw; }
            return true;
        }
        Warn($"No se pudo crear el enlace duro {RelOf(dst)} ({new Win32Exception().Message}); se copia como archivo aparte.");
        return false;
    }

    private static void DeleteBestEffort(string path)
    {
        try { Win32.SetFileAttributesW(path, Win32.ATTR_NORMAL); Win32.DeleteFileW(path); } catch { }
    }

    // ---- Puntos de reanálisis ----

    private void ProcessReparse(Item it, CancellationToken ct)
    {
        string rel = it.Rel, src = Win32.Combine(_srcRoot, rel), dst = Win32.Combine(_dstRoot, rel);
        bool isDir = (it.Attributes & Win32.ATTR_DIRECTORY) != 0;
        try
        {
            byte[] rp = null!;
            FileMeta meta = default;
            if (!WithRetries(rel, () =>
                {
                    try { rp = Metadata.ReadReparse(src); meta = Win32.QueryMetaPath(src, true); }
                    catch (IOException e) { throw new SourceReadException(e.Message, e); }
                }, ct, out string? failReason))
            {
                _report.Add(new ReportEntry(rel, ReportStatus.Failed, $"Error de lectura del Origen: {failReason}"));
                return;
            }

            string reason = "Punto de reanálisis copiado tal cual, sin seguirlo";
            if (Win32.TryGetAttributes(dst) is { } da)
            {
                if ((da.dwFileAttributes & Win32.ATTR_REPARSE) != 0)
                {
                    try
                    {
                        if (Metadata.ReadReparse(dst).AsSpan().SequenceEqual(rp))
                        {
                            _report.Add(new ReportEntry(rel, ReportStatus.Identical, "Ya existe en el Destino el mismo punto de reanálisis"));
                            return;
                        }
                    }
                    catch (IOException) { }
                }
                var action = Decide(new ConflictInfo(rel, 0, Win32.ToUtc(it.Write), Win32.Size(da), Win32.ToUtc(da.ftLastWriteTime.ToLong())));
                if (action == ConflictAction.Skip)
                {
                    _report.Add(new ReportEntry(rel, ReportStatus.Skipped, "Conflicto: ya existe en el Destino; se salteó"));
                    return;
                }
                if (action == ConflictAction.Overwrite)
                {
                    bool removed;
                    Win32.SetFileAttributesW(dst, Win32.ATTR_NORMAL);
                    removed = (da.dwFileAttributes & Win32.ATTR_DIRECTORY) != 0 ? Win32.RemoveDirectoryW(dst) : Win32.DeleteFileW(dst);
                    if (!removed)
                    {
                        _report.Add(new ReportEntry(rel, ReportStatus.Failed, "Conflicto: no se pudo reemplazar lo que hay en el Destino"));
                        return;
                    }
                }
                else { dst = NumberedPath(dst); reason += $"; Conflicto: se creó como {RelOf(dst)}"; }
            }

            string finalDst = dst;
            WithRetries(rel, () =>
            {
                try { CreateReparse(finalDst, rp, isDir); _guard.VerifyPath(finalDst); }
                catch (UnsafeDestinationException) { DeleteReparseBestEffort(finalDst, isDir); throw; }
                catch (IOException e) { DeleteReparseBestEffort(finalDst, isDir); throw new DestWriteException(e.Message, e); }
            }, ct, out _);

            try
            {
                string? note = Metadata.Apply(src, dst, true, meta, _guard);
                _report.Add(new ReportEntry(rel, ReportStatus.Ok, note is null ? reason : reason + "; " + note));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _report.Add(new ReportEntry(rel, ReportStatus.Failed, $"Se creó el enlace pero no se pudieron copiar los metadatos: {e.Message}"));
            }
        }
        finally { Interlocked.Increment(ref _itemsDone); Tick(rel); }
    }

    private static void CreateReparse(string dst, byte[] rp, bool isDir)
    {
        if (isDir)
        {
            if (!Win32.CreateDirectoryW(dst, IntPtr.Zero)) throw Win32.Error(System.Runtime.InteropServices.Marshal.GetLastWin32Error(), $"No se pudo crear {dst}");
        }
        else Win32.Open(dst, Win32.GENERIC_WRITE, Win32.CREATE_NEW, Win32.FLAG_OPEN_REPARSE_POINT, $"No se pudo crear {dst}").Dispose();

        bool fallback = false;
        try { Metadata.WriteReparse(dst, rp); }
        catch (IOException) when (Metadata.Tag(rp) == Win32.IO_REPARSE_TAG_SYMLINK)
        {
            // Sin el privilegio de crear symlinks: se recrea con la API que lo permite en modo desarrollador.
            DeleteReparseBestEffort(dst, isDir);
            Metadata.CreateSymlinkFromReparse(dst, rp, isDir);
            fallback = true;
        }
        var back = Metadata.ReadReparse(dst);
        if (fallback)
        {
            // El enlace recreado por la vía de respaldo se relee y se compara el destino del enlace.
            if (Metadata.Tag(back) != Win32.IO_REPARSE_TAG_SYMLINK || !Metadata.SameSymlinkTarget(rp, back))
                throw new IOException($"Verificación distinta del enlace simbólico recreado en {dst}");
            return;
        }
        if (!back.AsSpan().SequenceEqual(rp)) throw new IOException($"Verificación distinta del punto de reanálisis en {dst}");
    }

    private static void DeleteReparseBestEffort(string path, bool isDir)
    {
        try
        {
            Win32.SetFileAttributesW(path, Win32.ATTR_NORMAL);
            if (isDir) Win32.RemoveDirectoryW(path); else Win32.DeleteFileW(path);
        }
        catch { }
    }
}
