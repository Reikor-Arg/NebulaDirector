using DiskSavior.Core.Contracts;

namespace DiskSavior.Core.Copy;

/// <summary>Qué metadatos de NTFS soporta cada sistema de archivos de Destino. Lo no soportado se informa como nota, no como falla.</summary>
internal static class DestinationProfiles
{
    // TODO validar en VM (fase V): las columnas de Zfs y ReFS son lo que se espera, no está probado.
    public static bool SupportsEfs(DestinationProfile p) => p == DestinationProfile.Ntfs;                    // validar en VM (fase V)
    public static bool SupportsNtfsCompression(DestinationProfile p) => p == DestinationProfile.Ntfs;       // validar en VM (fase V)
    public static bool SupportsAds(DestinationProfile p) => p != DestinationProfile.Zfs;                     // validar en VM (fase V)
    public static bool SupportsShortNames(DestinationProfile p) => p == DestinationProfile.Ntfs;            // validar en VM (fase V)

    public static string Note(DestinationProfile p, string feature) => $"{feature} no soportado en {p}";
}
