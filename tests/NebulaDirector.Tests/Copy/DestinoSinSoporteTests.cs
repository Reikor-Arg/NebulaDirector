// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Copy;

namespace NebulaDirector.Tests.Copy;

/// <summary>Limitaciones del sistema de archivos del Destino (ZFS, ReFS...) y fechas conservadas.</summary>
public class DestinoSinSoporteTests
{
    [Theory]
    [InlineData("ZFS", 0u, DestinationProfile.Zfs)]
    [InlineData("zfs", 0u, DestinationProfile.Zfs)]
    [InlineData("ReFS", 0u, DestinationProfile.ReFS)]
    [InlineData("NTFS", 0u, DestinationProfile.Ntfs)]
    [InlineData("FAT32", 0u, DestinationProfile.Generic)]
    [InlineData("exFAT", 0x10u, DestinationProfile.Generic)]
    [InlineData("Otro", 0x40000u | 0x20000u | 0x10u, DestinationProfile.Ntfs)]
    [InlineData(null, 0u, DestinationProfile.Generic)]
    public void Perfil_segun_nombre_y_banderas(string? fs, uint flags, DestinationProfile esperado) =>
        Assert.Equal(esperado, DestinationProfiles.Classify(fs, flags));

    [Fact]
    public void Perfil_detectado_del_volumen_de_pruebas_es_ntfs()
    {
        Directory.CreateDirectory(TempTree.Base);
        Assert.Equal(DestinationProfile.Ntfs, DestinationProfiles.Detect(@"\\?\" + TempTree.Base));
        Assert.Equal(DestinationProfile.Zfs, DestinationProfiles.Resolve(DestinationProfile.Zfs, TempTree.Base));
    }

    [Fact]
    public void Zfs_no_soporta_ads_de_carpeta_pero_si_de_archivo_ni_efs_ni_8_3()
    {
        var z = DestinationProfile.Zfs;
        Assert.True(DestinationProfiles.SupportsAds(z));
        Assert.False(DestinationProfiles.SupportsDirectoryAds(z));
        Assert.False(DestinationProfiles.SupportsEfs(z));
        Assert.False(DestinationProfiles.SupportsNtfsCompression(z));
        Assert.False(DestinationProfiles.SupportsShortNames(z));
        Assert.True(DestinationProfiles.SupportsDirectoryAds(DestinationProfile.Ntfs));
    }

    [Theory]
    [InlineData(1, true)]     // ERROR_INVALID_FUNCTION ("Incorrect function")
    [InlineData(50, true)]    // ERROR_NOT_SUPPORTED
    [InlineData(5, false)]    // acceso denegado
    [InlineData(112, false)]  // disco lleno
    [InlineData(0, false)]
    public void Limitacion_del_sistema_de_archivos_por_codigo_de_error(int code, bool esLimitacion)
    {
        var io = new IOException("x", new Win32Exception(code == 0 ? 5 : code));
        if (code == 0) io = new IOException("sin codigo");
        Assert.Equal(esLimitacion, Win32.IsFsLimitation(new DestWriteException("y", io)));
    }

    [Fact]
    public void Limitacion_tambien_por_HResult_de_Win32()
    {
        var io = new IOException("x") { HResult = unchecked((int)0x80070001) };
        Assert.True(Win32.IsFsLimitation(new DestWriteException("y", io)));
    }

    [Fact]
    public void Margen_de_fechas()
    {
        var m = new FileMeta(0, 100_000_000_000, 0, 200_000_000_000, 0, 0, 1, 0, 0, 0);
        Assert.True(Metadata.TimesMatch(m, 100_000_000_000, 200_000_000_000));
        Assert.True(Metadata.TimesMatch(m, 100_000_000_000 + 10_000_000, 200_000_000_000 - 10_000_000));
        Assert.False(Metadata.TimesMatch(m, 100_000_000_000, 300_000_000_000));   // el Destino reescribió la modificación con "ahora"
        Assert.False(Metadata.TimesMatch(m, 500_000_000_000, 200_000_000_000));
    }

    [Fact]
    public async Task Archivos_y_carpetas_conservan_fechas_de_creacion_y_modificacion()
    {
        using var t = new TempTree();
        var creacion = new DateTime(2019, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        var modif = new DateTime(2021, 8, 9, 10, 11, 12, DateTimeKind.Utc);
        string f = t.WriteSrc(@"carpeta\a.txt", "hola");
        File.SetCreationTimeUtc(f, creacion); File.SetLastWriteTimeUtc(f, modif);
        Directory.SetCreationTimeUtc(t.S("carpeta"), creacion); Directory.SetLastWriteTimeUtc(t.S("carpeta"), modif);

        var r = await Run.Copy(t);

        Assert.False(r.Aborted, r.AbortReason);
        Assert.DoesNotContain(r.Entries, e => e.Status == ReportStatus.Failed || (e.Reason ?? "").Contains("fechas"));
        Assert.Equal(creacion, File.GetCreationTimeUtc(t.D(@"carpeta\a.txt")));
        Assert.Equal(modif, File.GetLastWriteTimeUtc(t.D(@"carpeta\a.txt")));
        Assert.Equal(creacion, Directory.GetCreationTimeUtc(t.D("carpeta")));
        Assert.Equal(modif, Directory.GetLastWriteTimeUtc(t.D("carpeta")));
    }

    [Fact]
    public async Task Perfil_zfs_copia_un_archivo_con_ads_sin_notas_de_fallo()
    {
        using var t = new TempTree();
        string f = t.WriteSrc("b.txt", "datos");
        File.WriteAllText(f + ":extra", "stream");
        var opts = new CopyOptions(t.Src, t.Dst, ConflictMode.Automatic, UseSnapshot: false, ReadRetries: 1, WriteRetries: 1, DestinationProfile: DestinationProfile.Zfs);

        var r = await Run.NewEngine().RunAsync(opts, new FixedResolver(ConflictAction.Skip, false), new TestProgress(), CancellationToken.None);

        Assert.False(r.Aborted, r.AbortReason);
        Assert.DoesNotContain(r.Entries, e => e.Status == ReportStatus.Failed);
        Assert.Equal("stream", File.ReadAllText(t.D("b.txt") + ":extra"));
    }
}
