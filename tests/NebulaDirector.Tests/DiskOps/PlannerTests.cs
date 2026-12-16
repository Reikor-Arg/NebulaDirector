// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Native;
using static NebulaDirector.Tests.DiskOps.DiskOpsData;

namespace NebulaDirector.Tests.DiskOps;

public class PlannerTests
{
    private static string Err(Action a) => Assert.Throws<InvalidOperationException>(a).Message;

    // ------------------------------------------------------------ protecciones

    [Fact]
    public void LasDestructivasRechazanDiscoDeArranqueYDeSistema()
    {
        foreach (var d in new[] { DataDisk(0, boot: true), DataDisk(0, system: true) })
        {
            var (pl, _) = Planner(d);
            Assert.StartsWith("discos.err.sistema", Err(() => pl.Plan(new DeletePartition(Ref(d, 1)))));
            Assert.StartsWith("discos.err.sistema", Err(() => pl.Plan(new FormatPartition(Ref(d, 1), VolumeFileSystem.Ntfs, "X"))));
            Assert.StartsWith("discos.err.sistema", Err(() => pl.Plan(new CleanDisk(d))));
        }
    }

    [Fact]
    public void RechazaDiscoConPagefile()
    {
        var d = DataDisk();
        var (pl, _) = Planner(d, facts: new LayoutFacts { PagefileLetters = { 'F' } });
        Assert.StartsWith("discos.err.sistema", Err(() => pl.Plan(new DeletePartition(Ref(d, 1)))));
    }

    [Fact]
    public void RechazaDinamicoPoolYZfs()
    {
        var din = DataDisk(parts: new[] { Part(1, 1, 100, null, null, LayoutBuilder.GptLdmData) });
        Assert.StartsWith("discos.err.dinamico", Err(() => Planner(din).Planner.Plan(new CleanDisk(din))));
        var zfs = DataDisk(parts: new[] { Part(1, 1, 100, null, null, LayoutBuilder.GptSolarisUsr) });
        Assert.StartsWith("discos.err.zfs", Err(() => Planner(zfs).Planner.Plan(new DeletePartition(Ref(zfs, 1)))));
        var d = DataDisk();
        var (pl, _) = Planner(d, facts: new LayoutFacts { PoolDisks = { 5 } });
        Assert.StartsWith("discos.err.pool", Err(() => pl.Plan(new FormatPartition(Ref(d, 1), VolumeFileSystem.Ntfs, null))));
    }

    [Fact]
    public void RechazaSiElDiscoCambioDeIdentidad()
    {
        var d = DataDisk();
        var (pl, layout) = Planner(d);
        layout.Disks[0] = CloneFakesWithSerial(d, "OTRO");
        Assert.StartsWith("discos.err.disco.cambio", Err(() => pl.Plan(new CleanDisk(d))));
    }

    private static DiskInfo CloneFakesWithSerial(DiskInfo d, string serial) => d with { Serial = serial };

    [Fact]
    public void RechazaSiLaParticionCambioDeOffsetOGuid()
    {
        var d = DataDisk();
        var (pl, _) = Planner(d);
        var r = Ref(d, 1);
        Assert.StartsWith("discos.err.part.offset", Err(() => pl.Plan(new DeletePartition(r with { Offset = r.Offset + MiB }))));
        Assert.StartsWith("discos.err.part.guid", Err(() => pl.Plan(new DeletePartition(r with { GptId = Guid.NewGuid() }))));
        Assert.StartsWith("discos.err.part.noexiste", Err(() => pl.Plan(new DeletePartition(r with { Number = 9 }))));
    }

    [Fact]
    public void NoBorraNiFormateaLaParticionDeSistema()
    {
        var d = DataDisk(parts: new[] { Part(1, 1, 1000, "C"), Part(2, 1001, 1000, "E") });
        var (pl, _) = Planner(d, facts: new LayoutFacts { SystemLetter = 'C' });
        // El disco entero cuenta como de sistema.
        Assert.StartsWith("discos.err.sistema", Err(() => pl.Plan(new DeletePartition(Ref(d, 2)))));
    }

    // ------------------------------------------------------------ crear

