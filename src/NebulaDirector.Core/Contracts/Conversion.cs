// SPDX-License-Identifier: GPL-3.0-or-later
namespace NebulaDirector.Core.Contracts;

/// <summary>ReFS solo existe como Dev Drive (ReFS común no anda en Windows Pro): el Plan rechaza ReFS y pide DevDrive.</summary>
public enum ConversionTarget { Zfs, DevDrive, ReFS }

/// <summary>
/// Pasos de la conversión en el mismo disco, en el orden en que corren. Cada uno completo queda en el diario para poder retomar.
/// Confirm nunca se anota como hecho: al retomar antes de borrar el NTFS se vuelve a pedir la confirmación.
/// </summary>
public enum ConversionStep
{
    InstallZfs, ShrinkSource, CreateTemp, CreatePool, FormatTemp, Copy, Verify, Confirm, DeleteSource,
    CreateFront, AddFront, RemoveTemp, DeleteTemp, GrowFront, OnlineExpand, AssignLetter, FinalScrub,
}

/// <param name="Source">La partición NTFS (A).</param>
/// <param name="StepIds">Los pasos que corren, en orden (Steps trae su texto, uno por cada uno).</param>
/// <param name="ShrunkLength">Largo al que se achica A.</param>
/// <param name="TempOffset">Dónde va la partición temporal B (al final de lo que ocupaba A).</param>
/// <param name="Fingerprint">Huella del plan: el diario y la confirmación solo valen para este plan.</param>
public sealed record ConversionPlan(PartitionRef Source, ConversionTarget Target, IReadOnlyList<string> Steps,
                                    IReadOnlyList<string> Warnings, bool NeedsDoubleCopy, string JournalPath,
                                    IReadOnlyList<ConversionStep> StepIds, char SourceLetter, long SourceLength, long UsedBytes,
                                    long ShrunkLength, long TempOffset, long TempLength, string PoolName, string Label, string Fingerprint);

/// <summary>
/// Prueba de que alguien confirmó BORRAR (o ERASE) y la serie del disco para ESTE plan. El motor no borra A sin una.
/// Se crea con <see cref="Create"/>, que valida la palabra y la serie.
/// </summary>
public sealed class ConversionConfirmation
{
    public string Fingerprint { get; }
    private ConversionConfirmation(string fingerprint) { Fingerprint = fingerprint; }

    /// <summary>Lanza InvalidOperationException (texto <c>discos.conv.err.confirm*</c>) si la palabra o la serie no valen.</summary>
    public static ConversionConfirmation Create(ConversionPlan plan, string? word, string? serial, DiskOps.DiskText t)
    {
        if (word is not ("BORRAR" or "ERASE")) throw new InvalidOperationException(t("discos.conv.err.confirm.palabra"));
        var d = plan.Source.Disk;
        var esperada = !string.IsNullOrWhiteSpace(d.Serial) ? d.Serial!.Trim() : (d.UniqueId ?? "").Trim();
        if (esperada.Length == 0 || string.IsNullOrWhiteSpace(serial) ||
            !string.Equals(esperada, serial.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(t("discos.conv.err.confirm.serie", d.Number, d.Model, esperada, serial ?? ""));
        return new ConversionConfirmation(plan.Fingerprint);
    }
}

/// <summary>Lo llama el motor justo antes de borrar A (paso 7). null = no se confirmó: se revierte todo.</summary>
public delegate Task<ConversionConfirmation?> ConversionConfirmer(ConversionPlan plan, CancellationToken ct);

/// <summary>Conversión de una partición NTFS a ZFS o Dev Drive sin cambiar de disco. Diario en %ProgramData%\NebulaDirector\estado\conversion-&lt;serie&gt;.tsv.</summary>
public interface IConversion
{
    /// <summary>Valida y explica; lanza InvalidOperationException con mensaje claro si no se puede. No toca nada.</summary>
    ConversionPlan Plan(PartitionRef source, ConversionTarget target);

    /// <summary>Plan guardado en el diario de una conversión que quedó a medias en ese disco (null si no hay).</summary>
    ConversionPlan? FindPending(DiskInfo disk);

    /// <summary>Todas las conversiones que quedaron a medias (en cualquier disco, aunque ya cambiara de número o la partición NTFS ya no exista). El disco se ubica por su serie al retomar.</summary>
    IReadOnlyList<ConversionPlan> ListPending() => Array.Empty<ConversionPlan>();

    /// <summary>
    /// Corre (o retoma) el plan. Si algo falla antes de borrar A, revierte lo creado y A queda intacta.
    /// Después de borrar A no hay vuelta atrás: el diario queda para retomar.
    /// </summary>
    Task<Report> RunAsync(ConversionPlan plan, ConversionConfirmer confirm, IProgressSink progress, CancellationToken ct);
}
