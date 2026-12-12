using DiskSavior.App.Estado;

namespace DiskSavior.App.Ventana.Controles;

/// <summary>Barra superior: acciones grandes (ícono + texto) a la izquierda y Donar / Estrella en GitHub a la derecha.</summary>
internal sealed class BarraAcciones : Panel
{
    public const string UrlDonar = "https://github.com/sponsors/Reikor-Arg";
    public const string UrlEstrella = "https://github.com/Reikor-Arg/DiskSavior";

    private readonly List<(BotonTema Boton, AccionBarra Accion)> _principales = new();
    private readonly List<BotonTema> _derecha = new();

    /// <summary>Se pide una acción de la barra (el que escucha decide qué abre).</summary>
    public event Action<AccionBarra>? AccionPedida;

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
        AgregarDerecha(AccionBarra.Estrella, "ui.barra.estrella", Tema.GlifoEstrella);
    }

    private BotonTema Nuevo(AccionBarra a, string clave, string glifo, int ancho)
    {
        var b = new BotonTema { Text = Textos.T(clave), Glifo = glifo, Size = new Size(ancho, 68), BackColor = BackColor };
        b.Click += (_, _) => AccionPedida?.Invoke(a);
        Controls.Add(b);
        return b;
    }

    private void Agregar(AccionBarra a, string clave, string glifo) => _principales.Add((Nuevo(a, clave, glifo, 104), a));

    private void AgregarDerecha(AccionBarra a, string clave, string glifo) => _derecha.Add(Nuevo(a, clave, glifo, a == AccionBarra.Estrella ? 136 : 92));

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int margen = Tema.Esc(this, 16), sep = Tema.Esc(this, 4);
        int x = margen;
        foreach (var (b, _) in _principales)
        {
            b.SetBounds(x, (Height - b.Height) / 2, b.Width, b.Height);
            x += b.Width + sep;
        }
        int r = Width - margen;
        for (int i = _derecha.Count - 1; i >= 0; i--)
        {
            var b = _derecha[i];
            r -= b.Width;
            b.SetBounds(r, (Height - b.Height) / 2, b.Width, b.Height);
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

internal enum AccionBarra { Copiar, Clonar, Particiones, Salud, ZfsRaid, Superficie, Donar, Estrella }
