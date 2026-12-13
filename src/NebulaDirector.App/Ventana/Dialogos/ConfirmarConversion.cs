// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Consola;
using NebulaDirector.App.Estado;
using NebulaDirector.App.Ventana.Controles;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Ventana.DialogosOp;

/// <summary>
/// El motor de Conversión lo pide justo antes de borrar el NTFS, cuando la copia ya se hizo y se verificó: resumen y palabra BORRAR + serie del disco.
/// Cancelar equivale a no confirmar: el motor revierte y la partición original queda intacta.
/// </summary>
internal sealed class ConfirmarConversion : Form
{
    private readonly TextBox _palabra = new() { Dock = DockStyle.Top, BorderStyle = BorderStyle.FixedSingle };
    private readonly TextBox _serie = new() { Dock = DockStyle.Top, BorderStyle = BorderStyle.FixedSingle };
    private readonly BotonTema _ok = new() { Primario = true, Size = new Size(150, 38), Disposicion = Disposicion.IconoIzquierda, Enabled = false };
    private readonly BotonTema _cancelar = new() { Contorno = true, Size = new Size(190, 38), Disposicion = Disposicion.IconoIzquierda };
    private readonly DiskInfo _disco;

    public string Palabra => _palabra.Text;
    public string Serie => _serie.Text.Trim();

    public ConfirmarConversion(ConversionPlan plan)
    {
        _disco = plan.Source.Disk;
        Text = Textos.T("ui.conv.confirma.titulo");
        Font = new Font(Tema.Familia, 9f);
        BackColor = Tema.Fondo; ForeColor = Tema.Texto;
        AutoScaleDimensions = new SizeF(96F, 96F); AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(600, 540);
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
        KeyPreview = true;
        AjusteVentana.Instalar(this);

        var titulo = new Label { Text = Text, Dock = DockStyle.Top, Height = 38, Font = new Font(Tema.Familia, 14f, FontStyle.Bold), TextAlign = ContentAlignment.BottomLeft };
        var resumen = new ListaPlan { Dock = DockStyle.Fill };
        resumen.Poner(new PlanVista(
            Textos.T("ui.conv.confirma.resumen", Formato.Bytes(plan.UsedBytes), plan.SourceLetter),
            new[] { Textos.T("ui.conv.confirma.paso1"), Textos.T("ui.conv.confirma.paso2", plan.SourceLetter) },
            new[] { Textos.T("ui.conv.confirma.aviso", plan.SourceLetter), Textos.T("ui.conv.confirma.cancelar") }, true));

        var etqSerie = Textos.T(SerieDestino.UsaUniqueId(_disco) ? "ui.dlg.serie.uid" : "ui.dlg.serie", _disco.Number, _disco.Model);
        var pedido = new Label { Text = Textos.T("ui.dlg.confirmar", Operaciones.PalabraConfirmacion), Dock = DockStyle.Top, Height = 24, ForeColor = ColoresEstado.Malo, TextAlign = ContentAlignment.BottomLeft };
        var pedidoSerie = new Label { Text = etqSerie, Dock = DockStyle.Top, Height = 24, ForeColor = ColoresEstado.Malo, TextAlign = ContentAlignment.BottomLeft };
        _palabra.AccessibleName = pedido.Text; _serie.AccessibleName = etqSerie;
        _ok.Text = Textos.T("ui.conv.confirma.borrar"); _cancelar.Text = Textos.T("ui.conv.confirma.revertir");
        _palabra.TextChanged += (_, _) => Validar(); _serie.TextChanged += (_, _) => Validar();
        _ok.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };
        _cancelar.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        CancelButton = null;

        var campos = new Panel { Dock = DockStyle.Bottom, Height = 124, BackColor = Tema.Fondo };
        campos.Controls.Add(_serie); campos.Controls.Add(pedidoSerie); campos.Controls.Add(_palabra); campos.Controls.Add(pedido);
        var pie = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 64, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(18, 12, 18, 0), BackColor = Tema.Superficie };
        pie.Controls.Add(_ok); pie.Controls.Add(_cancelar);
        var cuerpo = new Panel { Dock = DockStyle.Fill, Padding = new Padding(22, 14, 22, 8), BackColor = Tema.Fondo };
        cuerpo.Controls.Add(resumen); cuerpo.Controls.Add(campos); cuerpo.Controls.Add(titulo);
        Controls.Add(AjusteVentana.Desplazable(cuerpo, 540 - pie.Height)); Controls.Add(pie);
    }

    private void Validar() => _ok.Enabled = Confirmacion.Coincide(_palabra.Text, Operaciones.PalabraConfirmacion) && SerieDestino.Coincide(_disco, _serie.Text);
}
