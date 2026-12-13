// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NebulaDirector.App;
using NebulaDirector.App.Estado;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Raid;

namespace NebulaDirector.Tests.App;

[Collection("Textos")]
public class RaidUiTests
{
    private static IReadOnlyList<DiskView> Discos { get; } = DatosRaidUi.Discos();
    private static CandidatoRaid Cand(FamiliaRaid f, int disco, int? part = null) =>
        ReglasRaid.Candidatos(f, Discos).Single(c => c.Disco.Number == disco && c.Particion?.Number == part);

    [Fact]
    public void LosEspaciosUsanDiscosVaciosYMuestranElMotivoDeLosDemas()
    {
        Assert.Equal(MotivoRaid.Sistema, Cand(FamiliaRaid.Espacio, 0).Motivo);
        Assert.Equal(MotivoRaid.ConParticiones, Cand(FamiliaRaid.Espacio, 1).Motivo);
        Assert.Equal(MotivoRaid.Zfs, Cand(FamiliaRaid.Espacio, 2).Motivo);
        Assert.Equal(MotivoRaid.Dinamico, Cand(FamiliaRaid.Espacio, 9).Motivo);
        Assert.True(Cand(FamiliaRaid.Espacio, 4).Habilitado);
        Assert.True(Cand(FamiliaRaid.Dinamico, 5).Habilitado);
        Assert.All(ReglasRaid.Candidatos(FamiliaRaid.Espacio, Discos), c => Assert.Null(c.Particion));
    }

    [Fact]
    public void ZfsUsaParticionesGptYExplicaPorQueNoLasDemas()
    {
        Assert.Equal(MotivoRaid.Sistema, Cand(FamiliaRaid.Zfs, 0, 2).Motivo);
        Assert.Equal(MotivoRaid.BitLocker, Cand(FamiliaRaid.Zfs, 1, 3).Motivo);
        Assert.Equal(MotivoRaid.Reservada, Cand(FamiliaRaid.Zfs, 1, 2).Motivo);
        Assert.Null(Cand(FamiliaRaid.Zfs, 1, 4).Motivo);
        Assert.Equal(MotivoRaid.Zfs, Cand(FamiliaRaid.Zfs, 2, 1).Motivo);
        Assert.Equal(MotivoRaid.SinGpt, Cand(FamiliaRaid.Zfs, 3, 1).Motivo);
        Assert.Null(Cand(FamiliaRaid.Zfs, 7, 1).Motivo);
        Assert.Equal(MotivoRaid.Dinamico, Cand(FamiliaRaid.Zfs, 9, 1).Motivo);
        Assert.DoesNotContain(ReglasRaid.Candidatos(FamiliaRaid.Zfs, Discos), c => c.Particion is null);
    }

    [Theory]
    [InlineData(TipoRaid.ZfsStripe, 1, null)]
    [InlineData(TipoRaid.ZfsMirror, 2, null)]
    [InlineData(TipoRaid.ZfsRaidZ2, 3, null)]
    [InlineData(TipoRaid.ZfsRaidZ3, 4, null)]
    [InlineData(TipoRaid.EspacioParidad, 3, null)]
    [InlineData(TipoRaid.DinamicoEspejo, 2, 2)]
    [InlineData(TipoRaid.DinamicoStripe, 2, null)]
    public void LosMinimosYMaximosSonLosDelMotor(TipoRaid t, int min, int? max)
    {
        Assert.Equal(min, ReglasRaid.Minimo(t));
        Assert.Equal(max, ReglasRaid.Maximo(t));
        Assert.Equal("ui.raid.val.minimo", ReglasRaid.ErrorCantidad(t, min - 1));
        Assert.Null(ReglasRaid.ErrorCantidad(t, min));
        if (max is { } m) Assert.Equal("ui.raid.val.maximo", ReglasRaid.ErrorCantidad(t, m + 1));
    }

