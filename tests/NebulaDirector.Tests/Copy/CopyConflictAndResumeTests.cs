// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Copy;
using NebulaDirector.Core.Hashing;

namespace NebulaDirector.Tests.Copy;

public class CopyConflictAndResumeTests
{
    [Fact]
    public async Task Conflicto_Automatic_crea_nombre_con_numero()
    {
        using var t = new TempTree();
        t.WriteSrc("informe.final.txt", "nuevo");
        File.WriteAllText(t.D("informe.final.txt"), "viejo distinto");

        var r = await Run.Copy(t, ConflictMode.Automatic);

        Assert.False(r.Aborted, r.AbortReason);
        Assert.Equal("viejo distinto", File.ReadAllText(t.D("informe.final.txt")));
        Assert.Equal("nuevo", File.ReadAllText(t.D("informe.final (1).txt")));
        Assert.Contains(r.Entries, e => e.Item == "informe.final.txt" && e.Status == ReportStatus.Ok && e.Reason!.Contains("(1)"));

        // segunda corrida: el original ya está como "(1)" idéntico?  No: el nombre original sigue distinto, entonces va "(2)"
        var r2 = await Run.Copy(t, ConflictMode.Automatic);
        Assert.Equal("nuevo", File.ReadAllText(t.D("informe.final (2).txt")));
        Assert.False(r2.Aborted);
    }

    [Fact]
    public async Task Archivo_identico_en_el_Destino_es_Identical_y_no_pregunta()
    {
        using var t = new TempTree();
        t.WriteSrc("igual.txt", "mismo contenido");
        File.WriteAllText(t.D("igual.txt"), "mismo contenido");
        var resolver = new FixedResolver(ConflictAction.Overwrite, false);

        var r = await Run.Copy(t, ConflictMode.Ask, resolver);

        Assert.Equal(0, resolver.Calls);
        Assert.Contains(r.Entries, e => e.Item == "igual.txt" && e.Status == ReportStatus.Identical);
        Assert.False(File.Exists(t.D("igual (1).txt")));
    }

    [Fact]
    public async Task Ask_con_ApplyToAll_pregunta_una_sola_vez_y_aplica_a_todos()
    {
        using var t = new TempTree();
        foreach (var n in new[] { "a", "b", "c" })
        {
            t.WriteSrc(n + ".txt", "origen " + n);
            File.WriteAllText(t.D(n + ".txt"), "destino distinto " + n);
        }
        var resolver = new FixedResolver(ConflictAction.Overwrite, applyToAll: true);

        var r = await Run.Copy(t, ConflictMode.Ask, resolver, engine: Run.NewEngine(parallel: 1));

        Assert.Equal(1, resolver.Calls);
        foreach (var n in new[] { "a", "b", "c" }) Assert.Equal("origen " + n, File.ReadAllText(t.D(n + ".txt")));
        Assert.Equal(3, r.Entries.Count(e => e.Status == ReportStatus.Ok));
    }

    [Fact]
    public async Task Ask_sin_ApplyToAll_pregunta_por_cada_Conflicto_y_respeta_Skip()
    {
        using var t = new TempTree();
        foreach (var n in new[] { "a", "b" })
        {
            t.WriteSrc(n + ".txt", "origen " + n);
            File.WriteAllText(t.D(n + ".txt"), "destino " + n);
        }
        var resolver = new FixedResolver(ConflictAction.Skip, applyToAll: false);

        var r = await Run.Copy(t, ConflictMode.Ask, resolver);

        Assert.Equal(2, resolver.Calls);
        Assert.Equal("destino a", File.ReadAllText(t.D("a.txt")));
        Assert.Equal(2, r.Entries.Count(e => e.Status == ReportStatus.Skipped));
    }

    [Fact]
    public async Task Ask_CreateNumbered_con_ApplyToAll()
    {
        using var t = new TempTree();
        foreach (var n in new[] { "a", "b" })
        {
            t.WriteSrc(n + ".txt", "origen " + n);
            File.WriteAllText(t.D(n + ".txt"), "destino " + n);
        }
        var resolver = new FixedResolver(ConflictAction.CreateNumbered, applyToAll: true);

        await Run.Copy(t, ConflictMode.Ask, resolver, engine: Run.NewEngine(parallel: 1));

        Assert.Equal(1, resolver.Calls);
        Assert.Equal("origen a", File.ReadAllText(t.D("a (1).txt")));
        Assert.Equal("origen b", File.ReadAllText(t.D("b (1).txt")));
        Assert.Equal("destino a", File.ReadAllText(t.D("a.txt")));
    }

