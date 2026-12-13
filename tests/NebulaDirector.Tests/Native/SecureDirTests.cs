// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using NebulaDirector.Core.Native;

namespace NebulaDirector.Tests.Native;

/// <summary>Sin admin: la política usa al usuario actual como dueño y único con acceso, en una carpeta temporal propia.</summary>
public class SecureDirTests : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "securedir-" + Guid.NewGuid().ToString("N"));
    private readonly SecurityIdentifier _me = WindowsIdentity.GetCurrent().User!;
    private readonly SecurityIdentifier _other = new(WellKnownSidType.WorldSid, null);
    private SecureDirPolicy Mine => new(_me, new[] { _me });

    public SecureDirTests() => Directory.CreateDirectory(_base);
    public void Dispose()
    {
        // quita las junctions antes de borrar recursivo
        foreach (var d in Directory.GetDirectories(_base, "*", SearchOption.AllDirectories))
            if (new DirectoryInfo(d).LinkTarget != null) try { Directory.Delete(d); } catch { }
        try { Directory.Delete(_base, true); } catch { }
    }

    private static DirectorySecurity Sec(string p) => new DirectoryInfo(p).GetAccessControl();

    [Fact]
    public void CreaCadenaConDuenoYDaclProtegidaSinHerencia()
    {
        using var lvl = SecureDir.EnsureChain(_base, new[] { "NebulaDirector", "tmp" }, Mine).Handle;
        foreach (var p in new[] { Path.Combine(_base, "NebulaDirector"), Path.Combine(_base, "NebulaDirector", "tmp") })
        {
            var s = Sec(p);
            Assert.Equal(_me, s.GetOwner(typeof(SecurityIdentifier)));
            Assert.True(s.AreAccessRulesProtected);
            var rules = s.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
            var r = Assert.Single(rules);
            Assert.Equal(_me, r.IdentityReference);
            Assert.Equal(AccessControlType.Allow, r.AccessControlType);
            Assert.Equal(FileSystemRights.FullControl, r.FileSystemRights);
            Assert.False(r.IsInherited);
        }
    }

    [Fact]
    public void LaPoliticaDeProduccionPideAdministradoresYSystem()
    {
        var p = SecureDirPolicy.Admins;
        Assert.Equal(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), p.Owner);
        Assert.Equal(2, p.Allowed.Length);
        Assert.Contains(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), p.Allowed);
        // el descriptor que se crea cumple su propia verificación
        Assert.Null(SecureDir.CheckSd(SecureDir.BuildSd(p), p));
    }

    [Fact]
    public void ReusaUnaCarpetaYaSeguraSinTocarla()
    {
        SecureDir.EnsureChain(_base, new[] { "NebulaDirector" }, Mine).Handle.Dispose();
        var marca = Path.Combine(_base, "NebulaDirector", "x.txt");
        File.WriteAllText(marca, "a");
        SecureDir.EnsureChain(_base, new[] { "NebulaDirector" }, Mine).Handle.Dispose();
        Assert.True(File.Exists(marca));
        Assert.Empty(Directory.GetDirectories(_base, "*.insecure-*"));
    }

    [Fact]
    public void CarpetaConAclInsegura_SeApartaYSeCreaOtra()
    {
        // carpeta propia pero con Everyone:F (como el tmp del atacante): no es de fiar
        var dir = Path.Combine(_base, "NebulaDirector");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "plantado.txt"), "x");
        var s = Sec(dir);
        s.AddAccessRule(new FileSystemAccessRule(_other, FileSystemRights.FullControl, AccessControlType.Allow));
        new DirectoryInfo(dir).SetAccessControl(s);

        SecureDir.EnsureChain(_base, new[] { "NebulaDirector" }, Mine).Handle.Dispose();

        Assert.Single(Directory.GetDirectories(_base, "NebulaDirector.insecure-*"));
        Assert.False(File.Exists(Path.Combine(dir, "plantado.txt")));
        var rules = Sec(dir).GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
        Assert.Single(rules);
        Assert.NotEqual(_other, rules[0].IdentityReference);
    }

    [Fact]
    public void DuenoDistintoDelEsperadoSeDetecta()
    {
        var dir = Path.Combine(_base, "d");
        Directory.CreateDirectory(dir);
        var s = Sec(dir);
        s.SetAccessRuleProtection(true, true);
        new DirectoryInfo(dir).SetAccessControl(s);
        var bytes = Sec(dir).GetSecurityDescriptorBinaryForm();
        var pedidaOtra = new SecureDirPolicy(_other, new[] { _me });
        Assert.StartsWith("dueño", SecureDir.CheckSd(bytes, pedidaOtra));
    }

    [Fact]
    public void ReglasHeredadasSeRechazan()
    {
        var dir = Path.Combine(_base, "d");
        Directory.CreateDirectory(dir); // hereda de %TEMP%
        var bytes = Sec(dir).GetSecurityDescriptorBinaryForm();
        Assert.NotNull(SecureDir.CheckSd(bytes, Mine));
    }

    [Fact]
    public void UnaJunctionSeRechazaSeApartaYNoSeSigue()
    {
        var destino = Path.Combine(_base, "destino-ajeno");
        Directory.CreateDirectory(destino);
        var antes = Sec(destino).GetSecurityDescriptorBinaryForm();
        var link = Path.Combine(_base, "NebulaDirector");
        MakeJunction(link, destino);

        SecureDir.EnsureChain(_base, new[] { "NebulaDirector" }, Mine).Handle.Dispose();

        Assert.Null(new DirectoryInfo(link).LinkTarget); // ahora es una carpeta real
        Assert.Equal(antes, Sec(destino).GetSecurityDescriptorBinaryForm()); // el destino no se tocó
        var aside = Assert.Single(Directory.GetDirectories(_base, "NebulaDirector.insecure-*"));
        Assert.NotNull(new DirectoryInfo(aside).LinkTarget); // el enlace quedó a un costado, intacto
    }

    [Fact]
    public void UnNivelIntermedioQueEsJunctionTambienSeRechaza()
    {
        var destino = Path.Combine(_base, "destino");
        Directory.CreateDirectory(Path.Combine(destino, "tmp"));
        SecureDir.EnsureChain(_base, new[] { "NebulaDirector" }, Mine).Handle.Dispose();
        MakeJunction(Path.Combine(_base, "NebulaDirector", "tmp"), Path.Combine(destino, "tmp"));

        using var h = SecureDir.EnsureChain(_base, new[] { "NebulaDirector", "tmp" }, Mine).Handle;

        Assert.Null(new DirectoryInfo(Path.Combine(_base, "NebulaDirector", "tmp")).LinkTarget);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(destino, "tmp")));
    }

    [Fact]
    public void CarpetaDeCorridaEsAleatoriaPrivadaYSeBorra()
    {
        string a, b;
        using (var r1 = SecureDir.CreateRun(_base, new[] { "NebulaDirector", "tmp" }, Mine))
        using (var r2 = SecureDir.CreateRun(_base, new[] { "NebulaDirector", "tmp" }, Mine))
        {
            a = r1.Path; b = r2.Path;
            Assert.NotEqual(a, b);
            Assert.Equal(Path.Combine(_base, "NebulaDirector", "tmp"), Path.GetDirectoryName(a));
            Assert.Equal(32, Path.GetFileName(a).Length);
            Assert.True(Sec(a).AreAccessRulesProtected);
            File.WriteAllText(Path.Combine(a, "f.txt"), "x");
            Assert.Throws<IOException>(() => Directory.Move(a, a + "-x")); // el handle abierto impide renombrarla
        }
        Assert.False(Directory.Exists(a));
        Assert.False(Directory.Exists(b));
    }

    [Fact]
    public void NombresDeSubcarpetaInvalidos()
    {
        foreach (var n in new[] { "", "..", "a\\b", "a/b", "c:" })
            Assert.Throws<ArgumentException>(() => SecureDir.Get(n));
    }

    private static void MakeJunction(string link, string target)
    {
        var psi = new ProcessStartInfo(Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using var p = Process.Start(psi)!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }
}