    [Fact]
    public void LasFamiliasYLosTiposDelMotorSeCorresponden()
    {
        Assert.Equal(FamiliaRaid.Zfs, ReglasRaid.Familia(TipoRaid.ZfsRaidZ3));
        Assert.Equal(FamiliaRaid.Espacio, ReglasRaid.Familia(TipoRaid.EspacioSimple));
        Assert.Equal(FamiliaRaid.Dinamico, ReglasRaid.Familia(TipoRaid.DinamicoSpan));
        Assert.Equal(ZpoolLayout.RaidZ2, ReglasRaid.LayoutZfs(TipoRaid.ZfsRaidZ2));
        Assert.Equal(ResiliencyKind.Parity, ReglasRaid.Resiliencia(TipoRaid.EspacioParidad));
        Assert.Equal(DynamicVolumeKind.Spanned, ReglasRaid.VolumenDinamico(TipoRaid.DinamicoSpan));
        Assert.DoesNotContain(ReglasRaid.Tipos(false), t => ReglasRaid.Familia(t) == FamiliaRaid.Dinamico);
        Assert.Equal(11, ReglasRaid.Tipos(true).Count);
        Assert.DoesNotContain(TipoRaid.DinamicoRaid5, ReglasRaid.Tipos(true));
        Assert.Contains(TipoRaid.DinamicoRaid5, ReglasRaid.Tipos(true, raid5: true));
        Assert.DoesNotContain(TipoRaid.DinamicoRaid5, ReglasRaid.Tipos(false, raid5: true));
        Assert.Equal(DynamicVolumeKind.Raid5, ReglasRaid.VolumenDinamico(TipoRaid.DinamicoRaid5));
        Assert.Equal(3, ReglasRaid.Minimo(TipoRaid.DinamicoRaid5));
    }

    [Fact]
    public void LaCapacidadUtilDeZfsUsaElMiembroMasChico()
    {
        long[] t = { 100, 100, 50, 100 };
        Assert.Equal(350, ReglasRaid.CapacidadZfs(ZpoolLayout.Stripe, t));
        Assert.Equal(50, ReglasRaid.CapacidadZfs(ZpoolLayout.Mirror, t));
        Assert.Equal(150, ReglasRaid.CapacidadZfs(ZpoolLayout.RaidZ1, t));
        Assert.Equal(100, ReglasRaid.CapacidadZfs(ZpoolLayout.RaidZ2, t));
        Assert.Equal(50, ReglasRaid.CapacidadZfs(ZpoolLayout.RaidZ3, t));
        Assert.Equal(0, ReglasRaid.CapacidadZfs(ZpoolLayout.RaidZ1, Array.Empty<long>()));
    }

    private static IReadOnlyList<CandidatoRaid> Zfs2() => new[] { Cand(FamiliaRaid.Zfs, 7, 1), Cand(FamiliaRaid.Zfs, 8, 1) };

    [Fact]
    public async Task ElPlanDeZfsMuestraCapacidadSeriesYElAvisoBeta()
    {
        var op = new OperacionZfsCrear(new FakeZfs(), "tanque", TipoRaid.ZfsMirror, 'T', Zfs2());
        var plan = await op.PlanearAsync();
        Assert.True(plan.Destructivo);
        Assert.Contains("tanque", plan.Resumen);
        Assert.Contains(Formato.Bytes(465L * (1L << 30) - (2L << 20)), plan.Resumen);
        Assert.Contains(plan.Pasos, p => p.Contains("2217E5D4A1F0")); // la serie de cada disco se ve antes de borrar
        Assert.Contains(plan.Avisos, a => a == Textos.T("ui.raid.aviso.zfs.beta"));
        Assert.Equal(new[] { 7, 8 }, op.DiscosAConfirmar.Select(d => d.Number));
    }

