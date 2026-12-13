// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App;
using NebulaDirector.App.Consola.Comandos;
using NebulaDirector.App.Estado;
using NebulaDirector.App.Ventana;
using NebulaDirector.App.Ventana.DialogosOp;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Zfs;
using NebulaDirector.Tests.Clone;

namespace NebulaDirector.Tests
{
/// <summary>Layout armado desde los discos de un enumerador de prueba (todas las particiones básicas y sin marcas).</summary>
internal sealed class LayoutDeEnumerador : IDiskLayout
{
    private readonly IDiskEnumerator _discos;
    private readonly Func<DiskInfo, PartitionInfo, (PartitionKind, LayoutMarks)>? _marcas;
    public LayoutDeEnumerador(IDiskEnumerator discos, Func<DiskInfo, PartitionInfo, (PartitionKind, LayoutMarks)>? marcas = null) { _discos = discos; _marcas = marcas; }

    public IReadOnlyList<DiskView> Read() => _discos.GetDisks().Select(d => new DiskView(d,
        d.Partitions.Select(p => { var (k, m) = _marcas?.Invoke(d, p) ?? (PartitionKind.Basic, LayoutMarks.None); return new PartitionView(p, k, m); }).ToList(),
        Array.Empty<UnallocatedSpace>(), LayoutMarks.None)).ToList();
}

}

namespace NebulaDirector.Tests.App
{
[Collection("Textos")]
public class SeleccionYCancelarTests
{
    private static IReadOnlyList<DiskView> Discos() => new DiscosDeEjemplo().Read();

    /// <summary>Borra la partición <paramref name="borrada"/> del disco y renumera las siguientes, como hace Windows.</summary>
    private static IReadOnlyList<DiskView> SinParticion(IReadOnlyList<DiskView> discos, int disco, int borrada) =>
        discos.Select(d => d.Disk.Number != disco ? d : d with
        {
            Partitions = d.Partitions.Where(p => p.Info.Number != borrada)
                .Select(p => p.Info.Number > borrada ? p with { Info = p.Info with { Number = p.Info.Number - 1 } } : p).ToList(),
        }).ToList();

    // ---- 1. la selección va por identidad ----

    [Fact]
    public void AlBorrarLaParticionLaVecinaRenumeradaNoQuedaSeleccionada()
    {
        var e = new EstadoDiscos();
        e.Cargar(Discos());
        e.Seleccionar(new ElementoRef(1, 3));                 // la 3 (E:, BitLocker)
        e.Cargar(SinParticion(Discos(), 1, 3));               // se borra la 3: la 4 pasa a ser la 3
        Assert.Equal(new ElementoRef(1), e.Elegido);
        Assert.Null(e.Seleccion.Particion);
        Assert.Equal(1, e.Seleccion.Disco!.Disk.Number);
    }

    [Fact]
    public void SiSeBorraUnaAnteriorLaSeleccionSigueALaMismaParticionConSuNumeroNuevo()
    {
        var e = new EstadoDiscos();
        e.Cargar(Discos());
        e.Seleccionar(new ElementoRef(1, 4));                 // F: Proyectos
        e.Cargar(SinParticion(Discos(), 1, 3));               // se borra la 3: la 4 pasa a ser la 3
        Assert.Equal(new ElementoRef(1, 3), e.Elegido);
        Assert.Equal("F", e.Seleccion.Particion!.Info.DriveLetter);
    }

    [Fact]
    public void LasParticionesMbrSeIdentificanPorPosicion()
    {
        var e = new EstadoDiscos();
        e.Cargar(Discos());
        e.Seleccionar(new ElementoRef(0, 3));                 // D: (MBR, sin GUID)
        e.Cargar(SinParticion(Discos(), 0, 1));               // se borra la 1: la 3 pasa a ser la 2
        Assert.Equal(new ElementoRef(0, 2), e.Elegido);
        Assert.Equal("D", e.Seleccion.Particion!.Info.DriveLetter);
    }

