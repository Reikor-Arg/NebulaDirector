using System.Management;
using DiskSavior.Core.Clone;
using DiskSavior.Core.Contracts;

namespace DiskSavior.Core.Raid;

/// <summary>
/// ISpacesApi real: root\Microsoft\Windows\Storage. La llamada es la que anduvo en la VM (Windows 11 Pro):
/// MSFT_StorageSubSystem 'Windows Storage*'.CreateStoragePool, MSFT_StoragePool.CreateVirtualDisk, MSFT_Disk.Initialize/CreatePartition,
/// MSFT_Volume.Format; se borra con DeleteObject (Delete() no está soportado) del disco virtual y después del pool. Necesita admin.
/// </summary>
public sealed class CimSpacesApi : ISpacesApi
{
    private const string StorageScope = @"\\.\root\Microsoft\Windows\Storage";

    private static ManagementScope Scope()
    {
        var s = new ManagementScope(StorageScope);
        s.Connect();
        return s;
    }

    private static ManagementObjectCollection Query(ManagementScope scope, string wql) =>
        new ManagementObjectSearcher(scope, new ObjectQuery(wql)).Get();

    private const long Slab = 256L * 1024 * 1024;

    private static long RoundDown(long bytes) => bytes / Slab * Slab;

    /// <summary>Error de una llamada WMI de Espacios, con el código de retorno para poder decidir si se reintenta.</summary>
    private sealed class SpacesCallException(string message, uint code) : IOException(message) { public uint Code { get; } = code; }

    /// <summary>MSFT_StoragePool.GetSupportedSize: el disco virtual más grande que Windows deja crear con esa resiliencia (VirtualDiskSizeMax).</summary>
    private static long? SupportedMax(ManagementObject pool, string resiliency)
    {
        try
        {
            var ps = pool.GetMethodParameters("GetSupportedSize");
            ps["ResiliencySettingName"] = resiliency;
            var r = pool.InvokeMethod("GetSupportedSize", ps, null);
            if (r is null || (r["ReturnValue"] is { } rv && Convert.ToUInt32(rv) != 0)) return null;
            return r["VirtualDiskSizeMax"] is { } v ? Convert.ToInt64(v) : null;
        }
        catch (ManagementException) { return null; }
    }

    private static ManagementBaseObject Call(ManagementObject o, string method, params (string name, object value)[] args)
    {
        var ps = o.GetMethodParameters(method);
        foreach (var (n, v) in args) ps[n] = v;
        var r = o.InvokeMethod(method, ps, null);
        uint rv = r?["ReturnValue"] is { } x ? Convert.ToUInt32(x) : 0;
        if (rv != 0)
            throw new SpacesCallException($"{o.ClassPath.ClassName}.{method} devolvió {rv}{DiskTools.DescribeStorageError(rv)}.", rv);
        return r!;
    }

    private static string Trim(object? v) => (v as string)?.Trim() ?? "";
    private static string? TrimOrNull(object? v) => Trim(v) is { Length: > 0 } s ? s : null;
    private static long Long(object? v) => v is null ? 0 : Convert.ToInt64(v);

    // ------------------------------------------------------------ lectura

    private static PhysicalDiskState ToState(ManagementBaseObject pd)
    {
        _ = int.TryParse(pd["DeviceId"] as string, out var n);
        var reasons = pd["CannotPoolReason"] is ushort[] r ? string.Join(",", r) : null;
        return new PhysicalDiskState(n, Trim(pd["Model"]) is { Length: > 0 } m ? m : Trim(pd["FriendlyName"]),
            TrimOrNull(pd["SerialNumber"]), TrimOrNull(pd["UniqueId"]), Long(pd["Size"]),
            pd["CanPool"] is bool b && b, string.IsNullOrEmpty(reasons) ? null : reasons);
    }

    public IReadOnlyList<PhysicalDiskState> PhysicalDisks()
    {
        var list = new List<PhysicalDiskState>();
        foreach (ManagementObject pd in Query(Scope(), "SELECT * FROM MSFT_PhysicalDisk")) using (pd) list.Add(ToState(pd));
        return list;
    }