    [Fact]
    public void CrearEnElHuecoLibreEsNoDestructivaYListaLosPasos()
    {
        var d = DataDisk();
        var plan = Planner(d).Planner.Plan(new CreatePartition(d, 30 * GiB + MiB, 10 * GiB, VolumeFileSystem.Ntfs, "NUEVA", 'g'));
        Assert.False(plan.Destructive);
        Assert.Equal(3, plan.Steps.Count);
        Assert.StartsWith("discos.paso.crear", plan.Steps[0]);
        Assert.StartsWith("discos.paso.letra|G", plan.Steps[2]);
    }

    [Fact]
    public void CrearFueraDelHuecoOSinAlinearSeRechaza()
    {
        var d = DataDisk();
        var pl = Planner(d).Planner;
        Assert.StartsWith("discos.err.sinhueco", Err(() => pl.Plan(new CreatePartition(d, 5 * GiB, GiB))));
        Assert.StartsWith("discos.err.sinhueco", Err(() => pl.Plan(new CreatePartition(d, 30 * GiB + MiB, 80 * GiB))));
        Assert.StartsWith("discos.err.alineacion", Err(() => pl.Plan(new CreatePartition(d, 30 * GiB + MiB + 512, GiB))));
        Assert.StartsWith("discos.err.largo.minimo", Err(() => pl.Plan(new CreatePartition(d, 30 * GiB + MiB, 100))));
    }

    [Fact]
    public void CrearEnDiscoSinInicializarPideInicializar()
    {
        var d = DataDisk(style: PartitionStyleKind.Raw, parts: Array.Empty<PartitionInfo>());
        Assert.StartsWith("discos.err.sinestilo", Err(() => Planner(d).Planner.Plan(new CreatePartition(d, MiB, GiB))));
    }

    [Fact]
    public void MbrAdmiteCuatroParticiones()
    {
        var d = DataDisk(style: PartitionStyleKind.Mbr, parts: new[]
        {
            Part(1, 1, 100, "E", "NTFS", null, 7), Part(2, 101, 100, "F", "NTFS", null, 7), Part(3, 201, 100, "G", "NTFS", null, 7), Part(4, 301, 100, "H", "NTFS", null, 7),
        });
        Assert.StartsWith("discos.err.mbr.cuatro", Err(() => Planner(d).Planner.Plan(new CreatePartition(d, 500 * MiB, GiB))));
    }

    [Fact]
    public void CrearConLetraUsadaOSinFormatoSeRechaza()
    {
        var d = DataDisk();
        var pl = Planner(d).Planner;
        Assert.StartsWith("discos.err.letra.usada", Err(() => pl.Plan(new CreatePartition(d, 30 * GiB + MiB, GiB, VolumeFileSystem.Ntfs, null, 'e'))));
        Assert.StartsWith("discos.err.letra.sinformato", Err(() => pl.Plan(new CreatePartition(d, 30 * GiB + MiB, GiB, null, null, 'Z'))));
        Assert.StartsWith("discos.err.letra.invalida", Err(() => pl.Plan(new CreatePartition(d, 30 * GiB + MiB, GiB, VolumeFileSystem.Ntfs, null, '1'))));
    }

    // ------------------------------------------------------------ formatear

    [Fact]
    public void FormatearEsDestructivaYAvisaElUso()
    {
        var d = DataDisk();
        var facts = new LayoutFacts { Volumes = { [d.Partitions[0].VolumePath!] = ("A", 10 * GiB, 4 * GiB) } };
        var plan = Planner(d, facts: facts).Planner.Plan(new FormatPartition(Ref(d, 1), VolumeFileSystem.Ntfs, "NUEVO"));
        Assert.True(plan.Destructive);
        Assert.Contains(plan.Warnings, w => w.StartsWith("discos.aviso.usado"));
    }

