// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App;
using NebulaDirector.App.Estado;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Surface;
using LogLevel = NebulaDirector.Core.Contracts.LogLevel;

namespace NebulaDirector.Tests.App;

internal sealed class IDiskOpsFalso : IDiskOps
{
    public DiskOpRequest? Pedido { get; private set; }
    public DiskOpPlan? Aplicado { get; private set; }
    public Func<DiskOpRequest, DiskOpPlan> PlanHandler { get; set; } = r => new DiskOpPlan(r, "resumen", new[] { "paso 1" }, new[] { "aviso" }, false);
    public Func<DiskOpPlan, Report> ApplyHandler { get; set; } = p => new Report { Operation = "Op", Source = "s", Destination = "d" };

    public DiskOpPlan Plan(DiskOpRequest request) { Pedido = request; return PlanHandler(request); }
    public Task<Report> ApplyAsync(DiskOpPlan plan, IProgressSink progress, CancellationToken ct) { Aplicado = plan; return Task.FromResult(ApplyHandler(plan)); }
}

internal sealed class ProgresoNulo : IProgressSink
{
    public void Report(ProgressInfo p) { }
    public void Log(LogLevel level, string message) { }
}

[Collection("Textos")]
public class OperacionesUiTests
{
    private static IReadOnlyList<DiskView> Discos() => new DiscosDeEjemplo().Read();
    private static DiskView Disco(int n) => Discos().Single(d => d.Disk.Number == n);

    // ---- rango de tamaño ----

    [Fact]
    public void ElRangoDeUnHuecoVaDeUnMiBATodoElHueco()
    {
        var r = RangoTamano.DeHueco(new UnallocatedSpace(1 << 20, 10L * 1024 * 1024 * 1024));
        Assert.Equal(1, r.MinMiB);
        Assert.Equal(10240, r.MaxMiB);
        Assert.True(r.Valido);
        Assert.Null(r.Error(5000));
        Assert.Equal("ui.val.tamano.menor", r.Error(0));
        Assert.Equal("ui.val.tamano.mayor", r.Error(10241));
    }

    [Fact]
    public void LosLimitesDeWindowsSeRedondeanHaciaAdentro()
    {
        var r = RangoTamano.DeSoportado(100L * 1024 * 1024 + 1, 5000L * 1024 * 1024 + 900);
        Assert.Equal(101, r.MinMiB);
        Assert.Equal(5000, r.MaxMiB);
        Assert.Equal(101, r.Ajustar(3));
        Assert.Equal(5000, r.Ajustar(9999));
    }

    [Fact]
    public void UnRangoSinEspacioNoEsValidoYTodoValorFalla()
    {
        var r = RangoTamano.DeSoportado(2L << 30, 1L << 30);
        Assert.False(r.Valido);
        Assert.Equal("ui.val.sinrango", r.Error(1024));
    }

    [Fact]
    public void ElDeslizadorMapeaLosExtremosYElMedio()
    {
        var r = new RangoTamano(100, 1100);
        Assert.Equal(0, r.Fraccion(100));
        Assert.Equal(1, r.Fraccion(1100));
        Assert.Equal(0.5, r.Fraccion(600), 6);
        Assert.Equal(600, r.DesdeFraccion(0.5));
        Assert.Equal(100, r.DesdeFraccion(-3));
        Assert.Equal(1100, r.DesdeFraccion(7));
    }

    // ---- armado del pedido ----

    [Fact]
    public void CrearArmaElPedidoDesdeElInicioDelHueco()
    {
        var d = Disco(1);
        var libre = new UnallocatedSpace(500L << 20, 8L << 30);
        var p = Pedidos.Crear(d.Disk, libre, 2048, VolumeFileSystem.Ntfs, "  Datos ", 'z');
        Assert.Equal(libre.Offset, p.Offset);
        Assert.Equal(2048L << 20, p.Length);
        Assert.Equal("Datos", p.Label);
        Assert.Equal('z', p.Letter);
        Assert.Equal(VolumeFileSystem.Ntfs, p.Format);
    }

    [Fact]
    public void CrearSinFormatoNoLlevaLetraNiEtiquetaVacia()
    {
        var p = Pedidos.Crear(Disco(1).Disk, new UnallocatedSpace(1 << 20, 4L << 30), 100, null, "  ", 'E');
        Assert.Null(p.Letter);
        Assert.Null(p.Format);
        Assert.Null(p.Label);
    }

