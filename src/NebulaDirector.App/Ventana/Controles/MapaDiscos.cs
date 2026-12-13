// SPDX-License-Identifier: GPL-3.0-or-later
using System.Drawing.Drawing2D;
using NebulaDirector.App.Estado;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Ventana.Controles;

/// <summary>Mapa de discos: una tarjeta por disco a la izquierda y barras proporcionales por partición, con selección sincronizada con la tabla.</summary>
internal sealed class MapaDiscos : Control
{
    private sealed record Celda(Rectangle Rect, ElementoRef Ref, Segmento? Segmento);
    private sealed record FilaMapa(DiskView Disco, Rectangle Tarjeta, IReadOnlyList<Celda> Celdas);

    private readonly EstadoDiscos _estado;
    private readonly DesplazamientoVertical _scroll;
    private ElementoRef? _hover;

    public MapaDiscos(EstadoDiscos estado)
    {
        _estado = estado;
        _scroll = new DesplazamientoVertical(this);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        BackColor = Tema.Fondo;
        AccessibleRole = AccessibleRole.Graphic;
        AccessibleName = Textos.T("ui.mapa.titulo");
        _estado.Cambio += (_, _) => { Recalcular(); AsegurarVisible(); Invalidate(); };
        Recalcular();
    }

    // ---- geometría ----

    private int Margen => Tema.Esc(this, 12);
    private int AltoTitulo => Tema.Esc(this, 34);
    private int AltoFila => Tema.Esc(this, 80);
    private int Entre => Tema.Esc(this, 10);
    private int AnchoTarjeta => Tema.Esc(this, 172);
    private int Hueco => Tema.Esc(this, 4);

    private void Recalcular()
    {
        int n = _estado.Discos.Count;
        _scroll.Ajustar(n * (AltoFila + Entre), Math.Max(0, Height - AltoTitulo));
        _scroll.Zona = new Rectangle(0, AltoTitulo, Width, Math.Max(0, Height - AltoTitulo));
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Recalcular(); }

    private List<FilaMapa> Filas()
    {
        var res = new List<FilaMapa>();
        int y = AltoTitulo - _scroll.Valor;
        int x0 = Margen + AnchoTarjeta + Tema.Esc(this, 10);
        int ancho = Math.Max(0, Width - x0 - Margen - Tema.Esc(this, 10));
        foreach (var d in _estado.Discos.OrderBy(d => d.Disk.Number))
        {
            var tarjeta = new Rectangle(Margen, y, AnchoTarjeta, AltoFila);
            var segs = Estado.Filas.Segmentos(d);
            var celdas = new List<Celda>();
            if (segs.Count == 0)
                celdas.Add(new Celda(new Rectangle(x0, y, ancho, AltoFila), new ElementoRef(d.Disk.Number), null));
            else
            {
                double util = Math.Max(0, ancho - Hueco * (segs.Count - 1));
                var anchos = Reparto.Anchos(segs.Select(s => s.Length).ToList(), util, Tema.EscF(this, 104));
                double x = x0;
                for (int i = 0; i < segs.Count; i++)
                {
                    int w = (int)Math.Round(x + anchos[i]) - (int)Math.Round(x);
                    celdas.Add(new Celda(new Rectangle((int)Math.Round(x), y, w, AltoFila), segs[i].Ref, segs[i]));
                    x += anchos[i] + Hueco;
                }
            }
            res.Add(new FilaMapa(d, tarjeta, celdas));
            y += AltoFila + Entre;
        }
        return res;
    }

    private void AsegurarVisible()
    {
        if (_estado.Elegido is not { } r) return;
        int i = 0;
        foreach (var d in _estado.Discos.OrderBy(d => d.Disk.Number))
        {
            if (d.Disk.Number == r.Disco) { _scroll.AsegurarVisible(i * (AltoFila + Entre), i * (AltoFila + Entre) + AltoFila); return; }
            i++;
        }
    }

    // ---- entrada ----