    [Fact]
    public void Fat32GrandeReFsEnHomeYDevDriveSeValidan()
    {
        var d = DataDisk();
        var pro = Planner(d).Planner;
        var grande = DataDisk(parts: new[] { Part(1, 1, 40 * 1024, "E") });
        Assert.StartsWith("discos.err.fat32.grande", Err(() => Planner(grande).Planner.Plan(new FormatPartition(Ref(grande, 1), VolumeFileSystem.Fat32, null))));
        var home = Planner(d, WindowsEditionKind.Core).Planner;
        Assert.StartsWith("discos.err.refs.cliente", Err(() => home.Plan(new FormatPartition(Ref(d, 1), VolumeFileSystem.ReFS, null))));
        Assert.StartsWith("discos.err.devdrive.refs", Err(() => pro.Plan(new FormatPartition(Ref(d, 1), VolumeFileSystem.Ntfs, null, DevDrive: true))));
        Assert.StartsWith("discos.err.devdrive.tamano", Err(() => pro.Plan(new FormatPartition(Ref(d, 1), VolumeFileSystem.ReFS, null, DevDrive: true))));  // 10 GiB < 50
        Assert.StartsWith("discos.err.integridad.refs", Err(() => pro.Plan(new FormatPartition(Ref(d, 1), VolumeFileSystem.Ntfs, null, Integrity: true))));
    }

    [Fact]
    public void DevDriveEnHomeConDiscoGrandeEsValido()
    {
        var d = DataDisk(parts: new[] { Part(1, 1, 60 * 1024, null) });
        var plan = Planner(d, WindowsEditionKind.Core).Planner.Plan(new FormatPartition(Ref(d, 1), VolumeFileSystem.ReFS, "DEV", DevDrive: true));
        Assert.True(plan.Destructive);
        Assert.Contains(plan.Warnings, w => w.StartsWith("discos.aviso.devdrive.letra"));
    }

    [Fact]
    public void LaEtiquetaRespetaElLimiteDelSistemaDeArchivos()
    {
        var d = DataDisk();
        var pl = Planner(d).Planner;
        Assert.StartsWith("discos.err.etiqueta.larga|11", Err(() => pl.Plan(new FormatPartition(Ref(d, 1), VolumeFileSystem.Fat32, "123456789012"))));
        Assert.StartsWith("discos.err.etiqueta.invalida", Err(() => pl.Plan(new FormatPartition(Ref(d, 1), VolumeFileSystem.Ntfs, "a\"b"))));
        pl.Plan(new FormatPartition(Ref(d, 1), VolumeFileSystem.Ntfs, new string('x', 32)));
    }

    [Fact]
    public void NoFormateaEfiMsrNiRecuperacion()
    {
        var d = DataDisk(parts: new[] { Part(1, 1, 100, null, "FAT32", LayoutBuilder.GptEfi) });
        Assert.StartsWith("discos.err.formato.especial", Err(() => Planner(d).Planner.Plan(new FormatPartition(Ref(d, 1), VolumeFileSystem.Ntfs, null))));
    }

    // ------------------------------------------------------------ borrar, letra, etiqueta

    [Fact]
    public void BorrarEsDestructivaYAvisaPartesEspeciales()
    {
        var d = DataDisk(parts: new[] { Part(1, 1, 100, null, "NTFS", LayoutBuilder.GptRecovery) });
        var plan = Planner(d).Planner.Plan(new DeletePartition(Ref(d, 1)));
        Assert.True(plan.Destructive);
        Assert.Contains(plan.Warnings, w => w.StartsWith("discos.aviso.borra.especial"));
    }

    [Fact]
    public void CambiarLetra()
    {
        var d = DataDisk();
        var pl = Planner(d).Planner;
        var plan = pl.Plan(new ChangeLetter(Ref(d, 1), 'k'));
        Assert.False(plan.Destructive);
        Assert.Equal(2, plan.Steps.Count);                                  // quitar la E y poner la K
        Assert.StartsWith("discos.err.letra.usada", Err(() => pl.Plan(new ChangeLetter(Ref(d, 1), 'F'))));
        Assert.StartsWith("discos.err.letra.igual", Err(() => pl.Plan(new ChangeLetter(Ref(d, 1), 'E'))));
        Assert.Single(pl.Plan(new ChangeLetter(Ref(d, 1), null)).Steps);
        var sinLetra = DataDisk(parts: new[] { Part(1, 1, 100, null) });
        Assert.StartsWith("discos.err.letra.sinletra", Err(() => Planner(sinLetra).Planner.Plan(new ChangeLetter(Ref(sinLetra, 1), null))));
    }

