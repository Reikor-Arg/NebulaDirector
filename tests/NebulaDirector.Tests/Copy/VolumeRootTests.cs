// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Native;

namespace NebulaDirector.Tests.Copy;

public class VolumeRootTests
{
    [Theory]
    [InlineData(@"D:", @"D:\")]
    [InlineData(@"D:\", @"D:\")]
    [InlineData(@"\\?\D:", @"\\?\D:\")]
    [InlineData(@"\\?\D:\", @"\\?\D:\")]
    [InlineData(@"\\?\Volume{12345678-1234-1234-1234-123456789abc}", @"\\?\Volume{12345678-1234-1234-1234-123456789abc}\")]
    [InlineData(@"\\?\Volume{12345678-1234-1234-1234-123456789abc}\", @"\\?\Volume{12345678-1234-1234-1234-123456789abc}\")]
    [InlineData(@"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy7", @"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy7\")]
    [InlineData(@"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy7\", @"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy7\")]
    public void Normalize_deja_toda_raiz_con_barra_final(string entrada, string esperado)
    {
        Assert.True(LongPath.IsVolumeRoot(entrada));
        Assert.Equal(esperado, LongPath.Normalize(entrada));
    }

    [Theory]
    [InlineData(@"D:\carpeta")]
    [InlineData(@"\\?\D:\carpeta\")]
    [InlineData(@"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy7\x")]
    public void Una_carpeta_no_es_raiz(string entrada)
    {
        Assert.False(LongPath.IsVolumeRoot(entrada));
        Assert.False(LongPath.IsVolumeRoot(LongPath.Normalize(entrada)));
    }

    [Fact]
    public void Una_carpeta_normalizada_no_pierde_su_forma()
    {
        Assert.Equal(@"D:\carpeta", LongPath.Normalize(@"D:\carpeta"));
        Assert.Equal(@"D:\carpeta", LongPath.Normalize(@"D:\carpeta\"[..^1]));
    }

    // ---- Con subst: raíces reales sin admin ----

    private static bool Subst(string args)
    {
        try
        {
            var psi = new ProcessStartInfo("subst.exe", args) { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(psi)!;
            p.WaitForExit();
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    /// <summary>Dos raíces (Origen y Destino) montadas con subst sobre carpetas de prueba. Se desmontan siempre en Dispose.</summary>
    private sealed class Raices : IDisposable
    {
        private readonly List<char> _letras = new();
        public TempTree Tree { get; } = new();
        public string SrcDir => Tree.Src;
        public string DstDir => Tree.Dst;
        public char SrcLetter { get; }
        public char DstLetter { get; }

        // Un proceso de prueba concurrente (otra corrida de dotnet test, una VM) puede tomar una letra entre
        // leer las unidades y llamar a subst: si subst falla se prueba la siguiente letra libre.
        public Raices()
        {
            try
            {
                SrcLetter = MontarLibre(SrcDir, ' ');
                DstLetter = MontarLibre(DstDir, SrcLetter);
            }
            catch { Dispose(); throw; }
        }

        private char MontarLibre(string dir, char excluida)
        {
            var usadas = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
            foreach (var c in Enumerable.Range('G', 'Z' - 'G' + 1).Select(c => (char)c).Reverse())
            {
                if (usadas.Contains(c) || c == excluida) continue;
                if (!Subst($"{c}: \"{dir}\"")) continue;
                _letras.Add(c);
                return c;
            }
            throw new InvalidOperationException("No hay letras libres para subst");
        }

        public void Dispose()
        {
            foreach (var l in _letras) Subst($"{l}: /d");
            Tree.Dispose();
        }
    }

    private static bool SubstDisponible()
    {
        try { using var r = new Raices(); return true; }
        catch { return false; }
    }

    private static async Task<Report> Copiar(string origen, string destino)
    {
        var opts = new CopyOptions(origen, destino, ConflictMode.Automatic, UseSnapshot: false, ReadRetries: 1, WriteRetries: 1);
        return await Run.NewEngine().RunAsync(opts, new FixedResolver(ConflictAction.Skip, false), new TestProgress(), CancellationToken.None);
    }

    private static void PrepararOrigen(string dir)
    {
        Directory.CreateDirectory(Path.Combine(dir, "sub", "hondo"));
        File.WriteAllText(Path.Combine(dir, "a.txt"), "hola");
        File.WriteAllText(Path.Combine(dir, "sub", "b.txt"), "bbb");
        File.WriteAllText(Path.Combine(dir, "sub", "hondo", "c.txt"), "ccc");
        Directory.CreateDirectory(Path.Combine(dir, "System Volume Information"));
        File.WriteAllText(Path.Combine(dir, "System Volume Information", "x.dat"), "no");
        Directory.CreateDirectory(Path.Combine(dir, "$RECYCLE.BIN"));
        File.WriteAllText(Path.Combine(dir, "$RECYCLE.BIN", "y.dat"), "no");
    }

    private static void VerificarDestino(string dir)
    {
        Assert.Equal("hola", File.ReadAllText(Path.Combine(dir, "a.txt")));
        Assert.Equal("bbb", File.ReadAllText(Path.Combine(dir, "sub", "b.txt")));
        Assert.Equal("ccc", File.ReadAllText(Path.Combine(dir, "sub", "hondo", "c.txt")));
        Assert.False(Directory.Exists(Path.Combine(dir, "System Volume Information")));
        Assert.False(Directory.Exists(Path.Combine(dir, "$RECYCLE.BIN")));
        Assert.False(Directory.Exists(Path.Combine(dir, ".NebulaDirector")), "el diario se borra al terminar sin aborto");
    }

    private static string Forma(char letra, bool conBarra) => conBarra ? $@"{letra}:\" : $"{letra}:";

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Origen_raiz_a_Destino_raiz(bool srcBarra, bool dstBarra)
    {
        if (!SubstDisponible()) return;
        using var r = new Raices();
        PrepararOrigen(r.SrcDir);

        var rep = await Copiar(Forma(r.SrcLetter, srcBarra), Forma(r.DstLetter, dstBarra));

        Assert.False(rep.Aborted, rep.AbortReason);
        Assert.DoesNotContain(rep.Entries, e => e.Status == ReportStatus.Failed);
        VerificarDestino(r.DstDir);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Origen_carpeta_a_Destino_raiz(bool dstBarra)
    {
        if (!SubstDisponible()) return;
        using var r = new Raices();
        PrepararOrigen(r.SrcDir);

        var rep = await Copiar(r.SrcDir, Forma(r.DstLetter, dstBarra));

        Assert.False(rep.Aborted, rep.AbortReason);
        VerificarDestino(r.DstDir);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Origen_raiz_a_Destino_carpeta(bool srcBarra)
    {
        if (!SubstDisponible()) return;
        using var r = new Raices();
        PrepararOrigen(r.SrcDir);
        string destino = Path.Combine(r.DstDir, "nueva", "carpeta");

        var rep = await Copiar(Forma(r.SrcLetter, srcBarra), destino);

        Assert.False(rep.Aborted, rep.AbortReason);
        VerificarDestino(destino);
    }

    [Fact]
    public async Task El_diario_queda_en_la_raiz_del_Destino_si_la_copia_aborta()
    {
        if (!SubstDisponible()) return;
        using var r = new Raices();
        PrepararOrigen(r.SrcDir);
        var cts = new CancellationTokenSource();
        var engine = Run.NewEngine(1);
        engine.MaxParallelFiles = 1;
        engine.AfterWrite = _ => cts.Cancel();
        var opts = new CopyOptions(Forma(r.SrcLetter, true), Forma(r.DstLetter, true), ConflictMode.Automatic, UseSnapshot: false, ReadRetries: 1, WriteRetries: 1);
        var rep = await engine.RunAsync(opts, new FixedResolver(ConflictAction.Skip, false), new TestProgress(), cts.Token);

        Assert.True(rep.Aborted);
        Assert.True(File.Exists(Path.Combine(r.DstDir, ".NebulaDirector", "diario.tsv")), "el diario va en F:\\.NebulaDirector");
    }
}
