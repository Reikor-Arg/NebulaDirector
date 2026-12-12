using System.Globalization;
using TrueCopyClone.Core.Contracts;

namespace TrueCopyClone.Core.Clone;

/// <summary>
/// Planificación del Clon: código puro, sin Windows. Recibe los discos ya enumerados y dos funciones
/// que miran el sistema (espacio usado y presencia de winload) para poder probarse con DiskInfo falsos.
/// </summary>
public static class ClonePlanner
{
    public const long MiB = 1024L * 1024;
    public const long TwoTiB = 2L * 1024 * 1024 * 1024 * 1024;
    public const long EfiSize = 260 * MiB;
    public const long MsrSize = 16 * MiB;
    public const long MbrSystemSize = 500 * MiB;
    public const int MaxMbrPartitions = 4;

    public const string MethodBlocks = "Bloques";
    public const string MethodRaw = "Raw";
    public const string MethodFiles = "Archivos";
    /// <summary>Partición creada de cero (EFI, MSR o sistema MBR): se formatea, no se copia.</summary>
    public const string MethodNew = "Nueva";

    public static readonly Guid GptEfi = new("c12a7328-f81f-11d2-ba4b-00a0c93ec93b");
    public static readonly Guid GptMsr = new("e3c9e316-0b5c-4db8-817d-f92df00215ae");
    public static readonly Guid GptBasicData = new("ebd0a0a2-b9e5-4433-87c0-68b6b72699c7");
    public static readonly Guid GptRecovery = new("de94bba4-06d1-4d40-a16a-bfd50179d6ac");

    private sealed class Slot
    {
        public required PartitionInfo Src;
        public long Length;
        public string Method = MethodRaw;
        public bool Grow, Shrink;
        public bool IsNew => Method == MethodNew;
    }

    public static bool IsEfi(PartitionInfo p) => p.GptType == GptEfi || p.MbrType == 0xEF;
    public static bool IsMsr(PartitionInfo p) => p.GptType == GptMsr;
    public static bool IsRecovery(PartitionInfo p) => p.GptType == GptRecovery || p.MbrType == 0x27;
    public static bool IsExtended(PartitionInfo p) => p.MbrType is 0x05 or 0x0F or 0x85;

    public static bool IsMountedNtfs(PartitionInfo p) =>
        string.Equals(p.FileSystem, "NTFS", StringComparison.OrdinalIgnoreCase)
        && (!string.IsNullOrEmpty(p.DriveLetter) || !string.IsNullOrEmpty(p.VolumePath));

    public static bool IsSystemClone(DiskInfo source, Func<PartitionInfo, bool> hasWinload) =>
        source.IsBoot || source.IsSystem || source.Partitions.Any(hasWinload);

    public static long AlignUp(long v, long a) => (v + a - 1) / a * a;
    public static long AlignDown(long v, long a) => v / a * a;

    public static string Fmt(long bytes)
    {
        var ci = CultureInfo.GetCultureInfo("es-AR");
        string[] u = { "B", "KiB", "MiB", "GiB", "TiB" };
        double v = bytes; int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return v.ToString(i == 0 ? "0" : "0.##", ci) + " " + u[i];
    }

    /// <summary>Último byte usable para particiones: en GPT se reserva la tabla de respaldo (33 sectores).</summary>
    public static long UsableEnd(DiskInfo dst, PartitionStyleKind style) =>
        style == PartitionStyleKind.Gpt ? dst.SizeBytes - 33L * dst.LogicalSectorSize : dst.SizeBytes;

    private static InvalidOperationException Err(string m) => new(m);

