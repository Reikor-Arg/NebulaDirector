using System.Diagnostics;
using System.Management;
using System.Text;

namespace TrueCopyClone.Core.Clone;

/// <summary>Operaciones de disco que se hacen con WMI (MSFT_Disk / MSFT_Partition) y diskpart.</summary>
internal static class DiskTools
{
    private const string StorageScope = @"\\.\root\Microsoft\Windows\Storage";

    public static int Run(string exe, string args, out string output, int timeoutMs = 600_000)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using var p = Process.Start(psi) ?? throw new IOException($"No pude lanzar {exe}.");
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } throw new TimeoutException($"{exe} no terminó a tiempo."); }
        output = o.Result + e.Result;
        return p.ExitCode;
    }


    /// <summary>Corre un guion de diskpart. Lanza si diskpart devuelve error.</summary>
    public static string Diskpart(params string[] lines)
    {
        var file = Path.Combine(Path.GetTempPath(), "tcc-diskpart-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllLines(file, lines, Encoding.ASCII);
        try
        {
            int code = Run("diskpart.exe", $"/s \"{file}\"", out var output);
            if (code != 0) throw new IOException($"diskpart devolvió {code}: {output.Trim()}");
            return output;
        }
        finally { try { File.Delete(file); } catch { } }
    }

    public static void SetOffline(int disk, bool offline)
    {
        if (offline) Diskpart($"select disk {disk}", "offline disk");
        else Diskpart($"select disk {disk}", "online disk noerr", "attributes disk clear readonly noerr");
    }

    private static ManagementObject? GetDisk(ManagementScope scope, int disk)
    {
        using var s = new ManagementObjectSearcher(scope, new ObjectQuery($"SELECT * FROM MSFT_Disk WHERE Number={disk}"));
        foreach (ManagementObject d in s.Get()) return d;
        return null;
    }

    private static void Invoke(ManagementObject disk, string method, params (string name, object value)[] args)
    {
        var p = disk.GetMethodParameters(method);
        foreach (var (n, v) in args) p[n] = v;
        var r = disk.InvokeMethod(method, p, null);
        uint rv = r?["ReturnValue"] is { } x ? Convert.ToUInt32(x) : 0;
        if (rv != 0) throw new IOException($"MSFT_Disk.{method} devolvió {rv} (disco {disk["Number"]}).");
    }

    /// <summary>Limpia el disco y lo inicializa con el estilo final (así Windows escribe su código de arranque MBR).</summary>
    public static void ClearAndInitialize(int disk, bool gpt)
    {
        var scope = new ManagementScope(StorageScope);
        scope.Connect();
        using (var d = GetDisk(scope, disk) ?? throw new IOException($"WMI no ve el disco {disk}."))
            Invoke(d, "Clear", ("RemoveData", true), ("RemoveOEM", true));
        using (var d = GetDisk(scope, disk) ?? throw new IOException($"WMI no ve el disco {disk}."))
            Invoke(d, "Initialize", ("PartitionStyle", (ushort)(gpt ? 2 : 1)));
    }

    /// <summary>Número de partición y letra (si tiene) de la partición del disco que empieza en offset.</summary>
    public static (int Number, string? Letter)? FindPartition(int disk, long offset)
    {
        var scope = new ManagementScope(StorageScope);
        scope.Connect();
        using var s = new ManagementObjectSearcher(scope,
            new ObjectQuery($"SELECT PartitionNumber, DriveLetter FROM MSFT_Partition WHERE DiskNumber={disk} AND Offset={offset}"));
        foreach (ManagementObject p in s.Get())
        {
            int n = Convert.ToInt32(p["PartitionNumber"]);
            string? letter = null;
            var dl = p["DriveLetter"];
            if (dl is ushort u && u != 0) letter = ((char)u).ToString();
            else if (dl is char c && c != 0) letter = c.ToString();
            return (n, letter);
        }
        return null;
    }

    public static (int Number, string? Letter) WaitPartition(int disk, long offset, int seconds = 60)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (true)
        {
            var r = FindPartition(disk, offset);
            if (r != null) return r.Value;
            if (DateTime.UtcNow > until) throw new IOException($"Windows no muestra la partición en el offset {offset} del disco {disk}.");
            Thread.Sleep(1000);
        }
    }

    public static string FreeLetter()
    {
        var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        for (char c = 'Z'; c >= 'D'; c--) if (!used.Contains(c)) return c.ToString();
        throw new IOException("No quedan letras de unidad libres.");
    }

    public static void AssignLetter(int disk, int partition, string letter) =>
        Diskpart($"select disk {disk}", $"select partition {partition}", $"assign letter={letter}");

    public static void RemoveLetter(int disk, int partition, string letter) =>
        Diskpart($"select disk {disk}", $"select partition {partition}", $"remove letter={letter} noerr");

    public static void Format(int disk, int partition, string fs, string label)
    {
        label = label.Replace("\"", "");
        Diskpart($"select disk {disk}", $"select partition {partition}", $"format fs={fs} quick label=\"{label}\"");
    }

    public static void ExtendFileSystem(string letter) =>
        Diskpart($"select volume {letter}", "extend filesystem");
}