    private static string Health(object? v) => v is ushort u ? u switch { 0 => "Healthy", 1 => "Warning", 2 => "Unhealthy", _ => "Unknown" } : "Unknown";

    private static string Operational(object? v) => v is ushort[] a && a.Length > 0
        ? a[0] switch { 2 => "OK", 3 => "Degraded", 5 => "PredictiveFailure", 10 => "Stopped", _ => a[0].ToString() } : "Unknown";

    public IReadOnlyList<StoragePoolInfo> Pools()
    {
        var result = new List<StoragePoolInfo>();
        foreach (ManagementObject pool in Query(Scope(), "SELECT * FROM MSFT_StoragePool WHERE IsPrimordial = FALSE"))
        {
            using (pool)
            {
                var members = new List<PoolMemberInfo>();
                foreach (ManagementObject pd in pool.GetRelated("MSFT_PhysicalDisk", "MSFT_StoragePoolToPhysicalDisk", null, null, null, null, false, null))
                    using (pd) { var s = ToState(pd); members.Add(new PoolMemberInfo(s.Number, s.Model, s.Serial, s.UniqueId, s.SizeBytes)); }

                var vdisks = new List<VirtualDiskInfo>();
                foreach (ManagementObject vd in pool.GetRelated("MSFT_VirtualDisk", "MSFT_StoragePoolToVirtualDisk", null, null, null, null, false, null))
                    using (vd)
                    {
                        var kind = Trim(vd["ResiliencySettingName"]).ToLowerInvariant() switch
                        { "mirror" => ResiliencyKind.Mirror, "parity" => ResiliencyKind.Parity, _ => ResiliencyKind.Simple };
                        int? diskNumber = null;
                        try
                        {
                            foreach (ManagementObject d in vd.GetRelated("MSFT_Disk", "MSFT_VirtualDiskToDisk", null, null, null, null, false, null))
                                using (d) diskNumber = Convert.ToInt32(d["Number"]);
                        }
                        catch (ManagementException) { /* el disco virtual no tiene disco visible (desconectado) */ }
                        vdisks.Add(new VirtualDiskInfo(Trim(vd["FriendlyName"]), kind,
                            vd["NumberOfDataCopies"] is { } nc ? Convert.ToInt32(nc) : 1, Long(vd["Size"]), Long(vd["FootprintOnPool"]),
                            vd["ProvisioningType"] is { } pt && Convert.ToInt32(pt) == 1, Health(vd["HealthStatus"]), Operational(vd["OperationalStatus"]), diskNumber));
                    }
                result.Add(new StoragePoolInfo(Trim(pool["FriendlyName"]), Long(pool["Size"]), Long(pool["AllocatedSize"]),
                    members.Select(m => m.DiskNumber).OrderBy(x => x).ToList(), vdisks, members));
            }
        }
        return result;
    }

    // ------------------------------------------------------------ pool

