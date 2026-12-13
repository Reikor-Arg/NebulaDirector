// SPDX-License-Identifier: GPL-3.0-or-later
namespace NebulaDirector.App.Ventana.Controles;

/// <summary>Desplazamiento vertical propio (rueda, arrastre del pulgar y teclado) con un pulgar fino dentro del control.</summary>
internal sealed class DesplazamientoVertical
{
    private readonly Control _dueno;
    private int _inicioArrastre, _valorInicio;
    private bool _arrastrando;

    public DesplazamientoVertical(Control dueno) => _dueno = dueno;

    public int Valor { get; private set; }
    public int Contenido { get; private set; }
    public int Ventana { get; private set; }
    public int Maximo => Math.Max(0, Contenido - Ventana);
    public bool Visible => Maximo > 0;

    /// <summary>Zona del control donde se pinta y donde se mueve el pulgar (en coordenadas del control).</summary>
    public Rectangle Zona { get; set; }

    public void Ajustar(int contenido, int ventana)
    {
        Contenido = contenido; Ventana = ventana;
        Valor = Math.Clamp(Valor, 0, Maximo);
    }

    public bool IrA(int valor)
    {
        valor = Math.Clamp(valor, 0, Maximo);
        if (valor == Valor) return false;
        Valor = valor;
        _dueno.Invalidate();
        return true;
    }

    public void Rueda(MouseEventArgs e, int paso) => IrA(Valor - Math.Sign(e.Delta) * paso);

    public void AsegurarVisible(int arriba, int abajo)
    {
        if (arriba < Valor) IrA(arriba);
        else if (abajo > Valor + Ventana) IrA(abajo - Ventana);
    }

    private Rectangle Pulgar()
    {
        int ancho = Tema.Esc(_dueno, 6);
        int alto = Math.Max(Tema.Esc(_dueno, 28), (int)((long)Zona.Height * Ventana / Math.Max(1, Contenido)));
        int y = Zona.Top + (Maximo == 0 ? 0 : (int)((long)(Zona.Height - alto) * Valor / Maximo));
        return new Rectangle(Zona.Right - ancho - Tema.Esc(_dueno, 3), y, ancho, alto);
    }

    public void Pintar(Graphics g)
    {
        if (!Visible) return;
        var p = Pulgar();
        Tema.Rellenar(g, p, p.Width / 2f, _arrastrando ? Tema.Sistema : Tema.SistemaRelleno);
    }

    public bool MouseDown(MouseEventArgs e)
    {
        if (!Visible || e.Button != MouseButtons.Left) return false;
        var p = Pulgar();
        p.Inflate(Tema.Esc(_dueno, 4), 0);
        if (!p.Contains(e.Location)) return false;
        _arrastrando = true; _inicioArrastre = e.Y; _valorInicio = Valor;
        _dueno.Capture = true;
        _dueno.Invalidate();
        return true;
    }

    public bool MouseMove(MouseEventArgs e)
    {
        if (!_arrastrando) return false;
        int recorrido = Math.Max(1, Zona.Height - Pulgar().Height);
        IrA(_valorInicio + (int)((long)(e.Y - _inicioArrastre) * Maximo / recorrido));
        return true;
    }

    public bool MouseUp()
    {
        if (!_arrastrando) return false;
        _arrastrando = false; _dueno.Capture = false; _dueno.Invalidate();
        return true;
    }
}
