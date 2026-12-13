// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Raid;
using NebulaDirector.Tests.Clone;
using static NebulaDirector.Tests.Raid.RaidData;

namespace NebulaDirector.Tests.Raid;

public class StorageSpacesTests
{
    private static SpaceSpec Spec(ResiliencyKind k = ResiliencyKind.Mirror, long? size = null, bool thin = false, char? letter = null) =>
        new("datos", k, size, thin, 0, VolumeFileSystem.Ntfs, letter);

    [Fact]
    public async Task CreaPoolDiscoVirtualYFormatoEnEseOrden()
    {
        var (s, api, disks, asserted) = Make(8, 12);
        await s.CreateSpaceAsync(Spec(letter: 'R'), disks, CancellationToken.None);
        Assert.Equal(3, api.Calls.Count);
        Assert.Equal("CreatePool:datos:1,2", api.Calls[0]);
        Assert.Equal($"CreateVirtualDisk:datos:datos:Mirror:2:0:{6 * GiB}:False", api.Calls[1]);
        Assert.Equal("InitializeAndFormat:9:Ntfs:datos:R", api.Calls[2]);
        Assert.Equal(2, asserted.Count);   // identidad por WMI de cada disco
    }

    [Fact]
    public async Task ParidadUsaTresColumnasYThinPasaElFlag()
    {
        var (s, api, disks, _) = Make(8, 12, 6);
        await s.CreateSpaceAsync(Spec(ResiliencyKind.Parity, thin: true), disks, CancellationToken.None);
        Assert.Contains(api.Calls, c => c.StartsWith("CreateVirtualDisk:datos:datos:Parity:2:3:") && c.EndsWith(":True"));
    }

    [Fact]
    public async Task SimpleNoMandaCopiasNiColumnas()
    {
        var (s, api, disks, _) = Make(10);
        await s.CreateSpaceAsync(Spec(ResiliencyKind.Simple), disks, CancellationToken.None);
        Assert.Contains(api.Calls, c => c.StartsWith("CreateVirtualDisk:datos:datos:Simple:1:0:"));
    }

    [Fact]
    public async Task SiLaIdentidadPorWmiFallaNoSeCreaNada()
    {
        var api = new FakeSpacesApi();
        var disks = new List<DiskInfo> { Disk(1, 8), Disk(2, 12) };
        api.Physical.AddRange(disks.Select(d => Physical(d)));
        var s = new StorageSpaces(api, DiskTexts.Keys, () => disks, d => throw new IOException("ya no es el disco"), () => new HashSet<char>());
        await Assert.ThrowsAsync<IOException>(() => s.CreateSpaceAsync(Spec(), disks, CancellationToken.None));
        Assert.Empty(api.Calls);
    }

