// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Estado;

namespace NebulaDirector.App.Ventana.Controles;

/// <summary>Tabla de discos y particiones agrupada por disco. La selección se comparte con el Mapa de discos por EstadoDiscos.</summary>
internal sealed class TablaDiscos : Control
{
    private static readonly float[] Pesos = { 22, 14, 12, 14, 14, 24 };
    private static readonly string[] Cabeceras = { "ui.col.particion", "ui.col.capacidad", "ui.col.usado", "ui.col.libre", "ui.col.fs", "ui.col.tipo" };

    private readonly EstadoDiscos _estado;
    private readonly DesplazamientoVertical _scroll;
    private IReadOnlyList<Fila> _filas = Array.Empty<Fila>();
    private int _hover = -1;

    public TablaDiscos(EstadoDiscos estado)
    {
        _estado = estado;
        _scroll = new DesplazamientoVertical(this);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        BackColor = Tema.Fondo;
        AccessibleRole = AccessibleRole.Table;
        AccessibleName = Textos.T("ui.tabla.nombre");
        _estado.Cambio += (_, _) => Refrescar();
        Refrescar();
    }

    private void Refrescar()
    {
        _filas = Filas.Construir(_estado.Discos);
        _hover = -1;
        Recalcular();
        var i = IndiceElegido();
        if (i >= 0) { var (arriba, alto) = Posicion(i); _scroll.AsegurarVisible(arriba, arriba + alto); }
        AccessibleDescription = i >= 0 ? Resumen(_filas[i]) : null;
        Invalidate();
    }

    // ---- geometría ----

    private int Margen => Tema.Esc(this, 12);
    private int AltoCabecera => Tema.Esc(this, 36);
    private int AltoDisco => Tema.Esc(this, 44);
    private int AltoFila => Tema.Esc(this, 36);
    private Rectangle Tarjeta => new(Margen, Margen, Math.Max(0, Width - 2 * Margen), Math.Max(0, Height - Margen - Tema.Esc(this, 4)));
    private Rectangle ZonaFilas { get { var t = Tarjeta; return new Rectangle(t.X, t.Y + AltoCabecera, t.Width, Math.Max(0, t.Height - AltoCabecera)); } }

    private int AltoDe(Fila f) => f.Tipo == TipoFila.Disco ? AltoDisco : AltoFila;

    private (int Arriba, int Alto) Posicion(int indice)
    {
        int y = 0;
        for (int i = 0; i < indice; i++) y += AltoDe(_filas[i]);
        return (y, AltoDe(_filas[indice]));
    }

    private void Recalcular()
    {
        int total = _filas.Sum(AltoDe);
        _scroll.Ajustar(total, ZonaFilas.Height);
        _scroll.Zona = ZonaFilas;
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Recalcular(); }

    private int IndiceElegido()
    {
        if (_estado.Elegido is not { } r) return -1;
        for (int i = 0; i < _filas.Count; i++) if (_filas[i].Ref == r) return i;
        return -1;
    }

    private int FilaEn(Point p)
    {
        var z = ZonaFilas;
        if (!z.Contains(p)) return -1;
        int y = p.Y - z.Y + _scroll.Valor;
        for (int i = 0, acum = 0; i < _filas.Count; i++)
        {
            acum += AltoDe(_filas[i]);
            if (y < acum) return i;
        }
        return -1;
    }

    private float[] Columnas(int ancho)
    {
        float suma = Pesos.Sum();
        var x = new float[Pesos.Length + 1];
        for (int i = 0; i < Pesos.Length; i++) x[i + 1] = x[i] + ancho * Pesos[i] / suma;
        return x;
    }

