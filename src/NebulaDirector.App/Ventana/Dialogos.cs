// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Ventana;

internal static class Dialogos
{
    /// <summary>Base común: ventana fija, centrada, a 96 dpi lógicos para que escale bien.</summary>
    internal static Form Crear(string titulo, Size tamano)
    {
        var f = new Form
        {
            Text = titulo,
            AutoScaleDimensions = new SizeF(96F, 96F),
            AutoScaleMode = AutoScaleMode.Dpi,
            ClientSize = tamano,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
        };
        AjusteVentana.Instalar(f);
        return f;
    }

    /// <summary>Cuerpo con scroll vertical: lo que no entra se desplaza y la fila de botones (acoplada a la ventana) queda siempre visible.</summary>
    private static Panel Cuerpo(Form f, int altoPreferido, int altoBotones)
    {
        var c = new Panel { Dock = DockStyle.Fill };
        AjusteVentana.ConScroll(c, altoPreferido - altoBotones - f.Padding.Vertical);
        return c;
    }

    /// <summary>Solo para pruebas: recibe el diálogo armado en lugar de mostrarlo (el diálogo se cierra como Cancelar).</summary>
    internal static Action<Form>? AntesDeMostrarPrueba { get; set; }

    private static DialogResult Mostrar(Form f, IWin32Window padre)
    {
        if (AntesDeMostrarPrueba is { } h) { h(f); return DialogResult.Cancel; }
        return f.ShowDialog(padre);
    }

    /// <summary>Solo para pruebas: contesta en lugar del cuadro de "¿Cancelar?" (recibe el texto; true = sí, cancelar).</summary>
    internal static Func<string, bool>? ConfirmarCancelarPrueba { get; set; }

    /// <summary>Pregunta "¿Cancelar?" antes de cortar una operación larga. Por defecto la respuesta es No (seguir).</summary>
    internal static bool ConfirmarCancelar(IWin32Window? padre, string texto, string titulo)
    {
        if (ConfirmarCancelarPrueba is { } prueba) return prueba(texto);
        return MessageBox.Show(padre, texto, titulo, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }

    /// <summary>Chequeo de salud: muestra los hallazgos y pregunta si se sigue. True = seguir.</summary>
    public static bool PreguntarSeguirPorSalud(IWin32Window padre, IEnumerable<DiskHealth> salud)
    {
        using var f = Crear(Textos.T("salud.titulo"), new Size(560, 330));
        var texto = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
            Text = string.Join(Environment.NewLine + Environment.NewLine, salud.Select(Operaciones.TextoSalud)),
        };
        var aviso = new Label { Text = Textos.T("salud.aviso"), Dock = DockStyle.Top, Height = 40, Padding = new Padding(0, 0, 0, 8) };
        var seguir = new Button { Text = Textos.T("btn.seguir"), DialogResult = DialogResult.OK, AutoSize = true, MinimumSize = new Size(110, 30) };
        var cancelar = new Button { Text = Textos.T("btn.cancelar"), DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(110, 30) };
        var botones = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 44, Padding = new Padding(0, 8, 0, 0) };
        botones.Controls.AddRange(new Control[] { cancelar, seguir });
        f.Padding = new Padding(12);
        f.Controls.Add(texto); f.Controls.Add(aviso); f.Controls.Add(botones);   // el texto (Fill) tiene su propio scroll
        f.AcceptButton = cancelar; f.CancelButton = cancelar; // por seguridad el botón por defecto es Cancelar
        return Mostrar(f, padre) == DialogResult.OK;
    }

    /// <summary>Conflicto: Pisar / Saltear / Crear copia (n) + aplicar a todos. Cerrar la ventana equivale a Saltear.</summary>
    public static ConflictDecision PreguntarConflicto(IWin32Window padre, ConflictInfo info)
    {
        using var f = Crear(Textos.T("conflicto.titulo"), new Size(560, 250));
        var accion = ConflictAction.Skip;
        var todos = new CheckBox { Text = Textos.T("conflicto.todos"), AutoSize = true, Dock = DockStyle.Top };

        var detalle = new Label
        {
            Dock = DockStyle.Top, Height = 110,
            Text = Textos.T("conflicto.texto", info.RelativePath) + Environment.NewLine + Environment.NewLine +
                   Textos.T("conflicto.origen", Formato.Bytes(info.SourceSize), Formato.Fecha(info.SourceModifiedUtc)) + Environment.NewLine +
                   Textos.T("conflicto.destino", Formato.Bytes(info.DestinationSize), Formato.Fecha(info.DestinationModifiedUtc)),
        };
        Button Boton(string clave, ConflictAction a)
        {
            var b = new Button { Text = Textos.T(clave), AutoSize = true, MinimumSize = new Size(120, 30) };
            b.Click += (_, _) => { accion = a; f.DialogResult = DialogResult.OK; f.Close(); };
            return b;
        }
        var botones = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.LeftToRight, Height = 44, Padding = new Padding(0, 8, 0, 0) };
        var saltear = Boton("btn.saltear", ConflictAction.Skip);
        botones.Controls.AddRange(new Control[] { Boton("btn.pisar", ConflictAction.Overwrite), saltear, Boton("btn.copian", ConflictAction.CreateNumbered) });
        f.Padding = new Padding(12);
        var cuerpo = Cuerpo(f, 250, botones.Height);
        cuerpo.Controls.Add(todos); cuerpo.Controls.Add(detalle);
        f.Controls.Add(cuerpo); f.Controls.Add(botones);
        f.CancelButton = null;
        Mostrar(f, padre);
        var aplicarATodos = f.DialogResult == DialogResult.OK && todos.Checked;
        return new ConflictDecision(f.DialogResult == DialogResult.OK ? accion : ConflictAction.Skip, aplicarATodos);
    }

    /// <summary>Plan del Clon + confirmación escribiendo la palabra (BORRAR / ERASE). True = confirmado.</summary>
    public static bool ConfirmarClon(IWin32Window padre, ClonePlan plan)
    {
        var palabra = Operaciones.PalabraConfirmacion;
        using var f = Crear(Textos.T("plan.titulo"), new Size(720, 500));
        var texto = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill,
            Font = new Font(FontFamily.GenericMonospace, 9F), Text = Operaciones.TextoPlan(plan),
        };
        var pedido = new Label { Text = Textos.T("plan.confirmar", palabra), Dock = DockStyle.Bottom, Height = 28, ForeColor = Color.Firebrick, TextAlign = ContentAlignment.BottomLeft };
        var entrada = new TextBox { Dock = DockStyle.Bottom };
        var ok = new Button { Text = Textos.T("btn.iniciar"), DialogResult = DialogResult.OK, AutoSize = true, MinimumSize = new Size(110, 30), Enabled = false };
        var cancelar = new Button { Text = Textos.T("btn.cancelar"), DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(110, 30) };
        entrada.TextChanged += (_, _) => ok.Enabled = entrada.Text == palabra; // exacto: es lo que protege el borrado
        var botones = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 44, Padding = new Padding(0, 8, 0, 0) };
        botones.Controls.AddRange(new Control[] { cancelar, ok });
        f.Padding = new Padding(12);
        f.Controls.Add(texto); f.Controls.Add(pedido);  // Fill primero, luego los Bottom (el último agregado se acopla primero); el plan tiene su propio scroll
        f.Controls.Add(entrada); f.Controls.Add(botones);
        f.CancelButton = cancelar;
        f.Shown += (_, _) => entrada.Focus();
        return Mostrar(f, padre) == DialogResult.OK;
    }
}
