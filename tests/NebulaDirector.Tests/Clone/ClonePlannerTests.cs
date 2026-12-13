// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Clone;
using NebulaDirector.Core.Contracts;
using static NebulaDirector.Tests.Clone.CloneFakes;

namespace NebulaDirector.Tests.Clone;

public class ClonePlannerTests
{
    // ---- validaciones

    [Fact]
    public void Rechaza_destino_de_arranque()
    {
        var src = Disk(1, 100 * GiB, PartitionStyleKind.Gpt, new[] { GptNtfs(1, 1, 1000, "D") });
        var dst = Disk(0, 100 * GiB, PartitionStyleKind.Gpt, new[] { GptNtfs(1, 1, 1000, "C") }, boot: true);
        Assert.Contains("arranque", Msg(() => Plan(src, dst)));
    }

    [Fact]
    public void Rechaza_destino_de_sistema()
    {
        var src = Disk(1, 100 * GiB, PartitionStyleKind.Gpt, new[] { GptNtfs(1, 1, 1000, "D") });
        var dst = Disk(0, 100 * GiB, PartitionStyleKind.Gpt, Array.Empty<PartitionInfo>(), system: true);
        Assert.Contains("sistema", Msg(() => Plan(src, dst)));
    }

    [Fact]
    public void Rechaza_origen_igual_destino()
    {
        var d = Disk(2, 100 * GiB, PartitionStyleKind.Gpt, new[] { GptNtfs(1, 1, 1000, "D") });
        Assert.Contains("mismo disco", Msg(() => Plan(d, d)));
    }

    [Fact]
    public void Rechaza_origen_sin_tabla_o_en_blanco()
    {
        var raw = Disk(1, 100 * GiB, PartitionStyleKind.Raw, Array.Empty<PartitionInfo>());
        Assert.Contains("nada que clonar", Msg(() => Plan(raw, EmptyDest(2, 100 * GiB))));
    }

    [Fact]
    public void Rechaza_numeros_que_no_coinciden_con_las_opciones()
    {
        var src = SystemGpt(0); var dst = EmptyDest(1, 100 * GiB);
        var o = new CloneOptions(5, 1, null);
        Assert.Throws<InvalidOperationException>(() => ClonePlanner.Plan(o, src, dst, _ => false, _ => 0));
    }

    [Fact]
    public void Rechaza_sectores_logicos_distintos()
    {
        var src = SystemGpt(0);
        var dst = EmptyDest(1, 100 * GiB, logical: 4096, physical: 4096);
        Assert.Contains("4096", Msg(() => Plan(src, dst)));
    }

    [Fact]
    public void Rechaza_particiones_extendidas()
    {
        var src = Disk(1, 100 * GiB, PartitionStyleKind.Mbr, new[]
        {
            MbrNtfs(1, MiB, 1000 * MiB, "D"), MbrNtfs(2, 1001 * MiB, 5000 * MiB, null, type: 0x0F),
        });
        Assert.Contains("extendidas", Msg(() => Plan(src, EmptyDest(2, 100 * GiB, PartitionStyleKind.Mbr))));
    }

    [Fact]
    public void Rechaza_convertir_a_Raw()
    {
        Assert.Throws<InvalidOperationException>(() => Plan(SystemGpt(0), EmptyDest(1, 100 * GiB), PartitionStyleKind.Raw));
    }

    // ---- Clon de sistema

    [Fact]
    public void Detecta_clon_de_sistema_por_IsBoot()
    {
        var plan = Plan(SystemGpt(0, boot: true), EmptyDest(1, 100 * GiB));
        Assert.True(plan.IsSystemClone);
    }

    [Fact]
    public void Detecta_clon_de_sistema_por_winload()
    {
        var src = Disk(1, 100 * GiB, PartitionStyleKind.Gpt, new[] { GptNtfs(1, 1, 5000, "E") });
        var plan = Plan(src, EmptyDest(2, 100 * GiB), winload: p => p.DriveLetter == "E");
        Assert.True(plan.IsSystemClone);
    }