    public void CreatePool(string name, IReadOnlyList<PhysicalDiskState> disks)
    {
        var scope = Scope();
        var chosen = new List<ManagementObject>();
        ManagementObject? ss = null;
        try
        {
            // Lectura fresca de cada disco físico: mismo UniqueId, mismo tamaño y todavía CanPool.
            var all = Query(scope, "SELECT * FROM MSFT_PhysicalDisk").Cast<ManagementObject>().ToList();
            try
            {
                foreach (var want in disks)
                {
                    var pd = all.FirstOrDefault(x => ToState(x).Number == want.Number)
                             ?? throw new IOException($"Windows no ve el disco físico {want.Number}. No toqué nada.");
                    var now = ToState(pd);
                    if (now.CanPool is false || now.SizeBytes != want.SizeBytes || !string.Equals(now.UniqueId, want.UniqueId, StringComparison.OrdinalIgnoreCase))
                        throw new IOException($"El disco {want.Number} ya no es el del plan o no se puede agregar a un pool. No toqué nada.");
                    chosen.Add(pd);
                }
                foreach (var x in all.Where(x => !chosen.Contains(x))) x.Dispose();

                foreach (ManagementObject s in Query(scope, "SELECT * FROM MSFT_StorageSubSystem WHERE FriendlyName LIKE 'Windows Storage%'"))
                { ss = s; break; }
                if (ss is null) throw new IOException("Windows no tiene el subsistema 'Windows Storage'.");

                var ps = ss.GetMethodParameters("CreateStoragePool");
                ps["FriendlyName"] = name;
                // PhysicalDisks tiene que viajar tipado: referencias (rutas) si el parámetro es REF, instancias si es embebido.
                if (ps.Properties["PhysicalDisks"].Type == CimType.Reference)
                    ps["PhysicalDisks"] = chosen.Select(c => c.Path.Path).ToArray();
                else
                    ps["PhysicalDisks"] = chosen.Cast<ManagementBaseObject>().ToArray();
                var r = ss.InvokeMethod("CreateStoragePool", ps, null);
                uint rv = r?["ReturnValue"] is { } x2 ? Convert.ToUInt32(x2) : 0;
                if (rv != 0) throw new IOException($"MSFT_StorageSubSystem.CreateStoragePool devolvió {rv}{DiskTools.DescribeStorageError(rv)}.");
            }
            finally { foreach (var c in chosen) c.Dispose(); }
        }
        finally { ss?.Dispose(); }
    }

    private static ManagementObject? FindPool(ManagementScope scope, string name)
    {
        ManagementObject? found = null;
        foreach (ManagementObject p in Query(scope, "SELECT * FROM MSFT_StoragePool WHERE IsPrimordial = FALSE"))
        {
            if (found is null && string.Equals(Trim(p["FriendlyName"]), name, StringComparison.OrdinalIgnoreCase)) found = p; else p.Dispose();
        }
        return found;
    }

    private static ManagementObject? FindVirtualDisk(ManagementObject pool, string name)
    {
        ManagementObject? found = null;
        foreach (ManagementObject v in pool.GetRelated("MSFT_VirtualDisk", "MSFT_StoragePoolToVirtualDisk", null, null, null, null, false, null))
        {
            if (found is null && string.Equals(Trim(v["FriendlyName"]), name, StringComparison.OrdinalIgnoreCase)) found = v; else v.Dispose();
        }
        return found;
    }

    // ------------------------------------------------------------ disco virtual

