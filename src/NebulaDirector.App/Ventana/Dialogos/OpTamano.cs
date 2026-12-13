// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Estado;
using NebulaDirector.App.Ventana.Controles;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Ventana.DialogosOp;

/// <summary>
/// Cambiar el tamaño de una partición. Los límites los da Windows (GetSupportedSize), que se lee en otro hilo al abrir:
/// hasta que llegan, el diálogo no deja continuar.
/// </summary>
internal sealed class OpTamano : OpDisco
{
    private const long MiB = RangoTamano.MiB;
    private readonly DiskView _disco;
    private readonly PartitionView _part;
    private readonly PartitionRef _ref;
    private readonly BarraTamano _barra = new();
    private readonly NumericUpDown _numero = new() { ThousandsSeparator = true, Enabled = false };
    private readonly Label _tamanoTexto = new() { AutoSize = true, ForeColor = Tema.Acento };
    private readonly Label _estado = new() { AutoSize = false, Height = 36, ForeColor = Tema.TextoSuave };
    private RangoTamano _rango;
    private bool _sincronizando;
    private bool _listo;

    public OpTamano(Servicios s, DiskView disco, PartitionView p)
        : base(s, "ui.op.tamano.titulo", Textos.T("ui.op.tamano.desc"), SubtituloParticion(disco, p), 520)
    {
        _disco = disco; _part = p; _ref = Pedidos.Ref(disco, p);
        _barra.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _barra.AccessibleName = Textos.T("ui.campo.tamano");
        _barra.Enabled = false;
        _barra.ValorCambiado += (_, _) => { if (_sincronizando) return; _sincronizando = true; _numero.Value = _barra.ValorMiB; _sincronizando = false; ActualizarTexto(); };
        _numero.ValueChanged += (_, _) => { if (_sincronizando) return; _sincronizando = true; _barra.ValorMiB = (long)_numero.Value; _sincronizando = false; ActualizarTexto(); };

        var f = new Formulario();
        f.Ancha(_barra);
        var fila = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
        _numero.Width = 130; _tamanoTexto.Margin = new Padding(10, 5, 0, 0);
        fila.Controls.Add(_numero); fila.Controls.Add(_tamanoTexto);
        f.Fila(Textos.T("ui.campo.tamano"), fila);
        f.Fila(Textos.T("ui.campo.tamano.actual"), new Label { Text = Formato.Bytes(p.Info.Length), AutoSize = true });
        f.Ancha(_estado);
        Montar(f);
        _estado.Text = Textos.T("ui.op.tamano.leyendo");
        Shown += async (_, _) => await CargarLimitesAsync();
    }

    private async Task CargarLimitesAsync()
    {
        try
        {
            var leer = S.TamanoSoportado ?? throw new InvalidOperationException(Textos.T("ui.op.sinservicio"));
            var (min, max) = await Task.Run(() => leer(_ref));
            Aplicar(RangoTamano.DeSoportado(min, Math.Max(max, _part.Info.Length)));
        }
        catch (Exception e) { if (!IsDisposed) _estado.Text = Textos.T("ui.op.tamano.error", e.Message); }
    }

    /// <summary>Con los límites ya leídos (también lo usan las pruebas y capturas).</summary>
    internal void Aplicar(RangoTamano rango)
    {
        _rango = rango;
        _numero.Minimum = Math.Max(1, rango.MinMiB); _numero.Maximum = Math.Max(_numero.Minimum, rango.MaxMiB);
        long actual = _part.Info.Length / MiB;
        _barra.Configurar(_disco.Disk.SizeBytes / MiB, _part.Info.Offset / MiB,
            _disco.Partitions.Where(x => x.Info.Number != _part.Info.Number).Select(x => new TramoMini(x.Info.Offset / MiB, x.Info.Length / MiB, false)).ToList(),
            rango, actual);
        _sincronizando = true; _numero.Value = _barra.ValorMiB; _sincronizando = false;
        _barra.Enabled = _numero.Enabled = rango.Valido;
        _listo = rango.Valido;
        ActualizarTexto();
        _estado.Text = Textos.T(rango.Valido ? "ui.op.tamano.limites" : "ui.val.sinrango", Formato.Bytes(rango.MinMiB * MiB), Formato.Bytes(rango.MaxMiB * MiB));
    }

    private void ActualizarTexto() => _tamanoTexto.Text = Formato.Bytes(_barra.ValorMiB * MiB);

    protected override DiskOpRequest ArmarPedido()
    {
        if (!_listo) throw new ValidacionOp(Textos.T("ui.op.tamano.leyendo"));
        return Pedidos.Redimensionar(_ref, _barra.ValorMiB, _rango);
    }
}
