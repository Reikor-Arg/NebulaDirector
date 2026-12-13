// SPDX-License-Identifier: GPL-3.0-or-later
namespace NebulaDirector.Core.Zfs;

/// <summary>
/// La versión de OpenZFS for Windows que Nebula Director sabe instalar. Todo va fijo en el código: nunca se confía en lo que
/// diga la red. Para pasar a otra versión hay que cambiar a mano el tag, la URL, el SHA-256, el tamaño y, si cambió, el firmante.
/// </summary>
/// <param name="Sha256">En minúsculas, 64 caracteres.</param>
/// <param name="SignerThumbprint">Huella (SHA-1) del certificado de firma de código.</param>
public sealed record ZfsRelease(string Tag, string AssetName, string DownloadUrl, string ApiUrl, string Sha256, long Size,
                                string SignerThumbprint, string SignerCommonName, string SignerOrganization, string SignerCountry,
                                string IssuerCommonName)
{
    /// <summary>Versión corta ("2.4.4p1") tal como la guarda el instalador en el registro (DisplayVersion).</summary>
    public string Version => Tag.StartsWith("zfswin-", StringComparison.Ordinal) ? Tag["zfswin-".Length..] : Tag;

    /// <summary>
    /// zfswin-2.4.4p1, medido el 2026-12-11 en la VM de validación (Authenticode Valid, sello de tiempo DigiCert).
    /// Firmante: CN=West Coast Enterprises Limited, O=West Coast Enterprises Limited, C=NZ; emisor SSL.com EV Code Signing Intermediate CA ECC R2.
    /// El certificado vence el 2027-03-13: el instalador de ESTE tag sigue siendo válido después (lleva sello de tiempo y además lo
    /// fija el SHA-256), pero un tag nuevo traerá un certificado renovado. Entonces hay que actualizar la huella; la comparación por
    /// sujeto + emisor deja pasar un certificado renovado con el mismo sujeto, siempre que WinVerifyTrust lo dé por confiable.
    /// </summary>
    public static readonly ZfsRelease Pinned = new(
        Tag: "zfswin-2.4.4p1",
        AssetName: "OpenZFSOnWindows-2.4.4p1.exe",
        DownloadUrl: "https://github.com/openzfsonwindows/openzfs/releases/download/zfswin-2.4.4p1/OpenZFSOnWindows-2.4.4p1.exe",
        ApiUrl: "https://api.github.com/repos/openzfsonwindows/openzfs/releases/tags/zfswin-2.4.4p1",
        Sha256: "239d656ef1d2adc1c6d848b943011294acbbd55943183df34043bc1a00cc5178",
        Size: 46465504,
        SignerThumbprint: "20564273046A323E710BFDC5C9CC22E7392F8049",
        SignerCommonName: "West Coast Enterprises Limited",
        SignerOrganization: "West Coast Enterprises Limited",
        SignerCountry: "NZ",
        IssuerCommonName: "SSL.com EV Code Signing Intermediate CA ECC R2");
}
