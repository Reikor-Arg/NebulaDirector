// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using NebulaDirector.Core.Native;

namespace NebulaDirector.Core.Copy;

/// <summary>Un elemento del Destino resolvió fuera de la raíz real del Destino (un enlace lo desvió): se aborta ese ítem como Failed.</summary>
internal sealed class UnsafeDestinationException(string message) : IOException(message);

/// <summary>El Destino ya existe y se pidió crearlo nuevo (CREATE_NEW): es un Conflicto, no un error de escritura.</summary>
internal sealed class DestExistsException(string message) : IOException(message);

/// <summary>
/// Defensa contra enlaces preexistentes en el Destino: con SeRestore/SeBackup una junction o symlink ya presente haría escribir
/// datos y ACL fuera del Destino. Todo handle del Destino se abre sin seguir el último componente y se comprueba con
/// GetFinalPathNameByHandle que quedó debajo de la raíz real del Destino.
/// </summary>
internal sealed class DestGuard
{
    public string RealRoot { get; }

    public DestGuard(string realRoot) { RealRoot = realRoot.TrimEnd('\\'); }

    /// <summary>Resuelve la raíz real del Destino (siguiendo los enlaces que el usuario haya elegido a propósito).</summary>
    public static DestGuard For(string dstRoot)
    {
        string path = LongPath.IsVolumeRoot(dstRoot) ? dstRoot.TrimEnd('\\') + "\\" : dstRoot;
        using var h = Win32.Open(path, Win32.FILE_READ_ATTRIBUTES, Win32.OPEN_EXISTING, Win32.FLAG_BACKUP_SEMANTICS,
                                 $"No se pudo abrir el Destino {dstRoot}");
        string real = FinalPath(h) ?? throw new IOException($"No se pudo resolver la ruta real del Destino {dstRoot}");
        return new DestGuard(real);
    }

    public static unsafe string? FinalPath(SafeFileHandle h)
    {
        var buf = new char[1024];
        for (int tries = 0; tries < 4; tries++)
        {
            uint n;
            fixed (char* p = buf) n = Win32.GetFinalPathNameByHandleW(h, p, (uint)buf.Length, 0);
            if (n == 0) return null;
            if (n < buf.Length) return new string(buf, 0, (int)n);
            buf = new char[n + 1];
        }
        return null;
    }

    /// <summary>true si path es root o está debajo (sin distinguir mayúsculas).</summary>
    public static bool IsUnder(string root, string path)
    {
        root = root.TrimEnd('\\');
        string p = path.TrimEnd('\\');
        return p.Equals(root, StringComparison.OrdinalIgnoreCase) || p.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>El handle abierto tiene que haber quedado dentro del Destino.</summary>
    public void Verify(SafeFileHandle h, string what)
    {
        string? final = FinalPath(h);
        if (final is null) throw new UnsafeDestinationException($"No se pudo comprobar dónde quedó {what}; no se escribe.");
        if (!IsUnder(RealRoot, final))
            throw new UnsafeDestinationException($"{what} quedó fuera del Destino ({final}) por un enlace que ya existía; no se escribe a través de enlaces.");
    }

    /// <summary>Abre path (sin seguir el último componente) y comprueba que está dentro del Destino.</summary>
    public void VerifyPath(string path)
    {
        using var h = Win32.Open(path, Win32.FILE_READ_ATTRIBUTES, Win32.OPEN_EXISTING,
                                 Win32.FLAG_BACKUP_SEMANTICS | Win32.FLAG_OPEN_REPARSE_POINT, $"No se pudo abrir {path}");
        Verify(h, path);
    }
}

/// <summary>DACL protegida (administradores + SYSTEM) para las carpetas que crea la corrida; la final se aplica en la fase "Carpetas".</summary>
internal sealed unsafe class ProtectedDacl : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES { public uint Length; public IntPtr Descriptor; public int InheritHandle; }

    private readonly byte[] _sd;
    private readonly IntPtr _sa;

    private ProtectedDacl(byte[] sd)
    {
        _sd = GC.AllocateArray<byte>(sd.Length, pinned: true);
        sd.CopyTo(_sd, 0);
        _sa = Marshal.AllocHGlobal(sizeof(SECURITY_ATTRIBUTES));
        fixed (byte* p = _sd)
            *(SECURITY_ATTRIBUTES*)_sa = new SECURITY_ATTRIBUTES { Length = (uint)sizeof(SECURITY_ATTRIBUTES), Descriptor = (IntPtr)p, InheritHandle = 0 };
    }

    /// <summary>Puntero a SECURITY_ATTRIBUTES para CreateDirectoryW.</summary>
    public IntPtr Attributes => _sa;

    /// <summary>Descriptor binario: DACL protegida con control total solo para Administradores y SYSTEM, heredable.</summary>
    public static byte[] BuildDescriptor()
    {
        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(true, false);
        var flags = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                          FileSystemRights.FullControl, flags, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                          FileSystemRights.FullControl, flags, PropagationFlags.None, AccessControlType.Allow));
        return sec.GetSecurityDescriptorBinaryForm();
    }

    public static bool IsAdministrator()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>null si el proceso no es administrador (con la DACL protegida no podría ni escribir en lo que crea).</summary>
    public static ProtectedDacl? CreateIfAdministrator() => IsAdministrator() ? new ProtectedDacl(BuildDescriptor()) : null;

    public void Dispose() => Marshal.FreeHGlobal(_sa);
}
