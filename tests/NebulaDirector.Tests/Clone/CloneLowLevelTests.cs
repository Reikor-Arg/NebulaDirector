// SPDX-License-Identifier: GPL-3.0-or-later
using System.Buffers.Binary;
using NebulaDirector.Core.Clone;
using NebulaDirector.Core.Contracts;
using static NebulaDirector.Tests.Clone.CloneFakes;

namespace NebulaDirector.Tests.Clone;

public class DriveLayoutBuilderTests
{
    [Fact]
    public void MBR_siempre_tiene_entradas_multiplo_de_4_con_firma_tipos_y_activa()
    {
        var src = Disk(1, 100 * GiB, PartitionStyleKind.Mbr, new[]
        {
            MbrNtfs(1, MiB, 500 * MiB, "S", active: true), MbrNtfs(2, 501 * MiB, 50 * GiB, "C"),
        });
        var plan = Plan(src, EmptyDest(2, 100 * GiB, PartitionStyleKind.Mbr));
        var buf = DriveLayoutBuilder.BuildMbr(plan, 0xCAFEBABE);
        Assert.Equal(DriveLayoutBuilder.HeaderSize + 4 * DriveLayoutBuilder.EntrySize, buf.Length);
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(buf));                // estilo MBR
        Assert.Equal(4u, BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(4)));
        Assert.Equal(0xCAFEBABEu, BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(8)));
        var e0 = buf.AsSpan(48, 144);
        Assert.Equal(plan.Partitions[0].NewOffset, BinaryPrimitives.ReadInt64LittleEndian(e0[8..]));
        Assert.Equal(plan.Partitions[0].NewLength, BinaryPrimitives.ReadInt64LittleEndian(e0[16..]));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(e0[24..]));
        Assert.Equal(0x07, e0[32]);
        Assert.Equal(1, e0[33]);                                                       // activa
        Assert.Equal((uint)(plan.Partitions[0].NewOffset / 512), BinaryPrimitives.ReadUInt32LittleEndian(e0[36..]));
        Assert.Equal(0, buf.AsSpan(48 + 144 + 33, 1)[0]);                              // la segunda no es activa
        Assert.Equal(0L, BinaryPrimitives.ReadInt64LittleEndian(buf.AsSpan(48 + 2 * 144 + 16)));  // vacía
    }

    [Fact]
    public void GPT_a_MBR_deja_activa_la_particion_de_sistema_nueva_y_Recovery_es_0x27()
    {
        var plan = Plan(SystemGpt(0), EmptyDest(1, 100 * GiB, PartitionStyleKind.Mbr), PartitionStyleKind.Mbr, used: 10 * GiB);
        Assert.Equal(0, DriveLayoutBuilder.ActiveIndex(plan));
        var buf = DriveLayoutBuilder.BuildMbr(plan, 1);
        Assert.Equal(1, buf[48 + 33]);
        Assert.Equal(0x07, buf[48 + 32]);
        Assert.Equal(0x27, buf[48 + 2 * 144 + 32]);
    }

    [Fact]
    public void Layout_leido_coincide_con_el_plan_GPT_y_MBR()
    {
        var plan = Plan(SystemGpt(0), EmptyDest(1, 100 * GiB));
        var gpt = DriveLayoutBuilder.BuildGpt(plan, Guid.NewGuid(), 34 * 512, 100 * GiB - 68 * 512, 128);
        Assert.Null(DriveLayoutBuilder.VerifyOffsets(plan, gpt, gpt.Length));

        var planM = Plan(SystemGpt(0), EmptyDest(1, 100 * GiB, PartitionStyleKind.Mbr), PartitionStyleKind.Mbr, used: 10 * GiB);
        var mbr = DriveLayoutBuilder.BuildMbr(planM, 1);          // con entradas vacías de relleno
        Assert.Null(DriveLayoutBuilder.VerifyOffsets(planM, mbr, mbr.Length));
        Assert.Equal(planM.Partitions.Count, DriveLayoutBuilder.ReadOffsets(mbr, mbr.Length).Count);
    }

    [Fact]
    public void Layout_leido_distinto_del_plan_da_error_con_esperado_y_reales()
    {
        var plan = Plan(SystemGpt(0), EmptyDest(1, 100 * GiB));
        var buf = DriveLayoutBuilder.BuildGpt(plan, Guid.NewGuid(), 34 * 512, 100 * GiB - 68 * 512, 128);
        BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(48 + 8), 12345);   // offset corrido de la primera
        var msg = DriveLayoutBuilder.VerifyOffsets(plan, buf, buf.Length);
        Assert.NotNull(msg);
        Assert.Contains("12345", msg);
        Assert.Contains(plan.Partitions[0].NewOffset.ToString(), msg);
        Assert.NotNull(DriveLayoutBuilder.VerifyOffsets(plan, buf, 10));      // buffer truncado: sin particiones
    }

    [Fact]
    public void GPT_trae_tipos_GUIDs_nuevos_atributos_y_limites_usables()
    {
        var plan = Plan(SystemGpt(0), EmptyDest(1, 100 * GiB));
        int n = 0;
        var diskId = Guid.NewGuid();
        var buf = DriveLayoutBuilder.BuildGpt(plan, diskId, 34 * 512, 100 * GiB - 68 * 512, 128, () => new Guid(++n, 0, 0, new byte[8]));
        Assert.Equal(DriveLayoutBuilder.HeaderSize + 4 * DriveLayoutBuilder.EntrySize, buf.Length);
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(buf));
        Assert.Equal(4u, BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(4)));
        Assert.Equal(diskId, new Guid(buf.AsSpan(8, 16)));
        Assert.Equal(34L * 512, BinaryPrimitives.ReadInt64LittleEndian(buf.AsSpan(24)));
        Assert.Equal(128u, BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(40)));
        for (int i = 0; i < 4; i++)
        {
            var e = buf.AsSpan(48 + i * 144, 144);
            Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(e));
            Assert.Equal(plan.Partitions[i].NewOffset, BinaryPrimitives.ReadInt64LittleEndian(e[8..]));
            Assert.Equal(plan.Partitions[i].NewLength, BinaryPrimitives.ReadInt64LittleEndian(e[16..]));
            Assert.Equal((uint)(i + 1), BinaryPrimitives.ReadUInt32LittleEndian(e[24..]));
            Assert.Equal(DriveLayoutBuilder.GptTypeFor(plan.Partitions[i]), new Guid(e.Slice(32, 16)));
            Assert.Equal(new Guid(i + 1, 0, 0, new byte[8]), new Guid(e.Slice(48, 16)));
        }
        Assert.Equal(ClonePlanner.GptEfi, new Guid(buf.AsSpan(48 + 32, 16)));
        Assert.Equal(0x8000000000000001UL, BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(48 + 3 * 144 + 64)));
        Assert.Equal(0, DriveLayoutBuilder.EfiIndex(plan));
    }

    [Fact]
    public void MBR_a_GPT_asigna_tipos_GPT_a_las_particiones_viejas()
    {
        var src = Disk(1, 100 * GiB, PartitionStyleKind.Mbr, new[]
        {
            MbrNtfs(1, MiB, 50 * GiB, "C", active: true), MbrNtfs(2, 50 * GiB + MiB, 1000 * MiB, null, type: 0x27),
        });
        var plan = Plan(src, EmptyDest(2, 100 * GiB), PartitionStyleKind.Gpt);
        Assert.Equal(ClonePlanner.GptEfi, DriveLayoutBuilder.GptTypeFor(plan.Partitions[0]));
        Assert.Equal(ClonePlanner.GptMsr, DriveLayoutBuilder.GptTypeFor(plan.Partitions[1]));
        Assert.Equal(ClonePlanner.GptBasicData, DriveLayoutBuilder.GptTypeFor(plan.Partitions[2]));
        Assert.Equal(ClonePlanner.GptRecovery, DriveLayoutBuilder.GptTypeFor(plan.Partitions[3]));
    }
}

