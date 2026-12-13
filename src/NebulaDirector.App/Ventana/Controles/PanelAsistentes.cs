// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Estado;

namespace NebulaDirector.App.Ventana.Controles;

/// <summary>Panel izquierdo: secciones plegables (Asistentes, Disco, Partición) con las operaciones que admite la selección.</summary>
internal sealed class PanelAsistentes : Panel
{
    private sealed class Seccion
    {
        public required GrupoAccion Grupo;
        public required CabeceraSeccion Cabecera;
        public readonly List<(AccionId? Id, BotonTema Boton)> Items = new();
        public bool Abierta = true;
    }

    private readonly List<Seccion> _secciones = new();
    private readonly ToolTip _ayuda = new() { InitialDelay = 400, ShowAlways = true };

    public event Action<AccionId, string>? AccionPedida;

    /// <summary>Se pide una acción que agregó un addon (el valor es su id).</summary>
    public event Action<string>? AccionExternaPedida;

    public PanelAsistentes()
    {
        AccessibleName = Textos.T("ui.panel.nombre");
        AccessibleRole = AccessibleRole.Pane;
        BackColor = Tema.Superficie;
        AutoScroll = true;
        Padding = new Padding(0, 8, 0, 8);
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer, true);

        Crear(GrupoAccion.Asistentes, "ui.seccion.asistentes", new (AccionId, string, string)[]
        {
            (AccionId.AsistenteCopia, "ui.accion.copia", Tema.GlifoCopiar),
            (AccionId.AsistenteClon, "ui.accion.clon", Tema.GlifoClonar),
            (AccionId.AsistenteZfs, "ui.accion.zfs", Tema.GlifoZfsRaid),
            (AccionId.AsistenteAchicarWindows, "achicar.accion.asistente", ""),
        });
        Crear(GrupoAccion.Disco, "ui.seccion.disco", new (AccionId, string, string)[]
        {
            (AccionId.DiscoInicializar, "ui.accion.disco.inicializar", ""),
            (AccionId.DiscoConvertirEstilo, "ui.accion.disco.estilo", ""),
            (AccionId.DiscoLimpiar, "ui.accion.disco.limpiar", ""),
            (AccionId.DiscoSalud, "ui.accion.disco.salud", Tema.GlifoSalud),
            (AccionId.DiscoSuperficie, "ui.accion.disco.superficie", Tema.GlifoSuperficie),
        });
        Crear(GrupoAccion.Particion, "ui.seccion.particion", new (AccionId, string, string)[]
        {
            (AccionId.ParticionCrear, "ui.accion.part.crear", ""),
            (AccionId.ParticionBorrar, "ui.accion.part.borrar", ""),
            (AccionId.ParticionFormatear, "ui.accion.part.formatear", ""),
            (AccionId.ParticionLetra, "ui.accion.part.letra", ""),
            (AccionId.ParticionEtiqueta, "ui.accion.part.etiqueta", ""),
            (AccionId.ParticionRedimensionar, "ui.accion.part.tamano", ""),
            (AccionId.ParticionAchicarWindows, "achicar.accion.particion", ""),
            (AccionId.ParticionActiva, "ui.accion.part.activa", ""),
            (AccionId.ParticionVerificar, "ui.accion.part.verificar", ""),
        });
    }

    private void Crear(GrupoAccion grupo, string claveTitulo, (AccionId Id, string Clave, string Glifo)[] items)
    {
        var s = new Seccion { Grupo = grupo, Cabecera = new CabeceraSeccion { Text = Textos.T(claveTitulo) } };
        s.Cabecera.Click += (_, _) => { s.Abierta = !s.Abierta; s.Cabecera.Abierta = s.Abierta; PerformLayout(); Invalidate(true); };
        Controls.Add(s.Cabecera);
        foreach (var (id, clave, glifo) in items)
        {
            var b = new BotonTema { Text = Textos.T(clave), Glifo = glifo, Disposicion = Disposicion.IconoIzquierda, Height = 32 };
            var ident = id;
            b.Click += (_, _) => AccionPedida?.Invoke(ident, b.Text);
            Controls.Add(b);
            s.Items.Add((id, b));
        }
        _secciones.Add(s);
    }

    /// <summary>Suma una acción de un addon al final de los asistentes (siempre habilitada: elige sus propios discos).</summary>
    public void AgregarExterna(string id, string clave, string glifo)
    {
        var s = _secciones.First(x => x.Grupo == GrupoAccion.Asistentes);
        var b = new BotonTema { Text = Textos.T(clave), Glifo = glifo, Disposicion = Disposicion.IconoIzquierda, Height = 32 };
        b.Click += (_, _) => AccionExternaPedida?.Invoke(id);
        Controls.Add(b);
        s.Items.Add((null, b));
        PerformLayout();
    }

    /// <summary>Habilita o deshabilita cada operación según la selección y deja el motivo como ayuda.</summary>
    public void Actualizar(IReadOnlyList<Accion> acciones)
    {
        foreach (var a in acciones)
        {
            var b = _secciones.SelectMany(s => s.Items).First(i => i.Id == a.Id).Boton;
            b.Enabled = a.Habilitada;
            var motivo = a.NoDisponible is { } m ? Textos.T("ui.motivo." + m.ToString().ToLowerInvariant()) : null;
            _ayuda.SetToolTip(b, motivo ?? "");
            b.AccessibleDescription = motivo;
        }
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int ancho = ClientSize.Width - Padding.Horizontal;
        int x = Padding.Left, y = Padding.Top + AutoScrollPosition.Y;
        int margen = Tema.Esc(this, 8);
        int cab = Tema.Esc(this, 34), fila = Tema.Esc(this, 32), hueco = Tema.Esc(this, 1), entre = Tema.Esc(this, 6);
        foreach (var s in _secciones)
        {
            s.Cabecera.SetBounds(x + margen, y, ancho - 2 * margen, cab);
            y += cab + hueco;
            foreach (var (_, b) in s.Items)
            {
                b.Visible = s.Abierta;
                if (!s.Abierta) continue;
                b.SetBounds(x + margen, y, ancho - 2 * margen, fila);
                y += fila + hueco;
            }
            y += entre;
        }
        AutoScrollMinSize = new Size(0, y - AutoScrollPosition.Y + Padding.Bottom);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Tema.Borde);
        e.Graphics.DrawLine(pen, Width - 1, 0, Width - 1, Height);
    }
}