    [Fact]
    public async Task ZfsStripeAvisaQueNoTieneRedundancia()
    {
        var plan = await new OperacionZfsCrear(new FakeZfs(), "x", TipoRaid.ZfsStripe, null, Zfs2()).PlanearAsync();
        Assert.Contains(plan.Avisos, a => a == Textos.T("ui.raid.aviso.sinredundancia"));
    }

    [Fact]
    public async Task CrearUnPoolZfsLlamaAlMotorConLasParticionesPorGuid()
    {
        var zfs = new FakeZfs();
        var miembros = Zfs2();
        var r = await new OperacionZfsCrear(zfs, "tanque", TipoRaid.ZfsRaidZ1, 'T', miembros).AplicarAsync(new ProgresoAcumulado(), CancellationToken.None);
        Assert.True(r.Ok, r.Texto);
        Assert.Equal(ZpoolLayout.RaidZ1, zfs.Creado!.Layout);
        Assert.True(zfs.Creado.Lz4);
        Assert.Equal('T', zfs.Creado.DriveLetter);
        Assert.Equal(miembros.Select(m => m.Particion!.GptId!.Value), zfs.Creado.Targets.Select(x => x.PartitionGptId));
    }

    [Fact]
    public async Task UnErrorDelMotorVuelveComoResultadoFallido()
    {
        var op = new OperacionZfsPool(new FalloZfs(), AccionPoolZfs.Scrub, "tanque");
        var r = await op.AplicarAsync(new ProgresoAcumulado(), CancellationToken.None);
        Assert.False(r.Ok);
        Assert.Contains("boom", r.Texto);
    }

    private sealed class FalloZfs : IZfs
    {
        public IReadOnlyList<ZpoolInfo> ListPools() => Array.Empty<ZpoolInfo>();
        public Task CreateAsync(ZpoolSpec spec, CancellationToken ct) => throw new InvalidOperationException("boom");
        public Task AddAsync(string pool, VdevTarget target, CancellationToken ct) => throw new InvalidOperationException("boom");
        public Task RemoveAsync(string pool, VdevTarget target, CancellationToken ct) => throw new InvalidOperationException("boom");
        public Task OnlineExpandAsync(string pool, VdevTarget target, CancellationToken ct) => throw new InvalidOperationException("boom");
        public Task ScrubAsync(string pool, IProgressSink progress, CancellationToken ct) => throw new InvalidOperationException("boom");
        public Task ExportAsync(string pool, CancellationToken ct) => throw new InvalidOperationException("boom");
        public Task ImportAsync(string pool, CancellationToken ct) => throw new InvalidOperationException("boom");
        public Task DestroyAsync(string pool, CancellationToken ct) => throw new InvalidOperationException("boom");
    }

    [Theory]
    [InlineData(AccionPoolZfs.Scrub, false)]
    [InlineData(AccionPoolZfs.Exportar, false)]
    [InlineData(AccionPoolZfs.Importar, false)]
    [InlineData(AccionPoolZfs.Destruir, true)]
    public async Task SoloDestruirUnPoolBorraYPideSeries(AccionPoolZfs accion, bool borra)
    {
        var zfs = new FakeZfs();
        var disco = Discos.First(d => d.Disk.Number == 7).Disk;
        var op = new OperacionZfsPool(zfs, accion, "tanque", new[] { "Harddisk7Partition1" }, new[] { disco });
        var plan = await op.PlanearAsync();
        Assert.Equal(borra, plan.Destructivo);
        Assert.Equal(borra ? 1 : 0, op.DiscosAConfirmar.Count);
        Assert.True((await op.AplicarAsync(new ProgresoAcumulado(), CancellationToken.None)).Ok);
        Assert.Equal(accion.ToString().ToLowerInvariant().Replace("exportar", "export").Replace("importar", "import").Replace("destruir", "destroy") + " tanque", zfs.Llamadas.Single());
    }

