// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Consola;
using NebulaDirector.App.Consola.Comandos;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Conversion;
using NebulaDirector.Core.DiskOps;

namespace NebulaDirector.Tests.Conversion;

public class ConversionConsolaTests
{
    private static ComandoConsola Ok(params string[] a)
    {
        var r = ArgumentosConsola.Parsear(a);
        Assert.NotNull(r.Comando);
        return r.Comando!;
    }
    private static string? Clave(params string[] a) => ArgumentosConsola.Parsear(a).ClaveError;

    [Fact]
    public void ParseaConvertirAZfsYDevDrive()
    {
        Assert.Equal(new ComandoConvertir(2, 3, ConversionTarget.Zfs, "BORRAR", "S1"),
            Ok("convert", "2:3", "--to", "zfs", "--confirm", "BORRAR", "--confirm-serial", "S1"));
        Assert.Equal(new ComandoConvertir(0, 1, ConversionTarget.DevDrive, "ERASE", "S 1"),
            Ok("convert", "0:1", "--to=DevDrive", "--confirm=ERASE", "--confirm-serial= S 1 "));
    }

    [Fact]
    public void ErroresDeConvertir()
    {
        Assert.Equal("cli.err.faltan", Clave("convert", "--to", "zfs"));
        Assert.Equal("cli.err.sobran", Clave("convert", "1:1", "2:2"));
        Assert.Equal("discos.conv.cli.err.particion", Clave("convert", "3", "--to", "zfs"));
        Assert.Equal("discos.conv.cli.err.particion", Clave("convert", "1:0", "--to", "zfs"));
        Assert.Equal("discos.conv.cli.err.to", Clave("convert", "1:1", "--confirm", "BORRAR", "--confirm-serial", "S"));
        Assert.Equal("cli.err.valor", Clave("convert", "1:1", "--to", "ext4", "--confirm", "BORRAR", "--confirm-serial", "S"));
        Assert.Equal("discos.conv.err.refs", Clave("convert", "1:1", "--to", "refs", "--confirm", "BORRAR", "--confirm-serial", "S"));
        Assert.Equal("discos.conv.cli.err.confirm", Clave("convert", "1:1", "--to", "zfs"));
        Assert.Equal("discos.conv.cli.err.confirm", Clave("convert", "1:1", "--to", "zfs", "--confirm", "borrar", "--confirm-serial", "S"));
        Assert.Equal("discos.conv.cli.err.confirm", Clave("convert", "1:1", "--to", "zfs", "--confirm", "BORRAR"));
        Assert.Equal("cli.err.opcion", Clave("convert", "1:1", "--nada"));
    }

    // ---- Convertir.Ejecutar con un IConversion falso ----

    private sealed class FakeConv : IConversion
    {
        public ConversionPlan? Planned;
        public ConversionPlan? Pending;
        public int Runs;
        public ConversionConfirmation? Token;
        public Report Result = new() { Operation = "Conversión", Source = "E:", Destination = "ZFS" };
        public ConversionPlan Plan(PartitionRef source, ConversionTarget target) => Planned!;
        public ConversionPlan? FindPending(DiskInfo disk) => Pending;
        public async Task<Report> RunAsync(ConversionPlan plan, ConversionConfirmer confirm, IProgressSink progress, CancellationToken ct)
        {
            Runs++;
            Token = await confirm(plan, ct);
            return Result;
        }
    }

    private static (Rig R, FakeConv C, ConversionPlan P) Armar()
    {
        var r = new Rig();
        var p = r.Plan(ConversionTarget.Zfs);
        return (r, new FakeConv { Planned = p }, p);
    }

    private static int Run(Rig r, IConversion c, ComandoConvertir cmd, out string o, out string e)
    {
        var so = new StringWriter(); var se = new StringWriter();
        var code = Convertir.Ejecutar(r.World, c, DiskTexts.Keys, null, cmd, so, se, CancellationToken.None, new NullSink());
        o = so.ToString(); e = se.ToString();
        return code;
    }

    [Fact]
    public void ConSerieYPalabraCorrectasCorreYPasaLaConfirmacion()
    {
        var (r, c, p) = Armar();
        using (r)
        {
            var code = Run(r, c, new ComandoConvertir(1, 1, ConversionTarget.Zfs, "BORRAR", "SERX"), out var o, out _);
            Assert.Equal(0, code);
            Assert.Equal(1, c.Runs);
            Assert.Equal(p.Fingerprint, c.Token!.Fingerprint);
            Assert.Contains("Conversión de E:", o);
        }
    }

    [Fact]
    public void ConSerieEquivocadaNoCorreNada()
    {
        var (r, c, _) = Armar();
        using (r)
        {
            var code = Run(r, c, new ComandoConvertir(1, 1, ConversionTarget.Zfs, "BORRAR", "OTRA"), out _, out var e);
            Assert.Equal(2, code);
            Assert.Equal(0, c.Runs);
            Assert.Contains("discos.conv.err.confirm.serie", e);
        }
    }