    public int CreateVirtualDisk(string pool, string name, ResiliencyKind resiliency, int dataCopies, int columns, long sizeBytes, bool thin)
    {
        var scope = Scope();
        using var p = FindPool(scope, pool) ?? throw new IOException($"No existe el pool '{pool}'.");
        var args = new List<(string, object)>
        {
            ("FriendlyName", name), ("Size", (ulong)sizeBytes),
            ("ResiliencySettingName", resiliency switch { ResiliencyKind.Mirror => "Mirror", ResiliencyKind.Parity => "Parity", _ => "Simple" }),
            ("ProvisioningType", (ushort)(thin ? 1 : 2)),
        };
        // Mirror se define por copias; Parity por la redundancia en discos (1 = paridad simple, 2 = doble): con NumberOfDataCopies=2 Windows contesta 1 (no soportado).
        if (resiliency == ResiliencyKind.Mirror) args.Add(("NumberOfDataCopies", (ushort)dataCopies));
        if (resiliency == ResiliencyKind.Parity) args.Add(("PhysicalDiskRedundancy", (ushort)(dataCopies - 1)));
        if (resiliency == ResiliencyKind.Parity) args.Add(("NumberOfColumns", (ushort)columns));
        var resName = (string)args[2].Item2;

        // Un disco Fixed no puede pasar de lo que Windows dice que soporta este pool para esa resiliencia (el cálculo propio es una estimación).
        long size = sizeBytes;
        if (!thin && SupportedMax(p, resName) is { } max0 && max0 > 0 && max0 < size) size = RoundDown(max0);
        for (int attempt = 0; ; attempt++)
        {
            args[1] = ("Size", (ulong)size);
            try { Call(p, "CreateVirtualDisk", args.ToArray()); break; }
            catch (SpacesCallException ex) when (ex.Code == 1 && !thin && attempt < 4)
            {
                // 1 = no soportado: casi siempre es el tamaño. Se reintenta con el máximo que informa Windows (o, si no lo informa, un escalón menos).
                long next = SupportedMax(p, resName) is { } m && m > 0 && RoundDown(m) < size ? RoundDown(m) : size - Slab;
                if (next < Slab) throw;
                size = next;
            }
        }

        // El disco de Windows del disco virtual aparece un rato después.
        var until = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            using var vd = FindVirtualDisk(p, name);
            if (vd is not null)
                foreach (ManagementObject d in vd.GetRelated("MSFT_Disk", "MSFT_VirtualDiskToDisk", null, null, null, null, false, null))
                    using (d) return Convert.ToInt32(d["Number"]);
            if (DateTime.UtcNow > until) throw new IOException($"Creé el disco virtual '{name}' pero Windows no le muestra un disco (revisá con: raid list).");
            Thread.Sleep(1000);
            DiskTools.RefreshStorage();
        }
    }

    public void InitializeAndFormat(int diskNumber, VolumeFileSystem fs, string label, char? letter)
    {
        var scope = Scope();
        DiskTools.WithDisk(scope, diskNumber, d =>
        {
            DiskTools.Invoke(d, "Initialize", ("PartitionStyle", (ushort)2));
            return 0;
        });
        string? volPath = null;
        DiskTools.WithDisk(scope, diskNumber, d =>
        {
            var args = new List<(string, object)> { ("UseMaximumSize", true) };
            if (letter is { } l) args.Add(("DriveLetter", char.ToUpperInvariant(l)));
            else args.Add(("AssignDriveLetter", true));
            DiskTools.Invoke(d, "CreatePartition", args.ToArray());
            return 0;
        });

        var until = DateTime.UtcNow.AddSeconds(60);
        while (volPath is null)
        {
            foreach (ManagementObject part in Query(scope, $"SELECT * FROM MSFT_Partition WHERE DiskNumber={diskNumber}"))
                using (part)
                    volPath ??= (part["AccessPaths"] as string[])?.FirstOrDefault(a => a.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase));
            if (volPath is not null) break;
            if (DateTime.UtcNow > until) throw new IOException($"Windows no muestra el volumen del disco {diskNumber}.");
            Thread.Sleep(1000);
            DiskTools.RefreshStorage();
        }

        string fsName = fs switch { VolumeFileSystem.ReFS => "ReFS", VolumeFileSystem.Fat32 => "FAT32", VolumeFileSystem.ExFat => "exFAT", _ => "NTFS" };
        foreach (ManagementObject v in Query(scope, "SELECT * FROM MSFT_Volume"))
        {
            using (v)
            {
                if (!string.Equals(v["Path"] as string, volPath, StringComparison.OrdinalIgnoreCase)) continue;
                Call(v, "Format", ("FileSystem", fsName), ("FileSystemLabel", label), ("Full", false), ("Force", true));
                return;
            }
        }
        throw new IOException($"No encontré el volumen {volPath} para formatear.");
    }

    // ------------------------------------------------------------ borrado

    public void DeleteVirtualDisk(string pool, string name)
    {
        var scope = Scope();
        using var p = FindPool(scope, pool) ?? throw new IOException($"No existe el pool '{pool}'.");
        using var vd = FindVirtualDisk(p, name) ?? throw new IOException($"No existe el disco virtual '{name}' en el pool '{pool}'.");
        Call(vd, "DeleteObject");
    }

    public void DeletePool(string name)
    {
        using var p = FindPool(Scope(), name) ?? throw new IOException($"No existe el pool '{name}'.");
        Call(p, "DeleteObject");
    }
}
