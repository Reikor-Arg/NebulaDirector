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

    /// <summary>Pone el disco offline u online. Idempotente: mira el estado real (WMI) y solo llama a diskpart si hace falta.</summary>
    public static void SetOffline(int disk, bool offline) =>
        SetOffline(disk, offline, IsOffline, lines => Diskpart(lines), Thread.Sleep);

    /// <summary>Online y sin solo-lectura, sin mirar el estado (los comandos con noerr toleran "ya está online").</summary>
    private static void ForceOnline(int disk) =>
        Diskpart($"select disk {disk}", "online disk noerr", "attributes disk clear readonly noerr");

    /// <summary>Estado real del disco: true = offline, false = online, null = no se pudo saber.</summary>
    internal static bool? IsOffline(int disk)
    {
        try
        {
            var scope = new ManagementScope(StorageScope);
            scope.Connect();
            return WithDisk(scope, disk, d => Flag(d, "IsOffline"));
        }
        catch { return null; }
    }

    internal static void SetOffline(int disk, bool offline, Func<int, bool?> isOffline, Action<string[]> diskpart, Action<int> sleep)
    {
        // Si ya está en el estado pedido no se toca nada (diskpart falla con "already offline").
        if (isOffline(disk) == offline) return;
        try
        {
            if (offline) diskpart(new[] { $"select disk {disk}", "offline disk" });
            else diskpart(new[] { $"select disk {disk}", "online disk noerr", "attributes disk clear readonly noerr" });
        }
        catch (IOException)
        {
            // Carrera: otro proceso (o Windows) lo cambió entre la consulta y diskpart. Si quedó como se pidió, está bien.
            sleep(1000);
            if (isOffline(disk) == offline) return;
            throw;
        }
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
        if (rv != 0) throw new IOException($"MSFT_Disk.{method} devolvió {rv}{DescribeStorageError(rv)} (disco {disk["Number"]}).");
    }

    /// <summary>Nombre del código de retorno de MSFT_Disk, si se conoce (estándar de CIM y de la API de Storage).</summary>
    internal static string DescribeStorageError(uint code) => code switch
    {
        1 => " (no soportado)",
        2 => " (error no especificado)",
        3 => " (tiempo agotado)",
        4 => " (falló)",
        5 => " (parámetro inválido)",
        6 => " (en uso)",
        41000 => " (el disco no está inicializado)",
        _ => "",
    };

    /// <summary>Estilo de partición que informa MSFT_Disk: 0 = RAW/desconocido, 1 = MBR, 2 = GPT.</summary>
    private static int StyleOf(ManagementObject d) => d["PartitionStyle"] is { } v ? Convert.ToInt32(v) : 0;

    private static bool Flag(ManagementObject d, string prop) => d[prop] is bool b && b;

    private static T WithDisk<T>(ManagementScope scope, int disk, Func<ManagementObject, T> f)
    {
        using var d = GetDisk(scope, disk) ?? throw new IOException($"WMI no ve el disco {disk}.");
        return f(d);
    }

    /// <summary>Reintenta una operación de Windows que es asincrónica (enumeración de discos y particiones).</summary>
    private static void Retry(int attempts, int waitMs, Action action)
    {
        for (int i = 1; ; i++)
        {
            try { action(); return; }
            catch (IOException) when (i < attempts) { Thread.Sleep(waitMs); }
        }
    }

    /// <summary>
    /// Limpia el disco y lo inicializa con el estilo final (así Windows escribe su código de arranque MBR).
    /// Un disco RAW (recién creado) no se limpia: MSFT_Disk.Clear devuelve 41000 si no está inicializado.
    /// </summary>
    public static void ClearAndInitialize(int disk, bool gpt)
    {
        var scope = new ManagementScope(StorageScope);
        scope.Connect();
        int wanted = gpt ? 2 : 1;

        // Online y de lectura/escritura antes de tocarlo.
        if (WithDisk(scope, disk, d => Flag(d, "IsOffline") || Flag(d, "IsReadOnly")))
        {
            ForceOnline(disk);
            var until = DateTime.UtcNow.AddSeconds(15);
            while (WithDisk(scope, disk, d => Flag(d, "IsOffline") || Flag(d, "IsReadOnly")))
            {
                if (DateTime.UtcNow > until) throw new IOException($"El disco {disk} no quedó online y de lectura/escritura.");
                Thread.Sleep(500);
            }
        }

        if (WithDisk(scope, disk, StyleOf) != 0)
            Retry(3, 1000, () => WithDisk(scope, disk, d =>
            {
                Invoke(d, "Clear", ("RemoveData", true), ("RemoveOEM", true), ("ZeroOutEntireDisk", false));
                return 0;
            }));

        // Tras Clear (o en un disco RAW) puede tardar en aparecer como RAW.
        var rawUntil = DateTime.UtcNow.AddSeconds(15);
        while (WithDisk(scope, disk, StyleOf) != 0)
        {
            if (DateTime.UtcNow > rawUntil) throw new IOException($"El disco {disk} no quedó sin inicializar tras limpiarlo.");
            Thread.Sleep(500);
        }

        Retry(3, 1000, () => WithDisk(scope, disk, d =>
        {
            Invoke(d, "Initialize", ("PartitionStyle", (ushort)wanted));
            return 0;
        }));

        var okUntil = DateTime.UtcNow.AddSeconds(15);
        while (true)
        {
            int style = WithDisk(scope, disk, StyleOf);
            if (style == wanted) break;
            if (DateTime.UtcNow > okUntil)
                throw new IOException($"El disco {disk} quedó con estilo {style} tras inicializarlo (esperaba {wanted}: 1 = MBR, 2 = GPT).");
            Thread.Sleep(500);
        }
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

    /// <summary>Fuerza a Windows a releer el almacenamiento (equivale a Update-HostStorageCache). No lanza.</summary>
    public static void RefreshStorage()
    {
        try
        {
            using var cls = new ManagementClass(new ManagementScope(StorageScope), new ManagementPath("MSFT_StorageSetting"), null);
            cls.InvokeMethod("UpdateHostStorageCache", null, null);
        }
        catch { }
    }

    /// <summary>Refresco más fuerte: Update-HostStorageCache y además un rescan de diskpart. No lanza.</summary>
    public static void RescanDisks()
    {
        RefreshStorage();
        try { Diskpart("rescan"); } catch { }
    }

    /// <summary>Espera (por offset) a que Windows muestre la partición; reintenta el rescan cada ~20 s.</summary>
    public static (int Number, string? Letter) WaitPartition(int disk, long offset, int seconds = 300, Action<string>? log = null)
    {
        var start = DateTime.UtcNow;
        var until = start.AddSeconds(seconds);
        int tick = 0;
        while (true)
        {
            var r = FindPartition(disk, offset);
            if (r != null) return r.Value;
            if (DateTime.UtcNow > until)
                throw new IOException($"Windows no muestra la partición en el offset {offset} del disco {disk} tras {seconds} s.");
            Thread.Sleep(1000);
            tick++;
            if (tick % 20 == 0)
            {
                log?.Invoke($"Espero la partición en el offset {offset} del disco {disk} ({(int)(DateTime.UtcNow - start).TotalSeconds} s); reintento el rescan.");
                RescanDisks();
            }
            else if (tick % 5 == 0) RefreshStorage();
        }
    }

    public static string FreeLetter()
    {
        var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        for (char c = 'Z'; c >= 'D'; c--) if (!used.Contains(c)) return c.ToString();
        throw new IOException("No quedan letras de unidad libres.");
    }

    // Windows tarda en enumerar las particiones nuevas: diskpart puede no verlas todavía, se reintenta.
    public static void AssignLetter(int disk, int partition, string letter) =>
        Retry(4, 2000, () => Diskpart($"select disk {disk}", $"select partition {partition}", $"assign letter={letter}"));

    public static void RemoveLetter(int disk, int partition, string letter) =>
        Diskpart($"select disk {disk}", $"select partition {partition}", $"remove letter={letter} noerr");

    public static void Format(int disk, int partition, string fs, string label)
    {
        label = label.Replace("\"", "");
        Retry(4, 2000, () => Diskpart($"select disk {disk}", $"select partition {partition}", $"format fs={fs} quick label=\"{label}\""));
    }

    public static void ExtendFileSystem(string letter) =>
        Retry(4, 2000, () => Diskpart($"select volume {letter}", "extend filesystem"));
}