    private ElementoRef? Buscar(Point p)
    {
        if (p.Y < AltoTitulo) return null;
        foreach (var f in Filas())
        {
            if (f.Tarjeta.Contains(p)) return new ElementoRef(f.Disco.Disk.Number);
            foreach (var c in f.Celdas) if (c.Rect.Contains(p)) return c.Ref;
        }
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_scroll.MouseMove(e)) return;
        var h = Buscar(e.Location);
        if (h != _hover) { _hover = h; Cursor = h is null ? Cursors.Default : Cursors.Hand; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (_hover is not null) { _hover = null; Invalidate(); } }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (_scroll.MouseDown(e)) return;
        if (e.Button == MouseButtons.Left && Buscar(e.Location) is { } r) _estado.Seleccionar(r);
    }

    protected override void OnMouseUp(MouseEventArgs e) { _scroll.MouseUp(); base.OnMouseUp(e); }

    protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); _scroll.Rueda(e, AltoFila); }

    protected override bool IsInputKey(Keys keyData) =>
        (keyData & ~Keys.Shift) is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is not (Keys.Left or Keys.Right or Keys.Up or Keys.Down)) return;
        var filas = Filas();
        if (filas.Count == 0) return;
        e.Handled = true;
        int fi = Math.Max(0, filas.FindIndex(f => f.Disco.Disk.Number == _estado.Elegido?.Disco));
        int ci = _estado.Elegido is { } r ? filas[fi].Celdas.ToList().FindIndex(c => c.Ref == r) : -1;
        if (_estado.Elegido is null) { _estado.Seleccionar(new ElementoRef(filas[0].Disco.Disk.Number)); return; }
        switch (e.KeyCode)
        {
            case Keys.Right: if (ci + 1 < filas[fi].Celdas.Count) _estado.Seleccionar(filas[fi].Celdas[ci + 1].Ref); break;
            case Keys.Left:
                if (ci > 0) _estado.Seleccionar(filas[fi].Celdas[ci - 1].Ref);
                else _estado.Seleccionar(new ElementoRef(filas[fi].Disco.Disk.Number));
                break;
            case Keys.Down: if (fi + 1 < filas.Count) _estado.Seleccionar(new ElementoRef(filas[fi + 1].Disco.Disk.Number)); break;
            case Keys.Up: if (fi > 0) _estado.Seleccionar(new ElementoRef(filas[fi - 1].Disco.Disk.Number)); break;
        }
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    // ---- pintura ----

    private static (Color Linea, Color Fondo, Color Relleno) Colores(Segmento s)
    {
        if (s.Particion is not { } p) return (Tema.Sistema, Tema.Superficie, Tema.Superficie);
        if (p.Kind == PartitionKind.Zfs || p.Marks.HasFlag(LayoutMarks.ZfsMember)) return (Tema.Zfs, Tema.ZfsClaro, Tema.ZfsRelleno);
        if (p.Kind is PartitionKind.Efi or PartitionKind.Msr or PartitionKind.Recovery or PartitionKind.System)
            return (Tema.Sistema, Tema.SistemaClaro, Tema.SistemaRelleno);
        return (Tema.Acento, Tema.DatosClaro, Tema.AcentoRelleno);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        Tema.Suavizar(g);
        using (var p = new Pen(Tema.Borde)) g.DrawLine(p, 0, 0, Width, 0);

        var viejo = g.Clip;
        g.SetClip(new Rectangle(0, AltoTitulo, Width, Math.Max(0, Height - AltoTitulo)));
        foreach (var f in Filas())
        {
            if (f.Tarjeta.Bottom < AltoTitulo || f.Tarjeta.Top > Height) continue;
            PintarTarjeta(g, f);
            foreach (var c in f.Celdas) PintarCelda(g, f.Disco, c);
        }
        g.Clip = viejo;

        if (_estado.Discos.Count == 0)
            Tema.Dibujar(g, Textos.T("ui.mapa.vacio"), Tema.Fuente(this, 13), new Rectangle(Margen, AltoTitulo, Width - 2 * Margen, AltoFila), Tema.TextoSuave);

        // Título (encima del contenido que se desplaza)
        using (var b = new SolidBrush(BackColor)) g.FillRectangle(b, 0, 1, Width, AltoTitulo - 1);
        Tema.Dibujar(g, Textos.T("ui.mapa.titulo"), Tema.Fuente(this, 13, FontStyle.Bold), new Rectangle(Margen, Tema.Esc(this, 4), Width - 2 * Margen, AltoTitulo - Tema.Esc(this, 6)), Tema.Texto);
        _scroll.Pintar(g);
    }

    private void PintarTarjeta(Graphics g, FilaMapa f)
    {
        bool elegido = _estado.Elegido == new ElementoRef(f.Disco.Disk.Number);
        var r = new RectangleF(f.Tarjeta.X + .5f, f.Tarjeta.Y + .5f, f.Tarjeta.Width - 1, f.Tarjeta.Height - 1);
        Tema.Rellenar(g, r, Tema.EscF(this, 10), elegido ? Tema.AcentoSeleccion : Tema.Superficie, elegido ? Tema.Acento : Tema.Borde, elegido ? Math.Max(2f, Tema.EscF(this, 2)) : 1f);
        int pad = Tema.Esc(this, 12);
        int icono = Tema.Esc(this, 34);
        Tema.Dibujar(g, Tema.GlifoDisco, Tema.FuenteIconos(this, 28), new Rectangle(f.Tarjeta.X + pad, f.Tarjeta.Y, icono, f.Tarjeta.Height), Tema.Acento, TextFormatFlags.HorizontalCenter);
        int x = f.Tarjeta.X + pad + icono + Tema.Esc(this, 6);
        int ancho = f.Tarjeta.Right - x - pad;
        int mitad = f.Tarjeta.Height / 2;
        Tema.Dibujar(g, Textos.T("ui.mapa.disco", f.Disco.Disk.Number), Tema.Fuente(this, 14, FontStyle.Bold), new Rectangle(x, f.Tarjeta.Y + mitad - Tema.Esc(this, 20), ancho, Tema.Esc(this, 22)), Tema.Texto);
        Tema.Dibujar(g, Descripciones.Estilo(f.Disco.Disk.Style), Tema.Fuente(this, 12), new Rectangle(x, f.Tarjeta.Y + mitad + Tema.Esc(this, 1), ancho, Tema.Esc(this, 18)), Tema.TextoSuave);
        Tema.Dibujar(g, Formato.Bytes(f.Disco.Disk.SizeBytes), Tema.Fuente(this, 12), new Rectangle(x, f.Tarjeta.Y + mitad + Tema.Esc(this, 18), ancho, Tema.Esc(this, 18)), Tema.TextoSuave);
        if (elegido && Focused) Foco(g, f.Tarjeta);
    }

    private void Foco(Graphics g, Rectangle r)
    {
        r.Inflate(Tema.Esc(this, 3), Tema.Esc(this, 3));
        using var pen = new Pen(Tema.Acento, Math.Max(1f, Tema.EscF(this, 1))) { DashStyle = DashStyle.Dot };
        using var path = Tema.Redondeado(r, Tema.EscF(this, 12));
        g.DrawPath(pen, path);
    }

    private void PintarCelda(Graphics g, DiskView disco, Celda c)
    {
        bool elegido = _estado.Elegido == c.Ref;
        bool hover = _hover == c.Ref && !elegido;
        var r = new RectangleF(c.Rect.X + .5f, c.Rect.Y + .5f, c.Rect.Width - 1, c.Rect.Height - 1);
        float radio = Tema.EscF(this, 8);

        if (c.Segmento is not { } s)
        {
            // Disco sin particiones ni hueco calculado (sin inicializar): barra vacía
            DibujarVacio(g, r, radio, elegido, hover, Textos.T(disco.Disk.Style == PartitionStyleKind.Raw ? "ui.mapa.sininicializar" : "ui.mapa.sinasignar"), Formato.Bytes(disco.Disk.SizeBytes));
            if (elegido && Focused) Foco(g, c.Rect);
            return;
        }

        if (s.Particion is not { } p)
        {
            DibujarVacio(g, r, radio, elegido, hover, Textos.T("ui.mapa.sinasignar"), Formato.Bytes(s.Length));
        }
        else
        {
            var (linea, fondo, relleno) = Colores(s);
            using var path = Tema.Redondeado(r, radio);
            using (var b = new SolidBrush(hover ? Tema.AcentoHover : fondo)) g.FillPath(b, path);
            if (p.UsedBytes is { } u && p.Info.Length > 0)
            {
                float frac = (float)Math.Clamp((double)u / p.Info.Length, 0, 1);
                var viejo = g.Clip;
                g.SetClip(path, CombineMode.Intersect);
                float alto = Tema.EscF(this, 8);
                using (var b = new SolidBrush(relleno)) g.FillRectangle(b, r.X, r.Bottom - alto, r.Width * frac, alto);
                g.Clip = viejo;
            }
            using (var pen = new Pen(elegido ? Tema.Acento : linea, elegido ? Math.Max(2f, Tema.EscF(this, 2)) : 1f)) g.DrawPath(pen, path);

            int pad = Tema.Esc(this, 10);
            int ancho = c.Rect.Width - 2 * pad;
            int alto1 = Tema.Esc(this, 20);
            int y = c.Rect.Y + Tema.Esc(this, 10);
            Tema.Dibujar(g, Descripciones.Nombre(p), Tema.Fuente(this, 13, FontStyle.Bold), new Rectangle(c.Rect.X + pad, y, ancho, alto1), Tema.Texto);
            var fs = string.IsNullOrEmpty(p.Info.FileSystem) ? Textos.T("ui.tipo." + p.Kind.ToString().ToLowerInvariant()) : p.Info.FileSystem!;
            Tema.Dibujar(g, $"{fs} · {Formato.Bytes(p.Info.Length)}", Tema.Fuente(this, 12), new Rectangle(c.Rect.X + pad, y + alto1, ancho, Tema.Esc(this, 18)), Tema.TextoSuave);
        }
        if (elegido && Focused) Foco(g, c.Rect);
    }

    private void DibujarVacio(Graphics g, RectangleF r, float radio, bool elegido, bool hover, string titulo, string tamano)
    {
        using var path = Tema.Redondeado(r, radio);
        using (var b = new SolidBrush(hover ? Tema.AcentoHover : Tema.Superficie)) g.FillPath(b, path);
        using (var pen = new Pen(elegido ? Tema.Acento : Tema.Sistema, elegido ? Math.Max(2f, Tema.EscF(this, 2)) : 1f)
               { DashStyle = elegido ? DashStyle.Solid : DashStyle.Dash }) g.DrawPath(pen, path);
        int pad = Tema.Esc(this, 10), y = (int)r.Y + Tema.Esc(this, 10);
        int ancho = (int)r.Width - 2 * pad;
        Tema.Dibujar(g, titulo, Tema.Fuente(this, 13, FontStyle.Bold), new Rectangle((int)r.X + pad, y, ancho, Tema.Esc(this, 20)), Tema.TextoSuave);
        Tema.Dibujar(g, tamano, Tema.Fuente(this, 12), new Rectangle((int)r.X + pad, y + Tema.Esc(this, 20), ancho, Tema.Esc(this, 18)), Tema.TextoApagado);
    }
}
