// SPDX-License-Identifier: GPL-3.0-or-later
namespace NebulaDirector.App.Ventana;

/// <summary>Selector de carpeta o unidad: lista editable con las unidades + botón Carpeta...</summary>
internal sealed class SelectorRuta : TableLayoutPanel
{
    private readonly ComboBox _combo = new() { Anchor = AnchorStyles.Left | AnchorStyles.Right, DropDownStyle = ComboBoxStyle.DropDown };
    private readonly Button _boton = new() { AutoSize = true, MinimumSize = new Size(100, 27), Anchor = AnchorStyles.Left };

    public SelectorRuta()
    {
        ColumnCount = 2; RowCount = 1;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Anchor = AnchorStyles.Left | AnchorStyles.Right; AutoSize = true; Margin = new Padding(3);
        _boton.Text = Textos.T("btn.carpeta");
        _boton.Click += (_, _) =>
        {
            using var d = new FolderBrowserDialog { InitialDirectory = _combo.Text, UseDescriptionForTitle = false };
            if (d.ShowDialog(FindForm()) == DialogResult.OK) _combo.Text = d.SelectedPath;
        };
        Controls.Add(_combo, 0, 0);
        Controls.Add(_boton, 1, 0);
        try
        {
            foreach (var u in DriveInfo.GetDrives()) _combo.Items.Add(u.Name);
        }
        catch { /* sin lista de unidades: se escribe a mano */ }
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Ruta => _combo.Text.Trim();
}
