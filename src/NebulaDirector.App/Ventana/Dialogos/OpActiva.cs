// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Estado;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Ventana.DialogosOp;

/// <summary>Marcar una partición como activa (solo discos MBR): de ahí arranca el equipo.</summary>
internal sealed class OpActiva : OpDisco
{
    private readonly PartitionRef _ref;

    public OpActiva(Servicios s, DiskView disco, PartitionView p)
        : base(s, "ui.op.activa.titulo", Textos.T("ui.op.activa.desc"), SubtituloParticion(disco, p), 380)
    {
        _ref = Pedidos.Ref(disco, p);
        Montar(null);
    }

    protected override DiskOpRequest ArmarPedido() => Pedidos.Activa(_ref);
}
