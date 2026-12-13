// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Estado;
using NebulaDirector.App.Ventana.Controles;
using NebulaDirector.App.Ventana.DialogosOp;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Native;
using NebulaDirector.Core.Raid;
using NebulaDirector.Core.Zfs;

namespace NebulaDirector.App.Ventana.Asistentes;

/// <summary>
/// Asistente de RAID: tipo (ZFS, Espacio de almacenamiento o disco dinámico) -> miembros válidos -> plan con capacidad y avisos
/// -> palabra BORRAR -> progreso -> resultado. Los pasos de plan, confirmación y progreso los pone <see cref="DialogoOp"/>.
/// </summary>
internal sealed class AsistenteRaid : DialogoOp
{
    private sealed record ItemTipo(TipoRaid Tipo)
    {
        public override string ToString() => Textos.T("ui.raid.tipo." + Tipo.ToString().ToLowerInvariant());
    }

    private readonly IReadOnlyList<DiskView> _discos;
    private readonly WindowsEditionKind _edicion;
    private readonly ComboBox _tipo = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _nombre = new() { MaxLength = SpacePlanner.MaxNameLength, BorderStyle = BorderStyle.FixedSingle };
    private readonly ComboBox _letra = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ListaElegible _lista = new() { Height = 300 };
    private readonly Label _resumen = new() { AutoSize = false, Height = 40, ForeColor = Tema.TextoSuave };
    private readonly Label _notaHome = new() { AutoSize = false, Height = 40, ForeColor = ColoresEstado.Precaucion };
    private string _nombreAutomatico = "";
    private bool _cargando;

    public AsistenteRaid(Servicios servicios, IReadOnlyList<DiskView> discos, TipoRaid inicial = TipoRaid.ZfsMirror)
        : base(servicios, "ui.raid.titulo", Textos.T("ui.raid.desc"), null, 700)
    {
        ClientSize = new Size(680, 700);
        _discos = discos;
        _edicion = servicios.Edicion?.Invoke() ?? WindowsEditionKind.Other;
        bool dinamicos = servicios.Dinamicos?.Supported(_edicion) ?? true;
        foreach (var t in ReglasRaid.Tipos(dinamicos, dinamicos && WindowsEdition.IsServer(_edicion), servicios.ZfsSoportado)) _tipo.Items.Add(new ItemTipo(t));
        _tipo.SelectedIndex = Math.Max(0, _tipo.Items.Cast<ItemTipo>().ToList().FindIndex(i => i.Tipo == inicial));

        var libres = Letras.Libres(discos);
        _letra.Items.Add(Textos.T("ui.campo.sinletra"));
        foreach (var l in libres) _letra.Items.Add(l + ":");
        _letra.SelectedIndex = 0;

        _lista.AccessibleName = Textos.T("ui.raid.lista.nombre");
        _lista.SeleccionCambiada += (_, _) => ActualizarResumen();
        _tipo.SelectedIndexChanged += (_, _) => AlCambiarTipo();
        _notaHome.Text = dinamicos ? "" : Textos.T("ui.raid.nota.home");
        _notaHome.Visible = !dinamicos;

        var f = new Formulario();
        f.Fila(Textos.T("ui.raid.campo.tipo"), _tipo);
        f.Fila(Textos.T("ui.raid.campo.nombre"), _nombre);
        f.Fila(Textos.T("ui.campo.letra"), _letra);
        _lista.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _lista.Margin = new Padding(0, 6, 0, 4);
        f.Ancha(_lista);
        f.Ancha(_resumen);
        if (!dinamicos) f.Ancha(_notaHome);
        Montar(f);
        AlCambiarTipo();
    }

    private TipoRaid Tipo => ((ItemTipo)_tipo.SelectedItem!).Tipo;

