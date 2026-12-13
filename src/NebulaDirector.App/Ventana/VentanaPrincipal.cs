// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Addons;
using NebulaDirector.App.Estado;
using NebulaDirector.App.Ventana.Asistentes;
using NebulaDirector.App.Ventana.Controles;
using NebulaDirector.App.Ventana.DialogosOp;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Native;

namespace NebulaDirector.App.Ventana;

/// <summary>
/// Ventana principal tipo gestor de discos: barra de acciones arriba, asistentes y operaciones a la izquierda,
/// tabla de discos al centro y Mapa de discos abajo. Copia y Clon son asistentes que se abren desde acá.
/// </summary>
internal sealed class VentanaPrincipal : Form, IContextoVentana
{
    private readonly Servicios _s;
    private readonly IReadOnlyList<string> _privilegiosFaltantes;
    private readonly IDiskLayout _layout;
    private readonly EstadoDiscos _estado = new();

    private readonly BarraAcciones _barra = new();
    private readonly PanelAsistentes _panel = new() { Width = 272 };
    private readonly TablaDiscos _tabla;
    private readonly MapaDiscos _mapa;
    private readonly Panel _vistaDiscos = new() { Dock = DockStyle.Fill, BackColor = Tema.Fondo };
    private readonly Panel _cabDiscos = new() { Dock = DockStyle.Top, Height = 46, BackColor = Tema.Fondo };
    private readonly BotonTema _actualizar = new() { Contorno = true, Disposicion = Disposicion.IconoIzquierda, Size = new Size(130, 34), Glifo = "" };
    private Task? _lectura;
    private bool _recargar;
    private readonly System.Windows.Forms.Timer _relojDispositivos = new() { Interval = 1500 };
    private readonly VistaSalud _salud;
    private readonly VistaSuperficie _superficie;
    private readonly VistaZfsRaid _zfsRaid;
    private readonly Dictionary<string, IVistaAddon> _vistasAddon = new();
    private readonly Dictionary<string, AccionAsistenteAddon> _accionesAddon = new();
    private readonly Panel _pie = new() { Height = 36, BackColor = Tema.Superficie };
    private readonly Label _estadoTexto = new() { AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _idiomaEtiqueta = new() { AutoSize = true };
    private readonly BotonTema _idiomaEs = new() { Text = "Español", Size = new Size(84, 26), Disposicion = Disposicion.IconoIzquierda };
    private readonly BotonTema _idiomaEn = new() { Text = "English", Size = new Size(84, 26), Disposicion = Disposicion.IconoIzquierda };

    // Tamaño preferido y mínimo del área de cliente, en píxeles a 96 ppp. Si la pantalla es más chica, se achican (ver AjustarAlArea).
    internal const int PreferidoAncho = 1280, PreferidoAlto = 780, MinimoAncho = 900, MinimoAlto = 600;

    /// <summary>
    /// Tamaño y posición de la ventana: lo preferido, pero nunca más grande que el área de trabajo de la pantalla (sin barra de tareas),
    /// y centrada en ella. El mínimo también se recorta al área, para que la ventana siempre se pueda ver entera.
    /// </summary>
    internal static (Rectangle Limites, Size Minimo) AjustarAlArea(Size preferido, Size minimo, Rectangle area) => AjusteVentana.Ajustar(preferido, minimo, area);

    private void AjustarAPantalla()
    {
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        float f = DeviceDpi / 96f;
        // El tamaño exterior preferido = área de cliente preferida + marcos (la diferencia entre Size y ClientSize).
        var marcos = Size - ClientSize;
        var preferido = new Size((int)(PreferidoAncho * f) + marcos.Width, (int)(PreferidoAlto * f) + marcos.Height);
        var minimo = new Size((int)(MinimoAncho * f) + marcos.Width, (int)(MinimoAlto * f) + marcos.Height);
        var (limites, min) = AjustarAlArea(preferido, minimo, area);
        MinimumSize = min;
        Bounds = limites;
    }

    /// <summary>Las capturas y pruebas fijan el tamaño a mano: con false no se ajusta a la pantalla real.</summary>
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool AjustarAlAbrir { get; set; } = true;

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (AjustarAlAbrir) AjustarAPantalla();
    }

    /// <summary>True si se cerró para recrearla con otro idioma.</summary>
    public bool Reiniciar { get; private set; }