    // ---- entrada ----

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_scroll.MouseMove(e)) return;
        var h = FilaEn(e.Location);
        if (h != _hover) { _hover = h; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (_hover != -1) { _hover = -1; Invalidate(); } }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (_scroll.MouseDown(e)) return;
        var i = FilaEn(e.Location);
        if (i >= 0 && e.Button == MouseButtons.Left) _estado.Seleccionar(_filas[i].Ref);
    }

    protected override void OnMouseUp(MouseEventArgs e) { _scroll.MouseUp(); base.OnMouseUp(e); }

    protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); _scroll.Rueda(e, AltoFila * 2); }

    protected override bool IsInputKey(Keys keyData) =>
        (keyData & ~Keys.Shift) is Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_filas.Count == 0) return;
        int i = IndiceElegido();
        int pagina = Math.Max(1, ZonaFilas.Height / AltoFila - 1);
        int n = e.KeyCode switch
        {
            Keys.Down => i + 1,
            Keys.Up => i < 0 ? 0 : i - 1,
            Keys.PageDown => i + pagina,
            Keys.PageUp => i - pagina,
            Keys.Home => 0,
            Keys.End => _filas.Count - 1,
            _ => int.MinValue,
        };
        if (n == int.MinValue) return;
        e.Handled = true;
        _estado.Seleccionar(_filas[Math.Clamp(n, 0, _filas.Count - 1)].Ref);
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    // ---- pintura ----

    private static string Resumen(Fila f) => f.Tipo switch
    {
        TipoFila.Disco => Descripciones.Disco(f.Disco),
        TipoFila.Particion => Descripciones.Nombre(f.Particion!) + ", " + Formato.Bytes(f.Capacidad),
        _ => Textos.T("ui.fila.sinasignar") + ", " + Formato.Bytes(f.Capacidad),
    };

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        Tema.Suavizar(g);
        var tarjeta = Tarjeta;
        if (tarjeta.Width <= 0 || tarjeta.Height <= 0) return;
        float radio = Tema.EscF(this, 10);
        Tema.Rellenar(g, tarjeta, radio, Tema.Superficie);

        // Filas, recortadas a la tarjeta
        var zona = ZonaFilas;
        using (var clip = Tema.Redondeado(tarjeta, radio))
        {
            var viejo = g.Clip;
            g.SetClip(clip);
            g.IntersectClip(zona);
            PintarFilas(g, zona);
            g.Clip = viejo;
        }

        // Cabecera
        var cab = new Rectangle(tarjeta.X, tarjeta.Y, tarjeta.Width, AltoCabecera);
        using (var clip = Tema.Redondeado(tarjeta, radio))
        {
            var viejo = g.Clip;
            g.SetClip(clip);
            g.IntersectClip(cab);
            using (var b = new SolidBrush(Tema.SuperficieSuave)) g.FillRectangle(b, cab);
            using (var p = new Pen(Tema.Borde)) g.DrawLine(p, cab.X, cab.Bottom - 1, cab.Right, cab.Bottom - 1);
            g.Clip = viejo;
        }
        PintarCabecera(g, cab);

        using (var pen = new Pen(Tema.Borde)) { using var path = Tema.Redondeado(new RectangleF(tarjeta.X + .5f, tarjeta.Y + .5f, tarjeta.Width - 1, tarjeta.Height - 1), radio); g.DrawPath(pen, path); }
        _scroll.Pintar(g);
    }

    private void PintarCabecera(Graphics g, Rectangle cab)
    {
        var x = Columnas(cab.Width - 2 * Tema.Esc(this, 14));
        int pad = Tema.Esc(this, 14), celda = Tema.Esc(this, 8);
        var fuente = Tema.Fuente(this, 12, FontStyle.Bold);
        for (int i = 0; i < Cabeceras.Length; i++)
        {
            var r = new Rectangle(cab.X + pad + (int)x[i] + (i == 0 ? Tema.Esc(this, 4) : 0), cab.Y, (int)(x[i + 1] - x[i]) - (i is >= 1 and <= 3 ? Tema.Esc(this, 28) : celda), cab.Height);
            Tema.Dibujar(g, Textos.T(Cabeceras[i]), fuente, r, Tema.TextoSuave, i is >= 1 and <= 3 ? TextFormatFlags.Right : TextFormatFlags.Left);
        }
    }

    private void PintarFilas(Graphics g, Rectangle zona)
    {
        int elegida = IndiceElegido();
        int y = zona.Y - _scroll.Valor;
        int pad = Tema.Esc(this, 14), celda = Tema.Esc(this, 8);
        var x = Columnas(zona.Width - 2 * pad);
        var normal = Tema.Fuente(this, 13);
        var negrita = Tema.Fuente(this, 13, FontStyle.Bold);
        var suave = Tema.Fuente(this, 13);
        var icono = Tema.FuenteIconos(this, 16);

        for (int i = 0; i < _filas.Count; i++)
        {
            var f = _filas[i];
            int alto = AltoDe(f);
            var fila = new Rectangle(zona.X, y, zona.Width, alto);
            y += alto;
            if (fila.Bottom < zona.Top || fila.Top > zona.Bottom) continue;

            bool esDisco = f.Tipo == TipoFila.Disco;
            if (esDisco) { using var b = new SolidBrush(Tema.SuperficieSuave); g.FillRectangle(b, fila); }
            if (i == elegida) Tema.Rellenar(g, new RectangleF(fila.X + 4, fila.Y + 2, fila.Width - 8, fila.Height - 4), Tema.EscF(this, 7), Tema.AcentoSeleccion);
            else if (i == _hover) Tema.Rellenar(g, new RectangleF(fila.X + 4, fila.Y + 2, fila.Width - 8, fila.Height - 4), Tema.EscF(this, 7), Tema.AcentoHover);
            if (esDisco && i > 0) { using var p = new Pen(Tema.Borde); g.DrawLine(p, fila.X, fila.Y, fila.Right, fila.Y); }

            if (esDisco)
            {
                Tema.Dibujar(g, Tema.GlifoDisco, icono, new Rectangle(fila.X + pad, fila.Y, Tema.Esc(this, 22), fila.Height), Tema.Acento, TextFormatFlags.HorizontalCenter);
                Tema.Dibujar(g, Descripciones.Disco(f.Disco), negrita, new Rectangle(fila.X + pad + Tema.Esc(this, 30), fila.Y, fila.Width - 2 * pad - Tema.Esc(this, 30), fila.Height), Tema.Texto);
            }
            else
            {
                string[] celdas;
                bool vacio = f.Tipo == TipoFila.SinAsignar;
                if (vacio)
                    celdas = new[] { Textos.T("ui.fila.sinasignar"), Formato.Bytes(f.Capacidad), "-", Formato.Bytes(f.Capacidad), "-", Textos.T("ui.fila.sinasignar") };
                else
                {
                    var p = f.Particion!;
                    celdas = new[] { Descripciones.Nombre(p), Formato.Bytes(f.Capacidad), Descripciones.Usado(p), Descripciones.Libre(p), Descripciones.Sistema(p), Descripciones.Tipo(p) };
                }
                for (int c = 0; c < celdas.Length; c++)
                {
                    int sangria = c == 0 ? Tema.Esc(this, 30) : 0;
                    var r = new Rectangle(fila.X + pad + (int)x[c] + sangria, fila.Y, (int)(x[c + 1] - x[c]) - (c is >= 1 and <= 3 ? Tema.Esc(this, 28) : celda) - sangria, fila.Height);
                    var color = vacio || celdas[c] == "-" ? Tema.TextoApagado : c == 0 ? Tema.Texto : Tema.TextoSuave;
                    Tema.Dibujar(g, celdas[c], c == 0 ? normal : suave, r, color, c is >= 1 and <= 3 ? TextFormatFlags.Right : TextFormatFlags.Left);
                }
            }

            if (i == elegida && Focused)
            {
                using var pen = new Pen(Tema.Acento, Math.Max(2f, Tema.EscF(this, 2)));
                using var path = Tema.Redondeado(new RectangleF(fila.X + 5, fila.Y + 3, fila.Width - 10, fila.Height - 6), Tema.EscF(this, 6));
                g.DrawPath(pen, path);
            }
        }
    }
}
