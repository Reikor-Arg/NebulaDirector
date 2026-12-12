using DiskSavior.Core.Contracts;
using Microsoft.Win32;

namespace DiskSavior.Core.Native;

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

    public static WindowsEditionKind Parse(string? editionId)
    {
        var id = editionId?.Trim() ?? "";
        if (id.StartsWith("Core", StringComparison.OrdinalIgnoreCase)) return WindowsEditionKind.Core;
        if (id.StartsWith("ProfessionalWorkstation", StringComparison.OrdinalIgnoreCase)) return WindowsEditionKind.Other;   // Pro for Workstations sí formatea ReFS
        if (id.StartsWith("Professional", StringComparison.OrdinalIgnoreCase)) return WindowsEditionKind.Professional;
        if (id.StartsWith("Enterprise", StringComparison.OrdinalIgnoreCase)) return WindowsEditionKind.Enterprise;
        if (id.StartsWith("Education", StringComparison.OrdinalIgnoreCase)) return WindowsEditionKind.Education;
        return WindowsEditionKind.Other;
    }

    public static WindowsEditionKind Current() => Parse(ReadEditionId());

    public static bool IsHome(WindowsEditionKind e) => e == WindowsEditionKind.Core;

    /// <summary>Validado en la VM: Home y Pro no formatean ReFS común ("ReFS file system is not supported on this device"); solo como Dev Drive.</summary>
    public static bool NoPlainRefs(WindowsEditionKind e) => e is WindowsEditionKind.Core or WindowsEditionKind.Professional;
}
