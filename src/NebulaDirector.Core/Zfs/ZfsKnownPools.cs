// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text;
using NebulaDirector.Core.Clone;

namespace NebulaDirector.Core.Zfs;

/// <summary>
/// Pools ZFS que creó o convirtió Nebula Director (un nombre por línea en <c>%ProgramData%\NebulaDirector\estado\pools-zfs.txt</c>).
/// Tras reiniciar OpenZFS for Windows no auto-importa (la numeración HarddiskXPartitionY cambia): Nebula Director los vuelve a importar.
/// El nombre se revalida contra <see cref="ZpoolCli.IsValidPoolName"/> al leerlo: el archivo lo puede escribir cualquiera.
/// </summary>
public sealed class ZfsKnownPools
{
    private readonly string? _fixedPath;
    private string _path => _fixedPath ?? Path.Combine(CloneJournal.DefaultDirectory, "pools-zfs.txt");

    public ZfsKnownPools(string? path = null) { _fixedPath = path; }

    public IReadOnlyList<string> Read()
    {
        try
        {
            if (!File.Exists(_path)) return Array.Empty<string>();
            return File.ReadAllLines(_path).Select(l => l.Trim()).Where(ZpoolCli.IsValidPoolName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    public void Remember(string pool)
    {
        if (!ZpoolCli.IsValidPoolName(pool)) return;
        Write(Read().Append(pool).Distinct(StringComparer.OrdinalIgnoreCase));
    }

    public void Forget(string pool) => Write(Read().Where(n => !string.Equals(n, pool, StringComparison.OrdinalIgnoreCase)));

    private void Write(IEnumerable<string> names)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllLines(_path, names, new UTF8Encoding(false));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* mejor esfuerzo: sin la lista, se importa a mano */ }
    }
}
