// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Conversion;
using NebulaDirector.Core.DiskOps;

namespace NebulaDirector.Tests.Conversion;

public class ConversionPlannerTests
{
    private const long MiB = ConvWorld.MiB, GiB = ConvWorld.GiB;
    private static string Err(Action a) => Assert.Throws<InvalidOperationException>(a).Message;

    [Fact]
    public void ZfsCalculaTamanosYPasos()
    {
        using var r = new Rig();
        var p = r.Plan(ConversionTarget.Zfs);
        Assert.Equal('E', p.SourceLetter);
        Assert.Equal(11 * GiB, p.ShrunkLength);               // usado 10 GiB + margen 1 GiB (mayor que el mínimo de 5 GiB)
        Assert.Equal(11 * GiB, p.TempLength);
        Assert.Equal(MiB + 100 * GiB - 11 * GiB, p.TempOffset);   // B al final de lo que ocupaba A
        Assert.Equal("PoolE", p.PoolName);
        Assert.False(p.NeedsDoubleCopy);
        Assert.EndsWith("conversion-SERX.tsv", p.JournalPath);
        Assert.Equal(new[]
        {
            ConversionStep.InstallZfs, ConversionStep.ShrinkSource, ConversionStep.CreateTemp, ConversionStep.CreatePool, ConversionStep.Copy,
            ConversionStep.Verify, ConversionStep.Confirm, ConversionStep.DeleteSource, ConversionStep.CreateFront, ConversionStep.AddFront,
            ConversionStep.RemoveTemp, ConversionStep.DeleteTemp, ConversionStep.GrowFront, ConversionStep.OnlineExpand, ConversionStep.AssignLetter,
            ConversionStep.FinalScrub,
        }, p.StepIds);
        Assert.Equal(p.StepIds.Count, p.Steps.Count);
        Assert.Contains(p.Warnings, w => w.StartsWith("discos.conv.aviso.zfs"));
    }

    [Fact]
    public void ElMinimoDeWindowsManda()
    {
        using var r = new Rig();
        r.World.MinSize = 30 * GiB;
        Assert.Equal(30 * GiB, r.Plan(ConversionTarget.Zfs).ShrunkLength);
    }

    [Fact]
    public void ElMargenEsElCincoPorCientoSiPasaDeUnGiB()
    {
        using var r = new Rig(used: 40 * GiB);
        Assert.Equal(42 * GiB, r.Plan(ConversionTarget.Zfs).ShrunkLength);   // 40 + 2
    }

    [Fact]
    public void ElNombreDelPoolNoChocaConUnoExistente()
    {
        using var r = new Rig();
        r.Zfs.Pools["PoolE"] = (new List<Guid>(), null);
        Assert.Equal("PoolE2", r.Plan(ConversionTarget.Zfs).PoolName);
    }

    [Fact]
    public void DevDriveUsaTodoElEspacioLiberadoYAvisaDelHueco()
    {
        using var r = new Rig(used: 10 * GiB, length: 100 * GiB);
        var p = r.Plan(ConversionTarget.DevDrive);
        Assert.Equal(11 * GiB, p.ShrunkLength);
        Assert.Equal(89 * GiB, p.TempLength);
        Assert.Equal(MiB + 11 * GiB, p.TempOffset);
        Assert.Equal(new[]
        {
            ConversionStep.ShrinkSource, ConversionStep.CreateTemp, ConversionStep.FormatTemp, ConversionStep.Copy, ConversionStep.Verify,
            ConversionStep.Confirm, ConversionStep.DeleteSource, ConversionStep.AssignLetter,
        }, p.StepIds);
        Assert.Contains(p.Warnings, w => w.StartsWith("discos.conv.aviso.devdrive"));
    }

    [Fact]
    public void RechazaReFSYPideDevDrive()
    {
        using var r = new Rig();
        Assert.StartsWith("discos.conv.err.refs", Err(() => r.Plan(ConversionTarget.ReFS)));
    }