    /// <summary>Cambia el tipo: recarga los candidatos de su familia, ajusta el nombre y la letra, y conserva lo tildado si sigue valiendo.</summary>
    private void AlCambiarTipo()
    {
        if (_cargando) return;
        _cargando = true;
        var fam = ReglasRaid.Familia(Tipo);
        if (_nombre.Text.Length == 0 || _nombre.Text == _nombreAutomatico)
            _nombre.Text = _nombreAutomatico = Textos.T(fam == FamiliaRaid.Zfs ? "ui.raid.nombre.zfs" : "ui.raid.nombre.espacio");
        _nombre.Enabled = fam != FamiliaRaid.Dinamico;
        if (fam == FamiliaRaid.Dinamico) _nombre.Text = "";
        _letra.Enabled = fam != FamiliaRaid.Dinamico;
        _lista.Multiple = true;
        _lista.TextoVacio = Textos.T(fam == FamiliaRaid.Zfs ? "ui.raid.vacio.zfs" : "ui.raid.vacio.discos");
        _lista.Poner(ReglasRaid.Candidatos(fam, _discos));
        _cargando = false;
        ActualizarResumen();
    }

    private void ActualizarResumen()
    {
        var elegidos = _lista.Elegidos;
        var min = ReglasRaid.Minimo(Tipo);
        string texto = Textos.T("ui.raid.resumen.elegidos", elegidos.Count, min);
        if (ReglasRaid.Familia(Tipo) == FamiliaRaid.Zfs && elegidos.Count >= min)
            texto += " " + Textos.T("ui.raid.resumen.capacidad", Formato.Bytes(ReglasRaid.CapacidadZfs(ReglasRaid.LayoutZfs(Tipo), elegidos.Select(e => e.Particion!.Length).ToList())));
        _resumen.Text = texto;
        _resumen.AccessibleName = texto;
    }

    protected override IOperacionUi Armar()
    {
        var tipo = Tipo;
        var fam = ReglasRaid.Familia(tipo);
        var elegidos = _lista.Elegidos;
        if (ReglasRaid.ErrorCantidad(tipo, elegidos.Count) is { } clave)
            throw new ValidacionOp(Textos.T(clave, ReglasRaid.Minimo(tipo), ReglasRaid.Maximo(tipo) ?? 0));
        char? letra = _letra.Enabled && _letra.SelectedIndex > 0 ? _letra.SelectedItem!.ToString()![0] : null;

        switch (fam)
        {
            case FamiliaRaid.Zfs:
                var zfs = S.Zfs ?? throw new ValidacionOp(Textos.T("ui.zfs.nodisponible"));
                if (!ZpoolCli.IsValidPoolName(_nombre.Text)) throw new ValidacionOp(Textos.T("ui.raid.val.nombre.zfs"));
                InstalacionZfs.Asegurar(this, S);
                return new OperacionZfsCrear(zfs, _nombre.Text, tipo, letra, elegidos);
            case FamiliaRaid.Espacio:
                var esp = S.Espacios ?? throw new ValidacionOp(Textos.T("ui.raid.nodisponible"));
                if (!SpacePlanner.ValidName(_nombre.Text)) throw new ValidacionOp(Textos.T("ui.raid.val.nombre.espacio", SpacePlanner.MaxNameLength));
                return new OperacionEspacioCrear(esp, new SpaceSpec(_nombre.Text, ReglasRaid.Resiliencia(tipo), null, false, 0, VolumeFileSystem.Ntfs, letra), elegidos);
            default:
                var din = S.Dinamicos ?? throw new ValidacionOp(Textos.T("ui.raid.nodisponible"));
                return new OperacionDinamicoCrear(din, ReglasRaid.VolumenDinamico(tipo), _edicion, elegidos);
        }
    }

    /// <summary>Para las capturas: elige un tipo y tilda miembros sin pasar por el mouse.</summary>
    internal void Preparar(TipoRaid tipo, params string[] marcar)
    {
        _tipo.SelectedIndex = _tipo.Items.Cast<ItemTipo>().ToList().FindIndex(i => i.Tipo == tipo);
        AlCambiarTipo();
        _lista.Poner(_lista.Items, marcar);
        ActualizarResumen();
    }

    internal ListaElegible Lista => _lista;
}
