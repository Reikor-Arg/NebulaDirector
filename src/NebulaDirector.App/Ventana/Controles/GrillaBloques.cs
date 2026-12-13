// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Estado;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Ventana.Controles;

/// <summary>Mapa de la superficie en celdas cuadradas: pendiente, leído, lento o ilegible. Cada celda resume varios bloques.</summary>
internal sealed class GrillaBloques : Control
{
    private SurfaceBlockState[] _celdas = Array.Empty<SurfaceBlockState>();

    public GrillaBloques()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Tema.Fondo;
        AccessibleRole = AccessibleRole.Graphic;
        AccessibleName = Textos.T("ui.sup.grilla");
        TabStop = false;
    }

    private int Lado => Tema.Esc(this, 14);
    private int Hueco => Tema.Esc(this, 2);
    private Rectangle Zona => new(Tema.Esc(this, 12), Tema.Esc(this, 12), Math.Max(1, Width - Tema.Esc(this, 24)), Math.Max(1, Height - Tema.Esc(this, 24)));

    /// <summary>Cuántas celdas entran ahora en el control.</summary>
    public int Capacidad { get { var (c, f) = GrillaSuperficie.Dimensiones(Zona.Width, Zona.Height, Lado, Hueco); return c * f; } }

    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public SurfaceBlockState[] Celdas
    {
        get => _celdas;
        set { _celdas = value; Invalidate(); }
    }

    /// <summary>Resume un mapa de cualquier tamaño en las celdas que entran.</summary>
    public void Poner(IReadOnlyList<SurfaceBlockState> bloques) => Celdas = GrillaSuperficie.Agregar(bloques, Capacidad);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        Tema.Suavizar(g);
        Tema.Rellenar(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Tema.EscF(this, 12), Tema.Superficie, Tema.Borde);
        var z = Zona;
        var (cols, filas) = GrillaSuperficie.Dimensiones(z.Width, z.Height, Lado, Hueco);
        int total = _celdas.Length > 0 ? Math.Min(cols * filas, _celdas.Length) : cols * filas, paso = Lado + Hueco;
        // El bloque sobrante se reparte a los costados para que la grilla quede centrada.
        int x0 = z.X + (z.Width - (cols * paso - Hueco)) / 2;
        var radio = Tema.EscF(this, 3);
        for (int i = 0; i < total; i++)
        {
            var estado = i < _celdas.Length ? _celdas[i] : SurfaceBlockState.Pending;
            var r = new RectangleF(x0 + (i % cols) * paso, z.Y + (i / cols) * paso, Lado, Lado);
            if (r.Bottom > z.Bottom + 1) break;
            Tema.Rellenar(g, r, radio, ColoresEstado.Bloque(estado));
        }
    }
}