    [Fact]
    public void Disco_de_datos_no_es_clon_de_sistema()
    {
        var src = Disk(1, 100 * GiB, PartitionStyleKind.Gpt, new[] { GptNtfs(1, 1, 5000, "E") });
        Assert.False(Plan(src, EmptyDest(2, 100 * GiB)).IsSystemClone);
    }

    // ---- mismo tamaño

    [Fact]
    public void Igual_tamano_conserva_el_layout_sin_crecer_ni_achicar()
    {
        var src = SystemGpt(0); var dst = EmptyDest(1, 100 * GiB);
        var plan = Plan(src, dst);
        Assert.Equal(PartitionStyleKind.Gpt, plan.TargetStyle);
        Assert.Equal(4, plan.Partitions.Count);
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(src.Partitions[i].Offset, plan.Partitions[i].NewOffset);
            Assert.Equal(src.Partitions[i].Length, plan.Partitions[i].NewLength);
            Assert.False(plan.Partitions[i].Grow);
            Assert.False(plan.Partitions[i].Shrink);
        }
    }

    [Fact]
    public void Metodos_EFI_MSR_Recovery_son_Raw_y_NTFS_con_volumen_es_Bloques()
    {
        var plan = Plan(SystemGpt(0), EmptyDest(1, 100 * GiB));
        Assert.Equal(new[] { "Raw", "Raw", "Bloques", "Raw" }, plan.Partitions.Select(p => p.Method).ToArray());
    }

    [Fact]
    public void FAT32_con_letra_se_copia_Raw_con_advertencia()
    {
        var fat = new PartitionInfo(1, MiB, 1000 * MiB, ClonePlanner.GptBasicData, Guid.NewGuid(), null, false, "F", "FAT32", @"\\?\Volume{x}\");
        var src = Disk(1, 100 * GiB, PartitionStyleKind.Gpt, new[] { fat });
        var plan = Plan(src, EmptyDest(2, 100 * GiB));
        Assert.Equal("Raw", plan.Partitions[0].Method);
        Assert.Contains(plan.Warnings, w => w.Contains("sin Instantánea"));
    }

    // ---- destino más grande

    [Fact]
    public void Destino_mas_grande_crece_la_de_datos_mas_grande_y_Recovery_va_al_final()
    {
        var src = SystemGpt(0); var dst = EmptyDest(1, 200 * GiB);
        var plan = Plan(src, dst);
        var win = plan.Partitions[2];
        var rec = plan.Partitions[3];
        Assert.True(win.Grow);
        Assert.Equal(src.Partitions[2].Length + 102400 * MiB, win.NewLength);
        Assert.False(rec.Grow);
        Assert.Equal(1000 * MiB, rec.NewLength);
        Assert.Equal(win.NewOffset + win.NewLength, rec.NewOffset);                     // pegada a Windows
        Assert.True(rec.NewOffset + rec.NewLength <= dst.SizeBytes - 33 * 512);
        Assert.True(dst.SizeBytes - 33 * 512 - (rec.NewOffset + rec.NewLength) < 2 * MiB);  // al final del disco
        Assert.Contains(plan.Warnings, w => w.Contains("crece"));
    }

    [Fact]
    public void Destino_mas_grande_sin_particion_NTFS_deja_espacio_sin_asignar_con_aviso()
    {
        var src = Disk(1, 100 * GiB, PartitionStyleKind.Gpt, new[] { Efi(1, 1, 100) });
        var plan = Plan(src, EmptyDest(2, 200 * GiB));
        Assert.DoesNotContain(plan.Partitions, p => p.Grow);
        Assert.Contains(plan.Warnings, w => w.Contains("sin asignar"));
    }

    [Fact]
    public void Crece_la_mas_grande_aunque_no_sea_la_primera()
    {
        var src = Disk(1, 100 * GiB, PartitionStyleKind.Gpt, new[]
        {
            GptNtfs(1, 1, 10000, "D"), GptNtfs(2, 10001, 50000, "E"),
        });
        var plan = Plan(src, EmptyDest(2, 200 * GiB));
        Assert.False(plan.Partitions[0].Grow);
        Assert.True(plan.Partitions[1].Grow);
    }

    [Fact]
    public void Las_particiones_de_datos_MBR_tambien_crecen()
    {
        var src = Disk(1, 100 * GiB, PartitionStyleKind.Mbr, new[] { MbrNtfs(1, 1 * MiB, 80 * GiB, "D", active: true) });
        var plan = Plan(src, EmptyDest(2, 300 * GiB, PartitionStyleKind.Mbr));
        Assert.True(plan.Partitions[0].Grow);
        Assert.True(plan.Partitions[0].NewLength > 290 * GiB);
        Assert.Equal(PartitionStyleKind.Mbr, plan.TargetStyle);
    }

    // ---- destino más chico

    [Fact]
    public void Destino_mas_chico_achica_la_NTFS_y_usa_Archivos()
    {
        var src = SystemGpt(0); var dst = EmptyDest(1, 50 * GiB);
        var plan = Plan(src, dst, used: 20 * GiB, winload: p => p.DriveLetter == "C");
        var win = plan.Partitions[2];
        Assert.True(win.Shrink);
        Assert.Equal("Archivos", win.Method);
        Assert.True(win.NewLength >= 20 * GiB);
        Assert.True(win.NewLength < src.Partitions[2].Length);
        var last = plan.Partitions[^1];
        Assert.True(last.NewOffset + last.NewLength <= dst.SizeBytes - 33 * 512);
        Assert.Equal("Raw", plan.Partitions[3].Method);
        Assert.Contains(plan.Warnings, w => w.Contains("Archivos"));
        Assert.Contains(plan.Warnings, w => w.Contains("Windows") && w.Contains("archivos"));
    }

    [Fact]
    public void Destino_mas_chico_deja_margen_sobre_lo_usado()
    {
        var plan = Plan(SystemGpt(0), EmptyDest(1, 50 * GiB), used: 20 * GiB);
        Assert.True(plan.Partitions[2].NewLength >= 20 * GiB + 64 * MiB);
    }

    [Fact]
    public void Si_los_datos_no_entran_es_error_claro()
    {
        var msg = Msg(() => Plan(SystemGpt(0), EmptyDest(1, 50 * GiB), used: 60 * GiB));
        Assert.Contains("No entra", msg);
        Assert.Contains("GB", msg);
    }

    [Fact]
    public void Si_no_se_pudo_medir_lo_usado_es_error()
    {
        Assert.Contains("medir", Msg(() => Plan(SystemGpt(0), EmptyDest(1, 50 * GiB), used: null)));
    }

    [Fact]
    public void Si_no_hay_NTFS_para_achicar_es_error()
    {
        var src = Disk(1, 100 * GiB, PartitionStyleKind.Gpt, new[] { Efi(1, 1, 100), GptRecovery(2, 101, 60000) });
        Assert.Contains("no entran", Msg(() => Plan(src, EmptyDest(2, 50 * GiB), used: 1)));
    }

    [Fact]
    public void Si_las_particiones_fijas_ya_no_entran_es_error()
    {
        var src = Disk(1, 100 * GiB, PartitionStyleKind.Gpt, new[] { GptRecovery(1, 1, 40000), GptNtfs(2, 40001, 20000, "D") });
        Assert.Contains("No entra", Msg(() => Plan(src, EmptyDest(2, 30 * GiB), used: 1 * GiB)));
    }

    // ---- conversión

    [Fact]
    public void MBR_a_GPT_agrega_EFI_y_MSR_al_principio()
    {
        var src = Disk(1, 100 * GiB, PartitionStyleKind.Mbr, new[]
        {
            MbrNtfs(1, MiB, 500 * MiB, "S", active: true), MbrNtfs(2, 501 * MiB, 90 * GiB, "C"),
        }, boot: true);
        var plan = Plan(src, EmptyDest(2, 100 * GiB, PartitionStyleKind.Gpt), PartitionStyleKind.Gpt);
        Assert.Equal(PartitionStyleKind.Gpt, plan.TargetStyle);
        Assert.Equal(4, plan.Partitions.Count);
        Assert.Equal(ClonePlanner.GptEfi, plan.Partitions[0].Source.GptType);
        Assert.Equal(ClonePlanner.EfiSize, plan.Partitions[0].NewLength);
        Assert.Equal("Nueva", plan.Partitions[0].Method);
        Assert.Equal(ClonePlanner.GptMsr, plan.Partitions[1].Source.GptType);
        Assert.Equal(ClonePlanner.MsrSize, plan.Partitions[1].NewLength);
        Assert.Equal(MiB, plan.Partitions[0].NewOffset);
        Assert.Equal(261 * MiB, plan.Partitions[1].NewOffset);
        Assert.Equal(277 * MiB, plan.Partitions[2].NewOffset);
        Assert.Equal(2, plan.Partitions.Count(p => p.Method != "Nueva"));
    }

    [Fact]
    public void MBR_a_GPT_en_disco_chico_achica_para_hacer_lugar()
    {
        // 100 GiB con la última casi llena: al sumar EFI+MSR hay que achicar
        var src = Disk(1, 100 * GiB, PartitionStyleKind.Mbr, new[] { MbrNtfs(1, MiB, 100 * GiB - 2 * MiB, "C", active: true) });
        var plan = Plan(src, EmptyDest(2, 100 * GiB, PartitionStyleKind.Gpt), PartitionStyleKind.Gpt, used: 10 * GiB);
        var data = plan.Partitions.Single(p => p.Method != "Nueva");
        Assert.True(data.Shrink);
        Assert.Equal("Archivos", data.Method);
    }

    [Fact]
    public void GPT_a_MBR_reemplaza_EFI_por_sistema_NTFS_y_descarta_MSR()
    {
        var src = SystemGpt(0);
        var plan = Plan(src, EmptyDest(1, 100 * GiB, PartitionStyleKind.Mbr), PartitionStyleKind.Mbr, used: 10 * GiB);
        Assert.Equal(PartitionStyleKind.Mbr, plan.TargetStyle);
        Assert.Equal(3, plan.Partitions.Count);
        Assert.Equal("Nueva", plan.Partitions[0].Method);
        Assert.Equal(ClonePlanner.MbrSystemSize, plan.Partitions[0].NewLength);
        Assert.DoesNotContain(plan.Partitions, p => ClonePlanner.IsMsr(p.Source));
        Assert.Contains(plan.Warnings, w => w.Contains("MSR"));
        Assert.Contains(plan.Warnings, w => w.Contains("EFI"));
    }

    [Fact]
    public void GPT_a_MBR_con_mas_de_4_particiones_es_error()
    {
        var src = Disk(1, 100 * GiB, PartitionStyleKind.Gpt, new[]
        {
            GptNtfs(1, 1, 1000, "D"), GptNtfs(2, 1001, 1000, "E"), GptNtfs(3, 2001, 1000, "F"),
            GptNtfs(4, 3001, 1000, "G"), GptNtfs(5, 4001, 1000, "H"),
        });
        Assert.Contains("4 primarias", Msg(() => Plan(src, EmptyDest(2, 100 * GiB, PartitionStyleKind.Mbr), PartitionStyleKind.Mbr)));
    }

    [Fact]
    public void GPT_a_MBR_con_disco_de_mas_de_2TiB_es_error()
    {
        var src = Disk(1, 100 * GiB, PartitionStyleKind.Gpt, new[] { GptNtfs(1, 1, 1000, "D") });
        var big = EmptyDest(2, 3 * 1024 * GiB, PartitionStyleKind.Gpt);
        Assert.Contains("2 TB", Msg(() => Plan(src, big, PartitionStyleKind.Mbr)));
    }

    [Fact]
    public void GPT_a_MBR_justo_en_2TiB_es_valido()
    {
        var src = Disk(1, 100 * GiB, PartitionStyleKind.Gpt, new[] { GptNtfs(1, 1, 1000, "D") });
        var dst = EmptyDest(2, ClonePlanner.TwoTiB, PartitionStyleKind.Gpt);
        Assert.Equal(PartitionStyleKind.Mbr, Plan(src, dst, PartitionStyleKind.Mbr).TargetStyle);
    }

    [Fact]
    public void Convertir_al_mismo_estilo_no_cambia_nada()
    {
        var plan = Plan(SystemGpt(0), EmptyDest(1, 100 * GiB), PartitionStyleKind.Gpt);
        Assert.Equal(4, plan.Partitions.Count);
        Assert.DoesNotContain(plan.Partitions, p => p.Method == "Nueva");
    }

    // ---- alineación y sectores

    [Fact]
    public void Todos_los_offsets_quedan_alineados_a_1MiB_aunque_el_origen_no_lo_este()
    {
        // Origen MBR viejo: primera partición en el sector 63 y largos que no son múltiplo de 1 MiB.
        var src = Disk(1, 100 * GiB, PartitionStyleKind.Mbr, new[]
        {
            MbrNtfs(1, 63 * 512, 5000 * MiB + 4096, "D"),
            MbrNtfs(2, 63 * 512 + 5000 * MiB + 4096, 3000 * MiB + 512, null, type: 0x27),
        });
        var plan = Plan(src, EmptyDest(2, 100 * GiB, PartitionStyleKind.Mbr));
        Assert.All(plan.Partitions, p => Assert.Equal(0, p.NewOffset % MiB));
        Assert.True(plan.Partitions[0].NewOffset >= MiB);
        for (int i = 1; i < plan.Partitions.Count; i++)
            Assert.True(plan.Partitions[i].NewOffset >= plan.Partitions[i - 1].NewOffset + plan.Partitions[i - 1].NewLength);
    }

    [Fact]
    public void Layout_512e_usa_33_sectores_de_512_para_la_GPT_de_respaldo()
    {
        Assert.Equal(100 * GiB - 33 * 512, ClonePlanner.UsableEnd(EmptyDest(1, 100 * GiB, logical: 512, physical: 4096), PartitionStyleKind.Gpt));
    }

    [Fact]
    public void Layout_4Kn_usa_33_sectores_de_4096_y_planifica_igual()
    {
        long size = 100 * GiB;
        var src = Disk(0, size, PartitionStyleKind.Gpt, new[]
        {
            Efi(1, 1, 100), Msr(2, 101, 16), GptNtfs(3, 117, size / MiB - 117 - 1000 - 1, "D"), GptRecovery(4, size / MiB - 1001, 1000),
        }, logical: 4096, physical: 4096);
        var dst = EmptyDest(1, 200 * GiB, logical: 4096, physical: 4096);
        Assert.Equal(200 * GiB - 33 * 4096, ClonePlanner.UsableEnd(dst, PartitionStyleKind.Gpt));
        var plan = Plan(src, dst);
        Assert.True(plan.Partitions[2].Grow);
        Assert.All(plan.Partitions, p => { Assert.Equal(0, p.NewOffset % 4096); Assert.Equal(0, p.NewOffset % MiB); });
        var last = plan.Partitions[^1];
        Assert.True(last.NewOffset + last.NewLength <= dst.SizeBytes - 33 * 4096);
    }

    [Fact]
    public void Advierte_que_se_borra_el_Destino_si_tenia_particiones()
    {
        var dst = Disk(1, 100 * GiB, PartitionStyleKind.Gpt, new[] { GptNtfs(1, 1, 1000, "Z") });
        Assert.Contains(Plan(SystemGpt(0), dst).Warnings, w => w.Contains("borra"));
    }
}
