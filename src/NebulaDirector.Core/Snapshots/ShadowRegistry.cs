// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;

namespace NebulaDirector.Core.Snapshots;

/// <summary>
/// Anota las Instantáneas VSS que crea Nebula Director (id, proceso dueño y su hora de inicio) para poder borrar las huérfanas
/// si el proceso murió sin limpiar. Solo se tocan los ids anotados acá: jamás una Instantánea ajena.
/// </summary>
internal sealed class ShadowRegistry
{
    private static readonly object Gate = new();
    private readonly string? _dir;
    private string _path => Path.Combine(_dir ?? NebulaDirector.Core.Native.SecureDir.Get("estado"), "vss-propias.tsv");

    public ShadowRegistry(string? dir)
    {
        _dir = dir;
    }

    public string FilePath => _path;

    private sealed record Entry(string Id, int Pid, long StartTicks);

    public void Add(string id)
    {
        using var me = Process.GetCurrentProcess();
        Update(list => list.Add(new Entry(id, me.Id, me.StartTime.ToUniversalTime().Ticks)));
    }

    public void Remove(string id) => Update(list => list.RemoveAll(e => e.Id == id));

    /// <summary>Ids anotados cuyo proceso dueño ya no existe.</summary>
    public List<string> Orphans(Func<int, long, bool>? isAlive = null)
    {
        isAlive ??= IsAlive;
        lock (Gate)
        {
            try { return Read().Where(e => !isAlive(e.Pid, e.StartTicks)).Select(e => e.Id).ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new List<string>(); }
        }
    }

    /// <summary>Borra (con delete) las huérfanas y las saca de la lista; si borrar falla, queda anotada para la próxima vez.</summary>
    public void CleanOrphans(Action<string> delete, Func<int, long, bool>? isAlive = null)
    {
        foreach (var id in Orphans(isAlive))
        {
            try { delete(id); Remove(id); }
            catch { /* se reintenta en la próxima corrida */ }
        }
    }

    public static bool IsAlive(int pid, long startTicks)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.StartTime.ToUniversalTime().Ticks == startTicks;
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return true; }   // sin permiso para mirarlo: se lo da por vivo (no se borra nada)
    }

    private void Update(Action<List<Entry>> change)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var list = Read();
                change(list);
                File.WriteAllLines(_path, list.Select(e => $"{e.Id}\t{e.Pid}\t{e.StartTicks}"));
            }
            catch (IOException) { }                  // anotar es mejor esfuerzo: nunca rompe la Copia
            catch (UnauthorizedAccessException) { }
        }
    }

    private List<Entry> Read()
    {
        var list = new List<Entry>();
        if (!File.Exists(_path)) return list;
        foreach (var line in File.ReadAllLines(_path))
        {
            var f = line.Split('\t');
            if (f.Length == 3 && int.TryParse(f[1], out int pid) && long.TryParse(f[2], out long t)) list.Add(new Entry(f[0], pid, t));
        }
        return list;
    }
}
