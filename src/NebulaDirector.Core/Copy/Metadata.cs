// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;

namespace NebulaDirector.Core.Copy;

/// <summary>Seguridad, fechas, atributos y puntos de reanálisis. Todo por handle, así nunca se sigue un enlace.</summary>
internal static unsafe class Metadata
{
    private const uint OWNER = 1, GROUP = 2, DACL = 4, SACL = 8;
    private const uint PROTECTED_DACL = 0x80000000, UNPROTECTED_DACL = 0x20000000, PROTECTED_SACL = 0x40000000, UNPROTECTED_SACL = 0x10000000;
    private const ushort SE_DACL_PROTECTED = 0x1000, SE_SACL_PROTECTED = 0x2000;
    private const ushort SE_DACL_AUTO_INHERIT_REQ = 0x0100, SE_SACL_AUTO_INHERIT_REQ = 0x0200,
                         SE_DACL_AUTO_INHERITED = 0x0400, SE_SACL_AUTO_INHERITED = 0x0800;

    private const uint CopiedAttributes = Win32.ATTR_READONLY | Win32.ATTR_HIDDEN | Win32.ATTR_SYSTEM | Win32.ATTR_ARCHIVE
                                          | Win32.ATTR_TEMPORARY | Win32.ATTR_OFFLINE | Win32.ATTR_NOT_INDEXED;

    private static uint ReparseFlag(bool reparse) => reparse ? Win32.FLAG_OPEN_REPARSE_POINT : 0;

    /// <summary>Copia seguridad (owner, grupo, DACL, SACL), atributos y las cuatro fechas. Devuelve una nota si algo quedó incompleto.</summary>
    public static string? Apply(string src, string dst, bool reparse, FileMeta m, DestGuard guard)
    {
        // El Destino siempre se abre sin seguir el último componente y se comprueba que quedó dentro del Destino.
        uint flags = Win32.FLAG_BACKUP_SEMANTICS | Win32.FLAG_OPEN_REPARSE_POINT;
        string? note;
        // El handle de atributos se abre antes de tocar la DACL, así una DACL restrictiva no nos deja afuera.
        using (var h = Win32.Open(dst, Win32.FILE_WRITE_ATTRIBUTES | Win32.FILE_READ_ATTRIBUTES, Win32.OPEN_EXISTING, flags,
                                  $"No se pudo abrir {dst} para escribir metadatos"))
        {
            guard.Verify(h, dst);
            note = CopySecurity(src, dst, reparse, guard);

            uint attrs = m.Attributes & CopiedAttributes;
            if (attrs == 0) attrs = Win32.ATTR_NORMAL;
            // Primero los atributos solos (fechas en 0 = "no tocar") y recién después las fechas, como último cambio al elemento:
            // un sistema de archivos que reescribe mtime/ctime al cambiar atributos o seguridad (ZFS) no pisa lo ya fijado.
            var attrInfo = new Win32.FILE_BASIC_INFO { FileAttributes = attrs };
            if (!Win32.SetFileBasicInfo(h, 0, ref attrInfo, (uint)sizeof(Win32.FILE_BASIC_INFO)))
                throw Win32.Error(Marshal.GetLastWin32Error(), $"No se pudieron escribir los atributos de {dst}");
            if (!SetTimes(h, m, full: true))
                throw Win32.Error(Marshal.GetLastWin32Error(), $"No se pudieron escribir las fechas de {dst}");
        }
        // Con el handle ya cerrado se relee: si el sistema de archivos reescribió las fechas al cerrar (ZFS), se fijan de nuevo con un handle nuevo.
        string? dateNote = EnsureTimes(dst, m, guard);
        return dateNote is null ? note : note is null ? dateNote : note + "; " + dateNote;
    }

    private static bool SetTimes(Microsoft.Win32.SafeHandles.SafeFileHandle h, FileMeta m, bool full)
    {
        // full: las cuatro fechas; si no, solo creación y modificación (0 = "no tocar"), por si el sistema de archivos rechaza o reescribe las otras.
        var info = new Win32.FILE_BASIC_INFO
        {
            CreationTime = m.Creation, LastWriteTime = m.Write,
            LastAccessTime = full ? m.Access : 0, ChangeTime = full ? m.Change : 0,
        };
        return Win32.SetFileBasicInfo(h, 0, ref info, (uint)sizeof(Win32.FILE_BASIC_INFO));
    }

    /// <summary>Las fechas de creación y modificación leídas coinciden con las pedidas (2 s de margen por sistemas de archivos de grano grueso).</summary>
    internal static bool TimesMatch(FileMeta want, long creation, long write)
    {
        const long Tolerance = 2 * 10_000_000;
        return (want.Creation == 0 || Math.Abs(want.Creation - creation) <= Tolerance)
               && (want.Write == 0 || Math.Abs(want.Write - write) <= Tolerance);
    }