    [Fact]
    public void SiElDiscoCambiaDeNumeroLaSeleccionLoSigue()
    {
        var e = new EstadoDiscos();
        e.Cargar(Discos());
        e.Seleccionar(new ElementoRef(1, 4));
        // El disco 1 pasa a ser el 7 (se conectó otro y Windows renumeró).
        var nuevos = Discos().Select(d => d.Disk.Number != 1 ? d : d with { Disk = d.Disk with { Number = 7 } }).ToList();
        e.Cargar(nuevos);
        Assert.Equal(new ElementoRef(7, 4), e.Elegido);
        Assert.Equal("F", e.Seleccion.Particion!.Info.DriveLetter);
    }

    [Fact]
    public void UnDiscoDistintoConElNumeroDelElegidoNoQuedaSeleccionado()
    {
        var e = new EstadoDiscos();
        e.Cargar(Discos());
        e.Seleccionar(new ElementoRef(3));                    // el pendrive
        var otro = Discos().Where(d => d.Disk.Number != 3).Concat(new[]
        {
            Discos().Single(d => d.Disk.Number == 3) with { Disk = Discos().Single(d => d.Disk.Number == 3).Disk with { Serial = "OTRO", UniqueId = "OTRO-UID" } },
        }).ToList();
        e.Cargar(otro);
        Assert.Null(e.Elegido);
    }

    [Fact]
    public void SiEstabaElegidoUnHuecoQuePasaAOtroOffsetQuedaElDisco()
    {
        var e = new EstadoDiscos();
        e.Cargar(Discos());
        var libre = Discos().Single(d => d.Disk.Number == 1).Unallocated[0];
        e.Seleccionar(new ElementoRef(1, null, libre.Offset));
        e.Cargar(Discos());
        Assert.Equal(new ElementoRef(1, null, libre.Offset), e.Elegido);
        e.Cargar(Discos().Select(d => d.Disk.Number != 1 ? d : d with { Unallocated = Array.Empty<UnallocatedSpace>() }).ToList());
        Assert.Equal(new ElementoRef(1), e.Elegido);
    }

    [Fact]
    public void RevalidarComparaIdentidadNumeroPosicionYLetra()
    {
        var originales = Discos();
        var d1 = originales.Single(d => d.Disk.Number == 1);
        var f = d1.Partitions.Single(p => p.Info.Number == 4).Info;
        Assert.Null(Identidad.Revalidar(Discos(), d1.Disk, f));
        Assert.Null(Identidad.Revalidar(Discos(), d1.Disk));

        // otro número para el mismo disco
        var renumerado = Discos().Select(d => d.Disk.Number != 1 ? d : d with { Disk = d.Disk with { Number = 9 } }).ToList();
        Assert.Equal("ui.reval.disco", Identidad.Revalidar(renumerado, d1.Disk, f));
        // el disco ya no está
        Assert.Equal("ui.reval.disco", Identidad.Revalidar(Discos().Where(d => d.Disk.Number != 1).ToList(), d1.Disk, f));
        // la partición se borró y la vecina tomó su número
        Assert.Equal("ui.reval.particion", Identidad.Revalidar(SinParticion(Discos(), 1, 3), d1.Disk, d1.Partitions.Single(p => p.Info.Number == 3).Info));
        // otra letra
        var otraLetra = Discos().Select(d => d.Disk.Number != 1 ? d : d with
        {
            Partitions = d.Partitions.Select(p => p.Info.Number == 4 ? p with { Info = p.Info with { DriveLetter = "X" } } : p).ToList(),
        }).ToList();
        Assert.Equal("ui.reval.letra", Identidad.Revalidar(otraLetra, d1.Disk, f));
    }

