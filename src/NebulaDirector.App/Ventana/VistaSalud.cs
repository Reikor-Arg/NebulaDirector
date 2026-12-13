// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Estado;
using NebulaDirector.App.Ventana.Controles;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Ventana;

/// <summary>
/// Salud de un disco, estilo panel de salud: recuadro de estado, temperatura, datos del disco y tabla de atributos SMART (o log NVMe).
/// La lectura va por WMI y se hace fuera del hilo de la UI.
/// </summary>
internal sealed class VistaSalud : Panel
{
    private readonly Servicios _s;
    private readonly ComboBox _selector = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
    private readonly BotonTema _actualizar = new() { Contorno = true, Disposicion = Disposicion.IconoIzquierda, Size = new Size(130, 34), Glifo = "" };
    private readonly BotonTema _volver = new() { Contorno = true, Disposicion = Disposicion.IconoIzquierda, Size = new Size(170, 34), Glifo = "" };
    private readonly Label _titulo = new() { AutoSize = true };
    private readonly Label _mensaje = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Tema.TextoSuave, Visible = false };
    private readonly TableLayoutPanel _contenido = new() { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, BackColor = Tema.Fondo, Padding = new Padding(0, 4, 0, 0) };
    private readonly TarjetaEstado _estado = new() { Dock = DockStyle.Fill };
    private readonly TarjetaEstado _temperatura = new() { Dock = DockStyle.Fill };
    private readonly TablaSimple _info = new() { Dock = DockStyle.Fill };
    private readonly Label _tituloTabla = new() { AutoSize = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.BottomLeft };
    private readonly TablaSimple _tabla = new() { Dock = DockStyle.Fill };
    private IReadOnlyList<DiskView> _discos = Array.Empty<DiskView>();
    private int _ticket;
    private bool _cargandoSelector;

    /// <summary>Se pidió volver a la vista de discos.</summary>
    public event Action? Volver;

    public VistaSalud(Servicios servicios)
    {
        _s = servicios;
        BackColor = Tema.Fondo;
        Padding = new Padding(16, 12, 16, 12);
        AccessibleName = Textos.T("ui.salud.titulo");
        AccessibleRole = AccessibleRole.Pane;
        Font = new Font(Tema.Familia, 9f);

        _titulo.Text = Textos.T("ui.salud.titulo");
        _titulo.Font = new Font(Tema.Familia, 15f, FontStyle.Bold);
        _selector.AccessibleName = Textos.T("ui.salud.disco");
        _actualizar.Text = Textos.T("ui.salud.actualizar");
        _volver.Text = Textos.T("ui.vista.volver");
        _tituloTabla.Font = new Font(Tema.Familia, 11f, FontStyle.Bold);
        _tituloTabla.ForeColor = Tema.TextoSuave;
        _info.AccessibleName = Textos.T("ui.salud.info");
        _tabla.AccessibleName = Textos.T("ui.salud.atributos");

        var cabecera = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(0, 48), FlowDirection = FlowDirection.LeftToRight, WrapContents = true, BackColor = Tema.Fondo };   // los botones pasan a otra línea si no entran
        _titulo.Margin = new Padding(0, 6, 24, 0);
        _selector.Margin = new Padding(0, 6, 10, 0);
        _actualizar.Margin = new Padding(0, 2, 10, 0); _volver.Margin = new Padding(0, 2, 0, 0);
        cabecera.Controls.AddRange(new Control[] { _titulo, _selector, _actualizar, _volver });

        var izquierda = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Tema.Fondo, Margin = new Padding(0, 0, 12, 0) };
        izquierda.RowStyles.Add(new RowStyle(SizeType.Percent, 56)); izquierda.RowStyles.Add(new RowStyle(SizeType.Percent, 44));
        _estado.Margin = new Padding(0, 0, 0, 10); _temperatura.Margin = new Padding(0);
        izquierda.Controls.Add(_estado, 0, 0); izquierda.Controls.Add(_temperatura, 0, 1);

        _contenido.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300)); _contenido.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _contenido.RowStyles.Add(new RowStyle(SizeType.Absolute, 270)); _contenido.RowStyles.Add(new RowStyle(SizeType.Absolute, 34)); _contenido.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _contenido.Controls.Add(izquierda, 0, 0); _contenido.Controls.Add(_info, 1, 0);
        _contenido.Controls.Add(_tituloTabla, 0, 1); _contenido.SetColumnSpan(_tituloTabla, 2);
        _contenido.Controls.Add(_tabla, 0, 2); _contenido.SetColumnSpan(_tabla, 2);

        // Con poco alto, el bloque de estado/temperatura cede lugar a la tabla de atributos (que tiene su propio desplazamiento).
        _contenido.Resize += (_, _) => _contenido.RowStyles[0].Height = Math.Clamp(_contenido.Height * 0.5f, 200f * DeviceDpi / 96, 270f * DeviceDpi / 96);
        Controls.Add(_contenido); Controls.Add(_mensaje); Controls.Add(cabecera);
        _actualizar.Click += async (_, _) => await CargarAsync();
        _volver.Click += (_, _) => Volver?.Invoke();
        _selector.SelectedIndexChanged += async (_, _) => { if (!_cargandoSelector) await CargarAsync(); };
        _contenido.Visible = false;
        Mensaje(Textos.T("ui.salud.sindiscos"));
    }

    private void Mensaje(string? texto)
    {
        _mensaje.Text = texto ?? "";
        _mensaje.Visible = !string.IsNullOrEmpty(texto);
        _contenido.Visible = string.IsNullOrEmpty(texto);
    }

    /// <summary>Carga la lista de discos y muestra el pedido (o el primero). Lee la salud en segundo plano.</summary>
    public async Task MostrarAsync(IReadOnlyList<DiskView> discos, int? numero)
    {
        _discos = discos.OrderBy(d => d.Disk.Number).ToList();
        _cargandoSelector = true;
        _selector.Items.Clear();
        foreach (var d in _discos) _selector.Items.Add(Descripciones.Disco(d));
        int i = Math.Max(0, _discos.ToList().FindIndex(d => d.Disk.Number == numero));
        if (_discos.Count > 0) _selector.SelectedIndex = i;
        _cargandoSelector = false;
        await CargarAsync();
    }

    private async Task CargarAsync()
    {
        if (_selector.SelectedIndex < 0 || _selector.SelectedIndex >= _discos.Count) { Mensaje(Textos.T("ui.salud.sindiscos")); return; }
        var disco = _discos[_selector.SelectedIndex].Disk;
        int mio = ++_ticket;
        Mensaje(Textos.T("ui.salud.leyendo"));
        try
        {
            var inspector = _s.Inspector ?? throw new InvalidOperationException(Textos.T("ui.op.sinservicio"));
            var detalle = await Task.Run(() => inspector.Inspect(disco.Number));
            if (mio != _ticket || IsDisposed) return;   // eligieron otro disco mientras tanto
            Poner(ModeloSalud.Crear(detalle));
        }
        catch (Exception e)
        {
            if (mio == _ticket && !IsDisposed) Mensaje(Textos.T("ui.salud.error", e.Message));
        }
    }

    /// <summary>Dibuja un modelo ya armado (también lo usan las pruebas y capturas).</summary>
    internal void Poner(ModeloSalud m)
    {
        var (fondo, color) = ColoresEstado.Salud(m.Estado);
        _estado.Poner(Textos.T("ui.salud.estadoetq"), ModeloSalud.TextoEstado(m.Estado), m.Modelo, fondo, color, 34);
        var (tf, tc) = ColoresEstado.Salud(m.EstadoTemperatura);
        _temperatura.Poner(Textos.T("ui.salud.temperatura"), m.Temperatura is { } t ? $"{t} °C" : "—", m.Temperatura is null ? Textos.T("ui.salud.sindato") : "", tf, tc, 30);

        var filas = m.Campos.Select(c => new[] { new CeldaSimple(c.Etiqueta, Tema.TextoSuave), new CeldaSimple(c.Valor, null, true) }).ToList();
        foreach (var h in m.Hallazgos)
            filas.Add(new[] { new CeldaSimple(Textos.T("ui.salud.hallazgo"), Tema.TextoSuave), new CeldaSimple(h, color, true) });
        if (m.Hallazgos.Count == 0 && m.Estado == HealthStatus.Ok)
            filas.Add(new[] { new CeldaSimple(Textos.T("ui.salud.hallazgo"), Tema.TextoSuave), new CeldaSimple(Textos.T("ui.salud.sinhallazgos"), ColoresEstado.Bueno, true) });
        _info.Poner(new[] { new ColumnaSimple("", 34), new ColumnaSimple("", 66) }, filas);

        if (m.Atributos.Count > 0)
        {
            _tituloTabla.Text = Textos.T("ui.salud.atributos");
            _tabla.Poner(new[]
            {
                new ColumnaSimple(Textos.T("ui.salud.col.id"), 6), new ColumnaSimple(Textos.T("ui.salud.col.nombre"), 36),
                new ColumnaSimple(Textos.T("ui.salud.col.actual"), 10, true), new ColumnaSimple(Textos.T("ui.salud.col.peor"), 10, true),
                new ColumnaSimple(Textos.T("ui.salud.col.umbral"), 10, true), new ColumnaSimple(Textos.T("ui.salud.col.crudo"), 16, true),
                new ColumnaSimple(Textos.T("ui.salud.col.estado"), 12, true),
            }, m.Atributos.Select(a =>
            {
                var falla = a.Estado == EstadoAtributo.Falla;
                var col = falla ? ColoresEstado.Malo : (Color?)null;
                return new[]
                {
                    new CeldaSimple(a.Id, Tema.TextoSuave), new CeldaSimple(a.Nombre, col), new CeldaSimple(a.Actual, col), new CeldaSimple(a.Peor, col),
                    new CeldaSimple(a.Umbral, col), new CeldaSimple(a.Crudo, col), new CeldaSimple(Textos.T(falla ? "salud.full.atr.falla" : "salud.full.atr.ok"), falla ? ColoresEstado.Malo : ColoresEstado.Bueno, true),
                };
            }).ToList());
        }
        else if (m.Nvme.Count > 0)
        {
            _tituloTabla.Text = Textos.T("ui.salud.nvme");
            _tabla.Poner(new[] { new ColumnaSimple("", 100) }, m.Nvme.Select(l => new[] { new CeldaSimple(l) }).ToList());
        }
        else
        {
            _tituloTabla.Text = Textos.T("ui.salud.atributos");
            _tabla.Poner(new[] { new ColumnaSimple("", 100) }, new[] { new[] { new CeldaSimple(Textos.T("salud.full.sinatributos"), Tema.TextoSuave) } });
        }
        Mensaje(null);
    }
}