    [Fact]
    public void CambiarEtiquetaPideVolumeConSistemaDeArchivos()
    {
        var d = DataDisk(parts: new[] { Part(1, 1, 100, "E"), Part(2, 101, 100, null, null) });
        var pl = Planner(d).Planner;
        Assert.False(pl.Plan(new ChangeLabel(Ref(d, 1), "HOLA")).Destructive);
        Assert.StartsWith("discos.err.etiqueta.sinvolumen", Err(() => pl.Plan(new ChangeLabel(Ref(d, 2), "HOLA"))));
    }

    // ------------------------------------------------------------ tamaño

    [Fact]
    public void ResizeRespetaElRangoQueDiceWindows()
    {
        var d = DataDisk();
        var pl = Planner(d, size: _ => (5 * GiB, 12 * GiB)).Planner;
        var achicar = pl.Plan(new ResizePartition(Ref(d, 1), 6 * GiB));
        Assert.False(achicar.Destructive);
        Assert.Contains(achicar.Warnings, w => w.StartsWith("discos.aviso.achicar"));
        Assert.StartsWith("discos.paso.agrandar", pl.Plan(new ResizePartition(Ref(d, 1), 11 * GiB)).Steps[0]);
        Assert.StartsWith("discos.err.tamano.menor", Err(() => pl.Plan(new ResizePartition(Ref(d, 1), 4 * GiB))));
        Assert.StartsWith("discos.err.tamano.mayor", Err(() => pl.Plan(new ResizePartition(Ref(d, 1), 13 * GiB))));
        Assert.StartsWith("discos.err.tamano.igual", Err(() => pl.Plan(new ResizePartition(Ref(d, 1), 10 * GiB))));
    }

    [Fact]
    public void ResizeRechazaBitLockerDinamicosYParticionesSinSistemaDeArchivos()
    {
        var d = DataDisk();
        var bl = Planner(d, facts: new LayoutFacts { BitLockerVolumes = { d.Partitions[0].VolumePath! } }).Planner;
        Assert.StartsWith("discos.err.bitlocker.tamano", Err(() => bl.Plan(new ResizePartition(Ref(d, 1), 5 * GiB))));
        var msr = DataDisk(parts: new[] { Part(1, 1, 16, null, null, LayoutBuilder.GptMsr) });
        Assert.StartsWith("discos.err.tamano.tipo", Err(() => Planner(msr).Planner.Plan(new ResizePartition(Ref(msr, 1), 8 * MiB))));
        var din = DataDisk(parts: new[] { Part(1, 1, 100, null, null, LayoutBuilder.GptLdmData) });
        Assert.StartsWith("discos.err.dinamico", Err(() => Planner(din).Planner.Plan(new ResizePartition(Ref(din, 1), 50 * MiB))));
    }

    // ------------------------------------------------------------ inicializar, limpiar, convertir, activa

    [Fact]
    public void InicializarSoloUnDiscoRaw()
    {
        var raw = DataDisk(style: PartitionStyleKind.Raw, parts: Array.Empty<PartitionInfo>());
        Assert.False(Planner(raw).Planner.Plan(new InitializeDisk(raw, PartitionStyleKind.Gpt)).Destructive);
        Assert.StartsWith("discos.err.yainicializado", Err(() => Planner(DataDisk()).Planner.Plan(new InitializeDisk(DataDisk(), PartitionStyleKind.Gpt))));
        Assert.StartsWith("discos.err.estilo.invalido", Err(() => Planner(raw).Planner.Plan(new InitializeDisk(raw, PartitionStyleKind.Raw))));
    }

    [Fact]
    public void LimpiarEsDestructivaYCuentaLasParticiones()
    {
        var d = DataDisk();
        var plan = Planner(d).Planner.Plan(new CleanDisk(d));
        Assert.True(plan.Destructive);
        Assert.Equal("discos.aviso.limpiar.todo|2", plan.Warnings[0]);
    }