    private sealed class ChkFalso : IVolumeCheck
    {
        public int Corridas { get; private set; }
        public Task<VolumeCheckResult> RunAsync(PartitionRef partition, VolumeCheckMode mode, IProgressSink progress, CancellationToken ct)
        {
            Corridas++;
            return Task.FromResult(new VolumeCheckResult(0, "Windows ha analizado el sistema de archivos y no ha encontrado problemas."));
        }
    }

    [Fact]
    public async Task ElChequeoNoCorreSiElLayoutCambioNiAlPlanearNiAlAplicar()
    {
        var d1 = Discos().Single(d => d.Disk.Number == 1);
        var p = d1.Partitions.Single(x => x.Info.Number == 4);
        var r = Pedidos.Ref(d1, p);
        var chk = new ChkFalso();
        string? motivo = null;
        var op = new OperacionChequeo(chk, r, VolumeCheckMode.Fix, "F:", false, null, "x", () => motivo);

        await op.PlanearAsync();                                // sigue igual: planea
        Assert.True((await op.AplicarAsync(new ProgresoNulo(), CancellationToken.None)).Ok);
        Assert.Equal(1, chk.Corridas);

        motivo = "cambió";
        await Assert.ThrowsAsync<InvalidOperationException>(() => op.PlanearAsync());
        var res = await op.AplicarAsync(new ProgresoNulo(), CancellationToken.None);
        Assert.False(res.Ok);
        Assert.Equal("cambió", res.Texto);
        Assert.Equal(1, chk.Corridas);                          // no se lanzó chkdsk
    }

    [Fact]
    public void ElDialogoDeVerificarRevalidaContraElLayoutActual()
    {
        var cambiado = SinParticion(Discos(), 1, 4);
        var layout = new LayoutFijo(Discos());
        var (disco, part) = (Discos().Single(d => d.Disk.Number == 1), Discos().Single(d => d.Disk.Number == 1).Partitions.Single(p => p.Info.Number == 4));
        Func<string?> revalidar = () => Identidad.Revalidar(layout.Read(), disco.Disk, part.Info) is { } k ? k : null;
        Assert.Null(revalidar());
        layout.Actual = cambiado;
        Assert.Equal("ui.reval.particion", revalidar());
    }

    private sealed class LayoutFijo : IDiskLayout
    {
        public IReadOnlyList<DiskView> Actual { get; set; }
        public LayoutFijo(IReadOnlyList<DiskView> d) { Actual = d; }
        public IReadOnlyList<DiskView> Read() => Actual;
    }

    // ---- 2. confirmaciones como la consola ----

    [Fact]
    public void BorrarTodoElDiscoYLasOperacionesDeParticionPidenLaSerieDelDisco()
    {
        var d1 = Discos().Single(d => d.Disk.Number == 1);
        var part = Pedidos.Ref(d1, d1.Partitions.Single(p => p.Info.Number == 4));
        var pedidos = new DiskOpRequest[]
        {
            Pedidos.Limpiar(d1.Disk), Pedidos.Eliminar(part), new InitializeDisk(d1.Disk, PartitionStyleKind.Gpt), new ConvertStyle(d1.Disk, PartitionStyleKind.Mbr),
            new FormatPartition(part, VolumeFileSystem.Ntfs, null), new ResizePartition(part, 1 << 30), new ChangeLetter(part, 'Q'),
            new ChangeLabel(part, "x"), new SetActive(part), new CreatePartition(d1.Disk, 1 << 20, 1 << 30),
        };
        foreach (var pedido in pedidos)
        {
            var op = new OperacionDisco(new IDiskOpsFalso(), pedido);
            Assert.IsAssignableFrom<IConfirmaSeries>(op);
            Assert.Equal(new[] { 1 }, op.DiscosAConfirmar.Select(d => d.Number));
        }
    }

