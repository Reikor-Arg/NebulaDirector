// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Estado;
using NebulaDirector.App.Ventana.Controles;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Ventana;

/// <summary>
/// ZFS / RAID: pools ZFS, Espacios de almacenamiento y volúmenes dinámicos, cada uno con sus botones. La lectura va fuera del hilo de la UI;
/// los diálogos los abre la ventana principal (esta vista solo avisa qué se pidió).
/// </summary>
internal sealed class VistaZfsRaid : Panel
{
    private readonly Servicios _s;
    private readonly ToolTip _ayuda = new() { InitialDelay = 300, ShowAlways = true };
    private readonly Label _titulo = new() { AutoSize = true };
    private readonly BotonTema _actualizar = new() { Contorno = true, Disposicion = Disposicion.IconoIzquierda, Size = new Size(130, 34), Glifo = "" };
    private readonly BotonTema _volver = new() { Contorno = true, Disposicion = Disposicion.IconoIzquierda, Size = new Size(170, 34), Glifo = "" };

    private readonly Label _tituloZfs = new() { AutoSize = true }, _estadoZfs = new() { AutoSize = true, ForeColor = Tema.TextoSuave };
    private readonly ComboBox _poolZfs = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    private readonly BotonTema _instalar = Boton("ui.zfsraid.instalar", "");
    private readonly BotonTema _crearZfs = Boton("ui.zfsraid.crearzfs", "");
    private readonly BotonTema _scrub = Boton("ui.zfsraid.scrub", "");
    private readonly BotonTema _exportar = Boton("ui.zfsraid.exportar", "");
    private readonly BotonTema _importar = Boton("ui.zfsraid.importar", "");
    private readonly BotonTema _destruir = Boton("ui.zfsraid.destruir", "");
    private readonly TablaSimple _tablaZfs = new() { Dock = DockStyle.Fill };

    private readonly Label _tituloEsp = new() { AutoSize = true };
    private readonly ComboBox _poolEsp = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    private readonly BotonTema _crearEsp = Boton("ui.zfsraid.crearespacio", "");
    private readonly BotonTema _borrarEsp = Boton("ui.zfsraid.borrarespacio", "");
    private readonly TablaSimple _tablaEsp = new() { Dock = DockStyle.Fill };

    private readonly Label _tituloDin = new() { AutoSize = true };
    private readonly BotonTema _crearDin = Boton("ui.zfsraid.creardinamico", "");
    private readonly TablaSimple _tablaDin = new() { Dock = DockStyle.Fill };

    private readonly Label _mensaje = new() { AutoSize = true, ForeColor = Tema.TextoSuave, Visible = false };
    private ModeloZfsRaid _modelo = ModeloZfsRaid.Vacio;
    private int _ticket;

    public event Action? Volver;
    public event Action<TipoRaid>? PedirCrear;
    public event Action? PedirInstalarZfs;
    public event Action<AccionPoolZfs, string, IReadOnlyList<string>>? PedirOperacionZfs;
    public event Action<StoragePoolInfo>? PedirBorrarEspacio;

    private static BotonTema Boton(string clave, string glifo) =>
        new() { Text = Textos.T(clave), Glifo = glifo, Contorno = true, Disposicion = Disposicion.IconoIzquierda, Size = new Size(170, 34) };

