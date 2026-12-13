// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Estado;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Ventana.DialogosOp;

/// <summary>Cambiar o quitar la letra de unidad de una partición.</summary>
internal sealed class OpLetra : OpDisco
{
    private readonly PartitionRef _ref;
    private readonly ComboBox _letra;

    public OpLetra(Servicios s, DiskView disco, PartitionView p, IReadOnlyList<DiskView> todos)
        : base(s, "ui.op.letra.titulo", Textos.T("ui.op.letra.desc"), SubtituloParticion(disco, p), 360)
    {
        _ref = Pedidos.Ref(disco, p);
        char? actual = p.Info.DriveLetter is { Length: > 0 } l ? char.ToUpperInvariant(l[0]) : null;
        var letras = Letras.Libres(todos, actual);
        var items = new List<object> { Textos.T("ui.campo.sinletra") };
        items.AddRange(letras.Select(c => (object)(c + ":")));
        _letra = Combo(items, actual is { } a ? Math.Max(0, letras.ToList().IndexOf(a) + 1) : 0);
        var f = new Formulario();
        f.Fila(Textos.T("ui.campo.letra"), _letra);
        Montar(f);
    }

    protected override DiskOpRequest ArmarPedido() =>
        Pedidos.CambiarLetra(_ref, _letra.SelectedIndex > 0 ? _letra.SelectedItem!.ToString()![0] : null);
}
