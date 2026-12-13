// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace NebulaDirector.Core.Native;

/// <summary>Quién tiene que ser el dueño de las carpetas privadas y quién puede entrar (nadie más).</summary>
internal sealed record SecureDirPolicy(SecurityIdentifier Owner, SecurityIdentifier[] Allowed)
{
    /// <summary>Producción: dueño Administradores; acceso total solo para Administradores y SYSTEM.</summary>
    public static SecureDirPolicy Admins { get; } = new(
        new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
        new[]
        {
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
        });
}

/// <summary>Carpeta de una corrida: nombre aleatorio, creada de forma atómica con su descriptor de seguridad. Dispose la borra.</summary>
public sealed class RunDir : IDisposable
{
    private SafeFileHandle? _handle;
    public string Path { get; }
    internal RunDir(string path, SafeFileHandle handle) { Path = path; _handle = handle; }

    /// <summary>Suelta el handle sin borrar la carpeta (quien la use la borra después con <see cref="SecureDir.TryDeleteRunDir"/>).</summary>
    public void Detach() => Interlocked.Exchange(ref _handle, null)?.Dispose();

    public void Dispose()
    {
        var h = Interlocked.Exchange(ref _handle, null);
        if (h == null) return;
        h.Dispose();
        try { Directory.Delete(Path, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>
/// Carpetas privadas en %ProgramData%\NebulaDirector para guiones e instaladores que corren elevados. Cada nivel (NebulaDirector, la subcarpeta, la de la corrida)
/// se crea con dueño Administradores y DACL protegida (solo Administradores y SYSTEM, sin herencia), se abre sin seguir enlaces y se verifica
/// (no es reparse point, la ruta final es la esperada, dueño y DACL exactos). Si ya existía con otro dueño, otra ACL o como enlace,
/// no se confía: se renombra a un costado (".insecure-xxxx") y se crea una nueva; si no se puede renombrar se toma en el lugar y se corrige.
/// Uso: <c>SecureDir.CreateRunDir("tmp")</c> (una carpeta aleatoria por corrida, se borra con Dispose) o <c>SecureDir.Get("tmp")</c> (carpeta fija asegurada).
/// </summary>
public static class SecureDir
{
    /// <summary>%ProgramData%\NebulaDirector asegurada.</summary>
    public static string Root => Get(null);

    /// <summary>%ProgramData%\NebulaDirector\&lt;sub&gt; asegurada (una sola carpeta, sin separadores). Devuelve la ruta.</summary>
    public static string Get(string? sub) => EnsureChain(ProgramData(), Parts(sub), SecureDirPolicy.Admins).Path;

    /// <summary>Carpeta nueva con nombre aleatorio dentro de %ProgramData%\NebulaDirector\&lt;sub&gt;. Dispose la borra.</summary>
    public static RunDir CreateRunDir(string sub) => CreateRun(ProgramData(), Parts(sub), SecureDirPolicy.Admins);

    /// <summary>Borra una carpeta de corrida (solo si está dentro de la carpeta privada). No lanza.</summary>
    public static void TryDeleteRunDir(string path)
    {
        try
        {
            var root = System.IO.Path.GetFullPath(System.IO.Path.Combine(ProgramData(), "NebulaDirector")) + System.IO.Path.DirectorySeparatorChar;
            var full = System.IO.Path.GetFullPath(path);
            if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) Directory.Delete(full, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string ProgramData() => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

    private static string[] Parts(string? sub)
    {
        if (sub == null) return new[] { "NebulaDirector" };
        if (sub.Length == 0 || sub is "." or ".." || sub.IndexOfAny(new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|' }) >= 0)
            throw new ArgumentException("Nombre de subcarpeta inválido.", nameof(sub));
        return new[] { "NebulaDirector", sub };
    }

    // ---- Núcleo (internal para los tests: baseDir y política propias) ----

    internal readonly record struct Level(string Path, SafeFileHandle Handle);

    /// <summary>Asegura baseDir\parts[0]\parts[1]... Devuelve el último nivel con su handle abierto (el llamador lo cierra); los de arriba se cierran.</summary>
    internal static Level EnsureChain(string baseDir, string[] parts, SecureDirPolicy policy)
    {
        var handles = new List<SafeFileHandle>();
        try
        {
            var bh = TryOpen(baseDir, false) ?? throw new IOException($"No existe {baseDir}.");
            handles.Add(bh);
            string cur = FinalPath(bh); // canónica (sin 8.3, sin enlaces del propio base)
            foreach (var part in parts)
            {
                var next = System.IO.Path.Combine(cur, part);
                var h = EnsureLevel(next, policy);
                handles.Add(h);
                cur = next;
            }
            var last = handles[^1];
            handles.RemoveAt(handles.Count - 1);
            return new Level(cur, last);
        }
        finally { foreach (var h in handles) h.Dispose(); }
    }

    internal static RunDir CreateRun(string baseDir, string[] parts, SecureDirPolicy policy)
    {
        var parent = EnsureChain(baseDir, parts, policy);
        try
        {
            var path = System.IO.Path.Combine(parent.Path, Guid.NewGuid().ToString("N"));
            if (!CreateDir(path, policy, out var err)) throw new IOException($"No pude crear {path}: error {err}.");
            var h = TryOpen(path, false) ?? throw new IOException($"No pude abrir {path}.");
            var problem = Verify(h, path, policy);
            if (problem != null) { h.Dispose(); throw new IOException($"La carpeta {path} no quedó privada: {problem}."); }
            return new RunDir(path, h);
        }
        finally { parent.Handle.Dispose(); }
    }

    private static SafeFileHandle EnsureLevel(string path, SecureDirPolicy policy)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            var h = TryOpen(path, false);
            bool fresh = false;
            if (h == null)
            {
                if (!CreateDir(path, policy, out var err) && err != ERROR_ALREADY_EXISTS)
                    throw new IOException($"No pude crear {path}: error {err}.");
                h = TryOpen(path, false);
                if (h == null) continue; // carrera: reintento
                fresh = true;
            }
            var problem = Verify(h, path, policy);
            if (problem == null) return h;
            h.Dispose();
            if (fresh) throw new IOException($"La carpeta {path} recién creada no quedó privada: {problem}.");

            // Existía y no es de fiar: a un costado y se crea una nueva en el próximo intento.
            if (MoveAside(path)) continue;
            if (TakeOver(path, policy)) continue;
            throw new IOException($"{path} no es privada ({problem}) y no pude renombrarla ni tomarla.");
        }
        throw new IOException($"No pude asegurar {path}.");
    }

    private static bool MoveAside(string path)
    {
        var aside = path + ".insecure-" + Guid.NewGuid().ToString("N")[..8];
        return MoveFileExW(path, aside, 0); // renombra el enlace o la carpeta en sí, no sigue nada
    }

    /// <summary>Último recurso (no se pudo renombrar): quedarse como dueño y reescribir la DACL por el handle, sin seguir enlaces.</summary>
    private static bool TakeOver(string path, SecureDirPolicy policy)
    {
        using var h = TryOpen(path, true);
        if (h == null) return false;
        if (IsReparse(h) || !IsDirectory(h)) return false;
        if (!string.Equals(Trim(FinalPath(h)), Trim(path), StringComparison.OrdinalIgnoreCase)) return false;
        var sd = BuildSd(policy);
        return SetKernelObjectSecurity(h, OWNER | DACL | PROTECTED_DACL, sd);
    }

    // ---- Verificación ----

    /// <summary>Null si la carpeta abierta es privada de verdad; si no, qué le pasa.</summary>
    internal static string? Verify(SafeFileHandle h, string expectedPath, SecureDirPolicy policy)
    {
        if (!GetFileInformationByHandle(h, out var info)) return "no pude leer sus atributos";
        if ((info.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0) return "es un enlace (reparse point)";
        if ((info.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0) return "no es una carpeta";
        string final;
        try { final = FinalPath(h); } catch (IOException e) { return e.Message; }
        if (!string.Equals(Trim(final), Trim(expectedPath), StringComparison.OrdinalIgnoreCase))
            return $"la ruta final es {final}";
        var sd = GetSd(h);
        if (sd == null) return "no pude leer su seguridad";
        return CheckSd(sd, policy);
    }

    internal static string? CheckSd(byte[] sdBytes, SecureDirPolicy policy)
    {
        RawSecurityDescriptor raw;
        try { raw = new RawSecurityDescriptor(sdBytes, 0); } catch (ArgumentException) { return "descriptor de seguridad ilegible"; }
        if (raw.Owner == null || !raw.Owner.Equals(policy.Owner)) return $"dueño {raw.Owner?.Value ?? "(ninguno)"}";
        if ((raw.ControlFlags & ControlFlags.DiscretionaryAclProtected) == 0) return "la DACL hereda permisos";
        var acl = raw.DiscretionaryAcl;
        if (acl == null) return "DACL vacía (acceso total para todos)";
        var seen = new HashSet<SecurityIdentifier>();
        foreach (GenericAce ace in acl)
        {
            if (ace is not CommonAce c || c.AceType != AceType.AccessAllowed) return "tiene una regla que no es de permiso simple";
            if ((c.AceFlags & AceFlags.Inherited) != 0) return "tiene una regla heredada";
            if (!policy.Allowed.Contains(c.SecurityIdentifier)) return $"da acceso a {c.SecurityIdentifier.Value}";
            if ((c.AccessMask & FILE_ALL_ACCESS) != FILE_ALL_ACCESS) return $"permisos recortados para {c.SecurityIdentifier.Value}";
            seen.Add(c.SecurityIdentifier);
        }
        foreach (var s in policy.Allowed) if (!seen.Contains(s)) return $"falta {s.Value}";
        return null;
    }

    internal static byte[] BuildSd(SecureDirPolicy policy)
    {
        var sec = new DirectorySecurity();
        sec.SetOwner(policy.Owner);
        sec.SetAccessRuleProtection(true, false);
        var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        foreach (var sid in policy.Allowed)
            sec.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        return sec.GetSecurityDescriptorBinaryForm();
    }

    // ---- Win32 ----

    private const uint READ_CONTROL = 0x20000, WRITE_DAC = 0x40000, WRITE_OWNER = 0x80000, FILE_READ_ATTRIBUTES = 0x80, FILE_LIST_DIRECTORY = 0x1;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000, FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
    private const uint FILE_ATTRIBUTE_DIRECTORY = 0x10, FILE_ATTRIBUTE_REPARSE_POINT = 0x400;
    private const uint OWNER = 1, DACL = 4, PROTECTED_DACL = 0x80000000;
    private const int FILE_ALL_ACCESS = 0x1F01FF;
    private const int ERROR_FILE_NOT_FOUND = 2, ERROR_PATH_NOT_FOUND = 3, ERROR_ALREADY_EXISTS = 183, ERROR_ACCESS_DENIED = 5, ERROR_INSUFFICIENT_BUFFER = 122;

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES { public int nLength; public IntPtr lpSecurityDescriptor; public int bInheritHandle; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BY_HANDLE_FILE_INFORMATION
    {
        public uint dwFileAttributes; public long ftCreationTime, ftLastAccessTime, ftLastWriteTime;
        public uint dwVolumeSerialNumber, nFileSizeHigh, nFileSizeLow, nNumberOfLinks, nFileIndexHigh, nFileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateDirectoryW(string path, ref SECURITY_ATTRIBUTES sa);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle h, out BY_HANDLE_FILE_INFORMATION info);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, StringBuilder buf, uint len, uint flags);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool MoveFileExW(string from, string to, uint flags);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetKernelObjectSecurity(SafeFileHandle h, uint info, byte[]? sd, uint len, out uint needed);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetKernelObjectSecurity(SafeFileHandle h, uint info, byte[] sd);

    /// <summary>Abre la carpeta en sí (sin seguir enlaces). Null si no existe o no se puede abrir (se trata como no confiable).</summary>
    private static SafeFileHandle? TryOpen(string path, bool forWrite)
    {
        uint access = READ_CONTROL | FILE_READ_ATTRIBUTES | FILE_LIST_DIRECTORY | (forWrite ? WRITE_DAC | WRITE_OWNER : 0);
        // Compartir lectura y escritura pero no borrado/renombrado: nadie puede mover el nivel mientras se trabaja debajo
        // (FILE_LIST_DIRECTORY hace que el handle cuente para el chequeo de uso compartido; solo con atributos no bloquearía el renombrado).
        var h = CreateFileW(path, access, 3, IntPtr.Zero, 3, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
        if (!h.IsInvalid) return h;
        int err = Marshal.GetLastWin32Error();
        h.Dispose();
        if (err == ERROR_FILE_NOT_FOUND || err == ERROR_PATH_NOT_FOUND) return null;
        if (err == ERROR_ACCESS_DENIED || err == 32) return null; // existe pero no se abre: no se confía, se aparta
        throw new IOException($"No pude abrir {path}: error {err}.");
    }

    private static bool CreateDir(string path, SecureDirPolicy policy, out int error)
    {
        var sd = BuildSd(policy);
        var p = Marshal.AllocHGlobal(sd.Length);
        try
        {
            Marshal.Copy(sd, 0, p, sd.Length);
            var sa = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(), lpSecurityDescriptor = p, bInheritHandle = 0 };
            bool ok = CreateDirectoryW(path, ref sa);
            error = ok ? 0 : Marshal.GetLastWin32Error();
            return ok;
        }
        finally { Marshal.FreeHGlobal(p); }
    }

    private static byte[]? GetSd(SafeFileHandle h)
    {
        GetKernelObjectSecurity(h, OWNER | DACL, null, 0, out var needed);
        if (needed == 0) return null;
        var buf = new byte[needed];
        return GetKernelObjectSecurity(h, OWNER | DACL, buf, needed, out _) ? buf : null;
    }

    private static bool IsReparse(SafeFileHandle h) => GetFileInformationByHandle(h, out var i) && (i.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0;
    private static bool IsDirectory(SafeFileHandle h) => GetFileInformationByHandle(h, out var i) && (i.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0;

    internal static string FinalPath(SafeFileHandle h)
    {
        var sb = new StringBuilder(512);
        uint n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
        if (n > sb.Capacity) { sb.Capacity = (int)n + 1; n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0); }
        if (n == 0) throw new IOException($"GetFinalPathNameByHandle falló: error {Marshal.GetLastWin32Error()}.");
        var s = sb.ToString();
        if (s.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + s[8..];
        return s.StartsWith(@"\\?\", StringComparison.Ordinal) ? s[4..] : s;
    }

    private static string Trim(string p) => p.TrimEnd('\\');
}
