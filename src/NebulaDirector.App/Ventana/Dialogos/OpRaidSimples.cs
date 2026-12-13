// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Estado;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Zfs;

namespace NebulaDirector.App.Ventana.DialogosOp;

/// <summary>Diálogo sin campos para una operación ya armada (instalar OpenZFS, scrub, exportar, destruir, borrar un Espacio).</summary>
internal sealed class OpOperacion : DialogoOp
{
    private readonly IOperacionUi _op;

    public OpOperacion(Servicios s, string tituloClave, string descripcion, string? subtitulo, IOperacionUi op, int alto = 520)
        : base(s, tituloClave, descripcion, subtitulo, alto)
    {
        _op = op;
        Montar(null);
    }

    protected override IOperacionUi Armar() => _op;
}

/// <summary>Importar un pool ZFS que está exportado: busca los pools disponibles (puede tardar) y deja elegir uno.</summary>
internal sealed class OpZfsImportar : DialogoOp
{
    private readonly ComboBox _pool = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Label _estado = new() { AutoSize = true, ForeColor = Tema.TextoSuave };
    private IReadOnlyList<ZpoolImportable> _hallados = Array.Empty<ZpoolImportable>();

    public OpZfsImportar(Servicios s) : base(s, "ui.zfs.importar.titulo", Textos.T("ui.zfs.importar.desc"), null, 400)
    {
        var f = new Formulario();
        f.Fila(Textos.T("ui.zfs.campo.pool"), _pool);
        f.Ancha(_estado);
        _pool.Enabled = false;
        _estado.Text = Textos.T("ui.zfs.importar.buscando");
        Montar(f);
        Shown += async (_, _) => await BuscarAsync();
    }

    private async Task BuscarAsync()
    {
        try
        {
            var buscar = S.ZfsImportables ?? throw new InvalidOperationException(Textos.T("ui.zfs.nodisponible"));
            _hallados = await Task.Run(buscar);
            if (IsDisposed) return;
            _pool.Items.Clear();
            foreach (var p in _hallados) _pool.Items.Add(Textos.T("ui.zfs.importar.item", p.Name, p.State, string.Join(", ", p.Vdevs)));
            _pool.Enabled = _hallados.Count > 0;
            if (_hallados.Count > 0) _pool.SelectedIndex = 0;
            _estado.Text = Textos.T(_hallados.Count > 0 ? "ui.zfs.importar.hallados" : "ui.zfs.importar.ninguno", _hallados.Count);
        }
        catch (Exception e) when (!IsDisposed) { _estado.Text = Textos.T("error.generico", e.Message); }
    }

    protected override IOperacionUi Armar()
    {
        if (_pool.SelectedIndex < 0 || _pool.SelectedIndex >= _hallados.Count) throw new ValidacionOp(Textos.T("ui.zfs.importar.ninguno", 0));
        return new OperacionZfsPool(S.Zfs ?? throw new ValidacionOp(Textos.T("ui.zfs.nodisponible")), AccionPoolZfs.Importar, _hallados[_pool.SelectedIndex].Name);
    }
}

/// <summary>Garantiza que OpenZFS esté instalado antes de elegir ZFS: la primera vez explica y ofrece instalarlo.</summary>
internal static class InstalacionZfs
{
    /// <summary>True si ya está listo. Si falta, abre el diálogo de instalación; si no queda listo lanza <see cref="ValidacionOp"/> con el motivo.</summary>
    public static void Asegurar(IWin32Window padre, Servicios s)
    {
        var inst = s.ZfsInstalador ?? throw new ValidacionOp(Textos.T("ui.zfs.nodisponible"));
        var estado = inst.GetState();
        if (estado == ZfsInstallState.NotInstalled)
        {
            using var d = Instalador(s, inst);
            d.ShowDialog(padre);
            estado = inst.GetState();
        }
        if (estado == ZfsInstallState.NeedsReboot) throw new ValidacionOp(Textos.T("ui.zfs.reinicio"));
        if (estado != ZfsInstallState.Installed) throw new ValidacionOp(Textos.T("ui.zfs.noinstalado"));
    }

    public static DialogoOp Instalador(Servicios s, IZfsInstaller inst) =>
        new OpOperacion(s, "ui.zfs.instalar.titulo", Textos.T("ui.zfs.instalar.desc"), null, new OperacionZfsInstalar(inst), 560);
}
