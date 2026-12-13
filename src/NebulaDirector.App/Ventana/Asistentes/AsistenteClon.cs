// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Ventana.Controles;
using NebulaDirector.Core.Contracts;
using LogLevel = NebulaDirector.Core.Contracts.LogLevel;

namespace NebulaDirector.App.Ventana.Asistentes;

/// <summary>Asistente de Clon de disco (lo que era la pestaña Clon).</summary>
internal sealed class AsistenteClon : AsistenteBase
{
    private readonly ComboBox _discoOrigen = new() { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right };
    private readonly ComboBox _discoDestino = new() { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right };
    private readonly ComboBox _convertir = new() { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right };
    private readonly BotonTema _refrescar;

    public AsistenteClon(Servicios servicios) : base(servicios, "tab.clon")
    {
        _refrescar = BotonContorno(Textos.T("btn.refrescar"), "", new Size(190, 34));
        var t = Rejilla.Nueva(4);
        t.Controls.Add(Rejilla.Etiqueta("clon.origen"), 0, 0); t.Controls.Add(_discoOrigen, 1, 0);
        t.Controls.Add(Rejilla.Etiqueta("clon.destino"), 0, 1); t.Controls.Add(_discoDestino, 1, 1);
        _convertir.Items.AddRange(new object[] { Textos.T("clon.conv.ninguna"), "MBR", "GPT" });
        _convertir.SelectedIndex = 0;
        t.Controls.Add(Rejilla.Etiqueta("clon.convertir"), 0, 2); t.Controls.Add(_convertir, 1, 2);
        _refrescar.Click += async (_, _) => await CargarDiscosAsync();
        t.Controls.Add(_refrescar, 1, 3);
        Montar(t);
        Shown += async (_, _) => await CargarDiscosAsync();
    }

    private async Task CargarDiscosAsync()
    {
        IReadOnlyList<DiskInfo> discos;
        try
        {
            _refrescar.Enabled = false;
            discos = await Task.Run(() => S.Discos.GetDisks());
        }
        catch (Exception ex)
        {
            discos = Array.Empty<DiskInfo>();
            Registrar(LogLevel.Error, Textos.T("error.cargadiscos", ex.Message));
        }
        finally { _refrescar.Enabled = true; }

        _discoOrigen.Items.Clear(); _discoDestino.Items.Clear();
        foreach (var d in discos)
        {
            var item = new ItemDisco(d);
            _discoOrigen.Items.Add(item);
            if (!d.IsBoot && !d.IsSystem) _discoDestino.Items.Add(item);   // el disco de arranque/sistema nunca es Destino
        }
        if (_discoOrigen.Items.Count > 0) _discoOrigen.SelectedIndex = 0;
        if (_discoDestino.Items.Count > 0) _discoDestino.SelectedIndex = 0;
    }

    private sealed record ItemDisco(DiskInfo Disco)
    {
        public override string ToString() => Operaciones.DescripcionDisco(Disco);
    }

    protected override async Task<Operacion?> PrepararAsync()
    {
        if (!Validar()) return null;
        ClonePlan plan;
        try
        {
            var o = ((ItemDisco)_discoOrigen.SelectedItem!).Disco.Number;
            var d = ((ItemDisco)_discoDestino.SelectedItem!).Disco.Number;
            PartitionStyleKind? conv = _convertir.SelectedIndex switch { 1 => PartitionStyleKind.Mbr, 2 => PartitionStyleKind.Gpt, _ => null };
            plan = await Task.Run(() => S.Clon.Plan(new CloneOptions(o, d, conv)));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return null;
        }
        return new Operacion(
            () => new[] { plan.Source.Number, plan.Destination.Number },
            () => Dialogos.ConfirmarClon(this, plan),
            (sink, ct) => S.Clon.RunAsync(plan, sink, ct));
    }

    private bool Validar()
    {
        if (_discoOrigen.SelectedItem is not ItemDisco o || _discoDestino.SelectedItem is not ItemDisco d)
        {
            MessageBox.Show(this, Textos.T("error.discos"), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        if (o.Disco.Number == d.Disco.Number)
        {
            MessageBox.Show(this, Textos.T("error.discos.iguales"), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        return true;
    }
}
