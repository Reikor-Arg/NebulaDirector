// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text;

namespace NebulaDirector.Core.Copy;

internal sealed record JournalEntry(string Rel, long Size, long SourceWrite, string Hash, string State, string DestRel);

/// <summary>Diario append-only para retomar: ruta relativa, tamaño, fecha mod. del Origen, hash, estado y ruta relativa en el Destino.</summary>
internal sealed class Journal : IDisposable
{
    public const string DirName = ".NebulaDirector";
    public const string FileName = "diario.tsv";
    private const string Header = "#NebulaDirector-diario-v1";

    private readonly object _lock = new();
    private StreamWriter? _writer;

    public string Directory { get; }
    public string FilePath { get; }
    /// <summary>Lo verificado (estado OK) de corridas anteriores.</summary>
    public Dictionary<string, JournalEntry> Previous { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Último estado de cada ruta (INICIO u OK): lo que figura acá en el Destino lo escribimos nosotros, no es un Conflicto.</summary>
    public Dictionary<string, JournalEntry> Last { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Journal(string destRoot)
    {
        Directory = destRoot + "\\" + DirName;
        FilePath = Directory + "\\" + FileName;
    }

    /// <summary>Carga el diario previo (si es del mismo Origen) y lo abre para agregar.</summary>
    public void Open(string sourceKey)
    {
        EnsureDir();
        bool reuse = false;
        if (File.Exists(FilePath))
        {
            try
            {
                var lines = File.ReadAllLines(FilePath, Encoding.UTF8);
                if (lines.Length > 0 && lines[0] == Header + "\t" + sourceKey)
                {
                    reuse = true;
                    foreach (var line in lines.Skip(1))
                    {
                        var f = line.Split('\t');
                        if (f.Length < 6 || !long.TryParse(f[1], out long size) || !long.TryParse(f[2], out long write)) continue;
                        var e = new JournalEntry(f[0], size, write, f[3], f[4], f[5]);
                        Last[f[0]] = e;
                        if (f[4] == "OK") Previous[f[0]] = e;
                        else Previous.Remove(f[0]);
                    }
                }
            }
            catch (IOException) { reuse = false; }
        }
        _writer = new StreamWriter(new FileStream(FilePath, reuse ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read),
                                   new UTF8Encoding(false)) { AutoFlush = true };
        if (!reuse) _writer.WriteLine(Header + "\t" + sourceKey);
        Sync();
    }

    /// <summary>fsync del diario (igual que CloneJournal): lo que se anotó sobrevive a un corte de luz.</summary>
    private void Sync()
    {
        if (_writer is null) return;
        _writer.Flush();
        ((FileStream)_writer.BaseStream).Flush(true);
    }

    private void EnsureDir()
    {
        if (!Win32.TryGetAttributes(Directory).HasValue)
        {
            CopyRun.EnsureDirectory(Directory);
            Win32.SetFileAttributesW(Directory, Win32.ATTR_HIDDEN);
        }
    }

    public void Append(JournalEntry e)
    {
        lock (_lock)
        {
            _writer?.WriteLine($"{e.Rel}\t{e.Size}\t{e.SourceWrite}\t{e.Hash}\t{e.State}\t{e.DestRel}");
            if (e.State == "INICIO") Sync();   // esta línea decide qué es nuestro al retomar: tiene que estar en disco antes de escribir el archivo
        }
    }

    public void Dispose() { lock (_lock) { _writer?.Dispose(); _writer = null; } }

    /// <summary>Borra el diario (corrida terminada sin aborto) y la carpeta si quedó vacía.</summary>
    public void Delete()
    {
        Dispose();
        try
        {
            File.Delete(FilePath);
            Win32.RemoveDirectoryW(Directory);   // falla si todavía tiene algo: está bien
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
