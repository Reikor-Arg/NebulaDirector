// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Native;

namespace NebulaDirector.Core.Clone;

/// <summary>Operaciones de disco que se hacen con WMI (MSFT_Disk / MSFT_Partition) y diskpart.</summary>
internal static class DiskTools
{
    private const string StorageScope = @"\\.\root\Microsoft\Windows\Storage";

    /// <summary>Ruta absoluta de un programa de Windows (carpeta System32), para no depender del PATH ni del directorio actual.</summary>
    internal static string SystemExe(string name) => Path.Combine(Environment.SystemDirectory, name);

    /// <summary>Quién lanza los programas externos (se reemplaza en los tests).</summary>
    internal static IProcessRunner Runner { get; set; } = ProcessRunner.Default;

    /// <summary>Lanza un programa de System32 (nombre simple como "bcdboot.exe") con ruta absoluta.</summary>
    public static int Run(string exe, string args, out string output, int timeoutMs = 600_000)
    {
        if (!Path.IsPathRooted(exe)) exe = SystemExe(exe);
        var r = Runner.Run(exe, args, null, timeoutMs);
        output = r.Output;
        return r.ExitCode;
    }


    /// <summary>
    /// Corre un guion de diskpart. El guion vive en una carpeta aleatoria de %ProgramData%\NebulaDirector	mp (SecureDir: dueño Administradores,
    /// solo Administradores y SYSTEM) y el archivo queda abierto con FileShare.Read hasta que diskpart termina: nadie puede reescribirlo.
    /// Lanza si diskpart devuelve error.
    /// </summary>
    public static string Diskpart(params string[] lines)
    {
        using var dir = SecureDir.CreateRunDir("tmp");
        var file = Path.Combine(dir.Path, "diskpart.txt");
        File.WriteAllLines(file, lines, Encoding.ASCII); // se cierra: diskpart lo lee con otro handle y no puede haber uno de escritura abierto
        using var hold = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read); // sin Write ni Delete para los demás
        return DiskpartConReintento(() => { var c = Run("diskpart.exe", $"/s \"{file}\"", out var o); return (c, o); });
    }

    /// <summary>
    /// El servicio VDS puede caerse (vds.exe, vdsbas.dll, 0xc0000005) al enumerar un volumen fantasma, p. ej. tras exportar/importar un pool ZFS:
    /// diskpart da "The remote procedure call failed". Se reinicia el servicio y se reintenta (hasta 2 veces). Lanza si sigue fallando.
    /// </summary>
    internal static string DiskpartConReintento(Func<(int Code, string Output)> correr)
    {
        var (code, output) = correr();
        for (var intento = 0; code != 0 && intento < 2 && EsFalloVds(code, output); intento++)
        {
            ReiniciarVds();
            (code, output) = correr();
        }
        if (code != 0) throw new IOException($"diskpart devolvió {code}: {output.Trim()}");
        return output;
    }

    /// <summary>diskpart no pudo hablar con VDS: -2147023174 (RPC_S_CALL_FAILED) o sus mensajes.</summary>
    internal static bool EsFalloVds(int code, string output) =>
        code == -2147023174
        || output.Contains("remote procedure call failed", StringComparison.OrdinalIgnoreCase)
        || output.Contains("error starting the disk management services", StringComparison.OrdinalIgnoreCase);

    /// <summary>Reinicia el servicio vds (se reemplaza en los tests). Si cayó, Windows lo vuelve a levantar solo recién a los 1 o 2 minutos.</summary>
    internal static Action ReiniciarVds { get; set; } = () =>
    {
        Run("sc.exe", "stop vds", out _, 30_000);
        Thread.Sleep(2_000);
        Run("sc.exe", "start vds", out _, 30_000);   // si ya estaba corriendo, sc devuelve 1056: no importa
        Thread.Sleep(3_000);
    };

    /// <summary>Pone el disco offline u online. Idempotente: mira el estado real (WMI) y solo llama a diskpart si hace falta.</summary>
    public static void SetOffline(DiskInfo expected, bool offline)
    {
        AssertDisk(expected);
        SetOffline(expected.Number, offline, IsOffline, lines => Diskpart(lines), Thread.Sleep);
    }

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

    /// <summary>Identidad (modelo, serie, UniqueId, tamaño) del disco tal como lo ve WMI ahora.</summary>
    internal static DiskInfo ReadIdentity(ManagementObject d) =>
        new(Convert.ToInt32(d["Number"]),
            ((d["Model"] as string) ?? (d["FriendlyName"] as string) ?? "").Trim(),
            (d["SerialNumber"] as string)?.Trim(),
            Convert.ToInt64(d["Size"]), 0, 0, PartitionStyleKind.Raw, false, false, Array.Empty<PartitionInfo>(),
            (d["UniqueId"] as string)?.Trim());

    private static void CheckIdentity(ManagementObject d, DiskInfo expected)
    {
        var now = ReadIdentity(d);
        if (!CloneSafety.Same(now, expected))
            throw new CloneAbortException($"El disco {expected.Number} ya no es el del plan (esperaba {CloneSafety.Describe(expected)}; " +
                                          $"encontré {CloneSafety.Describe(now)}). No toqué nada.");
    }

    /// <summary>Comprueba por WMI, justo antes de una operación destructiva, que el número sigue siendo el disco del plan.</summary>
    public static void AssertDisk(DiskInfo expected)
    {
        var scope = new ManagementScope(StorageScope);
        scope.Connect();
        WithDisk(scope, expected, _ => 0);
    }

    /// <summary>Además de la identidad del disco, que la partición número N siga empezando en el offset del plan.</summary>
    internal static void AssertPartition(DiskInfo expected, int partition, long offset)
    {
        AssertDisk(expected);
        var scope = new ManagementScope(StorageScope);
        scope.Connect();
        using var s = new ManagementObjectSearcher(scope,
            new ObjectQuery($"SELECT Offset FROM MSFT_Partition WHERE DiskNumber={expected.Number} AND PartitionNumber={partition}"));
        foreach (ManagementObject p in s.Get())
        {
            long off = Convert.ToInt64(p["Offset"]);
            if (off != offset)
                throw new CloneAbortException($"La partición {partition} del disco {expected.Number} empieza en {off}, no en {offset} como en el plan. No toqué nada.");
            return;
        }
        throw new CloneAbortException($"La partición {partition} del disco {expected.Number} no existe. No toqué nada.");
    }

    /// <summary>Tramos de disco de un volumen (IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS). root: X:\ o \\?\Volume{guid}\.</summary>
    internal static unsafe List<VolumeExtent> GetVolumeExtents(string root)
    {
        using var h = CloneNative.Open(CloneSafety.ToDevicePath(root), write: false, noBuffering: false, writeThrough: false);
        var buf = new byte[4096];
        fixed (byte* p = buf)
        {
            if (!CloneNative.DeviceIoControl(h, 0x00560000, null, 0, p, (uint)buf.Length, out var ret, IntPtr.Zero))
                throw new IOException($"No pude leer los tramos de disco de {root}: error {Marshal.GetLastWin32Error()}.");
            return CloneSafety.ParseExtents(buf, (int)ret);
        }
    }

    private static ManagementObject? GetDisk(ManagementScope scope, int disk)
    {
        using var s = new ManagementObjectSearcher(scope, new ObjectQuery($"SELECT * FROM MSFT_Disk WHERE Number={disk}"));
        foreach (ManagementObject d in s.Get()) return d;
        return null;
    }

    internal static void Invoke(ManagementObject disk, string method, params (string name, object value)[] args)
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
        4096 => " (Windows lo dejó como trabajo asincrónico)",
        4097 => " (tamaño no soportado: fuera del rango que admite Windows para este volumen)",
        43001 => " (Windows no soporta ese sistema de archivos en este equipo)",
        _ => "",
    };

    /// <summary>Estilo de partición que informa MSFT_Disk: 0 = RAW/desconocido, 1 = MBR, 2 = GPT.</summary>
    private static int StyleOf(ManagementObject d) => d["PartitionStyle"] is { } v ? Convert.ToInt32(v) : 0;

    private static bool Flag(ManagementObject d, string prop) => d[prop] is bool b && b;

    internal static T WithDisk<T>(ManagementScope scope, int disk, Func<ManagementObject, T> f)
    {
        using var d = GetDisk(scope, disk) ?? throw new IOException($"WMI no ve el disco {disk}.");
        return f(d);
    }

    /// <summary>Igual, pero verifica la identidad sobre el mismo objeto MSFT_Disk sobre el que después se opera.</summary>
    internal static T WithDisk<T>(ManagementScope scope, DiskInfo expected, Func<ManagementObject, T> f)
    {
        using var d = GetDisk(scope, expected.Number) ?? throw new IOException($"WMI no ve el disco {expected.Number}.");
        CheckIdentity(d, expected);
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
    public static void ClearAndInitialize(DiskInfo dst, bool gpt)
    {
        int disk = dst.Number;
        var scope = new ManagementScope(StorageScope);
        scope.Connect();
        int wanted = gpt ? 2 : 1;

        // Online y de lectura/escritura antes de tocarlo.
        if (WithDisk(scope, disk, d => Flag(d, "IsOffline") || Flag(d, "IsReadOnly")))
        {
            AssertDisk(dst);
            ForceOnline(disk);
            var until = DateTime.UtcNow.AddSeconds(15);
            while (WithDisk(scope, disk, d => Flag(d, "IsOffline") || Flag(d, "IsReadOnly")))
            {
                if (DateTime.UtcNow > until) throw new IOException($"El disco {disk} no quedó online y de lectura/escritura.");
                Thread.Sleep(500);
            }
        }

        if (WithDisk(scope, disk, StyleOf) != 0)
            Retry(3, 1000, () => WithDisk(scope, dst, d =>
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

        Retry(3, 1000, () => WithDisk(scope, dst, d =>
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
    // Antes de cada llamada se vuelve a comprobar el disco (identidad) y la partición (offset) por WMI.
    public static void AssignLetter(DiskInfo dst, int partition, long offset, string letter)
    {
        CloneSafety.CheckLetter(letter);
        Retry(4, 2000, () =>
        {
            AssertPartition(dst, partition, offset);
            Diskpart($"select disk {dst.Number}", $"select partition {partition}", $"assign letter={letter}");
        });
    }

    public static void RemoveLetter(DiskInfo dst, int partition, long offset, string letter)
    {
        CloneSafety.CheckLetter(letter);
        AssertPartition(dst, partition, offset);
        Diskpart($"select disk {dst.Number}", $"select partition {partition}", $"remove letter={letter} noerr");
    }

    /// <summary>Formatea la partición. La etiqueta (viene del Origen) se sanea a [A-Za-z0-9 _-], máximo 32.</summary>
    public static void Format(DiskInfo dst, int partition, long offset, string fs, string label)
    {
        fs = CloneSafety.CheckFs(fs);
        label = CloneSafety.SanitizeLabel(label);
        Retry(4, 2000, () =>
        {
            AssertPartition(dst, partition, offset);
            Diskpart($"select disk {dst.Number}", $"select partition {partition}", $"format fs={fs} quick label=\"{label}\"");
        });
    }

    /// <summary>Extiende el sistema de archivos del volumen con esa letra, después de comprobar que está en el Destino.</summary>
    public static void ExtendFileSystem(DiskInfo dst, string letter)
    {
        CloneSafety.CheckLetter(letter);
        Retry(4, 2000, () =>
        {
            AssertDisk(dst);
            var ext = GetVolumeExtents(letter + @":\");
            if (ext.Count == 0 || ext.Any(e => e.DiskNumber != dst.Number))
                throw new CloneAbortException($"El volumen {letter}: no está en el disco Destino {dst.Number}. No lo extiendo.");
            Diskpart($"select volume {letter}", "extend filesystem");
        });
    }
}
