using System.Diagnostics;

namespace DiskSavior.Core.Native;

public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr)
{
    /// <summary>stdout y stderr juntos, como los devolvía DiskTools.Run.</summary>
    public string Output => StdOut + StdErr;
}

/// <summary>Seam para lanzar programas externos (diskpart, zpool, chkdsk...) y poder simularlos en los tests.</summary>
public interface IProcessRunner
{
    /// <summary>Lanza <paramref name="exe"/> (ruta absoluta obligatoria) y espera. Lanza TimeoutException si pasa de <paramref name="timeoutMs"/>.</summary>
    ProcessResult Run(string exe, string args, string? stdin = null, int timeoutMs = 600_000);
}

public sealed class ProcessRunner : IProcessRunner
{
    public static readonly ProcessRunner Default = new();

    public ProcessResult Run(string exe, string args, string? stdin = null, int timeoutMs = 600_000)
    {
        if (string.IsNullOrWhiteSpace(exe) || !Path.IsPathRooted(exe))
            throw new ArgumentException($"El programa tiene que tener ruta absoluta (no se busca en el PATH): '{exe}'.", nameof(exe));
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = stdin is not null,
        };
        using var p = Process.Start(psi) ?? throw new IOException($"No pude lanzar {exe}.");
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        if (stdin is not null)
        {
            try { p.StandardInput.Write(stdin); p.StandardInput.Close(); }
            catch (IOException) { /* el programa cerró la entrada antes de leerla todo */ }
        }
        if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } throw new TimeoutException($"{exe} no terminó a tiempo."); }
        return new ProcessResult(p.ExitCode, o.Result, e.Result);
    }
}
