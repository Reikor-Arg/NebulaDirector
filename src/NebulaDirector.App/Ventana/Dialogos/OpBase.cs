// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Consola;
using NebulaDirector.App.Estado;
using NebulaDirector.App.Ventana.Controles;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Ventana.DialogosOp;

/// <summary>Filas "etiqueta + campo" alineadas, para las páginas de campos de los diálogos.</summary>
internal sealed class Formulario : TableLayoutPanel
{
    public Formulario()
    {
        ColumnCount = 2;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Top;
        BackColor = Tema.Fondo;
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
    }

    public Label Fila(string etiqueta, Control campo)
    {
        var l = new Label { Text = etiqueta, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 8, 14, 8), ForeColor = Tema.TextoSuave };
        campo.Margin = new Padding(0, 4, 0, 4);
        if (campo is not CheckBox and not RadioButton) campo.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        campo.AccessibleName = etiqueta.TrimEnd(':');
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(l, 0, RowCount);
        Controls.Add(campo, 1, RowCount);
        RowCount++;
        return l;
    }

    /// <summary>Un control que ocupa las dos columnas.</summary>
    public void Ancha(Control c)
    {
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        if (c is not CheckBox and not RadioButton) c.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        Controls.Add(c, 0, RowCount);
        SetColumnSpan(c, 2);
        RowCount++;
    }
}

/// <summary>
/// Ventana de una operación de disco: campos, plan con advertencias, confirmación escribiendo la palabra si borra, progreso y resultado.
/// El plan y la aplicación corren fuera del hilo de la UI (leen el almacenamiento por WMI).
/// </summary>
internal abstract class DialogoOp : Form
{
    private enum Fase { Campos, Plan, Aplicando, Terminado }

