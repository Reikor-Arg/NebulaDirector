// SPDX-License-Identifier: GPL-3.0-or-later
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using NebulaDirector.Core.Native;
using Microsoft.Win32;

namespace NebulaDirector.Core.DiskOps;

/// <summary>
/// ISystemTweaks real. Hibernación: powercfg.exe. Instantáneas: vssadmin.exe (y WMI para contarlas, que no depende del idioma).
/// Paginación: el valor PagingFiles del registro y Win32_ComputerSystem.AutomaticManagedPagefile (rige al reiniciar). Rutas absolutas, solo admin.
/// </summary>
public sealed class WindowsSystemTweaks : ISystemTweaks
{
    private const string PowerKey = @"SYSTEM\CurrentControlSet\Control\Power";
    private const string MemKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management";

    private readonly IProcessRunner _runner;
    private readonly string _systemDir;

    public WindowsSystemTweaks(IProcessRunner runner, string? systemDir = null)
    {
        _runner = runner;
        _systemDir = systemDir ?? Environment.SystemDirectory;
    }

    private string Exe(string name) => Path.Combine(_systemDir, name);

    private static char SystemDrive => char.ToUpperInvariant(Environment.SystemDirectory[0]);

    // ------------------------------------------------------------ lectura

    public SystemProbe Probe(char letter)
    {
        letter = char.ToUpperInvariant(letter);
        bool hib = RegInt(PowerKey, "HibernateEnabled") == 1;
        long hibBytes = hib ? FileLength(letter + @":\hiberfil.sys") : 0;
        bool paging = PagingEntries().Any(e => EntryDrive(e) == letter);
        long pageBytes = paging ? FileLength(letter + @":\pagefile.sys") : 0;
        return new SystemProbe(hib, hibBytes, paging, pageBytes, ShadowCount(letter));
    }

    private static long FileLength(string path)
    {
        try { var f = new FileInfo(path); return f.Exists ? f.Length : 0; } catch (IOException) { return 0; } catch (UnauthorizedAccessException) { return 0; }
    }

    private static int? RegInt(string key, string name)
    {
        using var k = Registry.LocalMachine.OpenSubKey(key);
        return k?.GetValue(name) is int v ? v : null;
    }

    /// <summary>PagingFiles es REG_MULTI_SZ, pero Windows lo deja como REG_SZ (un solo texto) cuando se vuelve a la administración automática: se leen los dos.</summary>
    internal static string[] ParsePaging(object? value) =>
        (value switch { string[] a => a, string t => new[] { t }, _ => Array.Empty<string>() }).Where(e => !string.IsNullOrWhiteSpace(e)).ToArray();

    private static string[] PagingEntries()
    {
        using var k = Registry.LocalMachine.OpenSubKey(MemKey);
        return ParsePaging(k?.GetValue("PagingFiles"));
    }

    /// <summary>Letra de unidad de una entrada de PagingFiles ("C:\pagefile.sys 0 0"; "?:" = la unidad del sistema).</summary>
    internal static char? EntryDrive(string entry)
    {
        var p = entry.Trim();
        if (p.Length < 2 || p[1] != ':') return null;
        return p[0] == '?' ? SystemDrive : char.ToUpperInvariant(p[0]);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, StringBuilder volumeName, int bufferLength);