    [Fact]
    public void CrearRechazaTamanosFueraDelHuecoYEtiquetasLargas()
    {
        var d = Disco(1).Disk;
        var libre = new UnallocatedSpace(1 << 20, 1L << 30);
        Assert.Throws<ValidacionOp>(() => Pedidos.Crear(d, libre, 1025, VolumeFileSystem.Ntfs, null, null));
        Assert.Throws<ValidacionOp>(() => Pedidos.Crear(d, libre, 0, VolumeFileSystem.Ntfs, null, null));
        Assert.Throws<ValidacionOp>(() => Pedidos.Crear(d, libre, 100, VolumeFileSystem.Fat32, new string('x', 12), null));
        Assert.Throws<ValidacionOp>(() => Pedidos.Crear(d, libre, 100, VolumeFileSystem.Ntfs, "a\"b", null));
        Assert.NotNull(Pedidos.Crear(d, libre, 100, VolumeFileSystem.Fat32, new string('x', 11), null));
    }

    [Fact]
    public void DevDriveEIntegridadSoloSeOfrecenEnReFSYConTamano()
    {
        long g = 1L << 30;
        Assert.True(OpcionesFormato.DevDriveDisponible(VolumeFileSystem.ReFS, 60 * g));
        Assert.False(OpcionesFormato.DevDriveDisponible(VolumeFileSystem.ReFS, 49 * g));
        Assert.False(OpcionesFormato.DevDriveDisponible(VolumeFileSystem.Ntfs, 500 * g));
        Assert.True(OpcionesFormato.IntegridadDisponible(VolumeFileSystem.ReFS));
        Assert.False(OpcionesFormato.IntegridadDisponible(VolumeFileSystem.ExFat));
        Assert.Equal(11, OpcionesFormato.EtiquetaMax(VolumeFileSystem.Fat32));
        Assert.Equal(15, OpcionesFormato.EtiquetaMax("exFAT"));
        Assert.Equal(32, OpcionesFormato.EtiquetaMax("NTFS"));
    }

    [Fact]
    public void FormatearApagaLasOpcionesQueNoCorresponden()
    {
        var d = Disco(1); var part = d.Partitions.Single(p => p.Info.Number == 4);
        var r = Pedidos.Ref(d, part);
        var f1 = Pedidos.Formatear(r, 400L << 30, VolumeFileSystem.Ntfs, "x", true, devDrive: true, integridad: true);
        Assert.False(f1.DevDrive); Assert.False(f1.Integrity);
        var f2 = Pedidos.Formatear(r, 400L << 30, VolumeFileSystem.ReFS, "x", false, devDrive: true, integridad: true);
        Assert.True(f2.DevDrive); Assert.True(f2.Integrity); Assert.False(f2.Quick);
        var f3 = Pedidos.Formatear(r, 10L << 30, VolumeFileSystem.ReFS, "", true, devDrive: true, integridad: false);
        Assert.False(f3.DevDrive); Assert.Null(f3.Label);
    }

    [Fact]
    public void LaReferenciaDeParticionTraeDiscoNumeroOffsetYGuid()
    {
        var d = Disco(1); var p = d.Partitions[2];
        var r = Pedidos.Ref(d, p);
        Assert.Equal(p.Info.Number, r.Number); Assert.Equal(p.Info.Offset, r.Offset); Assert.Equal(p.Info.GptId, r.GptId); Assert.Same(d.Disk, r.Disk);
    }

    [Fact]
    public void RedimensionarRespetaElRangoYLaLetraSeNormaliza()
    {
        var d = Disco(1); var r = Pedidos.Ref(d, d.Partitions[2]);
        var rango = new RangoTamano(1000, 5000);
        Assert.Equal(3000L << 20, Pedidos.Redimensionar(r, 3000, rango).NewLength);
        Assert.Throws<ValidacionOp>(() => Pedidos.Redimensionar(r, 999, rango));
        Assert.Throws<ValidacionOp>(() => Pedidos.Redimensionar(r, 5001, rango));
        Assert.Equal('K', Pedidos.CambiarLetra(r, 'k').NewLetter);
        Assert.Null(Pedidos.CambiarLetra(r, null).NewLetter);
    }

