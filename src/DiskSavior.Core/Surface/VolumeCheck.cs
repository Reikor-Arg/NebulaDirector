using System.Globalization;
using System.Text.RegularExpressions;
using DiskSavior.Core.Contracts;
using DiskSavior.Core.Native;

namespace DiskSavior.Core.Surface;

public enum ChkdskOutcome { Clean, Repaired, ErrorsFound, ScheduledOnRestart, CouldNotRun }

/// <summary>Lo que se entiende de la salida de chkdsk (en español o en inglés) y de su código de salida.</summary>
/// <param name="NoRecordsNote">chkdsk /spotfix salió con 3 pero procesó 0 registros de corrupción: el volumen está sano, se toma como Clean y se avisa.</param>
public sealed record ChkdskSummary(ChkdskOutcome Outcome, long BadSectorKb, bool NoRecordsNote = false);

public static partial class ChkdskOutput
{
    // Frases de chkdsk en es/en. Si Windows está en otro idioma, decide el código de salida.
    [GeneratedRegex(@"next time the system restarts|pr[oó]ximo reinicio|siguiente reinicio|se comprobar[aá] .*reinici|se programar[aá]|will be checked", RegexOptions.IgnoreCase)]
    private static partial Regex Scheduled();

    [GeneratedRegex(@"cannot run because|cannot lock current drive|no se puede ejecutar|no puede ejecutarse|no se puede bloquear", RegexOptions.IgnoreCase)]
    private static partial Regex CannotRun();

    [GeneratedRegex(@"has made corrections|ha corregido|made corrections|correcciones en el sistema", RegexOptions.IgnoreCase)]
    private static partial Regex Corrected();

    [GeneratedRegex(@"found problems|encontr[oó] problemas|se encontraron problemas|found errors|errors found|se encontraron errores", RegexOptions.IgnoreCase)]
    private static partial Regex Problems();

    [GeneratedRegex(@"no problems|no ha encontrado problemas|no se encontraron problemas|found no problems", RegexOptions.IgnoreCase)]
    private static partial Regex NoProblems();

    // Validado en la VM (Windows 11 Pro): /spotfix en un volumen sano sale con 3 y dice "0 corruption records processed".
    [GeneratedRegex(@"\b0\s+corruption records processed|\b0\s+registros de (da[ñn]os|corrupci[oó]n)( procesados)?|se procesaron\s+0\s+registros", RegexOptions.IgnoreCase)]
    private static partial Regex ZeroRecords();

    [GeneratedRegex(@"(?<n>\d[\d.,]*)\s*KB\s+(in|en)\s+(bad sectors|sectores defectuosos)", RegexOptions.IgnoreCase)]
    private static partial Regex BadSectors();

    public static ChkdskSummary Parse(string output, int exitCode)
    {
        long kb = 0;
        var m = BadSectors().Match(output);
        if (m.Success)
        {
            var digits = new string(m.Groups["n"].Value.Where(char.IsDigit).ToArray());
            long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out kb);
        }
        ChkdskOutcome o; bool note = false;
        if (Scheduled().IsMatch(output)) o = ChkdskOutcome.ScheduledOnRestart;
        else if (CannotRun().IsMatch(output) && exitCode != 0 && exitCode != 1) o = ChkdskOutcome.CouldNotRun;
        else
        {
            note = exitCode == 3 && ZeroRecords().IsMatch(output) && kb == 0 && !Problems().IsMatch(output);
            o = note ? ChkdskOutcome.Clean : exitCode switch
            {
                0 => ChkdskOutcome.Clean,
                1 => ChkdskOutcome.Repaired,
                2 => ChkdskOutcome.ErrorsFound,
                _ => ChkdskOutcome.CouldNotRun,
            };
            if (o == ChkdskOutcome.Clean && Problems().IsMatch(output) && !NoProblems().IsMatch(output)) o = ChkdskOutcome.ErrorsFound;
            if (o == ChkdskOutcome.Clean && Corrected().IsMatch(output)) o = ChkdskOutcome.Repaired;
        }
        return new ChkdskSummary(o, kb, note);
    }
}