public class BitmapRunsTests
{
    [Fact]
    public void Bitmap_vacio_y_lleno()
    {
        Assert.Empty(BitmapRuns.FromBitmap(new byte[4], 32));
        Assert.Equal(new[] { (0L, 32L) }, BitmapRuns.FromBitmap(new byte[] { 255, 255, 255, 255 }, 32));
    }

    [Fact]
    public void Bitmap_con_bits_sueltos_LSB_primero()
    {
        // 0b00001101 -> clústeres 0, 2, 3 ; 0b10000000 -> clúster 15
        var runs = BitmapRuns.FromBitmap(new byte[] { 0b00001101, 0b10000000 }, 16);
        Assert.Equal(new[] { (0L, 1L), (2L, 2L), (15L, 1L) }, runs);
    }

    [Fact]
    public void Bitmap_corre_a_traves_de_bytes_y_se_corta_en_totalClusters()
    {
        var runs = BitmapRuns.FromBitmap(new byte[] { 0xF0, 0xFF, 0xFF }, 20);
        Assert.Equal(new[] { (4L, 16L) }, runs);    // bits 4..19 (el resto del bitmap es relleno)
    }

    [Fact]
    public void Extents_unen_huecos_chicos_y_parten_en_trozos()
    {
        var runs = new List<(long, long)> { (0, 4), (6, 4), (10_000, 2) };   // clúster de 4096: hueco de 8 KiB entre los dos primeros
        var ext = BitmapRuns.ToExtents(runs, 4096, 1_000_000, gapMerge: 64 * 1024, maxLen: 1024 * 1024);
        Assert.Equal(2, ext.Count);
        Assert.Equal(new CloneExtent(0, 1_000_000, 10 * 4096), ext[0]);
        Assert.Equal(new CloneExtent(10_000L * 4096, 1_000_000 + 10_000L * 4096, 2 * 4096), ext[1]);

        var big = BitmapRuns.ToExtents(new List<(long, long)> { (0, 1000) }, 4096, 0, maxLen: 1024 * 1024);
        Assert.Equal(4, big.Count);                                           // 4000 KiB en trozos de 1 MiB
        Assert.Equal(1024 * 1024, big[0].Length);
        Assert.Equal(1000L * 4096, big.Sum(e => e.Length));
    }
}