    /// <param name="layout">Origen de los discos (por defecto, los del equipo). Las pruebas y capturas pasan discos de ejemplo.</param>
    public VentanaPrincipal(Servicios servicios, IReadOnlyList<string> privilegiosFaltantes, IDiskLayout? layout = null)
    {
        _s = servicios;
        _privilegiosFaltantes = privilegiosFaltantes;
        _layout = layout ?? new LayoutReader();
        _tabla = new TablaDiscos(_estado);
        _mapa = new MapaDiscos(_estado);
        _salud = new VistaSalud(servicios) { Dock = DockStyle.Fill, Visible = false };
        _superficie = new VistaSuperficie(servicios, _layout) { Dock = DockStyle.Fill, Visible = false };
        _zfsRaid = new VistaZfsRaid(servicios) { Dock = DockStyle.Fill, Visible = false };
        _salud.Volver += () => MostrarVista(VistaActiva.Discos);
        _superficie.Volver += () => MostrarVista(VistaActiva.Discos);
        _zfsRaid.Volver += () => MostrarVista(VistaActiva.Discos);
        _zfsRaid.PedirCrear += tipo => _ = EjecutarRaidAsync(new AsistenteRaid(_s, _estado.Discos, tipo));
        _zfsRaid.PedirInstalarZfs += () => _ = EjecutarRaidAsync(InstalacionZfs.Instalador(_s, _s.ZfsInstalador!));
        _zfsRaid.PedirOperacionZfs += AlPedirOperacionZfs;
        _zfsRaid.PedirBorrarEspacio += p => _ = EjecutarRaidAsync(new OpOperacion(_s, "ui.zfsraid.borrarespacio.titulo", Textos.T("ui.zfsraid.borrarespacio.desc"),
            Textos.T("ui.zfsraid.borrarespacio.sub", p.Name), new OperacionEspacioBorrar(_s.Espacios!, p), 520));
        FormClosing += (_, _) => _superficie.Detener();
        CrearAddons();

        Text = Textos.T("app.titulo");
        Font = new Font(Tema.Familia, 9f);
        BackColor = Tema.Fondo;
        ForeColor = Tema.Texto;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(PreferidoAncho, PreferidoAlto);
        MinimumSize = new Size(MinimoAncho, MinimoAlto);
        StartPosition = FormStartPosition.CenterScreen;

        Construir();
        _estado.Cambio += (_, _) => _panel.Actualizar(AccionesDisponibles.Para(_estado.Seleccion));
        _panel.Actualizar(AccionesDisponibles.Para(_estado.Seleccion));
        _barra.AccionPedida += AlPedirBarra;
        _panel.AccionPedida += (id, texto) => AlPedirOperacion(id, texto);
        Shown += AlMostrar;
    }

    // ---------- construcción ----------