    [Fact]
    public void RechazaDiscoDeArranqueOSistema()
    {
        foreach (var (boot, sys) in new[] { (true, false), (false, true) })
        {
            using var r = new Rig();
            r.World.Disk = r.World.Disk with { IsBoot = boot, IsSystem = sys };
            Assert.StartsWith("discos.err.sistema", Err(() => r.Planner.Plan(r.ARef() with { Disk = r.World.Disk }, ConversionTarget.Zfs)));
        }
    }

    [Fact]
    public void RechazaPagefileBitLockerDinamicoPoolYZfs()
    {
        using (var r = new Rig())
        {
            r.World.Facts.PagefileLetters.Add('E');
            Assert.StartsWith("discos.err.sistema", Err(() => r.Plan(ConversionTarget.Zfs)));
        }
        using (var r = new Rig())
        {
            r.World.Facts.BitLockerVolumes.Add(r.World.AVolume);
            Assert.StartsWith("discos.conv.err.bitlocker", Err(() => r.Plan(ConversionTarget.Zfs)));
        }
        using (var r = new Rig())
        {
            r.World.Parts[0] = r.World.Parts[0] with { GptType = LayoutBuilder.GptLdmData };
            Assert.StartsWith("discos.err.dinamico", Err(() => r.Plan(ConversionTarget.Zfs)));
        }
        using (var r = new Rig())
        {
            r.World.Facts.PoolDisks.Add(1);
            Assert.StartsWith("discos.err.pool", Err(() => r.Plan(ConversionTarget.Zfs)));
        }
        using (var r = new Rig())
        {
            r.World.Parts.Add(new PartitionInfo(2, 150 * GiB, GiB, LayoutBuilder.GptSolarisUsr, Guid.NewGuid(), null, false, null, null, null));
            Assert.StartsWith("discos.err.zfs", Err(() => r.Plan(ConversionTarget.Zfs)));
        }
    }

    [Fact]
    public void ZfsExigeGptYDevDriveSoloMbrConLugar()
    {
        using (var r = new Rig(PartitionStyleKind.Mbr))
            Assert.StartsWith("discos.conv.err.gpt", Err(() => r.Plan(ConversionTarget.Zfs)));
        using (var r = new Rig(PartitionStyleKind.Mbr, length: 100 * GiB))
        {
            Assert.Equal(ConversionTarget.DevDrive, r.Plan(ConversionTarget.DevDrive).Target);   // MBR con una sola partición alcanza
            for (int i = 2; i <= 4; i++) r.World.Parts.Add(new PartitionInfo(i, (150 + i) * GiB, GiB, null, null, 0x07, false, null, null, null));
            Assert.StartsWith("discos.conv.err.mbr.cuatro", Err(() => r.Plan(ConversionTarget.DevDrive)));
        }
    }

    [Fact]
    public void RechazaLoQueNoEsNtfsNiTieneLetraNiUso()
    {
        using (var r = new Rig(fs: "exFAT")) Assert.StartsWith("discos.conv.err.ntfs", Err(() => r.Plan(ConversionTarget.Zfs)));
        using (var r = new Rig())
        {
            r.World.Parts[0] = r.World.Parts[0] with { DriveLetter = null };
            Assert.StartsWith("discos.conv.err.sinletra", Err(() => r.Plan(ConversionTarget.Zfs)));
        }
        using (var r = new Rig())
        {
            r.World.Facts.Volumes.Clear();
            Assert.StartsWith("discos.conv.err.sinuso", Err(() => r.Plan(ConversionTarget.Zfs)));
        }
    }

