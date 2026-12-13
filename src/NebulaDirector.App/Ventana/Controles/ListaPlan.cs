// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Estado;

namespace NebulaDirector.App.Ventana.Controles;

/// <summary>El plan de una operación: el resumen, los pasos con viñeta y las advertencias con aviso de color. Tiene su propio desplazamiento.</summary>
internal sealed class ListaPlan : Control
{
    private sealed record Linea(string Texto, Font Fuente, Color Color, string Marca, Color ColorMarca, int Arriba, int Alto);

    private readonly DesplazamientoVertical _scroll;
    private PlanVista? _plan;
    private List<Linea> _lineas = new();

    public ListaPlan()
    {
        _scroll = new DesplazamientoVertical(this);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        BackColor = Tema.Fondo;
        AccessibleRole = AccessibleRole.List;
    }

    public void Poner(PlanVista plan)
    {
        _plan = plan;
        AccessibleName = plan.Resumen;
        AccessibleDescription = string.Join(". ", plan.Pasos.Concat(plan.Avisos));
        Armar();
        Invalidate();
    }

    private Rectangle Zona => new(Tema.Esc(this, 14), Tema.Esc(this, 12), Math.Max(1, Width - Tema.Esc(this, 28)), Math.Max(1, Height - Tema.Esc(this, 24)));

    private void Armar()
    {
        _lineas = new List<Linea>();
        if (_plan is null) return;
        int ancho = Zona.Width, sangria = Tema.Esc(this, 22), y = 0, entre = Tema.Esc(this, 6);
        var normal = Tema.Fuente(this, 13.5f);
        var negrita = Tema.Fuente(this, 14f, FontStyle.Bold);
        var titulo = Tema.Fuente(this, 12.5f, FontStyle.Bold);

        void Agregar(string texto, Font f, Color c, string marca, Color cm, int indent)
        {
            var tam = TextRenderer.MeasureText(texto, f, new Size(Math.Max(1, ancho - indent), int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
            _lineas.Add(new Linea(texto, f, c, marca, cm, y, tam.Height));
            y += tam.Height + entre;
        }

        Agregar(_plan.Resumen, negrita, Tema.Texto, "", Tema.Texto, 0);
        y += entre;
        if (_plan.Pasos.Count > 0)
        {
            Agregar(Textos.T("ui.dlg.pasos"), titulo, Tema.TextoSuave, "", Tema.Texto, 0);
            foreach (var p in _plan.Pasos) Agregar(p, normal, Tema.Texto, "•", Tema.Acento, sangria);
            y += entre;
        }
        if (_plan.Avisos.Count > 0)
        {
            Agregar(Textos.T("ui.dlg.avisos"), titulo, Tema.TextoSuave, "", Tema.Texto, 0);
            var color = _plan.Destructivo ? ColoresEstado.Malo : ColoresEstado.Precaucion;
            foreach (var a in _plan.Avisos) Agregar(a, normal, Tema.Texto, "", color, sangria);
        }
        _scroll.Ajustar(y, Zona.Height);
        _scroll.Zona = new Rectangle(0, 0, Width, Height);
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Armar(); }
    protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); _scroll.Rueda(e, Tema.Esc(this, 40)); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); _scroll.MouseDown(e); }
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); _scroll.MouseMove(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _scroll.MouseUp(); base.OnMouseUp(e); }
    protected override bool IsInputKey(Keys k) => k is Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        int paso = Tema.Esc(this, 40);
        switch (e.KeyCode)
        {
            case Keys.Up: _scroll.IrA(_scroll.Valor - paso); break;
            case Keys.Down: _scroll.IrA(_scroll.Valor + paso); break;
            case Keys.PageUp: _scroll.IrA(_scroll.Valor - _scroll.Ventana); break;
            case Keys.PageDown: _scroll.IrA(_scroll.Valor + _scroll.Ventana); break;
            default: base.OnKeyDown(e); return;
        }
        e.Handled = true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        Tema.Suavizar(g);
        var z = Zona;
        Tema.Rellenar(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Tema.EscF(this, 12), Tema.Superficie, Focused ? Tema.Acento : Tema.Borde);
        var clip = g.Save();
        g.SetClip(z);
        int sangria = Tema.Esc(this, 22);
        foreach (var l in _lineas)
        {
            int y = z.Y + l.Arriba - _scroll.Valor;
            if (y + l.Alto < z.Y || y > z.Bottom) continue;
            bool conMarca = l.Marca.Length > 0;
            if (conMarca)
            {
                var f = l.Marca == "•" ? Tema.Fuente(this, 14f, FontStyle.Bold) : Tema.FuenteIconos(this, 14);
                Tema.Dibujar(g, l.Marca, f, new Rectangle(z.X, y, sangria, Math.Max(l.Alto, Tema.Esc(this, 18))), l.ColorMarca, TextFormatFlags.Left | TextFormatFlags.Top);
            }
            int x = z.X + (conMarca ? sangria : 0);
            TextRenderer.DrawText(g, l.Texto, l.Fuente, new Rectangle(x, y, z.Width - (conMarca ? sangria : 0), l.Alto + 2), l.Color,
                TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.Left | TextFormatFlags.Top);
        }
        g.Restore(clip);
        _scroll.Pintar(g);
    }
}
