// SPDX-License-Identifier: GPL-3.0-or-later
using System.Management;
using System.Runtime.InteropServices;
using NebulaDirector.Core.Clone;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Native;

namespace NebulaDirector.Core.DiskOps;

/// <summary>IStorageApi real: WMI de Storage (MSFT_Disk / MSFT_Partition / MSFT_Volume), diskpart para letras y format.com para Dev Drive. Necesita admin.</summary>
public sealed class WmiStorageApi : IStorageApi
{
    private const string StorageScope = @"\\.\root\Microsoft\Windows\Storage";
    private static readonly Guid GptBasic = LayoutBuilder.GptBasicData;
    private readonly IProcessRunner _runner;

    public WmiStorageApi(IProcessRunner runner) { _runner = runner; }

    private static ManagementScope Scope()
    {
        var s = new ManagementScope(StorageScope);
        s.Connect();
        return s;
    }

    // ------------------------------------------------------------ identidad

    public void AssertDisk(DiskInfo disk) => DiskTools.AssertDisk(disk);

    public void AssertPartition(PartitionRef p) => WithPartition(p, _ => 0);

    /// <summary>Abre la partición, comprueba disco + offset + GUID sobre ese mismo objeto y recién entonces corre <paramref name="f"/>.</summary>
    private T WithPartition<T>(PartitionRef p, Func<ManagementObject, T> f)
    {
        DiskTools.AssertDisk(p.Disk);
        var scope = Scope();
        using var s = new ManagementObjectSearcher(scope,
            new ObjectQuery($"SELECT * FROM MSFT_Partition WHERE DiskNumber={p.Disk.Number} AND PartitionNumber={p.Number}"));
        foreach (ManagementObject o in s.Get())
        {
            using (o)
            {
                long off = Convert.ToInt64(o["Offset"]);
                if (off != p.Offset)
                    throw new CloneAbortException($"La partición {p.Number} del disco {p.Disk.Number} empieza en {off}, no en {p.Offset} como en el plan. No toqué nada.");
                if (p.GptId is { } g && Guid.TryParse(o["Guid"] as string, out var cur) && cur != g)
                    throw new CloneAbortException($"La partición {p.Number} del disco {p.Disk.Number} ya no tiene el GUID del plan. No toqué nada.");
                return f(o);
            }
        }
        throw new CloneAbortException($"La partición {p.Number} del disco {p.Disk.Number} no existe. No toqué nada.");
    }

    private static void Check(ManagementBaseObject? r, string what)
    {
        uint rv = r?["ReturnValue"] is { } x ? Convert.ToUInt32(x) : 0;
        if (rv != 0) throw new IOException($"{what} devolvió {rv}{DiskTools.DescribeStorageError(rv)}.");
    }

    private static ManagementBaseObject Call(ManagementObject o, string method, params (string name, object value)[] args)
    {
        var ps = o.GetMethodParameters(method);
        foreach (var (n, v) in args) ps[n] = v;
        var r = o.InvokeMethod(method, ps, null);
        Check(r, $"MSFT_{(o.ClassPath.ClassName.Replace("MSFT_", ""))}.{method}");
        return r!;
    }

    // ------------------------------------------------------------ particiones

    public CreatedPartition CreatePartition(DiskInfo disk, long offset, long length, VolumeFileSystem? fs)
    {
        bool gpt = disk.Style == PartitionStyleKind.Gpt;
        ManagementBaseObject? created = null;
        DiskTools.WithDisk(Scope(), disk, d =>
        {
            var args = new List<(string, object)>
            {
                ("Size", (ulong)length), ("Offset", (ulong)offset), ("AssignDriveLetter", false),
            };
            if (gpt) args.Add(("GptType", "{" + GptBasic + "}"));
            else args.Add(("MbrType", (ushort)(fs == VolumeFileSystem.Fat32 ? 0x0C : 0x07)));
            created = Call(d, "CreatePartition", args.ToArray());
            return 0;
        });
        // Windows puede alinear o mover la partición: se devuelve el offset REAL (el que informa la partición creada), no el pedido.
        long real = offset;
        if (created?["CreatedPartition"] is ManagementBaseObject cp && cp["Offset"] is { } o && Convert.ToInt64(o) > 0) real = Convert.ToInt64(o);
        var (n, _) = DiskTools.WaitPartition(disk.Number, real, 120);
        return new CreatedPartition(n, real);
    }