    [Fact]
    public void ConvertirElijeElEstiloContrarioEInicializarNoAceptaRaw()
    {
        Assert.Equal(PartitionStyleKind.Gpt, Pedidos.Convertir(Disco(3).Disk).Target);
        Assert.Equal(PartitionStyleKind.Mbr, Pedidos.Convertir(Disco(1).Disk).Target);
        Assert.Throws<ValidacionOp>(() => Pedidos.Convertir(Disco(4).Disk));
        Assert.Throws<ValidacionOp>(() => Pedidos.Inicializar(Disco(4).Disk, PartitionStyleKind.Raw));
        Assert.Equal(PartitionStyleKind.Gpt, Pedidos.Inicializar(Disco(4).Disk, PartitionStyleKind.Gpt).Style);
    }

    [Fact]
    public void LasLetrasLibresNoIncluyenLasEnUsoSalvoLaActual()
    {
        var libres = Letras.Libres(Discos());
        Assert.DoesNotContain('C', libres); Assert.DoesNotContain('D', libres); Assert.DoesNotContain('H', libres);
        Assert.DoesNotContain('A', libres);
        Assert.Contains('I', libres); Assert.Contains('Z', libres);
        Assert.Contains('H', Letras.Libres(Discos(), 'h'));
    }

    [Fact]
    public void LaConfirmacionEsExactaYDistingueMayusculas()
    {
        Assert.True(Confirmacion.Coincide("BORRAR", "BORRAR"));
        Assert.False(Confirmacion.Coincide("borrar", "BORRAR"));
        Assert.False(Confirmacion.Coincide("BORRAR ", "BORRAR"));
        Assert.False(Confirmacion.Coincide(null, "BORRAR"));
        Assert.True(Confirmacion.Coincide("ERASE", "ERASE"));
    }

    // ---- operaciones con fakes ----

    [Fact]
    public async Task PlanearMuestraElPlanDeIDiskOpsYAplicarUsaEsePlan()
    {
        var ops = new IDiskOpsFalso { PlanHandler = r => new DiskOpPlan(r, "borrar X", new[] { "p1", "p2" }, new[] { "ojo" }, true) };
        var pedido = Pedidos.Limpiar(Disco(1).Disk);
        var op = new OperacionDisco(ops, pedido);
        var plan = await op.PlanearAsync();
        Assert.Same(pedido, ops.Pedido);
        Assert.Equal("borrar X", plan.Resumen);
        Assert.Equal(new[] { "p1", "p2" }, plan.Pasos);
        Assert.True(plan.Destructivo);

        var r = await op.AplicarAsync(new ProgresoNulo(), CancellationToken.None);
        Assert.True(r.Ok);
        Assert.Equal("borrar X", ops.Aplicado!.Summary);
    }

