// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Estado;

namespace NebulaDirector.App.Ventana.Controles;

/// <summary>
/// Lista de discos o particiones para tildar (varios) o elegir uno. Los que no sirven se ven deshabilitados con su motivo.
/// Teclado: flechas, Inicio/Fin y Espacio. Accesibilidad: cada fila es un hijo (casilla u opción) con nombre, estado y motivo.
/// </summary>
internal sealed class ListaElegible : Control
{
    private readonly DesplazamientoVertical _scroll;
    private IReadOnlyList<CandidatoRaid> _items = Array.Empty<CandidatoRaid>();
    private readonly HashSet<string> _marcados = new();
    private int _foco;

    public ListaElegible()
    {
        _scroll = new DesplazamientoVertical(this);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        BackColor = Tema.Fondo;
        AccessibleRole = AccessibleRole.List;
    }

    /// <summary>True: casillas (varios). False: opciones (uno solo).</summary>
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Multiple { get; set; } = true;

    /// <summary>Texto que se muestra cuando no hay nada para mostrar.</summary>
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string TextoVacio { get; set; } = "";

    public event EventHandler? SeleccionCambiada;

    public IReadOnlyList<CandidatoRaid> Items => _items;

    public IReadOnlyList<CandidatoRaid> Elegidos => _items.Where(i => _marcados.Contains(i.Clave)).ToList();

    /// <summary>Carga la lista conservando las tildes que siguen siendo válidas.</summary>
    public void Poner(IReadOnlyList<CandidatoRaid> items, IEnumerable<string>? marcar = null)
    {
        var previos = marcar is null ? _marcados.ToHashSet() : marcar.ToHashSet();
        _items = items;
        _marcados.Clear();
        foreach (var i in items.Where(i => i.Habilitado && previos.Contains(i.Clave))) _marcados.Add(i.Clave);
        if (!Multiple && _marcados.Count > 1) { var primero = _marcados.First(); _marcados.Clear(); _marcados.Add(primero); }
        _foco = Math.Clamp(_foco, 0, Math.Max(0, items.Count - 1));
        Recalcular();
        ActualizarAccesibilidad();
        Invalidate();
        AccessibilityNotifyClients(AccessibleEvents.Reorder, -1);
    }

    private int AltoFila => Tema.Esc(this, 50);
    private Rectangle Zona => new(1, 1, Math.Max(1, Width - 2), Math.Max(1, Height - 2));

    private void Recalcular()
    {
        _scroll.Ajustar(_items.Count * AltoFila, Zona.Height);
        _scroll.Zona = Zona;
    }

    private void ActualizarAccesibilidad()
    {
        var elegidos = Elegidos;
        AccessibleDescription = elegidos.Count == 0 ? Textos.T("ui.raid.lista.ninguno")
            : Textos.T("ui.raid.lista.elegidos", elegidos.Count, string.Join(", ", elegidos.Select(e => e.Titulo)));
    }

