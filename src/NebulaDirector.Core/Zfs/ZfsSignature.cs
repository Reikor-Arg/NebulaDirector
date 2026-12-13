// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32.SafeHandles;

namespace NebulaDirector.Core.Zfs;

/// <summary>Resultado de verificar la firma Authenticode de un archivo.</summary>
/// <param name="Trusted">WinVerifyTrust dio 0 (firma válida y cadena confiable).</param>
public sealed record SignatureInfo(bool Trusted, int Status, string? Thumbprint, string? SubjectCommonName, string? SubjectOrganization,
                                   string? SubjectCountry, string? IssuerCommonName);

/// <summary>Seam: en los tests se reemplaza; en producción es <see cref="WinVerifyTrustVerifier"/>.</summary>
public interface IAuthenticodeVerifier
{
    /// <summary>Verifica el archivo ya abierto (<paramref name="file"/>): WinVerifyTrust usa ese handle, no vuelve a abrir la ruta.</summary>
    SignatureInfo Verify(string path, SafeFileHandle file);
}

public static class ZfsSignerPolicy
{
    /// <summary>La firma es confiable para Windows Y el firmante es el fijado: la huella exacta, o el mismo sujeto emitido por la misma CA.</summary>
    public static bool IsPinned(SignatureInfo s, ZfsRelease r)
    {
        if (!s.Trusted) return false;
        if (string.Equals(s.Thumbprint, r.SignerThumbprint, StringComparison.OrdinalIgnoreCase)) return true;
        return Eq(s.SubjectCommonName, r.SignerCommonName) && Eq(s.SubjectOrganization, r.SignerOrganization)
            && Eq(s.SubjectCountry, r.SignerCountry) && Eq(s.IssuerCommonName, r.IssuerCommonName);
    }

    private static bool Eq(string? a, string b) => string.Equals(a, b, StringComparison.Ordinal);
}

/// <summary>WinVerifyTrust (política WINTRUST_ACTION_GENERIC_VERIFY_V2) y lectura del certificado del firmante.</summary>
public sealed class WinVerifyTrustVerifier : IAuthenticodeVerifier
{
    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WintrustFileInfo
    {
        public uint cbStruct;
        public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WintrustData
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false)]
    private static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid action, ref WintrustData data);

    public SignatureInfo Verify(string path, SafeFileHandle file)
    {
        var fileInfo = new WintrustFileInfo { cbStruct = (uint)Marshal.SizeOf<WintrustFileInfo>(), pcwszFilePath = path, hFile = file.DangerousGetHandle() };
        var pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WintrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(fileInfo, pFile, false);
            var data = new WintrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WintrustData>(),
                dwUIChoice = 2,          // WTD_UI_NONE
                fdwRevocationChecks = 0, // WTD_REVOKE_NONE: el archivo además está fijado por SHA-256
                dwUnionChoice = 1,       // WTD_CHOICE_FILE
                pFile = pFile,
                dwStateAction = 0,       // WTD_STATEACTION_IGNORE (una sola llamada)
            };
            int status = WinVerifyTrust(new IntPtr(-1), GenericVerifyV2, ref data);
            GC.KeepAlive(file);
            if (status != 0) return new SignatureInfo(false, status, null, null, null, null, null);

#pragma warning disable SYSLIB0057
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            return new SignatureInfo(true, 0, cert.Thumbprint, Rdn(cert.SubjectName, "2.5.4.3"), Rdn(cert.SubjectName, "2.5.4.10"),
                                     Rdn(cert.SubjectName, "2.5.4.6"), Rdn(cert.IssuerName, "2.5.4.3"));
        }
        finally { Marshal.FreeHGlobal(pFile); }
    }

    private static string? Rdn(X500DistinguishedName name, string oid)
    {
        foreach (var r in name.EnumerateRelativeDistinguishedNames())
            if (r.GetSingleElementType().Value == oid) return r.GetSingleElementValue();
        return null;
    }
}
