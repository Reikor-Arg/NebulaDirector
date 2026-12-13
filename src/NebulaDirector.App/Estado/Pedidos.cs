// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Native;

namespace NebulaDirector.App.Estado;

/// <summary>Rango de tamaño que admite un diálogo, en MiB (la unidad mínima de alineación de las particiones).</summary>
internal readonly record struct RangoTamano(long MinMiB, long MaxMiB)
{
    public const long MiB = 1024 * 1024;

    public bool Valido => MinMiB >= 1 && MaxMiB >= MinMiB;

    /// <summary>Crear: de 1 MiB a todo el hueco.</summary>
    public static RangoTamano DeHueco(UnallocatedSpace libre) => new(1, libre.Length / MiB);

    /// <summary>Cambiar tamaño: el mínimo se redondea hacia arriba y el máximo hacia abajo, para no salirse de lo que Windows admite.</summary>
    public static RangoTamano DeSoportado(long minBytes, long maxBytes) => new(Math.Max(1, (minBytes + MiB - 1) / MiB), maxBytes / MiB);

    public long Ajustar(long mib) => Valido ? Math.Clamp(mib, MinMiB, MaxMiB) : mib;

    /// <summary>Clave de texto del error (<c>ui.val.*</c>) o null si el valor sirve.</summary>
    public string? Error(long mib) => !Valido ? "ui.val.sinrango" : mib < MinMiB ? "ui.val.tamano.menor" : mib > MaxMiB ? "ui.val.tamano.mayor" : null;

    /// <summary>Posición 0..1 del valor dentro del rango (para dibujar el deslizador).</summary>
    public double Fraccion(long mib) => MaxMiB <= MinMiB ? 1 : Math.Clamp((mib - MinMiB) / (double)(MaxMiB - MinMiB), 0, 1);

    public long DesdeFraccion(double f) => MinMiB + (long)Math.Round(Math.Clamp(f, 0, 1) * (MaxMiB - MinMiB));
}

/// <summary>Reglas de qué opciones de formato se ofrecen (las mismas que después valida el planificador).</summary>
internal static class OpcionesFormato
{
    public const long GiB = 1024L * 1024 * 1024;
    public const long DevDriveMinBytes = 50 * GiB;

    public static bool DevDriveDisponible(VolumeFileSystem fs, long bytes) =>
        fs == VolumeFileSystem.ReFS && bytes >= DevDriveMinBytes && WindowsEdition.DevDriveAvailable();

    public static bool IntegridadDisponible(VolumeFileSystem fs) => fs == VolumeFileSystem.ReFS;

    public static int EtiquetaMax(VolumeFileSystem? fs) => fs switch { VolumeFileSystem.Fat32 => 11, VolumeFileSystem.ExFat => 15, _ => 32 };

    /// <summary>Límite de etiqueta según el nombre del sistema de archivos que informa Windows.</summary>
    public static int EtiquetaMax(string? nombreFs) => nombreFs?.ToUpperInvariant() switch { "FAT32" or "FAT" => 11, "EXFAT" => 15, _ => 32 };

    public static string Nombre(VolumeFileSystem fs) => fs switch
    {
        VolumeFileSystem.Ntfs => "NTFS", VolumeFileSystem.ReFS => "ReFS", VolumeFileSystem.Fat32 => "FAT32", _ => "exFAT",
    };

    public static readonly IReadOnlyList<VolumeFileSystem> Todos = new[] { VolumeFileSystem.Ntfs, VolumeFileSystem.ExFat, VolumeFileSystem.Fat32, VolumeFileSystem.ReFS };
}

/// <summary>Letras de unidad que se pueden ofrecer, según lo que ya muestra el layout (el planificador confirma antes de aplicar).</summary>
internal static class Letras
{
    public static IReadOnlyList<char> Libres(IEnumerable<DiskView> discos, char? incluir = null)
    {
        var usadas = discos.SelectMany(d => d.Partitions)
            .Select(p => p.Info.DriveLetter).Where(l => !string.IsNullOrEmpty(l))
            .Select(l => char.ToUpperInvariant(l![0])).ToHashSet();
        var res = new List<char>();
        for (char c = 'C'; c <= 'Z'; c++)
            if (!usadas.Contains(c) || (incluir is { } i && char.ToUpperInvariant(i) == c)) res.Add(c);
        return res;
    }
}