    private void Alternar(int i)
    {
        if (i < 0 || i >= _items.Count || !_items[i].Habilitado) return;
        var c = _items[i].Clave;
        if (Multiple) { if (!_marcados.Remove(c)) _marcados.Add(c); }
        else { _marcados.Clear(); _marcados.Add(c); }
        ActualizarAccesibilidad();
        Invalidate();
        SeleccionCambiada?.Invoke(this, EventArgs.Empty);
        AccessibilityNotifyClients(AccessibleEvents.StateChange, i);
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Recalcular(); }
    protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); _scroll.Rueda(e, AltoFila); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e); Focus();
        if (_scroll.MouseDown(e)) return;
        int i = (e.Y - Zona.Y + _scroll.Valor) / AltoFila;
        if (i >= 0 && i < _items.Count) { _foco = i; Alternar(i); }
    }
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); _scroll.MouseMove(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _scroll.MouseUp(); base.OnMouseUp(e); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override bool IsInputKey(Keys k) => k is Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.Space || base.IsInputKey(k);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        int n = _items.Count;
        switch (e.KeyCode)
        {
            case Keys.Up: _foco = Math.Max(0, _foco - 1); break;
            case Keys.Down: _foco = Math.Min(Math.Max(0, n - 1), _foco + 1); break;
            case Keys.Home: _foco = 0; break;
            case Keys.End: _foco = Math.Max(0, n - 1); break;
            case Keys.Space: Alternar(_foco); e.Handled = true; return;
            default: base.OnKeyDown(e); return;
        }
        _scroll.AsegurarVisible(_foco * AltoFila, (_foco + 1) * AltoFila);
        Invalidate();
        AccessibilityNotifyClients(AccessibleEvents.Focus, _foco);
        e.Handled = true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        Tema.Suavizar(g);
        Tema.Rellenar(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Tema.EscF(this, 12), Tema.Superficie, Focused ? Tema.Acento : Tema.Borde);
        var z = Zona;
        var clip = g.Save();
        g.SetClip(z);
        if (_items.Count == 0)
            Tema.Dibujar(g, TextoVacio, Tema.Fuente(this, 13), new Rectangle(Tema.Esc(this, 14), z.Y, z.Width - Tema.Esc(this, 28), z.Height), Tema.TextoSuave, TextFormatFlags.Left | TextFormatFlags.WordBreak);
        int pad = Tema.Esc(this, 14), caja = Tema.Esc(this, 20);
        var titulo = Tema.Fuente(this, 13.5f, FontStyle.Bold);
        var normal = Tema.Fuente(this, 12f);
        for (int i = Math.Max(0, _scroll.Valor / AltoFila); i < _items.Count; i++)
        {
            int y = z.Y + i * AltoFila - _scroll.Valor;
            if (y > z.Bottom) break;
            var it = _items[i];
            bool marcado = _marcados.Contains(it.Clave), activo = it.Habilitado;
            if (marcado) Tema.Rellenar(g, new RectangleF(z.X + 4, y + 2, z.Width - 8, AltoFila - 4), Tema.EscF(this, 8), Tema.AcentoSeleccion);
            if (i > 0 && !marcado) { using var sep = new Pen(Tema.BordeSuave); g.DrawLine(sep, pad, y, Width - pad, y); }
            if (Focused && i == _foco)
            {
                using var pen = new Pen(Tema.Acento, Math.Max(2f, Tema.EscF(this, 2)));
                using var path = Tema.Redondeado(new RectangleF(z.X + 4, y + 2, z.Width - 8, AltoFila - 4), Tema.EscF(this, 8));
                g.DrawPath(pen, path);
            }
            DibujarMarca(g, new Rectangle(pad, y + (AltoFila - caja) / 2, caja, caja), marcado, activo);
            int x = pad + caja + Tema.Esc(this, 12), ancho = Math.Max(1, Width - x - pad - Tema.Esc(this, 10));
            int mitad = AltoFila / 2;
            Tema.Dibujar(g, it.Titulo, titulo, new Rectangle(x, y + Tema.Esc(this, 4), ancho, mitad - Tema.Esc(this, 4)), activo ? Tema.Texto : Tema.TextoApagado);
            var (txt, col) = it.TextoMotivo is { } m ? (m, ColoresEstado.Precaucion) : (it.Detalle, Tema.TextoSuave);
            Tema.Dibujar(g, txt, normal, new Rectangle(x, y + mitad, ancho, mitad - Tema.Esc(this, 4)), col);
        }
        g.Restore(clip);
        _scroll.Pintar(g);
    }

    private void DibujarMarca(Graphics g, Rectangle r, bool marcado, bool activo)
    {
        var borde = !activo ? Tema.Borde : marcado ? Tema.Acento : Tema.Sistema;
        var relleno = !activo ? Tema.SuperficieSuave : marcado ? Tema.Acento : Tema.Superficie;
        float radio = Multiple ? Tema.EscF(this, 5) : r.Width / 2f;
        Tema.Rellenar(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), radio, relleno, borde, Math.Max(1.5f, Tema.EscF(this, 1.5f)));
        if (!marcado) return;
        if (Multiple)
        {
            using var pen = new Pen(activo ? Color.White : Tema.TextoApagado, Math.Max(2f, Tema.EscF(this, 2.2f))) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round, LineJoin = System.Drawing.Drawing2D.LineJoin.Round };
            g.DrawLines(pen, new[] { new PointF(r.X + r.Width * 0.24f, r.Y + r.Height * 0.54f), new PointF(r.X + r.Width * 0.44f, r.Y + r.Height * 0.72f), new PointF(r.X + r.Width * 0.77f, r.Y + r.Height * 0.30f) });
        }
        else
        {
            using var b = new SolidBrush(Color.White);
            float d = r.Width * 0.38f;
            g.FillEllipse(b, r.X + (r.Width - d) / 2, r.Y + (r.Height - d) / 2, d, d);
        }
    }

    // ---------- accesibilidad ----------

    protected override AccessibleObject CreateAccessibilityInstance() => new ListaAccesible(this);

    private sealed class ListaAccesible : ControlAccessibleObject
    {
        private readonly ListaElegible _l;
        public ListaAccesible(ListaElegible l) : base(l) { _l = l; }
        public override int GetChildCount() => _l._items.Count;
        public override AccessibleObject? GetChild(int index) => index >= 0 && index < _l._items.Count ? new FilaAccesible(this, _l, index) : null;
    }

    private sealed class FilaAccesible : AccessibleObject
    {
        private readonly ListaAccesible _padre; private readonly ListaElegible _l; private readonly int _i;
        public FilaAccesible(ListaAccesible padre, ListaElegible l, int i) { _padre = padre; _l = l; _i = i; }
        private CandidatoRaid It => _l._items[_i];
        public override string? Name { get => It.Titulo; set { } }
        public override string? Description => It.TextoMotivo ?? It.Detalle;
        public override AccessibleRole Role => _l.Multiple ? AccessibleRole.CheckButton : AccessibleRole.RadioButton;
        public override AccessibleObject? Parent => _padre;
        public override string? DefaultAction => It.Habilitado ? Textos.T("ui.raid.lista.alternar") : null;
        public override void DoDefaultAction() => _l.Alternar(_i);
        public override AccessibleStates State
        {
            get
            {
                var s = AccessibleStates.Focusable | AccessibleStates.Selectable;
                if (!It.Habilitado) s |= AccessibleStates.Unavailable;
                if (_l._marcados.Contains(It.Clave)) s |= AccessibleStates.Checked | AccessibleStates.Selected;
                if (_l.Focused && _l._foco == _i) s |= AccessibleStates.Focused;
                return s;
            }
        }
        public override Rectangle Bounds
        {
            get
            {
                var r = new Rectangle(1, 1 + _i * _l.AltoFila - _l._scroll.Valor, _l.Width - 2, _l.AltoFila);
                return _l.RectangleToScreen(r);
            }
        }
    }
}
