// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using NebulaDirector.Core.Clone;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Native;

namespace NebulaDirector.Core.Zfs;

/// <summary>Lanza el instalador y espera SOLO a ese proceso (no a sus hijos: zfs_tray.exe queda vivo). Devuelve el código de salida.</summary>
public interface IInstallerLauncher
{
    int Run(string exe, string args, TimeSpan timeout);
}

public sealed class ProcessInstallerLauncher : IInstallerLauncher
{
    public int Run(string exe, string args, TimeSpan timeout)
    {
        if (!Path.IsPathRooted(exe)) throw new ArgumentException("El instalador tiene que tener ruta absoluta.", nameof(exe));
        using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true })
                      ?? throw new IOException($"No pude lanzar {exe}.");
        // WaitForExit sobre el Process (no sobre el grupo de procesos): termina cuando sale el instalador, aunque sus hijos sigan.
        // Si se pasa el tiempo no se mata: cortar un instalador a la mitad deja el driver a medio instalar.
        if (!p.WaitForExit(timeout)) throw new TimeoutException($"El instalador no terminó en {timeout.TotalMinutes:0} minutos.");
        return p.ExitCode;
    }
}

/// <summary>Instala OpenZFS for Windows desde la versión fijada en <see cref="ZfsRelease"/>, con SHA-256 y firma comprobados.</summary>
public sealed class ZfsInstaller : IZfsInstaller
{
    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(30);

    private readonly HttpClient _http;
    private readonly IAuthenticodeVerifier _verifier;
    private readonly IZfsRegistry _registry;
    private readonly IProcessRunner _runner;
    private readonly IInstallerLauncher _launcher;
    private readonly DiskText _t;
    private readonly Func<string> _tempDir;
    private readonly ZfsRelease _release;
    private readonly Action<string>? _releaseDir;
    private readonly Func<bool> _zfsOk;

    public ZfsInstaller(HttpClient http, IAuthenticodeVerifier verifier, IZfsRegistry registry, IProcessRunner runner,
                        IInstallerLauncher launcher, DiskText t, Func<string> tempDir, ZfsRelease release,
                        Action<string>? releaseDir = null, Func<bool>? zfsSupported = null)
    {
        _http = http; _verifier = verifier; _registry = registry; _runner = runner; _launcher = launcher; _t = t;
        _tempDir = tempDir; _release = release; _releaseDir = releaseDir;
        _zfsOk = zfsSupported ?? WindowsEdition.ZfsAvailable;
    }

