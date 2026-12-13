// SPDX-License-Identifier: GPL-3.0-or-later
using System.Buffers.Binary;
using NebulaDirector.Core.Clone;
using NebulaDirector.Core.Contracts;
using static NebulaDirector.Tests.Clone.CloneFakes;

namespace NebulaDirector.Tests.Clone;

public class CloneSafetyTests
{
    [Fact]
    public void Etiqueta_se_sanea_a_caracteres_simples_y_32_como_maximo()
    {
        Assert.Equal("Datos 1_x-y", CloneSafety.SanitizeLabel("Datos 1_x-y"));
        var mala = "A\"\nselect disk 0\nclean\nB";
        var limpia = CloneSafety.SanitizeLabel(mala);
        Assert.DoesNotContain('"', limpia);
        Assert.DoesNotContain('\n', limpia);
        Assert.Equal("Aselect disk 0cleanB", limpia);
        Assert.Equal(32, CloneSafety.SanitizeLabel(new string('a', 100)).Length);
        Assert.Equal("", CloneSafety.SanitizeLabel(null));
    }

    [Fact]
    public void Solo_se_aceptan_ntfs_fat32_y_letras_A_a_Z()
    {
        Assert.Equal("ntfs", CloneSafety.CheckFs("ntfs"));
        Assert.Throws<ArgumentException>(() => CloneSafety.CheckFs("ntfs quick\nclean"));
        Assert.Equal("Z", CloneSafety.CheckLetter("Z"));
        Assert.Throws<ArgumentException>(() => CloneSafety.CheckLetter("z"));
        Assert.Throws<ArgumentException>(() => CloneSafety.CheckLetter("C\nclean"));
    }

    [Fact]
    public void Identidad_compara_tamano_modelo_serie_y_UniqueId()
    {
        var a = EmptyDest(1, 100 * GiB) with { UniqueId = "AAA" };
        Assert.True(CloneSafety.Same(a, a with { }));
        Assert.False(CloneSafety.Same(a, a with { UniqueId = "BBB" }));
        Assert.False(CloneSafety.Same(a, a with { Serial = "OTRA" }));
        Assert.False(CloneSafety.Same(a, a with { SizeBytes = 99 * GiB }));
        Assert.False(CloneSafety.Same(a, a with { Model = "Otro" }));
        Assert.True(CloneSafety.Same(a, a with { Model = "  " + a.Model.ToUpperInvariant() + " " }));
    }

    [Fact]
    public void Disco_sin_serie_ni_UniqueId_no_tiene_identidad()
    {
        var sin = EmptyDest(1, 100 * GiB) with { Serial = null, UniqueId = null };
        Assert.False(CloneSafety.HasIdentity(sin));
        Assert.True(CloneSafety.HasIdentity(sin with { UniqueId = "X" }));
        Assert.True(CloneSafety.HasIdentity(sin with { Serial = "S" }));
    }

    [Fact]
    public void El_planner_rechaza_un_Destino_sin_identidad_y_acepta_uno_con_UniqueId()
    {
        var src = Disk(0, 100 * GiB, PartitionStyleKind.Gpt, new[] { GptNtfs(1, 1, 1000, "D") });
        var sin = EmptyDest(1, 100 * GiB) with { Serial = null, UniqueId = null };
        Assert.Contains("UniqueId", Msg(() => Plan(src, sin)));
        Assert.NotNull(Plan(src, sin with { UniqueId = "{abc}" }));
    }

    [Fact]
    public void Particiones_del_Origen_se_comparan_por_numero_offset_y_largo()
    {
        var p = new[] { GptNtfs(1, 1, 100), GptNtfs(2, 101, 100) };
        Assert.True(CloneSafety.SamePartitions(p, p.Reverse().ToArray()));
        Assert.False(CloneSafety.SamePartitions(p, new[] { p[0] }));
        Assert.False(CloneSafety.SamePartitions(p, new[] { p[0], p[1] with { Length = p[1].Length + 1 } }));
    }