    [Fact]
    public void RechazaSiNoHayLugarParaLaParticionNueva()
    {
        using (var r = new Rig(used: 95 * GiB))                       // casi llena: achicada no libera lo que pide B
            Assert.StartsWith("discos.conv.err.sinlugar", Err(() => r.Plan(ConversionTarget.Zfs)));
        using (var r = new Rig(used: 40 * GiB))                       // 42 de A + 42 de B no entran en 100? sí entran: control
            Assert.Equal(42 * GiB, r.Plan(ConversionTarget.Zfs).TempLength);
        using (var r = new Rig(used: 60 * GiB))                       // 63 + 63 > 100
            Assert.StartsWith("discos.conv.err.sinlugar", Err(() => r.Plan(ConversionTarget.Zfs)));
    }

    [Fact]
    public void DevDriveExigeCincuentaGiB()
    {
        using var r = new Rig(used: 10 * GiB, length: 55 * GiB);      // libera 44 GiB
        Assert.StartsWith("discos.conv.err.devdrive.tamano", Err(() => r.Plan(ConversionTarget.DevDrive)));
    }

    [Fact]
    public void RechazaSiElDiscoOLaParticionCambiaron()
    {
        using var r = new Rig();
        var a = r.ARef();
        r.World.Disk = r.World.Disk with { Serial = "OTRO" };
        Assert.StartsWith("discos.err.disco.cambio", Err(() => r.Planner.Plan(a, ConversionTarget.Zfs)));
    }

    [Fact]
    public void LaConfirmacionValidaPalabraYSerie()
    {
        using var r = new Rig();
        var p = r.Plan(ConversionTarget.Zfs);
        Assert.StartsWith("discos.conv.err.confirm.palabra", Err(() => ConversionConfirmation.Create(p, "borrar", "SERX", DiskTexts.Keys)));
        Assert.StartsWith("discos.conv.err.confirm.serie", Err(() => ConversionConfirmation.Create(p, "BORRAR", "OTRA", DiskTexts.Keys)));
        Assert.StartsWith("discos.conv.err.confirm.serie", Err(() => ConversionConfirmation.Create(p, "BORRAR", null, DiskTexts.Keys)));
        Assert.Equal(p.Fingerprint, ConversionConfirmation.Create(p, "ERASE", " serx ", DiskTexts.Keys).Fingerprint);
    }
}

public class ConversionEngineTests
{
    private const long MiB = ConvWorld.MiB, GiB = ConvWorld.GiB;

    private static readonly string[] OrdenZfs =
    {
        "resize:1:11264", $"create:{1 + 100 * 1024 - 11 * 1024}:{11 * 1024}", "zpool.create:PoolE:True:Z", "copiar", "readonly:E:True",
        "zpool.export", "zpool.import", "firma", "verificar", "firma", "zpool.scrub", "readonly:E:True", "confirmar", "firma", "delete:1",
        "create:1:" + (100 * 1024 - 11 * 1024), "zpool.add", "zpool.remove", $"delete:{1 + 100 * 1024 - 11 * 1024}",
        $"resize:1:{100 * 1024}", "zpool.online-e", "zfs.driveletter:E", "zpool.persist:PoolE", "zpool.importknown", "zpool.scrub",
    };

