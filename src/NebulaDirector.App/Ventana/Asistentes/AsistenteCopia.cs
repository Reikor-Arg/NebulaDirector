// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Ventana.Asistentes;

/// <summary>Asistente de Copia con Verificación (lo que era la pestaña Copia).</summary>
internal sealed class AsistenteCopia : AsistenteBase
{
    private readonly SelectorRuta _origen = new();
    private readonly SelectorRuta _destino = new();
    private readonly ComboBox _conflictos = new() { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right };
    private readonly CheckBox _instantanea = new() { Checked = true, AutoSize = true };

    public AsistenteCopia(Servicios servicios) : base(servicios, "tab.copia")
    {
        var t = Rejilla.Nueva(4);
        t.Controls.Add(Rejilla.Etiqueta("origen"), 0, 0); t.Controls.Add(_origen, 1, 0);
        t.Controls.Add(Rejilla.Etiqueta("destino"), 0, 1); t.Controls.Add(_destino, 1, 1);
        _conflictos.Items.AddRange(new object[] { Textos.T("copia.conf.preguntar"), Textos.T("copia.conf.auto") });
        _conflictos.SelectedIndex = 0;
        t.Controls.Add(Rejilla.Etiqueta("copia.conflictos"), 0, 2); t.Controls.Add(_conflictos, 1, 2);
        _instantanea.Text = Textos.T("copia.instantanea");
        t.Controls.Add(_instantanea, 1, 3);
        Montar(t);
    }

    protected override Task<Operacion?> PrepararAsync()
    {
        if (!Validar()) return Task.FromResult<Operacion?>(null);
        string origen = _origen.Ruta, destino = _destino.Ruta;
        var opciones = new CopyOptions(origen, destino, _conflictos.SelectedIndex == 0 ? ConflictMode.Ask : ConflictMode.Automatic, _instantanea.Checked);
        return Task.FromResult<Operacion?>(new Operacion(
            () => Operaciones.DiscosDeRutas(S, origen, destino),
            () => true,
            (sink, ct) => S.Copia.RunAsync(opciones, new ResolverVentana(this), sink, ct)));
    }

    private bool Validar()
    {
        string o = _origen.Ruta, d = _destino.Ruta;
        if (!Directory.Exists(o) || !Directory.Exists(d))
        {
            MessageBox.Show(this, Textos.T("error.rutas"), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        if (string.Equals(Path.GetFullPath(o).TrimEnd('\\'), Path.GetFullPath(d).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, Textos.T("error.iguales"), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        return true;
    }
}

/// <summary>Rejilla de dos columnas (etiqueta + campo) que comparten los asistentes.</summary>
internal static class Rejilla
{
    public static TableLayoutPanel Nueva(int filas)
    {
        var t = new TableLayoutPanel { ColumnCount = 2, RowCount = filas, AutoSize = true, Padding = new Padding(0, 0, 0, 8) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < filas; i++) t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        return t;
    }

    public static Label Etiqueta(string clave) =>
        new() { Text = Textos.T(clave), AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 12, 8) };
}
