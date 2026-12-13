// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Estado;

namespace NebulaDirector.App.Ventana.Controles;

/// <summary>Un tramo del disco para la mini barra: dónde está y si es el que se está cambiando.</summary>
internal sealed record TramoMini(long OffsetMiB, long LargoMiB, bool Destacado);

/// <summary>
/// Arriba, una mini barra del disco con el tamaño nuevo marcado; abajo, el deslizador entre el mínimo y el máximo.
/// Se maneja con el mouse o con el teclado (flechas, RePág/AvPág, Inicio/Fin).
/// </summary>
internal sealed class BarraTamano : Control
{
    private RangoTamano _rango = new(1, 1);
    private long _valor = 1;
    private long _inicio, _disco = 1;
    private IReadOnlyList<TramoMini> _tramos = Array.Empty<TramoMini>();
    private bool _arrastrando;

    public event EventHandler? ValorCambiado;

    public BarraTamano()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardClick, true);
        TabStop = true;
        BackColor = Tema.Fondo;
        AccessibleRole = AccessibleRole.Slider;
        Height = 96;
    }

    public RangoTamano Rango => _rango;

    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public long ValorMiB
    {
        get => _valor;
        set
        {
            var v = _rango.Ajustar(value);
            if (v == _valor) return;
            _valor = v;
            Invalidate();
            ValorCambiado?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Disco entero (MiB), dónde empieza la zona que se cambia y los demás tramos para dibujar el contexto.</summary>
    public void Configurar(long discoMiB, long inicioMiB, IReadOnlyList<TramoMini> tramos, RangoTamano rango, long valorMiB)
    {
        _disco = Math.Max(1, discoMiB); _inicio = inicioMiB; _tramos = tramos; _rango = rango;
        _valor = rango.Ajustar(valorMiB);
        Invalidate();
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new Accesible(this);

    private sealed class Accesible : ControlAccessibleObject
    {
        private readonly BarraTamano _b;
        public Accesible(BarraTamano b) : base(b) => _b = b;
        public override string? Value { get => $"{_b._valor} MB"; set { if (long.TryParse(value?.Replace("MB", "").Trim(), out var v)) _b.ValorMiB = v; } }
    }

    // ---- geometría ----

    private Rectangle Mini => new(Tema.Esc(this, 2), Tema.Esc(this, 4), Math.Max(1, Width - Tema.Esc(this, 4)), Tema.Esc(this, 30));
    private int PistaY => Tema.Esc(this, 62);
    private Rectangle Pista => new(Tema.Esc(this, 12), PistaY - Tema.Esc(this, 3), Math.Max(1, Width - Tema.Esc(this, 24)), Tema.Esc(this, 6));

    private int XDeValor(long v) => Pista.X + (int)Math.Round(Pista.Width * _rango.Fraccion(v));

    private void DesdeX(int x)
    {
        var f = (x - Pista.X) / (double)Math.Max(1, Pista.Width);
        ValorMiB = _rango.DesdeFraccion(f);
    }

    // ---- entrada ----

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button != MouseButtons.Left || !_rango.Valido) return;
        _arrastrando = true; Capture = true;
        DesdeX(e.X);
    }

    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (_arrastrando) DesdeX(e.X); }
    protected override void OnMouseUp(MouseEventArgs e) { _arrastrando = false; Capture = false; base.OnMouseUp(e); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        long paso = Math.Max(1, (_rango.MaxMiB - _rango.MinMiB) / 100);
        switch (e.KeyCode)
        {
            case Keys.Left or Keys.Down: ValorMiB = _valor - paso; break;
            case Keys.Right or Keys.Up: ValorMiB = _valor + paso; break;
            case Keys.PageDown: ValorMiB = _valor - paso * 10; break;
            case Keys.PageUp: ValorMiB = _valor + paso * 10; break;
            case Keys.Home: ValorMiB = _rango.MinMiB; break;
            case Keys.End: ValorMiB = _rango.MaxMiB; break;
            default: base.OnKeyDown(e); return;
        }
        e.Handled = true;
    }

    // ---- pintura ----

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        Tema.Suavizar(g);
        PintarMini(g);
        PintarPista(g);
    }

    private void PintarMini(Graphics g)
    {
        var m = Mini;
        float radio = Tema.EscF(this, 6);
        Tema.Rellenar(g, m, radio, Tema.Superficie, Tema.Borde);
        var interior = Rectangle.Inflate(m, -1, -1);
        using var clip = Tema.Redondeado(interior, radio);
        var estado = g.Save();
        g.SetClip(clip);
        float px = interior.Width / (float)_disco;
        foreach (var t in _tramos)
        {
            var r = new RectangleF(interior.X + t.OffsetMiB * px, interior.Y, Math.Max(1f, t.LargoMiB * px), interior.Height);
            using var b = new SolidBrush(t.Destacado ? Tema.AcentoRelleno : Tema.SistemaRelleno);
            g.FillRectangle(b, r);
            using var pen = new Pen(Tema.Superficie);
            g.DrawLine(pen, r.Right, r.Top, r.Right, r.Bottom);
        }
        // zona que se cambia: lo ocupado con el tamaño elegido en acento, y hasta el máximo con borde punteado
        var maxR = new RectangleF(interior.X + _inicio * px, interior.Y, Math.Max(1f, (_rango.MaxMiB) * px), interior.Height);
        var valR = new RectangleF(maxR.X, maxR.Y, Math.Max(1f, _valor * px), maxR.Height);
        using (var b = new SolidBrush(Color.FromArgb(0x60, Tema.AcentoRelleno))) g.FillRectangle(b, maxR);
        using (var b = new SolidBrush(Tema.Acento)) g.FillRectangle(b, valR);
        g.Restore(estado);
        using var dash = new Pen(Tema.Acento, 1.5f) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
        g.DrawRectangle(dash, maxR.X, maxR.Y + 1, maxR.Width, maxR.Height - 2);
    }

    private void PintarPista(Graphics g)
    {
        var p = Pista;
        Tema.Rellenar(g, p, p.Height / 2f, Tema.Borde);
        int x = XDeValor(_valor);
        Tema.Rellenar(g, new RectangleF(p.X, p.Y, Math.Max(0, x - p.X), p.Height), p.Height / 2f, Tema.Acento);
        int d = Tema.Esc(this, 20);
        var asa = new RectangleF(x - d / 2f, PistaY - d / 2f, d, d);
        Tema.Rellenar(g, asa, d / 2f, Tema.Superficie, Enabled ? Tema.Acento : Tema.TextoApagado, Math.Max(2f, Tema.EscF(this, 2)));
        if (Focused)
        {
            var f = RectangleF.Inflate(asa, Tema.EscF(this, 4), Tema.EscF(this, 4));
            using var pen = new Pen(Color.FromArgb(0x80, Tema.Acento), Math.Max(2f, Tema.EscF(this, 2)));
            g.DrawEllipse(pen, f);
        }
        var fuente = Tema.Fuente(this, 11.5f);
        int alto = Tema.Esc(this, 16), y = PistaY + Tema.Esc(this, 14);
        Tema.Dibujar(g, Formato.Bytes(_rango.MinMiB * RangoTamano.MiB), fuente, new Rectangle(p.X, y, p.Width / 2, alto), Tema.TextoSuave);
        Tema.Dibujar(g, Formato.Bytes(_rango.MaxMiB * RangoTamano.MiB), fuente, new Rectangle(p.X + p.Width / 2, y, p.Width / 2, alto), Tema.TextoSuave, TextFormatFlags.Right);
    }
}