    /// <summary>Instalador real: ZfsRelease.Pinned, carpeta privada y aleatoria de SecureDir (ProgramData\NebulaDirector\tmp\guid, solo Administradores y SYSTEM), que se borra si todo salió bien.</summary>
    public static ZfsInstaller CreateDefault(DiskText t)
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("NebulaDirector");
        return new ZfsInstaller(http, new WinVerifyTrustVerifier(), new WindowsZfsRegistry(), ProcessRunner.Default,
                                new ProcessInstallerLauncher(), t, NewRunDir, ZfsRelease.Pinned, SecureDir.TryDeleteRunDir);
    }

    // La carpeta de la corrida no se cierra acá: el instalador la usa hasta el final (y el log tiene que sobrevivir si falla).
    private static string NewRunDir()
    {
        var d = SecureDir.CreateRunDir("tmp");
        var path = d.Path;
        d.Detach();
        return path;
    }

    public ZfsInstallInfo Info() => _registry.Read();

    public ZfsInstallState GetState()
    {
        var i = _registry.Read();
        if (!i.Installed) return ZfsInstallState.NotInstalled;
        // Instalado pero sin el servicio del driver: falta reiniciar (o la instalación quedó a medias).
        return i.DriverService ? ZfsInstallState.Installed : ZfsInstallState.NeedsReboot;
    }

    private Exception Err(string key, params object?[] args) => new InvalidOperationException(_t(key, args));

    private void Phase(IProgressSink p, string key, long done = 0, long total = 0) =>
        p.Report(new ProgressInfo(_t(key), null, done, total, 0, 0, 0));

    public async Task InstallAsync(IProgressSink progress, CancellationToken ct)
    {
        if (!_zfsOk()) throw Err("zfs.err.version");
        var before = _registry.Read();
        if (before.Installed && before.DriverService && before.Version == _release.Version)
        {
            progress.Log(Contracts.LogLevel.Info, _t("zfs.inst.yaesta", _release.Version));
            return;
        }

        Phase(progress, "zfs.inst.api");
        await CheckApiDigestAsync(ct).ConfigureAwait(false);

        var dir = _tempDir();
        var installer = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(_release.AssetName)}-{Guid.NewGuid():N}.exe");
        var log = Path.Combine(dir, $"zfs-install-{Guid.NewGuid():N}.log");
        bool ok = false;
        FileStream? hold = null;
        try
        {
            Phase(progress, "zfs.inst.descarga");
            await DownloadAsync(installer, progress, ct).ConfigureAwait(false);

            // Se reabre sin Write ni Delete para los demás y ESE handle se mantiene hasta que el instalador termine:
            // el SHA, la firma y la ejecución son del mismo archivo, que nadie puede cambiar ni reemplazar entre medio.
            hold = new FileStream(installer, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
            var hash = HashOf(hold);
            if (!string.Equals(hash, _release.Sha256, StringComparison.OrdinalIgnoreCase)) throw Err("zfs.err.inst.hash", hash);

            Phase(progress, "zfs.inst.firma");
            var sig = _verifier.Verify(installer, hold.SafeFileHandle);
            if (!sig.Trusted) throw Err("zfs.err.inst.firma", sig.Status);
            if (!ZfsSignerPolicy.IsPinned(sig, _release)) throw Err("zfs.err.inst.firmante", sig.SubjectCommonName ?? "-", sig.Thumbprint ?? "-");
            ct.ThrowIfCancellationRequested();

            ExportPoolsIfAny(before, progress);

            Phase(progress, "zfs.inst.instalando");
            int code = await Task.Run(() => _launcher.Run(installer, $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=\"{log}\"", InstallTimeout), CancellationToken.None)
                                 .ConfigureAwait(false);
            if (code == 7) throw Err("zfs.err.inst.preflight", log);
            if (code != 0) throw Err("zfs.err.inst.codigo", code, log);

            var after = _registry.Read();
            if (!after.Installed || string.IsNullOrEmpty(after.InstallLocation)) throw Err("zfs.err.inst.noregistro", log);
            if (!after.DriverService) progress.Log(Contracts.LogLevel.Warning, _t("zfs.inst.reinicio"));
            progress.Log(Contracts.LogLevel.Info, _t("zfs.inst.listo", after.Version ?? _release.Version));
            ok = true;
        }
        finally
        {
            hold?.Dispose();
            try { File.Delete(installer); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            if (ok)
            {
                try { File.Delete(log); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                _releaseDir?.Invoke(dir);
            }
        }
    }

    /// <summary>zpool export -a si hay pools importados (el instalador sale con 7 si encuentra uno).</summary>
    private void ExportPoolsIfAny(ZfsInstallInfo before, IProgressSink progress)
    {
        if (!before.Installed || string.IsNullOrEmpty(before.InstallLocation)) return;
        var zpool = Path.Combine(before.InstallLocation, "zpool.exe");
        var list = _runner.Run(zpool, "list -H -o name", null, 120_000);
        if (list.ExitCode != 0 || string.IsNullOrWhiteSpace(list.StdOut)) return;
        progress.Log(Contracts.LogLevel.Info, _t("zfs.inst.exportando"));
        var r = _runner.Run(zpool, "export -a", null, 600_000);
        if (r.ExitCode != 0) throw Err("zfs.err.inst.export", r.Output.Trim());
    }

    private async Task CheckApiDigestAsync(CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, _release.ApiUrl);
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) throw Err("zfs.err.inst.api", (int)resp.StatusCode);
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        string? digest = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                foreach (var a in assets.EnumerateArray())
                    if (a.TryGetProperty("name", out var n) && n.GetString() == _release.AssetName)
                    { digest = a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null; break; }
        }
        catch (JsonException) { throw Err("zfs.err.inst.api.json"); }
        if (digest is null) throw Err("zfs.err.inst.api.sindigest");
        if (!string.Equals(digest, "sha256:" + _release.Sha256, StringComparison.OrdinalIgnoreCase)) throw Err("zfs.err.inst.api.digest", digest);
    }

    private static string HashOf(FileStream f)
    {
        f.Position = 0;
        return Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
    }

    /// <summary>Descarga al archivo (FileMode.CreateNew en la carpeta privada) y lo cierra.</summary>
    private async Task DownloadAsync(string path, IProgressSink progress, CancellationToken ct)
    {
        using var resp = await _http.GetAsync(_release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) throw Err("zfs.err.inst.descarga", (int)resp.StatusCode);
        if (resp.RequestMessage?.RequestUri is { Scheme: not "https" }) throw Err("zfs.err.inst.https");
        long total = resp.Content.Headers.ContentLength ?? _release.Size;
        if (total != _release.Size) throw Err("zfs.err.inst.tamano", total, _release.Size);
        long done = 0;
        await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var dst = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.Asynchronous))
        {
            var buf = new byte[1 << 16];
            int n;
            while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                done += n;
                if (done > _release.Size) throw Err("zfs.err.inst.tamano", done, _release.Size);
                progress.Report(new ProgressInfo(_t("zfs.inst.descarga"), _release.AssetName, done, total, 0, 0, 0));
            }
            await dst.FlushAsync(ct).ConfigureAwait(false);
        }
    }
}
