// SPDX-License-Identifier: GPL-3.0-or-later
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Copy;
using NebulaDirector.Core.Snapshots;

namespace NebulaDirector.Tests.Copy;

/// <summary>Enlaces preexistentes en el Destino, reanálisis no-enlace, reemplazo, exclusiones y demás endurecimientos (sin admin).</summary>
public class SeguridadDestinoTests
{
    // ---- Reanálisis: se copian como enlace salvo los que llevan datos ----

    [Theory]
    [InlineData(0xA000000Cu, false)]   // symlink
    [InlineData(0xA0000003u, false)]   // junction (mount point)
    [InlineData(0x8000001Bu, false)]   // APPEXECLINK (alias de ejecución de apps): se copia tal cual
    [InlineData(0x80000023u, false)]   // AF_UNIX
    [InlineData(0x9000001Au, true)]    // CLOUD
    [InlineData(0x9000101Au, true)]    // CLOUD_1
    [InlineData(0x9000F01Au, true)]    // CLOUD_F
    [InlineData(0x9000001Bu, false)]   // no es de la familia CLOUD
    [InlineData(0x80000017u, true)]    // WOF
    [InlineData(0x80000013u, true)]    // dedup
    [InlineData(0x9000001Cu, true)]    // PROJFS
    [InlineData(0u, false)]
    public void Solo_los_reanalisis_con_datos_se_tratan_como_comunes(uint tag, bool esperado) =>
        Assert.Equal(esperado, Win32.IsDataReparse(tag));

    // ---- Hallazgo 10 y 4: exclusiones solo en la raíz; errores de listado ----

    [Fact]
    public void Las_exclusiones_valen_solo_en_la_raiz_del_Origen()
    {
        Assert.True(Scanner.IsExcluded("", "pagefile.sys"));
        Assert.True(Scanner.IsExcluded("", "$recycle.bin"));
        Assert.False(Scanner.IsExcluded(@"sub", "$RECYCLE.BIN"));
        Assert.False(Scanner.IsExcluded(@"a\b", ".NebulaDirector"));
    }

    [Fact]
    public async Task Una_carpeta_con_nombre_de_sistema_mas_adentro_se_copia()
    {
        using var t = new TempTree();
        t.WriteSrc(@"datos\$RECYCLE.BIN\x.txt", "mio");
        t.WriteSrc(@"datos\pagefile.sys", "mio tambien");

        var r = await Run.Copy(t);

        Assert.False(r.Aborted, r.AbortReason);
        Assert.Equal("mio", File.ReadAllText(t.D(@"datos\$RECYCLE.BIN\x.txt")));
        Assert.Equal("mio tambien", File.ReadAllText(t.D(@"datos\pagefile.sys")));
    }

    [Fact]
    public void Solo_NO_MORE_FILES_cierra_bien_un_listado()
    {
        Assert.False(Scanner.IsListingError(Win32.ERROR_NO_MORE_FILES));
        Assert.True(Scanner.IsListingError(5));
        Assert.True(Scanner.IsListingError(1117));
    }

    // ---- Hallazgo 5: ADS ----

