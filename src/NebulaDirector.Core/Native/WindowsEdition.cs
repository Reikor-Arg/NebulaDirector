// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using Microsoft.Win32;

namespace NebulaDirector.Core.Native;

/// <summary>Edición de Windows según EditionID del registro (Core = Home).</summary>
public static class WindowsEdition
{
    public static string? ReadEditionId()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            return k?.GetValue("EditionID") as string;
        }
        catch { return null; }
    }

    /// <summary>HKLM\SYSTEM\CurrentControlSet\Control\ProductOptions\ProductType: WinNT (cliente), ServerNT o LanmanNT (Server).</summary>
    public static string? ReadProductType() => ReadString(@"SYSTEM\CurrentControlSet\Control\ProductOptions", "ProductType");

    /// <summary>InstallationType de CurrentVersion: Client, Server o "Server Core".</summary>
    public static string? ReadInstallationType() => ReadString(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "InstallationType");

    /// <summary>Número de compilación de Windows (CurrentBuildNumber); 0 si no se pudo leer.</summary>
    public static int CurrentBuild()
    {
        try { return int.TryParse(ReadString(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber"), out var b) ? b : 0; }
        catch { return 0; }
    }

    private static string? ReadString(string key, string name)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(key);
            return k?.GetValue(name) as string;
        }
        catch { return null; }
    }

    /// <summary>
    /// Server si ProductType es ServerNT/LanmanNT, o InstallationType empieza con Server, o EditionID empieza con Server
    /// (ServerStandard, ServerDatacenter, sus Eval, Core...). "Eval" solo no alcanza: EnterpriseEval es cliente.
    /// </summary>
    public static WindowsEditionKind Parse(string? editionId, string? productType = null, string? installationType = null)
    {
        var id = editionId?.Trim() ?? "";
        var pt = productType?.Trim() ?? "";
        var it = installationType?.Trim() ?? "";
        if (pt.Equals("ServerNT", StringComparison.OrdinalIgnoreCase) || pt.Equals("LanmanNT", StringComparison.OrdinalIgnoreCase)
            || it.StartsWith("Server", StringComparison.OrdinalIgnoreCase) || id.StartsWith("Server", StringComparison.OrdinalIgnoreCase))
            return WindowsEditionKind.Server;
        if (id.StartsWith("Core", StringComparison.OrdinalIgnoreCase)) return WindowsEditionKind.Core;
        if (id.StartsWith("ProfessionalWorkstation", StringComparison.OrdinalIgnoreCase)) return WindowsEditionKind.Other;   // Pro for Workstations sí formatea ReFS
        if (id.StartsWith("Professional", StringComparison.OrdinalIgnoreCase)) return WindowsEditionKind.Professional;
        if (id.StartsWith("Enterprise", StringComparison.OrdinalIgnoreCase)) return WindowsEditionKind.Enterprise;
        if (id.StartsWith("Education", StringComparison.OrdinalIgnoreCase)) return WindowsEditionKind.Education;
        return WindowsEditionKind.Other;
    }

    public static WindowsEditionKind Current() => Parse(ReadEditionId(), ReadProductType(), ReadInstallationType());

    public static bool IsServer(WindowsEditionKind e) => e == WindowsEditionKind.Server;

    /// <summary>Server Core: sin escritorio (InstallationType "Server Core"); la ventana no existe, se usa la consola.</summary>
    public static bool IsServerCore(string? installationType) =>
        (installationType?.Trim() ?? "").Equals("Server Core", StringComparison.OrdinalIgnoreCase);

    public static bool IsServerCore() => IsServerCore(ReadInstallationType());

    /// <summary>Dev Drive existe desde Windows 11 22H2 (compilación 22621) y Windows Server 2025 (26100); antes no hay.</summary>
    public static bool DevDriveSupported(WindowsEditionKind e, int build) => build >= (IsServer(e) ? 26100 : 22621);

    /// <summary>OpenZFS for Windows solo anda desde la compilación 17763 (Windows 10 1809 / Server 2019): en 14393 (Server 2016) el pool se crea pero la letra nunca aparece y zpool destroy se cuelga (validado en la VM).</summary>
    public const int ZfsMinBuild = 17763;

    public static bool ZfsSupported(int build) => build >= ZfsMinBuild;

    public static bool ZfsAvailable() => ZfsSupported(CurrentBuild());

    public static bool DevDriveAvailable() => DevDriveSupported(Current(), CurrentBuild());

    public static bool IsHome(WindowsEditionKind e) => e == WindowsEditionKind.Core;

    /// <summary>Validado en la VM: Home y Pro no formatean ReFS común ("ReFS file system is not supported on this device"); solo como Dev Drive. Server (validado en 2025), Enterprise y Pro for Workstations sí lo formatean.</summary>
    public static bool NoPlainRefs(WindowsEditionKind e) => e is WindowsEditionKind.Core or WindowsEditionKind.Professional;
}