    [Fact]
    public void LaVentanaPideLaSerieDeUnPlanDestructivoDeDisco()
    {
        var d1 = Discos().Single(d => d.Disk.Number == 1);
        var plan = new PlanVista("Borrar todo", new[] { "paso" }, Array.Empty<string>(), true);
        var op = new OperacionDisco(new IDiskOpsFalso(), Pedidos.Limpiar(d1.Disk));
        var series = SeriesPedidas(() => new OpLimpiar(new Servicios(null!, null!, null!, null!, null!), d1), plan, op);
        Assert.Equal(1, series);
        var sinSerie = SeriesPedidas(() => new OpLimpiar(new Servicios(null!, null!, null!, null!, null!), d1),
            plan with { Destructivo = false }, op);
        Assert.Equal(0, sinSerie);
    }

    /// <summary>Cuántos campos de serie arma el diálogo en la página del plan (sin mostrar la ventana).</summary>
    private static int SeriesPedidas(Func<DialogoOp> fabrica, PlanVista plan, IOperacionUi op)
    {
        int n = 0;
        var t = new Thread(() =>
        {
            using var f = fabrica();
            f.MostrarPlanDePrueba(plan, op);
            n = f.SeriesPedidasParaPrueba;
        });
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
        return n;
    }

    [Fact]
    public void DestruirUnPoolResuelveLosDiscosDeSusVdevsYSiNoSabeNoSigue()
    {
        var d1 = Discos().Single(d => d.Disk.Number == 1).Disk;
        var d2 = Discos().Single(d => d.Disk.Number == 2).Disk;
        var todos = new[] { d1, d2 };
        var ok = DiscosDePool.Resolver(new[] { @"\\?\Harddisk2Partition1", @"Harddisk1Partition4", "Harddisk2Partition2" }, todos, out var desc);
        Assert.Null(desc);
        Assert.Equal(new[] { 2, 1 }, ok!.Select(d => d.Number));
        var mal = DiscosDePool.Resolver(new[] { "Harddisk1Partition4", "raro" }, todos, out var d);
        Assert.Null(mal);
        Assert.Equal("raro", d);
        Assert.Null(DiscosDePool.Resolver(new[] { "Harddisk9Partition1" }, todos, out _));
    }

    [Fact]
    public async Task LaOperacionDeDestruirPideLaSerieDeLosDiscosQueSeLePasan()
    {
        var d2 = Discos().Single(d => d.Disk.Number == 2).Disk;
        var op = new OperacionZfsPool(new FakeZfsMinimo(), AccionPoolZfs.Destruir, "tank", new[] { "Harddisk2Partition1" }, new[] { d2 });
        Assert.Equal(new[] { 2 }, op.DiscosAConfirmar.Select(d => d.Number));
        Assert.True((await op.PlanearAsync()).Destructivo);
    }

    private sealed class FakeZfsMinimo : IZfs
    {
        public IReadOnlyList<ZpoolInfo> ListPools() => Array.Empty<ZpoolInfo>();
        public Task CreateAsync(ZpoolSpec spec, CancellationToken ct) => Task.CompletedTask;
        public Task AddAsync(string pool, VdevTarget target, CancellationToken ct) => Task.CompletedTask;
        public Task RemoveAsync(string pool, VdevTarget target, CancellationToken ct) => Task.CompletedTask;
        public Task OnlineExpandAsync(string pool, VdevTarget target, CancellationToken ct) => Task.CompletedTask;
        public Task ScrubAsync(string pool, IProgressSink progress, CancellationToken ct) => Task.CompletedTask;
        public Task ExportAsync(string pool, CancellationToken ct) => Task.CompletedTask;
        public Task ImportAsync(string pool, CancellationToken ct) => Task.CompletedTask;
        public Task DestroyAsync(string pool, CancellationToken ct) => Task.CompletedTask;
    }

    // ---- 3. cancelar ----

