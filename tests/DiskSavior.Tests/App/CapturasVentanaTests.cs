using System.Drawing;
using System.Drawing.Imaging;
using DiskSavior.App;
using DiskSavior.App.Estado;
using DiskSavior.App.Ventana;

namespace DiskSavior.Tests.App;

/// <summary>
/// Crea la ventana principal SIN mostrarla y la dibuja a un bitmap (DrawToBitmap) con discos de ejemplo.
/// Con DISKSAVIOR_CAPTURAS=1 guarda los PNG en F:\tmp\DiskSavior\capturas para mirarlos; sin esa variable solo comprueba que dibuja.
/// </summary>
public class CapturasVentanaTests
{
    private const string Carpeta = @"F:\tmp\DiskSavior\capturas";

    private static T EnHiloSta<T>(Func<T> f)
    {
        T? resultado = default; Exception? error = null;
        var t = new Thread(() => { try { resultado = f(); } catch (Exception e) { error = e; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start(); t.Join();
        if (error is not null) throw new InvalidOperationException("Falló en el hilo de la ventana", error);
        return resultado!;
    }

    internal static Bitmap Dibujar(int ancho, int alto, float escala, ElementoRef? elegido, bool idiomaIngles = false)
    {
        return EnHiloSta(() =>
        {
            try
            {
                Textos.Establecer(idiomaIngles ? "en" : "es");
                DiskSavior.App.Ventana.Tema.EscalaPrueba = escala;
                var servicios = new Servicios(null!, null!, null!, null!, null!);
                using var v = new VentanaPrincipal(servicios, Array.Empty<string>(), new DiscosDeEjemplo());
                v.MinimumSize = Size.Empty;
                v.ClientSize = new Size((int)(ancho / escala), (int)(alto / escala));
                if (escala != 1f) v.Scale(new SizeF(escala, escala));
                // Crea la ventana y sus hijos sin mostrarla (no hay Show): CreateControl(true) ignora que todavía no es visible.
                typeof(System.Windows.Forms.Control).GetMethod("CreateControl", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, new[] { typeof(bool) })!.Invoke(v, new object[] { true });
                v.CargarSincrono();
                v.Estado.Seleccionar(elegido);
                v.PerformLayout();
                var bmp = new Bitmap(v.Width, v.Height);
                v.DrawToBitmap(bmp, new Rectangle(0, 0, v.Width, v.Height));
                return bmp;
            }
            finally { DiskSavior.App.Ventana.Tema.EscalaPrueba = 1f; Textos.Establecer("es"); }
        });
    }

    private static void Guardar(Bitmap bmp, string nombre)
    {
        if (Environment.GetEnvironmentVariable("DISKSAVIOR_CAPTURAS") != "1") return;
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
}