    [Fact]
    public void Listar_streams_distingue_sin_streams_de_error()
    {
        Assert.True(FileCopier.NoStreams(Win32.ERROR_HANDLE_EOF));
        Assert.True(FileCopier.NoStreams(Win32.ERROR_INVALID_PARAMETER));
        Assert.False(FileCopier.NoStreams(5));
        Assert.False(FileCopier.NoStreams(Win32.ERROR_FILE_NOT_FOUND));

        using var t = new TempTree();
        string f = t.WriteSrc("a.txt", "x");
        Assert.Empty(FileCopier.ListStreams(@"\\?\" + f));
        File.WriteAllText(f + ":extra", "ads");
        Assert.Equal(new[] { "extra" }, FileCopier.ListStreams(@"\\?\" + f));
        Assert.Throws<SourceReadException>(() => FileCopier.ListStreams(@"\\?\" + t.S("no-existe.txt")));
    }

    // ---- Hallazgo 1: enlaces preexistentes en el Destino ----

    [Fact]
    public void IsUnder_compara_por_raiz_sin_distinguir_mayusculas()
    {
        Assert.True(DestGuard.IsUnder(@"\\?\H:\dest", @"\\?\h:\DEST\a\b.txt"));
        Assert.True(DestGuard.IsUnder(@"\\?\H:\dest", @"\\?\H:\dest"));
        Assert.False(DestGuard.IsUnder(@"\\?\H:\dest", @"\\?\H:\dest2\a.txt"));
        Assert.False(DestGuard.IsUnder(@"\\?\H:\dest", @"\\?\H:\otro\dest\a.txt"));
        Assert.True(DestGuard.IsUnder(@"\\?\H:", @"\\?\H:\a.txt"));
    }

    [Fact]
    public async Task Una_junction_preexistente_en_el_Destino_no_deja_escribir_afuera()
    {
        using var t = new TempTree();
        t.WriteSrc(@"sub\a.txt", "no debe salir del Destino");
        t.WriteSrc("normal.txt", "ok");
        string fuera = Path.Combine(t.Root, "fuera");
        Directory.CreateDirectory(fuera);
        Run.MakeJunction(t.D("sub"), fuera);

        var r = await Run.Copy(t);

        Assert.False(r.Aborted, r.AbortReason);
        Assert.Empty(Directory.GetFileSystemEntries(fuera));
        Assert.Contains(r.Entries, e => e.Item == "sub" && e.Status == ReportStatus.Failed && e.Reason!.StartsWith("Conflicto"));
        Assert.Contains(r.Entries, e => e.Item == "normal.txt" && e.Status == ReportStatus.Ok);
        Assert.True(new DirectoryInfo(t.D("sub")).Attributes.HasFlag(FileAttributes.ReparsePoint), "la junction del Destino queda como estaba");
    }

    [Fact]
    public async Task Un_Destino_que_es_junction_a_proposito_se_resuelve_y_funciona()
    {
        using var t = new TempTree();
        t.WriteSrc(@"sub\a.txt", "hola");
        string real = Path.Combine(t.Root, "real");
        string via = Path.Combine(t.Root, "via");
        Directory.CreateDirectory(real);
        Run.MakeJunction(via, real);

        var opts = new CopyOptions(t.Src, via, ConflictMode.Automatic, UseSnapshot: false, ReadRetries: 1, WriteRetries: 1);
        var r = await Run.NewEngine().RunAsync(opts, new FixedResolver(ConflictAction.Skip, false), new TestProgress(), default);

        Assert.False(r.Aborted, r.AbortReason);
        Assert.Equal("hola", File.ReadAllText(Path.Combine(real, "sub", "a.txt")));
    }

    // ---- Hallazgo 3: reemplazar no trunca los otros enlaces duros ----

    [Fact]
    public async Task Pisar_un_Destino_con_enlace_duro_no_toca_el_otro_nombre()
    {
        using var t = new TempTree();
        t.WriteSrc("f.txt", "contenido nuevo del Origen");
        File.WriteAllText(t.D("f.txt"), "viejo");
        Assert.True(Win32.CreateHardLinkW(t.D("otro.txt"), t.D("f.txt"), IntPtr.Zero));

        var r = await Run.Copy(t, ConflictMode.Ask, new FixedResolver(ConflictAction.Overwrite, true));

        Assert.False(r.Aborted, r.AbortReason);
        Assert.Equal("contenido nuevo del Origen", File.ReadAllText(t.D("f.txt")));
        Assert.Equal("viejo", File.ReadAllText(t.D("otro.txt")));
    }

    // ---- Hallazgo 8: BytesVerified exacto ----

    [Fact]
    public async Task BytesVerified_cuenta_cada_byte_una_sola_vez()
    {
        using var t = new TempTree();
        t.WriteSrcBytes("a.bin", new byte[100_000]);
        t.WriteSrcBytes(@"d\b.bin", new byte[23_456]);
        File.WriteAllText(t.S("a.bin") + ":ads", new string('x', 777));

        var r = await Run.Copy(t);

        Assert.False(r.Aborted, r.AbortReason);
        Assert.Equal(100_000 + 23_456 + 777, r.BytesVerified);
    }

    // ---- Hallazgo 1 (DACL de carpetas nuevas) ----

    [Fact]
    public void La_DACL_de_carpetas_nuevas_es_protegida_admin_mas_SYSTEM()
    {
        var sd = new RawSecurityDescriptor(ProtectedDacl.BuildDescriptor(), 0);
        Assert.True(sd.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclProtected));
        var sids = sd.DiscretionaryAcl!.Cast<CommonAce>().Select(a => a.SecurityIdentifier).ToList();
        Assert.Equal(2, sids.Count);
        Assert.Contains(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), sids);
        Assert.Contains(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), sids);
    }

    [Fact]
    public void Sin_ser_admin_no_se_protege_la_DACL()
    {
        using var p = ProtectedDacl.CreateIfAdministrator();
        Assert.Equal(ProtectedDacl.IsAdministrator(), p is not null);
    }

    // ---- Hallazgo 11: comparar el destino de un symlink ----

    private static byte[] Symlink(string substitute, string print, bool relative)
    {
        byte[] sub = Encoding.Unicode.GetBytes(substitute), prt = Encoding.Unicode.GetBytes(print);
        var b = new byte[20 + sub.Length + prt.Length];
        BitConverter.GetBytes(Win32.IO_REPARSE_TAG_SYMLINK).CopyTo(b, 0);
        BitConverter.GetBytes((ushort)(12 + sub.Length + prt.Length)).CopyTo(b, 4);
        BitConverter.GetBytes((ushort)0).CopyTo(b, 8);
        BitConverter.GetBytes((ushort)sub.Length).CopyTo(b, 10);
        BitConverter.GetBytes((ushort)sub.Length).CopyTo(b, 12);
        BitConverter.GetBytes((ushort)prt.Length).CopyTo(b, 14);
        BitConverter.GetBytes(relative ? 1u : 0u).CopyTo(b, 16);
        sub.CopyTo(b, 20);
        prt.CopyTo(b, 20 + sub.Length);
        return b;
    }

    [Fact]
    public void Se_comparan_los_destinos_de_dos_symlinks()
    {
        var abs1 = Symlink(@"\??\C:\datos\x", @"C:\datos\x", false);
        var abs2 = Symlink(@"\??\c:\DATOS\x", @"c:\datos\x", false);
        var otro = Symlink(@"\??\C:\datos\y", @"C:\datos\y", false);
        var rel1 = Symlink(@"..\x", @"..\x", true);
        var rel2 = Symlink(@"..\x", @"..\x", true);

        Assert.Equal(@"C:\datos\x", Metadata.SymlinkTarget(abs1));
        Assert.True(Metadata.SameSymlinkTarget(abs1, abs2));
        Assert.False(Metadata.SameSymlinkTarget(abs1, otro));
        Assert.True(Metadata.SameSymlinkTarget(rel1, rel2));
        Assert.False(Metadata.SameSymlinkTarget(rel1, abs1));
        Assert.Throws<IOException>(() => Metadata.SymlinkTarget(new byte[] { 1, 2, 3 }));
    }

    // ---- Hallazgo 12: Instantáneas propias ----

    [Fact]
    public void Solo_se_consideran_huerfanas_las_anotadas_de_procesos_muertos()
    {
        string dir = Path.Combine(TempTree.Base, "vss-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var reg = new ShadowRegistry(dir);
            reg.Add("{vivo-1}");
            using var yo = System.Diagnostics.Process.GetCurrentProcess();
            Assert.Empty(reg.Orphans());   // el dueño (este proceso) está vivo

            // Se simula un proceso muerto reescribiendo el dueño de una entrada y agregando otra ajena (no anotada) que jamás se toca.
            File.WriteAllLines(reg.FilePath, new[] { "{muerta-1}\t999999\t1", $"{{viva-2}}\t{yo.Id}\t{yo.StartTime.ToUniversalTime().Ticks}" });
            Assert.Equal(new[] { "{muerta-1}" }, reg.Orphans());

            var borradas = new List<string>();
            reg.CleanOrphans(borradas.Add);
            Assert.Equal(new[] { "{muerta-1}" }, borradas);
            Assert.Empty(reg.Orphans());
            Assert.Contains("{viva-2}", File.ReadAllText(reg.FilePath));
            Assert.DoesNotContain("{muerta-1}", File.ReadAllText(reg.FilePath));

            reg.Remove("{viva-2}");
            Assert.DoesNotContain("{viva-2}", File.ReadAllText(reg.FilePath));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Si_borrar_la_huerfana_falla_queda_anotada_para_reintentar()
    {
        string dir = Path.Combine(TempTree.Base, "vss-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var reg = new ShadowRegistry(dir);
            Directory.CreateDirectory(dir);
            File.WriteAllLines(reg.FilePath, new[] { "{muerta-1}\t999999\t1" });
            reg.CleanOrphans(_ => throw new InvalidOperationException("VSS no responde"));
            Assert.Equal(new[] { "{muerta-1}" }, reg.Orphans());
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    // ---- Streams: lista sobre handle ----

    [Fact]
    public void Interpretar_la_lista_de_streams_toma_solo_los_streams_con_nombre()
    {
        var ms = new MemoryStream();
        void Entry(string name, bool last)
        {
            byte[] n = Encoding.Unicode.GetBytes(name);
            int len = 24 + n.Length, total = last ? len : (len + 7) & ~7;
            var b = new byte[total];
            BitConverter.GetBytes(last ? 0u : (uint)total).CopyTo(b, 0);
            BitConverter.GetBytes((uint)n.Length).CopyTo(b, 4);
            n.CopyTo(b, 24);
            ms.Write(b);
        }
        Entry("::$DATA", false); Entry(":uno:$DATA", false); Entry(":dos:$DATA", true);
        var names = new List<string>();
        FileCopier.ParseStreams(ms.ToArray(), (int)ms.Length, names);
        Assert.Equal(new[] { "uno", "dos" }, names);
        Assert.Throws<SourceReadException>(() => FileCopier.ParseStreams(ms.ToArray(), 30, new List<string>()));
    }

    [Fact]
    public void Listar_streams_de_una_carpeta_funciona()
    {
        using var t = new TempTree();
        string d = t.S("carpeta");
        Directory.CreateDirectory(d);
        Assert.Empty(FileCopier.ListStreams(@"\\?\" + d));
        File.WriteAllText(d + ":dirads", "x");
        Assert.Equal(new[] { "dirads" }, FileCopier.ListStreams(@"\\?\" + d));
    }
}