/// <summary>chkdsk.exe con ruta absoluta: /scan (en línea, solo lee), /spotfix (corrige puntos) o /f /r (corrige y busca sectores malos).</summary>
public sealed class VolumeCheck : IVolumeCheck
{
    private static readonly Regex VolumeName = new(@"^\\\\\?\\Volume\{[0-9a-fA-F-]{36}\}\\?$", RegexOptions.Compiled);
    private const int MaxMs = 24 * 60 * 60 * 1000;

    private readonly IProcessRunner _runner;
    private readonly string _chkdsk;
    private readonly string _systemDrive;

    public VolumeCheck() : this(ProcessRunner.Default, null, null) { }

    public VolumeCheck(IProcessRunner runner, string? chkdskPath, string? systemDrive)
    {
        _runner = runner;
        _chkdsk = chkdskPath ?? Path.Combine(Environment.SystemDirectory, "chkdsk.exe");
        _systemDrive = (systemDrive ?? Environment.GetEnvironmentVariable("SystemDrive") ?? "C:").TrimEnd('\\').ToUpperInvariant();
    }

    /// <summary>El objetivo de chkdsk: la letra ("D:") o, si no tiene, el nombre de volumen sin la barra final.</summary>
    internal static string Target(PartitionRef part)
    {
        var p = part.Disk.Partitions.FirstOrDefault(x => x.Offset == part.Offset && x.Number == part.Number)
                ?? throw new InvalidOperationException($"La partición {part.Number} no está en el disco {part.Disk.Number}.");
        if (!string.IsNullOrEmpty(p.DriveLetter))
        {
            var l = p.DriveLetter.TrimEnd(':', '\\');
            if (l.Length == 1 && char.IsAsciiLetter(l[0])) return char.ToUpperInvariant(l[0]) + ":";
        }
        if (p.VolumePath is { } v && VolumeName.IsMatch(v)) return v.TrimEnd('\\');
        throw new InvalidOperationException($"La partición {part.Number} del disco {part.Disk.Number} no tiene letra ni volumen: no se puede chequear.");
    }

    /// <summary>¿/f /r sobre esta partición queda para el próximo reinicio? (es el volumen del sistema)</summary>
    public bool WaitsForRestart(PartitionRef part, VolumeCheckMode mode) =>
        mode == VolumeCheckMode.Fix && string.Equals(Target(part), _systemDrive, StringComparison.OrdinalIgnoreCase);

    internal static string Arguments(string target, VolumeCheckMode mode) => mode switch
    {
        VolumeCheckMode.Scan => $"{target} /scan",
        VolumeCheckMode.SpotFix => $"{target} /spotfix",
        VolumeCheckMode.Fix => $"{target} /f /r",
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    public Task<VolumeCheckResult> RunAsync(PartitionRef partition, VolumeCheckMode mode, IProgressSink progress, CancellationToken ct)
    {
        string target = Target(partition);
        string args = Arguments(target, mode);
        ct.ThrowIfCancellationRequested();
        return Task.Run(() =>
        {
            if (WaitsForRestart(partition, mode))
                progress.Log(Contracts.LogLevel.Warning, $"{target} es el volumen del sistema: /f /r no puede correr ahora, queda programado para el próximo reinicio.");
            progress.Log(Contracts.LogLevel.Info, $"chkdsk {args}");
            progress.Report(new ProgressInfo("Chequeo", target, 0, 1, 0, 1, 0));
            // Sin stdin redirigido chkdsk puede quedar esperando una respuesta; /f contesta "sí" a "¿desmontar / programar?".
            string yes = CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == "es" ? "S" : "Y";
            string? stdin = mode == VolumeCheckMode.Fix ? $"{yes}\r\n{yes}\r\n" : "";
            var r = _runner.Run(_chkdsk, args, stdin, MaxMs);
            progress.Report(new ProgressInfo("Chequeo", target, 1, 1, 1, 1, 0));
            return new VolumeCheckResult(r.ExitCode, r.Output);
        }, CancellationToken.None);
    }
}
