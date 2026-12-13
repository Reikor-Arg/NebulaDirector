// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Estado;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Ventana.DialogosOp;

/// <summary>Inicializar un disco nuevo (sin tabla de particiones) como GPT o MBR.</summary>
internal sealed class OpInicializar : OpDisco
{
    private readonly DiskInfo _disco;
    private readonly RadioButton _gpt = new() { Text = Textos.T("ui.op.inicializar.gpt"), Checked = true, AutoSize = true };
    private readonly RadioButton _mbr = new() { Text = Textos.T("ui.op.inicializar.mbr"), AutoSize = true };

    public OpInicializar(Servicios s, DiskView disco)
        : base(s, "ui.op.inicializar.titulo", Textos.T("ui.op.inicializar.desc"), SubtituloDisco(disco), 400)
    {
        _disco = disco.Disk;
        var f = new Formulario();
        _gpt.Margin = new Padding(0, 6, 0, 6); _mbr.Margin = new Padding(0, 6, 0, 6);
        f.Ancha(_gpt); f.Ancha(_mbr);
        Montar(f);
    }

    protected override DiskOpRequest ArmarPedido() => Pedidos.Inicializar(_disco, _mbr.Checked ? PartitionStyleKind.Mbr : PartitionStyleKind.Gpt);
}