    private void Construir()
    {
        _tabla.Dock = DockStyle.Fill;
        _mapa.Dock = DockStyle.Bottom; _mapa.Height = 270;
        // El mapa ocupa lo mismo que antes en pantallas grandes y cede alto a la tabla en las chicas.
        _vistaDiscos.Resize += (_, _) => _mapa.Height = (int)Math.Clamp(_vistaDiscos.Height * 0.38, 160 * DeviceDpi / 96.0, 270 * DeviceDpi / 96.0);
        _panel.Dock = DockStyle.Left;

        _idiomaEtiqueta.Text = Textos.T("idioma.etiqueta");
        _idiomaEs.Marcado = Textos.Idioma != "en"; _idiomaEn.Marcado = Textos.Idioma == "en";
        _idiomaEs.Click += (_, _) => CambiarIdioma("es");
        _idiomaEn.Click += (_, _) => CambiarIdioma("en");
        _idiomaEs.BackColor = _idiomaEn.BackColor = _pie.BackColor;
        _estadoTexto.Text = Textos.T("ui.estado.listo");
        _estadoTexto.ForeColor = Tema.TextoSuave;
        _estadoTexto.AccessibleName = Textos.T("ui.estado.nombre");
        _estadoTexto.AccessibleRole = AccessibleRole.StatusBar;
        _pie.Controls.Add(_estadoTexto);
        _pie.Controls.Add(_idiomaEn);
        _pie.Controls.Add(_idiomaEs);
        _pie.Controls.Add(_idiomaEtiqueta);
        _pie.Dock = DockStyle.Bottom;
        _pie.Paint += (_, e) => { using var p = new Pen(Tema.Borde); e.Graphics.DrawLine(p, 0, 0, _pie.Width, 0); };
        _pie.Layout += (_, _) =>
        {
            int m = 12 * _pie.DeviceDpi / 96;
            _idiomaEn.Location = new Point(_pie.Width - _idiomaEn.Width - m, (_pie.Height - _idiomaEn.Height) / 2);
            _idiomaEs.Location = new Point(_idiomaEn.Left - _idiomaEs.Width - m / 4, _idiomaEn.Top);
            _idiomaEtiqueta.Location = new Point(_idiomaEs.Left - _idiomaEtiqueta.Width - m / 2, (_pie.Height - _idiomaEtiqueta.Height) / 2);
            _estadoTexto.SetBounds(m, 1, Math.Max(0, _idiomaEtiqueta.Left - 2 * m), _pie.Height - 1);
        };

        // El último que se agrega se acopla primero: pie y barra en los bordes, panel a la izquierda, mapa debajo de la tabla.
        _actualizar.Text = Textos.T("ui.discos.actualizar");
        _actualizar.AccessibleName = Textos.T("ui.discos.actualizar");
        _actualizar.AccessibleDescription = Textos.T("ui.discos.actualizar.ayuda");
        _actualizar.Location = new Point(Tema.Esc(this, 16), Tema.Esc(this, 6));
        _actualizar.Click += async (_, _) => await CargarAsync();
        _cabDiscos.Controls.Add(_actualizar);
        _relojDispositivos.Tick += async (_, _) => { _relojDispositivos.Stop(); if (Enabled && _vistaDiscos.Visible) await CargarAsync(); };
        Disposed += (_, _) => _relojDispositivos.Dispose();
        _vistaDiscos.Controls.Add(_tabla);
        _vistaDiscos.Controls.Add(_mapa);
        _vistaDiscos.Controls.Add(_cabDiscos);
        Controls.Add(_vistaDiscos);
        Controls.Add(_salud);
        Controls.Add(_superficie);
        Controls.Add(_zfsRaid);
        foreach (var v in _vistasAddon.Values) Controls.Add(v.Control);
        Controls.Add(_panel);
        Controls.Add(_pie);
        Controls.Add(_barra);

        _barra.TabIndex = 0; _panel.TabIndex = 1; _tabla.TabIndex = 2; _mapa.TabIndex = 3; _pie.TabIndex = 4;
        _idiomaEs.TabIndex = 0; _idiomaEn.TabIndex = 1;
        _idiomaEs.AccessibleName = "Español"; _idiomaEn.AccessibleName = "English";
    }

    // ---------- carga de discos ----------

