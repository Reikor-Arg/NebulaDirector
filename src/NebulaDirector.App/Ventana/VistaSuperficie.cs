// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using NebulaDirector.App.Estado;
using NebulaDirector.App.Ventana.Controles;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Ventana;

/// <summary>Prueba de superficie: lee el disco entero (solo lectura) y pinta un mapa de bloques con el estado de cada tramo.</summary>
internal sealed class VistaSuperficie : Panel
{
    private readonly Servicios _s;
    private readonly IDiskLayout? _layout;
    private readonly ComboBox _selector = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
    private readonly BotonTema _iniciar = new() { Primario = true, Disposicion = Disposicion.IconoIzquierda, Size = new Size(150, 34), Glifo = "" };
    private readonly BotonTema _cancelar = new() { Contorno = true, Disposicion = Disposicion.IconoIzquierda, Size = new Size(130, 34), Glifo = "", Enabled = false };
    private readonly BotonTema _volver = new() { Contorno = true, Disposicion = Disposicion.IconoIzquierda, Size = new Size(170, 34), Glifo = "" };
    private readonly BotonTema _informe = new() { Contorno = true, Disposicion = Disposicion.IconoIzquierda, Size = new Size(170, 34), Glifo = "", Visible = false };
    private readonly Label _titulo = new() { AutoSize = true };
    private readonly Label _aviso = new() { Dock = DockStyle.Top, Height = 26, ForeColor = Tema.TextoSuave };
    private readonly ProgressBar _barra = new() { Dock = DockStyle.Top, Height = 14, Minimum = 0, Maximum = 1000 };
    private readonly Label _datos = new() { Dock = DockStyle.Top, Height = 30, TextAlign = ContentAlignment.MiddleLeft };
    private readonly GrillaBloques _grilla = new() { Dock = DockStyle.Fill };
    private readonly LeyendaBloques _leyenda = new() { Dock = DockStyle.Bottom, Height = 36 };
    private readonly Label _resultado = new() { Dock = DockStyle.Bottom, Height = 34, TextAlign = ContentAlignment.MiddleLeft };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 250 };
    private IReadOnlyList<DiskView> _discos = Array.Empty<DiskView>();
    private SesionSuperficie? _sesion;
    private CancellationTokenSource? _cts;
    private Stopwatch _reloj = new();
    private string? _rutaInforme;

    public event Action? Volver;

    public bool EnCurso { get; private set; }

    /// <param name="layout">Para releer los discos justo antes de empezar y comprobar que el disco elegido sigue siendo el mismo.</param>
    public VistaSuperficie(Servicios servicios, IDiskLayout? layout = null)
    {
        _s = servicios;
        _layout = layout;
        BackColor = Tema.Fondo;
        Padding = new Padding(16, 12, 16, 12);
        AccessibleName = Textos.T("ui.sup.titulo");
        AccessibleRole = AccessibleRole.Pane;
        Font = new Font(Tema.Familia, 9f);

        _titulo.Text = Textos.T("ui.sup.titulo");
        _titulo.Font = new Font(Tema.Familia, 15f, FontStyle.Bold);
        _selector.AccessibleName = Textos.T("ui.salud.disco");
        _iniciar.Text = Textos.T("ui.sup.iniciar");
        _cancelar.Text = Textos.T("btn.cancelar");
        _volver.Text = Textos.T("ui.vista.volver");
        _informe.Text = Textos.T("btn.informe");
        _aviso.Text = Textos.T("ui.sup.aviso");
        _aviso.Padding = new Padding(0, 4, 0, 0);
        _datos.Text = Textos.T("ui.sup.inactivo");
        _barra.AccessibleName = Textos.T("ui.sup.progreso");

        var cabecera = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(0, 48), FlowDirection = FlowDirection.LeftToRight, WrapContents = true, BackColor = Tema.Fondo };   // los botones pasan a otra línea si no entran
        _titulo.Margin = new Padding(0, 6, 24, 0); _selector.Margin = new Padding(0, 6, 10, 0);
        _iniciar.Margin = new Padding(0, 2, 8, 0); _cancelar.Margin = new Padding(0, 2, 8, 0); _volver.Margin = new Padding(0, 2, 0, 0);
        cabecera.Controls.AddRange(new Control[] { _titulo, _selector, _iniciar, _cancelar, _volver });

        var pie = new Panel { Dock = DockStyle.Bottom, Height = 44, BackColor = Tema.Fondo };
        _informe.Dock = DockStyle.Right; _resultado.Dock = DockStyle.Fill; _resultado.Height = 34;
        pie.Controls.Add(_resultado); pie.Controls.Add(_informe);

        Controls.Add(_grilla); Controls.Add(_leyenda); Controls.Add(pie);
        Controls.Add(_datos); Controls.Add(_barra); Controls.Add(_aviso); Controls.Add(cabecera);
        _iniciar.Click += async (_, _) => await IniciarAsync();
        _cancelar.Click += (_, _) => PedirCancelar();
        _volver.Click += (_, _) => Volver?.Invoke();
        _informe.Click += (_, _) => { if (_rutaInforme is not null) try { Explorador.Abrir(_rutaInforme); } catch (Exception e) { _resultado.Text = Textos.T("ui.enlace.error", e.Message); } };
        _timer.Tick += (_, _) => Refrescar();
        Disposed += (_, _) => { _cts?.Cancel(); _timer.Dispose(); };
    }

    private void PedirCancelar()
    {
        if (_cts is null || !EnCurso) return;
        if (!Dialogos.ConfirmarCancelar(FindForm(), Textos.T("ui.dlg.cancelar.confirma"), Textos.T("ui.sup.titulo"))) return;
        _cts?.Cancel();
        _cancelar.Enabled = false;
    }

    public void Mostrar(IReadOnlyList<DiskView> discos, int? numero)
    {
        if (EnCurso) return;
        _discos = discos.OrderBy(d => d.Disk.Number).ToList();
        _selector.Items.Clear();
        foreach (var d in _discos) _selector.Items.Add(Descripciones.Disco(d));
        int i = Math.Max(0, _discos.ToList().FindIndex(d => d.Disk.Number == numero));
        if (_discos.Count > 0) _selector.SelectedIndex = i;
        _iniciar.Enabled = _discos.Count > 0;
    }

    private void Ocupado(bool enCurso)
    {
        EnCurso = enCurso;
        _iniciar.Enabled = !enCurso && _discos.Count > 0;
        _cancelar.Enabled = enCurso;
        _selector.Enabled = !enCurso;
        _volver.Enabled = !enCurso;
    }

    private async Task IniciarAsync()
    {
        if (EnCurso || _selector.SelectedIndex < 0) return;
        var disco = _discos[_selector.SelectedIndex].Disk;
        if (_s.Superficie is null) { _resultado.Text = Textos.T("ui.op.sinservicio"); return; }
        if (!await DiscoSigueIgualAsync(disco)) return;
        _sesion = new SesionSuperficie(_s.Superficie, _s.Informes, Operaciones.DirInformes);
        _cts = new CancellationTokenSource();
        _rutaInforme = null; _informe.Visible = false; _resultado.Text = ""; _resultado.ForeColor = Tema.Texto;
        _grilla.Celdas = Array.Empty<SurfaceBlockState>();
        _leyenda.Poner(new ConteoBloques(0, 0, 0, 0), false);
        _barra.Value = 0;
        Ocupado(true);
        _reloj = Stopwatch.StartNew();
        _timer.Start();
        ResultadoSuperficie? fin = null;
        string? error = null;
        try { fin = await Task.Run(() => _sesion.EjecutarAsync(disco, _cts.Token), CancellationToken.None); }
        catch (OperationCanceledException) { }
        catch (Exception e) { error = e.Message; }
        _timer.Stop();
        _reloj.Stop();
        Ocupado(false);
        if (IsDisposed) return;
        if (fin is null) { _resultado.Text = Textos.T("error.generico", error ?? "?"); _resultado.ForeColor = ColoresEstado.Malo; return; }
        Terminar(fin);
        _cts.Dispose(); _cts = null;
    }

    /// <summary>Relee el layout y comprueba que el disco elegido sigue siendo el mismo (misma identidad y mismo número). Si no, avisa, actualiza la lista y no corre.</summary>
    private async Task<bool> DiscoSigueIgualAsync(DiskInfo elegido)
    {
        if (_layout is null) return true;
        _iniciar.Enabled = false;   // mientras se relee no se puede pedir dos veces
        IReadOnlyList<DiskView> actuales;
        try { actuales = await Task.Run(_layout.Read); }
        catch (Exception e) { _iniciar.Enabled = _discos.Count > 0; _resultado.Text = Textos.T("error.generico", e.Message); _resultado.ForeColor = ColoresEstado.Malo; return false; }
        if (IsDisposed) return false;
        if (Identidad.Revalidar(actuales, elegido) is not { } clave) return true;
        _resultado.Text = Textos.T(clave); _resultado.ForeColor = ColoresEstado.Malo;
        Mostrar(actuales, null);
        return false;
    }

    private void Refrescar()
    {
        if (_sesion is null) return;
        var p = _sesion.Progreso.Ultimo;
        var celdas = _sesion.MapaParcial(_grilla.Capacidad);
        _grilla.Celdas = celdas;
        _leyenda.Poner(GrillaSuperficie.Contar(celdas), true);
        if (p is null) return;
        _barra.Value = (int)Math.Clamp(Formato.Porcentaje(p) * 10, 0, 1000);
        _datos.Text = Textos.T("ui.sup.datos", Formato.Decimal1(Formato.Porcentaje(p)), Formato.Bytes((long)p.BytesPerSecond), Formato.Duracion(_reloj.Elapsed), Formato.Restante(p));
    }

    private void Terminar(ResultadoSuperficie fin)
    {
        var r = fin.Resultado;
        _grilla.Poner(r.Map.Blocks);
        var cuenta = GrillaSuperficie.Contar(r.Map.Blocks);
        _leyenda.Poner(cuenta, true);
        _barra.Value = r.Completed ? _barra.Maximum : _barra.Value;
        _datos.Text = Textos.T("ui.sup.total", Formato.Numero(r.Map.Blocks.Count), Formato.Duracion(_reloj.Elapsed));
        if (!r.Completed) { _resultado.Text = Textos.T("ui.sup.fin.cancelada"); _resultado.ForeColor = ColoresEstado.Precaucion; }
        else if (r.BadBlocks > 0) { _resultado.Text = Textos.T("ui.sup.fin.malos", Formato.Numero(r.BadBlocks), Formato.Numero(r.SlowBlocks)); _resultado.ForeColor = ColoresEstado.Malo; }
        else if (r.SlowBlocks > 0) { _resultado.Text = Textos.T("ui.sup.fin.lentos", Formato.Numero(r.SlowBlocks)); _resultado.ForeColor = ColoresEstado.Precaucion; }
        else { _resultado.Text = Textos.T("ui.sup.fin.ok"); _resultado.ForeColor = ColoresEstado.Bueno; }
        if (fin.ErrorInforme is { } err) _resultado.Text += "  " + Textos.T("superficie.informe.error", err);
        _rutaInforme = fin.RutaInforme;
        _informe.Visible = _rutaInforme is not null;
    }

    /// <summary>Para las capturas y pruebas: muestra un resultado ya armado sin correr nada.</summary>
    internal void MostrarResultado(ResultadoSuperficie fin, bool enCurso = false)
    {
        _reloj = Stopwatch.StartNew();
        if (!enCurso) { Terminar(fin); return; }
        _grilla.Poner(fin.Resultado.Map.Blocks);
        _leyenda.Poner(GrillaSuperficie.Contar(fin.Resultado.Map.Blocks), true);
        _barra.Value = 420;
        _datos.Text = Textos.T("ui.sup.datos", Formato.Decimal1(42.0), Formato.Bytes(118L * 1024 * 1024), "3:25", "4:42");
        Ocupado(true);
    }

    /// <summary>Cancela la prueba si está corriendo (al cerrar la ventana).</summary>
    public void Detener() => _cts?.Cancel();
}

