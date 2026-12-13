// SPDX-License-Identifier: GPL-3.0-or-later
using System.Buffers.Binary;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.Core.Clone;

/// <summary>Motor de Clon y Clon de sistema. Ver docs/DISENO.md, sección "Clon (datos y sistema)".</summary>
public sealed unsafe class CloneEngine : ICloneEngine
{
    private readonly IDiskEnumerator _disks;
    private readonly ISnapshotProvider _snapshots;
    private readonly ICopyEngine _copy;

    public int ReadRetries { get; init; } = 3;
    public int WriteRetries { get; init; } = 3;
    /// <summary>Carpeta del diario; null = %ProgramData%\NebulaDirector\estado (carpeta solo de administradores).</summary>
    public string? JournalDirectory { get; init; }

    public CloneEngine(IDiskEnumerator disks, ISnapshotProvider snapshots, ICopyEngine copy)
    {
        _disks = disks; _snapshots = snapshots; _copy = copy;
    }

    // ---------------------------------------------------------------- Plan

    public ClonePlan Plan(CloneOptions options)
    {
        var all = _disks.GetDisks();
        var src = all.FirstOrDefault(d => d.Number == options.SourceDisk)
            ?? throw new InvalidOperationException($"No existe el disco Origen {options.SourceDisk}.");
        var dst = all.FirstOrDefault(d => d.Number == options.DestinationDisk)
            ?? throw new InvalidOperationException($"No existe el disco Destino {options.DestinationDisk}.");
        return ClonePlanner.Plan(options, src, dst, HasWinload, UsedBytes);
    }

    internal static string? RootOf(PartitionInfo p)
    {
        if (!string.IsNullOrWhiteSpace(p.DriveLetter)) return char.ToUpperInvariant(p.DriveLetter.Trim()[0]) + @":\";
        if (!string.IsNullOrWhiteSpace(p.VolumePath)) return p.VolumePath.EndsWith('\\') ? p.VolumePath : p.VolumePath + @"\";
        return null;
    }

