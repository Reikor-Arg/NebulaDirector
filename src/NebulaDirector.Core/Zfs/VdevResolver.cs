// SPDX-License-Identifier: GPL-3.0-or-later
using System.Management;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;

namespace NebulaDirector.Core.Zfs;

/// <summary>Busca una partición por su GUID GPT en el momento de la llamada. Devuelve todas las que lo tengan (discos clonados repiten GUID).</summary>
public interface IPartitionLookup
{
    IReadOnlyList<(int Disk, int Partition)> FindByGuid(Guid gptId);
}

public sealed class WmiPartitionLookup : IPartitionLookup
{
    public IReadOnlyList<(int Disk, int Partition)> FindByGuid(Guid gptId)
    {
        var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
        scope.Connect();
        // MSFT_Partition.Guid viene como "{xxxxxxxx-xxxx-...}"; la comparación de WQL no distingue mayúsculas.
        using var s = new ManagementObjectSearcher(scope, new ObjectQuery($"SELECT DiskNumber, PartitionNumber FROM MSFT_Partition WHERE Guid='{{{gptId:D}}}'"));
        var res = new List<(int, int)>();
        foreach (ManagementObject o in s.Get())
            using (o) res.Add((Convert.ToInt32(o["DiskNumber"]), Convert.ToInt32(o["PartitionNumber"])));
        return res;
    }
}

/// <summary>
/// Convierte un <see cref="VdevTarget"/> en el nombre de dispositivo que entiende zpool. HarddiskNPartitionM cambia al agregar un disco
/// o reiniciar (issue #220 de OpenZFS for Windows): se resuelve por el GUID de la partición justo antes de cada comando y nunca se guarda.
/// </summary>
public sealed class VdevResolver
{
    private readonly IPartitionLookup _lookup;
    private readonly DiskText _t;
    private readonly Action<DiskInfo>? _assertDisk;

    /// <param name="assertDisk">Revalida que el número de disco sigue siendo ese disco (identidad). Lanza si no. null = no se revalida (tests).</param>
    public VdevResolver(IPartitionLookup lookup, DiskText t, Action<DiskInfo>? assertDisk = null) { _lookup = lookup; _t = t; _assertDisk = assertDisk; }

    /// <summary>"HarddiskNPartitionM", el nombre con el que se crea o agrega el vdev.</summary>
    public string Resolve(VdevTarget target)
    {
        if (target.PartitionGptId == Guid.Empty) throw new InvalidOperationException(_t("zfs.err.vdev.singuid"));
        _assertDisk?.Invoke(target.Disk);
        var found = _lookup.FindByGuid(target.PartitionGptId);
        if (found.Count == 0) throw new InvalidOperationException(_t("zfs.err.vdev.noexiste", target.PartitionGptId));
        if (found.Count > 1) throw new InvalidOperationException(_t("zfs.err.vdev.repetido", target.PartitionGptId));
        // La partición tiene que estar en el disco del plan (el número ya se revalidó arriba contra la identidad del disco).
        if (found[0].Disk != target.Disk.Number)
            throw new InvalidOperationException(_t("zfs.err.vdev.otrodisco", target.PartitionGptId, found[0].Disk, target.Disk.Number));
        return $"Harddisk{found[0].Disk}Partition{found[0].Partition}";
    }

    /// <summary>"//?/HarddiskNPartitionM", como lo muestra zpool status -P y como lo exigen online -e y remove.</summary>
    public string ResolvePath(VdevTarget target) => "//?/" + Resolve(target);
}
