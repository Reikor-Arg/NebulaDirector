// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Estado;
using NebulaDirector.App.Ventana.Controles;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Ventana.DialogosOp;

/// <summary>Crear una partición en un espacio sin asignar: tamaño (deslizador y número), sistema de archivos, etiqueta y letra.</summary>
internal sealed class OpCrear : OpDisco
{
    private const long MiB = RangoTamano.MiB;
    private readonly DiskView _disco;
    private readonly UnallocatedSpace _libre;
    private readonly RangoTamano _rango;
    private readonly BarraTamano _barra = new();
    private readonly NumericUpDown _numero = new() { ThousandsSeparator = true };
    private readonly Label _tamanoTexto = new() { AutoSize = true, ForeColor = Tema.Acento };
    private readonly ComboBox _fs;
    private readonly TextBox _etiqueta = Texto(32);
    private readonly ComboBox _letra;
    private bool _sincronizando;

    public OpCrear(Servicios s, DiskView disco, UnallocatedSpace libre, IReadOnlyList<DiskView> todos)
        : base(s, "ui.op.crear.titulo", Textos.T("ui.op.crear.desc"), SubtituloDisco(disco), 560)
    {
        _disco = disco; _libre = libre; _rango = RangoTamano.DeHueco(libre);
        var items = new List<object> { Textos.T("ui.campo.sinformato") };
        items.AddRange(OpcionesFormato.Todos.Select(OpcionesFormato.Nombre));
        _fs = Combo(items, 1);
        var letras = Letras.Libres(todos);
        var itemsLetra = new List<object> { Textos.T("ui.campo.sinletra") };
        itemsLetra.AddRange(letras.Select(l => (object)(l + ":")));
        _letra = Combo(itemsLetra, letras.Count > 0 ? 1 : 0);

        _barra.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _barra.AccessibleName = Textos.T("ui.campo.tamano");
        _barra.Configurar(disco.Disk.SizeBytes / MiB, libre.Offset / MiB,
            disco.Partitions.Select(p => new TramoMini(p.Info.Offset / MiB, p.Info.Length / MiB, false)).ToList(), _rango, _rango.MaxMiB);
        _numero.Minimum = _rango.MinMiB; _numero.Maximum = Math.Max(_rango.MinMiB, _rango.MaxMiB); _numero.Value = _rango.MaxMiB;
        _barra.ValorCambiado += (_, _) => { if (_sincronizando) return; _sincronizando = true; _numero.Value = _barra.ValorMiB; _sincronizando = false; ActualizarTexto(); };
        _numero.ValueChanged += (_, _) => { if (_sincronizando) return; _sincronizando = true; _barra.ValorMiB = (long)_numero.Value; _sincronizando = false; ActualizarTexto(); };
        _fs.SelectedIndexChanged += (_, _) => AlCambiarFs();

        var f = new Formulario();
        f.Ancha(_barra);
        var fila = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
        _numero.Width = 130;
        fila.Controls.Add(_numero); fila.Controls.Add(_tamanoTexto);
        _tamanoTexto.Margin = new Padding(10, 5, 0, 0);
        f.Fila(Textos.T("ui.campo.tamano"), fila);
        f.Fila(Textos.T("ui.campo.fs"), _fs);
        f.Fila(Textos.T("ui.campo.etiqueta"), _etiqueta);
        f.Fila(Textos.T("ui.campo.letra"), _letra);
        Montar(f);
        ActualizarTexto();
        AlCambiarFs();
    }

    private void ActualizarTexto() => _tamanoTexto.Text = Formato.Bytes(_barra.ValorMiB * MiB);

    private VolumeFileSystem? Fs => _fs.SelectedIndex <= 0 ? null : OpcionesFormato.Todos[_fs.SelectedIndex - 1];

    private void AlCambiarFs()
    {
        _letra.Enabled = Fs is not null;
        _etiqueta.MaxLength = OpcionesFormato.EtiquetaMax(Fs);
    }

    protected override DiskOpRequest ArmarPedido()
    {
        char? letra = _letra.SelectedIndex > 0 ? _letra.SelectedItem!.ToString()![0] : null;
        return Pedidos.Crear(_disco.Disk, _libre, _barra.ValorMiB, Fs, _etiqueta.Text, letra);
    }
}
