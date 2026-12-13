// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Estado;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Ventana.DialogosOp;

/// <summary>Cambiar la etiqueta (nombre) del volumen de una partición.</summary>
internal sealed class OpEtiqueta : OpDisco
{
    private readonly PartitionRef _ref;
    private readonly string? _fs;
    private readonly TextBox _etiqueta;

    public OpEtiqueta(Servicios s, DiskView disco, PartitionView p)
        : base(s, "ui.op.etiqueta.titulo", Textos.T("ui.op.etiqueta.desc"), SubtituloParticion(disco, p), 340)
    {
        _ref = Pedidos.Ref(disco, p);
        _fs = p.Info.FileSystem;
        _etiqueta = Texto(OpcionesFormato.EtiquetaMax(_fs), p.Label);
        var f = new Formulario();
        f.Fila(Textos.T("ui.campo.etiqueta"), _etiqueta);
        Montar(f);
    }

    protected override DiskOpRequest ArmarPedido() => Pedidos.CambiarEtiqueta(_ref, _etiqueta.Text, _fs);
}
