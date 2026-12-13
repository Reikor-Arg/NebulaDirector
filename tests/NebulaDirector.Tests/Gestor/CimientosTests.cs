// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Consola;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Native;

namespace NebulaDirector.Tests.Gestor;

public class CimientosTests
{
    private const long MiB = 1024 * 1024;
    private static PartitionInfo P(long offset, long length) =>
        new(1, offset, length, null, null, null, false, null, null, null);

    [Fact]
    public void DiscoVacioTieneUnSoloHuecoSinPrimerNiUltimoMiB()
    {
        var r = UnallocatedSpaces.Compute(100 * MiB, Array.Empty<PartitionInfo>());
        Assert.Equal(new[] { new UnallocatedSpace(MiB, 98 * MiB) }, r);
    }

    [Fact]
    public void HuecosEntreParticionesYAlFinal()
    {
        var r = UnallocatedSpaces.Compute(100 * MiB, new[] { P(30 * MiB, 20 * MiB), P(MiB, 10 * MiB) });
        Assert.Equal(new[] { new UnallocatedSpace(11 * MiB, 19 * MiB), new UnallocatedSpace(50 * MiB, 49 * MiB) }, r);
    }

    [Fact]
    public void HuecosMenoresQueLaAlineacionNoSeInforman()
    {
        // Entre 1 MiB + 10 MiB y la siguiente hay medio MiB: no alcanza para un MiB alineado.
        var r = UnallocatedSpaces.Compute(100 * MiB, new[] { P(MiB, 10 * MiB), P(11 * MiB + MiB / 2, 88 * MiB) });
        Assert.Empty(r);
    }

    [Fact]
    public void HuecoSeAlineaHaciaAdentro()
    {
        var r = UnallocatedSpaces.Compute(100 * MiB, new[] { P(MiB, 10 * MiB + 4096), P(30 * MiB, 69 * MiB) });
        Assert.Equal(new[] { new UnallocatedSpace(12 * MiB, 18 * MiB) }, r);
    }

    [Fact]
    public void ParticionesSolapadasNoGeneranHuecosFalsos()
    {
        var r = UnallocatedSpaces.Compute(100 * MiB, new[] { P(MiB, 50 * MiB), P(10 * MiB, 5 * MiB) });
        Assert.Equal(new[] { new UnallocatedSpace(51 * MiB, 48 * MiB) }, r);
    }

    [Fact]
    public void ProcessRunnerRechazaNombresSinRuta()
    {
        Assert.Throws<ArgumentException>(() => ProcessRunner.Default.Run("cmd.exe", "/c echo hola"));
        Assert.Throws<ArgumentException>(() => ProcessRunner.Default.Run(@"System32\cmd.exe", "/c echo hola"));
    }

    [Fact]
    public void ProcessRunnerCapturaSalidaCodigoYEntrada()
    {
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var r = ProcessRunner.Default.Run(cmd, "/c echo hola& echo malo 1>&2& exit 3");
        Assert.Equal(3, r.ExitCode);
        Assert.Contains("hola", r.StdOut);
        Assert.Contains("malo", r.StdErr);

        var more = Path.Combine(Environment.SystemDirectory, "findstr.exe");
        var e = ProcessRunner.Default.Run(more, "/R \".*\"", "linea de entrada\r\n");
        Assert.Equal(0, e.ExitCode);
        Assert.Contains("linea de entrada", e.StdOut);
    }

    [Fact]
    public void ProcessRunnerCortaPorTimeout()
    {
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        Assert.Throws<TimeoutException>(() => ProcessRunner.Default.Run(cmd, "/c ping -n 20 127.0.0.1 >nul", null, 500));
    }

