// SPDX-License-Identifier: GPL-3.0-or-later
using System.Security.AccessControl;
using System.Security.Principal;
using NebulaDirector.App;
using NebulaDirector.App.Estado;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Conversion;
using NebulaDirector.Core.DiskOps;

namespace NebulaDirector.Tests.Conversion;

/// <summary>Hallazgos de la revisión: rollback seguro, solo lectura y huella del origen, diario forjable, retomar por serie, volumen, letra y pool persistente.</summary>
[Collection("Textos")]
public class ConversionHallazgosTests
{
    private const long MiB = ConvWorld.MiB, GiB = ConvWorld.GiB;

    /// <summary>Número de la llamada (de las que modifican algo) que empieza con <paramref name="prefijo"/> en una corrida limpia.</summary>
    private static int HitNumber(ConversionTarget target, string prefijo, PartitionStyleKind style = PartitionStyleKind.Gpt)
    {
        using var limpio = new Rig(style);
        var rep = limpio.Run(limpio.Plan(target)).GetAwaiter().GetResult();
        Assert.False(rep.Aborted, rep.AbortReason);
        return limpio.S.Trace.Where(t => t != "confirmar").ToList().FindIndex(t => t.StartsWith(prefijo)) + 1;
    }

    private static void AssertIntacta(Rig r)
    {
        var a = Assert.Single(r.World.Parts);
        Assert.Equal(1, a.Number);
        Assert.Equal(100 * GiB, a.Length);
        Assert.Equal("E", a.DriveLetter);
        Assert.Empty(r.Zfs.Pools);
        Assert.DoesNotContain("delete:1", r.S.Trace);
    }

    private static void QuitarLinea(string path, string linea) =>
        File.WriteAllLines(path, File.ReadAllLines(path).Where(l => l != linea));

    // ------------------------------------------------------------ 1. rollback después de borrar A

    [Fact]
    public async Task SiSeBorroASinAnotarElPasoNoSeRevierteNiSePideConfirmar()
    {
        using var r = new Rig();
        var plan = r.Plan(ConversionTarget.Zfs);
        r.S.CrashAt = HitNumber(ConversionTarget.Zfs, "create:1:");     // A ya se borró; el proceso muere al crear la partición de adelante
        Assert.True((await r.Run(plan)).Aborted);
        Assert.Contains("K\tdeleteStarted\t1", File.ReadAllLines(plan.JournalPath));
        QuitarLinea(plan.JournalPath, "S\tDeleteSource");                // el proceso murió antes de anotar el paso
        Assert.DoesNotContain(File.ReadAllLines(plan.JournalPath), l => l == "S\tDeleteSource");

        r.S.Dead = false; r.S.CrashAt = -1; r.Decline = true;            // aunque ahora se rechazara, no hay nada que revertir
        var rep = await r.Run(r.Engine.FindPending(r.World.Disk)!, r.Make());
        Assert.False(rep.Aborted, rep.AbortReason);
        Assert.Equal(1, r.Confirms);
        Assert.DoesNotContain("zpool.destroy", r.S.Trace);
        Assert.Equal('E', r.Zfs.Pools["PoolE"].Letter);
    }

    [Fact]
    public async Task SiAFaltaYHuboUnErrorNoSeTocaNiElPoolNiB()
    {
        using var r = new Rig();
        var plan = r.Plan(ConversionTarget.Zfs);
        r.Verifier.Differences = new[] { "a.txt: el contenido no coincide" };
        r.S.OnHit = h => { if (h == "verificar") r.World.Parts.RemoveAll(p => p.Number == 1); };   // A desapareció
        var rep = await r.Run(plan);
        Assert.True(rep.Aborted);
        Assert.DoesNotContain("zpool.destroy", r.S.Trace);
        Assert.DoesNotContain(r.S.Trace, t => t.StartsWith("delete:"));
        Assert.Contains(r.World.Parts, p => p.Number == 2);              // B sigue
        Assert.Single(r.Zfs.Pools);
        Assert.Contains("discos.conv.informe.retomar", rep.AbortReason);
        Assert.True(File.Exists(plan.JournalPath));
    }

