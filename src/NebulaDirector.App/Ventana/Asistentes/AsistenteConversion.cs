// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Estado;
using NebulaDirector.App.Ventana.Controles;
using NebulaDirector.App.Ventana.DialogosOp;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Native;

namespace NebulaDirector.App.Ventana.Asistentes;

/// <summary>
/// Asistente de Conversión en el mismo disco: partición NTFS -> destino (ZFS con lz4 o Dev Drive) -> plan con pasos, espacio y limitaciones
/// -> palabra BORRAR -> progreso por fases (barra general y fase actual) -> informe.
/// </summary>
internal sealed class AsistenteConversion : DialogoOp
{
    private sealed record ItemDestino(ConversionTarget Destino)
    {
        public override string ToString() => Textos.T("ui.conv.destino." + Destino.ToString().ToLowerInvariant());
    }

    private readonly IReadOnlyList<DiskView> _discos;
    private readonly ListaElegible _lista = new() { Multiple = false, Height = 250 };
    private readonly ComboBox _destino = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Label _nota = new() { AutoSize = false, Height = 58, ForeColor = Tema.TextoSuave };
    private readonly Label _noDisponible = new() { AutoSize = false, Height = 36, ForeColor = ColoresEstado.Malo };
    private readonly ComboBox _pendiente = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly List<ConversionPlan> _pendientes = new();

    public AsistenteConversion(Servicios servicios, IReadOnlyList<DiskView> discos, PartitionRef? elegida = null)
        : base(servicios, "ui.conv.titulo", Textos.T("ui.conv.desc"), null, 640)
    {
        ClientSize = new Size(680, 640);
        _discos = discos;
        if (servicios.ZfsSoportado) _destino.Items.Add(new ItemDestino(ConversionTarget.Zfs));
        if (WindowsEdition.DevDriveAvailable()) _destino.Items.Add(new ItemDestino(ConversionTarget.DevDrive));
        if (_destino.Items.Count > 0) _destino.SelectedIndex = 0;
        _destino.SelectedIndexChanged += (_, _) => ActualizarNota();

        _lista.AccessibleName = Textos.T("ui.conv.lista.nombre");
        _lista.TextoVacio = Textos.T("ui.conv.vacio");
        var candidatos = ReglasConversion.Candidatos(discos);
        string? marcar = candidatos.FirstOrDefault(c => c.Habilitado && elegida is not null && c.Disco.Number == elegida.Disk.Number && c.Particion?.Number == elegida.Number)?.Clave;
        _lista.Poner(candidatos, marcar is null ? Array.Empty<string>() : new[] { marcar });

        bool hay = servicios.Conversion is not null;
        if (hay) { try { _pendientes.AddRange(OperacionConversion.Pendientes(servicios.Conversion!)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
        _pendiente.Items.Add(Textos.T("ui.conv.pend.ninguna"));
        foreach (var p in _pendientes) _pendiente.Items.Add(Textos.T("ui.conv.pend.item", p.Source.Disk.Number, p.Source.Number, p.SourceLetter, Textos.T("ui.conv.destino." + p.Target.ToString().ToLowerInvariant())));
        _pendiente.SelectedIndex = 0;
        _noDisponible.Text = hay ? "" : Textos.T("ui.conv.nodisponible");
        _noDisponible.Visible = !hay;

        var f = new Formulario();
        if (!hay) f.Ancha(_noDisponible);
        _lista.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _lista.Margin = new Padding(0, 4, 0, 6);
        f.Ancha(_lista);
        if (_pendientes.Count > 0) f.Fila(Textos.T("ui.conv.campo.pendiente"), _pendiente);
        f.Fila(Textos.T("ui.conv.campo.destino"), _destino);
        f.Ancha(_nota);
        Montar(f);
        ActualizarNota();
    }

    /// <summary>Cancelar antes de borrar la partición original revierte todo; después ya no se revierte y queda para retomar con el diario.</summary>
    protected override string TextoCancelar => Textos.T("ui.dlg.cancelar.conversion");

    private ConversionTarget Destino => ((ItemDestino)_destino.SelectedItem!).Destino;

    private void ActualizarNota()
    {
        _nota.Text = Textos.T("ui.conv.nota." + Destino.ToString().ToLowerInvariant());
        _nota.AccessibleName = _nota.Text;
    }

    protected override IOperacionUi Armar()
    {
        var conv = S.Conversion ?? throw new ValidacionOp(Textos.T("ui.conv.nodisponible"));
        if (_pendiente.SelectedIndex > 0)
        {
            var pend = _pendientes[_pendiente.SelectedIndex - 1];
            if (pend.Target == ConversionTarget.Zfs) InstalacionZfs.Asegurar(this, S);
            return new OperacionConversion(conv, S.Informes, pend, PreguntarBorrado);
        }
        if (_lista.Elegidos.Count != 1) throw new ValidacionOp(Textos.T("ui.conv.val.elegir"));
        var c = _lista.Elegidos[0];
        var vista = _discos.First(d => d.Disk.Number == c.Disco.Number);
        if (ReglasConversion.ErrorDestino(Destino, c.Particion!, c.Disco.Style) is { } clave)
            throw new ValidacionOp(Textos.T(clave, Formato.Bytes(ReglasConversion.DevDriveMinBytes)));
        if (Destino == ConversionTarget.Zfs) InstalacionZfs.Asegurar(this, S);
        var pv = vista.Partitions.First(p => p.Info.Number == c.Particion!.Number);
        return new OperacionConversion(conv, S.Informes, Pedidos.Ref(vista, pv), Destino, PreguntarBorrado);
    }

    /// <summary>Lo llama el motor desde su hilo, después de copiar y verificar; el diálogo se abre en el hilo de la UI y el motor espera.</summary>
    private Task<(string Palabra, string Serie)?> PreguntarBorrado(ConversionPlan plan)
    {
        try
        {
            if (IsDisposed) return Task.FromResult<(string Palabra, string Serie)?>(null);
            var r = (Respuesta)Invoke(new Func<Respuesta>(() =>
            {
                using var d = new ConfirmarConversion(plan);
                return d.ShowDialog(this) == DialogResult.OK ? new Respuesta(d.Palabra, d.Serie) : new Respuesta(null, null);
            }));
            return Task.FromResult<(string Palabra, string Serie)?>(r.Palabra is null ? null : (r.Palabra, r.Serie!));
        }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { return Task.FromResult<(string Palabra, string Serie)?>(null); }
    }

    private sealed record Respuesta(string? Palabra, string? Serie);

    internal ListaElegible Lista => _lista;
}
