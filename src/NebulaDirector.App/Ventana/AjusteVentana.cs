// SPDX-License-Identifier: GPL-3.0-or-later
namespace NebulaDirector.App.Ventana;

/// <summary>
/// Que ninguna ventana quede más grande que el área de trabajo del monitor (sin barra de tareas): la principal, los diálogos y los asistentes.
/// El contenido que no entra se desplaza con scroll vertical; los botones quedan fijos abajo, fuera del scroll.
/// </summary>
internal static class AjusteVentana
{
    /// <summary>
    /// Tamaño y posición de una ventana: lo preferido, pero nunca más grande que <paramref name="area"/>, y centrada en ella.
    /// El mínimo también se recorta, para que la ventana siempre se pueda ver entera.
    /// </summary>
    internal static (Rectangle Limites, Size Minimo) Ajustar(Size preferido, Size minimo, Rectangle area)
    {
        var tam = new Size(Math.Min(preferido.Width, area.Width), Math.Min(preferido.Height, area.Height));
        var min = new Size(Math.Min(minimo.Width, tam.Width), Math.Min(minimo.Height, tam.Height));
        var pos = new Point(area.X + (area.Width - tam.Width) / 2, area.Y + (area.Height - tam.Height) / 2);
        return (new Rectangle(pos, tam), min);
    }

    /// <summary>Ajusta el tamaño actual de la ventana (exterior) y su mínimo al área, y la centra en ella.</summary>
    internal static void Aplicar(Form f, Rectangle area)
    {
        var (limites, min) = Ajustar(f.Size, f.MinimumSize, area);
        f.MinimumSize = min;
        f.Bounds = limites;
    }

    /// <summary>El área de trabajo del monitor de la ventana dueña (o la activa, o la del cursor).</summary>
    internal static Rectangle AreaDe(Form f)
    {
        var duenio = f.Owner ?? Form.ActiveForm;
        var pantalla = duenio is { IsDisposed: false, Visible: true } && duenio != f ? Screen.FromControl(duenio) : Screen.FromPoint(Cursor.Position);
        return pantalla.WorkingArea;
    }

    /// <summary>Al abrirse (evento Load) la ventana se ajusta y se centra en el monitor de su dueña. Se llama en el constructor.</summary>
    internal static void Instalar(Form f)
    {
        f.StartPosition = FormStartPosition.Manual;
        f.Load += (_, _) => Aplicar(f, AreaDe(f));
    }

    /// <summary>
    /// Hace que <paramref name="cuerpo"/> se desplace en vertical si la ventana queda más baja que <paramref name="altoPreferido"/>:
    /// sus hijos acoplados ocupan siempre al menos ese alto.
    /// </summary>
    internal static void ConScroll(ScrollableControl cuerpo, int altoPreferido)
    {
        cuerpo.AutoScroll = true;
        cuerpo.AutoScrollMinSize = new Size(0, altoPreferido);
    }

    /// <summary>
    /// Mete <paramref name="interior"/> (el panel con su relleno y sus controles acoplados) en un contenedor que se desplaza en vertical.
    /// El relleno va en el interior: un contenedor con scroll y relleno propio agranda el área desplazable y deja controles fuera de la vista.
    /// </summary>
    internal static Panel Desplazable(Panel interior, int altoPreferido)
    {
        var host = new Panel { Dock = DockStyle.Fill, BackColor = interior.BackColor };
        interior.Dock = DockStyle.Fill;
        host.Controls.Add(interior);
        ConScroll(host, altoPreferido);
        return host;
    }
}