    protected readonly Servicios S;
    private readonly Panel _cuerpo = new() { Dock = DockStyle.Fill, BackColor = Tema.Fondo, Padding = new Padding(22, 16, 22, 12) };
    private readonly Panel _paginaCampos = new() { Dock = DockStyle.Fill, BackColor = Tema.Fondo };
    private readonly Panel _paginaPlan = new() { Dock = DockStyle.Fill, BackColor = Tema.Fondo, Visible = false };
    private readonly Panel _paginaProgreso = new() { Dock = DockStyle.Fill, BackColor = Tema.Fondo, Visible = false };
    private readonly Label _descripcion = new() { Dock = DockStyle.Top, AutoSize = false, ForeColor = Tema.TextoSuave };
    private readonly Label _error = new() { Dock = DockStyle.Bottom, AutoSize = false, Height = 44, ForeColor = ColoresEstado.Malo, Visible = false };
    private readonly ListaPlan _lista = new() { Dock = DockStyle.Fill };
    private readonly Panel _confirmar = new() { Dock = DockStyle.Bottom, Height = 66, BackColor = Tema.Fondo, Visible = false };
    private readonly Panel _serieHost = new() { Dock = DockStyle.Fill, BackColor = Tema.Fondo, AutoScroll = true };
    private readonly List<(DiskInfo Disco, TextBox Campo)> _series = new();
    private readonly Label _pedido = new() { Dock = DockStyle.Top, Height = 24, ForeColor = ColoresEstado.Malo, TextAlign = ContentAlignment.BottomLeft };
    private readonly TextBox _palabra = new() { Dock = DockStyle.Top, BorderStyle = BorderStyle.FixedSingle };
    private readonly Label _estado = new() { Dock = DockStyle.Top, Height = 28, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ProgressBar _barra = new() { Dock = DockStyle.Top, Height = 14, Minimum = 0, Maximum = 1000, Style = ProgressBarStyle.Marquee };
    private readonly Label _resultado = new() { Dock = DockStyle.Top, AutoSize = false, Height = 96 };
    private readonly TextBox _detalle = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle, Visible = false, Font = new Font(FontFamily.GenericMonospace, 9f) };
    private readonly BotonTema _principal = new() { Primario = true, Size = new Size(140, 38), Disposicion = Disposicion.IconoIzquierda };
    private readonly BotonTema _secundario = new() { Contorno = true, Size = new Size(120, 38), Disposicion = Disposicion.IconoIzquierda };
    private readonly BotonTema _informe = new() { Contorno = true, Size = new Size(170, 38), Disposicion = Disposicion.IconoIzquierda, Visible = false };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 200 };
    private readonly ProgresoAcumulado _progreso = new();
    private readonly Label _titulo = new() { AutoSize = false, Dock = DockStyle.Top, Height = 34, TextAlign = ContentAlignment.BottomLeft };
    private readonly Label _subtitulo = new() { AutoSize = false, Dock = DockStyle.Top, Height = 26, TextAlign = ContentAlignment.TopLeft, ForeColor = Tema.TextoSuave };
    private Fase _fase = Fase.Campos;
    private IOperacionUi? _operacion;
    private PlanVista? _plan;
    private ResultadoOp? _resultadoFinal;
    private CancellationTokenSource? _cts;
    private bool _cancelando, _cancelarOfrecido;
    private readonly int _alto;

    /// <summary>True si se llegó a aplicar algo (aunque haya fallado a medias): quien abrió el diálogo tiene que releer los discos.</summary>
    public bool Aplicado { get; private set; }

    internal ResultadoOp? Resultado => _resultadoFinal;

    /// <summary>Para las pruebas: cuántos campos de serie pide la página del plan.</summary>
    internal int SeriesPedidasParaPrueba => _series.Count;

    /// <summary>Para las pruebas: aplica el plan sin pasar por el botón.</summary>
    internal Task AplicarParaPrueba() => AplicarAsync();

    /// <summary>Si la operación en curso se puede cancelar desde el diálogo: las largas (chkdsk y las de ZFS, Espacios, dinámicos y Conversión). Las de disco y partición son cortas y no se cortan a medias.</summary>
    protected virtual bool PuedeCancelar => _operacion is OperacionChequeo or OperacionRaidBase;

    /// <summary>Lo que se pregunta antes de cancelar.</summary>
    protected virtual string TextoCancelar => Textos.T("ui.dlg.cancelar.confirma");

    /// <summary>Para las pruebas: el diálogo dejó el botón Cancelar visible y activo mientras aplica.</summary>
    internal bool CancelarDisponible => _fase == Fase.Aplicando && _cancelarOfrecido && !_cancelando;

    /// <summary>Lo que hace el botón Cancelar mientras aplica: pregunta y, si se confirma, avisa a la operación por su token.</summary>
    internal void PedirCancelar()
    {
        if (_fase != Fase.Aplicando || _cts is null || _cancelando || !PuedeCancelar) return;
        if (!Dialogos.ConfirmarCancelar(this, TextoCancelar, Text)) return;
        _cancelando = true;
        _secundario.Enabled = false;
        _estado.Text = Textos.T("ui.dlg.cancelando");
        _cts.Cancel();
    }

    protected DialogoOp(Servicios servicios, string tituloClave, string descripcion, string? subtitulo = null, int alto = 480)
    {
        S = servicios;
        Text = Textos.T(tituloClave);
        Font = new Font(Tema.Familia, 9f);
        BackColor = Tema.Fondo;
        ForeColor = Tema.Texto;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(600, alto);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
        KeyPreview = true;
        AjusteVentana.Instalar(this);
        _alto = alto;

        _titulo.Text = Text;
        _titulo.Font = new Font(Tema.Familia, 14f, FontStyle.Bold);
        _subtitulo.Text = subtitulo ?? "";
        _descripcion.Text = descripcion;
        _descripcion.Height = descripcion.Length > 0 ? 54 : 0;
        _descripcion.Margin = new Padding(0);
        _principal.Text = Textos.T("ui.dlg.continuar");
        _secundario.Text = Textos.T("btn.cancelar");
        _informe.Text = Textos.T("btn.informe");
        _informe.Glifo = "";
        _pedido.Text = Textos.T("ui.dlg.confirmar", Operaciones.PalabraConfirmacion);
        _palabra.AccessibleName = _pedido.Text;
        _palabra.TextChanged += (_, _) => ActualizarPrincipal();
        _principal.Click += async (_, _) => await AlPrincipalAsync();
        _secundario.Click += (_, _) => AlSecundario();
        _informe.Click += (_, _) => AbrirInforme();
        _timer.Tick += (_, _) => Refrescar();
        FormClosing += AlCerrar;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape && _fase != Fase.Aplicando) { e.Handled = true; Close(); } };
    }

    /// <summary>La arma cada diálogo: valida lo cargado y devuelve la operación (lanza <see cref="ValidacionOp"/> si algo no sirve).</summary>
    protected abstract IOperacionUi Armar();

    /// <summary>Lo llama cada diálogo al final de su constructor, con sus campos ya creados (puede ser null si no tiene).</summary>
    protected void Montar(Control? campos)
    {
        // Encabezado
        var cab = new Panel { Dock = DockStyle.Top, Height = 78, BackColor = Tema.Superficie, Padding = new Padding(22, 8, 22, 6) };
        cab.Controls.Add(_subtitulo); cab.Controls.Add(_titulo);
        cab.Paint += (_, e) => { using var p = new Pen(Tema.Borde); e.Graphics.DrawLine(p, 0, cab.Height - 1, cab.Width, cab.Height - 1); };
        // Pie con los botones
        var pie = new Panel { Dock = DockStyle.Bottom, Height = 64, BackColor = Tema.Superficie };
        pie.Paint += (_, e) => { using var p = new Pen(Tema.Borde); e.Graphics.DrawLine(p, 0, 0, pie.Width, 0); };
        var botones = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(18, 12, 18, 0), BackColor = Tema.Superficie };
        botones.Controls.AddRange(new Control[] { _principal, _secundario, _informe });
        pie.Controls.Add(botones);

        // Página de campos
        // Unos campos con desplazamiento propio llenan el espacio (van primero: el que llena se acopla al final); los demás van arriba.
        bool llena = campos is ScrollableControl { AutoScroll: true };
        if (campos is not null && llena) { campos.Dock = DockStyle.Fill; _paginaCampos.Controls.Add(campos); }
        _paginaCampos.Controls.Add(_error);
        if (campos is not null && !llena) { campos.Dock = DockStyle.Top; _paginaCampos.Controls.Add(campos); }
        _paginaCampos.Controls.Add(_descripcion);
        // Página del plan
        _confirmar.Controls.Add(_serieHost); _confirmar.Controls.Add(_palabra); _confirmar.Controls.Add(_pedido);
        _paginaPlan.Controls.Add(_lista); _paginaPlan.Controls.Add(_confirmar);
        // Página de progreso y resultado
        _paginaProgreso.Controls.Add(_detalle); _paginaProgreso.Controls.Add(_resultado); _paginaProgreso.Controls.Add(_barra); _paginaProgreso.Controls.Add(_estado);

        _cuerpo.Controls.Add(_paginaCampos); _cuerpo.Controls.Add(_paginaPlan); _cuerpo.Controls.Add(_paginaProgreso);
        // Si la ventana queda más baja que lo preferido, el cuerpo se desplaza; el encabezado y los botones quedan fijos.
        Controls.Add(AjusteVentana.Desplazable(_cuerpo, _alto - cab.Height - pie.Height)); Controls.Add(pie); Controls.Add(cab);
        _principal.TabIndex = 0; _secundario.TabIndex = 1;
        _timer.Start();
        MostrarFase(Fase.Campos);
    }

    // ---- flujo ----

    private async Task AlPrincipalAsync()
    {
        switch (_fase)
        {
            case Fase.Campos: await PlanearAsync(); break;
            case Fase.Plan: await AplicarAsync(); break;
            case Fase.Terminado: Close(); break;
        }
    }

    private void AlSecundario()
    {
        if (_fase == Fase.Plan) { _palabra.Clear(); MostrarFase(Fase.Campos); }
        else if (_fase == Fase.Aplicando) PedirCancelar();
        else Close();
    }

    private void MostrarError(string? mensaje)
    {
        _error.Text = mensaje ?? "";
        _error.Visible = !string.IsNullOrEmpty(mensaje);
    }

    private async Task PlanearAsync()
    {
        MostrarError(null);
        IOperacionUi op;
        try { op = Armar(); }
        catch (ValidacionOp e) { MostrarError(e.Message); return; }

        _principal.Enabled = _secundario.Enabled = false;
        _paginaCampos.Enabled = false;
        _principal.Text = Textos.T("ui.dlg.revisando");
        try { _plan = await op.PlanearAsync(); _operacion = op; }
        catch (Exception e)
        {
            _plan = null;
            MostrarError(e.Message);
        }
        _paginaCampos.Enabled = true;
        _principal.Text = Textos.T("ui.dlg.continuar");
        _principal.Enabled = _secundario.Enabled = true;
        if (_plan is null) return;
        _lista.Poner(_plan);
        _palabra.Clear();
        ArmarSeries();
        MostrarFase(Fase.Plan);
    }

    /// <summary>Si la operación borra discos enteros, además de la palabra se pide la serie de cada uno (como la consola con --confirm-serial).</summary>
    private void ArmarSeries()
    {
        _series.Clear();
        _serieHost.Controls.Clear();
        var discos = _plan is { Destructivo: true } && _operacion is IConfirmaSeries c ? c.DiscosAConfirmar : Array.Empty<DiskInfo>();
        for (int i = discos.Count - 1; i >= 0; i--)   // el último que se agrega se acopla primero: se agregan al revés para que queden en orden
        {
            var d = discos[i];
            var etq = Textos.T(SerieDestino.UsaUniqueId(d) ? "ui.dlg.serie.uid" : "ui.dlg.serie", d.Number, d.Model);
            var campo = new TextBox { Dock = DockStyle.Top, BorderStyle = BorderStyle.FixedSingle, AccessibleName = etq };
            var label = new Label { Text = etq, Dock = DockStyle.Top, Height = 22, ForeColor = ColoresEstado.Malo, TextAlign = ContentAlignment.BottomLeft };
            campo.TextChanged += (_, _) => ActualizarPrincipal();
            _serieHost.Controls.Add(campo); _serieHost.Controls.Add(label);
            _series.Insert(0, (d, campo));
        }
        _confirmar.Height = 66 + Math.Min(discos.Count, 3) * 54;
    }

    private bool ConfirmacionCompleta() =>
        Confirmacion.Coincide(_palabra.Text, Operaciones.PalabraConfirmacion) && _series.All(s => SerieDestino.Coincide(s.Disco, s.Campo.Text));

    private async Task AplicarAsync()
    {
        if (_operacion is null || _plan is null) return;
        if (_plan.Destructivo && !ConfirmacionCompleta()) return;
        if (_plan.Destructivo && _operacion is IConfirmaSeries confirma) confirma.GuardarConfirmacion(_palabra.Text, _series.Select(s => s.Campo.Text.Trim()).ToList());
        Aplicado = true;
        _estado.Text = Textos.T("ui.dlg.aplicando");
        _estado.ForeColor = Tema.Texto;
        _barra.Style = ProgressBarStyle.Marquee;
        _resultado.Text = ""; _detalle.Visible = false;
        _cancelando = false;
        using (_cts = new CancellationTokenSource())
        {
            MostrarFase(Fase.Aplicando);
            ResultadoOp r;
            try { r = await _operacion.AplicarAsync(_progreso, _cts.Token); }
            catch (Exception e) { r = new ResultadoOp(false, Textos.T("error.generico", e.Message)); }
            Refrescar();
            _resultadoFinal = r;
            Terminar(r);
        }
        _cts = null;
    }

    private void Terminar(ResultadoOp r)
    {
        _barra.Style = ProgressBarStyle.Continuous;
        _barra.Value = r.Ok ? _barra.Maximum : 0;
        _estado.Text = Textos.T(r.Ok ? "ui.dlg.terminado" : "ui.dlg.fallo");
        _estado.ForeColor = r.Ok ? ColoresEstado.Bueno : ColoresEstado.Malo;
        _resultado.Text = r.Texto;
        _resultado.Height = string.IsNullOrEmpty(r.Detalle) ? 140 : 70;
        if (!string.IsNullOrEmpty(r.Detalle)) { _detalle.Text = r.Detalle; _detalle.Visible = true; }
        _rutaInforme = r.RutaInforme;
        MostrarFase(Fase.Terminado);
        AlTerminar(r);
    }

    /// <summary>Se llama cuando la operación terminó y el resultado ya está en pantalla (el asistente de bóvedas abre acá el paso del kit).</summary>
    protected virtual void AlTerminar(ResultadoOp r) { }

    private string? _rutaInforme;

    private void AbrirInforme()
    {
        if (_rutaInforme is null) return;
        try { Explorador.Abrir(_rutaInforme); }
        catch (Exception e) { _estado.Text = Textos.T("error.generico", e.Message); }
    }

    private void MostrarFase(Fase f)
    {
        _fase = f;
        _paginaCampos.Visible = f == Fase.Campos;
        _paginaPlan.Visible = f == Fase.Plan;
        _paginaProgreso.Visible = f is Fase.Aplicando or Fase.Terminado;
        _confirmar.Visible = f == Fase.Plan && _plan is { Destructivo: true };
        _cancelarOfrecido = f == Fase.Aplicando && PuedeCancelar;
        _secundario.Visible = f is Fase.Campos or Fase.Plan || _cancelarOfrecido;
        _secundario.Enabled = !(f == Fase.Aplicando && _cancelando);
        _secundario.Text = Textos.T(f == Fase.Plan ? "ui.dlg.atras" : "btn.cancelar");
        _informe.Visible = f == Fase.Terminado && _rutaInforme is not null;
        _principal.Text = Textos.T(f switch { Fase.Campos => "ui.dlg.continuar", Fase.Plan => "ui.dlg.aplicar", Fase.Aplicando => "ui.dlg.aplicando", _ => "ui.dlg.cerrar" });
        ActualizarPrincipal();
        if (f == Fase.Plan && _confirmar.Visible) _palabra.Focus();
    }

    private void ActualizarPrincipal() =>
        _principal.Enabled = _fase switch
        {
            Fase.Aplicando => false,
            Fase.Plan => _plan is { Destructivo: false } || ConfirmacionCompleta(),
            _ => true,
        };

    private void Refrescar()
    {
        var p = _progreso.Ultimo;
        if (p is not null && _fase == Fase.Aplicando)
        {
            double pct = Formato.Porcentaje(p);
            if (_barra.Style != ProgressBarStyle.Continuous) _barra.Style = ProgressBarStyle.Continuous;
            _barra.Value = (int)Math.Clamp(pct * 10, 0, 1000);
            _estado.Text = _cancelando ? Textos.T("ui.dlg.cancelando") : $"{p.Phase} - {pct:0} %";
            _resultado.ForeColor = Tema.TextoSuave;
            _resultado.Text = p.BytesTotal > 0 ? Textos.T("progreso.bytes", Formato.Bytes(p.BytesDone), Formato.Bytes(p.BytesTotal), Formato.Bytes((long)p.BytesPerSecond), Formato.Restante(p))
                + (string.IsNullOrEmpty(p.CurrentItem) ? "" : Environment.NewLine + Textos.T("progreso.item", p.CurrentItem)) : p.CurrentItem ?? "";
        }
        _progreso.TomarLog();   // este diálogo no muestra el registro; solo evita que se acumule
    }

    private void AlCerrar(object? sender, FormClosingEventArgs e)
    {
        if (_fase == Fase.Aplicando)
        {
            e.Cancel = true;
            MessageBox.Show(this, Textos.T("cerrar.enuso"), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        _timer.Stop();
    }

    /// <summary>Para las pruebas y capturas: deja el diálogo en la página del plan sin pasar por Windows.</summary>
    internal void MostrarPlanDePrueba(PlanVista plan, IOperacionUi? operacion = null)
    {
        _plan = plan; _operacion = operacion; _lista.Poner(plan); ArmarSeries(); MostrarFase(Fase.Plan);
    }

    internal void MostrarProgresoDePrueba(ProgressInfo p, IOperacionUi? operacion = null)
    {
        if (operacion is not null) _operacion = operacion;   // con una operación larga se ve el botón Cancelar
        _progreso.Report(p); _estado.Text = ""; MostrarFase(Fase.Aplicando); Refrescar();
    }

    internal void MostrarResultadoDePrueba(ResultadoOp r) { _plan = null; Terminar(r); }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _timer.Dispose(); _principal.Dispose(); }
        base.Dispose(disposing);
    }
}

