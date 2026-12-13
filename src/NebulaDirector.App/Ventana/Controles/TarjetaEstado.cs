// SPDX-License-Identifier: GPL-3.0-or-later
namespace NebulaDirector.App.Ventana.Controles;

/// <summary>Recuadro de un dato con color de estado: título chico arriba, valor grande al centro y detalle abajo. Solo muestra; no se acciona.</summary>
internal sealed class TarjetaEstado : Control
{
    private string _titulo = "", _valor = "", _detalle = "";
    private Color _fondo = Tema.SuperficieSuave, _color = Tema.Texto;
    private float _tamanoValor = 30;

    public TarjetaEstado()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        AccessibleRole = AccessibleRole.StaticText;
        BackColor = Tema.Fondo;
        TabStop = false;
    }

    public void Poner(string titulo, string valor, string detalle, Color fondo, Color color, float tamanoValor = 30)
    {
        _titulo = titulo; _valor = valor; _detalle = detalle; _fondo = fondo; _color = color; _tamanoValor = tamanoValor;
        AccessibleName = titulo;
        AccessibleDescription = string.IsNullOrEmpty(detalle) ? valor : valor + ". " + detalle;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        Tema.Suavizar(g);
        Tema.Rellenar(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Tema.EscF(this, 12), _fondo, Color.FromArgb(0x40, _color));
        int pad = Tema.Esc(this, 16);
        Tema.Dibujar(g, _titulo, Tema.Fuente(this, 12.5f, FontStyle.Bold), new Rectangle(pad, Tema.Esc(this, 10), Width - 2 * pad, Tema.Esc(this, 20)), Tema.TextoSuave);
        int altoDetalle = string.IsNullOrEmpty(_detalle) ? 0 : Tema.Esc(this, 22);
        var zonaValor = new Rectangle(pad, Tema.Esc(this, 30), Width - 2 * pad, Math.Max(1, Height - Tema.Esc(this, 36) - altoDetalle));
        Tema.Dibujar(g, _valor, Tema.Fuente(this, _tamanoValor, FontStyle.Bold), zonaValor, _color, TextFormatFlags.HorizontalCenter);
        if (altoDetalle > 0)
            Tema.Dibujar(g, _detalle, Tema.Fuente(this, 12), new Rectangle(pad, Height - altoDetalle - Tema.Esc(this, 8), Width - 2 * pad, altoDetalle), Tema.TextoSuave, TextFormatFlags.HorizontalCenter);
    }
}
