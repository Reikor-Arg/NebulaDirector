// SPDX-License-Identifier: GPL-3.0-or-later
namespace NebulaDirector.App.Ventana.Controles;

internal sealed record ColumnaSimple(string Cabecera, float Peso, bool Derecha = false);

/// <summary>Una celda de texto; <see cref="Color"/> null usa el color normal.</summary>
internal sealed record CeldaSimple(string Texto, Color? Color = null, bool Negrita = false);

/// <summary>Tabla de solo lectura con cabecera fija, filas con separador fino y desplazamiento propio.</summary>
internal sealed class TablaSimple : Control
{
    private readonly DesplazamientoVertical _scroll;
    private IReadOnlyList<ColumnaSimple> _columnas = Array.Empty<ColumnaSimple>();
    private IReadOnlyList<CeldaSimple[]> _filas = Array.Empty<CeldaSimple[]>();
    private int _sel = -1;

    /// <summary>true: se puede elegir una fila (clic o flechas). Las demás tablas son de solo lectura.</summary>
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Seleccionable { get; set; }

    /// <summary>Fila elegida, o -1.</summary>
    public int Seleccion => _sel;

    public event EventHandler? SeleccionCambiada;

    public void Seleccionar(int i)
    {
        i = i < 0 || i >= _filas.Count ? -1 : i;
        if (i == _sel) return;
        _sel = i;
        AccessibleDescription = i < 0 ? null : string.Join(", ", _filas[i].Select(c => c.Texto));
        Invalidate();
        SeleccionCambiada?.Invoke(this, EventArgs.Empty);
        AccessibilityNotifyClients(AccessibleEvents.SelectionAdd, i);
    }

    public TablaSimple()
    {
        _scroll = new DesplazamientoVertical(this);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        BackColor = Tema.Fondo;
        AccessibleRole = AccessibleRole.Table;
    }

    public void Poner(IReadOnlyList<ColumnaSimple> columnas, IReadOnlyList<CeldaSimple[]> filas)
    {
        int previa = _sel;
        _columnas = columnas; _filas = filas;
        _sel = Seleccionable && previa >= 0 && previa < filas.Count ? previa : -1;
        if (_sel != previa) { AccessibleDescription = null; SeleccionCambiada?.Invoke(this, EventArgs.Empty); }
        Recalcular();
        Invalidate();
    }

    private int AltoCabecera => _columnas.Any(c => c.Cabecera.Length > 0) ? Tema.Esc(this, 34) : 0;
    private int AltoFila => Tema.Esc(this, 30);
    private Rectangle Tarjeta => new(0, 0, Math.Max(1, Width), Math.Max(1, Height));
    private Rectangle ZonaFilas => new(1, AltoCabecera + 1, Math.Max(1, Width - 2), Math.Max(1, Height - AltoCabecera - 2));