public class CloneJournalTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nd-test-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static ClonePlan MakePlan(long dstGiB = 100) => Plan(SystemGpt(0), EmptyDest(1, dstGiB * GiB), used: 1 * GiB);

    [Fact]
    public void Ruta_usa_la_serie_del_Destino()
    {
        var p = CloneJournal.PathFor(MakePlan(), _dir);
        Assert.EndsWith("clon-SER1.tsv", p);
    }

    [Fact]
    public void Retoma_lo_verificado_si_el_plan_es_el_mismo()
    {
        var plan = MakePlan();
        using (var j = new CloneJournal(plan, _dir))
        {
            Assert.False(j.Resumed);
            j.MarkLayout(); j.MarkVerified(1048576, 4194304); j.MarkFlag("fmt2");
        }
        using var j2 = new CloneJournal(plan, _dir);
        Assert.True(j2.Resumed);
        Assert.True(j2.LayoutDone);
        Assert.True(j2.IsVerified(1048576, 4194304));
        Assert.False(j2.IsVerified(0, 4194304));
        Assert.True(j2.HasFlag("fmt2"));
    }

    [Fact]
    public void Descarta_el_diario_si_el_plan_cambio()
    {
        using (var j = new CloneJournal(MakePlan(100), _dir)) { j.MarkLayout(); j.MarkVerified(5, 5); }
        using var j2 = new CloneJournal(MakePlan(200), _dir);       // mismo Destino (serie), otro plan
        Assert.False(j2.Resumed);
        Assert.False(j2.LayoutDone);
        Assert.False(j2.IsVerified(5, 5));
    }

    [Fact]
    public void Complete_borra_el_diario()
    {
        var plan = MakePlan();
        var j = new CloneJournal(plan, _dir);
        j.MarkLayout();
        Assert.True(File.Exists(j.Path));
        j.Complete();
        Assert.False(File.Exists(CloneJournal.PathFor(plan, _dir)));
    }

    [Fact]
    public void La_huella_cambia_con_el_layout()
    {
        Assert.NotEqual(CloneJournal.ComputeFingerprint(MakePlan(100)), CloneJournal.ComputeFingerprint(MakePlan(200)));
    }
}

public class CloneEngineSinWindowsTests
{
    private static CloneEngine Engine(params DiskInfo[] d) => new(new FakeEnumerator(d), new FakeSnapshots(), new FakeCopy());

    [Fact]
    public void Plan_con_discos_falsos_sin_tocar_el_sistema()
    {
        var e = Engine(SystemGpt(0), EmptyDest(1, 100 * GiB));
        // SystemGpt trae la partición C con letra: HasWinload mira el disco real, pero IsBoot ya decide.
        var plan = e.Plan(new CloneOptions(0, 1, null));
        Assert.True(plan.IsSystemClone);
        Assert.Equal(4, plan.Partitions.Count);
    }