    [Fact]
    public async Task UnEspacioEnEspejoAvisaDelFootprintYSeCreaConLosDiscosElegidos()
    {
        var esp = new FakeEspacios((k, a) => Textos.T(k, a));
        var miembros = new[] { Cand(FamiliaRaid.Espacio, 4), Cand(FamiliaRaid.Espacio, 5) };
        var spec = new SpaceSpec("Fotos", ResiliencyKind.Mirror, null, false, 0, VolumeFileSystem.Ntfs, 'P');
        var op = new OperacionEspacioCrear(esp, spec, miembros);
        var plan = await op.PlanearAsync();
        Assert.Contains(plan.Avisos, a => a.Contains("2,5") || a.Contains("2.5"));
        Assert.Contains(plan.Pasos, p => p.Contains("WX21D9876543"));
        Assert.True(plan.Destructivo);
        Assert.True((await op.AplicarAsync(new ProgresoAcumulado(), CancellationToken.None)).Ok);
        Assert.Equal("Fotos", esp.Creado!.Name);
    }

    [Fact]
    public async Task UnEspacioConMenosDiscosDelMinimoSeRechazaConElTextoDelMotor()
    {
        var esp = new FakeEspacios((k, a) => Textos.T(k, a));
        var op = new OperacionEspacioCrear(esp, new SpaceSpec("X", ResiliencyKind.Parity), new[] { Cand(FamiliaRaid.Espacio, 4), Cand(FamiliaRaid.Espacio, 5) });
        var e = await Assert.ThrowsAsync<InvalidOperationException>(op.PlanearAsync);
        Assert.False(string.IsNullOrWhiteSpace(e.Message));
    }