/// <summary>Título de sección plegable: chevron + texto en versalitas suaves.</summary>
internal sealed class CabeceraSeccion : Control
{
    private bool _hover;

    public CabeceraSeccion()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardClick, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.PushButton;
    }

    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Abierta { get; set; } = true;

    protected override void OnMouseEnter(EventArgs e) { _hover = true; base.OnMouseEnter(e); Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; base.OnMouseLeave(e); Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Enter or Keys.Space || base.IsInputKey(keyData);
    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Enter or Keys.Space) { e.Handled = true; OnClick(EventArgs.Empty); }
        base.OnKeyUp(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Tema.Superficie);
        Tema.Suavizar(g);
        if (_hover) Tema.Rellenar(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Tema.EscF(this, 8), Tema.SuperficieSuave);
        int pad = Tema.Esc(this, 12), ic = Tema.Esc(this, 16);
        Tema.Dibujar(g, Abierta ? Tema.GlifoChevronAbajo : Tema.GlifoChevronDerecha, Tema.FuenteIconos(this, 11),
                   new Rectangle(pad, 0, ic, Height), Tema.TextoSuave, TextFormatFlags.HorizontalCenter);
        Tema.Dibujar(g, Text, Tema.Fuente(this, 12.5f, FontStyle.Bold), new Rectangle(pad + ic + Tema.Esc(this, 6), 0, Width - pad - ic, Height), Tema.TextoSuave);
        if (Focused)
        {
            using var pen = new Pen(Tema.Acento, Math.Max(2f, Tema.EscF(this, 2)));
            using var path = Tema.Redondeado(new RectangleF(1.5f, 1.5f, Width - 3.5f, Height - 3.5f), Tema.EscF(this, 8));
            g.DrawPath(pen, path);
        }
    }
}
