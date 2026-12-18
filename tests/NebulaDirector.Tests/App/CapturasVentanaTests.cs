// SPDX-License-Identifier: GPL-3.0-or-later
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using NebulaDirector.App;
using NebulaDirector.App.Estado;
using NebulaDirector.App.Ventana;
using NebulaDirector.App.Ventana.Asistentes;
using NebulaDirector.App.Ventana.Controles;
using NebulaDirector.App.Ventana.DialogosOp;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Native;
using NebulaDirector.Core.Raid;

namespace NebulaDirector.Tests.App;

/// <summary>
/// Crea la ventana principal SIN mostrarla y la dibuja a un bitmap (DrawToBitmap) con discos de ejemplo.
/// Con NEBULADIRECTOR_CAPTURAS=1 guarda los PNG en D:\Claude\2.NebulaDirector\tmp\DiskSavior\capturas para mirarlos; sin esa variable solo comprueba que dibuja.
/// </summary>
[Collection("Textos")]
public class CapturasVentanaTests
{
    private const string Carpeta = @"D:\Claude\2.NebulaDirector\tmp\DiskSavior\capturas";

    private static T EnHiloSta<T>(Func<T> f)
    {
        T? resultado = default; Exception? error = null;
        var t = new Thread(() => { try { resultado = f(); } catch (Exception e) { error = e; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start(); t.Join();
        if (error is not null) throw new InvalidOperationException("Falló en el hilo de la ventana", error);
        return resultado!;
    }

    internal static Bitmap Dibujar(int ancho, int alto, float escala, ElementoRef? elegido, bool idiomaIngles = false, Action<VentanaPrincipal>? despues = null)
    {
        return EnHiloSta(() =>
        {
            try
            {
                Textos.Establecer(idiomaIngles ? "en" : "es");
                NebulaDirector.App.Ventana.Tema.EscalaPrueba = escala;
                var servicios = new Servicios(null!, null!, null!, null!, null!);
                using var v = new VentanaPrincipal(servicios, Array.Empty<string>(), new DiscosDeEjemplo());
                v.AjustarAlAbrir = false;
                v.MinimumSize = Size.Empty;
                v.ClientSize = new Size((int)(ancho / escala), (int)(alto / escala));
                if (escala != 1f) v.Scale(new SizeF(escala, escala));
                // Crea la ventana y sus hijos sin mostrarla (no hay Show): CreateControl(true) ignora que todavía no es visible.
                typeof(System.Windows.Forms.Control).GetMethod("CreateControl", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, new[] { typeof(bool) })!.Invoke(v, new object[] { true });
                v.CargarSincrono();
                v.Estado.Seleccionar(elegido);
                v.PerformLayout();
                despues?.Invoke(v);
                v.PerformLayout();
                var bmp = new Bitmap(v.Width, v.Height);
                v.DrawToBitmap(bmp, new Rectangle(0, 0, v.Width, v.Height));
                return bmp;
            }
            finally { NebulaDirector.App.Ventana.Tema.EscalaPrueba = 1f; Textos.Establecer("es"); }
        });
    }

    private static void Guardar(Bitmap bmp, string nombre)
    {
        if (Environment.GetEnvironmentVariable("NEBULADIRECTOR_CAPTURAS") != "1") return;
        Directory.CreateDirectory(Carpeta);
        bmp.Save(Path.Combine(Carpeta, nombre), ImageFormat.Png);
    }

    private static int ColoresDistintos(Bitmap b)
    {
        var set = new HashSet<int>();
        for (int y = 0; y < b.Height; y += 7) for (int x = 0; x < b.Width; x += 7) set.Add(b.GetPixel(x, y).ToArgb());
        return set.Count;
    }

    [Fact]
    public void VentanaSeDibujaSinMostrarse()
    {
        using var b = Dibujar(1280, 800, 1f, null);
        Assert.True(ColoresDistintos(b) > 15, "la captura salió en blanco");
        Guardar(b, "01-1280x800-sin-seleccion.png");

        using var c = Dibujar(1280, 800, 1f, new ElementoRef(1, 3));
        Guardar(c, "02-1280x800-particion-elegida.png");

        using var d = Dibujar(1920, 1080, 1f, new ElementoRef(0, 2));
        Guardar(d, "03-1920x1080-particion-del-sistema.png");

        using var e = Dibujar(1920, 1080, 1.5f, new ElementoRef(4));
        Guardar(e, "04-1920x1080-escala-150-disco-sin-inicializar.png");

        using var f = Dibujar(1280, 800, 1f, new ElementoRef(1, null, new DiscosDeEjemplo().Read().Single(d => d.Disk.Number == 1).Unallocated[0].Offset), idiomaIngles: true);
        Guardar(f, "05-1280x800-ingles.png");
    }

    // ---------- diálogos y vistas nuevas ----------

    private static readonly Servicios SinServicios = new(null!, null!, null!, null!, null!);

    /// <summary>Crea el formulario sin mostrarlo, lo deja listo con <paramref name="despues"/> y lo dibuja a un bitmap.</summary>
    internal static Bitmap DibujarForm(Func<Form> crear, float escala = 1f, bool ingles = false, Action<Form>? despues = null, Size? area = null)
    {
        return EnHiloSta(() =>
        {
            try
            {
                Textos.Establecer(ingles ? "en" : "es");
                NebulaDirector.App.Ventana.Tema.EscalaPrueba = escala;
                using var f = crear();
                if (escala != 1f) f.Scale(new SizeF(escala, escala));
                typeof(System.Windows.Forms.Control).GetMethod("CreateControl", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, new[] { typeof(bool) })!.Invoke(f, new object[] { true });
                f.PerformLayout();
                despues?.Invoke(f);
                typeof(System.Windows.Forms.Control).GetMethod("CreateControl", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, new[] { typeof(bool) })!.Invoke(f, new object[] { true });   // lo que agregó "despues"
                f.PerformLayout();
                if (area is { } a) { AjusteVentana.Aplicar(f, new Rectangle(Point.Empty, a)); f.PerformLayout(); VerificarEntra(f, a); }
                var bmp = new Bitmap(f.Width, f.Height);
                f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                PintarCamposNativos(f, bmp);
                return bmp;
            }
            finally { NebulaDirector.App.Ventana.Tema.EscalaPrueba = 1f; Textos.Establecer("es"); }
        });
    }

    /// <summary>
    /// Con la ventana sin mostrar, Windows no dibuja el contenido de los campos nativos (cuadros de texto, listas desplegables,
    /// numéricos) en DrawToBitmap. Para poder revisar la captura se les pinta encima el borde y el texto que tendrían.
    /// </summary>
    internal static bool VisibleEnSuPadre(Control c)
    {
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var estados = typeof(Control).GetNestedType("States", System.Reflection.BindingFlags.NonPublic)!;
        var m = typeof(Control).GetMethod("GetState", flags, null, new[] { estados }, null)!;
        return (bool)m.Invoke(c, new[] { Enum.ToObject(estados, 0x2) })!;   // STATE_VISIBLE: la marca propia, sin mirar si la ventana está mostrada
    }

    private static void PintarCamposNativos(Form f, Bitmap bmp)
    {
        int borde = (f.Width - f.ClientSize.Width) / 2, arriba = f.Height - f.ClientSize.Height - borde;
        using var g = Graphics.FromImage(bmp);
        void Recorrer(Control c)
        {
            foreach (Control h in c.Controls)
            {
                if (VisibleEnSuPadre(h) && (h is TextBoxBase || h is ComboBox || h is UpDownBase))
                {
                    var p = h.Location; for (var q = h.Parent; q is not null && q != f; q = q.Parent) p = new Point(p.X + q.Left, p.Y + q.Top);
                    var r = new Rectangle(p.X + borde, p.Y + arriba, h.Width, h.Height);
                    using (var b = new SolidBrush(h.Enabled ? Color.White : SystemColors.Control)) g.FillRectangle(b, r);
                    g.DrawRectangle(h.Enabled ? Pens.Gray : Pens.LightGray, r.X, r.Y, r.Width - 1, r.Height - 1);
                    var texto = h is ComboBox cb ? cb.Text : h is UpDownBase ud ? ud.Text : h is TextBox { UseSystemPasswordChar: true } clave ? new string((char)0x25CF, clave.TextLength) : h.Text;
                    var area = new Rectangle(r.X + 3, r.Y, r.Width - 22, r.Height);
                    if (h is UpDownBase) { area = new Rectangle(r.X + 3, r.Y, r.Width - 22, r.Height); texto = ((NumericUpDown)h).Value.ToString("N0"); }
                    TextRenderer.DrawText(g, texto, h.Font, area, h.Enabled ? SystemColors.WindowText : SystemColors.GrayText, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    if (h is ComboBox) { var fl = new Rectangle(r.Right - 18, r.Y + r.Height / 2 - 2, 8, 4); g.FillPolygon(Brushes.Black, new[] { new Point(fl.X, fl.Y), new Point(fl.Right, fl.Y), new Point(fl.X + 4, fl.Bottom) }); }
                }
                else if (h.HasChildren && VisibleEnSuPadre(h)) Recorrer(h);
            }
        }
        Recorrer(f);
    }

    internal static Form Contenedor(Control vista, int ancho = 1180, int alto = 700)
    {
        var f = new Form { AutoScaleDimensions = new SizeF(96F, 96F), AutoScaleMode = AutoScaleMode.Dpi, ClientSize = new Size(ancho, alto), BackColor = NebulaDirector.App.Ventana.Tema.Fondo, FormBorderStyle = FormBorderStyle.None };
        vista.Dock = DockStyle.Fill;
        f.Controls.Add(vista);
        return f;
    }

    private static IReadOnlyList<DiskView> Fijos { get; } = new DiscosDeEjemplo().Read();   // mismos objetos en cada lectura: el planificador compara GUID
    /// <summary>Los discos de ejemplo (la letra va sola, como la informa Windows: sin dos puntos).</summary>
    private sealed class LayoutFijo : IDiskLayout
    {
        private static readonly IReadOnlyList<DiskView> Vistas = Fijos;
        public IReadOnlyList<DiskView> Read() => Vistas;
    }

    private static PlanVista Plan(DiskOpRequest pedido)
    {
        var planner = new DiskOpsPlanner(new LayoutFijo(), (k, a) => Textos.T(k, a), WindowsEditionKind.Professional, null);
        var p = planner.Plan(pedido);
        return new PlanVista(p.Summary, p.Steps, p.Warnings, p.Destructive);
    }

    private static DiskView D(int n) => Fijos.Single(d => d.Disk.Number == n);
    private static PartitionView P(int disco, int n) => D(disco).Partitions.Single(p => p.Info.Number == n);

    internal static void Captura(Bitmap b, string nombre)
    {
        using (b)
        {
            Assert.True(ColoresDistintos(b) > 8, $"{nombre}: la captura salió en blanco");
            Guardar(b, nombre);
        }
    }

    [Fact]
    public void LosDialogosDeOperacionesSeDibujanSinMostrarse()
    {
        var todos = Fijos;
        var libre = D(1).Unallocated.OrderByDescending(u => u.Length).First();
        Captura(DibujarForm(() => new OpCrear(SinServicios, D(1), libre, todos)), "10-op-crear.png");
        Captura(DibujarForm(() => new OpCrear(SinServicios, D(1), libre, todos), 1.5f), "11-op-crear-escala-150.png");
        Captura(DibujarForm(() => new OpCrear(SinServicios, D(1), libre, todos), ingles: true), "12-op-crear-ingles.png");
        Captura(DibujarForm(() => new OpFormatear(SinServicios, D(1), P(1, 4))), "13-op-formatear-refs.png");
        Captura(DibujarForm(() => new OpLetra(SinServicios, D(1), P(1, 4), todos)), "14-op-letra.png");
        Captura(DibujarForm(() => new OpEtiqueta(SinServicios, D(1), P(1, 4))), "15-op-etiqueta.png");
        Captura(DibujarForm(() => new OpTamano(SinServicios, D(1), P(1, 3)), despues: f =>
            ((OpTamano)f).Aplicar(RangoTamano.DeSoportado(260L << 30, 600L << 30))), "16-op-tamano.png");
        Captura(DibujarForm(() => new OpInicializar(SinServicios, D(4))), "17-op-inicializar.png");
        Captura(DibujarForm(() => new OpConvertir(SinServicios, D(3))), "18-op-convertir.png");
        Captura(DibujarForm(() => new OpVerificar(SinServicios, D(1), P(1, 4))), "19-op-verificar.png");
        Captura(DibujarForm(() => new OpEliminar(SinServicios, D(1), P(1, 4))), "20-op-eliminar.png");
        Captura(DibujarForm(() => new OpActiva(SinServicios, D(3), P(3, 1))), "21-op-activa.png");
        Captura(DibujarForm(() => new OpLimpiar(SinServicios, D(3))), "22-op-limpiar.png");
    }

    [Fact]
    public void ElPlanLaConfirmacionYElResultadoSeDibujan()
    {
        var eliminar = Pedidos.Eliminar(Pedidos.Ref(D(1), P(1, 4)));
        Captura(DibujarForm(() => new OpEliminar(SinServicios, D(1), P(1, 4)), despues: f => ((OpEliminar)f).MostrarPlanDePrueba(Plan(eliminar), new OperacionDisco(new IDiskOpsFalso(), Pedidos.Eliminar(Pedidos.Ref(D(1), P(1, 4)))))), "30-plan-eliminar-confirmar.png");
        Captura(DibujarForm(() => new OpEliminar(SinServicios, D(1), P(1, 4)), 1.5f, despues: f => ((OpEliminar)f).MostrarPlanDePrueba(Plan(eliminar))), "31-plan-eliminar-escala-150.png");
        Captura(DibujarForm(() => new OpEliminar(SinServicios, D(1), P(1, 4)), ingles: true, despues: f => ((OpEliminar)f).MostrarPlanDePrueba(Plan(eliminar))), "32-plan-eliminar-ingles.png");
        var letra = Pedidos.CambiarLetra(Pedidos.Ref(D(1), P(1, 4)), 'K');
        Captura(DibujarForm(() => new OpLetra(SinServicios, D(1), P(1, 4), Fijos), despues: f => ((OpLetra)f).MostrarPlanDePrueba(Plan(letra))), "33-plan-letra-sin-confirmar.png");
        Captura(DibujarForm(() => new OpLetra(SinServicios, D(1), P(1, 4), Fijos), despues: f => ((OpLetra)f).MostrarResultadoDePrueba(new ResultadoOp(true, Textos.T("ui.op.ok", Plan(letra).Resumen)))), "34-resultado-ok.png");
        Captura(DibujarForm(() => new OpLetra(SinServicios, D(1), P(1, 4), Fijos), despues: f => ((OpLetra)f).MostrarResultadoDePrueba(new ResultadoOp(false, Textos.T("ui.op.fallo", Plan(letra).Resumen) + Environment.NewLine + "formatear: el volumen está en uso"))), "35-resultado-error.png");
        Captura(DibujarForm(() => new OpVerificar(SinServicios, D(1), P(1, 4)), despues: f => ((OpVerificar)f).MostrarResultadoDePrueba(
            new ResultadoOp(true, Textos.T("superficie.chk.Clean", 0), "Windows ha analizado el sistema de archivos y no ha encontrado problemas.\r\nNo se necesitan más acciones.\r\n  976.757.759 KB de espacio total en disco.", @"C:\Informes\chequeo.html"))), "36-resultado-chequeo.png");
    }

    [Fact]
    public void LaFilaDelDestinoDeLaPaginacionSeMuestraConLaPaginacionComoLimite()
    {
        const long GiB = 1L << 30;
        var win = P(0, 2);
        var sys = Pedidos.Ref(D(0), win);
        var limites = new[] { new ShrinkLimiter(SystemTweak.PagingFile, 8 * GiB) };
        var info = new ShrinkInfo(sys, 'C', win.Info.Length, 78 * GiB, 98 * GiB, win.Info.Length, limites, true);
        var (conLimite, sinLimite) = EnHiloSta(() =>
        {
            Textos.Establecer("es");
            using var f = new AsistenteAchicarWindows(SinServicios, Fijos, sys);
            f.Aplicar(info, Array.Empty<AppliedTweak>());
            bool a = VisibleEnSuPadre(f.FilaDestinoPaginacion);
            f.Aplicar(info with { Limiters = Array.Empty<ShrinkLimiter>() }, Array.Empty<AppliedTweak>());
            return (a, VisibleEnSuPadre(f.FilaDestinoPaginacion));
        });
        Assert.True(conLimite);
        Assert.False(sinLimite);
    }

    [Fact]
    public void ElAsistenteAchicarWindowsSeDibuja()
    {
        const long GiB = 1L << 30;
        var win = P(0, 2);
        var sys = Pedidos.Ref(D(0), win);
        var limites = new[] { new ShrinkLimiter(SystemTweak.Hibernation, 12 * GiB), new ShrinkLimiter(SystemTweak.PagingFile, 8 * GiB), new ShrinkLimiter(SystemTweak.ShadowCopies, null, 4) };
        var info = new ShrinkInfo(sys, 'C', win.Info.Length, 78 * GiB, 98 * GiB, win.Info.Length, limites, true);
        var pendiente = new List<AppliedTweak> { new(SystemTweak.Hibernation, 'C', DateTime.UtcNow, false, new Dictionary<string, string>()) };
        var sinLimites = info with { Min = 82 * GiB, Limiters = Array.Empty<ShrinkLimiter>(), MinMuchAboveUsed = false };

        Captura(DibujarForm(() => new AsistenteAchicarWindows(SinServicios, Fijos, sys), despues: f => ((AsistenteAchicarWindows)f).Aplicar(info, Array.Empty<AppliedTweak>())), "70-achicar-windows-limitado.png");
        Captura(DibujarForm(() => new AsistenteAchicarWindows(SinServicios, Fijos, sys), despues: f => { var a = (AsistenteAchicarWindows)f; a.ExpandirParaCaptura(); a.Aplicar(info, Array.Empty<AppliedTweak>()); }), "76-achicar-windows-completo.png");
        Captura(DibujarForm(() => new AsistenteAchicarWindows(SinServicios, Fijos, sys), ingles: true, despues: f => { var a = (AsistenteAchicarWindows)f; a.ExpandirParaCaptura(); a.Aplicar(info, pendiente); }), "77-achicar-windows-completo-ingles.png");
        Captura(DibujarForm(() => new AsistenteAchicarWindows(SinServicios, Fijos, sys), despues: f => ((AsistenteAchicarWindows)f).Aplicar(info, pendiente)), "71-achicar-windows-con-pendientes.png");
        Captura(DibujarForm(() => new AsistenteAchicarWindows(SinServicios, Fijos, sys), despues: f => ((AsistenteAchicarWindows)f).Aplicar(sinLimites, Array.Empty<AppliedTweak>())), "72-achicar-windows-simple.png");
        Captura(DibujarForm(() => new AsistenteAchicarWindows(SinServicios, Fijos, sys), ingles: true, despues: f => ((AsistenteAchicarWindows)f).Aplicar(info, pendiente)), "73-achicar-windows-ingles.png");
        Captura(DibujarForm(() => new AsistenteAchicarWindows(SinServicios, Fijos, sys), 1.5f, despues: f => ((AsistenteAchicarWindows)f).Aplicar(info, Array.Empty<AppliedTweak>())), "74-achicar-windows-escala-150.png");

        var planner = new DiskOpsPlanner(new LayoutFijo(), (k, a) => Textos.T(k, a), WindowsEditionKind.Professional, _ => (98 * GiB, 120 * GiB));
        var svc = new ShrinkSystemService(new DiskOpsService(planner, null!), new LayoutFijo(), _ => (98 * GiB, 120 * GiB), null!, new ShrinkStateStore(Path.GetTempPath()), (k, a) => Textos.T(k, a), WindowsEditionKind.Professional, 'C');
        var pedido = new ShrinkSystemRequest(sys, 100 * GiB, new NewPartitionSpec(VolumeFileSystem.Ntfs, "DATOS", 'T'));
        var plan = svc.Plan(pedido);
        Captura(DibujarForm(() => new AsistenteAchicarWindows(SinServicios, Fijos, sys), despues: f =>
            ((AsistenteAchicarWindows)f).MostrarPlanDePrueba(new PlanVista(plan.Summary, plan.Steps, plan.Warnings, plan.Destructive), new OperacionAchicar(svc, pedido))), "75-achicar-windows-plan.png");
    }

    [Fact]
    public void ElDialogoProximamenteSeDibuja()
    {
        Captura(DibujarForm(() => Proximamente.Crear("ui.prox.zfsraid.titulo", "ui.prox.zfsraid.texto")), "40-proximamente-zfs-raid.png");
        Captura(DibujarForm(() => Proximamente.Crear("ui.prox.conversion.titulo", "ui.prox.conversion.texto"), ingles: true), "41-proximamente-conversion-ingles.png");
    }

    private static HealthDetail DetalleSata(HealthStatus estado, bool conFalla)
    {
        var atr = new List<SmartAttribute>
        {
            new(0x01, "Raw Read Error Rate", 100, 100, 50, 0, 0), new(0x05, "Reallocated Sectors Count", conFalla ? 4 : 100, 100, 10, conFalla ? 1840 : 0, 0),
            new(0x09, "Power-On Hours", 97, 97, 0, 14233, 0), new(0x0C, "Power Cycle Count", 99, 99, 0, 1204, 0),
            new(0xB1, "Wear Range Delta", 91, 91, 0, 9, 0), new(0xB5, "Program Fail Count", 100, 100, 10, 0, 0),
            new(0xB6, "Erase Fail Count", 100, 100, 10, 0, 0), new(0xBB, "Reported Uncorrectable Errors", 100, 100, 0, 0, 0),
            new(0xC2, "Temperature", 64, 53, 0, 36, 0), new(0xC3, "Hardware ECC Recovered", 200, 200, 0, 0, 0),
            new(0xC4, "Reallocation Event Count", conFalla ? 8 : 100, 100, 10, conFalla ? 920 : 0, 0), new(0xC6, "Offline Uncorrectable", 100, 100, 0, 0, 0),
            new(0xC7, "UDMA CRC Error Count", 100, 100, 0, 3, 0), new(0xE9, "Media Wearout Indicator", 99, 99, 0, 14, 0),
            new(0xF1, "Total LBAs Written", 99, 99, 0, 22145187, 0), new(0xF2, "Total LBAs Read", 99, 99, 0, 31998120, 0),
        };
        var hallazgos = conFalla ? new[] { new HealthFinding(HealthFindingCodes.ReallocatedSectors, 1840L), new HealthFinding(HealthFindingCodes.PendingSectors, 12L) } : new[] { new HealthFinding(HealthFindingCodes.None), new HealthFinding(HealthFindingCodes.Temperature, 36) };
        return new HealthDetail(new DiskHealth(0, "Samsung SSD 840 EVO 500GB", "S1DHNSAF123456X", estado, hallazgos), "SATA 6 Gb/s (ATA)", atr, null,
            conFalla ? 58 : 36, 14233, 1204, 31L << 40, 22L << 40, "EXT0DB6Q");
    }

    [Fact]
    public void LaVistaDeSaludSeDibuja()
    {
        var disco = new Servicios(null!, null!, null!, null!, null!);
        Captura(DibujarForm(() => Contenedor(new VistaSalud(disco)), despues: f => ((VistaSalud)f.Controls[0]).Poner(ModeloSalud.Crear(DetalleSata(HealthStatus.Ok, false)))), "50-salud-sata-bueno.png");
        Captura(DibujarForm(() => Contenedor(new VistaSalud(disco)), despues: f => ((VistaSalud)f.Controls[0]).Poner(ModeloSalud.Crear(DetalleSata(HealthStatus.Bad, true)))), "51-salud-sata-malo.png");
        Captura(DibujarForm(() => Contenedor(new VistaSalud(disco)), ingles: true, despues: f => ((VistaSalud)f.Controls[0]).Poner(ModeloSalud.Crear(DetalleSata(HealthStatus.Warning, false)))), "52-salud-precaucion-ingles.png");
        var nvme = new NvmeHealthLog(0, 312, 100, 10, 4, 52_000_000, 38_000_000, 900_000_000, 700_000_000, 3_200, 410, 5_120, 17, 0, 3, 0, 0, new[] { 312, 318 });
        var det = new HealthDetail(new DiskHealth(1, "WD Black SN770 1TB", "23101A800123", HealthStatus.Ok, Array.Empty<HealthFinding>()), "NVMe", Array.Empty<SmartAttribute>(), nvme, 39, 5120, 410, null, null, "731130WD");
        Captura(DibujarForm(() => Contenedor(new VistaSalud(disco)), despues: f => ((VistaSalud)f.Controls[0]).Poner(ModeloSalud.Crear(det))), "53-salud-nvme.png");
        Captura(DibujarForm(() => Contenedor(new VistaSalud(disco), 1180, 760), 1.5f, despues: f => ((VistaSalud)f.Controls[0]).Poner(ModeloSalud.Crear(DetalleSata(HealthStatus.Ok, false)))), "54-salud-escala-150.png");
        Captura(Dibujar(1400, 860, 1f, new ElementoRef(0), despues: v => { v.MostrarVista(VentanaPrincipal.VistaActiva.Salud); v.Salud.Poner(ModeloSalud.Crear(DetalleSata(HealthStatus.Ok, false))); }), "55-salud-en-la-ventana.png");
    }

    private static ResultadoSuperficie ResultadoSup(bool conProblemas, bool completo)
    {
        const int n = 120_000;
        var rnd = new Random(7);
        var b = new SurfaceBlockState[n];
        for (int i = 0; i < n; i++) b[i] = completo || i < n * 42 / 100 ? SurfaceBlockState.Ok : SurfaceBlockState.Pending;
        if (conProblemas)
        {
            foreach (var i in new[] { 8_000, 8_001, 52_300, 90_411 }) b[i] = SurfaceBlockState.Error;
            for (int k = 0; k < 40; k++) b[rnd.Next(1_000, n * 40 / 100)] = SurfaceBlockState.Slow;
        }
        var cuenta = b.Count(x => x == SurfaceBlockState.Error);
        return new ResultadoSuperficie(new SurfaceResult(new SurfaceMap(1 << 20, b), cuenta, b.Count(x => x == SurfaceBlockState.Slow), completo), @"C:\Users\yo\Documents\NebulaDirector\Informes\superficie.html", null);
    }

    [Fact]
    public void LaVistaDeSuperficieSeDibuja()
    {
        var s = new Servicios(null!, null!, null!, null!, null!);
        void Preparar(Form f, ResultadoSuperficie r, bool enCurso)
        {
            var v = (VistaSuperficie)f.Controls[0];
            v.Mostrar(Fijos, 1);
            v.MostrarResultado(r, enCurso);
        }
        Captura(DibujarForm(() => Contenedor(new VistaSuperficie(s)), despues: f => Preparar(f, ResultadoSup(true, false), true)), "60-superficie-en-curso.png");
        Captura(DibujarForm(() => Contenedor(new VistaSuperficie(s)), despues: f => Preparar(f, ResultadoSup(true, true), false)), "61-superficie-con-problemas.png");
        Captura(DibujarForm(() => Contenedor(new VistaSuperficie(s)), despues: f => Preparar(f, ResultadoSup(false, true), false)), "62-superficie-sana.png");
        Captura(DibujarForm(() => Contenedor(new VistaSuperficie(s)), ingles: true, despues: f => Preparar(f, ResultadoSup(true, true), false)), "63-superficie-ingles.png");
        Captura(DibujarForm(() => Contenedor(new VistaSuperficie(s), 1180, 760), 1.5f, despues: f => Preparar(f, ResultadoSup(true, true), false)), "64-superficie-escala-150.png");
        Captura(DibujarForm(() => Contenedor(new VistaSuperficie(s)), despues: f => ((VistaSuperficie)f.Controls[0]).Mostrar(Fijos, 1)), "65-superficie-inicial.png");
    }

    /// <summary>Pantallas chicas: el área de cliente de una ventana maximizada en 1024x768 y en 1366x768 (menos barra de tareas y título).</summary>
    [Fact]
    public void LaVentanaEntraEnPantallasDe1024x768Y1366x768()
    {
        var sinSensor = new HealthDetail(new DiskHealth(0, "VMware Virtual SATA Hard Drive", "10000000000000000001", HealthStatus.Ok,
            new[] { new HealthFinding(HealthFindingCodes.None), new HealthFinding(HealthFindingCodes.Wear, 0) }), "SATA", Array.Empty<SmartAttribute>(), null, null, null, null, null, null, "00000001");
        foreach (var (ancho, alto, tam) in new[] { (1008, 689, "1024x768"), (1350, 689, "1366x768") })
        {
            Captura(Dibujar(ancho, alto, 1f, new ElementoRef(4, null, new DiscosDeEjemplo().Read().Single(d => d.Disk.Number == 4).Unallocated[0].Offset), idiomaIngles: true), $"80-{tam}-principal-disco-sin-inicializar.png");
            Captura(Dibujar(ancho, alto, 1f, new ElementoRef(1, 3)), $"81-{tam}-principal-particion.png");
            Captura(Dibujar(ancho, alto, 1f, new ElementoRef(0), idiomaIngles: true, despues: v => { v.MostrarVista(VentanaPrincipal.VistaActiva.Salud); v.Salud.Poner(ModeloSalud.Crear(sinSensor)); }), $"82-{tam}-salud-sin-sensor-ingles.png");
            Captura(Dibujar(ancho, alto, 1f, new ElementoRef(0), despues: v => { v.MostrarVista(VentanaPrincipal.VistaActiva.Salud); v.Salud.Poner(ModeloSalud.Crear(DetalleSata(HealthStatus.Bad, true))); }), $"83-{tam}-salud-atributos.png");
            Captura(Dibujar(ancho, alto, 1f, new ElementoRef(1), idiomaIngles: true, despues: v =>
            {
                v.MostrarVista(VentanaPrincipal.VistaActiva.Superficie);
                v.Superficie.Mostrar(Fijos, 1);
                v.Superficie.MostrarResultado(ResultadoSup(true, false), true);
            }), $"84-{tam}-superficie-en-curso-ingles.png");
            Captura(Dibujar(ancho, alto, 1f, new ElementoRef(1), despues: v =>
            {
                v.MostrarVista(VentanaPrincipal.VistaActiva.Superficie);
                v.Superficie.Mostrar(Fijos, 1);
                v.Superficie.MostrarResultado(ResultadoSup(true, true), false);
            }), $"85-{tam}-superficie-fin.png");
        }
    }

    // ---------- ZFS / RAID / Conversión ----------

    private static ModeloZfsRaid ModeloCompleto(ZfsInstallState zfs = ZfsInstallState.Installed, WindowsEditionKind ed = WindowsEditionKind.Professional)
    {
        var fz = new FakeZfs(); var fe = new FakeEspacios((k, a) => Textos.T(k, a));
        fz.Pools.Add(new ZpoolInfo("tanque", "ONLINE", 899L << 30, 214L << 30, ZpoolLayout.Mirror, new[] { @"\\?\PhysicalDrive7\Harddisk7Partition1", @"\\?\PhysicalDrive8\Harddisk8Partition1" }));
        fz.Pools.Add(new ZpoolInfo("respaldo", "DEGRADED", 2700L << 30, 1900L << 30, ZpoolLayout.RaidZ1, new[] { "Harddisk4Partition1", "Harddisk5Partition1", "Harddisk6Partition1" }));
        fe.Pools.Add(new StoragePoolInfo("Fotos", 3726L << 30, 1250L << 30, new[] { 4, 5 },
            new[] { new VirtualDiskInfo("Fotos", ResiliencyKind.Mirror, 2, 1024L << 30, 2560L << 30, false, "Healthy", "OK", 11) },
            new[] { new PoolMemberInfo(4, "Seagate Barracuda 2TB", "ZA1B2C3D", "U4", 1863L << 30), new PoolMemberInfo(5, "WD Red Plus 2TB", "WX21D9876543", "U5", 1863L << 30) }));
        fe.Pools.Add(new StoragePoolInfo("Videos", 931L << 30, 600L << 30, new[] { 6 },
            new[] { new VirtualDiskInfo("Videos", ResiliencyKind.Simple, 1, 900L << 30, 900L << 30, true, "Warning", "Degraded", 12) }));
        return ModeloZfsRaid.Leer(DatosRaidUi.Servicios(zfs, ed, fz: fz, fe: fe), DatosRaidUi.Discos());
    }

    [Fact]
    public void LaVistaZfsRaidSeDibuja()
    {
        var s = DatosRaidUi.Servicios();
        Captura(DibujarForm(() => Contenedor(new VistaZfsRaid(s), 1000, 740), despues: f => ((VistaZfsRaid)f.Controls[0]).Poner(ModeloCompleto())), "70-zfsraid-completa.png");
        Captura(DibujarForm(() => Contenedor(new VistaZfsRaid(s), 1000, 740), ingles: true, despues: f => ((VistaZfsRaid)f.Controls[0]).Poner(ModeloCompleto())), "71-zfsraid-ingles.png");
        Captura(DibujarForm(() => Contenedor(new VistaZfsRaid(s), 1000, 740), despues: f => ((VistaZfsRaid)f.Controls[0]).Poner(
            ModeloZfsRaid.Leer(DatosRaidUi.Servicios(ZfsInstallState.NotInstalled, WindowsEditionKind.Core), DatosRaidUi.Discos()))), "72-zfsraid-sin-openzfs-en-home.png");
        Captura(DibujarForm(() => Contenedor(new VistaZfsRaid(s), 1180, 760), 1.5f, despues: f => ((VistaZfsRaid)f.Controls[0]).Poner(ModeloCompleto())), "73-zfsraid-escala-150.png");
        Captura(Dibujar(1400, 860, 1f, new ElementoRef(0), despues: v =>
            { v.MostrarVista(VentanaPrincipal.VistaActiva.ZfsRaid); v.ZfsRaid.Poner(ModeloCompleto()); }), "74-zfsraid-en-la-ventana.png");
    }

    private static PlanVista PlanDe(IOperacionUi op) => op.PlanearAsync().GetAwaiter().GetResult();

    private static Form Raid(Servicios s, TipoRaid tipo, params string[] marcar)
    {
        var a = new AsistenteRaid(s, DatosRaidUi.Discos(), tipo);
        a.Preparar(tipo, marcar);
        return a;
    }

    [Fact]
    public void ElAsistenteDeRaidSeDibujaEnCadaPaso()
    {
        var s = DatosRaidUi.Servicios();
        Captura(DibujarForm(() => new AsistenteRaid(s, DatosRaidUi.Discos(), TipoRaid.ZfsMirror)), "80-raid-zfs-sin-elegir.png");
        Captura(DibujarForm(() => Raid(s, TipoRaid.ZfsMirror, "d7p1", "d8p1")), "81-raid-zfs-elegido.png");
        Captura(DibujarForm(() => Raid(s, TipoRaid.ZfsMirror, "d7p1", "d8p1"), 1.5f), "82-raid-zfs-escala-150.png");
        Captura(DibujarForm(() => Raid(s, TipoRaid.ZfsMirror, "d7p1", "d8p1"), ingles: true), "83-raid-zfs-ingles.png");
        Captura(DibujarForm(() => Raid(s, TipoRaid.EspacioEspejo, "d4", "d5")), "84-raid-espacio-elegido.png");
        Captura(DibujarForm(() => Raid(s, TipoRaid.DinamicoStripe, "d4", "d5")), "85-raid-dinamico-elegido.png");
        Captura(DibujarForm(() => new AsistenteRaid(DatosRaidUi.Servicios(edicion: WindowsEditionKind.Core), DatosRaidUi.Discos(), TipoRaid.EspacioParidad)), "86-raid-en-home-sin-dinamicos.png");
    }

    [Fact]
    public void ElPlanLaConfirmacionConSeriesYElProgresoDelRaidSeDibujan()
    {
        var s = DatosRaidUi.Servicios();
        var discos = DatosRaidUi.Discos();
        var zfs = ReglasRaid.Candidatos(FamiliaRaid.Zfs, discos).Where(c => c.Disco.Number is 7 or 8).ToList();
        var opZfs = new OperacionZfsCrear(new FakeZfs(), "tanque", TipoRaid.ZfsMirror, 'T', zfs);
        var planZfs = PlanDe(opZfs);
        Captura(DibujarForm(() => Raid(s, TipoRaid.ZfsMirror, "d7p1", "d8p1"), despues: f => ((AsistenteRaid)f).MostrarPlanDePrueba(planZfs, opZfs)), "87-raid-plan-zfs-con-series.png");
        Captura(DibujarForm(() => Raid(s, TipoRaid.ZfsMirror, "d7p1", "d8p1"), 1.5f, despues: f => ((AsistenteRaid)f).MostrarPlanDePrueba(planZfs, opZfs)), "88-raid-plan-zfs-escala-150.png");

        var esp = ReglasRaid.Candidatos(FamiliaRaid.Espacio, discos).Where(c => c.Disco.Number is 4 or 5).ToList();
        var opEsp = new OperacionEspacioCrear(s.Espacios!, new SpaceSpec("Fotos", ResiliencyKind.Mirror, null, false, 0, VolumeFileSystem.Ntfs, 'P'), esp);
        var planEsp = PlanDe(opEsp);
        Captura(DibujarForm(() => Raid(s, TipoRaid.EspacioEspejo, "d4", "d5"), despues: f => ((AsistenteRaid)f).MostrarPlanDePrueba(planEsp, opEsp)), "89-raid-plan-espacio-footprint.png");
        Captura(DibujarForm(() => Raid(s, TipoRaid.EspacioEspejo, "d4", "d5"), ingles: true, despues: f => ((AsistenteRaid)f).MostrarPlanDePrueba(planEsp, opEsp)), "90-raid-plan-espacio-ingles.png");

        Captura(DibujarForm(() => Raid(s, TipoRaid.ZfsMirror, "d7p1", "d8p1"), despues: f => ((AsistenteRaid)f).MostrarProgresoDePrueba(
            new ProgressInfo("Creando el pool", "tanque", 0, 0, 0, 0, 0))), "91-raid-progreso.png");
        Captura(DibujarForm(() => Raid(s, TipoRaid.ZfsMirror, "d7p1", "d8p1"), despues: f => ((AsistenteRaid)f).MostrarResultadoDePrueba(
            new ResultadoOp(true, Textos.T("ui.raid.ok.zfs", "tanque")))), "92-raid-resultado-ok.png");
        Captura(DibujarForm(() => Raid(s, TipoRaid.ZfsMirror, "d7p1", "d8p1"), despues: f => ((AsistenteRaid)f).MostrarResultadoDePrueba(
            new ResultadoOp(false, Textos.T("error.generico", "zpool create devolvió el código 1: el dispositivo está en uso.")))), "93-raid-resultado-error.png");
    }

    [Fact]
    public void LosDialogosDeZfsSeDibujan()
    {
        var s = DatosRaidUi.Servicios(ZfsInstallState.NotInstalled);
        var inst = InstalacionZfs.Instalador(s, s.ZfsInstalador!);
        var plan = PlanDe(new OperacionZfsInstalar(s.ZfsInstalador!));
        Captura(DibujarForm(() => InstalacionZfs.Instalador(s, s.ZfsInstalador!)), "94-zfs-instalar-campos.png");
        Captura(DibujarForm(() => InstalacionZfs.Instalador(s, s.ZfsInstalador!), despues: f => ((DialogoOp)f).MostrarPlanDePrueba(plan)), "95-zfs-instalar-plan-beta-cddl.png");
        Captura(DibujarForm(() => InstalacionZfs.Instalador(s, s.ZfsInstalador!), despues: f => ((DialogoOp)f).MostrarProgresoDePrueba(
            new ProgressInfo("Descargando OpenZFS", "OpenZFSOnWindows-2.4.4p1.exe", 38L << 20, 71L << 20, 0, 0, 6L << 20))), "96-zfs-instalar-progreso.png");
        inst.Dispose();

        var disco = DatosRaidUi.Discos().First(d => d.Disk.Number == 7).Disk;
        var destruir = new OperacionZfsPool(new FakeZfs(), AccionPoolZfs.Destruir, "tanque", new[] { "Harddisk7Partition1" }, new[] { disco });
        Captura(DibujarForm(() => new OpOperacion(s, "ui.zfs.titulo.destruir", Textos.T("ui.zfs.desc.destruir"), Textos.T("ui.zfs.sub", "tanque"), destruir, 520),
            despues: f => ((DialogoOp)f).MostrarPlanDePrueba(PlanDe(destruir), destruir)), "97-zfs-destruir-con-serie.png");
        Captura(DibujarForm(() => new OpZfsImportar(s)), "98-zfs-importar.png");
    }

    [Fact]
    public void ElAsistenteDeConversionSeDibujaEnCadaPaso()
    {
        var discos = DatosRaidUi.Discos();
        var s = DatosRaidUi.Servicios(conversion: new FakeConversion());
        var origen = new PartitionRef(discos.First(d => d.Disk.Number == 10).Disk, 1, discos.First(d => d.Disk.Number == 10).Partitions[0].Info.Offset, discos.First(d => d.Disk.Number == 10).Partitions[0].Info.GptId);
        Captura(DibujarForm(() => new AsistenteConversion(s, discos)), "100-conv-sin-elegir.png");
        Captura(DibujarForm(() => new AsistenteConversion(s, discos, origen)), "101-conv-elegida.png");
        Captura(DibujarForm(() => new AsistenteConversion(s, discos, origen), 1.5f), "102-conv-escala-150.png");
        Captura(DibujarForm(() => new AsistenteConversion(s, discos, origen), ingles: true), "103-conv-ingles.png");
        Captura(DibujarForm(() => new AsistenteConversion(DatosRaidUi.Servicios(), discos, origen)), "104-conv-no-disponible.png");

        foreach (var (destino, nombre) in new[] { (ConversionTarget.Zfs, "105-conv-plan-zfs.png"), (ConversionTarget.DevDrive, "106-conv-plan-devdrive.png") })
        {
            var op = new OperacionConversion(new FakeConversion(), null, origen, destino, DatosRaidUi.NoPregunta);
            var plan = PlanDe(op);
            Captura(DibujarForm(() => new AsistenteConversion(s, discos, origen), despues: f => ((AsistenteConversion)f).MostrarPlanDePrueba(plan, op)), nombre);
        }
        var opZfs = new OperacionConversion(new FakeConversion(), null, origen, ConversionTarget.Zfs, DatosRaidUi.NoPregunta);
        var planZfs = PlanDe(opZfs);
        Captura(DibujarForm(() => new AsistenteConversion(s, discos, origen), 1.5f, despues: f => ((AsistenteConversion)f).MostrarPlanDePrueba(planZfs, opZfs)), "107-conv-plan-escala-150.png");
        var planConf = FakeConversion.Armar(origen, ConversionTarget.Zfs);
        Captura(DibujarForm(() => new NebulaDirector.App.Ventana.DialogosOp.ConfirmarConversion(planConf)), "111-conv-confirmar-borrado-tras-verificar.png");
        Captura(DibujarForm(() => new NebulaDirector.App.Ventana.DialogosOp.ConfirmarConversion(planConf), 1.5f), "112-conv-confirmar-escala-150.png");
        Captura(DibujarForm(() => new NebulaDirector.App.Ventana.DialogosOp.ConfirmarConversion(planConf), ingles: true), "113-conv-confirmar-ingles.png");
        Captura(DibujarForm(() => new AsistenteConversion(s, discos, origen), despues: f => ((AsistenteConversion)f).MostrarProgresoDePrueba(
            new ProgressInfo("Paso 6 de 17: copiar y verificar", @"D:\Proyectos\clientes\2026\informe.xlsx", 61L << 30, 150L << 30, 41_200, 98_000, 180L << 20),
            new OperacionConversion(new FakeConversion(), null, origen, ConversionTarget.Zfs, DatosRaidUi.NoPregunta))), "108-conv-progreso.png");
        Captura(DibujarForm(() => new AsistenteConversion(s, discos, origen), despues: f => ((AsistenteConversion)f).MostrarResultadoDePrueba(
            new ResultadoOp(true, Textos.T("ui.conv.ok", 10, 1), null, @"C:\Users\yo\Documents\NebulaDirector\Informes\conversion.html"))), "109-conv-resultado-informe.png");
        Captura(DibujarForm(() => new AsistenteConversion(s, discos, origen), despues: f => ((AsistenteConversion)f).MostrarResultadoDePrueba(
            new ResultadoOp(false, Textos.T("ui.conv.fallo", 10, 1) + Environment.NewLine + Textos.T("fin.abortado", "la verificación encontró 3 archivos distintos") + Environment.NewLine + Textos.T("ui.conv.fallo.diario", @"C:\Users\yo\AppData\Local\NebulaDirector\conversion-S5Y2NX0T123456.tsv")))), "110-conv-resultado-fallo.png");
    }
    /// <summary>La ventana entra en el área y los botones fijos (los que no están dentro de un panel con scroll) se ven enteros.</summary>
    private static void VerificarEntra(Form f, Size area)
    {
        Assert.True(f.Width <= area.Width && f.Height <= area.Height, $"{f.Text}: {f.Size} no entra en {area}");
        void Recorrer(Control c)
        {
            foreach (Control h in c.Controls)
            {
                if (!VisibleEnSuPadre(h)) continue;
                if (h is ScrollableControl { AutoScroll: true }) continue;   // lo de adentro se desplaza
                if (h is BotonTema)
                {
                    var p = h.Location; for (var q = h.Parent; q is not null && q != f; q = q.Parent) p = new Point(p.X + q.Left, p.Y + q.Top);
                    Assert.True(p.X >= 0 && p.Y >= 0 && p.X + h.Width <= f.ClientSize.Width && p.Y + h.Height <= f.ClientSize.Height,
                        $"{f.Text}: el botón '{h.Text}' queda cortado ({new Rectangle(p, h.Size)} en {f.ClientSize})");
                }
                if (h.HasChildren) Recorrer(h);
            }
        }
        Recorrer(f);
    }

    private static Bitmap DibujarDialogo(Action invocar, Size area)
    {
        return EnHiloSta(() =>
        {
            Bitmap? bmp = null;
            try
            {
                Textos.Establecer("es");
                Dialogos.AntesDeMostrarPrueba = f =>
                {
                    typeof(System.Windows.Forms.Control).GetMethod("CreateControl", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, new[] { typeof(bool) })!.Invoke(f, new object[] { true });
                    f.PerformLayout();
                    AjusteVentana.Aplicar(f, new Rectangle(Point.Empty, area)); f.PerformLayout();
                    VerificarEntra(f, area);
                    bmp = new Bitmap(f.Width, f.Height);
                    f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                    PintarCamposNativos(f, bmp);
                };
                invocar();
                return bmp!;
            }
            finally { Dialogos.AntesDeMostrarPrueba = null; }
        });
    }

    [Fact]
    public void AjusteVentanaRecortaCentraYConservaLoQueEntra()
    {
        var area = new Rectangle(0, 0, 1024, 728);
        var (limites, minimo) = AjusteVentana.Ajustar(new Size(816, 842), new Size(736, 662), area);
        Assert.Equal(new Rectangle(104, 0, 816, 728), limites);   // alto recortado, ancho intacto, centrado
        Assert.Equal(new Size(736, 662), minimo);
        var (l2, m2) = AjusteVentana.Ajustar(new Size(2000, 2000), new Size(1500, 900), new Rectangle(1920, 0, 1366, 728));   // segundo monitor
        Assert.Equal(new Rectangle(1920, 0, 1366, 728), l2);
        Assert.Equal(new Size(1366, 728), m2);
        var (l3, _) = AjusteVentana.Ajustar(new Size(600, 400), Size.Empty, area);   // chica: no se agranda
        Assert.Equal(new Rectangle(212, 164, 600, 400), l3);
    }

    /// <summary>Todos los diálogos y asistentes en pantallas de 1024x768 y 1366x768 (área de trabajo sin barra de tareas): entran y los botones se ven.</summary>
    [Fact]
    public void LosDialogosYAsistentesEntranEnPantallasChicas()
    {
        const long GiB = 1L << 30;
        var todos = Fijos;
        var libre = D(1).Unallocated.OrderByDescending(u => u.Length).First();
        var win = P(0, 2);
        var sys = Pedidos.Ref(D(0), win);
        var limites = new[] { new ShrinkLimiter(SystemTweak.Hibernation, 12 * GiB), new ShrinkLimiter(SystemTweak.PagingFile, 8 * GiB), new ShrinkLimiter(SystemTweak.ShadowCopies, null, 4) };
        var info = new ShrinkInfo(sys, 'C', win.Info.Length, 78 * GiB, 98 * GiB, win.Info.Length, limites, true);
        var pendiente = new List<AppliedTweak> { new(SystemTweak.Hibernation, 'C', DateTime.UtcNow, false, new Dictionary<string, string>()) };
        var planner = new DiskOpsPlanner(new LayoutFijo(), (k, a) => Textos.T(k, a), WindowsEditionKind.Professional, _ => (98 * GiB, 120 * GiB));
        var svc = new ShrinkSystemService(new DiskOpsService(planner, null!), new LayoutFijo(), _ => (98 * GiB, 120 * GiB), null!, new ShrinkStateStore(Path.GetTempPath()), (k, a) => Textos.T(k, a), WindowsEditionKind.Professional, 'C');
        var pedidoAchicar = new ShrinkSystemRequest(sys, 100 * GiB, new NewPartitionSpec(VolumeFileSystem.Ntfs, "DATOS", 'T'));
        var planAchicar = svc.Plan(pedidoAchicar);

        var eliminar = Pedidos.Eliminar(Pedidos.Ref(D(1), P(1, 4)));
        var raid = DatosRaidUi.Servicios();
        var raidDiscos = DatosRaidUi.Discos();
        var zfsC = ReglasRaid.Candidatos(FamiliaRaid.Zfs, raidDiscos).Where(c => c.Disco.Number is 7 or 8).ToList();
        var opZfs = new OperacionZfsCrear(new FakeZfs(), "tanque", TipoRaid.ZfsMirror, 'T', zfsC);
        var planZfs = PlanDe(opZfs);
        var zs = DatosRaidUi.Servicios(ZfsInstallState.NotInstalled);
        var disco7 = raidDiscos.First(d => d.Disk.Number == 7).Disk;
        var destruir = new OperacionZfsPool(new FakeZfs(), AccionPoolZfs.Destruir, "tanque", new[] { "Harddisk7Partition1" }, new[] { disco7 });
        var convS = DatosRaidUi.Servicios(conversion: new FakeConversion());
        var d10 = raidDiscos.First(d => d.Disk.Number == 10);
        var origen = new PartitionRef(d10.Disk, 1, d10.Partitions[0].Info.Offset, d10.Partitions[0].Info.GptId);
        var opConv = new OperacionConversion(new FakeConversion(), null, origen, ConversionTarget.Zfs, DatosRaidUi.NoPregunta);
        var planConv = PlanDe(opConv);
        var planConf = FakeConversion.Armar(origen, ConversionTarget.Zfs);

        var casos = new List<(string Nombre, Func<Form> Crear, Action<Form>? Despues)>
        {
            ("crear", () => new OpCrear(SinServicios, D(1), libre, todos), null),
            ("formatear", () => new OpFormatear(SinServicios, D(1), P(1, 4)), null),
            ("letra", () => new OpLetra(SinServicios, D(1), P(1, 4), todos), null),
            ("etiqueta", () => new OpEtiqueta(SinServicios, D(1), P(1, 4)), null),
            ("tamano", () => new OpTamano(SinServicios, D(1), P(1, 3)), f => ((OpTamano)f).Aplicar(RangoTamano.DeSoportado(260L << 30, 600L << 30))),
            ("inicializar", () => new OpInicializar(SinServicios, D(4)), null),
            ("convertir", () => new OpConvertir(SinServicios, D(3)), null),
            ("verificar", () => new OpVerificar(SinServicios, D(1), P(1, 4)), null),
            ("eliminar", () => new OpEliminar(SinServicios, D(1), P(1, 4)), null),
            ("eliminar-plan", () => new OpEliminar(SinServicios, D(1), P(1, 4)), f => ((OpEliminar)f).MostrarPlanDePrueba(Plan(eliminar), new OperacionDisco(new IDiskOpsFalso(), eliminar))),
            ("activa", () => new OpActiva(SinServicios, D(3), P(3, 1)), null),
            ("limpiar", () => new OpLimpiar(SinServicios, D(3)), null),
            ("zfs-importar", () => new OpZfsImportar(zs), null),
            ("zfs-instalar", () => InstalacionZfs.Instalador(zs, zs.ZfsInstalador!), null),
            ("zfs-destruir-plan", () => new OpOperacion(zs, "ui.zfs.titulo.destruir", Textos.T("ui.zfs.desc.destruir"), Textos.T("ui.zfs.sub", "tanque"), destruir, 520), f => ((DialogoOp)f).MostrarPlanDePrueba(PlanDe(destruir), destruir)),
            ("achicar", () => new AsistenteAchicarWindows(SinServicios, Fijos, sys), f => ((AsistenteAchicarWindows)f).Aplicar(info, Array.Empty<AppliedTweak>())),
            ("achicar-completo", () => new AsistenteAchicarWindows(SinServicios, Fijos, sys), f => { var a = (AsistenteAchicarWindows)f; a.ExpandirParaCaptura(); a.Aplicar(info, pendiente); }),
            ("achicar-plan", () => new AsistenteAchicarWindows(SinServicios, Fijos, sys), f => ((AsistenteAchicarWindows)f).MostrarPlanDePrueba(new PlanVista(planAchicar.Summary, planAchicar.Steps, planAchicar.Warnings, planAchicar.Destructive), new OperacionAchicar(svc, pedidoAchicar))),
            ("proximamente", () => Proximamente.Crear("ui.prox.zfsraid.titulo", "ui.prox.zfsraid.texto"), null),
            ("confirmar-conversion", () => new NebulaDirector.App.Ventana.DialogosOp.ConfirmarConversion(planConf), null),
            ("asistente-copia", () => new AsistenteCopia(SinServicios), null),
            ("asistente-clon", () => new AsistenteClon(SinServicios), null),
            ("asistente-conversion", () => new AsistenteConversion(convS, raidDiscos, origen), null),
            ("asistente-conversion-plan", () => new AsistenteConversion(convS, raidDiscos, origen), f => ((AsistenteConversion)f).MostrarPlanDePrueba(planConv, opConv)),
            ("asistente-raid", () => Raid(raid, TipoRaid.ZfsMirror, "d7p1", "d8p1"), null),
            ("asistente-raid-plan", () => Raid(raid, TipoRaid.ZfsMirror, "d7p1", "d8p1"), f => ((AsistenteRaid)f).MostrarPlanDePrueba(planZfs, opZfs)),
        };
        foreach (var (ancho, alto, tam) in new[] { (1024, 728, "1024x768"), (1366, 728, "1366x768") })
        {
            var n = 200;
            foreach (var (nombre, crear, despues) in casos)
                Captura(DibujarForm(crear, despues: despues, area: new Size(ancho, alto)), $"{++n}-{tam}-{nombre}.png");

            var salud = new[] { new DiskHealth(0, "Samsung SSD 840 EVO 500GB", "S1DHNSAF123456X", HealthStatus.Bad, new[] { new HealthFinding(HealthFindingCodes.ReallocatedSectors, 1840L), new HealthFinding(HealthFindingCodes.PendingSectors, 12L) }) };
            Captura(DibujarDialogo(() => Dialogos.PreguntarSeguirPorSalud(null!, salud), new Size(ancho, alto)), $"{++n}-{tam}-dialogo-salud.png");
            var conflicto = new ConflictInfo(@"Proyectos\Documentos\informe-final.docx", 123456, DateTime.UtcNow.AddDays(-3), 120000, DateTime.UtcNow.AddDays(-9));
            Captura(DibujarDialogo(() => Dialogos.PreguntarConflicto(null!, conflicto), new Size(ancho, alto)), $"{++n}-{tam}-dialogo-conflicto.png");
            var clon = new ClonePlan(new CloneOptions(0, 1, null), D(0).Disk, D(1).Disk, true, PartitionStyleKind.Gpt,
                D(0).Partitions.Select(x => new PlannedPartition(x.Info, x.Info.Offset, x.Info.Length, "Bloques", false, false)).ToList(),
                new[] { "El destino se borra por completo." });
            Captura(DibujarDialogo(() => Dialogos.ConfirmarClon(null!, clon), new Size(ancho, alto)), $"{++n}-{tam}-dialogo-confirmar-clon.png");
        }
    }
}