    private async void AlMostrar(object? sender, EventArgs e)
    {
        if (_privilegiosFaltantes.Count > 0)
            MessageBox.Show(this, Textos.T("priv.faltan", string.Join(", ", _privilegiosFaltantes)), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        await CargarAsync();
        await AbrirAddonsAsync();
    }

    private async Task CargarAsync()
    {
        // Si ya hay una lectura en curso (por ejemplo la que dispara un aviso de dispositivos) y llega otro pedido, se vuelve a leer al terminar
        // y se espera a esa: una lectura empezada antes de un cambio no puede quedar como la última.
        if (_lectura is { IsCompleted: false } en) { _recargar = true; await en; return; }
        _lectura = LeerAsync();
        await _lectura;
    }

    private async Task LeerAsync()
    {
        _actualizar.Enabled = false;
        try
        {
            do
            {
                _recargar = false;
                _estadoTexto.Text = Textos.T("ui.estado.cargando");
                try { _estado.Cargar(await Task.Run(_layout.Read)); }
                catch (Exception ex)
                {
                    _estado.Cargar(Array.Empty<DiskView>());
                    _estadoTexto.Text = Textos.T("error.cargadiscos", ex.Message);
                    return;
                }
                _estadoTexto.Text = Textos.T("ui.estado.discos", _estado.Discos.Count);
            } while (_recargar);
        }
        finally { _actualizar.Enabled = true; }
    }

    private const int WM_DEVICECHANGE = 0x0219, DBT_DEVNODES_CHANGED = 0x0007, DBT_DEVICEARRIVAL = 0x8000, DBT_DEVICEREMOVECOMPLETE = 0x8004;

    /// <summary>Si se conecta o saca un disco, se vuelve a leer (con una espera corta para juntar las ráfagas de avisos de Windows).</summary>
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == WM_DEVICECHANGE && (int)m.WParam is DBT_DEVNODES_CHANGED or DBT_DEVICEARRIVAL or DBT_DEVICEREMOVECOMPLETE)
        {
            _relojDispositivos.Stop();
            _relojDispositivos.Start();
        }
    }

    /// <summary>Carga los discos en el momento (para capturas y pruebas, donde la ventana no se muestra).</summary>
    internal void CargarSincrono()
    {
        _estado.Cargar(_layout.Read());
        _estadoTexto.Text = Textos.T("ui.estado.discos", _estado.Discos.Count);
    }

    internal EstadoDiscos Estado => _estado;

    // ---------- acciones ----------

    private void AlPedirBarra(AccionBarra a)
    {
        switch (a)
        {
            case AccionBarra.Copiar: AbrirAsistente(new AsistenteCopia(_s)); break;
            case AccionBarra.Clonar: AbrirAsistente(new AsistenteClon(_s)); break;
            case AccionBarra.Particiones: MostrarVista(VistaActiva.Discos); _tabla.Focus(); break;
            case AccionBarra.Salud: _ = MostrarSaludAsync(); break;
            case AccionBarra.Superficie: MostrarSuperficie(); break;
            case AccionBarra.ZfsRaid: _ = MostrarZfsRaidAsync(); break;
            case AccionBarra.Donar: AbrirEnlace(BarraAcciones.UrlDonar); break;
            case AccionBarra.Acerca: using (var d = DialogosOp.Acerca.Crear(AbrirEnlace)) d.ShowDialog(this); break;
            default: Pronto(Textos.T("ui.barra." + a.ToString().ToLowerInvariant())); break;
        }
    }

    private void AlPedirOperacion(AccionId id, string texto)
    {
        var sel = _estado.Seleccion;
        var todos = _estado.Discos;
        switch (id)
        {
            case AccionId.AsistenteCopia: AbrirAsistente(new AsistenteCopia(_s)); break;
            case AccionId.AsistenteClon: AbrirAsistente(new AsistenteClon(_s)); break;
            case AccionId.AsistenteZfs:
                if (!_s.ZfsSoportado && !WindowsEdition.DevDriveAvailable()) { MessageBox.Show(this, Textos.T("zfs.err.version"), Text); break; }
                _ = EjecutarRaidAsync(new AsistenteConversion(_s, todos, sel.Disco is not null && sel.Particion is not null ? Pedidos.Ref(sel.Disco, sel.Particion) : null));
                break;
            case AccionId.AsistenteAchicarWindows:
            case AccionId.ParticionAchicarWindows:
                _ = EjecutarDialogoAsync(new AsistenteAchicarWindows(_s, todos,
                    id == AccionId.ParticionAchicarWindows && sel.Disco is not null && sel.Particion is not null ? Pedidos.Ref(sel.Disco, sel.Particion) : null));
                break;
            case AccionId.DiscoSalud: _ = MostrarSaludAsync(); break;
            case AccionId.DiscoSuperficie: MostrarSuperficie(); break;
            case AccionId.DiscoInicializar: AbrirOperacion(sel.Disco, d => new OpInicializar(_s, d)); break;
            case AccionId.DiscoConvertirEstilo: AbrirOperacion(sel.Disco, d => new OpConvertir(_s, d)); break;
            case AccionId.DiscoLimpiar: AbrirOperacion(sel.Disco, d => new OpLimpiar(_s, d)); break;
            case AccionId.ParticionCrear:
                var libre = sel.Libre ?? (sel.Particion is null ? sel.Disco?.Unallocated.OrderByDescending(u => u.Length).FirstOrDefault() : null);
                if (libre is not null) AbrirOperacion(sel.Disco, d => new OpCrear(_s, d, libre, todos));
                break;
            case AccionId.ParticionBorrar: AbrirOperacion(sel.Disco, sel.Particion, (d, p) => new OpEliminar(_s, d, p)); break;
            case AccionId.ParticionFormatear: AbrirOperacion(sel.Disco, sel.Particion, (d, p) => new OpFormatear(_s, d, p)); break;
            case AccionId.ParticionLetra: AbrirOperacion(sel.Disco, sel.Particion, (d, p) => new OpLetra(_s, d, p, todos)); break;
            case AccionId.ParticionEtiqueta: AbrirOperacion(sel.Disco, sel.Particion, (d, p) => new OpEtiqueta(_s, d, p)); break;
            case AccionId.ParticionRedimensionar: AbrirOperacion(sel.Disco, sel.Particion, (d, p) => new OpTamano(_s, d, p)); break;
            case AccionId.ParticionActiva: AbrirOperacion(sel.Disco, sel.Particion, (d, p) => new OpActiva(_s, d, p)); break;
            case AccionId.ParticionVerificar: AbrirOperacion(sel.Disco, sel.Particion, (d, p) => new OpVerificar(_s, d, p, _layout)); break;
            default: Pronto(texto); break;
        }
    }

    private void AbrirOperacion(DiskView? disco, Func<DiskView, DialogoOp> fabrica)
    {
        if (disco is not null) _ = EjecutarDialogoAsync(fabrica(disco));
    }

    private void AbrirOperacion(DiskView? disco, PartitionView? particion, Func<DiskView, PartitionView, DialogoOp> fabrica)
    {
        if (disco is not null && particion is not null) _ = EjecutarDialogoAsync(fabrica(disco, particion));
    }

    /// <summary>Abre el diálogo y, si llegó a aplicar algo, vuelve a leer los discos (la lectura va fuera del hilo de la UI).</summary>
    private async Task EjecutarDialogoAsync(DialogoOp dialogo)
    {
        bool aplicado;
        using (dialogo) { dialogo.ShowDialog(this); aplicado = dialogo.Aplicado; }
        if (aplicado) await CargarAsync();
    }

    /// <summary>Abre un asistente o diálogo de ZFS / RAID / Conversión; al cerrar relee los discos (si aplicó algo) y refresca la vista si está abierta.</summary>
    private async Task EjecutarRaidAsync(DialogoOp dialogo)
    {
        await EjecutarDialogoAsync(dialogo);
        if (_zfsRaid.Visible) await _zfsRaid.MostrarAsync(_estado.Discos);
    }

    private async void AlPedirOperacionZfs(AccionPoolZfs accion, string pool, IReadOnlyList<string> vdevs)
    {
        if (_s.Zfs is null) return;
        if (accion == AccionPoolZfs.Importar) { _ = EjecutarRaidAsync(new OpZfsImportar(_s)); return; }
        var k = accion.ToString().ToLowerInvariant();
        IReadOnlyList<DiskInfo>? discos = null;
        if (accion == AccionPoolZfs.Destruir)
        {
            // Como la consola: BORRAR y además la serie de cada disco que tiene un vdev del pool. Si no se sabe de qué disco es un vdev, no se destruye.
            try { discos = DiscosDePool.Resolver(vdevs, await Task.Run(_s.Discos.GetDisks), out var desconocido); if (discos is null) { _estadoTexto.Text = Textos.T("zfs.cli.vdev.desconocido", desconocido ?? "?"); return; } }
            catch (Exception ex) { _estadoTexto.Text = Textos.T("error.cargadiscos", ex.Message); return; }
        }
        _ = EjecutarRaidAsync(new OpOperacion(_s, "ui.zfs.titulo." + k, Textos.T("ui.zfs.desc." + k), Textos.T("ui.zfs.sub", pool),
            new OperacionZfsPool(_s.Zfs, accion, pool, vdevs, discos), 520));
    }

    // ---------- vistas ----------

    internal enum VistaActiva { Discos, Salud, Superficie, ZfsRaid, Addon }

    /// <summary>Con <see cref="VistaActiva.Addon"/>, <paramref name="idAddon"/> dice cuál vista de addon se muestra.</summary>
    internal void MostrarVista(VistaActiva v, string? idAddon = null)
    {
        _vistaDiscos.Visible = v == VistaActiva.Discos;
        _salud.Visible = v == VistaActiva.Salud;
        _superficie.Visible = v == VistaActiva.Superficie;
        _zfsRaid.Visible = v == VistaActiva.ZfsRaid;
        foreach (var (id, vista) in _vistasAddon) vista.Control.Visible = v == VistaActiva.Addon && id == idAddon;
    }

    internal VistaSalud Salud => _salud;
    internal VistaSuperficie Superficie => _superficie;
    internal VistaZfsRaid ZfsRaid => _zfsRaid;
    internal IVistaAddon? VistaDeAddon(string id) => _vistasAddon.GetValueOrDefault(id);

    // ---------- addons ----------

    Servicios IContextoVentana.Servicios => _s;
    IReadOnlyList<DiskView> IContextoVentana.Discos => _estado.Discos;
    Form IContextoVentana.Ventana => this;
    void IContextoVentana.VolverADiscos() => MostrarVista(VistaActiva.Discos);

    async Task IContextoVentana.MostrarVistaAsync(string id)
    {
        if (!_vistasAddon.TryGetValue(id, out var vista)) return;
        MostrarVista(VistaActiva.Addon, id);
        await vista.MostrarAsync();
    }

    async Task IContextoVentana.MostrarDialogoAsync(Form dialogo)
    {
        using (dialogo) dialogo.ShowDialog(this);
        await CargarAsync();
    }

    /// <summary>Crea las vistas y acciones que registraron los addons y suma sus botones.</summary>
    private void CrearAddons()
    {
        if (Anfitrion.Actual is not { } host) return;
        foreach (var v in host.Vistas)
        {
            IVistaAddon vista;
            try { vista = v.Crear(this); }
            catch (Exception e) { Arranque.Registrar($"no pude crear la vista del addon '{v.Id}': {e.Message}"); continue; }
            vista.Control.Dock = DockStyle.Fill;
            vista.Control.Visible = false;
            _vistasAddon[v.Id] = vista;
            _barra.AgregarExterna(v.Id, v.ClaveTexto, v.Glifo);
        }
        foreach (var a in host.Acciones)
        {
            _accionesAddon[a.Id] = a;
            _panel.AgregarExterna(a.Id, a.ClaveTexto, a.Glifo);
        }
        _barra.AccionExternaPedida += id => { if (_vistasAddon.ContainsKey(id)) _ = ((IContextoVentana)this).MostrarVistaAsync(id); };
        _panel.AccionExternaPedida += async id =>
        {
            if (!_accionesAddon.TryGetValue(id, out var a)) return;
            try { await a.Ejecutar(this); }
            catch (Exception e) { _estadoTexto.Text = Textos.T("error.generico", e.Message); }
        };
    }

    private async Task AbrirAddonsAsync()
    {
        foreach (var v in _vistasAddon.Values.ToList())
        {
            try { await v.AlAbrirVentanaAsync(); }
            catch (Exception e) { Arranque.Registrar("falló el arranque de la vista de un addon: " + e.Message); }
        }
    }

    private async Task MostrarZfsRaidAsync()
    {
        MostrarVista(VistaActiva.ZfsRaid);
        await _zfsRaid.MostrarAsync(_estado.Discos);
    }

    private async Task MostrarSaludAsync()
    {
        MostrarVista(VistaActiva.Salud);
        await _salud.MostrarAsync(_estado.Discos, _estado.Seleccion.Disco?.Disk.Number);
    }

    private void MostrarSuperficie()
    {
        MostrarVista(VistaActiva.Superficie);
        _superficie.Mostrar(_estado.Discos, _estado.Seleccion.Disco?.Disk.Number);
    }

    private void Pronto(string nombre) => _estadoTexto.Text = Textos.T("ui.estado.pronto", nombre);

    private async void AbrirAsistente(Form asistente)
    {
        using (asistente) asistente.ShowDialog(this);
        await CargarAsync();   // la copia o el clon pudieron cambiar los discos
    }

    private void AbrirEnlace(string url)
    {
        try { Tema.AbrirEnlace(url); }
        catch (Exception ex) { _estadoTexto.Text = Textos.T("ui.enlace.error", ex.Message); }
    }

    private void CambiarIdioma(string codigo)
    {
        if (codigo == Textos.Idioma) return;
        var config = ConfigApp.Cargar(); config.Idioma = codigo; config.Guardar();
        Textos.Establecer(codigo);
        Reiniciar = true;     // Program recrea la ventana con los textos nuevos
        Close();
    }
}
