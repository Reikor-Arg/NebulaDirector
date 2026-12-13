// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;

namespace NebulaDirector.Core.Native;

public static class Privileges
{
    private static readonly string[] Names =
    {
        "SeBackupPrivilege", "SeRestorePrivilege", "SeSecurityPrivilege",
        "SeManageVolumePrivilege", "SeTakeOwnershipPrivilege",
    };

    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint SE_PRIVILEGE_ENABLED = 0x2;

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LookupPrivilegeValueW(string? systemName, string name, out LUID luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES newState,
                                                     uint bufferLength, IntPtr previous, IntPtr returnLength);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>Habilita los privilegios en el token del proceso. Devuelve los que no se pudieron habilitar.</summary>
    public static IReadOnlyList<string> EnableAll()
    {
        var failed = new List<string>();
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out var token))
            return Names;
        try
        {
            foreach (var name in Names)
            {
                if (!LookupPrivilegeValueW(null, name, out var luid)) { failed.Add(name); continue; }
                var tp = new TOKEN_PRIVILEGES { PrivilegeCount = 1, Luid = luid, Attributes = SE_PRIVILEGE_ENABLED };
                // AdjustTokenPrivileges devuelve true aunque no asigne todo: hay que mirar GetLastError (1300 = no asignado).
                if (!AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero)
                    || Marshal.GetLastWin32Error() != 0)
                    failed.Add(name);
            }
        }
        finally { CloseHandle(token); }
        return failed;
    }
}