    public void DeletePartition(PartitionRef p) => WithPartition(p, o => { Call(o, "DeleteObject"); return 0; });

    public string? CurrentVolumePath(PartitionRef p) => WithPartition(p, VolumePathOf);

    private static string? VolumePathOf(ManagementObject part) =>
        (part["AccessPaths"] as string[])?.FirstOrDefault(a => a.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase));

    public char? CurrentLetter(PartitionRef p) => WithPartition(p, o => o["DriveLetter"] switch
    {
        ushort u when u != 0 => (char?)char.ToUpperInvariant((char)u),
        char c when c != 0 => char.ToUpperInvariant(c),
        _ => null,
    });

    public IReadOnlySet<char> LettersInUse() =>
        DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();

    public void AssignLetter(PartitionRef p, char letter) =>
        DiskTools.AssignLetter(p.Disk, p.Number, p.Offset, char.ToUpperInvariant(letter).ToString());

    public void RemoveLetter(PartitionRef p, char letter) =>
        DiskTools.RemoveLetter(p.Disk, p.Number, p.Offset, char.ToUpperInvariant(letter).ToString());

    // ------------------------------------------------------------ formato y etiqueta

    private static string FsName(VolumeFileSystem fs) => fs switch
    {
        VolumeFileSystem.Ntfs => "NTFS", VolumeFileSystem.ReFS => "ReFS", VolumeFileSystem.Fat32 => "FAT32", _ => "exFAT",
    };

    private static void CheckLabel(string? label)
    {
        if (label is not null && label.Any(c => char.IsControl(c) || c == '"')) throw new ArgumentException("Etiqueta inválida.");
    }

    /// <summary>Espera a que Windows muestre el volumen de la partición (una partición nueva tarda).</summary>
    private string WaitVolumePath(PartitionRef p, int seconds = 60)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        for (int tick = 0; ; tick++)
        {
            var path = CurrentVolumePath(p);
            if (path != null) return path;
            if (DateTime.UtcNow > until) throw new IOException($"Windows no muestra el volumen de la partición {p.Number} del disco {p.Disk.Number}.");
            Thread.Sleep(1000);
            if (tick % 5 == 4) DiskTools.RefreshStorage();
        }
    }

    public void FormatVolume(PartitionRef p, VolumeFileSystem fs, string? label, bool full, bool integrity)
    {
        CheckLabel(label);
        var path = WaitVolumePath(p);
        AssertPartition(p);
        var scope = Scope();
        using var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM MSFT_Volume"));
        foreach (ManagementObject v in s.Get())
        {
            using (v)
            {
                if (!string.Equals(v["Path"] as string, path, StringComparison.OrdinalIgnoreCase)) continue;
                var args = new List<(string, object)> { ("FileSystem", FsName(fs)), ("Full", full), ("Force", true) };
                if (!string.IsNullOrEmpty(label)) args.Add(("FileSystemLabel", label));
                if (integrity) args.Add(("SetIntegrityStreams", true));
                Call(v, "Format", args.ToArray());
                return;
            }
        }
        throw new IOException($"No encontré el volumen {path} para formatear.");
    }

    public void FormatDevDrive(PartitionRef p, char letter, string? label)
    {
        CheckLabel(label);
        letter = char.ToUpperInvariant(letter);
        if (letter is < 'A' or > 'Z') throw new ArgumentException($"Letra inválida: {letter}");
        AssertPartition(p);
        // format.com formatea por letra: justo antes se comprueba que esa letra sea el volumen de la partición validada (no otra que la ganó de mano).
        var volume = CurrentVolumePath(p) ?? throw new IOException($"La partición {p.Number} del disco {p.Disk.Number} no tiene volumen: no formateo.");
        if (CurrentLetter(p) != letter || !string.Equals(VolumeOfLetter(letter), volume, StringComparison.OrdinalIgnoreCase))
            throw new IOException($"La letra {letter}: ya no apunta a la partición {p.Number} del disco {p.Disk.Number}. No formateé nada.");
        var exe = DiskTools.SystemExe("format.com");
        // format.com no acepta "/V:etiqueta" entre comillas (devuelve 4): sin espacios ni símbolos va así; si no, se pone después.
        bool inline = !string.IsNullOrEmpty(label) && SafeInlineLabel(label);
        var vol = inline ? $" /V:{label}" : "";
        var r = _runner.Run(exe, $"{letter}: /DevDrv /FS:ReFS /Q /Y{vol}", "Y\r\n", 600_000);
        if (r.ExitCode != 0) throw new IOException($"format.com devolvió {r.ExitCode}: {r.Output.Trim()}");
        if (!string.IsNullOrEmpty(label) && !inline && !SetVolumeLabelW(letter + @":\", label))
            throw new IOException($"Formateé el Dev Drive pero SetVolumeLabelW falló: error {Marshal.GetLastWin32Error()}.");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, System.Text.StringBuilder volumeName, int bufferLength);

    /// <summary>El nombre de volumen (\?\Volume{GUID}\) al que apunta hoy la letra, o null.</summary>
    private static string? VolumeOfLetter(char letter)
    {
        var sb = new System.Text.StringBuilder(64);
        return GetVolumeNameForVolumeMountPointW(letter + @":\", sb, sb.Capacity) ? sb.ToString() : null;
    }

    public static bool SafeInlineLabel(string label) => label.Length > 0 && label.All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.');

    public void SetLabel(PartitionRef p, string label)
    {
        CheckLabel(label);
        var path = CurrentVolumePath(p) ?? throw new IOException($"La partición {p.Number} no tiene volumen.");
        if (!SetVolumeLabelW(path, label)) throw new IOException($"SetVolumeLabelW falló: error {Marshal.GetLastWin32Error()}.");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetVolumeLabelW(string rootPathName, string volumeName);

    // ------------------------------------------------------------ tamaño

    public (long Min, long Max) GetSupportedSize(PartitionRef p) => WithPartition(p, o =>
    {
        var r = Call(o, "GetSupportedSize");
        return (Convert.ToInt64(r["SizeMin"]), Convert.ToInt64(r["SizeMax"]));
    });

    public void ResizePartition(PartitionRef p, long newLength) =>
        WithPartition(p, o => { Call(o, "Resize", ("Size", (ulong)newLength)); return 0; });

    // ------------------------------------------------------------ disco

    private static int StyleOf(int disk) =>
        DiskTools.WithDisk(Scope(), disk, d => d["PartitionStyle"] is { } v ? Convert.ToInt32(v) : 0);

    private static void WaitStyle(int disk, int wanted)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (StyleOf(disk) != wanted)
        {
            if (DateTime.UtcNow > until) throw new IOException($"El disco {disk} no quedó con estilo {wanted} (0 = RAW, 1 = MBR, 2 = GPT).");
            Thread.Sleep(500);
        }
    }

    public void Initialize(DiskInfo disk, PartitionStyleKind style)
    {
        int wanted = style == PartitionStyleKind.Gpt ? 2 : 1;
        DiskTools.SetOffline(disk, false);
        DiskTools.WithDisk(Scope(), disk, d => { Call(d, "Initialize", ("PartitionStyle", (ushort)wanted)); return 0; });
        WaitStyle(disk.Number, wanted);
    }

    public void Clean(DiskInfo disk)
    {
        DiskTools.SetOffline(disk, false);
        if (StyleOf(disk.Number) != 0)
            DiskTools.WithDisk(Scope(), disk, d =>
            {
                Call(d, "Clear", ("RemoveData", true), ("RemoveOEM", true), ("ZeroOutEntireDisk", false));
                return 0;
            });
        WaitStyle(disk.Number, 0);
    }

    public void ConvertEmpty(DiskInfo disk, PartitionStyleKind target) =>
        DiskTools.ClearAndInitialize(disk, target == PartitionStyleKind.Gpt);

    public void SetActive(PartitionRef p) => WithPartition(p, o => { Call(o, "SetAttributes", ("IsActive", true)); return 0; });

    public void Refresh() => DiskTools.RefreshStorage();
}