    private static bool HasWinload(PartitionInfo p)
    {
        var root = RootOf(p);
        if (root == null || !string.Equals(p.FileSystem, "NTFS", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            return File.Exists(root + @"Windows\System32\winload.exe") || File.Exists(root + @"Windows\System32\winload.efi");
        }
        catch { return false; }
    }

    private static long? UsedBytes(PartitionInfo p)
    {
        var root = RootOf(p);
        if (root == null) return null;
        return CloneNative.GetDiskFreeSpaceExW(root, out _, out var total, out var free) ? total - free : null;
    }

    // ---------------------------------------------------------------- Run

    public Task<Report> RunAsync(ClonePlan plan, IProgressSink progress, CancellationToken ct) =>
        Task.Run(() => RunCore(plan, progress, ct), CancellationToken.None);

    private sealed class AutoResolver : IConflictResolver
    {
        public ConflictDecision Resolve(ConflictInfo info) => new(ConflictAction.CreateNumbered, true);
    }

    private sealed class Ctx
    {
        public required ClonePlan Plan;
        public required Report Report;
        public required IProgressSink Progress;
        public required CancellationToken Ct;
        public CloneJournal Journal = null!;
        public readonly List<(int Part, long Offset, string Letter)> TempLetters = new();
        public bool Offline;
    }

    private Report RunCore(ClonePlan plan, IProgressSink progress, CancellationToken ct)
    {
        var report = new Report
        {
            Operation = plan.IsSystemClone ? "Clon de sistema" : "Clon",
            Source = $"Disco {plan.Source.Number} ({plan.Source.Model})",
            Destination = $"Disco {plan.Destination.Number} ({plan.Destination.Model})",
            StartedUtc = DateTime.UtcNow,
        };
        var cx = new Ctx { Plan = plan, Report = report, Progress = progress, Ct = ct };
        bool complete = false;
        try
        {
            Revalidate(plan);
            cx.Journal = new CloneJournal(plan, JournalDirectory);
            if (cx.Journal.Resumed) progress.Log(LogLevel.Info, "Retomo el Clon anterior: lo ya escrito y verificado se saltea.");
            else if (!cx.Journal.LayoutDone) PrepareDestination(cx);

            DiskTools.SetOffline(plan.Destination, true);
            cx.Offline = true;
            CopyPartitions(cx);
            DiskTools.SetOffline(plan.Destination, false);
            cx.Offline = false;

            FinishPartitions(cx);
            if (plan.IsSystemClone) ConfigureBoot(cx);
            complete = true;
        }
        catch (OperationCanceledException)
        {
            report.Aborted = true; report.AbortReason = "Cancelado por el usuario.";
        }
        catch (CloneAbortException ex)
        {
            report.Aborted = true; report.AbortReason = ex.Message;
            progress.Log(LogLevel.Error, ex.Message);
        }
        catch (Exception ex)
        {
            report.Aborted = true; report.AbortReason = ex.Message;
            progress.Log(LogLevel.Error, "Clon abortado: " + ex.Message);
        }
        finally
        {
            // Si se abortó con particiones a medio copiar, el Destino se deja OFFLINE a propósito: online, Windows montaría
            // volúmenes incompletos. Al retomar el Clon se vuelve a poner offline (idempotente) y sigue.
            if (cx.Offline)
                progress.Log(LogLevel.Warning, $"El disco Destino {plan.Destination.Number} queda OFFLINE porque hay particiones a medio copiar. No lo pongas online: volvé a correr el mismo Clon para retomarlo.");
            foreach (var (part, offset, letter) in cx.TempLetters)
            {
                try { DiskTools.RemoveLetter(plan.Destination, part, offset, letter); } catch { }
            }
            report.FinishedUtc = DateTime.UtcNow;
            if (complete && !report.Aborted) cx.Journal.Complete(); else cx.Journal?.Dispose();
        }
        return report;
    }

    // ---------------------------------------------------------------- Seguridad

    /// <summary>
    /// Vuelve a mirar los discos reales antes de escribir: el número de Destino tiene que seguir siendo el mismo disco
    /// (modelo, serie y tamaño del plan), no ser de arranque ni de sistema, ni el Origen.
    /// </summary>
    private void Revalidate(ClonePlan plan)
    {
        var all = _disks.GetDisks();
        var d = all.FirstOrDefault(x => x.Number == plan.Destination.Number)
            ?? throw new CloneAbortException($"El disco Destino {plan.Destination.Number} ya no existe. No escribí nada.");
        if (d.IsBoot || d.IsSystem)
            throw new CloneAbortException($"El disco {d.Number} es de arranque o de sistema: no se escribe. No escribí nada.");
        if (d.Number == plan.Source.Number)
            throw new CloneAbortException("Origen y Destino son el mismo disco. No escribí nada.");
        if (!CloneSafety.HasIdentity(plan.Destination))
            throw new CloneAbortException($"El disco Destino {plan.Destination.Number} no informa serie ni UniqueId: no se puede reconocer con seguridad. No escribí nada.");
        if (!CloneSafety.Same(d, plan.Destination))
            throw new CloneAbortException($"El disco {d.Number} ya no es el del plan (esperaba {CloneSafety.Describe(plan.Destination)}; " +
                                          $"encontré {CloneSafety.Describe(d)}). No escribí nada.");
        var s = all.FirstOrDefault(x => x.Number == plan.Source.Number);
        if (s == null || !CloneSafety.Same(s, plan.Source) || !CloneSafety.SamePartitions(s.Partitions, plan.Source.Partitions))
            throw new CloneAbortException($"El disco Origen {plan.Source.Number} cambió desde el plan (modelo, serie, tamaño o particiones). No escribí nada.");
    }

    // ---------------------------------------------------------------- Preparar Destino

    private void PrepareDestination(Ctx cx)
    {
        var plan = cx.Plan;
        cx.Progress.Report(new ProgressInfo("Preparando el Destino", null, 0, 0, 0, 0, 0));
        cx.Progress.Log(LogLevel.Info, $"Limpio e inicializo el disco {plan.Destination.Number} como {plan.TargetStyle}.");
        DiskTools.ClearAndInitialize(plan.Destination, plan.TargetStyle == PartitionStyleKind.Gpt);
        Revalidate(plan);
        WriteLayout(plan);
        cx.Journal.MarkLayout();
        cx.Progress.Log(LogLevel.Info, "Layout de particiones escrito con GUIDs/firma nuevos.");
    }

    private static void WriteLayout(ClonePlan plan)
    {
        using var dev = RawDevice.Open(RawDevice.PhysicalPath(plan.Destination.Number), write: true, noBuffering: false, writeThrough: true);
        byte[] layout;
        if (plan.TargetStyle == PartitionStyleKind.Gpt)
        {
            var cur = new byte[DriveLayoutBuilder.HeaderSize + 128 * DriveLayoutBuilder.EntrySize + 4096];
            int err = dev.Ioctl(CloneNative.IOCTL_DISK_GET_DRIVE_LAYOUT_EX, null, cur, out _);
            if (err != 0) throw new IOException($"IOCTL_DISK_GET_DRIVE_LAYOUT_EX falló ({err}).");
            if (BinaryPrimitives.ReadUInt32LittleEndian(cur) != 1) throw new IOException("El Destino no quedó con tabla GPT tras inicializarlo.");
            long su = BinaryPrimitives.ReadInt64LittleEndian(cur.AsSpan(24));
            long ul = BinaryPrimitives.ReadInt64LittleEndian(cur.AsSpan(32));
            uint max = BinaryPrimitives.ReadUInt32LittleEndian(cur.AsSpan(40));
            long last = plan.Partitions.Max(p => p.NewOffset + p.NewLength);
            if (plan.Partitions.Min(p => p.NewOffset) < su || last > su + ul)
                throw new IOException("Las particiones del plan no entran en el área usable GPT del Destino.");
            layout = DriveLayoutBuilder.BuildGpt(plan, Guid.NewGuid(), su, ul, max);
        }
        else
        {
            layout = DriveLayoutBuilder.BuildMbr(plan, (uint)Random.Shared.NextInt64(1, uint.MaxValue));
        }
        int e = dev.Ioctl(CloneNative.IOCTL_DISK_SET_DRIVE_LAYOUT_EX, layout, null, out _);
        if (e != 0) throw new IOException($"IOCTL_DISK_SET_DRIVE_LAYOUT_EX falló ({e}).");
        dev.Ioctl(CloneNative.IOCTL_DISK_UPDATE_PROPERTIES, null, null, out _);

        // Verificar lo escrito contra el plan antes de esperar a Windows.
        var back = new byte[DriveLayoutBuilder.HeaderSize + 128 * DriveLayoutBuilder.EntrySize + 4096];
        int re = dev.Ioctl(CloneNative.IOCTL_DISK_GET_DRIVE_LAYOUT_EX, null, back, out int got);
        if (re != 0) throw new IOException($"IOCTL_DISK_GET_DRIVE_LAYOUT_EX falló al verificar el layout ({re}).");
        var mismatch = DriveLayoutBuilder.VerifyOffsets(plan, back, got);
        if (mismatch != null) throw new CloneAbortException(mismatch);

        DiskTools.RefreshStorage();
    }

    // ---------------------------------------------------------------- Copia en crudo

    private void CopyPartitions(Ctx cx)
    {
        var plan = cx.Plan;
        var cloner = new BlockCloner(RawDevice.PhysicalPath(plan.Destination.Number), cx.Journal, cx.Report, cx.Progress,
                                     ReadRetries, WriteRetries, cx.Ct);
        using var phys = RawDevice.Open(RawDevice.PhysicalPath(plan.Source.Number));
        int ss = plan.Source.LogicalSectorSize;
        for (int i = 0; i < plan.Partitions.Count; i++)
        {
            cx.Ct.ThrowIfCancellationRequested();
            var pp = plan.Partitions[i];
            if (pp.Method is ClonePlanner.MethodNew or ClonePlanner.MethodFiles) continue;
            string item = $"Partición {i + 1} ({pp.Method})";
            string phase = $"Copiando partición {i + 1} de {plan.Partitions.Count}";
            // Retomar es por partición entera: una partición terminada se saltea; una a medias se vuelve a copiar entera.
            if (cx.Journal.HasFlag($"done{i}"))
            {
                cx.Progress.Log(LogLevel.Info, $"{item}: ya estaba copiada y verificada en el intento anterior.");
                cx.Report.Add(new ReportEntry(item, ReportStatus.Ok, "Retomado: ya estaba completa."));
                continue;
            }
            Revalidate(plan);
            string method = pp.Method;
            if (method == ClonePlanner.MethodBlocks)
            {
                // Cada intento usa otra Instantánea: los tramos de un intento anterior no se pueden mezclar con los de este.
                cx.Journal.Discard(pp.NewOffset, pp.NewOffset + pp.NewLength);
                if (IsBitLocker(phys, pp, ss))
                {
                    method = ClonePlanner.MethodRaw;
                    cx.Journal.MarkFlag($"bl{i}");
                    cx.Progress.Log(LogLevel.Warning, $"{item}: es un volumen BitLocker; copio los sectores cifrados tal cual (Raw). El Destino queda cifrado igual que el Origen.");
                }
            }
            if (method == ClonePlanner.MethodBlocks && TryCopyBlocks(cx, cloner, phys, pp, i, item, phase, ss)) { }
            else
            {
                var ext = new List<CloneExtent> { new(pp.Source.Offset, pp.NewOffset, pp.Source.Length) };
                cloner.Copy(phys, ext, phase, item, i, plan.Partitions.Count);
            }
            PatchHiddenSectors(cx, pp, ss);
            cx.Journal.MarkFlag($"done{i}");
            cx.Report.Add(new ReportEntry(item, ReportStatus.Ok, null));
        }
    }

    private static bool IsBitLocker(RawDevice phys, PlannedPartition pp, int ss)
    {
        try
        {
            using var buf = new AlignedBuffer(Math.Max(ss, 4096));
            phys.ReadExact(pp.Source.Offset, buf.Ptr, ss);
            return CloneSafety.IsBitLockerBoot(buf.Span(ss));
        }
        catch (IOException) { return false; }
    }

    /// <summary>
    /// Clon MBR con la partición movida: el sector de arranque NTFS guarda HiddenSectors (sectores antes de la partición)
    /// y el cargador de arranque lo usa. Se corrige en el sector de arranque y en su copia del final.
    /// </summary>
    private static void PatchHiddenSectors(Ctx cx, PlannedPartition pp, int ss)
    {
        var plan = cx.Plan;
        if (plan.TargetStyle != PartitionStyleKind.Mbr || pp.NewOffset == pp.Source.Offset) return;
        long hidden = pp.NewOffset / ss;
        using var dev = RawDevice.Open(RawDevice.PhysicalPath(plan.Destination.Number), write: true, noBuffering: true, writeThrough: true);
        using var buf = new AlignedBuffer(Math.Max(ss, 4096));
        foreach (long pos in new[] { pp.NewOffset, pp.NewOffset + pp.NewLength - ss })
        {
            dev.ReadExact(pos, buf.Ptr, ss);
            if (!CloneSafety.PatchHiddenSectors(buf.Span(ss), hidden)) continue;
            dev.WriteExact(pos, buf.Ptr, ss);
            dev.Flush();
            cx.Progress.Log(LogLevel.Info, $"HiddenSectors del sector de arranque en {pos} puesto en {hidden}.");
        }
    }

    /// <summary>
    /// Raíz del volumen del Origen para esta partición, comprobada contra el disco: tiene que estar en el disco Origen
    /// y empezar en el offset del plan (la letra guardada en el plan pudo haber cambiado de volumen).
    /// </summary>
    private static string? VerifiedSourceRoot(ClonePlan plan, PlannedPartition pp, int index, bool preferGuid)
    {
        string? root = preferGuid && !string.IsNullOrWhiteSpace(pp.Source.VolumePath) ? RootOfVolumePath(pp.Source) : RootOf(pp.Source);
        if (root == null) return null;
        string? bad;
        try { bad = CloneSafety.CheckVolumeIsPartition(DiskTools.GetVolumeExtents(root), plan.Source.Number, pp.Source.Offset); }
        catch (IOException ex) { throw new CloneAbortException($"Partición {index + 1}: no pude comprobar el volumen {root} del Origen: {ex.Message}", ex); }
        if (bad != null)
            throw new CloneAbortException($"Partición {index + 1}: el volumen {root} ya no es el de la partición del plan ({bad}). No copio.");
        return root;
    }

    private static string RootOfVolumePath(PartitionInfo p) => p.VolumePath!.EndsWith('\\') ? p.VolumePath : p.VolumePath + @"\";

    private bool TryCopyBlocks(Ctx cx, BlockCloner cloner, RawDevice phys, PlannedPartition pp, int index, string item, string phase, int ss)
    {
        var root = VerifiedSourceRoot(cx.Plan, pp, index, preferGuid: true);
        if (root == null) return false;
        using var snap = _snapshots.Create(root);
        using var vol = RawDevice.Open(snap.DeviceObject);
        using var boot = new AlignedBuffer(Math.Max(ss, 4096));
        vol.ReadExact(0, boot.Ptr, ss);
        var b = boot.Span(ss);
        if (!CloneSafety.IsNtfsBoot(b))
        {
            cx.Progress.Log(LogLevel.Warning, $"{item}: el volumen no tiene sector de arranque NTFS; lo copio en crudo.");
            return false;
        }
        int bps = BinaryPrimitives.ReadUInt16LittleEndian(b[0x0B..]);
        int spcRaw = b[0x0D];
        int spc = spcRaw > 0x80 ? 1 << (256 - spcRaw) : spcRaw;
        long totalSectors = BinaryPrimitives.ReadInt64LittleEndian(b[0x28..]);
        long cs = (long)bps * spc;
        long clusters = totalSectors / spc;
        if (cs <= 0 || clusters <= 0) return false;
        if (!CloneSafety.FitsInPartition(clusters, cs, pp.NewLength))
            throw new CloneAbortException($"{item}: el sistema de archivos del Origen ({clusters} clústeres de {cs} bytes) no entra en la partición del Destino ({pp.NewLength} bytes). No copio.");

        var bitmap = ReadBitmap(vol, clusters);
        var runs = BitmapRuns.FromBitmap(bitmap, clusters);
        var ext = BitmapRuns.ToExtents(runs, cs, pp.NewOffset);
        // Primero los datos SIN el sector de arranque; el sector de arranque se escribe al final, así una partición
        // a medias nunca parece un NTFS válido.
        cloner.Copy(vol, CloneSafety.WithoutFirstSector(ext, 0, ss), phase, item, index, cx.Plan.Partitions.Count);
        cloner.Copy(vol, new List<CloneExtent> { new(0, pp.NewOffset, ss) }, phase, item + " (arranque)", index, cx.Plan.Partitions.Count);

        // Copia de respaldo del sector de arranque: último sector de la partición, leído del disco físico.
        var backup = new List<CloneExtent>
        {
            new(pp.Source.Offset + pp.Source.Length - ss, pp.NewOffset + pp.NewLength - ss, ss),
        };
        cloner.Copy(phys, backup, phase, item + " (respaldo de arranque)", index, cx.Plan.Partitions.Count);
        return true;
    }

    private static byte[] ReadBitmap(RawDevice vol, long clusters)
    {
        int size = (int)((clusters + 7) / 8) + 16 + 4096;
        var input = new byte[8];
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var output = new byte[size];
            int err = vol.Ioctl(CloneNative.FSCTL_GET_VOLUME_BITMAP, input, output, out int ret);
            if (err == 0) return output.AsSpan(16, Math.Max(0, ret - 16)).ToArray();
            if (err != CloneNative.ERROR_MORE_DATA) throw new IOException($"FSCTL_GET_VOLUME_BITMAP falló ({err}).");
            size *= 2;
        }
        throw new IOException("FSCTL_GET_VOLUME_BITMAP: el bitmap no entró en el buffer.");
    }