    [Fact]
    public async Task UnPlanQueFallaSeVeComoErrorYNoSeAplica()
    {
        var ops = new IDiskOpsFalso { PlanHandler = _ => throw new InvalidOperationException("no se puede") };
        var op = new OperacionDisco(ops, Pedidos.Limpiar(Disco(1).Disk));
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => op.PlanearAsync());
        Assert.Equal("no se puede", e.Message);
        Assert.Null(ops.Aplicado);
    }

    [Fact]
    public async Task AplicarSinPlanearEsUnError()
    {
        var op = new OperacionDisco(new IDiskOpsFalso(), Pedidos.Limpiar(Disco(1).Disk));
        await Assert.ThrowsAsync<InvalidOperationException>(() => op.AplicarAsync(new ProgresoNulo(), CancellationToken.None));
    }

    [Fact]
    public async Task UnaFallaDelEjecutorOUnaExcepcionDanResultadoNoOk()
    {
        var ops = new IDiskOpsFalso();
        ops.ApplyHandler = _ =>
        {
            var rep = new Report { Operation = "Op", Source = "s", Destination = "d" };
            rep.Add(new ReportEntry("formatear", ReportStatus.Failed, "disco ocupado"));
            return rep;
        };
        var op = new OperacionDisco(ops, Pedidos.Limpiar(Disco(1).Disk));
        await op.PlanearAsync();
        var r = await op.AplicarAsync(new ProgresoNulo(), CancellationToken.None);
        Assert.False(r.Ok);
        Assert.Contains("disco ocupado", r.Texto);

        ops.ApplyHandler = _ => throw new IOException("se cayó");
        var r2 = await op.AplicarAsync(new ProgresoNulo(), CancellationToken.None);
        Assert.False(r2.Ok);
        Assert.Contains("se cayó", r2.Texto);

        ops.ApplyHandler = _ => new Report { Operation = "Op", Source = "s", Destination = "d", Aborted = true, AbortReason = "cancelado" };
        Assert.False((await op.AplicarAsync(new ProgresoNulo(), CancellationToken.None)).Ok);
    }

    [Fact]
    public void UnaOperacionAbortadaMuestraElMotivoUnaSolaVezEnLaVentana()
    {
        var plan = new DiskOpPlan(Pedidos.Limpiar(Disco(1).Disk), "resumen", new[] { "paso" }, Array.Empty<string>(), false);
        var rep = new Report { Operation = "Op", Source = "s", Destination = "d", Aborted = true, AbortReason = "MOTIVO-UNICO" };
        rep.Add(new ReportEntry("resumen", ReportStatus.Failed, "MOTIVO-UNICO"));
        var r = OperacionDisco.Convertir(plan, rep);
        Assert.False(r.Ok);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(r.Texto, "MOTIVO-UNICO"));
    }

    private sealed class ChkFalso : IVolumeCheck
    {
        public VolumeCheckMode? Modo { get; private set; }
        public VolumeCheckResult Resultado { get; set; } = new(0, "Windows ha analizado el sistema de archivos y no ha encontrado problemas.");
        public Task<VolumeCheckResult> RunAsync(PartitionRef partition, VolumeCheckMode mode, IProgressSink progress, CancellationToken ct) { Modo = mode; return Task.FromResult(Resultado); }
    }

    private sealed class InformesFalso : IReportWriter
    {
        public Report? Ultimo { get; private set; }
        public string WriteHtml(Report report, string directory) { Ultimo = report; return Path.Combine(directory, "x.html"); }
    }

    [Fact]
    public async Task ElChequeoNoEsDestructivoYEntregaElInformeYLaSalida()
    {
        var d = Disco(3); var part = d.Partitions[0];
        var chk = new ChkFalso(); var inf = new InformesFalso();
        var op = new OperacionChequeo(chk, Pedidos.Ref(d, part), VolumeCheckMode.SpotFix, "H:", false, inf, @"C:\informes");
        var plan = await op.PlanearAsync();
        Assert.False(plan.Destructivo);
        Assert.Empty(plan.Avisos);
        var r = await op.AplicarAsync(new ProgresoNulo(), CancellationToken.None);
        Assert.Equal(VolumeCheckMode.SpotFix, chk.Modo);
        Assert.NotNull(r.RutaInforme);
        Assert.Equal(chk.Resultado.Output, r.Detalle);
        Assert.NotNull(inf.Ultimo);
    }

    [Fact]
    public async Task CorregirAvisaYSiQuedaPendienteDelReinicioTambien()
    {
        var d = Disco(3);
        var op = new OperacionChequeo(new ChkFalso(), Pedidos.Ref(d, d.Partitions[0]), VolumeCheckMode.Fix, "C:", true, null, "x");
        var plan = await op.PlanearAsync();
        Assert.Equal(2, plan.Avisos.Count);
        Assert.False(plan.Destructivo);
    }

    // ---- grilla de superficie ----

    private static SurfaceBlockState[] Bloques(int n, SurfaceBlockState s) => Enumerable.Repeat(s, n).ToArray();

    [Fact]
    public void CadaCeldaTomaElPeorEstadoDeSusBloques()
    {
        var b = Bloques(100, SurfaceBlockState.Ok);
        b[13] = SurfaceBlockState.Slow; b[57] = SurfaceBlockState.Error; b[58] = SurfaceBlockState.Slow;
        var c = GrillaSuperficie.Agregar(b, 10);
        Assert.Equal(10, c.Length);
        Assert.Equal(SurfaceBlockState.Ok, c[0]);
        Assert.Equal(SurfaceBlockState.Slow, c[1]);
        Assert.Equal(SurfaceBlockState.Error, c[5]);
        Assert.Equal(SurfaceBlockState.Ok, c[9]);
    }

    [Fact]
    public void ConPocosBloquesCadaBloqueEsUnaCeldaYSinNadaNoHayCeldas()
    {
        var c = GrillaSuperficie.Agregar(new[] { SurfaceBlockState.Ok, SurfaceBlockState.Error, SurfaceBlockState.Pending }, 500);
        Assert.Equal(new[] { SurfaceBlockState.Ok, SurfaceBlockState.Error, SurfaceBlockState.Pending }, c);
        Assert.Empty(GrillaSuperficie.Agregar(Array.Empty<SurfaceBlockState>(), 10));
        Assert.Empty(GrillaSuperficie.Agregar(Bloques(5, SurfaceBlockState.Ok), 0));
    }

    [Fact]
    public void ElMapaParcialMarcaLeidosPendientesEIlegibles()
    {
        var c = GrillaSuperficie.Parcial(1000, 400, new long[] { 120, 121, 900 }, 10);
        Assert.Equal(SurfaceBlockState.Ok, c[0]);
        Assert.Equal(SurfaceBlockState.Error, c[1]);   // bloques 100..199
        Assert.Equal(SurfaceBlockState.Ok, c[3]);
        Assert.Equal(SurfaceBlockState.Pending, c[4]);
        Assert.Equal(SurfaceBlockState.Pending, c[8]);
        Assert.Equal(SurfaceBlockState.Error, c[9]);   // un ilegible ya detectado se ve aunque falte leer
    }

    [Fact]
    public void ContarYDimensionesDeLaGrilla()
    {
        var n = GrillaSuperficie.Contar(new[] { SurfaceBlockState.Ok, SurfaceBlockState.Ok, SurfaceBlockState.Slow, SurfaceBlockState.Error, SurfaceBlockState.Pending });
        Assert.Equal(new ConteoBloques(1, 2, 1, 1), n);
        Assert.Equal((10, 5), GrillaSuperficie.Dimensiones(178, 88, 16, 2));
        Assert.Equal((1, 1), GrillaSuperficie.Dimensiones(0, 0, 16, 2));
    }

    [Fact]
    public void LosColoresDeBloqueSonDistintosYLaTemperaturaTieneTresTramos()
    {
        var colores = Enum.GetValues<SurfaceBlockState>().Select(ColoresEstado.Bloque).ToList();
        Assert.Equal(colores.Count, colores.Distinct().Count());
        Assert.Equal(HealthStatus.Ok, ColoresEstado.Temperatura(35));
        Assert.Equal(HealthStatus.Warning, ColoresEstado.Temperatura(50));
        Assert.Equal(HealthStatus.Bad, ColoresEstado.Temperatura(60));
        Assert.Equal(HealthStatus.Unknown, ColoresEstado.Temperatura(null));
        Assert.Equal(4, Enum.GetValues<HealthStatus>().Select(ColoresEstado.Salud).Distinct().Count());
    }

    // ---- sesión de superficie ----

    private sealed class SuperficieFalsa : ISurfaceTest
    {
        public Task<SurfaceResult> RunAsync(DiskInfo disk, IProgressSink progress, CancellationToken ct)
        {
            progress.Report(new ProgressInfo("Prueba de superficie", "x", 5L << 20, 10L << 20, 5, 10, 1e6));
            progress.Log(LogLevel.Warning, $"Bloque ilegible en el byte {2L << 20} (1 sector(es) localizados): error");
            progress.Log(LogLevel.Info, "otro mensaje en el byte 3 que no cuenta");
            var estados = Enumerable.Repeat(SurfaceBlockState.Ok, 10).ToArray();
            estados[2] = SurfaceBlockState.Error;
            return Task.FromResult(new SurfaceResult(new SurfaceMap(1 << 20, estados), 1, 0, true));
        }
    }

    [Fact]
    public async Task LaSesionJuntaElProgresoMarcaLosIlegiblesYGeneraElInforme()
    {
        var inf = new InformesFalso();
        var ses = new SesionSuperficie(new SuperficieFalsa(), inf, @"C:\informes");
        var fin = await ses.EjecutarAsync(Disco(3).Disk, CancellationToken.None);
        Assert.Equal(1, fin.Resultado.BadBlocks);
        Assert.NotNull(fin.RutaInforme);
        Assert.Null(fin.ErrorInforme);
        var parcial = ses.MapaParcial(10);
        Assert.Equal(SurfaceBlockState.Error, parcial[2]);
        Assert.Equal(SurfaceBlockState.Ok, parcial[0]);
        Assert.Equal(SurfaceBlockState.Pending, parcial[8]);
        Assert.Single(inf.Ultimo!.Entries, e => e.Status == ReportStatus.Failed);
    }

    [Fact]
    public async Task UnInformeQueFallaNoTiraAbajoElResultado()
    {
        var inf = new InformeQueFalla();
        var ses = new SesionSuperficie(new SuperficieFalsa(), inf, "x");
        var fin = await ses.EjecutarAsync(Disco(3).Disk, CancellationToken.None);
        Assert.Null(fin.RutaInforme);
        Assert.Equal("sin permiso", fin.ErrorInforme);
        Assert.True(fin.Resultado.Completed);
    }

    private sealed class InformeQueFalla : IReportWriter
    {
        public string WriteHtml(Report report, string directory) => throw new IOException("sin permiso");
    }

    // ---- modelo de salud ----

    [Fact]
    public void ElModeloDeSaludMarcaLosAtributosEnFallaYArmaLosCampos()
    {
        var resumen = new DiskHealth(1, "SSD Prueba", "SN123", HealthStatus.Warning, new[] { new HealthFinding(HealthFindingCodes.ReallocatedSectors, 12L) });
        var d = new HealthDetail(resumen, "SATA", new[]
        {
            new SmartAttribute(0x05, "Reallocated", 90, 90, 36, 12, 0),
            new SmartAttribute(0xC4, "Reallocation events", 20, 20, 36, 5, 0),
            new SmartAttribute(0x09, "Power-on hours", 99, 99, 0, 1234, 0),
        }, null, 41, 1234, 321, 5L << 40, 3L << 40, "FW01");
        var m = ModeloSalud.Crear(d);
        Assert.Equal(HealthStatus.Warning, m.Estado);
        Assert.Equal(3, m.Atributos.Count);
        Assert.Equal(EstadoAtributo.Ok, m.Atributos[0].Estado);
        Assert.Equal(EstadoAtributo.Falla, m.Atributos[1].Estado);
        Assert.Equal(EstadoAtributo.Ok, m.Atributos[2].Estado);   // umbral 0: sin umbral, no falla
        Assert.Equal("C4", m.Atributos[1].Id);
        Assert.Equal(HealthStatus.Ok, m.EstadoTemperatura);
        Assert.Equal(7, m.Campos.Count);   // interfaz, firmware, serie, horas, ciclos, leído, escrito
        Assert.Empty(m.Nvme);
    }

    [Fact]
    public void ElModeloDeSaludNvmeTrae18LineasYSinDatosOpcionalesNoInventaCampos()
    {
        var nvme = new NvmeHealthLog(0, 310, 100, 10, 3, 1000, 2000, 5, 6, 7, 8, 9, 1, 0, 2, 0, 0, new[] { 311, 312 });
        var d = new HealthDetail(new DiskHealth(2, "NVMe", null, HealthStatus.Ok, Array.Empty<HealthFinding>()), "NVMe", Array.Empty<SmartAttribute>(), nvme, 37, null);
        var m = ModeloSalud.Crear(d);
        Assert.Equal(18, m.Nvme.Count);   // crítico, temperatura, 2 sensores y las 14 restantes
        Assert.Single(m.Campos);          // solo la interfaz
        Assert.Empty(m.Atributos);
    }

    [Fact]
    public void LosCuatroEstadosDeSaludTienenTextoPropio()
    {
        try
        {
            Textos.Establecer("es");
            var es = Enum.GetValues<HealthStatus>().Select(ModeloSalud.TextoEstado).ToList();
            Assert.Equal(4, es.Distinct().Count());
            Assert.DoesNotContain(es, t => t.StartsWith('!'));
            Assert.Equal("Bueno", ModeloSalud.TextoEstado(HealthStatus.Ok));
        }
        finally { Textos.Establecer("es"); }
    }
}