/// <summary>La palabra que hay que escribir para confirmar un borrado: exacta, sin ignorar mayúsculas.</summary>
internal static class Confirmacion
{
    public static bool Coincide(string? escrito, string palabra) => escrito == palabra;
}

/// <summary>Arma el <see cref="DiskOpRequest"/> a partir de lo que cargó el usuario. Lanza <see cref="ValidacionOp"/> si algo no sirve.</summary>
internal static class Pedidos
{
    private const long MiB = RangoTamano.MiB;

    public static PartitionRef Ref(DiskView disco, PartitionView p) => new(disco.Disk, p.Info.Number, p.Info.Offset, p.Info.GptId);

    private static string? Etiqueta(string? texto) => string.IsNullOrWhiteSpace(texto) ? null : texto.Trim();

    private static void ControlarEtiqueta(string? etiqueta, int max, string fs)
    {
        if (etiqueta is null) return;
        if (etiqueta.Any(c => char.IsControl(c) || c == '"')) throw new ValidacionOp(Textos.T("discos.err.etiqueta.invalida"));
        if (etiqueta.Length > max) throw new ValidacionOp(Textos.T("discos.err.etiqueta.larga", max, fs));
    }

    /// <summary>La partición nueva empieza donde empieza el hueco. <paramref name="fs"/> null = sin formato (no lleva letra).</summary>
    public static CreatePartition Crear(DiskInfo disco, UnallocatedSpace libre, long tamanoMiB, VolumeFileSystem? fs, string? etiqueta, char? letra)
    {
        var rango = RangoTamano.DeHueco(libre);
        if (rango.Error(tamanoMiB) is { } e) throw new ValidacionOp(Textos.T(e, rango.MinMiB, rango.MaxMiB));
        var et = Etiqueta(etiqueta);
        ControlarEtiqueta(et, OpcionesFormato.EtiquetaMax(fs), fs is { } f ? OpcionesFormato.Nombre(f) : "NTFS");
        return new CreatePartition(disco, libre.Offset, tamanoMiB * MiB, fs, et, fs is null ? null : letra);
    }

    public static DeletePartition Eliminar(PartitionRef p) => new(p);

    public static FormatPartition Formatear(PartitionRef p, long largoBytes, VolumeFileSystem fs, string? etiqueta, bool rapido, bool devDrive, bool integridad)
    {
        var et = Etiqueta(etiqueta);
        ControlarEtiqueta(et, OpcionesFormato.EtiquetaMax(fs), OpcionesFormato.Nombre(fs));
        return new FormatPartition(p, fs, et, rapido,
            devDrive && OpcionesFormato.DevDriveDisponible(fs, largoBytes), integridad && OpcionesFormato.IntegridadDisponible(fs));
    }

    public static ChangeLetter CambiarLetra(PartitionRef p, char? nueva) => new(p, nueva is { } c ? char.ToUpperInvariant(c) : null);

    public static ChangeLabel CambiarEtiqueta(PartitionRef p, string? etiqueta, string? nombreFs)
    {
        var et = Etiqueta(etiqueta) ?? "";
        ControlarEtiqueta(et.Length == 0 ? null : et, OpcionesFormato.EtiquetaMax(nombreFs), nombreFs ?? "NTFS");
        return new ChangeLabel(p, et);
    }

    public static ResizePartition Redimensionar(PartitionRef p, long tamanoMiB, RangoTamano rango)
    {
        if (rango.Error(tamanoMiB) is { } e) throw new ValidacionOp(Textos.T(e, rango.MinMiB, rango.MaxMiB));
        return new ResizePartition(p, tamanoMiB * MiB);
    }

    public static InitializeDisk Inicializar(DiskInfo disco, PartitionStyleKind estilo) =>
        estilo is PartitionStyleKind.Mbr or PartitionStyleKind.Gpt ? new InitializeDisk(disco, estilo) : throw new ValidacionOp(Textos.T("discos.err.estilo.invalido"));

    public static ConvertStyle Convertir(DiskInfo disco) => disco.Style switch
    {
        PartitionStyleKind.Mbr => new ConvertStyle(disco, PartitionStyleKind.Gpt),
        PartitionStyleKind.Gpt => new ConvertStyle(disco, PartitionStyleKind.Mbr),
        _ => throw new ValidacionOp(Textos.T("discos.err.sinestilo", disco.Number)),
    };

    public static CleanDisk Limpiar(DiskInfo disco) => new(disco);

    public static SetActive Activa(PartitionRef p) => new(p);
}