    [Fact]
    public void ConvertirDiscoVacioNoEsDestructivo()
    {
        var d = DataDisk(style: PartitionStyleKind.Mbr, parts: Array.Empty<PartitionInfo>());
        var plan = Planner(d).Planner.Plan(new ConvertStyle(d, PartitionStyleKind.Gpt));
        Assert.False(plan.Destructive);
        Assert.StartsWith("discos.paso.limpiar", plan.Steps[0]);
        var g = DataDisk(parts: Array.Empty<PartitionInfo>());
        Assert.False(Planner(g).Planner.Plan(new ConvertStyle(g, PartitionStyleKind.Mbr)).Destructive);
    }

    [Fact]
    public void UnDiscoGptConSoloLaMsrCuentaComoVacioParaConvertir()
    {
        var msr = DataDisk(parts: new[] { Part(1, 1, 16, null, null, LayoutBuilder.GptMsr) });
        var plan = Planner(msr).Planner.Plan(new ConvertStyle(msr, PartitionStyleKind.Mbr));
        Assert.False(plan.Destructive);
        Assert.StartsWith("discos.paso.limpiar", plan.Steps[0]);
        var conDatos = DataDisk(parts: new[] { Part(1, 1, 16, null, null, LayoutBuilder.GptMsr), Part(2, 20, 100, "E") });
        Assert.StartsWith("discos.err.convertir.gptmbr", Err(() => Planner(conDatos).Planner.Plan(new ConvertStyle(conDatos, PartitionStyleKind.Mbr))));
    }

    [Fact]
    public void ReFsComunBajoElPisoDe2GbSeRechazaConMensajeClaro()
    {
        var chica = DataDisk(parts: new[] { Part(1, 1, 1024, "E"), Part(2, 1100, 3 * 1024, "F") });
        var pl = Planner(chica, WindowsEditionKind.Server).Planner;
        Assert.StartsWith("discos.err.refs.minimo", Err(() => pl.Plan(new FormatPartition(Ref(chica, 1), VolumeFileSystem.ReFS, null))));
        Assert.NotNull(pl.Plan(new FormatPartition(Ref(chica, 2), VolumeFileSystem.ReFS, null)));
        Assert.NotNull(pl.Plan(new FormatPartition(Ref(chica, 1), VolumeFileSystem.Ntfs, null)));
    }

    [Theory]
    [InlineData(WindowsEditionKind.Server, 20348, true)]
    [InlineData(WindowsEditionKind.Server, 26100, false)]
    [InlineData(WindowsEditionKind.Professional, 19045, true)]
    [InlineData(WindowsEditionKind.Professional, 22631, false)]
    public void DevDriveSoloSiElBuildLoSoporta(WindowsEditionKind ed, int build, bool rechaza)
    {
        var d = DataDisk(parts: new[] { Part(1, 1, 60 * 1024, "E") });
        var pl = Planner(d, ed, build: build).Planner;
        var pedido = new FormatPartition(Ref(d, 1), VolumeFileSystem.ReFS, null, DevDrive: true);
        if (rechaza) Assert.StartsWith("discos.err.devdrive.version", Err(() => pl.Plan(pedido)));
        else Assert.NotNull(pl.Plan(pedido));
    }

    [Fact]
    public void ReFsComunSeRechazaEnHomeYProPeroDevDriveSeAcepta()
    {
        var d = DataDisk(parts: new[] { Part(1, 1, 60 * 1024, "E") });
        foreach (var ed in new[] { WindowsEditionKind.Core, WindowsEditionKind.Professional })
        {
            var pl = Planner(d, ed).Planner;
            Assert.StartsWith("discos.err.refs.cliente", Err(() => pl.Plan(new FormatPartition(Ref(d, 1), VolumeFileSystem.ReFS, null))));
            Assert.NotNull(pl.Plan(new FormatPartition(Ref(d, 1), VolumeFileSystem.ReFS, null, DevDrive: true)));
        }
        Assert.NotNull(Planner(d, WindowsEditionKind.Other).Planner.Plan(new FormatPartition(Ref(d, 1), VolumeFileSystem.ReFS, null)));
        Assert.Equal(WindowsEditionKind.Other, WindowsEdition.Parse("ProfessionalWorkstation"));
        Assert.Equal(WindowsEditionKind.Professional, WindowsEdition.Parse("Professional"));
    }

