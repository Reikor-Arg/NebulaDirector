// SPDX-License-Identifier: GPL-3.0-or-later
using System.Drawing;
using NebulaDirector.App;
using NebulaDirector.App.Estado;
using NebulaDirector.App.Ventana;
using NebulaDirector.Core;
using NebulaDirector.Core.Clone;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Health;
using NebulaDirector.Core.Native;

namespace NebulaDirector.Tests.App;

/// <summary>Formato de números y tamaños, idioma de los hallazgos de salud, temperatura sin dato y tamaño de la ventana.</summary>
[Collection("Textos")]
public class FormatoYPantallaTests
{
    private const long MiB = 1024L * 1024, GiB = 1024 * MiB;

    private static void ConIdioma(string idioma, Action a)
    {
        try { Textos.Establecer(idioma); a(); }
        finally { Textos.Establecer("es"); }
    }

    [Fact]
    public void UnSoloFormateadorDeTamanosYNumerosConLaCulturaDelIdioma()
    {
        ConIdioma("es", () =>
        {
            Assert.Equal("11,98 GB", Formato.Bytes((long)(11.98 * GiB)));
            Assert.Equal("16 MB", Formato.Bytes(16 * MiB));
            Assert.Equal("512 B", Formato.Bytes(512));
            Assert.Equal("12.288", Formato.Numero(12288));
            Assert.Equal("42,5", Formato.Decimal1(42.5));
            Assert.Equal("1,5 GB", ClonePlanner.Fmt(GiB + GiB / 2));   // los planes de Core usan el mismo formateador
        });
        ConIdioma("en", () =>
        {
            Assert.Equal("11.98 GB", Formato.Bytes((long)(11.98 * GiB)));
            Assert.Equal("12,288", Formato.Numero(12288));
            Assert.Equal("42.5", Formato.Decimal1(42.5));
            Assert.Equal("1.5 GB", ClonePlanner.Fmt(GiB + GiB / 2));
        });
    }

    [Fact]
    public void LosTamanosSeMuestranComoWindowsBase1024ConEtiquetasKbMbGb()
    {
        var es = new System.Globalization.CultureInfo("es-AR");
        Assert.Equal("465,76 GB", ByteFormat.Format(500_107_862_016L, es));   // un disco de "500 GB" comerciales (500.107.862.016 bytes)
        Assert.Equal("931,32 GB", ByteFormat.Format(1_000_000_000_000L, es));
        Assert.Equal("1 KB", ByteFormat.Format(1024));
        Assert.Equal("1023 B", ByteFormat.Format(1023));
        Assert.Equal("2 TB", ByteFormat.Format(2L * 1024 * 1024 * 1024 * 1024));
    }

    [Fact]
    public void ElPlanDeCrearNoMuestraEtiquetaVaciaNiOffsetEnBytes()
    {
        var discos = new DiscosDeEjemplo().Read();
        var d = discos.Single(x => x.Disk.Number == 1);
        var hueco = d.Unallocated.OrderByDescending(u => u.Length).First();
        var layout = new LayoutFijo(discos);
        foreach (var idioma in new[] { "es", "en" })
            ConIdioma(idioma, () =>
            {
                var planner = new DiskOpsPlanner(layout, (k, a) => Textos.T(k, a), WindowsEditionKind.Professional, null);
                var plan = planner.Plan(new CreatePartition(d.Disk, hueco.Offset, 10 * GiB, VolumeFileSystem.Ntfs, null, 'T'));
                var texto = string.Join("\n", plan.Steps);
                Assert.DoesNotContain("\"\"", texto);
                Assert.DoesNotContain(hueco.Offset.ToString(), texto);
                Assert.Contains("GB", texto);
                Assert.DoesNotContain("!", texto);
                var conEtiqueta = planner.Plan(new CreatePartition(d.Disk, hueco.Offset, 10 * GiB, VolumeFileSystem.Ntfs, "Datos", 'T'));
                Assert.Contains("\"Datos\"", string.Join("\n", conEtiqueta.Steps));
            });
    }

    private sealed class LayoutFijo : IDiskLayout
    {
        private readonly IReadOnlyList<DiskView> _d;
        public LayoutFijo(IReadOnlyList<DiskView> d) => _d = d;
        public IReadOnlyList<DiskView> Read() => _d;
    }

    // ---- hallazgos de salud: Core devuelve códigos, la App los traduce ----

    private static SmartData Datos() => new()
    {
        WmiHealthStatus = "Unhealthy", PredictFailure = true, NvmeCriticalWarning = 4, NvmeMediaErrors = 2, Pending = 3, Uncorrectable = 1,
        ReportedUncorrectable = 5, ReadErrorsUncorrected = 6, WriteErrorsUncorrected = 7, Reallocated = 8, WearPercent = 95,
        TemperatureC = 41, PowerOnHours = 12345,
    };

    private static readonly string[] MarcasEspanol = { "Desgaste", "Temperatura", "Hay ", "sectores", "Sin problemas", "Horas encendido", "El disco", "advertencia", "errores" };

    private static IEnumerable<string> TextosDe(SmartData d) => SmartClassifier.Classify(d).Findings.Select(Operaciones.TextoHallazgo);