    [Fact]
    public async Task Retomar_tras_cancelar_a_mitad_saltea_lo_verificado_y_recopia_lo_que_cambio()
    {
        using var t = new TempTree();
        for (int i = 0; i < 20; i++) t.WriteSrc($"f{i:00}.txt", $"contenido {i} " + new string('z', 1000 + i));

        // Primera corrida: se cancela después de escribir el sexto archivo.
        using var cts = new CancellationTokenSource();
        var engine1 = Run.NewEngine(parallel: 1);
        int writes1 = 0;
        engine1.AfterWrite = _ => { if (Interlocked.Increment(ref writes1) == 6) cts.Cancel(); };
        var r1 = await Run.Copy(t, engine: engine1, ct: cts.Token);

        Assert.True(r1.Aborted);
        Assert.Contains("Cancelado", r1.AbortReason);
        Assert.True(File.Exists(t.D(@".NebulaDirector\diario.tsv")), "el diario queda para retomar");
        int doneBefore = Directory.GetFiles(t.Dst).Length;
        Assert.InRange(doneBefore, 1, 19);
        Assert.False(File.Exists(t.D("f05.txt")), "el archivo cancelado a mitad no queda a medias");

        // Cambia en el Origen un archivo ya copiado: debe recopiarse y pisar el anterior (no crear "(1)").
        File.WriteAllText(t.S("f00.txt"), "cambió después de copiarse, y más largo");

        var engine2 = Run.NewEngine(parallel: 1);
        var r2 = await Run.Copy(t, engine: engine2);

        Assert.False(r2.Aborted, r2.AbortReason);
        Assert.DoesNotContain(r2.Entries, e => e.Status == ReportStatus.Failed);
        int skipped = r2.Entries.Count(e => e.Status == ReportStatus.Skipped && e.Reason!.Contains("retomado"));
        Assert.Equal(doneBefore - 1, skipped);   // todos los verificados menos el que cambió
        Assert.Equal("cambió después de copiarse, y más largo", File.ReadAllText(t.D("f00.txt")));
        Assert.Empty(Directory.GetFiles(t.Dst, "* (1).*"));
        Assert.Equal(20, Directory.GetFiles(t.Dst).Length);
        for (int i = 1; i < 20; i++)
            Assert.Equal(FileHasher.HashFile(t.S($"f{i:00}.txt")), FileHasher.HashFile(t.D($"f{i:00}.txt")));
        Assert.False(Directory.Exists(t.D(".NebulaDirector")), "terminó sin aborto: el diario se borra");
    }

    [Fact]
    public async Task Verificacion_que_detecta_corrupcion_reintenta_y_despues_aborta()
    {
        using var t = new TempTree();
        t.WriteSrc("a.txt", new string('a', 50_000));
        t.WriteSrc("b.txt", "otro");
        var engine = Run.NewEngine(parallel: 1);
        int corruptions = 0;
        SetHook(engine, dst => { Interlocked.Increment(ref corruptions); Corrupt(dst); });

        var r = await Run.Copy(t, engine: engine, writeRetries: 2);

        Assert.True(r.Aborted);
        Assert.Contains("Verificación distinta", r.AbortReason);
        Assert.Equal(3, corruptions);   // 1 intento + 2 reintentos
        Assert.False(File.Exists(t.D("a.txt")), "no se deja un archivo corrupto en el Destino");
        Assert.False(File.Exists(t.D("b.txt")), "se abortó todo: b no se copia");
        Assert.True(File.Exists(t.D(@".NebulaDirector\diario.tsv")));
    }

    [Fact]
    public async Task Verificacion_que_falla_una_sola_vez_se_recupera_con_el_reintento()
    {
        using var t = new TempTree();
        t.WriteSrc("a.txt", new string('a', 50_000));
        var engine = Run.NewEngine(parallel: 1);
        int n = 0;
        SetHook(engine, dst => { if (Interlocked.Increment(ref n) == 1) Corrupt(dst); });

        var r = await Run.Copy(t, engine: engine, writeRetries: 2);

        Assert.False(r.Aborted, r.AbortReason);
        Assert.Equal(2, n);
        Assert.Contains(r.Entries, e => e.Item == "a.txt" && e.Status == ReportStatus.Ok);
        Assert.Equal(new string('a', 50_000), File.ReadAllText(t.D("a.txt")));
    }

    private static void SetHook(CopyEngine e, Action<string> hook) => e.AfterWrite = hook;

    private static void Corrupt(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        fs.Position = 0;
        int b = fs.ReadByte();
        fs.Position = 0;
        fs.WriteByte((byte)(b ^ 0xFF));
        fs.Flush(true);
    }
}
