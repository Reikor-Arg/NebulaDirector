// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.Core.Copy;

/// <summary>Motor de Copia: Origen (desde una Instantánea) → Destino, con Verificación de cada archivo.</summary>
public sealed class CopyEngine(ISnapshotProvider snapshots) : ICopyEngine
{
    internal ISnapshotProvider Snapshots { get; } = snapshots;

    /// <summary>Cuántos archivos se copian a la vez.</summary>
    public int MaxParallelFiles { get; set; } = 4;

    /// <summary>Espera entre reintentos (ms).</summary>
    public int RetryDelayMs { get; set; } = 200;

    /// <summary>Punto de prueba: se llama con la ruta del Destino después de escribirlo y antes de la Verificación.</summary>
    internal Action<string>? AfterWrite { get; set; }

    public Task<Report> RunAsync(CopyOptions options, IConflictResolver resolver, IProgressSink progress, CancellationToken ct) =>
        Task.Run(() => new CopyRun(this, options, resolver, progress, ct).Execute(), CancellationToken.None);
}