    [Fact]
    public void LaEtiquetaDeDevDriveEnLaLineaDeComandosNoLlevaEspaciosNiSimbolos()
    {
        Assert.True(NebulaDirector.Core.DiskOps.WmiStorageApi.SafeInlineLabel("Dev_Drive-1.0"));
        Assert.False(NebulaDirector.Core.DiskOps.WmiStorageApi.SafeInlineLabel("Mi disco"));
        Assert.False(NebulaDirector.Core.DiskOps.WmiStorageApi.SafeInlineLabel("a&b"));
        Assert.False(NebulaDirector.Core.DiskOps.WmiStorageApi.SafeInlineLabel(""));
    }

    [Fact]
    public void Mbr2GptConBitLockerSoloSiLaProteccionEstaSuspendida()
    {
        // Medido en la VM BIOS: mbr2gpt convierte un C: cifrado si la proteccion esta suspendida y BitLocker sigue sano tras arrancar en UEFI.
        var c = Part(2, 101, 1000, "C", "NTFS", null, 7);
        var d = DataDisk(0, boot: true, system: true, style: PartitionStyleKind.Mbr, parts: new[] { Part(1, 1, 100, "X", "NTFS", null, 7, active: true), c });
        var activo = new LayoutFacts { SystemLetter = 'C', BitLockerVolumes = { c.VolumePath! } };
        Assert.StartsWith("discos.err.convertir.bitlocker", Err(() => Planner(d, facts: activo).Planner.Plan(new ConvertStyle(d, PartitionStyleKind.Gpt))));
        var suspendido = new LayoutFacts { SystemLetter = 'C', BitLockerVolumes = { c.VolumePath! }, BitLockerSuspendedVolumes = { c.VolumePath! } };
        var plan = Planner(d, facts: suspendido).Planner.Plan(new ConvertStyle(d, PartitionStyleKind.Gpt));
        Assert.False(plan.Destructive);
        Assert.Contains(plan.Warnings, w => w.StartsWith("discos.aviso.mbr2gpt.bitlocker.suspendido"));
    }

    [Fact]
    public void Mbr2GptSeRechazaSiUnaParticionLlegaAlFinalDelDisco()
    {
        // La GPT secundaria necesita 33 sectores libres al final: si una particion llega al ultimo sector, mbr2gpt no puede y el plan lo dice antes.
        var lleno = DataDisk(0, boot: true, system: true, style: PartitionStyleKind.Mbr,
            parts: new[] { Part(1, 1, 100, "C", "NTFS", null, 7, active: true), Part(2, 101, 100 * 1024 - 101, "D", "NTFS", null, 7) });
        Assert.StartsWith("discos.err.convertir.sinfinal", Err(() => Planner(lleno, facts: new LayoutFacts { SystemLetter = 'C' }).Planner.Plan(new ConvertStyle(lleno, PartitionStyleKind.Gpt))));
        var conLugar = DataDisk(0, boot: true, system: true, style: PartitionStyleKind.Mbr,
            parts: new[] { Part(1, 1, 100, "C", "NTFS", null, 7, active: true), Part(2, 101, 100 * 1024 - 102, "D", "NTFS", null, 7) });
        Assert.False(Planner(conLugar, facts: new LayoutFacts { SystemLetter = 'C' }).Planner.Plan(new ConvertStyle(conLugar, PartitionStyleKind.Gpt)).Destructive);
    }

    [Fact]
    public void ConvertirConDatosSoloMbrAGptDelSistema()
    {
        var gptConDatos = DataDisk();
        Assert.StartsWith("discos.err.convertir.gptmbr", Err(() => Planner(gptConDatos).Planner.Plan(new ConvertStyle(gptConDatos, PartitionStyleKind.Mbr))));
        var mbrDatos = DataDisk(style: PartitionStyleKind.Mbr, parts: new[] { Part(1, 1, 100, "E", "NTFS", null, 7) });
        Assert.StartsWith("discos.err.convertir.datos", Err(() => Planner(mbrDatos).Planner.Plan(new ConvertStyle(mbrDatos, PartitionStyleKind.Gpt))));
        var sistema = DataDisk(0, boot: true, system: true, style: PartitionStyleKind.Mbr, parts: new[] { Part(1, 1, 100, "C", "NTFS", null, 7, active: true) });
        var plan = Planner(sistema, facts: new LayoutFacts { SystemLetter = 'C' }).Planner.Plan(new ConvertStyle(sistema, PartitionStyleKind.Gpt));
        Assert.False(plan.Destructive);
        Assert.StartsWith("discos.paso.mbr2gpt.validar", plan.Steps[0]);
        Assert.Contains(plan.Warnings, w => w.StartsWith("discos.aviso.mbr2gpt.uefi"));
    }

