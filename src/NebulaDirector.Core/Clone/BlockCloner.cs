// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.IO.Hashing;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.Core.Clone;

/// <summary>Error de escritura o Verificación que no se arregló con los reintentos: hay que abortar el Clon.</summary>
public sealed class CloneAbortException : Exception
{
    public CloneAbortException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Copia tramos del Origen al Destino en crudo, con Verificación por bloque: se escribe un lote, se hace
/// FlushFileBuffers, se reabre el Destino sin caché y se compara XxHash128 contra el hash calculado al leer el Origen.
/// </summary>
internal sealed unsafe class BlockCloner
{
    private readonly string _dstPath;
    private readonly CloneJournal _journal;
    private readonly Report _report;
    private readonly IProgressSink _progress;
    private readonly int _readRetries, _writeRetries;
    private readonly CancellationToken _ct;
    private readonly int _chunk;
    private readonly long _batchBytes;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private long _lastReport;

    public BlockCloner(string dstPath, CloneJournal journal, Report report, IProgressSink progress,
                       int readRetries, int writeRetries, CancellationToken ct,
                       int chunk = 4 * 1024 * 1024, long batchBytes = 256L * 1024 * 1024)
    {
        _dstPath = dstPath; _journal = journal; _report = report; _progress = progress;
        _readRetries = readRetries; _writeRetries = writeRetries; _ct = ct; _chunk = chunk; _batchBytes = batchBytes;
    }

    private sealed record Written(long SrcPos, long DstPos, int Length, UInt128 Hash);

    public static long Total(IEnumerable<CloneExtent> extents) => extents.Sum(e => e.Length);

    /// <summary>Copia todos los tramos. item es la etiqueta del Informe; phaseTotal los bytes del conjunto, para el progreso.</summary>
    public void Copy(RawDevice src, IReadOnlyList<CloneExtent> extents, string phase, string item, long itemsDone, long itemsTotal)
    {
        long total = Total(extents), done = 0;
        using var buf = new AlignedBuffer(_chunk);
        using var vbuf = new AlignedBuffer(_chunk);
        using var dst = RawDevice.Open(_dstPath, write: true, noBuffering: true, writeThrough: true);
        var batch = new List<Written>();
        long batchSize = 0;

        foreach (var e in extents)
        {
            for (long off = 0; off < e.Length; off += _chunk)
            {
                _ct.ThrowIfCancellationRequested();
                int len = (int)Math.Min(_chunk, e.Length - off);
                long sp = e.SrcPos + off, dp = e.DstPos + off;
                if (_journal.IsVerified(dp, len)) { done += len; Tick(phase, item, done, total, itemsDone, itemsTotal); continue; }

                if (!TryRead(src, sp, buf, len, item)) { done += len; continue; }
                var hash = XxHash128.HashToUInt128(buf.Span(len));
                WriteRetry(dst, dp, buf, len);
                _report.BytesCopied += len;
                batch.Add(new Written(sp, dp, len, hash));
                batchSize += len; done += len;
                Tick(phase, item, done, total, itemsDone, itemsTotal);
                if (batchSize >= _batchBytes) { FlushAndVerify(src, dst, batch, buf, vbuf, item); batch.Clear(); batchSize = 0; }
            }
        }
        if (batch.Count > 0) FlushAndVerify(src, dst, batch, buf, vbuf, item);
        _progress.Report(new ProgressInfo(phase, item, done, total, itemsDone, itemsTotal, Speed(done)));
    }

    private bool TryRead(RawDevice src, long pos, AlignedBuffer buf, int len, string item)
    {
        Exception? last = null;
        for (int a = 0; a <= _readRetries; a++)
        {
            try { src.ReadExact(pos, buf.Ptr, len); return true; }
            catch (IOException ex) { last = ex; _ct.ThrowIfCancellationRequested(); }
        }
        _report.Add(new ReportEntry($"{item} @{pos}", ReportStatus.Failed, $"Error de lectura del Origen tras {_readRetries} reintentos: {last?.Message}"));
        _progress.Log(LogLevel.Error, $"No pude leer el Origen en {pos} ({item}): {last?.Message}");
        return false;
    }

    private void WriteRetry(RawDevice dst, long pos, AlignedBuffer buf, int len)
    {
        Exception? last = null;
        for (int a = 0; a <= _writeRetries; a++)
        {
            try { dst.WriteExact(pos, buf.Ptr, len); return; }
            catch (IOException ex) { last = ex; _ct.ThrowIfCancellationRequested(); }
        }
        throw new CloneAbortException($"Error de escritura en el Destino (offset {pos}) tras {_writeRetries} reintentos: {last?.Message}", last);
    }

    private void FlushAndVerify(RawDevice src, RawDevice dst, List<Written> batch, AlignedBuffer buf, AlignedBuffer vbuf, string item)
    {
        try { dst.Flush(); }
        catch (IOException ex) { throw new CloneAbortException("FlushFileBuffers falló en el Destino: " + ex.Message, ex); }
        using var check = RawDevice.Open(_dstPath, write: false, noBuffering: true);   // reabierto sin caché
        foreach (var w in batch)
        {
            _ct.ThrowIfCancellationRequested();
            bool ok = Matches(check, w, vbuf);
            for (int a = 1; !ok && a <= _writeRetries; a++)
            {
                _progress.Log(LogLevel.Warning, $"Verificación distinta en el Destino (offset {w.DstPos}); reintento {a}/{_writeRetries}.");
                if (!TryRead(src, w.SrcPos, buf, w.Length, item))
                    throw new CloneAbortException($"No pude releer el Origen en {w.SrcPos} para reescribir el bloque con error.");
                WriteRetry(dst, w.DstPos, buf, w.Length);
                try { dst.Flush(); } catch (IOException ex) { throw new CloneAbortException("FlushFileBuffers falló: " + ex.Message, ex); }
                ok = Matches(check, w, vbuf);
            }
            if (!ok) throw new CloneAbortException($"La Verificación del Destino falló en el offset {w.DstPos} tras {_writeRetries} reintentos.");
            _journal.MarkVerified(w.DstPos, w.Length);
            _report.BytesVerified += w.Length;
        }
    }

    private static bool Matches(RawDevice check, Written w, AlignedBuffer vbuf)
    {
        try
        {
            check.ReadExact(w.DstPos, vbuf.Ptr, w.Length);
            return XxHash128.HashToUInt128(vbuf.Span(w.Length)) == w.Hash;
        }
        catch (IOException) { return false; }
    }

    private double Speed(long done) => _clock.Elapsed.TotalSeconds > 0 ? done / _clock.Elapsed.TotalSeconds : 0;

    private void Tick(string phase, string item, long done, long total, long itemsDone, long itemsTotal)
    {
        long now = _clock.ElapsedMilliseconds;
        if (now - _lastReport < 500) return;
        _lastReport = now;
        _progress.Report(new ProgressInfo(phase, item, done, total, itemsDone, itemsTotal, Speed(done)));
    }
}