    [Fact]
    public async Task SiElDiscoCambioDeSerieNoSeCreaNada()
    {
        var (s, api, disks, _) = Make(8, 12);
        var elegidos = new List<DiskInfo> { disks[0], disks[1] with { Serial = "OTRA" } };
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => s.CreateSpaceAsync(Spec(), elegidos, CancellationToken.None));
        Assert.StartsWith("raid.err.disco.cambio", ex.Message);
        Assert.Empty(api.Calls);
    }

    [Fact]
    public async Task SiElDiscoYaTieneParticionesAhoraNoSeCreaNada()
    {
        var api = new FakeSpacesApi();
        var elegidos = new List<DiskInfo> { Disk(1, 8), Disk(2, 12) };
        var ahora = new List<DiskInfo> { elegidos[0], elegidos[1] with { Partitions = new[] { NebulaDirector.Tests.DiskOps.DiskOpsData.Part(1, 1, 100) } } };
        api.Physical.AddRange(elegidos.Select(d => Physical(d)));
        var s = new StorageSpaces(api, DiskTexts.Keys, () => ahora, _ => { }, () => new HashSet<char>());
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => s.CreateSpaceAsync(Spec(), elegidos, CancellationToken.None));
        Assert.StartsWith("raid.err.particiones", ex.Message);
        Assert.Empty(api.Calls);
    }

    [Fact]
    public async Task RechazaDiscosQueNoSonCanPoolYLosDeSistema()
    {
        var (s, api, disks, _) = Make(8, 12);
        api.Physical[1] = Physical(disks[1], canPool: false);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => s.CreateSpaceAsync(Spec(), disks, CancellationToken.None));
        Assert.StartsWith("raid.err.nopool", ex.Message);
        Assert.Empty(api.Calls);

        var (s2, api2, d2, _) = Make(8, 12);
        var boot = new List<DiskInfo> { d2[0], d2[1] with { IsBoot = true } };
        var ex2 = await Assert.ThrowsAsync<InvalidOperationException>(() => s2.CreateSpaceAsync(Spec(), boot, CancellationToken.None));
        Assert.StartsWith("raid.err.sistema", ex2.Message);
        Assert.Empty(api2.Calls);
    }

    [Fact]
    public async Task RechazaPoolRepetidoYLetraEnUso()
    {
        var (s, api, disks, _) = Make(8, 12);
        await s.CreateSpaceAsync(Spec(), disks, CancellationToken.None);
        var ex = Assert.Throws<InvalidOperationException>(() => s.Plan(Spec(), disks));
        Assert.StartsWith("raid.err.pool.existe", ex.Message);

        var api2 = new FakeSpacesApi();
        var d = new List<DiskInfo> { Disk(1, 8), Disk(2, 12) };
        var s2 = new StorageSpaces(api2, DiskTexts.Keys, () => d, _ => { }, () => new HashSet<char> { 'R' });
        var ex2 = Assert.Throws<InvalidOperationException>(() => s2.Plan(Spec(letter: 'r'), d));
        Assert.StartsWith("raid.err.letra.usada", ex2.Message);
    }

    [Fact]
    public async Task SiFallaElDiscoVirtualElErrorDiceQueElPoolQuedo()
    {
        var (s, api, disks, _) = Make(8, 12);
        api.FailOn = "CreateVirtualDisk";
        var ex = await Assert.ThrowsAsync<IOException>(() => s.CreateSpaceAsync(Spec(), disks, CancellationToken.None));
        Assert.StartsWith("raid.err.pool.sinvdisk", ex.Message);
        Assert.Single(api.PoolList);
    }

    [Fact]
    public async Task BorraPrimeroLosDiscosVirtualesYDespuesElPool()
    {
        var (s, api, disks, _) = Make(8, 12);
        await s.CreateSpaceAsync(Spec(), disks, CancellationToken.None);
        api.Calls.Clear();
        await s.DeleteAsync(s.ListPools().Single(), CancellationToken.None);
        Assert.Equal(new[] { "DeleteVirtualDisk:datos:datos", "DeletePool:datos" }, api.Calls);
        Assert.Empty(api.PoolList);
    }

    [Fact]
    public async Task BorraPorIdYNoPorNombreConDosPoolsDelMismoNombre()
    {
        var (s, api, disks, _) = Make(8, 12);
        await s.CreateSpaceAsync(Spec(), disks, CancellationToken.None);
        var mio = s.ListPools().Single();
        // otro pool con el mismo nombre y otro Id, primero en la lista
        api.PoolList.Insert(0, mio with { Id = "pool-OTRO", Members = null, DiskNumbers = new[] { 77 }, VirtualDisks = new List<VirtualDiskInfo>() });
        api.DeletedIds.Clear();
        await s.DeleteAsync(mio, CancellationToken.None);
        Assert.All(api.DeletedIds, id => Assert.NotEqual("pool-OTRO", id));
        Assert.Contains("pool-OTRO", api.PoolList.Select(p => p.Id));
        Assert.DoesNotContain(mio.Id, api.PoolList.Select(p => p.Id));
    }

    [Fact]
    public async Task AvisaSiUnFixedSalioMasChicoQueLoPedido()
    {
        var (s, api, disks, _) = Make(8, 12);
        api.CreatedSizeOverride = 4 * GiB;
        var avisos = new List<string>();
        s.Notice += avisos.Add;
        await s.CreateSpaceAsync(Spec(), disks, CancellationToken.None);
        Assert.Single(avisos);
        Assert.StartsWith("raid.aviso.tamano.menor", avisos[0]);
    }

    [Theory]
    [InlineData(ResiliencyKind.Parity, 1, 1, 2)]   // paridad simple: NumberOfDataCopies vale 1
    [InlineData(ResiliencyKind.Parity, 2, 1, 3)]   // doble paridad
    [InlineData(ResiliencyKind.Mirror, 1, 2, 2)]
    [InlineData(ResiliencyKind.Mirror, 2, 3, 3)]
    [InlineData(ResiliencyKind.Simple, 0, 1, 1)]
    public void LeeLasCopiasDeParidadPorRedundancia(ResiliencyKind k, int redundancia, int copiasWindows, int esperado) =>
        Assert.Equal(esperado, CimSpacesApi.CopiesFrom(k, redundancia, copiasWindows));

    [Fact]
    public async Task NoBorraSiElPoolCambioDeMiembros()
    {
        var (s, api, disks, _) = Make(8, 12);
        await s.CreateSpaceAsync(Spec(), disks, CancellationToken.None);
        var visto = s.ListPools().Single();
        api.PoolList[0] = api.PoolList[0] with { Members = api.PoolList[0].Members!.Take(1).ToList(), DiskNumbers = new[] { 1 } };
        api.Calls.Clear();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => s.DeleteAsync(visto, CancellationToken.None));
        Assert.StartsWith("raid.err.pool.cambio", ex.Message);
        Assert.Empty(api.Calls);
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.DeleteAsync(visto with { Name = "nada" }, CancellationToken.None));
    }

    [Fact]
    public async Task CreateVirtualDiskEnUnPoolExistenteValidaLosMinimos()
    {
        var (s, api, disks, _) = Make(8, 12);
        await s.CreatePoolAsync("p", disks, CancellationToken.None);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            s.CreateVirtualDiskAsync("p", Spec(ResiliencyKind.Parity), 1 * GiB, CancellationToken.None));
        Assert.StartsWith("raid.err.minimo", ex.Message);
        await s.CreateVirtualDiskAsync("p", Spec(), 2 * GiB, CancellationToken.None);
        Assert.Contains($"CreateVirtualDisk:p:datos:Mirror:2:0:{2 * GiB}:False", api.Calls);
    }
}
