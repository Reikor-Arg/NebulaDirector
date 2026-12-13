// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Estado;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Ventana.DialogosOp;

/// <summary>Eliminar una partición (borra lo que tenga). No tiene campos: el plan muestra qué se pierde y pide la palabra.</summary>
internal sealed class OpEliminar : OpDisco
{
    private readonly PartitionRef _ref;

    public OpEliminar(Servicios s, DiskView disco, PartitionView p)
        : base(s, "ui.op.eliminar.titulo", Textos.T("ui.op.eliminar.desc"), SubtituloParticion(disco, p), 440)
    {
        _ref = Pedidos.Ref(disco, p);
        Montar(null);
    }

    protected override DiskOpRequest ArmarPedido() => Pedidos.Eliminar(_ref);
}