    private static string? EnsureTimes(string dst, FileMeta m, DestGuard guard)
    {
        bool ok = false;
        string? error = null;
        for (int attempt = 0; attempt < 3 && !ok; attempt++)
        {
            try
            {
                if (attempt > 0)
                {
                    // Handle nuevo, solo para fechas, después de haber cerrado el anterior.
                    using var h = Win32.Open(dst, Win32.FILE_WRITE_ATTRIBUTES | Win32.FILE_READ_ATTRIBUTES, Win32.OPEN_EXISTING,
                                             Win32.FLAG_BACKUP_SEMANTICS | Win32.FLAG_OPEN_REPARSE_POINT, $"No se pudo reabrir {dst} para las fechas");
                    guard.Verify(h, dst);
                    if (!SetTimes(h, m, full: attempt == 1))
                        throw Win32.Error(Marshal.GetLastWin32Error(), $"No se pudieron reescribir las fechas de {dst}");
                }
                var got = Win32.QueryMetaPath(dst, true);
                ok = TimesMatch(m, got.Creation, got.Write);
            }
            catch (UnsafeDestinationException) { throw; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { error = e.Message; }
        }
        return ok ? null : "fechas de creación/modificación no conservadas en el Destino" + (error is null ? "" : $" ({error})");
    }

    private static string? CopySecurity(string src, string dst, bool reparse, DestGuard guard)
    {
        var (sd, info) = ReadSecurity(src, reparse);
        var notes = new List<string>();
        if ((info & SACL) == 0) notes.Add("SACL no leída (falta SeSecurityPrivilege)");
        if ((info & (OWNER | GROUP)) == 0) notes.Add("owner/grupo no leídos");
        uint used = WriteSecurity(dst, sd, info, guard);
        if ((info & SACL) != 0 && (used & SACL) == 0) notes.Add("SACL no escrita");
        if ((info & (OWNER | GROUP)) != 0 && (used & (OWNER | GROUP)) == 0) notes.Add("owner/grupo no escritos");
        return notes.Count == 0 ? null : "seguridad incompleta: " + string.Join(", ", notes);
    }

    private static (byte[] Sd, uint Info) ReadSecurity(string path, bool reparse)
    {
        (uint info, uint access)[] attempts =
        {
            (OWNER | GROUP | DACL | SACL, Win32.READ_CONTROL | Win32.ACCESS_SYSTEM_SECURITY),
            (OWNER | GROUP | DACL, Win32.READ_CONTROL),
            (DACL, Win32.READ_CONTROL),
        };
        int lastErr = 0;
        foreach (var (info, access) in attempts)
        {
            using var h = Win32.CreateFileW(path, access, Win32.SHARE_ALL, IntPtr.Zero, Win32.OPEN_EXISTING,
                                            Win32.FLAG_BACKUP_SEMANTICS | ReparseFlag(reparse), IntPtr.Zero);
            if (h.IsInvalid) { lastErr = Marshal.GetLastWin32Error(); continue; }
            Win32.GetKernelObjectSecurity(h, info, null, 0, out uint needed);
            if (needed == 0) { lastErr = Marshal.GetLastWin32Error(); continue; }
            var sd = new byte[needed];
            if (Win32.GetKernelObjectSecurity(h, info, sd, needed, out _)) return (sd, info);
            lastErr = Marshal.GetLastWin32Error();
        }
        throw Win32.Error(lastErr, $"No se pudo leer la seguridad de {path}");
    }

    private static uint WriteSecurity(string path, byte[] sd, uint srcInfo, DestGuard guard)
    {
        Win32.GetSecurityDescriptorControl(sd, out ushort control, out _);
        // Para que el kernel conserve el "AI" (auto-heredado) hay que pedirlo explícitamente.
        ushort req = (ushort)(((control & SE_DACL_AUTO_INHERITED) != 0 ? SE_DACL_AUTO_INHERIT_REQ : 0)
                              | ((control & SE_SACL_AUTO_INHERITED) != 0 ? SE_SACL_AUTO_INHERIT_REQ : 0));
        if (req != 0) Win32.SetSecurityDescriptorControl(sd, req, req);
        uint[] attempts = { srcInfo, srcInfo & ~SACL, srcInfo & DACL };
        int lastErr = 0;
        uint previous = uint.MaxValue;
        foreach (uint info in attempts)
        {
            if (info == previous) continue;
            previous = info;
            uint access = Win32.WRITE_DAC;
            if ((info & (OWNER | GROUP)) != 0) access |= Win32.WRITE_OWNER;
            if ((info & SACL) != 0) access |= Win32.ACCESS_SYSTEM_SECURITY;
            using var h = Win32.CreateFileW(path, access, Win32.SHARE_ALL, IntPtr.Zero, Win32.OPEN_EXISTING,
                                            Win32.FLAG_BACKUP_SEMANTICS | Win32.FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
            if (h.IsInvalid) { lastErr = Marshal.GetLastWin32Error(); continue; }
            guard.Verify(h, path);
            uint flags = info;
            if ((info & DACL) != 0) flags |= (control & SE_DACL_PROTECTED) != 0 ? PROTECTED_DACL : UNPROTECTED_DACL;
            if ((info & SACL) != 0) flags |= (control & SE_SACL_PROTECTED) != 0 ? PROTECTED_SACL : UNPROTECTED_SACL;
            if (Win32.SetKernelObjectSecurity(h, flags, sd)) return info;
            lastErr = Marshal.GetLastWin32Error();
        }
        throw Win32.Error(lastErr, $"No se pudo escribir la seguridad de {path}");
    }

    // ---- Puntos de reanálisis ----

    public static byte[] ReadReparse(string path)
    {
        using var h = Win32.Open(path, Win32.FILE_READ_ATTRIBUTES, Win32.OPEN_EXISTING,
                                 Win32.FLAG_BACKUP_SEMANTICS | Win32.FLAG_OPEN_REPARSE_POINT, $"No se pudo abrir {path}");
        var buf = new byte[16 * 1024];
        fixed (byte* p = buf)
        {
            if (!Win32.DeviceIoControl(h, Win32.FSCTL_GET_REPARSE_POINT, null, 0, p, (uint)buf.Length, out uint ret, IntPtr.Zero))
                throw Win32.Error(Marshal.GetLastWin32Error(), $"No se pudo leer el punto de reanálisis de {path}");
            return buf.AsSpan(0, (int)ret).ToArray();
        }
    }

    public static uint Tag(byte[] reparse) => BitConverter.ToUInt32(reparse, 0);

    /// <summary>Escribe el punto de reanálisis en dst (que ya existe vacío: carpeta o archivo de 0 bytes).</summary>
    public static void WriteReparse(string dst, byte[] reparse)
    {
        using var h = Win32.Open(dst, Win32.GENERIC_WRITE, Win32.OPEN_EXISTING,
                                 Win32.FLAG_BACKUP_SEMANTICS | Win32.FLAG_OPEN_REPARSE_POINT, $"No se pudo abrir {dst}");
        fixed (byte* p = reparse)
        {
            if (!Win32.DeviceIoControl(h, Win32.FSCTL_SET_REPARSE_POINT, p, (uint)reparse.Length, null, 0, out _, IntPtr.Zero))
                throw Win32.Error(Marshal.GetLastWin32Error(), $"No se pudo escribir el punto de reanálisis en {dst}");
        }
    }

    /// <summary>Destino de un symlink según su buffer de reanálisis: relativo = PrintName; absoluto = SubstituteName sin el prefijo \??\.</summary>
    public static string SymlinkTarget(byte[] reparse)
    {
        const int pathBase = 20;
        if (reparse.Length < pathBase || Tag(reparse) != Win32.IO_REPARSE_TAG_SYMLINK)
            throw new IOException("El punto de reanálisis no es un enlace simbólico.");
        ushort subOff = BitConverter.ToUInt16(reparse, 8), subLen = BitConverter.ToUInt16(reparse, 10);
        ushort prtOff = BitConverter.ToUInt16(reparse, 12), prtLen = BitConverter.ToUInt16(reparse, 14);
        uint flags = BitConverter.ToUInt32(reparse, 16);
        string Name(ushort off, ushort len)
        {
            if (pathBase + off + len > reparse.Length) throw new IOException("Buffer de enlace simbólico inválido.");
            return System.Text.Encoding.Unicode.GetString(reparse, pathBase + off, len);
        }
        string target = (flags & 1) != 0 ? Name(prtOff, prtLen) : Name(subOff, subLen);
        if (target.StartsWith(@"\??\", StringComparison.Ordinal)) target = target[4..];
        return target;
    }

    /// <summary>Dos symlinks apuntan al mismo lugar (para verificar el enlace creado por la vía de respaldo).</summary>
    public static bool SameSymlinkTarget(byte[] a, byte[] b) =>
        string.Equals(SymlinkTarget(a), SymlinkTarget(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>Respaldo si falta el privilegio de crear symlinks: se recrea con CreateSymbolicLinkW (permitido en modo desarrollador).</summary>
    public static void CreateSymlinkFromReparse(string dst, byte[] reparse, bool isDirectory)
    {
        string target = SymlinkTarget(reparse);
        uint f = 0x2 | (isDirectory ? 1u : 0u);   // SYMBOLIC_LINK_FLAG_ALLOW_UNPRIVILEGED_CREATE
        if (!Win32.CreateSymbolicLinkW(dst, target, f))
            throw Win32.Error(Marshal.GetLastWin32Error(), $"No se pudo crear el enlace simbólico {dst}");
    }
}
