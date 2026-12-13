// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Estado;
using NebulaDirector.App.Ventana.Controles;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Ventana.DialogosOp;

/// <summary>Convertir un disco entre MBR y GPT. El planificador solo lo permite en un disco vacío (o MBR a GPT en el de sistema).</summary>
internal sealed class OpConvertir : OpDisco
{
    private readonly DiskInfo _disco;

    public OpConvertir(Servicios s, DiskView disco)
        : base(s, "ui.op.convertir.titulo",
               Textos.T("ui.op.convertir.desc", Descripciones.Estilo(disco.Disk.Style),
                        Descripciones.Estilo(disco.Disk.Style == PartitionStyleKind.Mbr ? PartitionStyleKind.Gpt : PartitionStyleKind.Mbr)),
               SubtituloDisco(disco), 360)
    {
        _disco = disco.Disk;
        Montar(null);
    }

    protected override DiskOpRequest ArmarPedido() => Pedidos.Convertir(_disco);
}