    public static ClonePlan Plan(CloneOptions o, DiskInfo src, DiskInfo dst,
                                 Func<PartitionInfo, bool> hasWinload, Func<PartitionInfo, long?> usedBytes)
    {
        if (src.Number != o.SourceDisk || dst.Number != o.DestinationDisk)
            throw Err("Los discos recibidos no coinciden con las opciones del Clon.");
        if (src.Number == dst.Number)
            throw Err("El Origen y el Destino son el mismo disco (disco " + src.Number + ").");
        if (dst.IsBoot || dst.IsSystem)
            throw Err($"El disco {dst.Number} es el de arranque o el del sistema: no puede ser el Destino de un Clon.");
        if (!CloneSafety.HasIdentity(dst))
            throw Err($"El disco {dst.Number} no informa ni número de serie ni UniqueId: no hay forma segura de reconocerlo antes de borrarlo, así que no puede ser el Destino.");
        if (src.Style == PartitionStyleKind.Raw || src.Partitions.Count == 0)
            throw Err($"El disco {src.Number} no tiene tabla de particiones: no hay nada que clonar.");
        if (o.ConvertTo == PartitionStyleKind.Raw)
            throw Err("No se puede convertir a un disco sin tabla de particiones.");
        if (src.LogicalSectorSize != dst.LogicalSectorSize)
            throw Err($"El Origen usa sectores de {src.LogicalSectorSize} bytes y el Destino de {dst.LogicalSectorSize}: " +
                      "un Clon sector por sector no es posible entre discos con distinto tamaño de sector lógico (512 / 4Kn).");
        if (src.Partitions.Any(IsExtended))
            throw Err("El Origen tiene particiones extendidas/lógicas: esta versión no las soporta.");

        var warnings = new List<string>();
        bool sys = IsSystemClone(src, hasWinload);
        var target = o.ConvertTo ?? src.Style;
        bool toMbr = target == PartitionStyleKind.Mbr && src.Style == PartitionStyleKind.Gpt;
        bool toGpt = target == PartitionStyleKind.Gpt && src.Style == PartitionStyleKind.Mbr;

        if (target == PartitionStyleKind.Mbr && dst.SizeBytes > TwoTiB)
            throw Err($"El Destino mide {Fmt(dst.SizeBytes)}: MBR solo llega a 2 TiB. Usá GPT o un disco más chico.");

        var slots = new List<Slot>();
        var ordered = src.Partitions.OrderBy(p => p.Offset).ToList();

        if (toGpt)
        {
            slots.Add(NewSlot(EfiSize, GptEfi));
            slots.Add(NewSlot(MsrSize, GptMsr));
            warnings.Add("Conversión MBR a GPT: se crean una partición EFI (FAT32, " + Fmt(EfiSize) + ") y una MSR (" + Fmt(MsrSize) + ") al principio del Destino.");
            if (!sys) warnings.Add("El Origen no parece de arranque: la EFI y la MSR creadas no se usan para arrancar.");
        }

        foreach (var p in ordered)
        {
            if (toMbr && IsMsr(p))
            {
                warnings.Add($"Conversión GPT a MBR: la partición MSR {p.Number} se descarta.");
                continue;
            }
            if (toMbr && IsEfi(p))
            {
                slots.Add(new Slot { Src = p, Length = MbrSystemSize, Method = MethodNew });
                warnings.Add($"Conversión GPT a MBR: la partición EFI {p.Number} se reemplaza por una partición de sistema NTFS activa de {Fmt(MbrSystemSize)}.");
                continue;
            }
            slots.Add(new Slot { Src = p, Length = p.Length, Method = MethodFor(p, warnings) });
        }

        if (toMbr && sys && !slots.Any(s => s.IsNew))
        {
            // Disco GPT de sistema sin EFI visible: igual hace falta una partición activa para arrancar en BIOS.
            slots.Insert(0, new Slot { Src = ordered[0], Length = MbrSystemSize, Method = MethodNew });
            warnings.Add("No encontré partición EFI en el Origen: se crea una partición de sistema NTFS activa para arrancar en BIOS.");
        }

        if (target == PartitionStyleKind.Mbr && slots.Count > MaxMbrPartitions)
            throw Err($"El Destino quedaría con {slots.Count} particiones y MBR admite solo {MaxMbrPartitions} primarias. " +
                      "Usá GPT o un Origen con menos particiones.");

        long usableEnd = UsableEnd(dst, target);
        var offsets = new long[slots.Count];
        long end = Place(slots, offsets);

        if (end <= usableEnd)
        {
            var cand = GrowCandidate(slots);
            long growth = AlignDown(AlignDown(usableEnd, MiB) - end, MiB);
            if (growth >= MiB)
            {
                if (cand != null)
                {
                    cand.Length += growth; cand.Grow = true;
                    end = Place(slots, offsets);
                    warnings.Add($"La partición {cand.Src.Number} crece {Fmt(growth)} (de {Fmt(cand.Src.Length)} a {Fmt(cand.Length)}); las particiones de atrás se corren al final del disco.");
                }
                else
                {
                    warnings.Add($"Sobran {Fmt(growth)} en el Destino y no hay una partición NTFS que pueda crecer: quedan sin asignar.");
                }
            }
        }
        else
        {
            var cand = GrowCandidate(slots)
                ?? throw Err($"Las particiones del Origen no entran en el Destino ({Fmt(end - usableEnd)} de más) y no hay una partición NTFS que se pueda achicar.");
            long used = usedBytes(cand.Src)
                ?? throw Err($"El Destino es más chico y no pude medir el espacio usado de la partición {cand.Src.Number}.");
            long minLen = AlignUp(used + Math.Max(64 * MiB, used / 20), MiB);
            long newLen = AlignDown(cand.Length - (end - usableEnd), MiB);
            long original = cand.Length;
            while (true)
            {
                if (newLen < minLen)
                    throw Err($"No entra: la partición {cand.Src.Number} usa {Fmt(used)} (hacen falta al menos {Fmt(minLen)} con margen) " +
                              $"y en el Destino de {Fmt(dst.SizeBytes)} le quedan como mucho {Fmt(Math.Max(0, newLen))}.");
                cand.Length = newLen;
                if (Place(slots, offsets) <= usableEnd) break;
                newLen -= MiB;
            }
            cand.Shrink = true; cand.Method = MethodFiles;
            warnings.Add($"El Destino es más chico: la partición {cand.Src.Number} se achica de {Fmt(original)} a {Fmt(cand.Length)} " +
                         "y se copia por archivos (Method Archivos, no sector por sector).");
            if (hasWinload(cand.Src))
                warnings.Add("La partición de Windows se copia por archivos: el Clon de sistema debería arrancar por bcdboot, pero conviene probarlo.");
        }

        if (dst.Partitions.Count > 0)
            warnings.Add($"Se borra todo el contenido del Destino (disco {dst.Number}, {dst.Model}, {Fmt(dst.SizeBytes)}, {dst.Partitions.Count} particiones).");

        var parts = new List<PlannedPartition>();
        for (int i = 0; i < slots.Count; i++)
            parts.Add(new PlannedPartition(slots[i].Src, offsets[i], slots[i].Length, slots[i].Method, slots[i].Grow, slots[i].Shrink));
        return new ClonePlan(o, src, dst, sys, target, parts, warnings);
    }