    public VistaZfsRaid(Servicios servicios)
    {
        _s = servicios;
        BackColor = Tema.Fondo;
        Padding = new Padding(16, 12, 16, 12);
        AccessibleName = Textos.T("ui.zfsraid.titulo");
        AccessibleRole = AccessibleRole.Pane;
        Font = new Font(Tema.Familia, 9f);
        AutoScroll = true;

        Titulo(_titulo, "ui.zfsraid.titulo", 15f);
        Titulo(_tituloZfs, "ui.zfsraid.zfs", 11f); Titulo(_tituloEsp, "ui.zfsraid.espacios", 11f); Titulo(_tituloDin, "ui.zfsraid.dinamicos", 11f);
        _actualizar.Text = Textos.T("ui.zfsraid.actualizar");
        _volver.Text = Textos.T("ui.vista.volver");
        _poolZfs.AccessibleName = Textos.T("ui.zfsraid.pool.zfs"); _poolEsp.AccessibleName = Textos.T("ui.zfsraid.pool.espacio");
        _tablaZfs.AccessibleName = Textos.T("ui.zfsraid.zfs"); _tablaEsp.AccessibleName = Textos.T("ui.zfsraid.espacios"); _tablaDin.AccessibleName = Textos.T("ui.zfsraid.dinamicos");

        var raiz = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, BackColor = Tema.Fondo, RowCount = 7, MinimumSize = new Size(0, 600) };
        raiz.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        void Fila(Control c, SizeType tipo, float alto) { raiz.RowStyles.Add(new RowStyle(tipo, alto)); raiz.Controls.Add(c, 0, raiz.RowStyles.Count - 1); }
        Fila(Cabecera(), SizeType.AutoSize, 0);
        Fila(BloqueZfs(), SizeType.AutoSize, 0); Fila(Tabla(_tablaZfs), SizeType.Percent, 38);
        Fila(BloqueEsp(), SizeType.AutoSize, 0); Fila(Tabla(_tablaEsp), SizeType.Percent, 34);
        Fila(BloqueDin(), SizeType.AutoSize, 0); Fila(Tabla(_tablaDin), SizeType.Percent, 28);
        Controls.Add(raiz);
        Controls.Add(_mensaje);