    [Fact]
    public void Ruta_de_dispositivo_de_volumenes()
    {
        Assert.Equal(@"\\.\Volume{abc}", CloneSafety.ToDevicePath(@"\\?\Volume{abc}\"));
        Assert.Equal(@"\\.\D:", CloneSafety.ToDevicePath(@"D:\"));
    }

    private static byte[] Extents(params (int Disk, long Off, long Len)[] e)
    {
        var b = new byte[8 + e.Length * 24];
        BinaryPrimitives.WriteUInt32LittleEndian(b, (uint)e.Length);
        for (int i = 0; i < e.Length; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(8 + i * 24), e[i].Disk);
            BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(16 + i * 24), e[i].Off);
            BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(24 + i * 24), e[i].Len);
        }
        return b;
    }

    [Fact]
    public void Volumen_del_Origen_se_comprueba_contra_disco_y_offset()
    {
        var buf = Extents((2, 1048576, 5000));
        var ext = CloneSafety.ParseExtents(buf, buf.Length);
        Assert.Single(ext);
        Assert.Null(CloneSafety.CheckVolumeIsPartition(ext, 2, 1048576));
        Assert.Contains("disco 2", CloneSafety.CheckVolumeIsPartition(ext, 3, 1048576));
        Assert.Contains("empieza", CloneSafety.CheckVolumeIsPartition(ext, 2, 4096));
        var dos = CloneSafety.ParseExtents(Extents((2, 0, 1), (2, 10, 1)), 56);
        Assert.Contains("2 tramos", CloneSafety.CheckVolumeIsPartition(dos, 2, 0));
        Assert.Empty(CloneSafety.ParseExtents(new byte[4], 4));
    }

    [Fact]
    public void El_sistema_de_archivos_tiene_que_entrar_en_la_particion_del_Destino()
    {
        Assert.True(CloneSafety.FitsInPartition(1000, 4096, 1000 * 4096));
        Assert.False(CloneSafety.FitsInPartition(1001, 4096, 1000 * 4096));
        Assert.False(CloneSafety.FitsInPartition(0, 4096, 1000));
    }

    private static byte[] Boot(string oem, uint hidden = 2048)
    {
        var b = new byte[512];
        System.Text.Encoding.ASCII.GetBytes(oem).CopyTo(b, 3);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0x1C), hidden);
        return b;
    }

    [Fact]
    public void HiddenSectors_se_corrige_solo_en_sectores_NTFS_y_solo_si_cambia()
    {
        var b = Boot("NTFS    ", 2048);
        Assert.True(CloneSafety.PatchHiddenSectors(b, 4096));
        Assert.Equal(4096u, BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(0x1C)));
        Assert.False(CloneSafety.PatchHiddenSectors(b, 4096));
        var fat = Boot("MSDOS5.0", 1);
        Assert.False(CloneSafety.PatchHiddenSectors(fat, 4096));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(fat.AsSpan(0x1C)));
    }

    [Fact]
    public void BitLocker_se_detecta_por_el_sector_de_arranque()
    {
        Assert.True(CloneSafety.IsBitLockerBoot(Boot("-FVE-FS-")));
        Assert.False(CloneSafety.IsBitLockerBoot(Boot("NTFS    ")));
        Assert.True(CloneSafety.IsNtfsBoot(Boot("NTFS    ")));
    }

    [Fact]
    public void Sin_el_primer_sector_el_de_arranque_queda_para_el_final()
    {
        var ext = new List<CloneExtent> { new(0, 1000, 4096), new(8192, 9192, 4096) };
        var r = CloneSafety.WithoutFirstSector(ext, 0, 512);
        Assert.Equal(new CloneExtent(512, 1512, 3584), r[0]);
        Assert.Equal(ext[1], r[1]);
        // Un tramo que es solo el sector de arranque desaparece.
        Assert.Single(CloneSafety.WithoutFirstSector(new[] { new CloneExtent(0, 5, 512), new CloneExtent(4096, 4101, 512) }, 0, 512));
        // Ningún byte de los datos se pierde ni se duplica.
        Assert.Equal(ext.Sum(e => e.Length) - 512, r.Sum(e => e.Length));
    }
}

public class CloneJournalDescarteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nd-test-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static ClonePlan MakePlan() => Plan(SystemGpt(0), EmptyDest(1, 100 * GiB), used: 1 * GiB);

    [Fact]
    public void Una_particion_a_medias_se_descarta_entera_y_el_descarte_sobrevive_al_reinicio()
    {
        var plan = MakePlan();
        using (var j = new CloneJournal(plan, _dir))
        {
            j.MarkLayout();
            j.MarkVerified(1000, 10); j.MarkVerified(2000, 10); j.MarkVerified(5000, 10);
            j.Discard(1000, 3000);                     // la partición [1000, 3000) quedó a medias
            Assert.False(j.IsVerified(1000, 10));
            Assert.False(j.IsVerified(2000, 10));
            Assert.True(j.IsVerified(5000, 10));       // otra partición: no se toca
            j.MarkVerified(1000, 10);                  // el intento nuevo la vuelve a escribir
        }
        using var j2 = new CloneJournal(plan, _dir);
        Assert.True(j2.Resumed);
        Assert.True(j2.IsVerified(1000, 10));          // lo del intento nuevo vale
        Assert.False(j2.IsVerified(2000, 10));         // lo del intento viejo no vuelve
        Assert.True(j2.IsVerified(5000, 10));
    }

    [Fact]
    public void Una_particion_completa_se_marca_con_su_bandera()
    {
        var plan = MakePlan();
        using (var j = new CloneJournal(plan, _dir)) { j.MarkLayout(); j.MarkFlag("done2"); }
        using var j2 = new CloneJournal(plan, _dir);
        Assert.True(j2.HasFlag("done2"));
        Assert.False(j2.HasFlag("done3"));
    }
}

