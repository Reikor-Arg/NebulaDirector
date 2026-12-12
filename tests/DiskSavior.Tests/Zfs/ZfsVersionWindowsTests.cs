using DiskSavior.App;
using DiskSavior.App.Consola;
using DiskSavior.App.Consola.Comandos;
using DiskSavior.App.Estado;
using DiskSavior.Core.Contracts;
using DiskSavior.Core.DiskOps;
using DiskSavior.Core.Native;
using Xunit;

namespace DiskSavior.Tests.Zfs;

/// <summary>ZFS no se ofrece en Windows con compilación menor a 17763 (Server 2016: el pool se crea pero la letra nunca aparece).</summary>
public class ZfsVersionWindowsTests
{
    [Theory]
    [InlineData(14393, false)]
    [InlineData(17134, false)]
    [InlineData(17762, false)]
    [InlineData(17763, true)]
    [InlineData(19045, true)]
    [InlineData(26100, true)]
    public void ElUmbralEsLa17763(int build, bool ok) => Assert.Equal(ok, WindowsEdition.ZfsSupported(build));

    [Fact]
    public async Task ElInstaladorSeNiegaEnUnaVersionVieja()
    {
        var inst = new DiskSavior.Core.Zfs.ZfsInstaller(new HttpClient(), null!, null!, null!, null!, DiskTexts.Keys, () => "", null!, zfsSupported: () => false);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => inst.InstallAsync(null!, default));
        Assert.Equal("zfs.err.version", ex.Message);
    }

    [Fact]
    public void LaConversionAZfsSeNiegaPeroDevDriveNo()
    {
        var rig = new Conversion.Rig();
        var p = new DiskSavior.Core.Conversion.ConversionPlanner(rig.World, DiskTexts.Keys, rig.World.GetSupportedSize, () => new List<string>(), rig.Dir, () => true, () => false);
        var ex = Assert.Throws<InvalidOperationException>(() => p.Plan(rig.ARef(), DiskSavior.Core.Contracts.ConversionTarget.Zfs));
        Assert.Equal("zfs.err.version", ex.Message);
        Assert.NotNull(rig.Plan(DiskSavior.Core.Contracts.ConversionTarget.Zfs));   // con el umbral cumplido planifica normal
    }

    [Fact]
    public void LosTiposDeRaidZfsSeOcultan()
    {
        Assert.DoesNotContain(ReglasRaid.Tipos(true, zfs: false), t => ReglasRaid.Familia(t) == FamiliaRaid.Zfs);
        Assert.Contains(ReglasRaid.Tipos(true), t => ReglasRaid.Familia(t) == FamiliaRaid.Zfs);
    }

    [Fact]
    public void LosComandosZfsDeConsolaDanElMensajeYSalen2()
    {
        var sw = new StringWriter(); var old = Console.Error; Console.SetError(sw);
        try
        {
            bool corrio = false;
            var f = RegistroComandos.SoloConZfs<ComandoZfsInstalar>((_, _, _) => { corrio = true; return 0; });
            var s = new Servicios(null!, null!, null!, null!, null!, ZfsSoportado: false);
            Assert.Equal(2, f(s, new ComandoZfsInstalar(), default));
            Assert.False(corrio);
            Assert.Equal(DiskSavior.App.Textos.T("zfs.err.version"), sw.ToString().Trim());
            Assert.Contains("1809", sw.ToString());
            Assert.Equal(0, f(s with { ZfsSoportado = true }, new ComandoZfsInstalar(), default));
            Assert.True(corrio);
        }
        finally { Console.SetError(old); }
    }
}