    // ---------------------------------------------------------------- Después de volver a online

    private (int Number, string Letter) EnsureLetter(Ctx cx, long offset)
    {
        var (num, letter) = DiskTools.WaitPartition(cx.Plan.Destination.Number, offset, log: m => cx.Progress.Log(LogLevel.Info, m));
        if (letter == null)
        {
            letter = DiskTools.FreeLetter();
            DiskTools.AssignLetter(cx.Plan.Destination, num, offset, letter);
            cx.TempLetters.Add((num, offset, letter));
        }
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!Directory.Exists(letter + @":\") && DateTime.UtcNow < until)
        {
            cx.Ct.ThrowIfCancellationRequested();
            Thread.Sleep(500);
        }
        return (num, letter);
    }

    private void FinishPartitions(Ctx cx)
    {
        var plan = cx.Plan;
        for (int i = 0; i < plan.Partitions.Count; i++)
        {
            cx.Ct.ThrowIfCancellationRequested();
            var pp = plan.Partitions[i];
            string item = $"Partición {i + 1}";
            bool isMsr = pp.Source.GptType == ClonePlanner.GptMsr && plan.TargetStyle == PartitionStyleKind.Gpt;

            if (pp.Method == ClonePlanner.MethodNew && !isMsr)
            {
                if (!cx.Journal.HasFlag($"fmt{i}"))
                {
                    Revalidate(plan);
                    bool efi = plan.TargetStyle == PartitionStyleKind.Gpt;
                    var (num, _) = DiskTools.WaitPartition(plan.Destination.Number, pp.NewOffset, log: m => cx.Progress.Log(LogLevel.Info, m));
                    DiskTools.Format(plan.Destination, num, pp.NewOffset, efi ? "fat32" : "ntfs", efi ? "EFI" : "Sistema");
                    cx.Journal.MarkFlag($"fmt{i}");
                }
                cx.Report.Add(new ReportEntry($"{item} (nueva)", ReportStatus.Ok, "Partición de arranque creada y formateada."));
            }
            else if (pp.Method == ClonePlanner.MethodFiles)
            {
                CopyByFiles(cx, pp, i);
            }
            else if (pp.Grow && cx.Journal.HasFlag($"bl{i}"))
            {
                cx.Report.Add(new ReportEntry($"{item} (BitLocker)", ReportStatus.Skipped,
                    "Volumen BitLocker copiado cifrado: no se extiende. Desbloquealo en el Destino y extendelo desde Administración de discos."));
            }
            else if (pp.Grow && !cx.Journal.HasFlag($"ext{i}"))
            {
                Revalidate(plan);
                cx.Progress.Report(new ProgressInfo($"Extendiendo la partición {i + 1}", null, 0, 0, i, plan.Partitions.Count, 0));
                var (_, letter) = EnsureLetter(cx, pp.NewOffset);
                DiskTools.ExtendFileSystem(plan.Destination, letter);
                cx.Journal.MarkFlag($"ext{i}");
                cx.Report.Add(new ReportEntry($"{item} (extendida)", ReportStatus.Ok, $"Volumen extendido a {ClonePlanner.Fmt(pp.NewLength)}."));
            }
        }
    }

    private void CopyByFiles(Ctx cx, PlannedPartition pp, int i)
    {
        var plan = cx.Plan;
        var srcRoot = VerifiedSourceRoot(plan, pp, i, preferGuid: false)
            ?? throw new CloneAbortException($"La partición {i + 1} no tiene volumen en el Origen: no se puede copiar por archivos.");
        Revalidate(plan);
        var (num, _) = DiskTools.WaitPartition(plan.Destination.Number, pp.NewOffset, log: m => cx.Progress.Log(LogLevel.Info, m));
        if (!cx.Journal.HasFlag($"fmt{i}"))
        {
            string label = "";
            try { label = new DriveInfo(srcRoot.Substring(0, 1)).VolumeLabel; } catch { }
            DiskTools.Format(plan.Destination, num, pp.NewOffset, "ntfs", label);
            cx.Journal.MarkFlag($"fmt{i}");
        }
        var (_, letter) = EnsureLetter(cx, pp.NewOffset);
        cx.Progress.Log(LogLevel.Info, $"Copio por archivos {srcRoot} a {letter}:\\ (partición {i + 1} achicada).");
        var opts = new CopyOptions(srcRoot, letter + @":\", ConflictMode.Automatic, true, ReadRetries, WriteRetries);
        var rep = _copy.RunAsync(opts, new AutoResolver(), cx.Progress, cx.Ct).GetAwaiter().GetResult();
        foreach (var e in rep.Entries) cx.Report.Add(new ReportEntry($"Partición {i + 1}: {e.Item}", e.Status, e.Reason));
        cx.Report.BytesCopied += rep.BytesCopied;
        cx.Report.BytesVerified += rep.BytesVerified;
        if (rep.Aborted) throw new CloneAbortException($"La copia por archivos de la partición {i + 1} abortó: {rep.AbortReason}");
        // Los nombres cortos 8.3 no pasan por el motor de Copia: se aplican acá desde el Origen.
        try
        {
            var sn = ShortNames.Apply(srcRoot, letter + @":\", cx.Ct, m => cx.Progress.Log(LogLevel.Warning, m), cx.Progress);
            cx.Progress.Log(LogLevel.Info, $"Nombres cortos 8.3: {sn.Applied} aplicados, {sn.AlreadyOk} ya iguales, {sn.Failed} con error.");
            if (sn.Failed > 0)
                cx.Report.Add(new ReportEntry($"Partición {i + 1}: nombres cortos 8.3", ReportStatus.Failed, $"{sn.Failed} sin aplicar; el primero: {sn.FirstError}"));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            cx.Report.Add(new ReportEntry($"Partición {i + 1}: nombres cortos 8.3", ReportStatus.Failed, ex.Message));
            cx.Progress.Log(LogLevel.Error, "No pude aplicar los nombres cortos 8.3: " + ex.Message);
        }
        cx.Report.Add(new ReportEntry($"Partición {i + 1} (por archivos)", ReportStatus.Ok, null));
    }

    // ---------------------------------------------------------------- Arranque

    private void ConfigureBoot(Ctx cx)
    {
        var plan = cx.Plan;
        bool uefi = plan.TargetStyle == PartitionStyleKind.Gpt;
        cx.Progress.Report(new ProgressInfo("Configurando el arranque", null, 0, 0, 0, 0, 0));
        try
        {
            Revalidate(plan);
            int sysIdx = uefi ? DriveLayoutBuilder.EfiIndex(plan) : DriveLayoutBuilder.ActiveIndex(plan);
            if (sysIdx < 0) throw new IOException(uefi ? "No hay partición EFI en el Destino." : "No hay partición activa en el Destino.");
            int winIdx = -1;
            string? win = null;
            for (int i = 0; i < plan.Partitions.Count && winIdx < 0; i++)
            {
                var pp = plan.Partitions[i];
                if (pp.Method == ClonePlanner.MethodNew || !string.Equals(pp.Source.FileSystem, "NTFS", StringComparison.OrdinalIgnoreCase)) continue;
                var (_, l) = EnsureLetter(cx, pp.NewOffset);
                if (File.Exists(l + @":\Windows\System32\winload.exe") || File.Exists(l + @":\Windows\System32\winload.efi"))
                { winIdx = i; win = l; }
            }
            if (win == null) throw new IOException("No encontré la partición de Windows en el Destino.");
            var (_, sys) = EnsureLetter(cx, plan.Partitions[sysIdx].NewOffset);
            string args = $@"{win}:\Windows /s {sys}: /f {(uefi ? "UEFI" : "BIOS")}";
            cx.Progress.Log(LogLevel.Info, "bcdboot " + args);
            int code = DiskTools.Run("bcdboot.exe", args, out var output);
            if (code != 0) throw new IOException($"bcdboot devolvió {code}: {output.Trim()}");
            cx.Report.Add(new ReportEntry("Arranque (bcdboot " + (uefi ? "UEFI" : "BIOS") + ")", ReportStatus.Ok, null));
        }
        catch (OperationCanceledException) { throw; }
        catch (CloneAbortException) { throw; }
        catch (Exception ex)
        {
            cx.Report.Add(new ReportEntry("Arranque (bcdboot)", ReportStatus.Failed, ex.Message));
            cx.Progress.Log(LogLevel.Error, "No pude configurar el arranque del Destino: " + ex.Message);
        }
    }
}