    [Fact]
    public async Task SiNoSePuedeLeerElDiscoNuncaSeRevierte()
    {
        using var r = new Rig();
        var plan = r.Plan(ConversionTarget.Zfs);
        r.S.CrashAt = HitNumber(ConversionTarget.Zfs, "verificar");
        var rep = await r.Run(plan);
        Assert.True(rep.Aborted);
        Assert.DoesNotContain("zpool.destroy", r.S.Trace);
        Assert.Contains(r.World.Parts, p => p.Number == 2);
        Assert.True(File.Exists(plan.JournalPath));
    }

    // ------------------------------------------------------------ 2. A en solo lectura y huella del árbol

    [Fact]
    public async Task ASeBloqueaDesdeLaVerificacionYSeDesbloqueaAlRevertir()
    {
        using var r = new Rig();
        r.Verifier.Differences = new[] { "x" };
        var rep = await r.Run(r.Plan(ConversionTarget.Zfs));
        Assert.True(rep.Aborted);
        Assert.True(r.S.Trace.IndexOf("readonly:E:True") > r.S.Trace.IndexOf("copiar"));
        Assert.Equal("readonly:E:False", r.S.Trace.Last(t => t.StartsWith("readonly:")));
        Assert.False(r.Lock.ReadOnly);
        AssertIntacta(r);
    }

    [Fact]
    public async Task SiAlgoCambioEnAAntesDeBorrarNoSeBorra()
    {
        using var r = new Rig();
        int n = 0;
        r.Verifier.Sig = () => ++n < 3 ? new string('A', 64) : new string('B', 64);   // la tercera huella (justo antes de borrar) cambió
        var plan = r.Plan(ConversionTarget.Zfs);
        var rep = await r.Run(plan);
        Assert.True(rep.Aborted);
        Assert.Contains("discos.conv.err.origen.cambio", rep.AbortReason);
        AssertIntacta(r);
        Assert.False(r.Lock.ReadOnly);
        Assert.False(File.Exists(plan.JournalPath));
    }

    [Fact]
    public async Task SiAlgoCambioDuranteLaVerificacionNoSigue()
    {
        using var r = new Rig();
        int n = 0;
        r.Verifier.Sig = () => ++n == 1 ? new string('A', 64) : new string('B', 64);
        var rep = await r.Run(r.Plan(ConversionTarget.Zfs));
        Assert.True(rep.Aborted);
        Assert.Contains("discos.conv.err.origen.cambio", rep.AbortReason);
        Assert.DoesNotContain("confirmar", r.S.Trace);
        AssertIntacta(r);
    }

    [Fact]
    public async Task SiNoSePuedePonerEnSoloLecturaSigueConAvisoPeroLaHuellaManda()
    {
        using var r = new Rig();
        r.Lock.Fail = true;
        var sink = new NullSink();
        var rep = await r.Run(r.Plan(ConversionTarget.Zfs), null, sink);
        Assert.False(rep.Aborted, rep.AbortReason);
        Assert.Contains(sink.Logs, l => l.Contains("discos.conv.aviso.sinbloqueo"));
        Assert.Contains("firma", r.S.Trace);
    }

    // ------------------------------------------------------------ 5. retomar por serie

    [Fact]
    public async Task RetomaAunqueElDiscoCambieDeNumero()
    {
        using var r = new Rig();
        var plan = r.Plan(ConversionTarget.Zfs);
        r.S.CrashAt = HitNumber(ConversionTarget.Zfs, "zpool.add");
        Assert.True((await r.Run(plan)).Aborted);
        r.S.Dead = false; r.S.CrashAt = -1;
        r.World.Disk = r.World.Disk with { Number = 7 };                 // tras reiniciar es otro número
        var pend = r.Engine.FindPending(r.World.Disk)!;                   // el diario se busca por serie
        Assert.Equal(1, pend.Source.Disk.Number);
        var sink = new NullSink();
        var rep = await r.Run(pend, r.Make(), sink);
        Assert.False(rep.Aborted, rep.AbortReason);
        Assert.Contains(sink.Logs, l => l.Contains("discos.conv.aviso.renumerado|1|7"));
        Assert.Equal(100 * GiB, Assert.Single(r.World.Parts).Length);
    }

