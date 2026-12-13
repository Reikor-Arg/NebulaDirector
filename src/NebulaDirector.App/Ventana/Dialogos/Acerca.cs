// SPDX-License-Identifier: GPL-3.0-or-later
using System.Reflection;
using NebulaDirector.App.Ventana.Controles;

namespace NebulaDirector.App.Ventana.DialogosOp;

/// <summary>Ventana "Acerca de": versión, licencia (GPL v3) y enlaces a la web, al soporte y al código fuente.</summary>
internal static class Acerca
{
    public static Form Crear(Action<string> abrirEnlace)
    {
        var f = new Form
        {
            Text = Textos.T("ui.acerca.titulo"), Font = new Font(Tema.Familia, 9f), BackColor = Tema.Fondo, ForeColor = Tema.Texto,
            AutoScaleDimensions = new SizeF(96F, 96F), AutoScaleMode = AutoScaleMode.Dpi, ClientSize = new Size(480, 260),
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
            KeyPreview = true,
        };
        AjusteVentana.Instalar(f);
        var version = (typeof(Acerca).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "1.0.0").Split('+')[0];
        var titulo = new Label { Text = "Nebula Director", Dock = DockStyle.Top, Height = 40, Font = new Font(Tema.Familia, 14f, FontStyle.Bold), TextAlign = ContentAlignment.BottomLeft };
        var texto = new Label
        {
            Text = Textos.T("ui.acerca.version", version) + "\n\n" + Textos.T("ui.acerca.copyright", DateTime.Now.Year),
            Dock = DockStyle.Top, Height = 90, ForeColor = Tema.TextoSuave, Padding = new Padding(0, 10, 0, 0),
        };
        var web = Enlace(Textos.T("ui.acerca.web"), BarraAcciones.UrlWeb, abrirEnlace);
        var soporte = Enlace(Textos.T("ui.acerca.soporte"), BarraAcciones.UrlSoporte, abrirEnlace);
        var codigo = Enlace(Textos.T("ui.acerca.codigo"), BarraAcciones.UrlCodigo, abrirEnlace);
        var cerrar = new BotonTema { Text = Textos.T("ui.dlg.cerrar"), Primario = true, Size = new Size(120, 38), Disposicion = Disposicion.IconoIzquierda };
        cerrar.Click += (_, _) => f.Close();
        var pie = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 56, FlowDirection = FlowDirection.RightToLeft, BackColor = Tema.Fondo };
        pie.Controls.Add(cerrar);
        var enlaces = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 30, BackColor = Tema.Fondo };
        enlaces.Controls.Add(web); enlaces.Controls.Add(soporte); enlaces.Controls.Add(codigo);
        var cuerpo = new Panel { Dock = DockStyle.Fill, Padding = new Padding(24, 18, 24, 8), BackColor = Tema.Fondo };
        cuerpo.Controls.Add(enlaces); cuerpo.Controls.Add(texto); cuerpo.Controls.Add(titulo);
        f.Controls.Add(cuerpo); f.Controls.Add(pie);
        f.KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) f.Close(); };
        return f;
    }

    private static LinkLabel Enlace(string texto, string url, Action<string> abrir)
    {
        var l = new LinkLabel { Text = texto, AutoSize = true, Margin = new Padding(0, 0, 24, 0) };
        l.LinkClicked += (_, _) => abrir(url);
        return l;
    }
}