    [Fact]
    public void UnPlanRechazadoSeInformaSinCorrer()
    {
        var (r, _, _) = Armar();
        using (r)
        {
            var c = new RechazaConv();
            var code = Run(r, c, new ComandoConvertir(1, 1, ConversionTarget.Zfs, "BORRAR", "SERX"), out _, out var e);
            Assert.Equal(2, code);
            Assert.Contains("discos.conv.err.bitlocker", e);
        }
    }

    private sealed class RechazaConv : IConversion
    {
        public ConversionPlan Plan(PartitionRef source, ConversionTarget target) => throw new InvalidOperationException("discos.conv.err.bitlocker|1");
        public ConversionPlan? FindPending(DiskInfo disk) => null;
        public Task<Report> RunAsync(ConversionPlan plan, ConversionConfirmer confirm, IProgressSink progress, CancellationToken ct) => throw new InvalidOperationException("no debía correr");
    }

    [Fact]
    public void DiscoOParticionInexistente()
    {
        var (r, c, _) = Armar();
        using (r)
        {
            Assert.Equal(2, Run(r, c, new ComandoConvertir(9, 1, ConversionTarget.Zfs, "BORRAR", "SERX"), out _, out var e1));
            Assert.Contains("No existe el disco 9", e1);
            Assert.Equal(2, Run(r, c, new ComandoConvertir(1, 7, ConversionTarget.Zfs, "BORRAR", "SERX"), out _, out var e2));
            Assert.Contains("1", e2); Assert.Contains("7", e2);
            Assert.Equal(0, c.Runs);
        }
    }

    [Fact]
    public void UnaConversionPendienteSeRetomaAunqueLaParticionYaNoExista()
    {
        var (r, c, p) = Armar();
        using (r)
        {
            c.Pending = p;
            c.Planned = null;                              // si pidiera un plan nuevo explotaría
            r.World.Parts.Clear();                          // el NTFS ya se borró
            var code = Run(r, c, new ComandoConvertir(1, 1, ConversionTarget.Zfs, "BORRAR", "SERX"), out var o, out _);
            Assert.Equal(0, code);
            Assert.Equal(1, c.Runs);
            Assert.Contains("a medias", o);
        }
    }

    [Fact]
    public void UnInformeAbortadoDaCodigoDos()
    {
        var (r, c, _) = Armar();
        using (r)
        {
            c.Result = new Report { Operation = "Conversión", Source = "E:", Destination = "ZFS", Aborted = true, AbortReason = "x" };
            Assert.Equal(2, Run(r, c, new ComandoConvertir(1, 1, ConversionTarget.Zfs, "BORRAR", "SERX"), out _, out _));
        }
    }

    // ---- TreeVerifier real sobre carpetas temporales ----

    [Fact]
    public async Task ElVerificadorDetectaFaltantesYDiferencias()
    {
        var baseDir = Path.Combine(Path.GetTempPath(), "nd-tree-" + Guid.NewGuid().ToString("N"));
        var a = Path.Combine(baseDir, "a"); var b = Path.Combine(baseDir, "b");
        try
        {
            foreach (var d in new[] { a, b }) { Directory.CreateDirectory(Path.Combine(d, "sub")); Directory.CreateDirectory(Path.Combine(d, ".NebulaDirector")); }
            foreach (var d in new[] { a, b })
            {
                await File.WriteAllTextAsync(Path.Combine(d, "uno.txt"), "hola");
                await File.WriteAllTextAsync(Path.Combine(d, "sub", "dos.txt"), new string('x', 10000));
            }
            await File.WriteAllTextAsync(Path.Combine(a, ".NebulaDirector", "diario.tsv"), "solo en el origen");   // excluido siempre
            var v = new TreeVerifier();
            var ok = await v.VerifyAsync(a, b, "f", new NullSink(), CancellationToken.None);
            Assert.Empty(ok.Differences);
            Assert.Equal(2, ok.Files);

            await File.WriteAllTextAsync(Path.Combine(b, "sub", "dos.txt"), new string('y', 10000));   // mismo tamaño, otro contenido
            File.Delete(Path.Combine(b, "uno.txt"));
            var mal = await v.VerifyAsync(a, b, "f", new NullSink(), CancellationToken.None);
            Assert.Equal(2, mal.Differences.Count);
            Assert.Contains(mal.Differences, x => x.StartsWith("uno.txt") && x.Contains("falta"));
            Assert.Contains(mal.Differences, x => x.Contains("dos.txt") && x.Contains("contenido"));
        }
        finally { try { Directory.Delete(baseDir, true); } catch (IOException) { } }
    }
}