    [Fact]
    public async Task SiHayDosDiscosConLaMismaIdentidadNoTocaNada()
    {
        using var r = new Rig();
        var plan = r.Plan(ConversionTarget.Zfs);
        r.S.CrashAt = HitNumber(ConversionTarget.Zfs, "zpool.add");
        Assert.True((await r.Run(plan)).Aborted);
        r.S.Dead = false; r.S.CrashAt = -1;
        r.World.ExtraDisks.Add(r.World.Disk with { Number = 5, Partitions = new List<PartitionInfo>() });   // un clon con la misma serie
        r.World.Disk = r.World.Disk with { Number = 7 };
        var antes = r.World.Snapshot();
        var rep = await r.Run(r.Engine.FindPending(r.World.Disk)!, r.Make());
        Assert.True(rep.Aborted);
        Assert.Contains("discos.conv.err.disco.ambiguo", rep.AbortReason);
        Assert.Equal(antes, r.World.Snapshot());
    }

    [Fact]
    public async Task ListPendingEncuentraLosDiariosDeCualquierDisco()
    {
        using var r = new Rig();
        Assert.Empty(r.Engine.ListPending());
        var plan = r.Plan(ConversionTarget.Zfs);
        r.S.CrashAt = HitNumber(ConversionTarget.Zfs, "zpool.add");
        await r.Run(plan);
        r.World.Parts.Clear();                                            // el NTFS ya no está
        var lista = r.Engine.ListPending();
        Assert.Equal(plan.Fingerprint, Assert.Single(lista).Fingerprint);
    }

    // ------------------------------------------------------------ 6. volumen de A

