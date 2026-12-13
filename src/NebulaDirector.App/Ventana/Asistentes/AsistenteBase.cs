// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Concurrent;
using System.Diagnostics;
using NebulaDirector.App.Ventana.Controles;
using NebulaDirector.Core.Contracts;
using LogLevel = NebulaDirector.Core.Contracts.LogLevel;

namespace NebulaDirector.App.Ventana.Asistentes;

/// <summary>Lo que un asistente hace después de validar: qué discos chequear, cómo confirmar y cómo correr.</summary>
internal sealed record Operacion(Func<IReadOnlyList<int>> Discos, Func<bool> Confirmar, Func<IProgressSink, CancellationToken, Task<Report>> Ejecutar);

/// <summary>Ventana de un asistente: campos propios arriba + progreso, registro y botones comunes (la lógica que antes estaba en la ventana única).</summary>
internal abstract class AsistenteBase : Form
{
    protected readonly Servicios S;

    private readonly ProgressBar _barra = new() { Dock = DockStyle.Fill, Minimum = 0, Maximum = 1000 };
    private readonly Label _fase = new() { AutoSize = true };
    private readonly Label _bytes = new() { AutoSize = true };
    private readonly Label _item = new() { Dock = DockStyle.Fill, AutoEllipsis = true };
    private readonly TextBox _log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };
    private readonly BotonTema _iniciar = new() { Primario = true, Disposicion = Disposicion.IconoIzquierda, Size = new Size(130, 38), Glifo = "" };
    private readonly BotonTema _cancelar = new() { Contorno = true, Disposicion = Disposicion.IconoIzquierda, Size = new Size(130, 38), Glifo = "", Enabled = false };
    private readonly BotonTema _verInforme = new() { Contorno = true, Disposicion = Disposicion.IconoIzquierda, Size = new Size(170, 38), Glifo = "", Enabled = false };
    private readonly FlowLayoutPanel _botones = new() { FlowDirection = FlowDirection.LeftToRight, BackColor = Tema.Superficie };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 200 };
    private readonly ConcurrentQueue<string> _pendienteLog = new();
    private volatile ProgressInfo? _ultimoProgreso;
    private Control? _campos;
    private CancellationTokenSource? _cts;
    private string? _rutaInforme;
    private bool _enCurso;

    protected AsistenteBase(Servicios servicios, string tituloClave)
    {
        S = servicios;
        Text = Textos.T(tituloClave);
        Font = new Font(Tema.Familia, 9f);
        BackColor = Tema.Fondo;
        ForeColor = Tema.Texto;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(800, 700);
        MinimumSize = new Size(720, 620);
        ShowInTaskbar = false;
        MinimizeBox = false;
        AjusteVentana.Instalar(this);
        _timer.Tick += (_, _) => RefrescarProgreso();
        FormClosing += AlCerrar;
    }

    /// <summary>Lo llama el asistente al final de su constructor, cuando ya creó sus campos.</summary>
    protected void Montar(Control campos)
    {
        _campos = campos;
        var raiz = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(16) };
        raiz.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        raiz.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        campos.Dock = DockStyle.Top;
        raiz.Controls.Add(campos, 0, 0);
        raiz.Controls.Add(ConstruirProgreso(), 0, 1);

        // Los botones quedan fijos abajo, fuera del scroll; el resto se desplaza si la ventana queda más baja que lo preferido.
        var pie = new Panel { Dock = DockStyle.Bottom, Height = 62, BackColor = Tema.Superficie };
        pie.Paint += (_, e) => { using var p = new Pen(Tema.Borde); e.Graphics.DrawLine(p, 0, 0, pie.Width, 0); };
        _botones.Dock = DockStyle.Fill; _botones.Padding = new Padding(16, 10, 16, 0); _botones.Margin = new Padding(0);
        pie.Controls.Add(_botones);
        var cuerpo = new Panel { Dock = DockStyle.Fill, BackColor = Tema.Fondo };
        raiz.Dock = DockStyle.Fill;
        cuerpo.Controls.Add(raiz);
        AjusteVentana.ConScroll(cuerpo, ClientSize.Height - pie.Height);
        Controls.Add(cuerpo); Controls.Add(pie);
        _timer.Start();
    }

    private Control ConstruirProgreso()
    {
        var g = new GroupBox { Text = Textos.T("progreso.titulo"), Dock = DockStyle.Fill, Padding = new Padding(8) };
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5 };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < 4; i++) t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _barra.MinimumSize = new Size(0, 22);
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
        _botones.Controls.AddRange(new Control[] { _iniciar, _cancelar, _verInforme });
        g.Controls.Add(t);
        return g;
    }

    // ---- lo que define cada asistente ----

    /// <summary>Valida los campos y arma la operación; devuelve null (y avisa al usuario) si no se puede seguir.</summary>
    protected abstract Task<Operacion?> PrepararAsync();

    // ---- operación ----

    private async Task IniciarAsync()
    {
        var op = await PrepararAsync();
        if (op is null) return;

        // Chequeo de salud previo (los motores no lo hacen).
        EstablecerEnCurso(true);
        _fase.Text = Textos.T("salud.chequeando");
        var numeros = await Task.Run(op.Discos);
        var salud = await Task.Run(() => Operaciones.ChequearSalud(S, numeros));
        if (Operaciones.HayProblemas(salud) && !Dialogos.PreguntarSeguirPorSalud(this, salud))
        {
            EstablecerEnCurso(false);
            _fase.Text = Textos.T("progreso.inactivo");
            return;
        }
        if (!op.Confirmar())
        {
            EstablecerEnCurso(false);
            _fase.Text = Textos.T("progreso.inactivo");
            return;
        }

        _log.Clear(); _barra.Value = 0; _rutaInforme = null; _verInforme.Enabled = false;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        Report? informe = null;
        try
        {
            informe = await Task.Run(() => op.Ejecutar(new ProgresoVentana(this), ct));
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
            _rutaInforme = Operaciones.EscribirInforme(S, informe, salud);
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

    private void EstablecerEnCurso(bool enCurso)
    {
        _enCurso = enCurso;
        _iniciar.Enabled = !enCurso;
        _cancelar.Enabled = enCurso;
        if (_campos is not null) _campos.Enabled = !enCurso;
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

    /// <summary>La mayoría de los controles de campos: botón "Actualizar discos" y similares.</summary>
    protected static BotonTema BotonContorno(string texto, string glifo, Size tamano) =>
        new() { Text = texto, Glifo = glifo, Contorno = true, Disposicion = Disposicion.IconoIzquierda, Size = tamano };

    // ---- progreso (se acumula desde otros hilos y se pinta en el hilo de la UI) ----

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
        private readonly AsistenteBase _v;
        public ProgresoVentana(AsistenteBase v) => _v = v;
        public void Report(ProgressInfo p) => _v._ultimoProgreso = p;
        public void Log(LogLevel level, string message) => _v.Registrar(level, message);
    }

    /// <summary>El motor llama desde su hilo; el diálogo se abre en el hilo de la UI y el motor espera la respuesta.</summary>
    protected sealed class ResolverVentana : IConflictResolver
    {
        private readonly AsistenteBase _v;
        public ResolverVentana(AsistenteBase v) => _v = v;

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
