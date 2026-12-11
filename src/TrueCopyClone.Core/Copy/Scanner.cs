using System.Runtime.InteropServices;
using TrueCopyClone.Core.Contracts;

namespace TrueCopyClone.Core.Copy;

internal enum ItemKind { Directory, File, Reparse }

internal sealed record Item(ItemKind Kind, string Rel, uint Attributes, long Size, long Write, long Work, uint Links, string? LinkKey);

/// <summary>Enumeración propia con FindFirstFileExW (sin seguir puntos de reanálisis).</summary>
internal static class Scanner
{
    private static readonly HashSet<string> ExcludedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System Volume Information", "$RECYCLE.BIN", "pagefile.sys", "hiberfil.sys", "swapfile.sys", Journal.DirName,
    };

    public static bool IsExcludedName(string name) => ExcludedNames.Contains(name);

    private const int FindExInfoBasic = 1, FIND_FIRST_EX_LARGE_FETCH = 2;
    private static readonly IntPtr InvalidHandle = new(-1);

    /// <param name="srcRoot">Raíz de lectura (puede ser la de la Instantánea).</param>
    /// <param name="skipOriginal">Ruta original (con \\?\) que se excluye: el Destino si está dentro del Origen.</param>
    public static List<Item> Scan(string srcRoot, string originalRoot, string? skipOriginal, int readRetries, Report report,
                                  IProgressSink progress, CancellationToken ct)
    {
        var items = new List<Item>();
        var pending = new Stack<string>();
        pending.Push("");
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string dirRel = pending.Pop();
            string dirPath = Win32.Combine(srcRoot, dirRel);
            IntPtr h = InvalidHandle;
            Win32.WIN32_FIND_DATAW d = default;
            int err = 0;
            for (int attempt = 0; attempt <= readRetries; attempt++)
            {
                h = Win32.FindFirstFileExW(dirPath + "\\*", FindExInfoBasic, out d, 0, IntPtr.Zero, FIND_FIRST_EX_LARGE_FETCH);
                if (h != InvalidHandle) break;
                err = Marshal.GetLastWin32Error();
                if (err is Win32.ERROR_FILE_NOT_FOUND or Win32.ERROR_PATH_NOT_FOUND) break;
                Thread.Sleep(50);
            }
            if (h == InvalidHandle)
            {
                if (err != Win32.ERROR_FILE_NOT_FOUND)   // carpeta vacía en un volumen raro: no es un error
                {
                    report.Add(new ReportEntry(dirRel.Length == 0 ? "\\" : dirRel, ReportStatus.Failed,
                        $"No se pudo enumerar la carpeta: {Win32.Error(err, "FindFirstFileEx").Message}"));
                    progress.Log(LogLevel.Error, $"No se pudo enumerar {dirRel}");
                }
                continue;
            }
            try
            {
                do
                {
                    string name = d.cFileName ?? "";
                    if (name is "." or "..") continue;
                    string rel = dirRel.Length == 0 ? name : dirRel + "\\" + name;
                    if (IsExcludedName(name))
                    {
                        report.Add(new ReportEntry(rel, ReportStatus.Skipped, "Excluido siempre (sistema o carpeta de trabajo de TrueCopyClone)"));
                        continue;
                    }
                    if (skipOriginal is not null
                        && string.Equals(Win32.Combine(originalRoot, rel), skipOriginal, StringComparison.OrdinalIgnoreCase))
                    {
                        report.Add(new ReportEntry(rel, ReportStatus.Skipped, "Es el Destino, que está dentro del Origen"));
                        continue;
                    }
                    uint a = d.dwFileAttributes;
                    long write = d.ftLastWriteTime.ToLong();
                    long size = ((long)d.nFileSizeHigh << 32) | d.nFileSizeLow;
                    if ((a & Win32.ATTR_REPARSE) != 0)
                        items.Add(new Item(ItemKind.Reparse, rel, a, 0, write, 0, 1, null));
                    else if ((a & Win32.ATTR_DIRECTORY) != 0)
                    {
                        items.Add(new Item(ItemKind.Directory, rel, a, 0, write, 0, 1, null));
                        pending.Push(rel);
                    }
                    else items.Add(MakeFile(srcRoot, rel, a, size, write));
                } while (Win32.FindNextFileW(h, out d));
            }
            finally { Win32.FindClose(h); }
        }
        return items;
    }

    private static Item MakeFile(string srcRoot, string rel, uint attrs, long size, long write)
    {
        uint links = 1;
        string? key = null;
        try
        {
            var m = Win32.QueryMetaPath(Win32.Combine(srcRoot, rel), false);
            links = m.Links;
            if (links > 1) key = m.LinkKey;
        }
        catch (IOException) { /* se informará al copiar */ }

        long work = size;
        if ((attrs & Win32.ATTR_SPARSE) != 0)
        {
            uint low = Win32.GetCompressedFileSizeW(Win32.Combine(srcRoot, rel), out uint high);
            if (low != 0xFFFFFFFF || Marshal.GetLastWin32Error() == 0) work = ((long)high << 32) | low;
        }
        return new Item(ItemKind.File, rel, attrs, size, write, work, links, key);
    }
}
