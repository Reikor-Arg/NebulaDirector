// SPDX-License-Identifier: GPL-3.0-or-later
using Microsoft.Win32;

namespace NebulaDirector.Core.Zfs;

/// <summary>Lo que el registro dice de la instalación de OpenZFS for Windows.</summary>
public sealed record ZfsInstallInfo(bool Installed, string? Version, string? InstallLocation, bool DriverService);

/// <summary>Seam sobre el registro (se reemplaza por un fake en los tests).</summary>
public interface IZfsRegistry
{
    ZfsInstallInfo Read();
}

public sealed class WindowsZfsRegistry : IZfsRegistry
{
    public const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{61A38ED1-4D3F-4869-A8D5-87A58A301D56}_is1";
    public const string ServiceKey = @"SYSTEM\CurrentControlSet\Services\OpenZFS";

    public ZfsInstallInfo Read()
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var k = hklm.OpenSubKey(UninstallKey);
            if (k is null) continue;
            using var svc = hklm.OpenSubKey(ServiceKey);
            var loc = (k.GetValue("InstallLocation") as string)?.Trim();
            var ver = (k.GetValue("DisplayVersion") as string)?.Trim();
            return new ZfsInstallInfo(true, ver, string.IsNullOrEmpty(loc) ? null : loc, svc is not null);
        }
        return new ZfsInstallInfo(false, null, null, false);
    }
}