    [Fact]
    public async Task ZfsCorreLosPasosEnOrdenYDejaElPoolConElDiscoEntero()
    {
        using var r = new Rig();
        var plan = r.Plan(ConversionTarget.Zfs);
        var rep = await r.Run(plan);

        Assert.False(rep.Aborted, rep.AbortReason);
        Assert.Equal(OrdenZfs, r.S.Trace);
        // Una sola copia: A (E:) hacia el pool (letra temporal Z:), verificada contra A.
        Assert.Single(r.Copy.Calls);
        Assert.Equal(r.World.AVolume, r.Copy.Calls[0].Source);   // el volumen \?\Volume{GUID}\, no la letra
        Assert.Equal(@"Z:\", r.Copy.Calls[0].Destination);
        Assert.Equal(DestinationProfile.Auto, r.Copy.Calls[0].DestinationProfile);
        Assert.Equal((r.World.AVolume, @"Z:\"), r.Verifier.Calls[0]);
        // Estado final: una sola partición C que llega hasta donde llegaba A; el pool tiene solo C y la letra E.
        var c = Assert.Single(r.World.Parts);
        Assert.Equal(MiB, c.Offset);
        Assert.Equal(100 * GiB, c.Length);
        var pool = Assert.Single(r.Zfs.Pools);
        Assert.Equal(new[] { c.GptId!.Value }, pool.Value.Vdevs);
        Assert.Equal('E', pool.Value.Letter);
        Assert.False(File.Exists(plan.JournalPath));
    }

    [Fact]
    public async Task ZfsInstalaOpenZfsSiFalta()
    {
        using var r = new Rig();
        r.Installer.State = ZfsInstallState.NotInstalled;
        var rep = await r.Run(r.Plan(ConversionTarget.Zfs));
        Assert.False(rep.Aborted, rep.AbortReason);
        Assert.Equal("instalar", r.S.Trace[0]);
    }

    [Fact]
    public async Task SiOpenZfsPideReiniciarNoTocaNada()
    {
        using var r = new Rig();
        r.Installer.State = ZfsInstallState.NotInstalled;
        r.Installer.AfterInstall = ZfsInstallState.NeedsReboot;
        var antes = r.World.Snapshot();
        var rep = await r.Run(r.Plan(ConversionTarget.Zfs));
        Assert.True(rep.Aborted);
        Assert.Contains("reiniciar", rep.AbortReason);
        Assert.Equal(antes, r.World.Snapshot());
    }

    [Fact]
    public async Task DevDriveCorreLosPasosYDejaLaLetraOriginal()
    {
        using var r = new Rig();
        var plan = r.Plan(ConversionTarget.DevDrive);
        var rep = await r.Run(plan);
        Assert.False(rep.Aborted, rep.AbortReason);
        Assert.Equal(new[]
        {
            "resize:1:11264", $"create:{1 + 11 * 1024}:{89 * 1024}", "letra+:Z", "devdrive:Z:Datos", "copiar", "readonly:E:True", "firma", "verificar", "firma", "readonly:E:True", "confirmar", "firma", "delete:1", "letra-:Z", "letra+:E",
        }, r.S.Trace);
        var b = Assert.Single(r.World.Parts);
        Assert.Equal("E", b.DriveLetter);
        Assert.Equal("ReFS", b.FileSystem);
        Assert.Equal(89 * GiB, b.Length);
        Assert.Empty(r.Zfs.Pools);
    }

    // ------------------------------------------------------------ revertir antes de borrar A

    private static void AssertIntacta(Rig r, long length = 100 * GiB)
    {
        var a = Assert.Single(r.World.Parts);
        Assert.Equal(1, a.Number);
        Assert.Equal(MiB, a.Offset);
        Assert.Equal(length, a.Length);
        Assert.Equal("E", a.DriveLetter);
        Assert.Equal(r.World.AGuid, a.GptId);
        Assert.Empty(r.Zfs.Pools);
        Assert.DoesNotContain("delete:1", r.S.Trace);
    }

    [Theory]
    [InlineData("create:")]           // falla al crear B
    [InlineData("zpool.create:")]     // falla al crear el pool
    [InlineData("copiar")]
    [InlineData("verificar")]
    [InlineData("zpool.scrub")]       // el scrub de la verificación
    public async Task SiFallaAntesDeBorrarARevierteTodo(string falla)
    {
        using var r = new Rig();
        var plan = r.Plan(ConversionTarget.Zfs);
        r.S.FailAlways = falla == "create:" ? $"create:{plan.TempOffset / MiB}:{plan.TempLength / MiB}"
                       : falla == "zpool.create:" ? "zpool.create:PoolE:True:Z" : falla;
        var rep = await r.Run(plan);
        Assert.True(rep.Aborted);
        r.S.FailAlways = null;
        AssertIntacta(r);
        Assert.False(File.Exists(plan.JournalPath));
        Assert.Contains(rep.Entries, e => e.Item == "discos.conv.informe.revertir" && e.Status == ReportStatus.Ok);
    }

    [Fact]
    public async Task ElPoolCreadoSeDestruyeAlRevertir()
    {
        using var r = new Rig();
        r.S.FailAlways = "verificar";
        var plan = r.Plan(ConversionTarget.Zfs);
        await r.Run(plan);
        Assert.Contains("zpool.destroy", r.S.Trace);
        AssertIntacta(r);
    }

    [Fact]
    public async Task UnaCopiaConFallasRevierte()
    {
        using var r = new Rig();
        r.Copy.Result = o =>
        {
            var rep = new Report { Operation = "Copia", Source = o.Source, Destination = o.Destination };
            rep.Add(new ReportEntry("x.txt", ReportStatus.Failed, "disco lleno"));
            return rep;
        };
        var rep = await r.Run(r.Plan(ConversionTarget.Zfs));
        Assert.True(rep.Aborted);
        Assert.Contains("discos.conv.err.copia.fallas", rep.AbortReason);
        AssertIntacta(r);
    }

    [Fact]
    public async Task UnaVerificacionConDiferenciasRevierteYNoBorra()
    {
        using var r = new Rig();
        r.Verifier.Differences = new[] { "a.txt: el contenido no coincide" };
        var rep = await r.Run(r.Plan(ConversionTarget.Zfs));
        Assert.True(rep.Aborted);
        Assert.Contains("discos.conv.err.verificar", rep.AbortReason);
        AssertIntacta(r);
        Assert.DoesNotContain("confirmar", r.S.Trace);
    }

    [Fact]
    public async Task SiNoSeConfirmaSeRevierteYNoSeBorra()
    {
        using var r = new Rig();
        r.Decline = true;
        var plan = r.Plan(ConversionTarget.Zfs);
        var rep = await r.Run(plan);
        Assert.True(rep.Aborted);
        Assert.Equal("discos.conv.informe.noconfirmado", rep.AbortReason);
        AssertIntacta(r);
        Assert.False(File.Exists(plan.JournalPath));
    }

    [Fact]
    public async Task UnaConfirmacionDeOtroPlanNoSirve()
    {
        using var r = new Rig();
        var plan = r.Plan(ConversionTarget.Zfs);
        var otro = r.Plan(ConversionTarget.DevDrive);
        var rep = await r.Engine.RunAsync(plan, (_, _) => Task.FromResult<ConversionConfirmation?>(ConversionConfirmation.Create(otro, "BORRAR", "SERX", DiskTexts.Keys)),
            new NullSink(), CancellationToken.None);
        Assert.True(rep.Aborted);
        AssertIntacta(r);
    }

    [Fact]
    public async Task CancelarAntesDeBorrarRevierte()
    {
        using var r = new Rig();
        using var cts = new CancellationTokenSource();
        var plan = r.Plan(ConversionTarget.Zfs);
        var rep = await r.Engine.RunAsync(plan, (p, ct) => { cts.Cancel(); ct.ThrowIfCancellationRequested(); return Task.FromResult<ConversionConfirmation?>(null); }, new NullSink(), cts.Token);
        Assert.True(rep.Aborted);
        Assert.Equal("discos.conv.informe.cancelado", rep.AbortReason);
        AssertIntacta(r);
    }

    [Fact]
    public async Task EnDevDriveTambienRevierte()
    {
        using var r = new Rig();
        r.S.FailAlways = "verificar";
        var rep = await r.Run(r.Plan(ConversionTarget.DevDrive));
        Assert.True(rep.Aborted);
        AssertIntacta(r);
    }

    // ------------------------------------------------------------ después de borrar A: no se revierte, se retoma

    [Fact]
    public async Task SiFallaDespuesDeBorrarANoRevierteYSePuedeRetomar()
    {
        using var r = new Rig();
        var plan = r.Plan(ConversionTarget.Zfs);
        r.S.FailOnce = "zpool.add";
        var rep = await r.Run(plan);
        Assert.True(rep.Aborted);
        Assert.Contains("discos.conv.informe.retomar", rep.AbortReason);
        Assert.DoesNotContain("zpool.destroy", r.S.Trace);
        Assert.True(File.Exists(plan.JournalPath));
        Assert.DoesNotContain(r.World.Parts, p => p.Number == 1);   // A ya no está

        var pend = r.Engine.FindPending(r.World.Disk);
        Assert.NotNull(pend);
        Assert.Equal(plan.Fingerprint, pend!.Fingerprint);
        var rep2 = await r.Run(pend);
        Assert.False(rep2.Aborted, rep2.AbortReason);
        var c = Assert.Single(r.World.Parts);
        Assert.Equal(100 * GiB, c.Length);
        Assert.Equal('E', r.Zfs.Pools["PoolE"].Letter);
        Assert.False(File.Exists(plan.JournalPath));
    }

    /// <summary>Muere el proceso en CADA llamada que modifica algo; al retomar, el resultado final es el de una corrida sin cortes.</summary>
    [Theory]
    [InlineData(ConversionTarget.Zfs)]
    [InlineData(ConversionTarget.DevDrive)]
    public async Task RetomaDesdeCadaPaso(ConversionTarget target)
    {
        string esperado; int total;
        using (var limpio = new Rig())
        {
            var rep = await limpio.Run(limpio.Plan(target));
            Assert.False(rep.Aborted, rep.AbortReason);
            esperado = limpio.World.Snapshot();
            total = limpio.S.Count;
        }
        Assert.True(total >= 8);

        for (int n = 1; n <= total; n++)
        {
            using var r = new Rig();
            var plan = r.Plan(target);
            r.S.CrashAt = n;
            var rep1 = await r.Run(plan);
            Assert.True(rep1.Aborted, $"n={n}");
            Assert.True(File.Exists(plan.JournalPath), $"n={n}: el diario tiene que seguir");

            // Reinicio: el proceso nuevo ve el mismo disco y retoma desde el diario.
            r.S.Dead = false; r.S.CrashAt = -1;
            var pend = r.Engine.FindPending(r.World.Disk);
            Assert.NotNull(pend);
            var rep2 = await r.Run(pend!, r.Make());
            Assert.False(rep2.Aborted, $"n={n}: {rep2.AbortReason}");
            Assert.Equal(esperado, r.World.Snapshot());
            Assert.False(File.Exists(plan.JournalPath), $"n={n}");
            // El Origen solo se borra una vez, y nunca antes de que haya habido confirmación.
            Assert.Single(r.S.Trace, t => t == "delete:1");
            Assert.True(r.S.Trace.IndexOf("confirmar") < r.S.Trace.IndexOf("delete:1"), $"n={n}");
            if (target == ConversionTarget.Zfs)
            {
                var pool = Assert.Single(r.Zfs.Pools);
                Assert.Single(pool.Value.Vdevs);
                Assert.Equal('E', pool.Value.Letter);
            }
        }
    }

    [Fact]
    public async Task LaConfirmacionSePideDeNuevoAlRetomarAntesDeBorrar()
    {
        using var r = new Rig();
        var plan = r.Plan(ConversionTarget.Zfs);
        // Muere justo al ir a borrar A: la confirmación ya se dio, pero no queda anotada.
        r.S.CrashAt = OrdenZfs.Where(t => t != "confirmar").ToList().IndexOf("delete:1") + 1;
        var rep1 = await r.Run(plan);
        Assert.True(rep1.Aborted);
        Assert.Equal(1, r.Confirms);
        Assert.DoesNotContain("delete:1", r.S.Trace);
        r.S.Dead = false; r.S.CrashAt = -1;
        var rep = await r.Run(r.Engine.FindPending(r.World.Disk)!, r.Make());
        Assert.False(rep.Aborted, rep.AbortReason);
        Assert.Equal(2, r.Confirms);
    }

    [Fact]
    public async Task RetomarDespuesDeBorrarANoPideConfirmar()
    {
        using var r = new Rig();
        var plan = r.Plan(ConversionTarget.Zfs);
        r.S.FailOnce = "zpool.add";
        await r.Run(plan);
        Assert.Equal(1, r.Confirms);
        var rep = await r.Run(r.Engine.FindPending(r.World.Disk)!);
        Assert.False(rep.Aborted, rep.AbortReason);
        Assert.Equal(1, r.Confirms);
    }

    // ------------------------------------------------------------ diario y plan

    [Fact]
    public async Task UnDiarioDeOtroPlanNoSeToca()
    {
        using var r = new Rig();
        var plan = r.Plan(ConversionTarget.Zfs);
        Directory.CreateDirectory(r.Dir);
        await File.WriteAllTextAsync(plan.JournalPath, "PLAN\tOTRAHUELLA\nS\tShrinkSource\n");
        var antes = r.World.Snapshot();
        var rep = await r.Run(plan);
        Assert.True(rep.Aborted);
        Assert.Contains("discos.conv.err.pendiente", rep.AbortReason);
        Assert.Equal(antes, r.World.Snapshot());
        Assert.StartsWith("PLAN\tOTRAHUELLA", await File.ReadAllTextAsync(plan.JournalPath));
    }

    [Fact]
    public async Task SiElDiscoCambioDesdeElPlanNoTocaNada()
    {
        using var r = new Rig();
        var plan = r.Plan(ConversionTarget.Zfs);
        r.World.Facts.Volumes[r.World.AVolume] = ("Datos", 100 * GiB, 88 * GiB);   // ahora usa 12 GiB y no 10: el achique ya no es el del plan
        var rep = await r.Run(plan);
        Assert.True(rep.Aborted);
        Assert.Contains("discos.conv.err.plancambio", rep.AbortReason);
        Assert.Empty(r.S.Trace);
    }

    [Fact]
    public async Task ElDiarioGuardaElPlanParaRetomar()
    {
        using var r = new Rig();
        var plan = r.Plan(ConversionTarget.Zfs);
        r.S.FailOnce = "zpool.add";
        await r.Run(plan);
        var p = ConversionJournal.ReadPlan(plan.JournalPath)!;
        Assert.Equal(plan.Fingerprint, p.Fingerprint);
        Assert.Equal(plan.StepIds, p.StepIds);
        Assert.Equal(plan.Steps, p.Steps);
        Assert.Equal(plan.TempOffset, p.TempOffset);
        Assert.Equal(plan.ShrunkLength, p.ShrunkLength);
        Assert.Equal(plan.Source.Disk.Serial, p.Source.Disk.Serial);
        Assert.Equal(plan.Source.GptId, p.Source.GptId);
        Assert.Equal('E', p.SourceLetter);
    }

    [Fact]
    public void SinDiarioNoHayNadaPendiente()
    {
        using var r = new Rig();
        Assert.Null(r.Engine.FindPending(r.World.Disk));
    }

    [Fact]
    public async Task CadaPasoRevalidaLaIdentidadDelDisco()
    {
        using var r = new Rig();
        var plan = r.Plan(ConversionTarget.Zfs);
        // Después de copiar, "otro disco" ocupa ese número: el paso que sigue aborta sin borrar A.
        r.S.OnHit = h => { if (h == "copiar") r.World.Disk = r.World.Disk with { Serial = "OTRO" }; };
        var rep = await r.Run(plan);
        Assert.True(rep.Aborted);
        Assert.Contains("discos.err.disco.cambio", rep.AbortReason);
        Assert.DoesNotContain("delete:1", r.S.Trace);
        Assert.Contains(r.World.Parts, p => p.Number == 1 && p.GptId == r.World.AGuid);
    }
}
