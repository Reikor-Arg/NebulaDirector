// SPDX-License-Identifier: GPL-3.0-or-later
using Microsoft.Win32;

namespace NebulaDirector.Core.Native;

/// <summary>
/// Versión instalada de .NET Framework 4.x. System.Management (WMI) usa wminet_utils.dll del Framework del sistema:
/// con uno viejo (Windows Server 2016 de fábrica trae 4.6.2) falla con "does not have all required functions".
/// </summary>
public static class NetFramework
{
    /// <summary>Release mínimo validado: 4.7.2 (461808 en Windows 10 1803 o más nuevo, 461814 en el resto).</summary>
    public const int ReleaseMinimo = 461808;
    public const string NombreMinimo = "4.7.2";
    public const string UrlDescarga = "https://dotnet.microsoft.com/download/dotnet-framework";

    /// <summary>HKLM\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full\Release; 0 si no se pudo leer.</summary>
    public static int LeerRelease()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full");
            return k?.GetValue("Release") is int r ? r : 0;
        }
        catch { return 0; }
    }

    /// <summary>Falta actualizar: se leyó un Release y es menor al mínimo. Si no se pudo leer no se avisa (no se sabe).</summary>
    public static bool EsInsuficiente(int release, int minimo = ReleaseMinimo) => release > 0 && release < minimo;
}
