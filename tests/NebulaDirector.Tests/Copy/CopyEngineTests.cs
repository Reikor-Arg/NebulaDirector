// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Copy;
using NebulaDirector.Core.Hashing;

namespace NebulaDirector.Tests.Copy;

public class CopyEngineTests
{
    private static string Ext(string p) => @"\\?\" + p;

    private static void AssertSameFiles(string src, string dst)
    {
        var opts = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var a = Directory.EnumerateFiles(Ext(src), "*", opts).Select(f => f[(src.Length + 5)..]).OrderBy(x => x).ToList();
        var b = Directory.EnumerateFiles(Ext(dst), "*", opts).Select(f => f[(dst.Length + 5)..]).Where(f => !f.StartsWith(".NebulaDirector")).OrderBy(x => x).ToList();
        Assert.Equal(a, b);
        foreach (var rel in a)
            Assert.Equal(FileHasher.HashFile(Path.Combine(src, rel)), FileHasher.HashFile(Path.Combine(dst, rel)));
    }

    [Fact]
    public async Task Copia_arbol_con_archivos_vacios_carpetas_vacias_y_progreso()
    {
        using var t = new TempTree();
        t.WriteSrc("a.txt", "hola");
        t.WriteSrc(@"sub\b.txt", new string('x', 100_000));
        t.WriteSrc(@"sub\hondo\c.txt", "");
        Directory.CreateDirectory(t.S("vacia"));
        var big = new byte[9 * 1024 * 1024 + 5];
        new Random(1).NextBytes(big);
        t.WriteSrcBytes("grande.bin", big);
        var progress = new TestProgress();

        var r = await Run.Copy(t, progress: progress);

        Assert.False(r.Aborted, r.AbortReason);
        Assert.DoesNotContain(r.Entries, e => e.Status == ReportStatus.Failed);
        Assert.Equal(4, r.Entries.Count(e => e.Status == ReportStatus.Ok));
        AssertSameFiles(t.Src, t.Dst);
        Assert.True(Directory.Exists(t.D("vacia")));
        Assert.True(r.BytesCopied >= big.Length);
        Assert.True(r.BytesVerified >= big.Length);
        Assert.False(Directory.Exists(t.D(".NebulaDirector")), "el diario se borra al terminar sin aborto");
        var last = progress.Infos[^1];
        Assert.Equal("Terminado", last.Phase);
        Assert.Equal(last.BytesTotal, last.BytesDone);
    }

