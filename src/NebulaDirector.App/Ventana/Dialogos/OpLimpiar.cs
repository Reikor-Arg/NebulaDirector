// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Estado;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Ventana.DialogosOp;

/// <summary>Borrar todo el disco: elimina la tabla y todas las particiones. El plan pide la palabra de confirmación.</summary>
internal sealed class OpLimpiar : OpDisco
{
    private readonly DiskInfo _disco;

    public OpLimpiar(Servicios s, DiskView disco)
        : base(s, "ui.op.limpiar.titulo", Textos.T("ui.op.limpiar.desc"), SubtituloDisco(disco), 420)
    {
        _disco = disco.Disk;
        Montar(null);
    }

    protected override DiskOpRequest ArmarPedido() => Pedidos.Limpiar(_disco);
}
