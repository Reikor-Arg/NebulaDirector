// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App;
using NebulaDirector.App.Estado;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Raid;

namespace NebulaDirector.Tests.App;

/// <summary>Datos y fakes para probar y dibujar la UI de ZFS, RAID y Conversión sin tocar Windows.</summary>
internal static class DatosRaidUi
{
    public static Task<(string Palabra, string Serie)?> NoPregunta(ConversionPlan p) => Task.FromResult<(string Palabra, string Serie)?>(null);

    private const long MiB = 1024L * 1024, GiB = 1024 * MiB;
    private static readonly Guid Datos = new("ebd0a0a2-b9e5-4433-87c0-68b6b72699c7");

    private static PartitionView Part(int n, long off, long len, Guid? gpt, string? letra, string? fs, PartitionKind k, LayoutMarks m, string? etiqueta, long? usado) =>
        new(new PartitionInfo(n, off, len, gpt is null ? null : Datos, gpt, null, false, letra, fs, null), k, m, etiqueta, usado);

    private static DiskView Disco(int n, string modelo, long tam, PartitionStyleKind estilo, bool sistema, LayoutMarks marcas, string? serie, params PartitionView[] ps)
    {
        var info = new DiskInfo(n, modelo, serie, tam, 512, 4096, estilo, sistema, sistema, ps.Select(p => p.Info).ToList(), $"UID{n}");
        return new DiskView(info, ps, UnallocatedSpaces.Compute(tam, ps.Select(p => p.Info)), marcas);
    }

    /// <summary>Los discos de ejemplo de la ventana más cuatro vacíos (Espacios), dos con una partición GPT lista para ZFS y un dinámico.</summary>
    public static IReadOnlyList<DiskView> Discos()
    {
        var baseDiscos = new DiscosDeEjemplo().Read().Where(d => d.Disk.Number != 4).ToList();
        baseDiscos.Add(Disco(4, "Seagate Barracuda 2TB", 1863 * GiB, PartitionStyleKind.Raw, false, LayoutMarks.None, "ZA1B2C3D"));
        baseDiscos.Add(Disco(5, "WD Red Plus 2TB", 1863 * GiB, PartitionStyleKind.Raw, false, LayoutMarks.None, "WX21D9876543"));
        baseDiscos.Add(Disco(6, "Toshiba P300 1TB", 931 * GiB, PartitionStyleKind.Raw, false, LayoutMarks.None, "Y8K2LM0PT"));
        baseDiscos.Add(Disco(7, "Crucial MX500 500GB", 465 * GiB, PartitionStyleKind.Gpt, false, LayoutMarks.None, "2217E5D4A1F0",
            Part(1, MiB, 465 * GiB - 2 * MiB, Guid.NewGuid(), null, null, PartitionKind.Basic, LayoutMarks.None, null, null)));
        baseDiscos.Add(Disco(8, "Crucial MX500 500GB", 465 * GiB, PartitionStyleKind.Gpt, false, LayoutMarks.None, "2217E5D4A200",
            Part(1, MiB, 465 * GiB - 2 * MiB, Guid.NewGuid(), null, null, PartitionKind.Basic, LayoutMarks.None, null, null)));
        baseDiscos.Add(Disco(9, "HGST Ultrastar 4TB", 3726 * GiB, PartitionStyleKind.Gpt, false, LayoutMarks.Dynamic, "PK1234LDM",
            Part(1, MiB, 1000 * GiB, Guid.NewGuid(), "R", "NTFS", PartitionKind.Basic, LayoutMarks.Dynamic, "Volumen RAID", 120 * GiB)));
        baseDiscos.Add(Disco(10, "Samsung SSD 870 EVO 1TB", 931 * GiB, PartitionStyleKind.Gpt, false, LayoutMarks.None, "S5Y2NX0T123456",
            Part(1, MiB, 400 * GiB, Guid.NewGuid(), "N", "NTFS", PartitionKind.Basic, LayoutMarks.None, "Proyectos", 150 * GiB)));
        return baseDiscos;
    }

    public static Servicios Servicios(ZfsInstallState zfs = ZfsInstallState.Installed, WindowsEditionKind edicion = WindowsEditionKind.Professional,
                                      IConversion? conversion = null, FakeZfs? fz = null, FakeEspacios? fe = null)
    {
        DiskText t = (k, a) => Textos.T(k, a);
        var discos = Discos().Select(d => d.Disk).ToList();
        var f = fz ?? new FakeZfs();
        var e = fe ?? new FakeEspacios(t);
        return new Servicios(null!, null!, null!, null!, null!, Zfs: f, ZfsInstalador: new FakeInstalador(zfs), ZfsImportables: () => f.Importables,
            Espacios: e, Dinamicos: new DynamicDisks(t, () => discos, _ => { }, lineas => { f.GuionDinamico = lineas; return ""; }, () => edicion),
            Conversion: conversion, Edicion: () => edicion);
    }
}

internal sealed class FakeInstalador : IZfsInstaller
{
    public ZfsInstallState Estado { get; set; }
    public int Instalaciones { get; private set; }
    public FakeInstalador(ZfsInstallState e) { Estado = e; }
    public ZfsInstallState GetState() => Estado;
    public Task InstallAsync(IProgressSink progress, CancellationToken ct) { Instalaciones++; Estado = ZfsInstallState.Installed; return Task.CompletedTask; }
}