public class ShortNamesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nd-sn-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private sealed class Sink : IProgressSink
    {
        public readonly List<ProgressInfo> Reports = new();
        public void Report(ProgressInfo p) { lock (Reports) Reports.Add(p); }
        public void Log(LogLevel level, string message) { }
    }

    [Fact]
    public void Comparar_solo_pide_cambios_donde_el_nombre_corto_difiere()
    {
        var src = new List<ShortNames.Entry>
        {
            new("archivo largo uno.txt", "ARCHIV~1.TXT", false),
            new("archivo largo dos.txt", "ARCHIV~2.TXT", false),
            new("corto.txt", "", false),
            new("falta en destino.txt", "FALTAE~1.TXT", false),
            new("Carpeta Larga", "CARPET~1", true),
        };
        var dst = new List<ShortNames.Entry>
        {
            new("ARCHIVO LARGO UNO.TXT", "archiv~1.txt", false),   // igual (sin distinguir mayúsculas)
            new("archivo largo dos.txt", "ARCHIV~3.TXT", false),   // distinto: hay que ponerlo
            new("corto.txt", "", false),
            new("Carpeta Larga", "CARPET~1", true),
        };
        var plan = ShortNames.Compare(src, dst);
        Assert.Equal(2, plan.Same);
        Assert.Equal(1, plan.Missing);
        Assert.Equal(new[] { ("archivo largo dos.txt", "ARCHIV~2.TXT") }, plan.ToSet.ToArray());
    }

    [Fact]
    public void Listar_devuelve_nombre_corto_y_marca_las_carpetas_reales()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "carpeta con nombre largo"));
        File.WriteAllText(Path.Combine(_dir, "archivo con nombre largo.txt"), "x");
        var lista = ShortNames.List(_dir)!;
        Assert.Equal(2, lista.Count);
        Assert.True(lista.Single(e => e.Name == "carpeta con nombre largo").IsDir);
        Assert.False(lista.Single(e => e.Name == "archivo con nombre largo.txt").IsDir);
        // Con 8.3 apagado en el volumen no hay nombres cortos: solo se comprueba que, si hay, sean válidos.
        Assert.All(lista, e => Assert.True(e.Alt.Length <= 12));
        Assert.Null(ShortNames.List(Path.Combine(_dir, "no existe")));
    }

    [Fact]
    public void Dos_arboles_iguales_no_necesitan_cambios_y_se_informa_el_avance()
    {
        // Mide la pasada completa sin admin: mismas carpetas y archivos creados en el mismo orden dan los mismos nombres cortos.
        const int dirs = 60, files = 40;
        string src = Path.Combine(_dir, "src"), dst = Path.Combine(_dir, "dst");
        foreach (var root in new[] { src, dst })
            for (int d = 0; d < dirs; d++)
            {
                string dir = Path.Combine(root, "carpeta con nombre largo " + d);
                Directory.CreateDirectory(dir);
                for (int f = 0; f < files; f++) File.WriteAllText(Path.Combine(dir, "archivo con nombre largo " + f + ".txt"), "");
            }
        var sink = new Sink();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = ShortNames.Apply(src, dst, CancellationToken.None, null, sink);
        sw.Stop();
        Console.WriteLine($"ShortNames.Apply: {dirs * (files + 1) + dirs} nombres, {sw.ElapsedMilliseconds} ms");
        Assert.Equal(0, r.Failed);
        Assert.Equal(0, r.Applied);                            // nada que cambiar: no se abrió ningún archivo
        Assert.True(sink.Reports.Count > 0);
        var ultimo = sink.Reports[^1];
        Assert.Equal(ShortNames.Phase, ultimo.Phase);
        Assert.Equal(dirs + 1, ultimo.ItemsDone);              // la raíz y las carpetas
        Assert.Equal(dirs + 1, ultimo.ItemsTotal);
    }
}
