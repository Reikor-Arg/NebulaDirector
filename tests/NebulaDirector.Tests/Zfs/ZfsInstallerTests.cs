// SPDX-License-Identifier: GPL-3.0-or-later
using System.Net;
using System.Security.Cryptography;
using System.Text;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Native;
using NebulaDirector.Core.Zfs;

namespace NebulaDirector.Tests.Zfs;

public class ZfsInstallerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "zfs-inst-" + Guid.NewGuid().ToString("N"));
    private static readonly byte[] Bytes = Encoding.ASCII.GetBytes("instalador falso de prueba");
    private static readonly string Sha = Convert.ToHexString(SHA256.HashData(Bytes)).ToLowerInvariant();

    private static readonly ZfsRelease Rel = ZfsRelease.Pinned with
    {
        DownloadUrl = "https://ejemplo.test/OpenZFSOnWindows-2.4.4p1.exe",
        ApiUrl = "https://api.ejemplo.test/release",
        Sha256 = Sha,
        Size = Bytes.Length,
    };

    public ZfsInstallerTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private sealed class Handler : HttpMessageHandler
    {
        public List<string> Urls { get; } = new();
        public string ApiDigest { get; set; } = "sha256:" + Sha;
        public int ApiStatus { get; set; } = 200;
        public byte[] Body { get; set; } = Bytes;
        public bool OmitDigest { get; set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Urls.Add(request.RequestUri!.ToString());
            HttpResponseMessage r;
            if (request.RequestUri.Host.StartsWith("api."))
            {
                var dig = OmitDigest ? "" : $"\"digest\":\"{ApiDigest}\",";
                var json = $"{{\"tag_name\":\"zfswin-2.4.4p1\",\"assets\":[{{\"name\":\"otro.exe\",\"digest\":\"sha256:00\"}},{{\"name\":\"OpenZFSOnWindows-2.4.4p1.exe\",{dig}\"size\":{Bytes.Length}}}]}}";
                r = new HttpResponseMessage((HttpStatusCode)ApiStatus) { Content = new StringContent(json) };
            }
            else r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Body) };
            r.RequestMessage = request;
            return Task.FromResult(r);
        }
    }

    private sealed class FakeVerifier : IAuthenticodeVerifier
    {
        public SignatureInfo Result { get; set; } = new(true, 0, "20564273046A323E710BFDC5C9CC22E7392F8049", "West Coast Enterprises Limited",
            "West Coast Enterprises Limited", "NZ", "SSL.com EV Code Signing Intermediate CA ECC R2");
        public int Calls { get; private set; }
        public bool HandleOpenedWithoutDelete { get; private set; }
        public SignatureInfo Verify(string path, Microsoft.Win32.SafeHandles.SafeFileHandle file)
        {
            Calls++; Assert.True(File.Exists(path)); Assert.False(file.IsInvalid);
            // mientras el handle está abierto nadie puede escribir ni borrar el archivo
            Assert.Throws<IOException>(() => File.Delete(path));
            Assert.Throws<IOException>(() => File.OpenWrite(path).Dispose());
            HandleOpenedWithoutDelete = true;
            return Result;
        }
    }

    private sealed class FakeLauncher : IInstallerLauncher
    {
        public int Code { get; set; }
        public List<(string Exe, string Args, bool Existed)> Calls { get; } = new();
        public Action? OnRun { get; set; }
        public bool LockedDuringRun { get; private set; }
        public int Run(string exe, string args, TimeSpan timeout)
        {
            Calls.Add((exe, args, File.Exists(exe)));
            try { File.Delete(exe); } catch (IOException) { LockedDuringRun = true; } // el handle sigue abierto mientras corre el instalador
            OnRun?.Invoke(); return Code;
        }
    }

    private sealed record Ctx(ZfsInstaller Inst, Handler Http, FakeVerifier Ver, FakeZfsRegistry Reg, FakeLauncher Launch, ScriptedRunner Runner);

    private Ctx Make(ZfsInstallInfo? before = null)
    {
        var http = new Handler(); var ver = new FakeVerifier(); var reg = new FakeZfsRegistry
        { Info = before ?? new ZfsInstallInfo(false, null, null, false) };
        var launch = new FakeLauncher(); var runner = new ScriptedRunner();
        launch.OnRun = () => reg.Info = new ZfsInstallInfo(true, "2.4.4p1", @"C:\Program Files\OpenZFS On Windows\", true);
        var inst = new ZfsInstaller(new HttpClient(http), ver, reg, runner, launch, DiskTexts.Keys, () => _dir, Rel);
        return new Ctx(inst, http, ver, reg, launch, runner);
    }

    private sealed class NullSink : IProgressSink
    {
        public List<string> Logs { get; } = new();
        public void Report(ProgressInfo p) { }
        public void Log(NebulaDirector.Core.Contracts.LogLevel level, string message) => Logs.Add(message);
    }

    private static string Msg(Task t) => Assert.ThrowsAsync<InvalidOperationException>(() => t).GetAwaiter().GetResult().Message;

    [Fact]
    public async Task InstalaConLosParametrosYBorraElInstalador()
    {
        var c = Make(); var sink = new NullSink();
        await c.Inst.InstallAsync(sink, default);
        var call = Assert.Single(c.Launch.Calls);
        Assert.True(call.Existed);
        Assert.StartsWith(_dir, call.Exe);
        Assert.StartsWith("/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=\"", call.Args);
        Assert.Equal(new[] { Rel.ApiUrl, Rel.DownloadUrl }, c.Http.Urls);
        Assert.Equal(1, c.Ver.Calls);
        Assert.True(c.Ver.HandleOpenedWithoutDelete);
        Assert.True(c.Launch.LockedDuringRun);
        Assert.Empty(Directory.GetFiles(_dir)); // instalador y log borrados
        Assert.Equal(ZfsInstallState.Installed, c.Inst.GetState());
        Assert.Contains(sink.Logs, l => l.StartsWith("zfs.inst.listo"));
    }

    [Fact]
    public async Task SiYaEstaLaMismaVersionNoHaceNada()
    {
        var c = Make(new ZfsInstallInfo(true, "2.4.4p1", @"C:\x\", true));
        await c.Inst.InstallAsync(new NullSink(), default);
        Assert.Empty(c.Http.Urls);
        Assert.Empty(c.Launch.Calls);
    }

    [Fact]
    public void DigestDeLaApiDistintoNoDescargaNada()
    {
        var c = Make(); c.Http.ApiDigest = "sha256:" + new string('a', 64);
        Assert.StartsWith("zfs.err.inst.api.digest", Msg(c.Inst.InstallAsync(new NullSink(), default)));
        Assert.Equal(new[] { Rel.ApiUrl }, c.Http.Urls);
        Assert.Empty(c.Launch.Calls);
    }

    [Fact]
    public void SinDigestEnLaApiSeRechaza()
    {
        var c = Make(); c.Http.OmitDigest = true;
        Assert.StartsWith("zfs.err.inst.api.sindigest", Msg(c.Inst.InstallAsync(new NullSink(), default)));
    }

    [Fact]
    public void ApiConErrorHttp()
    {
        var c = Make(); c.Http.ApiStatus = 403;
        Assert.StartsWith("zfs.err.inst.api|403", Msg(c.Inst.InstallAsync(new NullSink(), default)));
    }

    [Fact]
    public void ArchivoConOtroHashNoSeEjecutaYSeBorra()
    {
        var c = Make(); c.Http.Body = Encoding.ASCII.GetBytes("instalador falso de prueba!"); // mismo largo +1: cae por tamaño
        Assert.StartsWith("zfs.err.inst.tamano", Msg(c.Inst.InstallAsync(new NullSink(), default)));
        c.Http.Body = Encoding.ASCII.GetBytes("INSTALADOR FALSO DE PRUEBA");               // mismo largo, otro contenido
        Assert.StartsWith("zfs.err.inst.hash", Msg(c.Inst.InstallAsync(new NullSink(), default)));
        Assert.Empty(c.Launch.Calls);
        Assert.Equal(0, c.Ver.Calls);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void FirmaNoConfiableNoSeEjecuta()
    {
        var c = Make(); c.Ver.Result = new SignatureInfo(false, unchecked((int)0x800B0109), null, null, null, null, null);
        Assert.StartsWith("zfs.err.inst.firma", Msg(c.Inst.InstallAsync(new NullSink(), default)));
        Assert.Empty(c.Launch.Calls);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void FirmanteDistintoNoSeEjecuta()
    {
        var c = Make(); c.Ver.Result = new SignatureInfo(true, 0, "AAAA", "Otra Empresa", "Otra Empresa", "US", "SSL.com EV Code Signing Intermediate CA ECC R2");
        Assert.StartsWith("zfs.err.inst.firmante|Otra Empresa|AAAA", Msg(c.Inst.InstallAsync(new NullSink(), default)));
        Assert.Empty(c.Launch.Calls);
    }

    [Fact]
    public void Codigo7EsPreflightYOtroCodigoEsError()
    {
        var c = Make(); c.Launch.Code = 7; c.Launch.OnRun = null;
        Assert.StartsWith("zfs.err.inst.preflight", Msg(c.Inst.InstallAsync(new NullSink(), default)));
        Assert.DoesNotContain(Directory.GetFiles(_dir), f => f.EndsWith(".exe"));
        c.Launch.Code = 5;
        Assert.StartsWith("zfs.err.inst.codigo|5", Msg(c.Inst.InstallAsync(new NullSink(), default)));
    }

    [Fact]
    public void CodigoCeroPeroSinRegistroEsError()
    {
        var c = Make(); c.Launch.OnRun = null;
        Assert.StartsWith("zfs.err.inst.noregistro", Msg(c.Inst.InstallAsync(new NullSink(), default)));
    }

    [Fact]
    public async Task ExportaLosPoolsAntesDeInstalarSiHay()
    {
        var c = Make(new ZfsInstallInfo(true, "2.3.0", @"C:\Program Files\OpenZFS On Windows\", true));
        c.Runner.Handler = a => a.StartsWith("list") ? new ProcessResult(0, "tank\n", "") : new ProcessResult(0, "", "");
        c.Launch.OnRun = () => Assert.Contains("export -a", c.Runner.Args);
        await c.Inst.InstallAsync(new NullSink(), default);
        Assert.Equal(new[] { "list -H -o name", "export -a" }, c.Runner.Args);
        Assert.All(c.Runner.Calls, x => Assert.Equal(@"C:\Program Files\OpenZFS On Windows\zpool.exe", x.Exe));
        Assert.Single(c.Launch.Calls);
    }

    [Fact]
    public async Task SinPoolsNoExporta()
    {
        var c = Make(new ZfsInstallInfo(true, "2.3.0", @"C:\Program Files\OpenZFS On Windows\", true));
        await c.Inst.InstallAsync(new NullSink(), default);
        Assert.Equal(new[] { "list -H -o name" }, c.Runner.Args);
    }

    [Fact]
    public void ErrorAlExportarNoInstala()
    {
        var c = Make(new ZfsInstallInfo(true, "2.3.0", @"C:\Program Files\OpenZFS On Windows\", true));
        c.Runner.Handler = a => a.StartsWith("list") ? new ProcessResult(0, "tank\n", "") : new ProcessResult(1, "", "pool is busy");
        Assert.StartsWith("zfs.err.inst.export|pool is busy", Msg(c.Inst.InstallAsync(new NullSink(), default)));
        Assert.Empty(c.Launch.Calls);
    }

    [Fact]
    public void Estados()
    {
        var c = Make();
        Assert.Equal(ZfsInstallState.NotInstalled, c.Inst.GetState());
        c.Reg.Info = new ZfsInstallInfo(true, "2.4.4p1", @"C:\x\", false);
        Assert.Equal(ZfsInstallState.NeedsReboot, c.Inst.GetState());
        c.Reg.Info = new ZfsInstallInfo(true, "2.4.4p1", @"C:\x\", true);
        Assert.Equal(ZfsInstallState.Installed, c.Inst.GetState());
    }

    [Fact]
    public void ElReleaseFijadoTieneLosValoresMedidos()
    {
        var r = ZfsRelease.Pinned;
        Assert.Equal("zfswin-2.4.4p1", r.Tag);
        Assert.Equal("2.4.4p1", r.Version);
        Assert.Equal("239d656ef1d2adc1c6d848b943011294acbbd55943183df34043bc1a00cc5178", r.Sha256);
        Assert.Equal(64, r.Sha256.Length);
        Assert.StartsWith("https://github.com/openzfsonwindows/openzfs/releases/download/zfswin-2.4.4p1/", r.DownloadUrl);
        Assert.Equal("20564273046A323E710BFDC5C9CC22E7392F8049", r.SignerThumbprint);
    }

    [Fact]
    public void PoliticaDeFirmante()
    {
        var r = ZfsRelease.Pinned;
        SignatureInfo S(bool t, string? thumb, string? cn, string? iss, string? o = "West Coast Enterprises Limited", string? c = "NZ") => new(t, 0, thumb, cn, o, c, iss);
        const string Ca = "SSL.com EV Code Signing Intermediate CA ECC R2";
        Assert.True(ZfsSignerPolicy.IsPinned(S(true, "20564273046a323e710bfdc5c9cc22e7392f8049", "x", "y"), r));                 // huella exacta
        Assert.True(ZfsSignerPolicy.IsPinned(S(true, "BBBB", "West Coast Enterprises Limited", Ca), r));                         // certificado renovado, mismo sujeto y CA
        Assert.False(ZfsSignerPolicy.IsPinned(S(false, r.SignerThumbprint, "West Coast Enterprises Limited", Ca), r));           // no confiable
        Assert.False(ZfsSignerPolicy.IsPinned(S(true, "BBBB", "West Coast Enterprises Limited", "Otra CA"), r));                 // otra CA
        Assert.False(ZfsSignerPolicy.IsPinned(S(true, "BBBB", "West Coast Enterprises Limited", Ca, "Otra", "NZ"), r));          // otra organización
        Assert.False(ZfsSignerPolicy.IsPinned(S(true, "BBBB", "West Coast Enterprises Limited", Ca, c: "US"), r));               // otro país
        Assert.False(ZfsSignerPolicy.IsPinned(S(true, "BBBB", "west coast enterprises limited", Ca), r));                        // el sujeto es exacto
    }
}
