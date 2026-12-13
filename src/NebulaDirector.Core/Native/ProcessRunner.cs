// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace NebulaDirector.Core.Native;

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

    /// <summary>Igual que <see cref="Run(string,string,string?,int)"/> pero mata el proceso (y sus hijos) y lanza OperationCanceledException si se cancela <paramref name="ct"/>.
    /// Por defecto no puede interrumpirlo: solo mira el token antes de lanzarlo.</summary>
    ProcessResult Run(string exe, string args, string? stdin, int timeoutMs, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Run(exe, args, stdin, timeoutMs);
    }

    /// <summary>Igual pero la entrada son bytes que se escriben tal cual al pipe (sin pasar por un string; la bóveda manda ahí la clave hex de ZFS). El runner nunca registra la entrada.
    /// Por defecto (fakes de los tests) la convierte a ASCII y llama a <see cref="Run(string,string,string?,int)"/>.</summary>
    ProcessResult RunBytes(string exe, string args, ReadOnlySpan<byte> stdin, int timeoutMs = 600_000) =>
        Run(exe, args, System.Text.Encoding.ASCII.GetString(stdin), timeoutMs);
}

public sealed class ProcessRunner : IProcessRunner
{
    public static readonly ProcessRunner Default = new();

    [DllImport("kernel32.dll")] private static extern uint GetOEMCP();

    /// <summary>Los programas de Windows (chkdsk, diskpart, format...) escriben en la página de códigos OEM de la consola; los demás (zpool) se dejan con la codificación por defecto.</summary>
    internal static Encoding? OutputEncodingFor(string exe)
    {
        try
        {
            var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (string.IsNullOrEmpty(win) || !exe.StartsWith(win, StringComparison.OrdinalIgnoreCase)) return null;
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding((int)GetOEMCP());
        }
        catch (Exception) { return null; }
    }

    public ProcessResult Run(string exe, string args, string? stdin = null, int timeoutMs = 600_000) =>
        Run(exe, args, stdin, timeoutMs, CancellationToken.None);

    public ProcessResult RunBytes(string exe, string args, ReadOnlySpan<byte> stdin, int timeoutMs = 600_000)
    {
        if (string.IsNullOrWhiteSpace(exe) || !Path.IsPathRooted(exe))
            throw new ArgumentException($"El programa tiene que tener ruta absoluta (no se busca en el PATH): '{exe}'.", nameof(exe));
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
        };
        if (OutputEncodingFor(exe) is { } enc) { psi.StandardOutputEncoding = enc; psi.StandardErrorEncoding = enc; }
        using var p = Process.Start(psi) ?? throw new IOException($"No pude lanzar {exe}.");
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        try { p.StandardInput.BaseStream.Write(stdin); p.StandardInput.BaseStream.Flush(); p.StandardInput.Close(); }
        catch (IOException) { /* el programa cerró la entrada antes de leerla todo */ }
        if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } throw new TimeoutException($"{exe} no terminó a tiempo."); }
        return new ProcessResult(p.ExitCode, o.Result, e.Result);
    }

    public ProcessResult Run(string exe, string args, string? stdin, int timeoutMs, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(exe) || !Path.IsPathRooted(exe))
            throw new ArgumentException($"El programa tiene que tener ruta absoluta (no se busca en el PATH): '{exe}'.", nameof(exe));
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = stdin is not null,
        };
        if (OutputEncodingFor(exe) is { } enc) { psi.StandardOutputEncoding = enc; psi.StandardErrorEncoding = enc; }
        using var p = Process.Start(psi) ?? throw new IOException($"No pude lanzar {exe}.");
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        if (stdin is not null)
        {
            try { p.StandardInput.Write(stdin); p.StandardInput.Close(); }
            catch (IOException) { /* el programa cerró la entrada antes de leerla todo */ }
        }
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
        if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } throw new TimeoutException($"{exe} no terminó a tiempo."); }
        ct.ThrowIfCancellationRequested();
        return new ProcessResult(p.ExitCode, o.Result, e.Result);
    }
}
