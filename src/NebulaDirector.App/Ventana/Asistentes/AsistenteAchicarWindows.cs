// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Estado;
using NebulaDirector.App.Ventana.Controles;
using NebulaDirector.App.Ventana.DialogosOp;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;

namespace NebulaDirector.App.Ventana.Asistentes;

/// <summary>
/// Achicar la partición de Windows en caliente y, si se quiere, crear otra con el espacio liberado. Muestra lo usado, el mínimo que admite
/// Windows y un deslizador. Si el mínimo queda muy por encima de lo usado ofrece (nunca sin que se marque y se confirme) liberar más:
/// desactivar la hibernación, sacar la paginación de la unidad o borrar las instantáneas VSS; lo que se cambia queda anotado
/// y se devuelve con "Restaurar lo que cambié".
/// </summary>
internal sealed class AsistenteAchicarWindows : DialogoOp
{
    private const long MiB = RangoTamano.MiB;
    private static readonly string[] Tweaks = { nameof(SystemTweak.Hibernation), nameof(SystemTweak.PagingFile), nameof(SystemTweak.ShadowCopies) };

    private readonly IReadOnlyList<DiskView> _discos;
    private readonly PartitionRef? _sys;
    private readonly DiskView? _discoSys;
    private readonly PartitionView? _partSys;
    private readonly Label _usado = new() { AutoSize = true }, _minimo = new() { AutoSize = true }, _actual = new() { AutoSize = true };
    private readonly Label _estado = new() { AutoSize = false, Height = 40, ForeColor = Tema.TextoSuave };
    private readonly BarraTamano _barra = new();
    private readonly NumericUpDown _numero = new() { ThousandsSeparator = true, Enabled = false };
    private readonly Label _tamanoTexto = new() { AutoSize = true, ForeColor = Tema.Acento };
    private readonly Label _libera = new() { AutoSize = true, ForeColor = Tema.Acento };
    private readonly CheckBox _crear = new() { AutoSize = true };
    private readonly ComboBox _fs = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _etiqueta = new() { MaxLength = 32, BorderStyle = BorderStyle.FixedSingle };
    private readonly ComboBox _letra = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private Label _filaFs = null!, _filaEtiqueta = null!, _filaLetra = null!;
    private readonly GroupBox _grupo = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Visible = false, Padding = new Padding(8, 6, 8, 8) };
    private readonly Dictionary<SystemTweak, (CheckBox Marca, Label Detalle)> _filasTweak = new();
    private readonly TableLayoutPanel _pagDestino = new() { AutoSize = true, ColumnCount = 2, RowCount = 1, Padding = new Padding(22, 0, 0, 0), BackColor = Tema.Fondo };
    private readonly ComboBox _destinoPag = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Label _filaDestinoPag = new() { AutoSize = true, ForeColor = Tema.TextoSuave };
    private readonly BotonTema _aplicar = new() { Contorno = true, Size = new Size(230, 34), Disposicion = Disposicion.IconoIzquierda };
    private readonly BotonTema _restaurar = new() { Contorno = true, Size = new Size(210, 34), Disposicion = Disposicion.IconoIzquierda, Visible = false };
    private readonly Label _estadoTweaks = new() { AutoSize = false, Height = 64, ForeColor = Tema.TextoSuave };
    private readonly Panel _raiz = new() { AutoScroll = true, Height = 470, BackColor = Tema.Fondo };
    private ShrinkInfo? _info;
    private RangoTamano _rango;
    private bool _sincronizando, _listo;

    public AsistenteAchicarWindows(Servicios s, IReadOnlyList<DiskView> discos, PartitionRef? elegida = null)
        : base(s, "achicar.titulo", Textos.T("achicar.desc"), Subtitulo(discos, Resolver(discos, elegida)), 720)
    {
        _discos = discos;
        _sys = Resolver(discos, elegida);
        if (_sys is not null)
        {
            _discoSys = discos.FirstOrDefault(d => d.Disk.Number == _sys.Disk.Number);
            _partSys = _discoSys?.Partitions.FirstOrDefault(p => p.Info.Number == _sys.Number);
        }

        _barra.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _barra.AccessibleName = Textos.T("achicar.campo.nuevo");
        _barra.Enabled = false;
        _barra.ValorCambiado += (_, _) => { if (_sincronizando) return; _sincronizando = true; _numero.Value = _barra.ValorMiB; _sincronizando = false; ActualizarTexto(); };
        _numero.ValueChanged += (_, _) => { if (_sincronizando) return; _sincronizando = true; _barra.ValorMiB = (long)_numero.Value; _sincronizando = false; ActualizarTexto(); };

        _crear.Text = Textos.T("achicar.crear");
        _crear.Checked = true;
        _crear.CheckedChanged += (_, _) => AlCambiarCrear();
        foreach (var fs in OpcionesFormato.Todos) if (fs != VolumeFileSystem.ReFS) _fs.Items.Add(OpcionesFormato.Nombre(fs));   // la partición de datos nueva: NTFS, exFAT o FAT32
        _fs.SelectedIndex = 0;
        _fs.SelectedIndexChanged += (_, _) => _etiqueta.MaxLength = OpcionesFormato.EtiquetaMax(Fs);
        var letras = Letras.Libres(discos);
        _letra.Items.Add(Textos.T("ui.campo.sinletra"));
        foreach (var l in letras) _letra.Items.Add(l + ":");
        _letra.SelectedIndex = letras.Count > 0 ? 1 : 0;

        var f = new Formulario();
        f.Fila(Textos.T("achicar.campo.usado"), _usado);
        f.Fila(Textos.T("achicar.campo.minimo"), _minimo);
        f.Fila(Textos.T("achicar.campo.actual"), _actual);
        f.Ancha(_barra);
        var fila = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
        _numero.Width = 130; _tamanoTexto.Margin = new Padding(10, 5, 0, 0);
        fila.Controls.Add(_numero); fila.Controls.Add(_tamanoTexto);
        f.Fila(Textos.T("achicar.campo.nuevo"), fila);
        f.Fila(Textos.T("achicar.campo.libera"), _libera);
        f.Ancha(_estado);
        f.Ancha(_crear);
        _filaFs = f.Fila(Textos.T("ui.campo.fs"), _fs);
        _filaEtiqueta = f.Fila(Textos.T("ui.campo.etiqueta"), _etiqueta);
        _filaLetra = f.Fila(Textos.T("ui.campo.letra"), _letra);
        f.Ancha(ArmarGrupo(s));

        f.Dock = DockStyle.Top;
        _raiz.Controls.Add(f);
        Montar(_raiz);
        _estado.Text = Textos.T("achicar.leyendo");
        AlCambiarCrear();
        Shown += async (_, _) => await RecalcularAsync();
    }

    private static PartitionRef? Resolver(IReadOnlyList<DiskView> discos, PartitionRef? elegida) =>
        elegida ?? ShrinkSystemService.Find(discos, Environment.SystemDirectory[0]);

    private static string Subtitulo(IReadOnlyList<DiskView> discos, PartitionRef? r)
    {
        var dv = r is null ? null : discos.FirstOrDefault(d => d.Disk.Number == r.Disk.Number);
        var pv = dv?.Partitions.FirstOrDefault(p => p.Info.Number == r!.Number);
        return dv is null || pv is null ? "" : Textos.T("ui.op.subtitulo.part", pv.Info.Number, dv.Disk.Number, Descripciones.Nombre(pv), Formato.Bytes(pv.Info.Length));
    }

    private VolumeFileSystem? Fs => _fs.SelectedIndex < 0 ? null : OpcionesFormato.Todos.First(x => OpcionesFormato.Nombre(x) == (string)_fs.SelectedItem!);

    private Control ArmarGrupo(Servicios s)
    {
        _grupo.Text = Textos.T("achicar.grupo");
        var t = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, BackColor = Tema.Fondo };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        void Fila(Control c, int alto = 0, int arriba = 2)
        {
            c.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            c.Margin = new Padding(0, arriba, 0, 2);
            if (alto > 0) c.Height = alto;
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.Controls.Add(c, 0, t.RowCount++);
        }
        t.RowCount = 0;
        Fila(new Label { Text = Textos.T("achicar.grupo.desc"), AutoSize = false, ForeColor = Tema.TextoSuave }, 52);
        foreach (var n in Tweaks)
        {
            var k = Enum.Parse<SystemTweak>(n);
            var marca = new CheckBox { AutoSize = false, Height = 22, Visible = false };
            var detalle = new Label { AutoSize = false, Height = 76, ForeColor = Tema.TextoSuave, Visible = false, Padding = new Padding(22, 0, 0, 0) };
            Fila(marca, 22, 8); Fila(detalle, 76, 0);
            _filasTweak[k] = (marca, detalle);
            if (k == SystemTweak.PagingFile)
            {
                _filaDestinoPag.Text = Textos.T("achicar.paging.destino"); _filaDestinoPag.Margin = new Padding(0, 6, 8, 0);
                _destinoPag.Margin = new Padding(0, 2, 0, 2); _destinoPag.Anchor = AnchorStyles.Left | AnchorStyles.Right;
                _pagDestino.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); _pagDestino.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                _pagDestino.Controls.Add(_filaDestinoPag, 0, 0); _pagDestino.Controls.Add(_destinoPag, 1, 0);
                Fila(_pagDestino);
            }
        }
        _aplicar.Text = Textos.T("achicar.tweak.aplicar");
        _restaurar.Text = Textos.T("achicar.tweak.restaurar");
        _aplicar.Click += async (_, _) => await AplicarTweaksAsync();
        _restaurar.Click += async (_, _) => await RestaurarAsync();
        var botones = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
        botones.Controls.Add(_aplicar); botones.Controls.Add(_restaurar);
        Fila(botones, 0, 8);
        Fila(_estadoTweaks, 64);
        _grupo.Controls.Add(t);
        return _grupo;
    }

    // ---- lectura de lo que admite Windows ----

    private async Task RecalcularAsync()
    {
        try
        {
            var svc = S.Achicar ?? throw new InvalidOperationException(Textos.T("ui.op.sinservicio"));
            if (_sys is null) throw new InvalidOperationException(Textos.T("achicar.err.sinsistema"));
            _estado.Text = Textos.T("achicar.leyendo");
            var (info, pend) = await Task.Run(() => (svc.Info(_sys), svc.Pending()));
            if (!IsDisposed) Aplicar(info, pend);
        }
        catch (Exception e) { if (!IsDisposed) { _listo = false; _estado.Text = Textos.T("ui.op.tamano.error", e.Message); } }
    }

    /// <summary>Con la información ya leída (también lo usan las pruebas y capturas).</summary>
    internal void Aplicar(ShrinkInfo info, IReadOnlyList<AppliedTweak> pendientes)
    {
        long anterior = _listo ? _barra.ValorMiB : 0;
        _info = info;
        _usado.Text = info.Used is { } u ? Formato.Bytes(u) : "-";
        _minimo.Text = Formato.Bytes(info.Min);
        _actual.Text = Formato.Bytes(info.Current);
        _rango = RangoTamano.DeSoportado(info.Min, info.Current);
        bool hayQueAchicar = _rango.Valido && _rango.MinMiB < info.Current / MiB;
        long defecto = anterior > 0 ? anterior : info.Used is { } us ? Math.Max(_rango.MinMiB, (long)(us * 1.3 / MiB)) : _rango.MinMiB;
        defecto = Math.Min(defecto, Math.Max(_rango.MinMiB, info.Current / MiB - 1));
        _numero.Minimum = Math.Max(1, _rango.MinMiB); _numero.Maximum = Math.Max(_numero.Minimum, _rango.MaxMiB);
        _barra.Configurar(_discoSys?.Disk.SizeBytes / MiB ?? 1, (_partSys?.Info.Offset ?? 0) / MiB,
            _discoSys?.Partitions.Where(x => x.Info.Number != _partSys?.Info.Number).Select(x => new TramoMini(x.Info.Offset / MiB, x.Info.Length / MiB, false)).ToList()
                ?? new List<TramoMini>(), _rango, defecto);
        _sincronizando = true; _numero.Value = Math.Clamp(_barra.ValorMiB, (long)_numero.Minimum, (long)_numero.Maximum); _sincronizando = false;
        _barra.Enabled = _numero.Enabled = hayQueAchicar;
        _listo = hayQueAchicar;
        ActualizarTexto();
        _estado.Text = !hayQueAchicar ? Textos.T("achicar.nada", Formato.Bytes(info.Min))
            : info.MinMuchAboveUsed ? Textos.T("achicar.muyarriba", Formato.Bytes(info.Min), Formato.Bytes(info.Used ?? 0))
            : Textos.T("achicar.limites", Formato.Bytes(info.Min), Formato.Bytes(info.Current));
        _estado.ForeColor = info.MinMuchAboveUsed ? ColoresEstado.Precaucion : Tema.TextoSuave;
        ArmarTweaks(info, pendientes);
    }

    private void ArmarTweaks(ShrinkInfo info, IReadOnlyList<AppliedTweak> pendientes)
    {
        char letra = info.Letter ?? 'C';
        bool hayPaginacion = false;   // no se lee marca.Visible: devuelve false mientras el grupo (o la ventana) no se muestra y la fila del destino quedaba oculta
        foreach (var (k, (marca, detalle)) in _filasTweak)
        {
            var lim = info.Limiters.FirstOrDefault(x => x.Kind == k);
            bool yaHecho = pendientes.Any(p => p.Kind == k);
            marca.Visible = detalle.Visible = lim is not null && !yaHecho;
            if (k == SystemTweak.PagingFile) hayPaginacion = lim is not null && !yaHecho;
            if (lim is null) continue;
            var clave = "achicar.tweak." + k.ToString().ToLowerInvariant();
            marca.Text = k switch
            {
                SystemTweak.PagingFile => Textos.T(clave + ".titulo", letra, lim.Bytes is { } b ? Formato.Bytes(b) : "-"),
                SystemTweak.Hibernation => Textos.T(clave + ".titulo", lim.Bytes is { } h ? Formato.Bytes(h) : "-"),
                _ => Textos.T(clave + ".titulo", lim.Count),
            };
            marca.AccessibleName = marca.Text;
            detalle.Text = Textos.T(clave + ".que", letra) + Environment.NewLine + Textos.T(clave + ".revierte");
            detalle.AccessibleName = detalle.Text;
        }
        var pag = _filasTweak[SystemTweak.PagingFile];
        _destinoPag.Items.Clear();
        _destinoPag.Items.Add(Textos.T("achicar.paging.ninguna"));
        foreach (var d in DestinosPaginacion(letra)) _destinoPag.Items.Add(d + ":");
        _destinoPag.SelectedIndex = _destinoPag.Items.Count > 1 ? 1 : 0;
        _pagDestino.Visible = hayPaginacion;
        bool hayPend = pendientes.Count > 0;
        _restaurar.Visible = hayPend;
        _grupo.Visible = info.Limiters.Count > 0 || hayPend;
        _estadoTweaks.Text = hayPend ? Textos.T("achicar.pendientes", string.Join(", ", pendientes.Select(p => Textos.T("achicar.tweak.nombre." + p.Kind.ToString().ToLowerInvariant())))) : "";
    }

    private static IEnumerable<char> DestinosPaginacion(char sistema)
    {
        try
        {
            return DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady && d.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
                .Select(d => char.ToUpperInvariant(d.Name[0])).Where(c => c != char.ToUpperInvariant(sistema)).ToList();
        }
        catch (IOException) { return Array.Empty<char>(); }
    }

    // ---- cambios opcionales ----

    private char? DestinoPaginacion => _destinoPag.SelectedIndex > 0 ? ((string)_destinoPag.SelectedItem!)[0] : null;

    private async Task AplicarTweaksAsync()
    {
        var svc = S.Achicar; var info = _info;
        if (svc is null || info is null) return;
        var marcados = _filasTweak.Where(x => x.Value.Marca.Visible && x.Value.Marca.Checked).Select(x => x.Key).ToList();
        if (marcados.Count == 0) { _estadoTweaks.Text = Textos.T("achicar.tweak.nada"); return; }
        char letra = info.Letter ?? 'C';
        var detalle = string.Join(Environment.NewLine + Environment.NewLine, marcados.Select(k =>
        {
            var clave = "achicar.tweak." + k.ToString().ToLowerInvariant();
            return "• " + _filasTweak[k].Marca.Text + Environment.NewLine + Textos.T(clave + ".que", letra) + Environment.NewLine + Textos.T(clave + ".revierte");
        }));
        if (MessageBox.Show(this, Textos.T("achicar.tweak.confirma", detalle), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

        _grupo.Enabled = false;
        var destino = DestinoPaginacion;
        var lineas = new List<string>(); bool reiniciar = false;
        foreach (var k in marcados)
        {
            var nombre = Textos.T("achicar.tweak.nombre." + k.ToString().ToLowerInvariant());
            try
            {
                reiniciar |= await Task.Run(() => svc.ApplyTweak(k, letra, k == SystemTweak.PagingFile ? destino : null));
                lineas.Add(Textos.T("achicar.tweak.ok", nombre));
            }
            catch (Exception e) { lineas.Add(Textos.T("achicar.tweak.fallo", nombre, e.Message)); }
        }
        if (reiniciar) lineas.Add(Textos.T("achicar.tweak.reiniciar"));
        await RecalcularAsync();
        _grupo.Enabled = true;
        _estadoTweaks.Text = string.Join(Environment.NewLine, lineas);
        _estadoTweaks.Height = 20 + 18 * lineas.Count + (reiniciar ? 40 : 0);
    }

    private async Task RestaurarAsync()
    {
        var svc = S.Achicar;
        if (svc is null) return;
        var pend = svc.Pending();
        if (pend.Count == 0) { await RecalcularAsync(); return; }
        var nombres = string.Join(", ", pend.Select(p => Textos.T("achicar.tweak.nombre." + p.Kind.ToString().ToLowerInvariant())));
        if (MessageBox.Show(this, Textos.T("achicar.restaurar.confirma", nombres), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        _grupo.Enabled = false;
        var r = await Task.Run(svc.RestoreAll);
        string N(SystemTweak k) => Textos.T("achicar.tweak.nombre." + k.ToString().ToLowerInvariant());
        var lineas = new List<string>();
        if (r.Restored.Count > 0) lineas.Add(Textos.T("achicar.restaurar.ok", string.Join(", ", r.Restored.Select(N))));
        if (r.Irreversible.Count > 0) lineas.Add(Textos.T("achicar.restaurar.irrev", string.Join(", ", r.Irreversible.Select(N))));
        foreach (var (k, e) in r.Failed) lineas.Add(Textos.T("achicar.restaurar.fallo", N(k), e));
        if (r.NeedsReboot) lineas.Add(Textos.T("achicar.restaurar.reiniciar"));
        await RecalcularAsync();
        _grupo.Enabled = true;
        _estadoTweaks.Text = string.Join(Environment.NewLine, lineas);
        _estadoTweaks.Height = 20 + 18 * lineas.Count;
    }

    /// <summary>Solo para pruebas: la fila "Mover el archivo de paginación a:" con su lista.</summary>
    internal Control FilaDestinoPaginacion => _pagDestino;

    /// <summary>Solo para capturas: muestra todo el contenido sin desplazar.</summary>
    internal void ExpandirParaCaptura() { ClientSize = new Size(ClientSize.Width, 1330); _raiz.Height = 1080; }

    // ---- campos ----

    private void ActualizarTexto()
    {
        long nuevo = _barra.ValorMiB * MiB;
        _tamanoTexto.Text = Formato.Bytes(nuevo);
        long libera = Math.Max(0, (_info?.Current ?? nuevo) - nuevo);
        _libera.Text = Formato.Bytes(libera);
    }

    private void AlCambiarCrear()
    {
        foreach (Control c in new Control[] { _filaFs, _fs, _filaEtiqueta, _etiqueta, _filaLetra, _letra }) c.Visible = _crear.Checked;
    }

    protected override IOperacionUi Armar()
    {
        var svc = S.Achicar ?? throw new ValidacionOp(Textos.T("ui.op.sinservicio"));
        if (_sys is null) throw new ValidacionOp(Textos.T("achicar.err.sinsistema"));
        if (!_listo || _info is null) throw new ValidacionOp(Textos.T("achicar.leyendo"));
        long nuevo = _barra.ValorMiB * MiB;
        if (_rango.Error(_barra.ValorMiB) is { } e) throw new ValidacionOp(Textos.T(e, _rango.MinMiB, _rango.MaxMiB));
        if (nuevo >= _info.Current) throw new ValidacionOp(Textos.T("achicar.val.menor", Formato.Bytes(_info.Current)));
        NewPartitionSpec? spec = null;
        if (_crear.Checked)
        {
            var etq = string.IsNullOrWhiteSpace(_etiqueta.Text) ? null : _etiqueta.Text.Trim();
            char? letra = _letra.SelectedIndex > 0 ? ((string)_letra.SelectedItem!)[0] : null;
            spec = new NewPartitionSpec(Fs ?? VolumeFileSystem.Ntfs, etq, letra);
        }
        return new OperacionAchicar(svc, new ShrinkSystemRequest(_sys, nuevo, spec));
    }
}