    [Fact]
    public void Plan_rechaza_destino_de_arranque()
    {
        var e = Engine(SystemGpt(0), EmptyDest(1, 100 * GiB));
        Assert.Contains("arranque", Msg(() => e.Plan(new CloneOptions(1, 0, null))));
    }

    [Fact]
    public void Plan_rechaza_disco_inexistente()
    {
        var e = Engine(SystemGpt(0));
        Assert.Contains("No existe", Msg(() => e.Plan(new CloneOptions(0, 7, null))));
    }

    [Fact]
    public async Task RunAsync_aborta_sin_escribir_si_el_Destino_ya_no_es_el_mismo_disco()
    {
        var src = Disk(0, 100 * GiB, PartitionStyleKind.Gpt, new[] { GptNtfs(1, 1, 1000, "D") });
        var dst = EmptyDest(1, 100 * GiB);
        var plan = Plan(src, dst);
        var otro = dst with { Serial = "OTRO" };
        var e = new CloneEngine(new FakeEnumerator(src, otro), new FakeSnapshots(), new FakeCopy()) { JournalDirectory = Path.Combine(Path.GetTempPath(), "nd-x") };
        var r = await e.RunAsync(plan, new NullSink(), CancellationToken.None);
        Assert.True(r.Aborted);
        Assert.Contains("ya no es el del plan", r.AbortReason);
    }

    [Fact]
    public async Task RunAsync_aborta_si_el_Destino_paso_a_ser_de_arranque()
    {
        var src = Disk(0, 100 * GiB, PartitionStyleKind.Gpt, new[] { GptNtfs(1, 1, 1000, "D") });
        var dst = EmptyDest(1, 100 * GiB);
        var plan = Plan(src, dst);
        var e = new CloneEngine(new FakeEnumerator(src, dst with { IsBoot = true }), new FakeSnapshots(), new FakeCopy());
        var r = await e.RunAsync(plan, new NullSink(), CancellationToken.None);
        Assert.True(r.Aborted);
        Assert.Contains("arranque", r.AbortReason);
    }

    [Fact]
    public async Task RunAsync_aborta_si_el_tamano_del_Destino_cambio()
    {
        var src = Disk(0, 100 * GiB, PartitionStyleKind.Gpt, new[] { GptNtfs(1, 1, 1000, "D") });
        var dst = EmptyDest(1, 100 * GiB);
        var plan = Plan(src, dst);
        var e = new CloneEngine(new FakeEnumerator(src, dst with { SizeBytes = 50 * GiB }), new FakeSnapshots(), new FakeCopy());
        Assert.True((await e.RunAsync(plan, new NullSink(), CancellationToken.None)).Aborted);
    }

    private sealed class NullSink : IProgressSink
    {
        public void Report(ProgressInfo p) { }
        public void Log(LogLevel level, string message) { }
    }
}

public class DiskTools_SetOffline_Tests
{
    [Fact]
    public void Offline_con_el_disco_ya_offline_no_llama_a_diskpart()
    {
        int calls = 0;
        DiskTools.SetOffline(5, true, _ => true, _ => calls++, _ => { });
        Assert.Equal(0, calls);
    }

    [Fact]
    public void Online_con_el_disco_ya_online_no_llama_a_diskpart()
    {
        int calls = 0;
        DiskTools.SetOffline(5, false, _ => false, _ => calls++, _ => { });
        Assert.Equal(0, calls);
    }

    [Fact]
    public void Offline_con_el_disco_online_llama_a_diskpart_con_el_disco_pedido()
    {
        string[]? got = null;
        DiskTools.SetOffline(5, true, _ => false, l => got = l, _ => { });
        Assert.Equal(new[] { "select disk 5", "offline disk" }, got);
    }

    [Fact]
    public void Si_diskpart_falla_pero_el_disco_quedo_como_se_pidio_no_lanza()
    {
        int q = 0;
        DiskTools.SetOffline(5, true, _ => q++ == 0 ? false : true, _ => throw new IOException("This disk is already offline"), _ => { });
    }

    [Fact]
    public void Si_diskpart_falla_y_el_disco_no_cambio_lanza()
    {
        Assert.Throws<IOException>(() => DiskTools.SetOffline(5, true, _ => false, _ => throw new IOException("x"), _ => { }));
    }

    [Fact]
    public void Si_no_se_puede_saber_el_estado_se_intenta_con_diskpart()
    {
        int calls = 0;
        DiskTools.SetOffline(5, true, _ => null, _ => calls++, _ => { });
        Assert.Equal(1, calls);
    }
}