        _actualizar.Click += async (_, _) => await CargarAsync();
        _volver.Click += (_, _) => Volver?.Invoke();
        _instalar.Click += (_, _) => PedirInstalarZfs?.Invoke();
        _crearZfs.Click += (_, _) => PedirCrear?.Invoke(TipoRaid.ZfsMirror);
        _crearEsp.Click += (_, _) => PedirCrear?.Invoke(TipoRaid.EspacioEspejo);
        _crearDin.Click += (_, _) => PedirCrear?.Invoke(TipoRaid.DinamicoStripe);
        _scrub.Click += (_, _) => PedirPool(AccionPoolZfs.Scrub);
        _exportar.Click += (_, _) => PedirPool(AccionPoolZfs.Exportar);
        _destruir.Click += (_, _) => PedirPool(AccionPoolZfs.Destruir);
        _importar.Click += (_, _) => PedirOperacionZfs?.Invoke(AccionPoolZfs.Importar, "", Array.Empty<string>());
        _borrarEsp.Click += (_, _) => { if (PoolEspacioElegido is { } p) PedirBorrarEspacio?.Invoke(p); };
        Poner(ModeloZfsRaid.Vacio);
    }

    private static void Titulo(Label l, string clave, float tam)
    {
        l.Text = Textos.T(clave);
        l.Font = new Font(Tema.Familia, tam, FontStyle.Bold);
        if (tam < 14) l.ForeColor = Tema.TextoSuave;
    }

    private static Control Tabla(TablaSimple t) { t.Margin = new Padding(0, 0, 0, 10); t.MinimumSize = new Size(0, 118); return t; }

    private Control Cabecera()
    {
        var f = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, BackColor = Tema.Fondo };
        _titulo.Margin = new Padding(0, 6, 24, 0); _actualizar.Margin = new Padding(0, 2, 10, 0); _volver.Margin = new Padding(0, 2, 0, 0);
        f.Controls.AddRange(new Control[] { _titulo, _actualizar, _volver, _mensaje });
        return f;
    }

    private Control BloqueZfs()
    {
        var f = Bloque(_tituloZfs, _estadoZfs);
        f.SetFlowBreak(_estadoZfs, true);   // título y estado arriba; pool y botones en la segunda línea
        _poolZfs.Margin = new Padding(0, 4, 12, 0); _poolZfs.Width = 150;
        f.Controls.Add(_poolZfs);
        foreach (var b in new[] { _instalar, _crearZfs, _scrub, _exportar, _importar, _destruir }) { b.Width = b == _instalar ? 140 : 108; b.Margin = new Padding(0, 0, 8, 6); f.Controls.Add(b); }
        return f;
    }

    private Control BloqueEsp()
    {
        var f = Bloque(_tituloEsp, null);
        _poolEsp.Margin = new Padding(0, 4, 12, 0); _poolEsp.Width = 170;
        f.Controls.Add(_poolEsp);
        foreach (var b in new[] { _crearEsp, _borrarEsp }) { b.Width = 170; b.Margin = new Padding(0, 0, 8, 6); f.Controls.Add(b); }
        return f;
    }

    private Control BloqueDin()
    {
        var f = Bloque(_tituloDin, null);
        _crearDin.Width = 230; _crearDin.Margin = new Padding(0, 0, 8, 6);
        f.Controls.Add(_crearDin);
        return f;
    }

    private static FlowLayoutPanel Bloque(Label titulo, Label? estado)
    {
        var f = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, BackColor = Tema.Fondo, Margin = new Padding(0, 4, 0, 0) };
        titulo.Margin = new Padding(0, 8, 16, 0);
        f.Controls.Add(titulo);
        if (estado is not null) { estado.Margin = new Padding(0, 9, 16, 0); f.Controls.Add(estado); }
        return f;
    }

    private ZpoolInfo? PoolZfsElegido => _poolZfs.SelectedIndex >= 0 && _poolZfs.SelectedIndex < _modelo.PoolsZfs.Count ? _modelo.PoolsZfs[_poolZfs.SelectedIndex] : null;
    private StoragePoolInfo? PoolEspacioElegido => _poolEsp.SelectedIndex >= 0 && _poolEsp.SelectedIndex < _modelo.Espacios.Count ? _modelo.Espacios[_poolEsp.SelectedIndex] : null;

    private void PedirPool(AccionPoolZfs a)
    {
        if (PoolZfsElegido is { } p) PedirOperacionZfs?.Invoke(a, p.Name, p.Vdevs);
    }

    /// <summary>Lee en segundo plano y muestra. <paramref name="discos"/> son los de la ventana (los dinámicos salen de ahí).</summary>
    public async Task MostrarAsync(IReadOnlyList<DiskView> discos)
    {
        _discos = discos;
        await CargarAsync();
    }

    private IReadOnlyList<DiskView> _discos = Array.Empty<DiskView>();

    private async Task CargarAsync()
    {
        int mio = ++_ticket;
        _mensaje.Text = Textos.T("ui.zfsraid.leyendo"); _mensaje.Visible = true;
        var discos = _discos;
        ModeloZfsRaid m;
        try { m = await Task.Run(() => ModeloZfsRaid.Leer(_s, discos)); }
        catch (Exception e) { if (mio == _ticket && !IsDisposed) _mensaje.Text = Textos.T("error.generico", e.Message); return; }
        if (mio != _ticket || IsDisposed) return;
        _mensaje.Visible = false;
        Poner(m);
    }

    /// <summary>Dibuja un modelo ya leído (también lo usan las pruebas y capturas).</summary>
    internal void Poner(ModeloZfsRaid m)
    {
        _modelo = m;
        Llenar(_poolZfs, m.PoolsZfs.Select(p => p.Name));
        Llenar(_poolEsp, m.Espacios.Select(p => p.Name));

        // ZFS
        _estadoZfs.Text = m.ErrorZfs is { } ez ? Textos.T("ui.zfsraid.error", ez) : m.Zfs switch
        {
            ZfsInstallState.Installed => Textos.T("ui.zfsraid.zfs.instalado"),
            ZfsInstallState.NeedsReboot => Textos.T("ui.zfsraid.zfs.reinicio"),
            ZfsInstallState.NotInstalled => Textos.T("ui.zfsraid.zfs.noinstalado"),
            _ => Textos.T("ui.zfsraid.zfs.nodisponible"),
        };
        _estadoZfs.ForeColor = m.ErrorZfs is not null ? ColoresEstado.Malo : m.Zfs == ZfsInstallState.Installed ? ColoresEstado.Bueno : Tema.TextoSuave;
        bool instalado = m.Zfs == ZfsInstallState.Installed;
        _instalar.Visible = m.Zfs == ZfsInstallState.NotInstalled;
        Habilitar(_crearZfs, m.Zfs is ZfsInstallState.Installed or ZfsInstallState.NotInstalled && _s.Zfs is not null, "ui.zfsraid.motivo.zfs");
        Habilitar(_importar, instalado, "ui.zfsraid.motivo.instalar");
        foreach (var b in new[] { _scrub, _exportar, _destruir }) Habilitar(b, instalado && m.PoolsZfs.Count > 0, instalado ? "ui.zfsraid.motivo.sinpool" : "ui.zfsraid.motivo.instalar");
        _poolZfs.Enabled = instalado && m.PoolsZfs.Count > 0;
        Poner(_tablaZfs, m.PoolsZfs.Count == 0, m.Zfs == ZfsInstallState.Installed ? "ui.zfsraid.vacio.zfs" : "ui.zfsraid.vacio.zfs.instalar", null, new[]
        {
            new ColumnaSimple(Textos.T("ui.zfsraid.col.pool"), 13), new ColumnaSimple(Textos.T("ui.zfsraid.col.estado"), 11), new ColumnaSimple(Textos.T("ui.zfsraid.col.tamano"), 11, true),
            new ColumnaSimple(Textos.T("ui.zfsraid.col.usado"), 11, true), new ColumnaSimple(Textos.T("ui.zfsraid.col.tipo"), 13), new ColumnaSimple(Textos.T("ui.zfsraid.col.miembros"), 41),
        }, m.FilasZfs());

        // Espacios
        Habilitar(_crearEsp, _s.Espacios is not null, "ui.zfsraid.motivo.espacios");
        Habilitar(_borrarEsp, m.Espacios.Count > 0, "ui.zfsraid.motivo.sinespacio");
        _poolEsp.Enabled = m.Espacios.Count > 0;
        Poner(_tablaEsp, m.Espacios.Count == 0, "ui.zfsraid.vacio.espacios", m.ErrorEspacios, new[]
        {
            new ColumnaSimple(Textos.T("ui.zfsraid.col.pool"), 12), new ColumnaSimple(Textos.T("ui.zfsraid.col.vdisco"), 12), new ColumnaSimple(Textos.T("ui.zfsraid.col.resiliencia"), 17),
            new ColumnaSimple(Textos.T("ui.zfsraid.col.salud"), 19), new ColumnaSimple(Textos.T("ui.zfsraid.col.tamano"), 10, true), new ColumnaSimple(Textos.T("ui.zfsraid.col.footprint"), 16, true),
            new ColumnaSimple(Textos.T("ui.zfsraid.col.discos"), 14),
        }, m.FilasEspacios());

        // Dinámicos
        bool? sop = m.DinamicosSoportados;
        Habilitar(_crearDin, sop == true, sop == false ? "ui.zfsraid.motivo.home" : "ui.zfsraid.motivo.dinamicos");
        Poner(_tablaDin, m.Dinamicos.Count == 0, sop == false ? "ui.zfsraid.vacio.dinamicos.home" : "ui.zfsraid.vacio.dinamicos", null, new[]
        {
            new ColumnaSimple(Textos.T("ui.zfsraid.col.disco"), 8), new ColumnaSimple(Textos.T("ui.zfsraid.col.modelo"), 32), new ColumnaSimple(Textos.T("ui.zfsraid.col.volumen"), 10),
            new ColumnaSimple(Textos.T("ui.zfsraid.col.fs"), 10), new ColumnaSimple(Textos.T("ui.zfsraid.col.etiqueta"), 25), new ColumnaSimple(Textos.T("ui.zfsraid.col.tamano"), 15, true),
        }, m.FilasDinamicos());
    }

    /// <summary>Pone las filas, o (si no hay) un solo mensaje que ocupa todo el ancho; un error de lectura se muestra en rojo.</summary>
    private static void Poner(TablaSimple t, bool vacia, string claveVacio, string? error, ColumnaSimple[] columnas, IReadOnlyList<CeldaSimple[]> filas)
    {
        if (!vacia) { t.Poner(columnas, filas); return; }
        var celda = error is null ? new CeldaSimple(Textos.T(claveVacio), Tema.TextoSuave) : new CeldaSimple(Textos.T("ui.zfsraid.error", error), ColoresEstado.Malo);
        t.Poner(new[] { new ColumnaSimple("", 100) }, new[] { new[] { celda } });
    }

    private void Habilitar(BotonTema b, bool habilitado, string claveMotivo)
    {
        b.Enabled = habilitado;
        var motivo = habilitado ? "" : Textos.T(claveMotivo);
        _ayuda.SetToolTip(b, motivo);
        b.AccessibleDescription = string.IsNullOrEmpty(motivo) ? null : motivo;
    }

    private static void Llenar(ComboBox c, IEnumerable<string> nombres)
    {
        var elegido = c.SelectedItem?.ToString();
        c.Items.Clear();
        foreach (var n in nombres) c.Items.Add(n);
        if (c.Items.Count > 0) c.SelectedIndex = Math.Max(0, elegido is null ? 0 : c.Items.IndexOf(elegido));
    }
}
