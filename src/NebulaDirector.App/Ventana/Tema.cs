// SPDX-License-Identifier: GPL-3.0-or-later
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace NebulaDirector.App.Ventana;

/// <summary>Colores, fuentes, glifos y trazos del tema claro propio. Los tamaños se dan en píxeles a 96 dpi y se escalan con <see cref="Esc"/>.</summary>
internal static class Tema
{
    // Paleta: fondo gris azulado muy claro, superficies blancas, un solo acento sobrio (azul petróleo).
    public static readonly Color Fondo = Color.FromArgb(0xF3, 0xF5, 0xF8);
    public static readonly Color Superficie = Color.White;
    public static readonly Color SuperficieSuave = Color.FromArgb(0xF8, 0xF9, 0xFB);
    public static readonly Color Borde = Color.FromArgb(0xDB, 0xE0, 0xE7);
    public static readonly Color BordeSuave = Color.FromArgb(0xEA, 0xED, 0xF1);
    public static readonly Color Texto = Color.FromArgb(0x1F, 0x29, 0x37);
    public static readonly Color TextoSuave = Color.FromArgb(0x5B, 0x67, 0x78);
    public static readonly Color TextoApagado = Color.FromArgb(0x9A, 0xA3, 0xB0);
    public static readonly Color Acento = Color.FromArgb(0x25, 0x6D, 0x8F);
    public static readonly Color AcentoOscuro = Color.FromArgb(0x1C, 0x57, 0x73);
    public static readonly Color AcentoHover = Color.FromArgb(0xE6, 0xF0, 0xF6);
    public static readonly Color AcentoPresionado = Color.FromArgb(0xD2, 0xE4, 0xEE);
    public static readonly Color AcentoSeleccion = Color.FromArgb(0xDD, 0xEC, 0xF4);
    public static readonly Color AcentoRelleno = Color.FromArgb(0x8F, 0xBB, 0xD1);
    public static readonly Color Sistema = Color.FromArgb(0x7C, 0x87, 0x97);
    public static readonly Color SistemaClaro = Color.FromArgb(0xEC, 0xEF, 0xF3);
    public static readonly Color SistemaRelleno = Color.FromArgb(0xBE, 0xC6, 0xD2);
    public static readonly Color Zfs = Color.FromArgb(0x3A, 0x8A, 0x70);
    public static readonly Color ZfsClaro = Color.FromArgb(0xE5, 0xF2, 0xEC);
    public static readonly Color ZfsRelleno = Color.FromArgb(0x9C, 0xCB, 0xB9);
    public static readonly Color DatosClaro = Color.FromArgb(0xEE, 0xF5, 0xF9);

    // Glifos de Segoe Fluent Icons / Segoe MDL2 Assets (vienen con Windows).
    public const string GlifoCopiar = "";
    public const string GlifoClonar = "";
    public const string GlifoParticiones = "";
    public const string GlifoSalud = "";
    public const string GlifoZfsRaid = "";
    public const string GlifoSuperficie = "";
    public const string GlifoDonar = "";
    public const string GlifoAcerca = "";
    public const string GlifoDisco = "";
    public const string GlifoChevronAbajo = "";
    public const string GlifoChevronDerecha = "";

    /// <summary>Factor extra para las capturas de prueba (simula 150 %); en uso normal es 1.</summary>
    public static float EscalaPrueba { get; set; } = 1f;

    private static readonly Lazy<string> FamiliaUi = new(() => Elegir("Segoe UI Variable Text", "Segoe UI"));
    private static readonly Lazy<string> FamiliaIconos = new(() => Elegir("Segoe Fluent Icons", "Segoe MDL2 Assets"));

    public static string Familia => FamiliaUi.Value;

    private static string Elegir(params string[] candidatas)
    {
        try
        {
            using var instaladas = new InstalledFontCollection();
            var nombres = instaladas.Families.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var c in candidatas) if (nombres.Contains(c)) return c;
        }
        catch { /* sin lista de fuentes: se usa la última candidata */ }
        return candidatas[^1];
    }

    public static float Factor(Control c) => Math.Max(c.DeviceDpi, 96) / 96f * EscalaPrueba;

    public static int Esc(Control c, float px) => (int)Math.Round(px * Factor(c));

    public static float EscF(Control c, float px) => px * Factor(c);

    private static readonly Dictionary<(string, int, FontStyle), Font> Fuentes = new();

    /// <summary>Fuente en píxeles ya escalados (una sola instancia por tamaño; viven lo que dura el proceso).</summary>
    public static Font Fuente(Control c, float px, FontStyle estilo = FontStyle.Regular) => Crear(Familia, Esc(c, px), estilo);

    public static Font FuenteIconos(Control c, float px) => Crear(FamiliaIconos.Value, Esc(c, px), FontStyle.Regular);

    private static Font Crear(string familia, int pixeles, FontStyle estilo)
    {
        lock (Fuentes)
        {
            if (!Fuentes.TryGetValue((familia, pixeles, estilo), out var f))
                Fuentes[(familia, pixeles, estilo)] = f = new Font(familia, pixeles, estilo, GraphicsUnit.Pixel);
            return f;
        }
    }

    public static GraphicsPath Redondeado(RectangleF r, float radio)
    {
        var p = new GraphicsPath();
        float d = Math.Min(radio * 2, Math.Min(r.Width, r.Height));
        if (d <= 0) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void Suavizar(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
    }

    public static void Rellenar(Graphics g, RectangleF r, float radio, Color relleno, Color? borde = null, float grosor = 1f)
    {
        using var path = Redondeado(r, radio);
        using (var b = new SolidBrush(relleno)) g.FillPath(b, path);
        if (borde is { } c) { using var pen = new Pen(c, grosor); g.DrawPath(pen, path); }
    }

    public const TextFormatFlags Linea = TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;

    public static void Dibujar(Graphics g, string texto, Font fuente, Rectangle r, Color color, TextFormatFlags extra = TextFormatFlags.Left)
    {
        if (r.Width <= 0 || r.Height <= 0 || string.IsNullOrEmpty(texto)) return;
        TextRenderer.DrawText(g, texto, fuente, r, color, Linea | extra);
    }

    /// <summary>Abre un enlace con el explorador del usuario (ruta absoluta), no con este proceso elevado.</summary>
    public static void AbrirEnlace(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) throw new ArgumentException("solo https", nameof(url));
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(explorer) { UseShellExecute = false, ArgumentList = { u.AbsoluteUri } });
    }
}
