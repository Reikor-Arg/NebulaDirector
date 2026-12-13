// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.RegularExpressions;

namespace NebulaDirector.Core.Native;

public static partial class LongPath
{
    /// <summary>Agrega el prefijo \\?\ (o \\?\UNC\) si falta. No toca rutas que ya empiezan con \\?\ (ni \\.\).</summary>
    public static string ToExtended(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
            return path;
        path = Path.GetFullPath(path);
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
            return @"\\?\UNC\" + path.Substring(2);
        return @"\\?\" + path;
    }

    [GeneratedRegex(@"^(\\\\\?\\)?[A-Za-z]:\\*$|^\\\\\?\\Volume\{[0-9A-Fa-f-]+\}\\*$|^\\\\\?\\GLOBALROOT\\Device\\HarddiskVolumeShadowCopy\d+\\*$", RegexOptions.IgnoreCase)]
    private static partial Regex VolumeRootRegex();

    [GeneratedRegex(@"^[A-Za-z]:$")]
    private static partial Regex BareDriveRegex();

    /// <summary>true si la ruta es la raíz de un volumen: D:, D:\, \?\D:\, \?\Volume{guid}\ o \?\GLOBALROOT\Device\HarddiskVolumeShadowCopyN\ (con o sin barra final).</summary>
    public static bool IsVolumeRoot(string path) => VolumeRootRegex().IsMatch(path);

    /// <summary>
    /// Normaliza una ruta de Origen o Destino: "D:" pasa a "D:\" (sin esto sería la carpeta actual de esa unidad)
    /// y toda raíz de volumen termina siempre en "\". El resto sale como Path.GetFullPath.
    /// </summary>
    public static string Normalize(string path)
    {
        if (BareDriveRegex().IsMatch(path)) return path + @"\";
        if (IsVolumeRoot(path)) return path.TrimEnd('\\') + @"\";
        string full = Path.GetFullPath(path);
        return IsVolumeRoot(full) ? full.TrimEnd('\\') + @"\" : full;
    }
}