    [Fact]
    public async Task LosDinamicosNoSeOfreceEnHomeYSePlanificanEnPro()
    {
        var miembros = new[] { Cand(FamiliaRaid.Dinamico, 4), Cand(FamiliaRaid.Dinamico, 5) };
        var home = DatosRaidUi.Servicios(edicion: WindowsEditionKind.Core);
        Assert.False(home.Dinamicos!.Supported(home.Edicion!()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new OperacionDinamicoCrear(home.Dinamicos, DynamicVolumeKind.Striped, WindowsEditionKind.Core, miembros).PlanearAsync());

        var pro = DatosRaidUi.Servicios();
        var fz = (FakeZfs)pro.Zfs!;
        var op = new OperacionDinamicoCrear(pro.Dinamicos!, DynamicVolumeKind.Striped, WindowsEditionKind.Professional, miembros);
        var plan = await op.PlanearAsync();
        Assert.Contains(plan.Avisos, a => a == Textos.T("raid.aviso.stripe.sinredundancia"));
        Assert.True((await op.AplicarAsync(new ProgresoAcumulado(), CancellationToken.None)).Ok);
        Assert.Contains(fz.GuionDinamico!, l => l.StartsWith("create volume stripe"));
    }

    [Fact]
    public async Task BorrarUnEspacioPideLaSerieDeCadaMiembro()
    {
        var pool = new StoragePoolInfo("Fotos", 3L << 40, 1L << 40, new[] { 4, 5 },
            new[] { new VirtualDiskInfo("Fotos", ResiliencyKind.Mirror, 2, 1L << 40, 2_500_000_000_000, false, "Healthy", "OK", 10) },
            new[] { new PoolMemberInfo(4, "Seagate", "ZA1B2C3D", "U4", 2L << 40), new PoolMemberInfo(5, "WD", null, "U5", 2L << 40) });
        var esp = new FakeEspacios((k, a) => Textos.T(k, a));
        var op = new OperacionEspacioBorrar(esp, pool);
        Assert.Equal(new[] { "ZA1B2C3D", "U5" }, op.DiscosAConfirmar.Select(d => SerieDestino_Esperada(d)));
        Assert.True((await op.PlanearAsync()).Destructivo);
        Assert.True((await op.AplicarAsync(new ProgresoAcumulado(), CancellationToken.None)).Ok);
        Assert.Equal("delete Fotos", esp.Llamadas.Single());
    }

    private static string? SerieDestino_Esperada(DiskInfo d) => NebulaDirector.App.Consola.SerieDestino.Esperada(d);

    // ---------- conversión ----------

    private static PartitionRef Ref(int disco, int part)
    {
        var d = Discos.First(x => x.Disk.Number == disco);
        var p = d.Partitions.First(x => x.Info.Number == part);
        return new PartitionRef(d.Disk, part, p.Info.Offset, p.Info.GptId);
    }

    [Fact]
    public void LaConversionSoloOfreceNtfsConLetraYSinMarcas()
    {
        var c = ReglasConversion.Candidatos(Discos);
        MotivoRaid? M(int d, int p) => c.Single(x => x.Disco.Number == d && x.Particion!.Number == p).Motivo;
        Assert.Equal(MotivoRaid.Sistema, M(0, 2));
        Assert.Equal(MotivoRaid.Sistema, M(0, 3));   // D: es NTFS de datos, pero el disco es el de sistema
        Assert.Null(M(10, 1));
        Assert.Equal(MotivoRaid.BitLocker, M(1, 3));
        Assert.Equal(MotivoRaid.NoNtfs, M(1, 4));
        Assert.DoesNotContain(c, x => x.Particion!.Number == 2 && x.Disco.Number == 1);   // MSR/EFI no se listan
    }

    [Fact]
    public void ElDestinoControlaGptYElTamanoDeDevDrive()
    {
        var chica = new PartitionInfo(1, 0, 20L << 30, null, null, null, false, "E", "NTFS", null);
        var grande = chica with { Length = 80L << 30 };
        Assert.Equal("ui.conv.val.zfs.gpt", ReglasConversion.ErrorDestino(ConversionTarget.Zfs, grande, PartitionStyleKind.Mbr));
        Assert.Null(ReglasConversion.ErrorDestino(ConversionTarget.Zfs, chica, PartitionStyleKind.Gpt));
        Assert.Equal("ui.conv.val.devdrive.tamano", ReglasConversion.ErrorDestino(ConversionTarget.DevDrive, chica, PartitionStyleKind.Gpt));
        Assert.Null(ReglasConversion.ErrorDestino(ConversionTarget.DevDrive, grande, PartitionStyleKind.Mbr));
    }

    [Fact]
    public async Task ElPlanDeConversionTraePasosEspacioYLimitaciones()
    {
        var op = new OperacionConversion(new FakeConversion(), null, Ref(1, 3), ConversionTarget.Zfs, DatosRaidUi.NoPregunta);
        var plan = await op.PlanearAsync();
        Assert.False(plan.Destructivo);   // BORRAR y la serie se piden después de copiar y verificar, no al empezar
        Assert.Contains(plan.Avisos, a => a == Textos.T("ui.conv.aviso.confirma"));
        Assert.Contains(plan.Pasos, p => p.StartsWith("1. "));
        Assert.True(plan.Pasos.Count > 8);
        Assert.Contains(plan.Avisos, a => a == Textos.T("ui.conv.lim.zfs.adsdir"));
        Assert.Empty(op.DiscosAConfirmar);

        var dd = await new OperacionConversion(new FakeConversion(), null, Ref(1, 3), ConversionTarget.DevDrive, DatosRaidUi.NoPregunta).PlanearAsync();
        Assert.Contains(dd.Avisos, a => a == Textos.T("ui.conv.aviso.doble"));
    }

    private static OperacionConversion ConRespuesta(FakeConversion conv, (string, string)? respuesta, Action? alPreguntar = null) =>
        new(conv, null, Ref(1, 3), ConversionTarget.Zfs, _ => { alPreguntar?.Invoke(); return Task.FromResult<(string Palabra, string Serie)?>(respuesta); });

    [Fact]
    public async Task LaConversionPideBorrarSoloCuandoElMotorLoPideYConfirmaConLaSerie()
    {
        var conv = new FakeConversion();
        int preguntas = 0;
        var op = ConRespuesta(conv, ("BORRAR", Discos.First(d => d.Disk.Number == 1).Disk.Serial!), () => preguntas++);
        await op.PlanearAsync();
        Assert.Equal(0, preguntas);
        var r = await op.AplicarAsync(new ProgresoAcumulado(), CancellationToken.None);
        Assert.True(r.Ok, r.Texto);
        Assert.Equal(1, preguntas);
        Assert.Equal("fp-1", conv.Confirmacion!.Fingerprint);
    }

    [Fact]
    public async Task LaConversionNoBorraSiLaSerieNoCoincideONoSeConfirma()
    {
        var mala = new FakeConversion();
        var op = ConRespuesta(mala, ("BORRAR", "OTRA-SERIE"));
        await op.PlanearAsync();
        Assert.False((await op.AplicarAsync(new ProgresoAcumulado(), CancellationToken.None)).Ok);
        Assert.Null(mala.Confirmacion);

        var cancelada = new FakeConversion();
        var op2 = ConRespuesta(cancelada, null);
        await op2.PlanearAsync();
        await op2.AplicarAsync(new ProgresoAcumulado(), CancellationToken.None);
        Assert.Null(cancelada.Confirmacion);   // null = el motor revierte
    }

    [Fact]
    public async Task UnaConversionPendienteDeLaMismaParticionSeRetoma()
    {
        var pend = FakeConversion.Armar(Ref(1, 3), ConversionTarget.Zfs);
        var plan = await new OperacionConversion(new FakeConversion { Pendiente = pend }, null, Ref(1, 3), ConversionTarget.Zfs, DatosRaidUi.NoPregunta).PlanearAsync();
        Assert.Contains(plan.Avisos, a => a == Textos.T("ui.conv.aviso.retoma"));
        var otra = await new OperacionConversion(new FakeConversion { Pendiente = pend }, null, Ref(1, 3), ConversionTarget.DevDrive, DatosRaidUi.NoPregunta).PlanearAsync();
        Assert.DoesNotContain(otra.Avisos, a => a == Textos.T("ui.conv.aviso.retoma"));
    }

    // ---------- la vista ----------

    [Fact]
    public void ElModeloLeeLasTresFuentesYArmaSusFilas()
    {
        var fz = new FakeZfs();
        fz.Pools.Add(new ZpoolInfo("tanque", "ONLINE", 900L << 30, 120L << 30, ZpoolLayout.Mirror, new[] { "Harddisk7Partition1", "Harddisk8Partition1" }));
        var fe = new FakeEspacios((k, a) => Textos.T(k, a));
        fe.Pools.Add(new StoragePoolInfo("Fotos", 3L << 40, 1L << 40, new[] { 4, 5 },
            new[] { new VirtualDiskInfo("Fotos", ResiliencyKind.Mirror, 2, 1L << 40, 2_700_000_000_000, false, "Healthy", "OK", 10) }));
        var s = DatosRaidUi.Servicios(fz: fz, fe: fe);
        var m = ModeloZfsRaid.Leer(s, Discos);
        Assert.Equal(ZfsInstallState.Installed, m.Zfs);
        Assert.Single(m.FilasZfs());
        Assert.Equal("tanque", m.FilasZfs()[0][0].Texto);
        Assert.Equal(ColoresEstado.Bueno, m.FilasZfs()[0][1].Color);
        Assert.Equal("Fotos", m.FilasEspacios()[0][1].Texto);
        Assert.Equal(Formato.Bytes(2_700_000_000_000), m.FilasEspacios()[0][5].Texto);
        Assert.Equal(new[] { 9 }, m.Dinamicos.Select(d => d.Disk.Number));
        Assert.Equal("R:", m.FilasDinamicos()[0][2].Texto);
        Assert.True(m.DinamicosSoportados);
    }

    [Fact]
    public void SinOpenZfsInstaladoNoSeLeenPoolsYEnHomeLosDinamicosNoSoportados()
    {
        var fz = new FakeZfs();
        fz.Pools.Add(new ZpoolInfo("x", "ONLINE", 1, 1, ZpoolLayout.Stripe, Array.Empty<string>()));
        var m = ModeloZfsRaid.Leer(DatosRaidUi.Servicios(ZfsInstallState.NotInstalled, WindowsEditionKind.Core, fz: fz), Discos);
        Assert.Empty(m.PoolsZfs);
        Assert.Equal(ZfsInstallState.NotInstalled, m.Zfs);
        Assert.False(m.DinamicosSoportados);
        Assert.Equal(ColoresEstado.Precaucion, ModeloZfsRaid.ColorZfs("DEGRADED"));
        Assert.Equal(ColoresEstado.Malo, ModeloZfsRaid.ColorZfs("FAULTED"));
    }

    [Fact]
    public void UnaFuenteQueFallaNoTumbaALasOtras()
    {
        var s = DatosRaidUi.Servicios() with { Espacios = new EspaciosQueFallan() };
        var m = ModeloZfsRaid.Leer(s, Discos);
        Assert.NotNull(m.ErrorEspacios);
        Assert.Equal(ZfsInstallState.Installed, m.Zfs);
    }

    private sealed class EspaciosQueFallan : IStorageSpaces
    {
        public IReadOnlyList<StoragePoolInfo> ListPools() => throw new InvalidOperationException("WMI no responde");
        public SpacePlan Plan(SpaceSpec spec, IReadOnlyList<DiskInfo> disks) => throw new NotSupportedException();
        public Task CreatePoolAsync(string name, IReadOnlyList<DiskInfo> disks, CancellationToken ct) => throw new NotSupportedException();
        public Task CreateVirtualDiskAsync(string pool, SpaceSpec spec, long sizeBytes, CancellationToken ct) => throw new NotSupportedException();
        public Task CreateSpaceAsync(SpaceSpec spec, IReadOnlyList<DiskInfo> disks, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteAsync(StoragePoolInfo expected, CancellationToken ct) => throw new NotSupportedException();
    }

    // ---------- textos ----------

    private static string CarpetaApp()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null) { var c = Path.Combine(dir.FullName, "src", "NebulaDirector.App"); if (Directory.Exists(c)) return c; dir = dir.Parent; }
        throw new DirectoryNotFoundException();
    }