    [Fact]
    public async Task SiElVolumenDeACambiaNoSigue()
    {
        using var r = new Rig();
        r.S.OnHit = h => { if (h == "copiar") r.World.Parts[0] = r.World.Parts[0] with { VolumePath = @"\\?\Volume{" + Guid.NewGuid() + @"}\" }; };
        var rep = await r.Run(r.Plan(ConversionTarget.Zfs));
        Assert.True(rep.Aborted);
        Assert.Contains("discos.conv.err.volumen.cambio", rep.AbortReason);
        AssertIntacta(r);
    }

    [Fact]
    public async Task SinVolumenNoSeTocaNada()
    {
        using var r = new Rig();
        var plan = r.Plan(ConversionTarget.Zfs);
        r.Installer.State = ZfsInstallState.NotInstalled;                // la instalación es lo primero que corre: ahí "se pierde" el volumen
        r.S.OnHit = h => { if (h == "instalar") r.World.Parts[0] = r.World.Parts[0] with { VolumePath = null }; };
        var rep = await r.Run(plan);
        Assert.True(rep.Aborted);
        Assert.Contains("discos.conv.err.sinvolumen", rep.AbortReason);
        Assert.Equal(new[] { "instalar" }, r.S.Trace);
    }

    [Fact]
    public async Task SiLaLetraDeANoEsLaDelPlanNoSigue()
    {
        using var r = new Rig();
        var plan = r.Plan(ConversionTarget.Zfs);
        r.Installer.State = ZfsInstallState.NotInstalled;
        r.S.OnHit = h => { if (h == "instalar") r.World.Parts[0] = r.World.Parts[0] with { DriveLetter = "F" }; };
        var rep = await r.Run(plan);
        Assert.True(rep.Aborted);
        Assert.Contains("discos.conv.err.letra.cambio", rep.AbortReason);
        Assert.Equal(new[] { "instalar" }, r.S.Trace);
    }

    // ------------------------------------------------------------ 8. diario forjable

    private static string Journal(Rig r, ConversionPlan p) => p.JournalPath;

    [Fact]
    public async Task UnDiarioConUnCampoCambiadoNoSeLee()
    {
        using var r = new Rig();
        var plan = r.Plan(ConversionTarget.Zfs);
        r.S.CrashAt = HitNumber(ConversionTarget.Zfs, "zpool.add");
        await r.Run(plan);
        Assert.NotNull(r.Engine.FindPending(r.World.Disk));
        var lineas = File.ReadAllLines(plan.JournalPath).Select(l => l.StartsWith("P\tpool\t") ? "P\tpool\tOtroPool" : l).ToArray();
        File.WriteAllLines(plan.JournalPath, lineas);                    // la huella de la línea PLAN ya no cuadra con los campos P
        Assert.Null(r.Engine.FindPending(r.World.Disk));
    }

    [Fact]
    public async Task UnDiarioConHuellaRecalculadaPeroGeometriaImposibleNoSeLee()
    {
        using var r = new Rig();
        var plan = r.Plan(ConversionTarget.Zfs);
        r.S.CrashAt = HitNumber(ConversionTarget.Zfs, "zpool.add");
        await r.Run(plan);
        long malo = plan.Source.Offset;                                   // B "dentro" de A: pisaría los datos
        var fp = ConversionPlanner.Fingerprint(plan.Source.Disk.Number, plan.Source.Disk.Serial, plan.Source.Disk.UniqueId, plan.Source.Disk.SizeBytes,
            plan.Source.Number, plan.Source.Offset, plan.SourceLength, plan.Source.GptId, plan.Target, plan.ShrunkLength, malo, plan.TempLength, plan.PoolName);
        var lineas = File.ReadAllLines(plan.JournalPath)
            .Select(l => l.StartsWith("PLAN\t") ? "PLAN\t" + fp : l.StartsWith("P\ttempOffset\t") ? "P\ttempOffset\t" + malo : l).ToArray();
        File.WriteAllLines(plan.JournalPath, lineas);
        Assert.Null(r.Engine.FindPending(r.World.Disk));
    }

    [Fact]
    public async Task UnDiarioConUnPoolInvalidoNoSeLee()
    {
        using var r = new Rig();
        var plan = r.Plan(ConversionTarget.Zfs);
        r.S.CrashAt = HitNumber(ConversionTarget.Zfs, "zpool.add");
        await r.Run(plan);
        var fp = ConversionPlanner.Fingerprint(plan.Source.Disk.Number, plan.Source.Disk.Serial, plan.Source.Disk.UniqueId, plan.Source.Disk.SizeBytes,
            plan.Source.Number, plan.Source.Offset, plan.SourceLength, plan.Source.GptId, plan.Target, plan.ShrunkLength, plan.TempOffset, plan.TempLength, "-f tank");
        var lineas = File.ReadAllLines(plan.JournalPath)
            .Select(l => l.StartsWith("PLAN\t") ? "PLAN\t" + fp : l.StartsWith("P\tpool\t") ? "P\tpool\t-f tank" : l).ToArray();
        File.WriteAllLines(plan.JournalPath, lineas);
        Assert.Null(r.Engine.FindPending(r.World.Disk));
    }

    [Theory]
    [InlineData("K\ttempOffset\t0")]                                      // fuera de A
    [InlineData("K\tfrontOffset\t999999999999999")]
    [InlineData("K\ttempGpt\tno-es-un-guid")]
    [InlineData("K\tpoolStarted\tOtroPool")]                              // el rollback destruiría ese pool
    [InlineData("K\tsrcVolume\tC:\\")]
    public async Task UnHechoDelDiarioQueNoCuadraConElPlanDetieneTodoSinTocarNada(string linea)
    {
        using var r = new Rig();
        var plan = r.Plan(ConversionTarget.Zfs);
        r.S.CrashAt = HitNumber(ConversionTarget.Zfs, "verificar");
        await r.Run(plan);
        File.AppendAllLines(plan.JournalPath, new[] { linea });
        r.S.Dead = false; r.S.CrashAt = -1;
        var antes = r.World.Snapshot(); var hits = r.S.Trace.Count;
        var rep = await r.Run(r.Engine.FindPending(r.World.Disk)!, r.Make());
        Assert.True(rep.Aborted);
        Assert.Contains("discos.conv.err.diario.alterado", rep.AbortReason);
        Assert.Equal(antes, r.World.Snapshot());
        Assert.Equal(hits, r.S.Trace.Count);
        Assert.True(File.Exists(plan.JournalPath));
    }

    [Fact]
    public async Task NoAdoptaUnaParticionQueNoQuedoAnotada()
    {
        using var r = new Rig();
        var plan = r.Plan(ConversionTarget.Zfs);
        r.S.CrashAt = HitNumber(ConversionTarget.Zfs, $"create:{plan.TempOffset / MiB}:");   // muere justo antes de crear B
        await r.Run(plan);
        QuitarLinea(plan.JournalPath, "K\ttempCreating\t" + plan.TempOffset);                   // no quedó la intención anotada
        var ajena = new PartitionInfo(9, plan.TempOffset, plan.TempLength, LayoutBuilder.GptBasicData, Guid.NewGuid(), null, false, null, null, null);
        r.World.Parts.Add(ajena);
        r.S.Dead = false; r.S.CrashAt = -1;
        var rep = await r.Run(r.Engine.FindPending(r.World.Disk)!, r.Make());
        Assert.True(rep.Aborted);
        Assert.Contains("discos.conv.err.part.ajena", rep.AbortReason);
        Assert.Contains(r.World.Parts, p => p.GptId == ajena.GptId);   // ni se usó ni se borró al revertir
        Assert.Empty(r.Zfs.Pools);
    }

    [Fact]
    public async Task SiAdoptaUnaParticionQueSiQuedoAnotadaAunqueNoSeAnotoElResto()
    {
        using var r = new Rig();
        var plan = r.Plan(ConversionTarget.Zfs);
        r.S.CrashAt = HitNumber(ConversionTarget.Zfs, $"create:{plan.TempOffset / MiB}:");
        await r.Run(plan);
        // La creación llegó a hacerse (la intención quedó anotada) y el proceso murió antes de anotar el resto.
        r.World.Parts.Add(new PartitionInfo(2, plan.TempOffset, plan.TempLength, LayoutBuilder.GptBasicData, Guid.NewGuid(), null, false, null, null, null));
        r.S.Dead = false; r.S.CrashAt = -1;
        var rep = await r.Run(r.Engine.FindPending(r.World.Disk)!, r.Make());
        Assert.False(rep.Aborted, rep.AbortReason);
        Assert.Equal(100 * GiB, Assert.Single(r.World.Parts).Length);
    }

    [Fact]
    public async Task EnMbrTambienSeRetomaDesdeCadaPasoYSeExigeNumeroYLargo()
    {
        string esperado; int total;
        using (var limpio = new Rig(PartitionStyleKind.Mbr))
        {
            var rep = await limpio.Run(limpio.Plan(ConversionTarget.DevDrive));
            Assert.False(rep.Aborted, rep.AbortReason);
            esperado = limpio.World.Snapshot(); total = limpio.S.Count;
        }
        for (int n = 1; n <= total; n++)
        {
            using var r = new Rig(PartitionStyleKind.Mbr);
            var plan = r.Plan(ConversionTarget.DevDrive);
            r.S.CrashAt = n;
            Assert.True((await r.Run(plan)).Aborted, $"n={n}");
            r.S.Dead = false; r.S.CrashAt = -1;
            var rep2 = await r.Run(r.Engine.FindPending(r.World.Disk)!, r.Make());
            Assert.False(rep2.Aborted, $"n={n}: {rep2.AbortReason}");
            Assert.Equal(esperado, r.World.Snapshot());
            Assert.Single(r.S.Trace, t => t == "delete:1");
        }
    }

    [Fact]
    public async Task EnMbrUnaParticionDeOtroNumeroEnElLugarDeBNoEsB()
    {
        using var r = new Rig(PartitionStyleKind.Mbr);
        var plan = r.Plan(ConversionTarget.DevDrive);
        r.S.CrashAt = HitNumber(ConversionTarget.DevDrive, "letra+:", PartitionStyleKind.Mbr);   // B ya existe y está anotada
        await r.Run(plan);
        var i = r.World.Parts.FindIndex(p => p.Number == 2);
        r.World.Parts[i] = r.World.Parts[i] with { Number = 3 };         // otra partición (otro número) en el mismo offset
        r.S.Dead = false; r.S.CrashAt = -1;
        var rep = await r.Run(r.Engine.FindPending(r.World.Disk)!, r.Make());
        Assert.True(rep.Aborted);
        Assert.Contains(r.World.Parts, p => p.Number == 3);               // no la formateó ni la borró
        Assert.DoesNotContain(r.S.Trace, t => t.StartsWith("devdrive:") || t.StartsWith("delete:"));
    }

    // ------------------------------------------------------------ 10. letra del pool

    [Fact]
    public async Task SiLaLetraDelPoolNoCambiaFallaClaro()
    {
        using var r = new Rig();
        r.Letter.IgnoreSet = true;
        var rep = await r.Run(r.Plan(ConversionTarget.Zfs));
        Assert.True(rep.Aborted);
        Assert.Contains("discos.conv.err.letra.zfs|PoolE|E", rep.AbortReason);
        var i = r.S.Trace.IndexOf("zfs.driveletter:E");
        Assert.Equal(new[] { "zpool.export", "zpool.import" }, r.S.Trace.Skip(i + 1).Take(2));
    }

    [Fact]
    public async Task SiLaLetraRecienCambiaTrasExportarEImportarSigue()
    {
        using var r = new Rig();
        r.Letter.IgnoreSet = true;
        r.Zfs.OnImport = () => { if (!r.World.Parts.Any(p => p.Number == 1)) r.Letter.ApplyLetter("PoolE", 'E'); };   // recién con el import
        var rep = await r.Run(r.Plan(ConversionTarget.Zfs));
        Assert.False(rep.Aborted, rep.AbortReason);
        Assert.Equal('E', r.Zfs.Pools["PoolE"].Letter);
    }

    // ------------------------------------------------------------ 7. pool persistente

    [Fact]
    public async Task ElPoolQuedaPersistenteYSeRevisanLosConocidosAlTerminar()
    {
        using var r = new Rig();
        var rep = await r.Run(r.Plan(ConversionTarget.Zfs));
        Assert.False(rep.Aborted, rep.AbortReason);
        var i = r.S.Trace.IndexOf("zpool.persist:PoolE");
        Assert.True(i > r.S.Trace.IndexOf("zfs.driveletter:E"));
        Assert.Equal("zpool.importknown", r.S.Trace[i + 1]);
    }

    [Fact]
    public async Task SiNoSePuedePersistirLaConversionTerminaConAviso()
    {
        using var r = new Rig();
        r.Zfs.FailPersist = true;
        var sink = new NullSink();
        var rep = await r.Run(r.Plan(ConversionTarget.Zfs), null, sink);
        Assert.False(rep.Aborted, rep.AbortReason);
        Assert.Contains(sink.Logs, l => l.Contains("discos.conv.aviso.sinpersistir|PoolE"));
    }

    // ------------------------------------------------------------ 3. verificador de árbol

    private static string Tmp() => Path.Combine(Path.GetTempPath(), "nd-tree-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task LaHuellaDelArbolCambiaSiCambiaUnArchivo()
    {
        var d = Tmp();
        try
        {
            Directory.CreateDirectory(Path.Combine(d, "sub"));
            await File.WriteAllTextAsync(Path.Combine(d, "a.txt"), "hola");
            await File.WriteAllTextAsync(Path.Combine(d, "sub", "b.txt"), "chau");
            var v = new TreeVerifier();
            var h1 = await v.SignatureAsync(d, CancellationToken.None);
            Assert.Equal(h1, await v.SignatureAsync(d, CancellationToken.None));
            await File.WriteAllTextAsync(Path.Combine(d, "sub", "b.txt"), "chau!");
            Assert.NotEqual(h1, await v.SignatureAsync(d, CancellationToken.None));
            File.Delete(Path.Combine(d, "a.txt"));
            Assert.NotEqual(h1, await v.SignatureAsync(d, CancellationToken.None));
        }
        finally { try { Directory.Delete(d, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task UnaCarpetaQueNoSePuedeListarEsUnaDiferencia()
    {
        string a = Tmp(), b = Tmp();
        string? cerrada = null;
        try
        {
            foreach (var d in new[] { a, b }) { Directory.CreateDirectory(Path.Combine(d, "ok")); await File.WriteAllTextAsync(Path.Combine(d, "ok", "x.txt"), "x"); }
            cerrada = Path.Combine(a, "cerrada");
            Directory.CreateDirectory(cerrada);
            await File.WriteAllTextAsync(Path.Combine(cerrada, "y.txt"), "y");
            var di = new DirectoryInfo(cerrada);
            var sec = di.GetAccessControl();
            var yo = WindowsIdentity.GetCurrent().User!;
            sec.AddAccessRule(new FileSystemAccessRule(yo, FileSystemRights.ListDirectory | FileSystemRights.ReadData, AccessControlType.Deny));
            di.SetAccessControl(sec);
            bool listable;
            try { _ = Directory.GetFileSystemEntries(cerrada); listable = true; } catch (UnauthorizedAccessException) { listable = false; }
            if (!listable)   // con privilegios que saltean la ACL (admin con SeBackup) el caso no se puede armar: no hay nada que probar
            {
                var res = await new TreeVerifier().VerifyAsync(a, b, "f", new NullSink(), CancellationToken.None);
                Assert.Contains(res.Differences, x => x.Contains("carpeta ilegible") && x.Contains("cerrada"));
            }
        }
        finally
        {
            try
            {
                if (cerrada is not null && Directory.Exists(cerrada))
                {
                    var di = new DirectoryInfo(cerrada); var sec = di.GetAccessControl();
                    foreach (FileSystemAccessRule rule in sec.GetAccessRules(true, false, typeof(SecurityIdentifier))) if (rule.AccessControlType == AccessControlType.Deny) sec.RemoveAccessRule(rule);
                    di.SetAccessControl(sec);
                }
                Directory.Delete(a, true); Directory.Delete(b, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task LosEnlacesSimbolicosNoSeSiguen()
    {
        string a = Tmp(), b = Tmp();
        try
        {
            foreach (var d in new[] { a, b }) { Directory.CreateDirectory(d); await File.WriteAllTextAsync(Path.Combine(d, "x.txt"), "x"); }
            var fuera = Path.Combine(Path.GetTempPath(), "nd-fuera-" + Guid.NewGuid().ToString("N") + ".txt");
            await File.WriteAllTextAsync(fuera, "afuera");
            try { File.CreateSymbolicLink(Path.Combine(a, "enlace.txt"), fuera); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }   // sin permiso para crear enlaces: no hay nada que probar
            finally { }
            var res = await new TreeVerifier().VerifyAsync(a, b, "f", new NullSink(), CancellationToken.None);
            Assert.Empty(res.Differences);
            Assert.Equal(1, res.Files);
            File.Delete(fuera);
        }
        finally { try { Directory.Delete(a, true); Directory.Delete(b, true); } catch (IOException) { } }
    }

    // ------------------------------------------------------------ 5. la GUI retoma desde el diario

    private sealed class ConvPendientes : IConversion
    {
        public List<ConversionPlan> Lista { get; } = new();
        public ConversionPlan? PorDisco { get; set; }
        public int Planes { get; private set; }
        public ConversionPlan Plan(PartitionRef source, ConversionTarget target) { Planes++; throw new InvalidOperationException("no debía planear"); }
        public ConversionPlan? FindPending(DiskInfo disk) => PorDisco;
        public IReadOnlyList<ConversionPlan> ListPending() => Lista;
        public ConversionPlan? Corrido { get; private set; }
        public Task<Report> RunAsync(ConversionPlan plan, ConversionConfirmer confirm, IProgressSink progress, CancellationToken ct)
        {
            Corrido = plan;
            return Task.FromResult(new Report { Operation = "Conversión", Source = "E:", Destination = "ZFS", StartedUtc = DateTime.UtcNow });
        }
    }

    [Fact]
    public async Task LaGuiListaYRetomaUnaConversionAunqueLaParticionYaNoExista()
    {
        using var r = new Rig();
        var plan = r.Plan(ConversionTarget.Zfs);
        var c = new ConvPendientes(); c.Lista.Add(plan);
        r.World.Parts.Clear();                                            // el NTFS ya se borró
        var lista = OperacionConversion.Pendientes(c);
        Assert.Same(plan, Assert.Single(lista));
        var op = new OperacionConversion(c, null, lista[0], (_) => Task.FromResult<(string, string)?>(null));
        var vista = await op.PlanearAsync();
        Assert.Contains(vista.Avisos, a => a == Textos.T("ui.conv.aviso.retoma"));
        Assert.Equal(0, c.Planes);
        var res = await op.AplicarAsync(new NullSink(), CancellationToken.None);
        Assert.Same(plan, c.Corrido);
        Assert.True(res.Ok);
    }

    [Fact]
    public async Task LaGuiNoRetomaUnDiarioDeOtraParticionDelMismoDiscoAunqueTengaElMismoNumero()
    {
        using var r = new Rig();
        var plan = r.Plan(ConversionTarget.Zfs);
        var c = new ConvPendientes { PorDisco = plan };
        var otroOffset = r.ARef() with { Offset = r.ARef().Offset + 7 * MiB };
        var op = new OperacionConversion(c, null, otroOffset, ConversionTarget.Zfs, (_) => Task.FromResult<(string, string)?>(null));
        await Assert.ThrowsAsync<InvalidOperationException>(() => op.PlanearAsync());
        Assert.Equal(1, c.Planes);                                        // no tomó el diario: armó el plan de cero (y el falso lo rechazó)
    }

    // ------------------------------------------------------------ 11. aviso de EFS

    [Fact]
    public void ElAvisoDeZfsDiceQueEfsQuedaDescifrado()
    {
        var t = Textos.T("discos.conv.aviso.zfs");
        Assert.Contains("EFS", t);
        Assert.True(t.Contains("DESCIFRADOS") || t.Contains("DECRYPTED"), t);
    }
}
