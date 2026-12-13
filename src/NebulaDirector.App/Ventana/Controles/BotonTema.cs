// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;

namespace NebulaDirector.App.Ventana.Controles;

internal enum Disposicion { IconoArriba, IconoIzquierda }

/// <summary>Botón del tema: glifo + texto, esquinas redondeadas, hover, presionado y foco visibles. Es un control real (tab, teclado, accesibilidad).</summary>
internal sealed class BotonTema : Control
{
    private bool _hover, _presionado;
    private string _glifo = "";

    public BotonTema()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardClick, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.PushButton;
    }

    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Glifo { get => _glifo; set { _glifo = value; Invalidate(); } }

    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Disposicion Disposicion { get; set; } = Disposicion.IconoArriba;

    /// <summary>Botón principal: relleno de acento y texto blanco.</summary>
    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Primario { get; set; }

    /// <summary>Botón secundario con borde y fondo blanco (para diálogos, donde no hay una barra detrás).</summary>
    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Contorno { get; set; }

    /// <summary>Opción elegida de un grupo (por ejemplo el idioma): se pinta con el acento.</summary>
    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Marcado { get => _marcado; set { _marcado = value; Invalidate(); } }
    private bool _marcado;

    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string Text
    {
        get => base.Text;
        set { base.Text = value; if (string.IsNullOrEmpty(AccessibleName)) AccessibleName = value; Invalidate(); }
    }

    protected override void OnEnabledChanged(EventArgs e) { _hover = _presionado = false; Cursor = Enabled ? Cursors.Hand : Cursors.Default; base.OnEnabledChanged(e); Invalidate(); }
    protected override void OnMouseEnter(EventArgs e) { _hover = true; base.OnMouseEnter(e); Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _presionado = false; base.OnMouseLeave(e); Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { Focus(); _presionado = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _presionado = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Enter or Keys.Space || base.IsInputKey(keyData);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Enter or Keys.Space) { _presionado = true; Invalidate(); e.Handled = true; }
        base.OnKeyDown(e);
    }
    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (_presionado && e.KeyCode is Keys.Enter or Keys.Space) { _presionado = false; Invalidate(); e.Handled = true; if (Enabled) OnClick(EventArgs.Empty); }
        base.OnKeyUp(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Tema.Fondo);
        Tema.Suavizar(g);

        Color relleno, texto, icono;
        if (Primario)
        {
            relleno = !Enabled ? Tema.BordeSuave : _presionado ? Tema.AcentoOscuro : _hover ? Color.FromArgb(0x2E, 0x7B, 0xA1) : Tema.Acento;
            texto = icono = Enabled ? Color.White : Tema.TextoApagado;
        }
        else
        {
            relleno = _presionado && Enabled ? Tema.AcentoPresionado : _hover && Enabled ? Tema.AcentoHover : Contorno ? Tema.Superficie : Color.Transparent;
            texto = !Enabled ? Tema.TextoApagado : _marcado ? Tema.AcentoOscuro : Tema.Texto;
            if (_marcado && Enabled) relleno = _presionado ? Tema.AcentoPresionado : Tema.AcentoSeleccion;
            icono = Enabled ? Tema.Acento : Tema.TextoApagado;
        }

        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        if (relleno != Color.Transparent) Tema.Rellenar(g, r, Tema.EscF(this, 9), relleno, Contorno && !Primario ? Tema.Borde : null);

        var fuenteTexto = Tema.Fuente(this, 12.5f, Primario ? FontStyle.Bold : FontStyle.Regular);
        var fuenteIcono = Tema.FuenteIconos(this, Disposicion == Disposicion.IconoArriba ? 24 : 16);
        if (Disposicion == Disposicion.IconoArriba)
        {
            int alto = Height, ic = Tema.Esc(this, 28), tx = Tema.Esc(this, 18), sep = Tema.Esc(this, 4);
            int y0 = (alto - (ic + sep + tx)) / 2;
            Tema.Dibujar(g, _glifo, fuenteIcono, new Rectangle(0, y0, Width, ic), icono, TextFormatFlags.HorizontalCenter);
            Tema.Dibujar(g, Text, fuenteTexto, new Rectangle(Tema.Esc(this, 4), y0 + ic + sep, Width - Tema.Esc(this, 8), tx), texto, TextFormatFlags.HorizontalCenter);
        }
        else
        {
            int pad = Tema.Esc(this, 12), ic = string.IsNullOrEmpty(_glifo) ? 0 : Tema.Esc(this, 22), sep = ic == 0 ? 0 : Tema.Esc(this, 8);
            Tema.Dibujar(g, _glifo, fuenteIcono, new Rectangle(pad, 0, ic, Height), icono, TextFormatFlags.HorizontalCenter);
            int x = pad + ic + sep;
            Tema.Dibujar(g, Text, fuenteTexto, new Rectangle(x, 0, Width - x - pad, Height), texto, ic == 0 ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left);
        }

        if (Focused)
        {
            using var pen = new Pen(Tema.Acento, Math.Max(2f, Tema.EscF(this, 2)));
            using var path = Tema.Redondeado(new RectangleF(1.5f, 1.5f, Width - 3.5f, Height - 3.5f), Tema.EscF(this, 8));
            g.DrawPath(pen, path);
        }
    }
}