    [Theory]
    [InlineData("Core", WindowsEditionKind.Core)]
    [InlineData("CoreSingleLanguage", WindowsEditionKind.Core)]
    [InlineData("Professional", WindowsEditionKind.Professional)]
    [InlineData("Enterprise", WindowsEditionKind.Enterprise)]
    [InlineData("ServerStandard", WindowsEditionKind.Server)]
    [InlineData("ServerDatacenterEval", WindowsEditionKind.Server)]
    [InlineData("ProfessionalWorkstation", WindowsEditionKind.Other)]
    [InlineData("EnterpriseEval", WindowsEditionKind.Enterprise)]
    [InlineData(null, WindowsEditionKind.Other)]
    public void EdicionSegunEditionId(string? id, WindowsEditionKind esperada)
    {
        Assert.Equal(esperada, WindowsEdition.Parse(id));
        Assert.Equal(esperada == WindowsEditionKind.Core, WindowsEdition.IsHome(WindowsEdition.Parse(id)));
    }

    [Theory]
    [InlineData("Core", "WinNT", "Client", WindowsEditionKind.Core)]
    [InlineData("Professional", "WinNT", "Client", WindowsEditionKind.Professional)]
    [InlineData("ProfessionalWorkstation", "WinNT", "Client", WindowsEditionKind.Other)]
    [InlineData("Enterprise", "WinNT", "Client", WindowsEditionKind.Enterprise)]
    [InlineData("ServerDatacenterEval", "ServerNT", "Server", WindowsEditionKind.Server)]
    [InlineData("ServerStandard", "ServerNT", "Server", WindowsEditionKind.Server)]
    [InlineData("ServerStandardCore", "ServerNT", "Server Core", WindowsEditionKind.Server)]
    [InlineData("Unknown", "LanmanNT", null, WindowsEditionKind.Server)]
    [InlineData("Unknown", null, "Server Core", WindowsEditionKind.Server)]
    public void ServerSeDetectaPorProductTypeEInstallationType(string id, string? productType, string? installationType, WindowsEditionKind esperada) =>
        Assert.Equal(esperada, WindowsEdition.Parse(id, productType, installationType));

    [Theory]
    [InlineData("Server Core", true)]
    [InlineData("server core", true)]
    [InlineData("Server", false)]
    [InlineData("Client", false)]
    [InlineData(null, false)]
    public void ServerCoreSeDetectaPorInstallationType(string? tipo, bool esperado) => Assert.Equal(esperado, WindowsEdition.IsServerCore(tipo));

    [Theory]
    [InlineData(WindowsEditionKind.Professional, 22000, false)]
    [InlineData(WindowsEditionKind.Professional, 22621, true)]
    [InlineData(WindowsEditionKind.Core, 26100, true)]
    [InlineData(WindowsEditionKind.Server, 17763, false)]   // 2019
    [InlineData(WindowsEditionKind.Server, 20348, false)]   // 2022
    [InlineData(WindowsEditionKind.Server, 22621, false)]
    [InlineData(WindowsEditionKind.Server, 26100, true)]    // 2025
    public void DevDriveSoloDesdeW11YServer2025(WindowsEditionKind ed, int build, bool esperado) =>
        Assert.Equal(esperado, WindowsEdition.DevDriveSupported(ed, build));

    [Fact]
    public void ServerFormateaReFsComun() => Assert.False(WindowsEdition.NoPlainRefs(WindowsEditionKind.Server));

    [Fact]
    public void LaEdicionActualSeLee() => Assert.False(string.IsNullOrEmpty(WindowsEdition.ReadEditionId()));

    [Fact]
    public void CopyOptionsUsaNtfsPorDefecto() =>
        Assert.Equal(DestinationProfile.Auto, new CopyOptions("a", "b", ConflictMode.Ask).DestinationProfile);

    [Fact]
    public void TodoComandoDeConsolaEstaRegistrado()
    {
        var tipos = typeof(ComandoConsola).Assembly.GetTypes().Where(t => !t.IsAbstract && t.IsSubclassOf(typeof(ComandoConsola)));
        var campo = typeof(RegistroComandos).GetField("Comandos", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var registrados = ((System.Collections.IDictionary)campo.GetValue(null)!).Keys.Cast<Type>().ToHashSet();
        foreach (var t in tipos) Assert.Contains(t, registrados);
    }
}