    [Fact]
    public void ConvertirAlMismoEstiloOSinInicializarSeRechaza()
    {
        var d = DataDisk(parts: Array.Empty<PartitionInfo>());
        Assert.StartsWith("discos.err.estilo.igual", Err(() => Planner(d).Planner.Plan(new ConvertStyle(d, PartitionStyleKind.Gpt))));
        var raw = DataDisk(style: PartitionStyleKind.Raw, parts: Array.Empty<PartitionInfo>());
        Assert.StartsWith("discos.err.sinestilo", Err(() => Planner(raw).Planner.Plan(new ConvertStyle(raw, PartitionStyleKind.Gpt))));
    }

    [Fact]
    public void MarcarActivaSoloMbr()
    {
        var gpt = DataDisk();
        Assert.StartsWith("discos.err.activa.mbr", Err(() => Planner(gpt).Planner.Plan(new SetActive(Ref(gpt, 1)))));
        var mbr = DataDisk(style: PartitionStyleKind.Mbr, parts: new[] { Part(1, 1, 100, "E", "NTFS", null, 7, active: true), Part(2, 101, 100, "F", "NTFS", null, 7) });
        var pl = Planner(mbr).Planner;
        Assert.False(pl.Plan(new SetActive(Ref(mbr, 2))).Destructive);
        Assert.StartsWith("discos.err.activa.ya", Err(() => pl.Plan(new SetActive(Ref(mbr, 1)))));
    }

    [Fact]
    public void NoSeMarcaActivaOtraParticionDelDiscoDeArranque()
    {
        var sistema = DataDisk(0, boot: true, system: true, style: PartitionStyleKind.Mbr,
            parts: new[] { Part(1, 1, 100, "C", "NTFS", null, 7, active: true), Part(2, 101, 100, "D", "NTFS", null, 7) });
        Assert.StartsWith("discos.err.sistema", Err(() => Planner(sistema).Planner.Plan(new SetActive(Ref(sistema, 2)))));
    }

    [Fact]
    public void ResizeAlineaAMibYRechazaCambiosMenoresAUnMib()
    {
        var d = DataDisk();
        var pl = Planner(d, size: _ => (1L << 20, 100 * GiB)).Planner;
        Assert.StartsWith("discos.err.tamano.igual", Err(() => pl.Plan(new ResizePartition(Ref(d, 1), 10 * GiB - 512 * 1024))));
        Assert.StartsWith("discos.err.tamano.igual", Err(() => pl.Plan(new ResizePartition(Ref(d, 1), 10 * GiB + 1))));
        Assert.StartsWith("discos.err.largo.minimo", Err(() => pl.Plan(new ResizePartition(Ref(d, 1), 1000))));
        var plan = pl.Plan(new ResizePartition(Ref(d, 1), 6 * GiB + 12345));
        Assert.Equal(6 * GiB, ((ResizePartition)plan.Request).NewLength);
    }

    [Fact]
    public void ElMensajeDeMinimoDeDevDriveNoRedondeaA50()
    {
        var d = DataDisk(parts: new[] { Part(1, 1, 51190, "E", "NTFS") });   // 49,99 GB
        var pro = Planner(d).Planner;
        var msg = Err(() => pro.Plan(new FormatPartition(Ref(d, 1), VolumeFileSystem.ReFS, null, DevDrive: true)));
        Assert.StartsWith("discos.err.devdrive.tamano", msg);
        Assert.Matches(@"49[.,]99 GB", msg);   // separador decimal según la cultura que dejó otro test en paralelo
    }
}
