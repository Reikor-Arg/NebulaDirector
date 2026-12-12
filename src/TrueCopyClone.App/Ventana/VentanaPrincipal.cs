using System.Collections.Concurrent;
using System.Diagnostics;
using TrueCopyClone.Core.Contracts;
using LogLevel = TrueCopyClone.Core.Contracts.LogLevel;

namespace TrueCopyClone.App.Ventana;

internal sealed class VentanaPrincipal : Form
{
    private readonly Servicios _s;
    private readonly IReadOnlyList<string> _privilegiosFaltantes;

    // Cabecera
    private readonly ComboBox _idioma = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120, Anchor = AnchorStyles.Right };

    // Copia
    private readonly SelectorRuta _origen = new();
    private readonly SelectorRuta _destino = new();
    private readonly ComboBox _conflictos = new() { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right };
    private readonly CheckBox _instantanea = new() { Checked = true, AutoSize = true };

    // Clon
    private readonly ComboBox _discoOrigen = new() { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right };
    private readonly ComboBox _discoDestino = new() { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right };
    private readonly ComboBox _convertir = new() { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right };
    private readonly Button _refrescar = new() { AutoSize = true, MinimumSize = new Size(140, 27) };

    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };

    // Progreso
    private readonly ProgressBar _barra = new() { Dock = DockStyle.Fill, Minimum = 0, Maximum = 1000 };
    private readonly Label _fase = new() { AutoSize = true };
    private readonly Label _bytes = new() { AutoSize = true };
    private readonly Label _item = new() { Dock = DockStyle.Fill, AutoEllipsis = true };
    private readonly TextBox _log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };
    private readonly Button _iniciar = new() { AutoSize = true, MinimumSize = new Size(120, 32) };
    private readonly Button _cancelar = new() { AutoSize = true, MinimumSize = new Size(120, 32), Enabled = false };
    private readonly Button _verInforme = new() { AutoSize = true, MinimumSize = new Size(140, 32), Enabled = false };

    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 200 };
    private readonly ConcurrentQueue<string> _pendienteLog = new();
    private volatile ProgressInfo? _ultimoProgreso;

    private IReadOnlyList<DiskInfo> _discos = Array.Empty<DiskInfo>();
    private CancellationTokenSource? _cts;
    private string? _rutaInforme;
    private bool _enCurso;

    /// <summary>True si se cerró para recrearla con otro idioma.</summary>
    public bool Reiniciar { get; private set; }

    public VentanaPrincipal(Servicios servicios, IReadOnlyList<string> privilegiosFaltantes)
    {
        _s = servicios;
        _privilegiosFaltantes = privilegiosFaltantes;

        Text = Textos.T("app.titulo");
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(820, 700);
        MinimumSize = new Size(720, 640);
        StartPosition = FormStartPosition.CenterScreen;

        Construir();
        Load += (_, _) => { };
        Shown += AlMostrar;
        FormClosing += AlCerrar;
        _timer.Tick += (_, _) => RefrescarProgreso();
        _timer.Start();
    }

    // ---------- construcción ----------

    private void Construir()
    {
        var raiz = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12) };
        raiz.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        raiz.RowStyles.Add(new RowStyle(SizeType.Absolute, 215));
        raiz.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // Cabecera: idioma
        var cab = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, AutoSize = true };
        cab.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        cab.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        cab.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        cab.Controls.Add(new Label { Text = Textos.T("idioma.etiqueta"), AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(3, 6, 3, 3) }, 1, 0);
        _idioma.Items.AddRange(new object[] { "Español", "English" });
        _idioma.SelectedIndex = Textos.Idioma == "en" ? 1 : 0;
        _idioma.SelectedIndexChanged += AlCambiarIdioma;
        cab.Controls.Add(_idioma, 2, 0);
        raiz.Controls.Add(cab, 0, 0);

        _tabs.TabPages.Add(ConstruirCopia());
        _tabs.TabPages.Add(ConstruirClon());
        raiz.Controls.Add(_tabs, 0, 1);

        raiz.Controls.Add(ConstruirProgreso(), 0, 2);
        Controls.Add(raiz);
    }

    private static TableLayoutPanel Rejilla(int filas)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = filas, Padding = new Padding(8) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < filas; i++) t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        return t;
    }

    private static Label Etiqueta(string clave) =>
        new() { Text = Textos.T(clave), AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 12, 8) };

    private TabPage ConstruirCopia()
    {
        var t = Rejilla(4);
        t.Controls.Add(Etiqueta("origen"), 0, 0); t.Controls.Add(_origen, 1, 0);
        t.Controls.Add(Etiqueta("destino"), 0, 1); t.Controls.Add(_destino, 1, 1);
        _conflictos.Items.AddRange(new object[] { Textos.T("copia.conf.preguntar"), Textos.T("copia.conf.auto") });
        _conflictos.SelectedIndex = 0;
        t.Controls.Add(Etiqueta("copia.conflictos"), 0, 2); t.Controls.Add(_conflictos, 1, 2);
        _instantanea.Text = Textos.T("copia.instantanea");
        t.Controls.Add(_instantanea, 1, 3);
        var p = new TabPage(Textos.T("tab.copia"));
        p.Controls.Add(t);
        return p;
    }

    private TabPage ConstruirClon()
    {
        var t = Rejilla(4);
        t.Controls.Add(Etiqueta("clon.origen"), 0, 0); t.Controls.Add(_discoOrigen, 1, 0);
        t.Controls.Add(Etiqueta("clon.destino"), 0, 1); t.Controls.Add(_discoDestino, 1, 1);
        _convertir.Items.AddRange(new object[] { Textos.T("clon.conv.ninguna"), "MBR", "GPT" });
        _convertir.SelectedIndex = 0;
        t.Controls.Add(Etiqueta("clon.convertir"), 0, 2); t.Controls.Add(_convertir, 1, 2);
        _refrescar.Text = Textos.T("btn.refrescar");
        _refrescar.Click += async (_, _) => await CargarDiscosAsync();
        t.Controls.Add(_refrescar, 1, 3);
        var p = new TabPage(Textos.T("tab.clon"));
        p.Controls.Add(t);
        return p;
    }

    private Control ConstruirProgreso()
    {
        var g = new GroupBox { Text = Textos.T("progreso.titulo"), Dock = DockStyle.Fill, Padding = new Padding(8) };
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6 };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < 4; i++) t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        t.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _barra.Height = 22; _barra.MinimumSize = new Size(0, 22);
        _fase.Text = Textos.T("progreso.inactivo");
        t.Controls.Add(_fase, 0, 0);
        t.Controls.Add(_barra, 0, 1);
        t.Controls.Add(_bytes, 0, 2);
        t.Controls.Add(_item, 0, 3);
        t.Controls.Add(_log, 0, 4);

        _iniciar.Text = Textos.T("btn.iniciar");
        _cancelar.Text = Textos.T("btn.cancelar");
        _verInforme.Text = Textos.T("btn.informe");
        _iniciar.Click += async (_, _) => await IniciarAsync();
        _cancelar.Click += (_, _) => { _cts?.Cancel(); _cancelar.Enabled = false; };
        _verInforme.Click += (_, _) => AbrirInforme();
        var botones = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = new Padding(0, 8, 0, 0) };
        botones.Controls.AddRange(new Control[] { _iniciar, _cancelar, _verInforme });
        t.Controls.Add(botones, 0, 5);

        g.Controls.Add(t);
        AcceptButton = null;
        return g;
    }

    // ---------- arranque / cierre ----------

    private async void AlMostrar(object? sender, EventArgs e)
    {
        if (_privilegiosFaltantes.Count > 0)
            MessageBox.Show(this, Textos.T("priv.faltan", string.Join(", ", _privilegiosFaltantes)), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        await CargarDiscosAsync();
    }

    private void AlCerrar(object? sender, FormClosingEventArgs e)
    {
        if (_enCurso)
        {
            e.Cancel = true;
            MessageBox.Show(this, Textos.T("cerrar.enuso"), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        _timer.Stop();
    }

    private void AlCambiarIdioma(object? sender, EventArgs e)
    {
        var codigo = _idioma.SelectedIndex == 1 ? "en" : "es";
        if (codigo == Textos.Idioma) return;
        if (_enCurso) { _idioma.SelectedIndex = Textos.Idioma == "en" ? 1 : 0; return; }
        new ConfigApp { Idioma = codigo }.Guardar();
        Textos.Establecer(codigo);
        Reiniciar = true;     // Program recrea la ventana con los textos nuevos
        Close();
    }

    private async Task CargarDiscosAsync()
    {
        try
        {
            _refrescar.Enabled = false;
            _discos = await Task.Run(() => _s.Discos.GetDisks());
        }
        catch (Exception ex)
        {
            _discos = Array.Empty<DiskInfo>();
            Registrar(LogLevel.Error, Textos.T("error.cargadiscos", ex.Message));
        }
        finally { _refrescar.Enabled = true; }

        _discoOrigen.Items.Clear(); _discoDestino.Items.Clear();
        foreach (var d in _discos)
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

    // ---------- operación ----------

    private async Task IniciarAsync()
    {
        var esCopia = _tabs.SelectedIndex == 0;
        if (esCopia && !ValidarCopia()) return;
        if (!esCopia && !ValidarClon()) return;

        ClonePlan? plan = null;
        if (!esCopia)
        {
            try
            {
                var o = ((ItemDisco)_discoOrigen.SelectedItem!).Disco.Number;
                var d = ((ItemDisco)_discoDestino.SelectedItem!).Disco.Number;
                PartitionStyleKind? conv = _convertir.SelectedIndex switch { 1 => PartitionStyleKind.Mbr, 2 => PartitionStyleKind.Gpt, _ => null };
                plan = await Task.Run(() => _s.Clon.Plan(new CloneOptions(o, d, conv)));
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
        }

        // Chequeo de salud previo (los motores no lo hacen).
        EstablecerEnCurso(true);
        _fase.Text = Textos.T("salud.chequeando");
        IReadOnlyList<int> numeros = esCopia
            ? await Task.Run(() => Operaciones.DiscosDeRutas(_s, _origen.Ruta, _destino.Ruta))
            : new[] { plan!.Source.Number, plan.Destination.Number };
        var salud = await Task.Run(() => Operaciones.ChequearSalud(_s, numeros));
        if (Operaciones.HayProblemas(salud) && !Dialogos.PreguntarSeguirPorSalud(this, salud))
        {
            EstablecerEnCurso(false);
            _fase.Text = Textos.T("progreso.inactivo");
            return;
        }
        if (!esCopia && !Dialogos.ConfirmarClon(this, plan!))
        {
            EstablecerEnCurso(false);
            _fase.Text = Textos.T("progreso.inactivo");
            return;
        }

        _log.Clear(); _barra.Value = 0; _rutaInforme = null; _verInforme.Enabled = false;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var sink = new ProgresoVentana(this);
        Report? informe = null;
        try
        {
            if (esCopia)
            {
                var opciones = new CopyOptions(_origen.Ruta, _destino.Ruta,
                    _conflictos.SelectedIndex == 0 ? ConflictMode.Ask : ConflictMode.Automatic, _instantanea.Checked);
                informe = await Task.Run(() => _s.Copia.RunAsync(opciones, new ResolverVentana(this), sink, ct));
            }
            else
            {
                informe = await Task.Run(() => _s.Clon.RunAsync(plan!, sink, ct));
            }
        }
        catch (OperationCanceledException) { Registrar(LogLevel.Warning, Textos.T("fin.cancelado")); }
        catch (Exception ex)
        {
            Registrar(LogLevel.Error, Textos.T("error.generico", ex.Message));
            MessageBox.Show(this, Textos.T("error.generico", ex.Message), Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        RefrescarProgreso();
        if (informe is not null) Terminar(informe, salud);
        _cts.Dispose(); _cts = null;
        EstablecerEnCurso(false);
    }

    private void Terminar(Report informe, IReadOnlyList<DiskHealth> salud)
    {
        try
        {
            _rutaInforme = Operaciones.EscribirInforme(_s, informe, salud);
            _verInforme.Enabled = true;
        }
        catch (Exception ex) { Registrar(LogLevel.Error, Textos.T("fin.informe.error", ex.Message)); }

        var resumen = Operaciones.Resumen(informe);
        if (_rutaInforme is not null) resumen += Environment.NewLine + Textos.T("fin.informe", _rutaInforme);
        Registrar(informe.Aborted || informe.Entries.Any(e => e.Status == ReportStatus.Failed) ? LogLevel.Warning : LogLevel.Info, resumen);
        _fase.Text = Textos.T(informe.Aborted ? "fin.estado.abortado" : "fin.estado.listo");
        RefrescarLog();
        MessageBox.Show(this, resumen, Textos.T("fin.titulo"), MessageBoxButtons.OK,
            Operaciones.CodigoSalida(informe) == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }

    private bool ValidarCopia()
    {
        string o = _origen.Ruta, d = _destino.Ruta;
        if (!Directory.Exists(o) || !Directory.Exists(d))
        {
            MessageBox.Show(this, Textos.T("error.rutas"), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        if (string.Equals(Path.GetFullPath(o).TrimEnd('\\'), Path.GetFullPath(d).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, Textos.T("error.iguales"), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        return true;
    }

    private bool ValidarClon()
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

    private void EstablecerEnCurso(bool enCurso)
    {
        _enCurso = enCurso;
        _iniciar.Enabled = !enCurso;
        _cancelar.Enabled = enCurso;
        _tabs.Enabled = !enCurso;
        _idioma.Enabled = !enCurso;
    }

    private void AbrirInforme()
    {
        if (_rutaInforme is null) return;
        try
        {
            // Con explorer.exe (ruta absoluta) el informe lo abre el shell del usuario, no este proceso elevado.
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            Process.Start(new ProcessStartInfo(explorer) { UseShellExecute = false, ArgumentList = { _rutaInforme } });
        }
        catch (Exception ex) { Registrar(LogLevel.Error, Textos.T("error.generico", ex.Message)); }
    }

    // ---------- progreso (se acumula desde otros hilos y se pinta en el hilo de la UI) ----------

    internal void Registrar(LogLevel nivel, string mensaje) =>
        _pendienteLog.Enqueue($"{DateTime.Now:HH:mm:ss} [{nivel}] {mensaje}");

    private void RefrescarProgreso()
    {
        var p = _ultimoProgreso;
        if (p is not null)
        {
            _barra.Value = (int)Math.Clamp(Formato.Porcentaje(p) * 10, 0, 1000);
            _fase.Text = $"{p.Phase} - {Formato.Porcentaje(p):0.0} %";
            _bytes.Text = Textos.T("progreso.bytes", Formato.Bytes(p.BytesDone), Formato.Bytes(p.BytesTotal),
                Formato.Bytes((long)p.BytesPerSecond), Formato.Restante(p));
            _item.Text = Textos.T("progreso.item", p.CurrentItem ?? "-");
        }
        RefrescarLog();
    }

    private void RefrescarLog()
    {
        if (_pendienteLog.IsEmpty) return;
        var sb = new System.Text.StringBuilder();
        while (_pendienteLog.TryDequeue(out var l)) sb.AppendLine(l);
        _log.AppendText(sb.ToString());
    }

    private sealed class ProgresoVentana : IProgressSink
    {
        private readonly VentanaPrincipal _v;
        public ProgresoVentana(VentanaPrincipal v) => _v = v;
        public void Report(ProgressInfo p) => _v._ultimoProgreso = p;
        public void Log(LogLevel level, string message) => _v.Registrar(level, message);
    }

    /// <summary>El motor llama desde su hilo; el diálogo se abre en el hilo de la UI y el motor espera la respuesta.</summary>
    private sealed class ResolverVentana : IConflictResolver
    {
        private readonly VentanaPrincipal _v;
        public ResolverVentana(VentanaPrincipal v) => _v = v;

        public ConflictDecision Resolve(ConflictInfo info)
        {
            try
            {
                if (_v.IsDisposed) return new ConflictDecision(ConflictAction.Skip, true);
                return (ConflictDecision)_v.Invoke(new Func<ConflictDecision>(() => Dialogos.PreguntarConflicto(_v, info)));
            }
            catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException)
            {
                return new ConflictDecision(ConflictAction.Skip, true); // la ventana ya no está: no se pisa nada
            }
        }
    }
}
