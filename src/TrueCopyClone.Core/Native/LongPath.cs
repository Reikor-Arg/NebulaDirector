namespace TrueCopyClone.Core.Native;

public static class LongPath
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
}