/// <summary>Leyenda de colores de la grilla con la cuenta de bloques de cada estado.</summary>
internal sealed class LeyendaBloques : Control
{
    private ConteoBloques _conteo;
    private bool _hayDatos;

    public LeyendaBloques()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Tema.Fondo;
        AccessibleRole = AccessibleRole.StaticText;
        AccessibleName = Textos.T("ui.sup.leyenda");
    }

    public void Poner(ConteoBloques c, bool datos)
    {
        _conteo = c; _hayDatos = datos;
        AccessibleDescription = Textos.T("ui.sup.conteo", Formato.Numero(c.Ok), Formato.Numero(c.Lentos), Formato.Numero(c.Ilegibles), Formato.Numero(c.Pendientes));
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        Tema.Suavizar(g);
        var items = new (SurfaceBlockState Estado, string Clave, long Cuenta)[]
        {
            (SurfaceBlockState.Ok, "ui.sup.leyenda.ok", _conteo.Ok), (SurfaceBlockState.Slow, "ui.sup.leyenda.lento", _conteo.Lentos),
            (SurfaceBlockState.Error, "ui.sup.leyenda.ilegible", _conteo.Ilegibles), (SurfaceBlockState.Pending, "ui.sup.leyenda.pendiente", _conteo.Pendientes),
        };
        int x = Tema.Esc(this, 4), lado = Tema.Esc(this, 14), fuente = 13;
        foreach (var (estado, clave, cuenta) in items)
        {
            Tema.Rellenar(g, new RectangleF(x, (Height - lado) / 2f, lado, lado), Tema.EscF(this, 3), ColoresEstado.Bloque(estado));
            x += lado + Tema.Esc(this, 8);
            var texto = _hayDatos ? $"{Textos.T(clave)} ({Formato.Numero(cuenta)})" : Textos.T(clave);
            var tam = TextRenderer.MeasureText(texto, Tema.Fuente(this, fuente), new Size(int.MaxValue, Height), TextFormatFlags.NoPadding);
            Tema.Dibujar(g, texto, Tema.Fuente(this, fuente), new Rectangle(x, 0, tam.Width + 2, Height), Tema.Texto);
            x += tam.Width + Tema.Esc(this, 26);
        }
    }
}
