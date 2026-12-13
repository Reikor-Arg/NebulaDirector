// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.Core.Copy;

/// <summary>
/// Qué metadatos de NTFS soporta cada sistema de archivos de Destino. Lo no soportado se informa como nota, no como falla.
/// Zfs validado en VM (OpenZFS para Windows): soporta ADS de archivo, enlaces duros, junctions/symlinks, sparse, ACL y owner;
/// NO soporta ADS de carpeta, EFS, nombres 8.3 ni el atributo comprimido (lz4 es transparente). ReFS: sin validar en VM;
/// si rechaza algo con ERROR_INVALID_FUNCTION/ERROR_NOT_SUPPORTED queda como nota igual (ver FsLimitationException).
/// </summary>
internal static class DestinationProfiles
{
    private const uint FILE_FILE_COMPRESSION = 0x10, FILE_NAMED_STREAMS = 0x40000, FILE_SUPPORTS_ENCRYPTION = 0x20000;

    public static bool SupportsEfs(DestinationProfile p) => p is DestinationProfile.Ntfs;
    public static bool SupportsNtfsCompression(DestinationProfile p) => p is DestinationProfile.Ntfs;
    /// <summary>ADS en archivos.</summary>
    public static bool SupportsAds(DestinationProfile p) => p is DestinationProfile.Ntfs or DestinationProfile.Zfs or DestinationProfile.ReFS;
    /// <summary>ADS en carpetas (ZFS da "Incorrect function").</summary>
    public static bool SupportsDirectoryAds(DestinationProfile p) => p is DestinationProfile.Ntfs or DestinationProfile.ReFS;
    public static bool SupportsShortNames(DestinationProfile p) => p is DestinationProfile.Ntfs;

    public static string Note(DestinationProfile p, string feature) => $"{feature} no soportado en {p}";

    /// <summary>El perfil pedido, o el detectado del volumen si es Auto.</summary>
    public static DestinationProfile Resolve(DestinationProfile requested, string path) =>
        requested == DestinationProfile.Auto ? Detect(path) : requested;

    /// <summary>Detecta el perfil con GetVolumeInformation del volumen que contiene la ruta. Si no se puede consultar: Ntfs.</summary>
    public static DestinationProfile Detect(string path)
    {
        var root = new StringBuilder(1024);
        if (!Win32.GetVolumePathNameW(path.TrimEnd('\\') + "\\", root, (uint)root.Capacity)) return DestinationProfile.Ntfs;
        var fs = new StringBuilder(64);
        if (!Win32.GetVolumeInformationW(root.ToString(), null, 0, IntPtr.Zero, IntPtr.Zero, out uint flags, fs, (uint)fs.Capacity))
            return DestinationProfile.Ntfs;
        return Classify(fs.ToString(), flags);
    }

    /// <summary>Por el nombre del sistema de archivos; uno desconocido se decide por las banderas (streams, EFS y compresión).</summary>
    public static DestinationProfile Classify(string? fsName, uint flags)
    {
        string n = (fsName ?? "").Trim();
        if (n.Equals("ZFS", StringComparison.OrdinalIgnoreCase) || n.StartsWith("OpenZFS", StringComparison.OrdinalIgnoreCase)) return DestinationProfile.Zfs;
        if (n.Equals("ReFS", StringComparison.OrdinalIgnoreCase)) return DestinationProfile.ReFS;
        if (n.Equals("NTFS", StringComparison.OrdinalIgnoreCase)) return DestinationProfile.Ntfs;
        const uint all = FILE_NAMED_STREAMS | FILE_SUPPORTS_ENCRYPTION | FILE_FILE_COMPRESSION;
        return (flags & all) == all ? DestinationProfile.Ntfs : DestinationProfile.Generic;
    }
}