    /// <summary>Operación larga (de la familia ZFS / RAID / Conversión, que se puede cancelar) que espera hasta que la liberan o la cancelan.</summary>
    private sealed class OpRaidEspera : OperacionRaidBase
    {
        public TaskCompletionSource Inicio { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Liberar { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Cancelada { get; private set; }
        public override Task<PlanVista> PlanearAsync() => Task.FromResult(new PlanVista("r", new[] { "p" }, Array.Empty<string>(), false));
        protected override async Task<ResultadoOp> EjecutarAsync(IProgressSink progreso, CancellationToken ct)
        {
            Inicio.TrySetResult();
            await Task.WhenAny(Liberar.Task, Task.Delay(Timeout.Infinite, ct));
            if (ct.IsCancellationRequested) { Cancelada = true; ct.ThrowIfCancellationRequested(); }
            return Ok("listo");
        }
    }

    /// <summary>Operación corta de disco: no es de las que se cancelan desde el diálogo.</summary>
    private sealed class OpCorta : IOperacionUi
    {
        public TaskCompletionSource Inicio { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Liberar { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<PlanVista> PlanearAsync() => Task.FromResult(new PlanVista("r", new[] { "p" }, Array.Empty<string>(), false));
        public async Task<ResultadoOp> AplicarAsync(IProgressSink progreso, CancellationToken ct) { Inicio.TrySetResult(); await Liberar.Task; return new ResultadoOp(true, "listo"); }
    }

    private sealed class DialogoFalso : DialogoOp
    {
        private readonly IOperacionUi _op;
        public DialogoFalso(IOperacionUi op) : base(new Servicios(null!, null!, null!, null!, null!), "ui.op.verificar.titulo", "", null, 400) { _op = op; Montar(null); }
        protected override IOperacionUi Armar() => _op;
    }

    private static void EnSta(Action a)
    {
        Exception? error = null;
        var t = new Thread(() => { try { a(); } catch (Exception e) { error = e; } });
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
        if (error is not null) throw new InvalidOperationException("Falló en el hilo de la ventana", error);
    }

    private static void Bombear(Task tarea)
    {
        var hasta = DateTime.UtcNow.AddSeconds(15);
        while (!tarea.IsCompleted && DateTime.UtcNow < hasta) { System.Windows.Forms.Application.DoEvents(); Thread.Sleep(10); }
        Assert.True(tarea.IsCompleted);
    }

    private static readonly PlanVista PlanSimple = new("r", new[] { "p" }, Array.Empty<string>(), false);

    [Fact]
    public void CancelarEnElDialogoLlegaALaOperacionPorSuToken()
    {
        var op = new OpRaidEspera();
        ResultadoOp? fin = null; bool disponibleAntes = false, disponibleDespues = true;
        EnSta(() =>
        {
            Dialogos.ConfirmarCancelarPrueba = _ => true;
            try
            {
                using var f = new DialogoFalso(op);
                f.MostrarPlanDePrueba(PlanSimple, op);
                var tarea = f.AplicarParaPrueba();
                Assert.True(op.Inicio.Task.Wait(TimeSpan.FromSeconds(10)));
                disponibleAntes = f.CancelarDisponible;
                f.PedirCancelar();
                disponibleDespues = f.CancelarDisponible;      // ya se pidió: no se puede pedir dos veces
                Bombear(tarea);
                fin = f.Resultado;
            }
            finally { Dialogos.ConfirmarCancelarPrueba = null; }
        });
        Assert.True(disponibleAntes);
        Assert.False(disponibleDespues);
        Assert.True(op.Cancelada);
        Assert.False(fin!.Ok);
        Assert.Equal(Textos.T("fin.cancelado"), fin.Texto);
    }

    [Fact]
    public void SiSeRespondeQueNoLaOperacionSigueYNoSeCancela()
    {
        var op = new OpRaidEspera();
        string? preguntado = null; bool sigue = false; ResultadoOp? fin = null;
        EnSta(() =>
        {
            Dialogos.ConfirmarCancelarPrueba = t => { preguntado = t; return false; };
            try
            {
                using var f = new DialogoFalso(op);
                f.MostrarPlanDePrueba(PlanSimple, op);
                var tarea = f.AplicarParaPrueba();
                Assert.True(op.Inicio.Task.Wait(TimeSpan.FromSeconds(10)));
                f.PedirCancelar();
                sigue = f.CancelarDisponible && !tarea.IsCompleted;
                op.Liberar.TrySetResult();
                Bombear(tarea);
                fin = f.Resultado;
            }
            finally { Dialogos.ConfirmarCancelarPrueba = null; }
        });
        Assert.Equal(Textos.T("ui.dlg.cancelar.confirma"), preguntado);
        Assert.True(sigue);
        Assert.False(op.Cancelada);
        Assert.True(fin!.Ok);
    }

    [Fact]
    public void LasOperacionesCortasDeDiscoNoOfrecenCancelar()
    {
        var op = new OpCorta();
        bool visible = true;
        EnSta(() =>
        {
            using var f = new DialogoFalso(op);
            f.MostrarPlanDePrueba(PlanSimple, op);
            var tarea = f.AplicarParaPrueba();
            Assert.True(op.Inicio.Task.Wait(TimeSpan.FromSeconds(10)));
            visible = f.CancelarDisponible;
            op.Liberar.TrySetResult();
            Bombear(tarea);
        });
        Assert.False(visible);
    }

    [Fact]
    public void LaConversionExplicaQueDespuesDeBorrarElOriginalNoSeRevierte()
    {
        string? preguntado = null;
        EnSta(() =>
        {
            Dialogos.ConfirmarCancelarPrueba = t => { preguntado = t; return false; };
            try
            {
                var s = new Servicios(null!, null!, null!, null!, null!);
                using var f = new NebulaDirector.App.Ventana.Asistentes.AsistenteConversion(s, Discos());
                var op = new OpRaidEspera();
                f.MostrarPlanDePrueba(PlanSimple, op);
                var tarea = f.AplicarParaPrueba();
                Assert.True(op.Inicio.Task.Wait(TimeSpan.FromSeconds(10)));
                f.PedirCancelar();
                op.Liberar.TrySetResult();
                Bombear(tarea);
            }
            finally { Dialogos.ConfirmarCancelarPrueba = null; }
        });
        Assert.Equal(Textos.T("ui.dlg.cancelar.conversion"), preguntado);
        Assert.Contains("revierte", preguntado!);
    }

    // ---- 4. zfs create mira las marcas ----

    private static (FakeEnumerator, IDiskLayout) ZfsDiscos(LayoutMarks marcaParticion, PartitionKind tipo = PartitionKind.Basic, LayoutMarks marcaDisco = LayoutMarks.None, bool sistema = false)
    {
        var basic = new Guid("ebd0a0a2-b9e5-4433-87c0-68b6b72699c7");
        var p = new PartitionInfo(2, 16 * CloneFakes.MiB, 10 * CloneFakes.GiB, basic, Guid.NewGuid(), null, false, null, null, null);
        var d = CloneFakes.Disk(1, 20 * CloneFakes.GiB, PartitionStyleKind.Gpt, new[] { p }, serial: "SA", system: sistema);
        var en = new FakeEnumerator(d);
        var layout = new FuncLayout(() => new[] { new DiskView(d, new[] { new PartitionView(p, tipo, marcaParticion) }, Array.Empty<UnallocatedSpace>(), marcaDisco) });
        return (en, layout);
    }

    private sealed class FuncLayout : IDiskLayout
    {
        private readonly Func<IReadOnlyList<DiskView>> _f;
        public FuncLayout(Func<IReadOnlyList<DiskView>> f) { _f = f; }
        public IReadOnlyList<DiskView> Read() => _f();
    }

    private sealed class FakeZfsCrear : IZfs
    {
        public int Creados { get; private set; }
        public IReadOnlyList<ZpoolInfo> ListPools() => Array.Empty<ZpoolInfo>();
        public Task CreateAsync(ZpoolSpec spec, CancellationToken ct) { Creados++; return Task.CompletedTask; }
        public Task AddAsync(string pool, VdevTarget target, CancellationToken ct) => Task.CompletedTask;
        public Task RemoveAsync(string pool, VdevTarget target, CancellationToken ct) => Task.CompletedTask;
        public Task OnlineExpandAsync(string pool, VdevTarget target, CancellationToken ct) => Task.CompletedTask;
        public Task ScrubAsync(string pool, IProgressSink progress, CancellationToken ct) => Task.CompletedTask;
        public Task ExportAsync(string pool, CancellationToken ct) => Task.CompletedTask;
        public Task ImportAsync(string pool, CancellationToken ct) => Task.CompletedTask;
        public Task DestroyAsync(string pool, CancellationToken ct) => Task.CompletedTask;
    }

    private static int Crear(FakeEnumerator en, IDiskLayout layout, FakeZfsCrear z, out string err)
    {
        var c = new ComandoZfsCrear("tank", new[] { (1, 2) }, ZpoolLayout.Stripe, null, "BORRAR", new[] { "SA" });
        var so = new StringWriter(); var se = new StringWriter();
        var r = ZfsCrear.Ejecutar(en, layout, z, () => ZfsInstallState.Installed, c, so, se, default);
        err = se.ToString();
        return r;
    }

    [Theory]
    [InlineData(LayoutMarks.System, PartitionKind.Basic, LayoutMarks.None, "zfs.cli.marca.sistema")]     // pagefile, sistema o arranque de la partición
    [InlineData(LayoutMarks.BitLocker, PartitionKind.Basic, LayoutMarks.None, "zfs.cli.marca.bitlocker")]
    [InlineData(LayoutMarks.ZfsMember, PartitionKind.Basic, LayoutMarks.None, "zfs.cli.marca.zfs")]
    [InlineData(LayoutMarks.PoolMember, PartitionKind.Basic, LayoutMarks.None, "zfs.cli.marca.pool")]
    [InlineData(LayoutMarks.None, PartitionKind.Basic, LayoutMarks.Dynamic, "zfs.cli.marca.dinamico")]
    [InlineData(LayoutMarks.None, PartitionKind.Basic, LayoutMarks.ZfsMember, "zfs.cli.marca.zfs")]
    [InlineData(LayoutMarks.None, PartitionKind.Basic, LayoutMarks.System, "zfs.cli.marca.sistema")]
    [InlineData(LayoutMarks.None, PartitionKind.Efi, LayoutMarks.None, "zfs.cli.marca.reservada")]
    [InlineData(LayoutMarks.None, PartitionKind.Recovery, LayoutMarks.None, "zfs.cli.marca.reservada")]
    public void ZfsCreateRechazaLasParticionesConMarcasYNoCreaNada(LayoutMarks marcaPart, PartitionKind tipo, LayoutMarks marcaDisco, string clave)
    {
        var (en, layout) = ZfsDiscos(marcaPart, tipo, marcaDisco);
        var z = new FakeZfsCrear();
        Assert.Equal(2, Crear(en, layout, z, out var err));
        Assert.Equal(0, z.Creados);
        Assert.Equal(Textos.T(clave, 1, 2), err.Trim());
    }

    [Fact]
    public void ZfsCreateCreaSiLaParticionNoTieneMarcas()
    {
        var (en, layout) = ZfsDiscos(LayoutMarks.None);
        var z = new FakeZfsCrear();
        Assert.Equal(0, Crear(en, layout, z, out _));
        Assert.Equal(1, z.Creados);
    }

    [Fact]
    public void ZfsCreateRechazaSiElLayoutNoTieneLaParticion()
    {
        var (en, _) = ZfsDiscos(LayoutMarks.None);
        var vacio = new FuncLayout(() => Array.Empty<DiskView>());
        var z = new FakeZfsCrear();
        Assert.Equal(2, Crear(en, vacio, z, out _));
        Assert.Equal(0, z.Creados);
    }
}
}