    private static int ShadowCount(char letter)
    {
        var sb = new StringBuilder(64);
        if (!GetVolumeNameForVolumeMountPointW(letter + @":\", sb, sb.Capacity)) return 0;
        var vol = sb.ToString();
        try
        {
            using var s = new ManagementObjectSearcher(@"root\cimv2", "SELECT VolumeName FROM Win32_ShadowCopy");
            int n = 0;
            foreach (ManagementBaseObject o in s.Get())
                using (o) if (string.Equals(o["VolumeName"] as string, vol, StringComparison.OrdinalIgnoreCase)) n++;
            return n;
        }
        catch (ManagementException) { return 0; }
    }

    private static bool? AutoManaged()
    {
        using var s = new ManagementObjectSearcher(@"root\cimv2", "SELECT AutomaticManagedPagefile FROM Win32_ComputerSystem");
        foreach (ManagementBaseObject o in s.Get()) using (o) return o["AutomaticManagedPagefile"] as bool?;
        return null;
    }

    /// <summary>
    /// Sin habilitar los privilegios en el alcance WMI, Put() devuelve "Generic failure" (validado en VM: Set-CimInstance sí andaba,
    /// ManagementObject.Put() no). Al poner la administración automática en true Windows reescribe PagingFiles como "?:\pagefile.sys".
    /// </summary>
    private static void SetAutoManaged(bool value)
    {
        var scope = new ManagementScope(@"\\.\root\cimv2", new ConnectionOptions { EnablePrivileges = true });
        scope.Connect();
        using var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM Win32_ComputerSystem"));
        foreach (ManagementObject o in s.Get())
            using (o) { o["AutomaticManagedPagefile"] = value; o.Put(); return; }
    }

    // ------------------------------------------------------------ guardar cómo estaba

    public Dictionary<string, string> Capture(SystemTweak kind) => kind switch
    {
        SystemTweak.Hibernation => new()
        {
            ["enabled"] = (RegInt(PowerKey, "HibernateEnabled") ?? 0).ToString(),
            ["type"] = RegInt(PowerKey, "HiberFileType")?.ToString() ?? "",
        },
        SystemTweak.PagingFile => new()
        {
            ["auto"] = AutoManaged() is { } a ? a.ToString() : "",
            ["entries"] = string.Join("\n", PagingEntries()),
        },
        _ => new() { ["irreversible"] = "1" },
    };

    // ------------------------------------------------------------ cambiar

    public void Apply(SystemTweak kind, char letter, char? pagingTarget)
    {
        switch (kind)
        {
            case SystemTweak.Hibernation:
                Run(Exe("powercfg.exe"), "/h off");
                break;
            case SystemTweak.ShadowCopies:
                Run(Exe("vssadmin.exe"), $"delete shadows /for={char.ToUpperInvariant(letter)}: /all /quiet", checkExit: false);
                if (ShadowCount(letter) > 0) throw new IOException("vssadmin terminó pero quedan instantáneas de " + char.ToUpperInvariant(letter) + ":.");
                break;
            case SystemTweak.PagingFile:
                SetPaging(char.ToUpperInvariant(letter), pagingTarget);
                break;
        }
    }

    /// <summary><paramref name="checkExit"/> false: vssadmin devuelve error cuando no hay nada que borrar; el resultado se comprueba contando por WMI.</summary>
    private void Run(string exe, string args, bool checkExit = true)
    {
        var r = _runner.Run(exe, args);
        if (checkExit && r.ExitCode != 0) throw new IOException($"{Path.GetFileName(exe)} {args} devolvió {r.ExitCode}: {r.Output.Trim()}");
    }

    private static void SetPaging(char letter, char? target)
    {
        if (target is { } t)
        {
            DriveInfo d;
            try { d = new DriveInfo(t.ToString()); } catch (ArgumentException) { throw new IOException($"Unidad inválida: {t}"); }
            if (d.DriveType != DriveType.Fixed || !d.IsReady || !string.Equals(d.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
                throw new IOException($"La unidad {t}: tiene que ser fija y NTFS.");
        }
        var keep = PagingEntries().Where(e => EntryDrive(e) != letter).ToList();
        if (target is { } tt) keep.Add($@"{tt}:\pagefile.sys 0 0");
        SetAutoManaged(false);
        WritePaging(keep);
    }

    private static void WritePaging(IReadOnlyCollection<string> entries)
    {
        using var k = Registry.LocalMachine.OpenSubKey(MemKey, true) ?? throw new IOException("No pude abrir la clave de memoria virtual.");
        k.SetValue("PagingFiles", entries.ToArray(), RegistryValueKind.MultiString);
    }

    // ------------------------------------------------------------ devolver

    public void Restore(SystemTweak kind, IReadOnlyDictionary<string, string> saved)
    {
        switch (kind)
        {
            case SystemTweak.Hibernation:
                if (saved.GetValueOrDefault("enabled") == "1")
                {
                    Run(Exe("powercfg.exe"), "/h on");
                    // Si antes era "reducida" (solo para inicio rápido), se vuelve a ese tipo.
                    if (saved.GetValueOrDefault("type") == "1") Run(Exe("powercfg.exe"), "/h /type reduced");
                }
                break;
            case SystemTweak.PagingFile:
                var entries = (saved.GetValueOrDefault("entries") ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
                WritePaging(entries);
                if (bool.TryParse(saved.GetValueOrDefault("auto"), out var auto)) SetAutoManaged(auto);
                break;
        }
    }
}