    [Fact]
    public void LosHallazgosDeSaludSalenEnElIdiomaElegidoSinMezclar()
    {
        var sano = new SmartData { WmiHealthStatus = "Healthy", WearPercent = 0, TemperatureC = 36 };
        ConIdioma("en", () =>
        {
            foreach (var t in TextosDe(Datos()).Concat(TextosDe(sano)).Concat(TextosDe(new SmartData())))
            {
                Assert.DoesNotContain("!", t);
                Assert.DoesNotContain(MarcasEspanol, m => t.Contains(m, StringComparison.Ordinal));
            }
            Assert.Contains("No problems detected.", TextosDe(sano));
            Assert.Contains("Wear at 95 %: the disk is close to the end of its life.", TextosDe(Datos()));
            Assert.Contains("12,345", string.Join(" ", TextosDe(Datos())));
        });
        ConIdioma("es", () =>
        {
            foreach (var t in TextosDe(Datos()).Concat(TextosDe(sano)).Concat(TextosDe(new SmartData())))
            {
                Assert.DoesNotContain("!", t);
                Assert.DoesNotContain("Wear", t);
                Assert.DoesNotContain("Temperature", t);
                Assert.DoesNotContain("sectors", t);
                Assert.DoesNotContain("Power-on", t);
            }
            Assert.Contains("Sin problemas detectados.", TextosDe(sano));
            Assert.Contains("Desgaste: 0 %.", TextosDe(sano));
        });
    }

    [Fact]
    public void TodosLosCodigosDeHallazgoTienenTextoEnLosDosIdiomas()
    {
        var codigos = typeof(HealthFindingCodes).GetFields().Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!).Where(c => c != HealthFindingCodes.Error);
        foreach (var idioma in new[] { "es", "en" })
            ConIdioma(idioma, () =>
            {
                foreach (var c in codigos)
                    Assert.DoesNotContain("!", Operaciones.TextoHallazgo(new HealthFinding(c, 1L, 2L)));
            });
    }

    [Fact]
    public void SinSensorLaTemperaturaEsSinDatoYNoCuentaComoBuena()
    {
        Assert.Null(HealthCollector.ValidTemperature(0));
        Assert.Null(HealthCollector.ValidTemperature(-5));
        Assert.Equal(36, HealthCollector.ValidTemperature(36));

        var snap = new HealthSnapshot { Model = "Virtual", BusType = 11 };
        snap.Data.WmiHealthStatus = "Healthy"; snap.Data.WearPercent = 0;
        snap.Data.TemperatureC = HealthCollector.ValidTemperature(0);
        var det = new HealthInspector("en").Build(0, snap);
        Assert.Null(det.TemperatureCelsius);
        Assert.DoesNotContain(det.Summary.Findings, f => f.Code == HealthFindingCodes.Temperature);

        ConIdioma("en", () =>
        {
            var m = ModeloSalud.Crear(det);
            Assert.Null(m.Temperatura);
            Assert.Equal(HealthStatus.Unknown, m.EstadoTemperatura);
            Assert.Equal("Temperature: no data", string.Join("\n", NebulaDirector.App.Consola.Comandos.Salud.TablaCompleta(det)).Split('\n').Single(l => l.StartsWith("Temperature")));
        });
    }

    // ---- acciones con un disco sin inicializar ----

    [Fact]
    public void ElEspacioSinAsignarDeUnDiscoRawPermiteInicializarYExplicaPorQueNoSeCrea()
    {
        var discos = new DiscosDeEjemplo().Read();
        var raw = discos.Single(d => d.Disk.Number == 4);
        Assert.NotEmpty(raw.Unallocated);
        var e = new EstadoDiscos();
        e.Cargar(discos);
        e.Seleccionar(new ElementoRef(4, null, raw.Unallocated[0].Offset));
        var acciones = AccionesDisponibles.Para(e.Seleccion);
        Assert.NotNull(e.Seleccion.Libre);
        Assert.True(acciones.Single(a => a.Id == AccionId.DiscoInicializar).Habilitada);
        Assert.Equal(Motivo.SinInicializar, acciones.Single(a => a.Id == AccionId.ParticionCrear).NoDisponible);
        foreach (var idioma in new[] { "es", "en" })
            ConIdioma(idioma, () => Assert.DoesNotContain("!", Textos.T("ui.motivo.sininicializar")));
    }

    // ---- ventana en pantallas chicas ----

    [Theory]
    [InlineData(1024, 728)]
    [InlineData(1366, 728)]
    [InlineData(800, 560)]
    [InlineData(1920, 1040)]
    public void LaVentanaNuncaEsMasGrandeQueElAreaDeTrabajoYQuedaCentrada(int ancho, int alto)
    {
        var area = new Rectangle(0, 0, ancho, alto);
        var (limites, minimo) = VentanaPrincipal.AjustarAlArea(new Size(1296, 819), new Size(916, 639), area);
        Assert.True(limites.Width <= ancho && limites.Height <= alto);
        Assert.True(area.Contains(limites));
        Assert.True(minimo.Width <= limites.Width && minimo.Height <= limites.Height);
        Assert.Equal((ancho - limites.Width) / 2, limites.X);
        Assert.Equal((alto - limites.Height) / 2, limites.Y);
    }

    [Fact]
    public void ElAreaConOrigenDistintoDeCeroSeRespeta()
    {
        var area = new Rectangle(1920, 40, 1024, 728);   // segundo monitor con la barra de tareas arriba
        var (limites, _) = VentanaPrincipal.AjustarAlArea(new Size(1296, 819), new Size(916, 639), area);
        Assert.Equal(area, limites);
    }
}