/// <summary>Diálogo de una operación de IDiskOps: cada uno solo arma su <see cref="DiskOpRequest"/>.</summary>
internal abstract class OpDisco : DialogoOp
{
    protected OpDisco(Servicios servicios, string tituloClave, string descripcion, string? subtitulo = null, int alto = 480)
        : base(servicios, tituloClave, descripcion, subtitulo, alto) { }

    protected abstract DiskOpRequest ArmarPedido();

    protected sealed override IOperacionUi Armar() =>
        new OperacionDisco(S.Ops ?? throw new ValidacionOp(Textos.T("ui.op.sinservicio")), ArmarPedido());

    protected static string SubtituloDisco(DiskView d) => Descripciones.Disco(d);

    protected static string SubtituloParticion(DiskView d, PartitionView p) =>
        Textos.T("ui.op.subtitulo.part", p.Info.Number, d.Disk.Number, Descripciones.Nombre(p), Formato.Bytes(p.Info.Length));

    protected static ComboBox Combo(IEnumerable<object> items, int elegido = 0)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        c.Items.AddRange(items.ToArray());
        if (c.Items.Count > 0) c.SelectedIndex = Math.Clamp(elegido, 0, c.Items.Count - 1);
        return c;
    }

    protected static TextBox Texto(int max, string? inicial = null) =>
        new() { MaxLength = max, BorderStyle = BorderStyle.FixedSingle, Text = inicial ?? "" };
}