    [Fact]
    public async Task Rutas_de_mas_de_300_caracteres()
    {
        using var t = new TempTree();
        string deep = string.Join(@"\", Enumerable.Range(0, 8).Select(i => new string((char)('a' + i), 40)));
        string rel = deep + @"\archivo-con-ruta-larguisima.txt";
        Assert.True((t.Src + "\\" + rel).Length > 300);
        Directory.CreateDirectory(Ext(Path.Combine(t.Src, deep)));
        File.WriteAllText(Ext(Path.Combine(t.Src, rel)), "contenido de ruta larga");

        var r = await Run.Copy(t);

        Assert.False(r.Aborted, r.AbortReason);
        Assert.DoesNotContain(r.Entries, e => e.Status == ReportStatus.Failed);
        string dst = Ext(Path.Combine(t.Dst, rel));
        Assert.True((t.Dst + "\\" + rel).Length > 300);
        Assert.Equal("contenido de ruta larga", File.ReadAllText(dst));
    }

    [Fact]
    public async Task Copia_streams_ADS_verificados()
    {
        using var t = new TempTree();
        var p = t.WriteSrc("a.txt", "principal");
        var ads = new byte[200_000];
        new Random(3).NextBytes(ads);
        File.WriteAllBytes(p + ":uno", ads);
        File.WriteAllText(p + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
        Directory.CreateDirectory(t.S("carpeta"));
        File.WriteAllText(t.S("carpeta") + ":marca", "en carpeta");

        var r = await Run.Copy(t);

        Assert.False(r.Aborted, r.AbortReason);
        Assert.DoesNotContain(r.Entries, e => e.Status == ReportStatus.Failed);
        Assert.Equal("principal", File.ReadAllText(t.D("a.txt")));
        Assert.Equal(FileHasher.HashFile(p, "uno"), FileHasher.HashFile(t.D("a.txt"), "uno"));
        Assert.Equal("[ZoneTransfer]\r\nZoneId=3\r\n", File.ReadAllText(t.D("a.txt") + ":Zone.Identifier"));
        Assert.Equal("en carpeta", File.ReadAllText(t.D("carpeta") + ":marca"));
    }

    [Fact]
    public async Task Archivo_sparse_queda_sparse_y_solo_ocupa_los_rangos_con_datos()
    {
        using var t = new TempTree();
        string p = t.S("disperso.bin");
        const long logical = 64L * 1024 * 1024;
        using (var fs = new FileStream(p, FileMode.Create, FileAccess.ReadWrite))
        {
            Assert.True(Win32.SetSparseFlag(fs.SafeFileHandle), "no se pudo marcar sparse el Origen: " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
            var chunk = new byte[64 * 1024];
            new Random(5).NextBytes(chunk);
            fs.Write(chunk);
            fs.Position = 40L * 1024 * 1024;
            fs.Write(chunk);
            fs.SetLength(logical);
        }
        Assert.True(Win32.AllocatedSize(p) < 4 * 1024 * 1024, "el Origen debería ser disperso");

        var r = await Run.Copy(t);

        Assert.False(r.Aborted, r.AbortReason);
        Assert.DoesNotContain(r.Entries, e => e.Status == ReportStatus.Failed);
        Assert.Equal(logical, new FileInfo(t.D("disperso.bin")).Length);
        Assert.True(File.GetAttributes(t.D("disperso.bin")).HasFlag(FileAttributes.SparseFile));
        Assert.True(Win32.AllocatedSize(t.D("disperso.bin")) < 4 * 1024 * 1024, "el Destino no debe ocupar los huecos");
        Assert.Equal(FileHasher.HashFile(p), FileHasher.HashFile(t.D("disperso.bin")));
    }

    [Fact]
    public async Task Archivo_comprimido_NTFS_queda_comprimido()
    {
        using var t = new TempTree();
        string p = t.S("comp.txt");
        using (var fs = new FileStream(p, FileMode.Create, FileAccess.ReadWrite))
        {
            Assert.True(Win32.SetCompressionFlag(fs.SafeFileHandle), "no se pudo comprimir el Origen: " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
            fs.Write(System.Text.Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("compresible ", 100_000))));
        }
        Assert.True(File.GetAttributes(p).HasFlag(FileAttributes.Compressed));

        var r = await Run.Copy(t);

        Assert.False(r.Aborted, r.AbortReason);
        Assert.DoesNotContain(r.Entries, e => e.Status == ReportStatus.Failed);
        Assert.True(File.GetAttributes(t.D("comp.txt")).HasFlag(FileAttributes.Compressed));
        Assert.True(Win32.AllocatedSize(t.D("comp.txt")) < new FileInfo(p).Length / 2);
        Assert.Equal(FileHasher.HashFile(p), FileHasher.HashFile(t.D("comp.txt")));
    }

    [Fact]
    public async Task Enlace_duro_queda_como_enlace_duro_con_el_mismo_FileId()
    {
        using var t = new TempTree();
        string a = t.WriteSrc(@"x\a.txt", "contenido compartido");
        Directory.CreateDirectory(t.S("y"));
        Assert.True(Win32.CreateHardLinkW(t.S(@"y\b.txt"), a, IntPtr.Zero));
        Assert.True(Win32.CreateHardLinkW(t.S(@"y\c.txt"), a, IntPtr.Zero));

        var r = await Run.Copy(t);

        Assert.False(r.Aborted, r.AbortReason);
        Assert.DoesNotContain(r.Entries, e => e.Status == ReportStatus.Failed);
        var ma = Win32.QueryMetaPath(Ext(t.D(@"x\a.txt")), false);
        var mb = Win32.QueryMetaPath(Ext(t.D(@"y\b.txt")), false);
        var mc = Win32.QueryMetaPath(Ext(t.D(@"y\c.txt")), false);
        Assert.Equal(3u, ma.Links);
        Assert.Equal(ma.LinkKey, mb.LinkKey);
        Assert.Equal(ma.LinkKey, mc.LinkKey);
        Assert.Equal("contenido compartido", File.ReadAllText(t.D(@"y\c.txt")));
        // los datos se escribieron una sola vez
        Assert.Equal(1, r.Entries.Count(e => e.Status == ReportStatus.Ok && (e.Reason ?? "").StartsWith("Enlace duro") == false));
    }

    [Fact]
    public async Task Junction_se_copia_como_junction_y_no_se_sigue()
    {
        using var t = new TempTree();
        t.WriteSrc(@"real\dentro.txt", "no debe copiarse dos veces");
        Run.MakeJunction(t.S("enlace"), t.S("real"));

        var r = await Run.Copy(t);

        Assert.False(r.Aborted, r.AbortReason);
        Assert.DoesNotContain(r.Entries, e => e.Status == ReportStatus.Failed);
        var di = new DirectoryInfo(t.D("enlace"));
        Assert.True(di.Attributes.HasFlag(FileAttributes.ReparsePoint));
        Assert.Equal(Win32.QueryMetaPath(Ext(t.S("enlace")), true).Attributes & 0x400, Win32.QueryMetaPath(Ext(t.D("enlace")), true).Attributes & 0x400);
        // la junction del Destino apunta al Origen (copiada cruda), no es una carpeta real con contenido copiado
        Assert.Equal(Path.GetFullPath(t.S("real")), Path.GetFullPath(di.LinkTarget!.Replace(@"\??\", "")), ignoreCase: true);
        Assert.Contains(r.Entries, e => e.Item == "enlace" && e.Status == ReportStatus.Ok);
        Assert.DoesNotContain(r.Entries, e => e.Item.StartsWith(@"enlace\"));
    }

    [SymlinkFact]
    public async Task Symlink_de_carpeta_se_copia_como_symlink_y_no_se_sigue()
    {
        using var t = new TempTree();
        t.WriteSrc(@"real\dentro.txt", "x");
        Directory.CreateSymbolicLink(t.S("simbolico"), t.S("real"));
        t.WriteSrc("archivo.txt", "y");
        File.CreateSymbolicLink(t.S("simbolico.txt"), t.S("archivo.txt"));

        var r = await Run.Copy(t);

        Assert.False(r.Aborted, r.AbortReason);
        Assert.DoesNotContain(r.Entries, e => e.Status == ReportStatus.Failed);
        var di = new DirectoryInfo(t.D("simbolico"));
        Assert.True(di.Attributes.HasFlag(FileAttributes.ReparsePoint));
        Assert.Equal(new DirectoryInfo(t.S("simbolico")).LinkTarget, di.LinkTarget);
        Assert.Equal(new FileInfo(t.S("simbolico.txt")).LinkTarget, new FileInfo(t.D("simbolico.txt")).LinkTarget);
        Assert.DoesNotContain(r.Entries, e => e.Item.StartsWith(@"simbolico\"));
    }

    [Fact]
    public async Task Fechas_y_atributos_de_archivos_y_carpetas()
    {
        using var t = new TempTree();
        string f = t.WriteSrc(@"carpeta\f.txt", "datos");
        string d = t.S("carpeta");
        File.SetCreationTimeUtc(f, new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(f, new DateTime(2005, 6, 7, 8, 9, 10, DateTimeKind.Utc));
        File.SetLastAccessTimeUtc(f, new DateTime(2010, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetAttributes(f, FileAttributes.Hidden | FileAttributes.ReadOnly);
        Directory.SetCreationTimeUtc(d, new DateTime(1999, 9, 9, 9, 9, 9, DateTimeKind.Utc));
        Directory.SetLastWriteTimeUtc(d, new DateTime(2003, 3, 3, 3, 3, 3, DateTimeKind.Utc));
        File.SetAttributes(d, FileAttributes.Hidden);

        var r = await Run.Copy(t);

        Assert.False(r.Aborted, r.AbortReason);
        Assert.DoesNotContain(r.Entries, e => e.Status == ReportStatus.Failed);
        var df = new FileInfo(t.D(@"carpeta\f.txt"));
        Assert.Equal(new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc), df.CreationTimeUtc);
        Assert.Equal(new DateTime(2005, 6, 7, 8, 9, 10, DateTimeKind.Utc), df.LastWriteTimeUtc);
        Assert.Equal(new DateTime(2010, 1, 1, 0, 0, 0, DateTimeKind.Utc), df.LastAccessTimeUtc);
        Assert.Equal(FileAttributes.Hidden | FileAttributes.ReadOnly, df.Attributes & (FileAttributes.Hidden | FileAttributes.ReadOnly));
        var dd = new DirectoryInfo(t.D("carpeta"));
        Assert.Equal(new DateTime(1999, 9, 9, 9, 9, 9, DateTimeKind.Utc), dd.CreationTimeUtc);
        Assert.Equal(new DateTime(2003, 3, 3, 3, 3, 3, DateTimeKind.Utc), dd.LastWriteTimeUtc);
        Assert.True(dd.Attributes.HasFlag(FileAttributes.Hidden));
        // fecha de cambio (ChangeTime)
        Assert.Equal(Win32.QueryMetaPath(Ext(f), false).Change, Win32.QueryMetaPath(Ext(t.D(@"carpeta\f.txt")), false).Change);
    }

    [Fact]
    public async Task La_DACL_se_copia_incluida_la_proteccion_de_herencia()
    {
        using var t = new TempTree();
        string f = t.WriteSrc("seg.txt", "protegido");
        var fi = new FileInfo(f);
        var sec = fi.GetAccessControl();
        sec.SetAccessRuleProtection(true, true);
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinGuestsSid, null),
                                                   FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                                                   FileSystemRights.WriteData, AccessControlType.Deny));
        fi.SetAccessControl(sec);
        string expected = new FileInfo(f).GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access);

        var r = await Run.Copy(t);

        Assert.False(r.Aborted, r.AbortReason);
        Assert.DoesNotContain(r.Entries, e => e.Status == ReportStatus.Failed);
        string actual = new FileInfo(t.D("seg.txt")).GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access);
        Assert.Equal(expected, actual);
        Assert.Contains("P", actual.Split('(')[0]);   // DACL protegida
    }

    [Fact]
    public async Task Excluye_archivos_de_sistema_y_el_Destino_si_esta_dentro_del_Origen()
    {
        using var t = new TempTree();
        t.WriteSrc("normal.txt", "ok");
        t.WriteSrc(@"$RECYCLE.BIN\x.txt", "no");
        t.WriteSrc(@"System Volume Information\y.txt", "no");
        t.WriteSrc("pagefile.sys", "no");
        t.WriteSrc("hiberfil.sys", "no");
        t.WriteSrc("swapfile.sys", "no");
        string inside = t.S("salida");
        var engine = Run.NewEngine();
        var progress = new TestProgress();

        var r = await engine.RunAsync(new CopyOptions(t.Src, inside, ConflictMode.Automatic, UseSnapshot: false),
                                      new FixedResolver(ConflictAction.Skip, false), progress, default);

        Assert.False(r.Aborted, r.AbortReason);
        Assert.True(File.Exists(Path.Combine(inside, "normal.txt")));
        foreach (var n in new[] { "$RECYCLE.BIN", "System Volume Information", "pagefile.sys", "hiberfil.sys", "swapfile.sys", "salida" })
            Assert.False(Directory.Exists(Path.Combine(inside, n)) || File.Exists(Path.Combine(inside, n)), n);
        Assert.False(Directory.Exists(Path.Combine(inside, "salida")));
        Assert.Equal(5, r.Entries.Count(e => e.Status == ReportStatus.Skipped && e.Reason!.StartsWith("Excluido")));
    }

    [Fact]
    public async Task Origen_ilegible_se_informa_como_Failed_y_se_sigue()
    {
        using var t = new TempTree();
        t.WriteSrc("bien.txt", "ok");
        string bloqueado = t.WriteSrc("bloqueado.txt", "lo tiene otro proceso");
        using var lockFs = new FileStream(bloqueado, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var r = await Run.Copy(t, readRetries: 1);

        Assert.False(r.Aborted, r.AbortReason);
        Assert.Contains(r.Entries, e => e.Item == "bloqueado.txt" && e.Status == ReportStatus.Failed);
        Assert.Contains(r.Entries, e => e.Item == "bien.txt" && e.Status == ReportStatus.Ok);
        Assert.False(File.Exists(t.D("bloqueado.txt")), "no queda un archivo a medias");
        Assert.Equal("ok", File.ReadAllText(t.D("bien.txt")));
    }

    [Fact]
    public async Task Origen_inexistente_aborta_con_motivo()
    {
        using var t = new TempTree();
        var engine = Run.NewEngine();
        var r = await engine.RunAsync(new CopyOptions(t.S("noexiste"), t.Dst, ConflictMode.Automatic, UseSnapshot: false),
                                      new FixedResolver(ConflictAction.Skip, false), new TestProgress(), default);
        Assert.True(r.Aborted);
        Assert.Contains("no existe", r.AbortReason);
    }

    [Fact]
    public async Task Si_UseSnapshot_y_no_se_puede_crear_aborta_sin_copiar()
    {
        using var t = new TempTree();
        t.WriteSrc("a.txt", "a");
        var fake = new FakeSnapshotProvider();
        var r = await new CopyEngine(fake).RunAsync(new CopyOptions(t.Src, t.Dst, ConflictMode.Automatic, UseSnapshot: true),
                                                    new FixedResolver(ConflictAction.Skip, false), new TestProgress(), default);
        Assert.Equal(1, fake.Calls);
        Assert.True(r.Aborted);
        Assert.Contains("Instantánea", r.AbortReason);
        Assert.False(File.Exists(t.D("a.txt")));
    }
}