    private static Slot NewSlot(long length, Guid gptType) =>
        new()
        {
            Src = new PartitionInfo(0, 0, length, gptType, Guid.NewGuid(), null, false, null, null, null),
            Length = length, Method = MethodNew
        };

    private static string MethodFor(PartitionInfo p, List<string> warnings)
    {
        if (IsEfi(p) || IsMsr(p) || IsRecovery(p)) return MethodRaw;
        if (IsMountedNtfs(p)) return MethodBlocks;
        if (!string.IsNullOrEmpty(p.DriveLetter) && !string.IsNullOrEmpty(p.FileSystem))
            warnings.Add($"La partición {p.Number} ({p.FileSystem}) se copia en crudo sin Instantánea: si está en uso puede quedar inconsistente.");
        return MethodRaw;
    }

    /// <summary>La partición NTFS de datos más grande (sin EFI, MSR ni Recovery).</summary>
    private static Slot? GrowCandidate(List<Slot> slots) =>
        slots.Where(s => !s.IsNew && IsMountedNtfs(s.Src) && !IsRecovery(s.Src) && !IsEfi(s.Src) && !IsMsr(s.Src))
             .OrderByDescending(s => s.Length).FirstOrDefault();

    private static long Place(List<Slot> slots, long[] offsets)
    {
        long cur = MiB;
        for (int i = 0; i < slots.Count; i++)
        {
            offsets[i] = AlignUp(cur, MiB);
            cur = offsets[i] + slots[i].Length;
        }
        return cur;
    }
}