    [Fact]
    public void TodaClaveDeUiRaidZfsYConvExisteEnEsYEn()
    {
        var carpeta = CarpetaApp();
        var claves = Directory.EnumerateFiles(carpeta, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\"))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), "\"(ui\\.(?:raid|zfs|conv|zfsraid|dlg)\\.[a-z0-9.]*[a-z0-9])\"").Select(m => m.Groups[1].Value))
            .Concat(Enum.GetNames<TipoRaid>().Select(n => "ui.raid.tipo." + n.ToLowerInvariant()))
            .Concat(Enum.GetNames<MotivoRaid>().Select(n => "ui.raid.motivo." + n.ToLowerInvariant()))
            .Concat(new[] { "ui.conv.destino.zfs", "ui.conv.destino.devdrive", "ui.conv.nota.zfs", "ui.conv.nota.devdrive" })
            .Concat(new[] { "scrub", "exportar", "importar", "destruir" }.SelectMany(k => new[] { "titulo", "desc", "paso", "ok", "plan" }.Select(p => $"ui.zfs.{p}.{k}")))
            .Distinct().ToList();
        Assert.True(claves.Count > 100);
        foreach (var archivo in new[] { "TextosUi.resx", "TextosUi.en.resx" })
        {
            var d = XDocument.Load(Path.Combine(carpeta, "Recursos", archivo)).Root!.Elements("data").Select(e => e.Attribute("name")!.Value).ToHashSet();
            foreach (var k in claves) Assert.True(d.Contains(k), $"{archivo}: falta '{k}'");
        }
    }
}
