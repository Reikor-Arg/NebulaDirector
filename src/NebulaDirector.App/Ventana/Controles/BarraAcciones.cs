// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Estado;

namespace NebulaDirector.App.Ventana.Controles;

/// <summary>Barra superior: acciones grandes (ícono + texto) a la izquierda y Donar y Acerca de a la derecha.</summary>
internal sealed class BarraAcciones : Panel
{
    public const string UrlDonar = "https://nebuladirector.com/#colaborar";
    public const string UrlWeb = "https://nebuladirector.com";
    public const string UrlSoporte = "https://nebuladirector.com/soporte/";
    public const string UrlCodigo = "https://github.com/Reikor-Arg/NebulaDirector";

    private readonly List<(BotonTema Boton, AccionBarra Accion)> _principales = new();
    private readonly List<BotonTema> _derecha = new();
    private readonly Dictionary<BotonTema, int> _anchoBase = new();   // el ancho pedido; el real se angosta si la ventana es chica

    /// <summary>Se pide una acción de la barra (el que escucha decide qué abre).</summary>
    public event Action<AccionBarra>? AccionPedida;

    /// <summary>Se pide un botón que agregó un addon (el valor es su id).</summary>
    public event Action<string>? AccionExternaPedida;

    public BarraAcciones()
    {
        AccessibleName = Textos.T("ui.barra.nombre");
        AccessibleRole = AccessibleRole.ToolBar;
        BackColor = Tema.Superficie;
        Height = 84;
        Dock = DockStyle.Top;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer, true);

        Agregar(AccionBarra.Copiar, "ui.barra.copiar", Tema.GlifoCopiar);
        Agregar(AccionBarra.Clonar, "ui.barra.clonar", Tema.GlifoClonar);
        Agregar(AccionBarra.Particiones, "ui.barra.particiones", Tema.GlifoParticiones);
        Agregar(AccionBarra.Salud, "ui.barra.salud", Tema.GlifoSalud);
        Agregar(AccionBarra.ZfsRaid, "ui.barra.zfsraid", Tema.GlifoZfsRaid);
        Agregar(AccionBarra.Superficie, "ui.barra.superficie", Tema.GlifoSuperficie);

        AgregarDerecha(AccionBarra.Donar, "ui.barra.donar", Tema.GlifoDonar);
        AgregarDerecha(AccionBarra.Acerca, "ui.barra.acerca", Tema.GlifoAcerca);
    }

    private BotonTema Nuevo(Action alPedir, string clave, string glifo, int ancho)
    {
        var b = new BotonTema { Text = Textos.T(clave), Glifo = glifo, Size = new Size(ancho, 68), BackColor = BackColor };
        b.Click += (_, _) => alPedir();
        Controls.Add(b);
        _anchoBase[b] = b.Width;
        return b;
    }

    private void Agregar(AccionBarra a, string clave, string glifo) => _principales.Add((Nuevo(() => AccionPedida?.Invoke(a), clave, glifo, 104), a));

    /// <summary>Suma un botón de un addon después de los propios (<paramref name="clave"/> es una clave de texto).</summary>
    public void AgregarExterna(string id, string clave, string glifo)
    {
        _principales.Add((Nuevo(() => AccionExternaPedida?.Invoke(id), clave, glifo, 104), default));
        PerformLayout();
    }

    private void AgregarDerecha(AccionBarra a, string clave, string glifo) => _derecha.Add(Nuevo(() => AccionPedida?.Invoke(a), clave, glifo, a == AccionBarra.Acerca ? 120 : 92));

    private int Base(BotonTema b) => Tema.Esc(this, _anchoBase[b]);

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int margen = Tema.Esc(this, 16), sep = Tema.Esc(this, 4);
        // Si todos los botones juntos no entran, se angostan parejo (con un piso) en vez de pisarse o cortarse.
        int necesario = 2 * margen + Tema.Esc(this, 20) + _principales.Sum(p => Base(p.Boton) + sep) + _derecha.Sum(b => Base(b) + sep);
        double f = necesario <= Width ? 1.0 : Math.Max(0.6, (double)(Width - 2 * margen - Tema.Esc(this, 20)) / (necesario - 2 * margen - Tema.Esc(this, 20)));
        int Ancho(BotonTema b) => (int)(Base(b) * f);
        int x = margen;
        foreach (var (b, _) in _principales)
        {
            b.SetBounds(x, (Height - b.Height) / 2, Ancho(b), b.Height);
            x += Ancho(b) + sep;
        }
        int r = Width - margen;
        for (int i = _derecha.Count - 1; i >= 0; i--)
        {
            var b = _derecha[i];
            r -= Ancho(b);
            b.SetBounds(r, (Height - b.Height) / 2, Ancho(b), b.Height);
            r -= sep;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Tema.Borde);
        e.Graphics.DrawLine(pen, 0, Height - 1, Width, Height - 1);
        // Separador fino entre las acciones y los enlaces de la derecha
        if (_derecha.Count > 0)
        {
            int x = _derecha[0].Left - Tema.Esc(this, 10);
            using var p2 = new Pen(Tema.BordeSuave);
            e.Graphics.DrawLine(p2, x, Tema.Esc(this, 18), x, Height - Tema.Esc(this, 18));
        }
    }
}

internal enum AccionBarra { Copiar, Clonar, Particiones, Salud, ZfsRaid, Superficie, Donar, Acerca }