internal sealed class FakeZfs : IZfs
{
    public List<ZpoolInfo> Pools { get; } = new();
    public List<NebulaDirector.Core.Zfs.ZpoolImportable> Importables { get; } = new();
    public List<string> Llamadas { get; } = new();
    public ZpoolSpec? Creado { get; private set; }
    public string[]? GuionDinamico { get; set; }
    public IReadOnlyList<ZpoolInfo> ListPools() => Pools;
    public Task CreateAsync(ZpoolSpec spec, CancellationToken ct) { Creado = spec; Llamadas.Add("create " + spec.Name); return Task.CompletedTask; }
    public Task AddAsync(string pool, VdevTarget target, CancellationToken ct) => Task.CompletedTask;
    public Task RemoveAsync(string pool, VdevTarget target, CancellationToken ct) => Task.CompletedTask;
    public Task OnlineExpandAsync(string pool, VdevTarget target, CancellationToken ct) => Task.CompletedTask;
    public Task ScrubAsync(string pool, IProgressSink progress, CancellationToken ct) { Llamadas.Add("scrub " + pool); return Task.CompletedTask; }
    public Task ExportAsync(string pool, CancellationToken ct) { Llamadas.Add("export " + pool); return Task.CompletedTask; }
    public Task ImportAsync(string pool, CancellationToken ct) { Llamadas.Add("import " + pool); return Task.CompletedTask; }
    public Task DestroyAsync(string pool, CancellationToken ct) { Llamadas.Add("destroy " + pool); return Task.CompletedTask; }
}

internal sealed class FakeEspacios : IStorageSpaces
{
    private readonly SpacePlanner _plan;
    public List<StoragePoolInfo> Pools { get; } = new();
    public List<string> Llamadas { get; } = new();
    public SpaceSpec? Creado { get; private set; }
    public FakeEspacios(DiskText t) { _plan = new SpacePlanner(t); }
    public IReadOnlyList<StoragePoolInfo> ListPools() => Pools;
    public SpacePlan Plan(SpaceSpec spec, IReadOnlyList<DiskInfo> disks) => _plan.Plan(spec, disks);
    public Task CreatePoolAsync(string name, IReadOnlyList<DiskInfo> disks, CancellationToken ct) => Task.CompletedTask;
    public Task CreateVirtualDiskAsync(string pool, SpaceSpec spec, long sizeBytes, CancellationToken ct) => Task.CompletedTask;
    public Task CreateSpaceAsync(SpaceSpec spec, IReadOnlyList<DiskInfo> disks, CancellationToken ct) { Creado = spec; Llamadas.Add("space " + spec.Name); return Task.CompletedTask; }
    public Task DeleteAsync(StoragePoolInfo expected, CancellationToken ct) { Llamadas.Add("delete " + expected.Name); return Task.CompletedTask; }
}

internal sealed class FakeConversion : IConversion
{
    public ConversionPlan? Pendiente { get; set; }
    public ConversionConfirmation? Confirmacion { get; private set; }
    public Func<ConversionPlan, ConversionConfirmer, Task<Report>>? AlCorrer { get; set; }

    public ConversionPlan Plan(PartitionRef source, ConversionTarget target) => Armar(source, target);
    public ConversionPlan? FindPending(DiskInfo disk) => Pendiente;

    public static ConversionPlan Armar(PartitionRef s, ConversionTarget t)
    {
        var p = s.Disk.Partitions.First(x => x.Number == s.Number);
        string[] pasos = t == ConversionTarget.Zfs
            ? new[] { "Achicar la partición D: a lo que ocupa.", "Crear la partición temporal B al final del disco.", "Crear el pool temporal en B.", "Copiar D: a B con verificación.", "Exportar, importar y hacer scrub del pool.", "Confirmar y borrar la partición D:.", "Crear el pool definitivo adelante y quitar B.", "Asignar la letra D: al pool." }
            : new[] { "Achicar la partición D: a lo que ocupa.", "Crear la partición temporal B al final del disco.", "Formatear B como Dev Drive y copiar D: con verificación.", "Confirmar y borrar la partición D:.", "Crear el Dev Drive definitivo y copiar de vuelta." };
        var avisos = new[] { "Si el disco falla durante la conversión, los datos solo están en una de las dos copias." };
        return new ConversionPlan(s, t, pasos, avisos, t == ConversionTarget.DevDrive, @"C:\Users\yo\AppData\Local\NebulaDirector\conversion-ZA1B2C3D.tsv",
            new[] { ConversionStep.ShrinkSource, ConversionStep.CreateTemp, ConversionStep.Copy, ConversionStep.Verify, ConversionStep.Confirm, ConversionStep.DeleteSource },
            'D', p.Length, p.Length / 3, p.Length / 3, p.Length / 3 * 2, p.Length / 3, "datos", "Datos", "fp-1");
    }

    public async Task<Report> RunAsync(ConversionPlan plan, ConversionConfirmer confirm, IProgressSink progress, CancellationToken ct)
    {
        if (AlCorrer is not null) return await AlCorrer(plan, confirm);
        Confirmacion = await confirm(plan, ct);
        return new Report { Operation = "Conversión", Source = "D:", Destination = "ZFS", StartedUtc = DateTime.UtcNow };
    }
}
