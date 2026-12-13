// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Estado;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Ventana.DialogosOp;

/// <summary>Formatear una partición: sistema de archivos, etiqueta, rápido o completo, y Dev Drive / integridad cuando el volumen lo admite.</summary>
internal sealed class OpFormatear : OpDisco
{
    private readonly PartitionRef _ref;
    private readonly long _largo;
    private readonly ComboBox _fs;
    private readonly TextBox _etiqueta;
    private readonly CheckBox _rapido = new() { Text = Textos.T("ui.campo.rapido"), Checked = true, AutoSize = true };
    private readonly CheckBox _devDrive = new() { Text = Textos.T("ui.campo.devdrive"), AutoSize = true };
    private readonly CheckBox _integridad = new() { Text = Textos.T("ui.campo.integridad"), AutoSize = true };
    private readonly Label _nota = new() { AutoSize = false, Height = 40, ForeColor = Tema.TextoSuave };

    public OpFormatear(Servicios s, DiskView disco, PartitionView p)
        : base(s, "ui.op.formatear.titulo", Textos.T("ui.op.formatear.desc"), SubtituloParticion(disco, p), 540)
    {
        _ref = Pedidos.Ref(disco, p);
        _largo = p.Info.Length;
        int actual = Math.Max(0, OpcionesFormato.Todos.ToList().FindIndex(f => string.Equals(OpcionesFormato.Nombre(f), p.Info.FileSystem, StringComparison.OrdinalIgnoreCase)));
        _fs = Combo(OpcionesFormato.Todos.Select(f => (object)OpcionesFormato.Nombre(f)), actual);
        _etiqueta = Texto(32, p.Label);
        _fs.SelectedIndexChanged += (_, _) => AlCambiarFs();

        var f = new Formulario();
        f.Fila(Textos.T("ui.campo.fs"), _fs);
        f.Fila(Textos.T("ui.campo.etiqueta"), _etiqueta);
        f.Ancha(_rapido); f.Ancha(_devDrive); f.Ancha(_integridad); f.Ancha(_nota);
        Montar(f);
        AlCambiarFs();
    }

    private VolumeFileSystem Fs => OpcionesFormato.Todos[Math.Max(0, _fs.SelectedIndex)];

    private void AlCambiarFs()
    {
        _etiqueta.MaxLength = OpcionesFormato.EtiquetaMax(Fs);
        _devDrive.Enabled = OpcionesFormato.DevDriveDisponible(Fs, _largo);
        _integridad.Enabled = OpcionesFormato.IntegridadDisponible(Fs);
        if (!_devDrive.Enabled) _devDrive.Checked = false;
        if (!_integridad.Enabled) _integridad.Checked = false;
        _nota.Text = Fs == VolumeFileSystem.ReFS ? Textos.T("ui.campo.nota.refs", Formato.Bytes(OpcionesFormato.DevDriveMinBytes)) : "";
    }

    protected override DiskOpRequest ArmarPedido() =>
        Pedidos.Formatear(_ref, _largo, Fs, _etiqueta.Text, _rapido.Checked, _devDrive.Checked, _integridad.Checked);
}