    private void Recalcular()
    {
        _scroll.Ajustar(_filas.Count * AltoFila, ZonaFilas.Height);
        _scroll.Zona = ZonaFilas;
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Recalcular(); }
    protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); _scroll.Rueda(e, AltoFila * 2); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e); Focus();
        if (_scroll.MouseDown(e) || !Seleccionable || e.Button != MouseButtons.Left || e.Y < ZonaFilas.Y) return;
        int i = (e.Y - ZonaFilas.Y + _scroll.Valor) / AltoFila;
        Seleccionar(i);
    }
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); _scroll.MouseMove(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _scroll.MouseUp(); base.OnMouseUp(e); }
    protected override bool IsInputKey(Keys k) => k is Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Seleccionable && _filas.Count > 0 && e.KeyCode is Keys.Up or Keys.Down or Keys.Home or Keys.End)
        {
            int n = _filas.Count, destino = e.KeyCode switch { Keys.Up => _sel < 0 ? n - 1 : Math.Max(0, _sel - 1), Keys.Down => _sel < 0 ? 0 : Math.Min(n - 1, _sel + 1), Keys.Home => 0, _ => n - 1 };
            Seleccionar(destino);
            _scroll.AsegurarVisible(destino * AltoFila, (destino + 1) * AltoFila);
            e.Handled = true;
            return;
        }
        switch (e.KeyCode)
        {
            case Keys.Up: _scroll.IrA(_scroll.Valor - AltoFila); break;
            case Keys.Down: _scroll.IrA(_scroll.Valor + AltoFila); break;
            case Keys.PageUp: _scroll.IrA(_scroll.Valor - _scroll.Ventana); break;
            case Keys.PageDown: _scroll.IrA(_scroll.Valor + _scroll.Ventana); break;
            case Keys.Home: _scroll.IrA(0); break;
            case Keys.End: _scroll.IrA(_scroll.Maximo); break;
            default: base.OnKeyDown(e); return;
        }
        e.Handled = true;
    }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        Tema.Suavizar(g);
        var t = Tarjeta;
        Tema.Rellenar(g, new RectangleF(0.5f, 0.5f, t.Width - 1.5f, t.Height - 1.5f), Tema.EscF(this, 12), Tema.Superficie, Focused ? Tema.Acento : Tema.Borde);

        float suma = _columnas.Sum(c => c.Peso);
        int pad = Tema.Esc(this, 14), ancho = Math.Max(1, Width - 2 * pad - Tema.Esc(this, 10));
        var xs = new int[_columnas.Count + 1];
        xs[0] = pad;
        for (int i = 0; i < _columnas.Count; i++) xs[i + 1] = xs[i] + (int)(ancho * _columnas[i].Peso / suma);

        int hc = AltoCabecera;
        if (hc > 0)
        {
            var f = Tema.Fuente(this, 12f, FontStyle.Bold);
            for (int i = 0; i < _columnas.Count; i++)
                Tema.Dibujar(g, _columnas[i].Cabecera, f, new Rectangle(xs[i], 0, xs[i + 1] - xs[i] - Tema.Esc(this, 8), hc), Tema.TextoSuave,
                             _columnas[i].Derecha ? TextFormatFlags.Right : TextFormatFlags.Left);
            using var pen = new Pen(Tema.Borde);
            g.DrawLine(pen, 1, hc, Width - 2, hc);
        }

        var z = ZonaFilas;
        var estado = g.Save();
        g.SetClip(z);
        var normal = Tema.Fuente(this, 13f);
        var negrita = Tema.Fuente(this, 13f, FontStyle.Bold);
        int primera = Math.Max(0, _scroll.Valor / AltoFila);
        for (int r = primera; r < _filas.Count; r++)
        {
            int y = z.Y + r * AltoFila - _scroll.Valor;
            if (y > z.Bottom) break;
            bool elegida = r == _sel;
            if (elegida)
            {
                var caja = new RectangleF(z.X + 4, y + 2, z.Width - 8, AltoFila - 4);
                Tema.Rellenar(g, caja, Tema.EscF(this, 8), Tema.AcentoSeleccion);
                if (Focused) { using var pen = new Pen(Tema.Acento, Math.Max(2f, Tema.EscF(this, 2))); using var path = Tema.Redondeado(caja, Tema.EscF(this, 8)); g.DrawPath(pen, path); }
            }
            else if (r > 0 && r - 1 != _sel) { using var sep = new Pen(Tema.BordeSuave); g.DrawLine(sep, pad, y, Width - pad, y); }
            var fila = _filas[r];
            for (int i = 0; i < _columnas.Count && i < fila.Length; i++)
                Tema.Dibujar(g, fila[i].Texto, fila[i].Negrita ? negrita : normal, new Rectangle(xs[i], y, xs[i + 1] - xs[i] - Tema.Esc(this, 8), AltoFila),
                             fila[i].Color ?? Tema.Texto, _columnas[i].Derecha ? TextFormatFlags.Right : TextFormatFlags.Left);
        }
        g.Restore(estado);
        _scroll.Pintar(g);
    }
}
