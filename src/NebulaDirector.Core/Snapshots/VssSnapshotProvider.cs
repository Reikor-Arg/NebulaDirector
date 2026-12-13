// SPDX-License-Identifier: GPL-3.0-or-later
using System.Management;
using System.Security.Principal;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.Core.Snapshots;

/// <summary>Crea Instantáneas VSS con Win32_ShadowCopy.Create (clase ClientAccessible).</summary>
public sealed class VssSnapshotProvider : ISnapshotProvider
{
    private readonly ShadowRegistry _registry;

    public VssSnapshotProvider() : this(null) { }

    /// <summary>stateDir: dónde se anotan las Instantáneas propias (por defecto %ProgramData%\NebulaDirector\estado, carpeta solo de administradores).</summary>
    internal VssSnapshotProvider(string? stateDir) { _registry = new ShadowRegistry(stateDir); }

    public ISnapshot Create(string volumeRoot)
    {
        if (string.IsNullOrWhiteSpace(volumeRoot))
            throw new ArgumentException("Falta el volumen.", nameof(volumeRoot));
        using (var id = WindowsIdentity.GetCurrent())
            if (!new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator))
                throw new UnauthorizedAccessException("Para crear una Instantánea hace falta ejecutar como administrador.");

        // Win32_ShadowCopy.Create solo admite contextos persistentes: si matan el proceso la Instantánea queda viva.
        // Por eso se anota cada una que creamos y acá se borran las anotadas cuyo proceso dueño ya no existe (nunca las ajenas).
        try { _registry.CleanOrphans(Delete); } catch { /* mejor esfuerzo */ }

        string vol = volumeRoot.Length >= 2 && volumeRoot[1] == ':'
            ? char.ToUpperInvariant(volumeRoot[0]) + @":\"
            : (volumeRoot.EndsWith('\\') ? volumeRoot : volumeRoot + "\\");

        string? shadowId;
        uint rc;
        try
        {
            using var cls = new ManagementClass(new ManagementScope(@"\\.\root\cimv2"), new ManagementPath("Win32_ShadowCopy"), null);
            using var inP = cls.GetMethodParameters("Create");
            inP["Volume"] = vol;
            inP["Context"] = "ClientAccessible";
            using var outP = cls.InvokeMethod("Create", inP, null);
            rc = Convert.ToUInt32(outP["ReturnValue"]);
            shadowId = outP["ShadowID"] as string;
        }
        catch (ManagementException ex)
        {
            throw new InvalidOperationException($"VSS falló al crear la Instantánea de {vol}: {ex.Message}", ex);
        }
        if (rc != 0 || string.IsNullOrEmpty(shadowId))
            throw new InvalidOperationException($"VSS falló al crear la Instantánea de {vol}: {Describe(rc)}.");

        _registry.Add(shadowId);
        string? device = null;
        try
        {
            using var s = new ManagementObjectSearcher(@"root\cimv2",
                $"SELECT DeviceObject FROM Win32_ShadowCopy WHERE ID='{shadowId}'");
            foreach (ManagementObject o in s.Get()) { device = o["DeviceObject"] as string; o.Dispose(); }
        }
        catch (ManagementException ex)
        {
            Delete(shadowId); _registry.Remove(shadowId);
            throw new InvalidOperationException($"VSS creó la Instantánea pero no pude leer su dispositivo: {ex.Message}", ex);
        }
        if (string.IsNullOrEmpty(device))
        {
            Delete(shadowId); _registry.Remove(shadowId);
            throw new InvalidOperationException("VSS creó la Instantánea pero no devolvió el DeviceObject.");
        }
        device = device.TrimEnd('\\');
        if (device.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase)) device = @"\\?\GLOBALROOT" + device;
        return new VssSnapshot(vol, device, shadowId, _registry);
    }

    internal static string Describe(uint rc) => rc switch
    {
        1 => "acceso denegado",
        2 => "argumento inválido",
        3 => "volumen no encontrado",
        4 => "volumen demasiado chico",
        5 => "parámetro de la Instantánea inválido",
        6 => "ya hay otra Instantánea en curso del volumen",
        7 => "el volumen no soporta Instantáneas",
        8 => "error inesperado de VSS",
        9 => "proveedor de Instantáneas no registrado",
        10 => "error de VSS (dato no válido)",
        11 => "proveedor de Instantáneas no registrado",
        12 => "el volumen no admite el contexto pedido",
        _ => $"código {rc}",
    };

    internal static void Delete(string shadowId)
    {
        using var s = new ManagementObjectSearcher(@"root\cimv2", $"SELECT * FROM Win32_ShadowCopy WHERE ID='{shadowId}'");
        foreach (ManagementObject o in s.Get())
        {
            try { o.Delete(); } finally { o.Dispose(); }
        }
    }

    private sealed class VssSnapshot : ISnapshot
    {
        private readonly string _shadowId;
        private readonly ShadowRegistry _registry;
        private int _disposed;

        public VssSnapshot(string volume, string device, string shadowId, ShadowRegistry registry)
        {
            OriginalVolume = volume; DeviceObject = device; _shadowId = shadowId; _registry = registry;
        }

        public string OriginalVolume { get; }
        public string DeviceObject { get; }

        public string MapPath(string originalPath)
        {
            if (string.IsNullOrEmpty(originalPath)) throw new ArgumentException("Ruta vacía.", nameof(originalPath));
            string p = originalPath;
            // Con un volumen por GUID (\\?\Volume{..}\) el prefijo \\?\ es parte del volumen y se conserva; con letra (D:\) se descarta.
            if (p.StartsWith(@"\\?\", StringComparison.Ordinal) && !p.StartsWith(OriginalVolume, StringComparison.OrdinalIgnoreCase)) p = p.Substring(4);
            if (!p.StartsWith(OriginalVolume, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"La ruta '{originalPath}' no está en el volumen {OriginalVolume}.", nameof(originalPath));
            string rel = p.Substring(OriginalVolume.Length).TrimStart('\\');
            string dev = DeviceObject;
            return rel.Length == 0 ? dev + "\\" : dev + "\\" + rel;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
            GC.SuppressFinalize(this);
            try { Delete(_shadowId); _registry.Remove(_shadowId); } catch { /* sigue anotada: se borra en la próxima corrida */ }
        }

        ~VssSnapshot()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
            try { Delete(_shadowId); _registry.Remove(_shadowId); } catch { }
        }
    }
}
