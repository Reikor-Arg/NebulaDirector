// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Consola;
using NebulaDirector.App.Ventana;
using NebulaDirector.Core.Native;

namespace NebulaDirector.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var config = ConfigApp.Cargar();
        Textos.Establecer(config.Idioma is "es" or "en" ? config.Idioma : Textos.IdiomaDelSistema());

        var faltan = Privileges.EnableAll();
        var servicios = Composicion.Crear();
        var anfitrion = new Addons.Anfitrion(servicios);
        Addons.CargadorAddons.CargarDeDisco(anfitrion);
        Addons.Anfitrion.Actual = anfitrion;

        if (args.Length > 0)
        {
            ConsolaNativa.PrepararSalida();
            if (faltan.Count > 0) Console.Error.WriteLine(Textos.T("priv.faltan", string.Join(", ", faltan)));
            Arranque.ImportarPoolsAsync(servicios).ContinueWith(_ => anfitrion.EjecutarArranqueAsync().Wait()).Wait(TimeSpan.FromSeconds(120));
            return ModoConsola.Ejecutar(args, servicios);
        }

        if (WindowsEdition.IsServerCore())
        {
            ConsolaNativa.PrepararSalida();
            Console.Error.WriteLine(Textos.T("app.servercore"));
            return 2;
        }

        _ = Arranque.ImportarPoolsAsync(servicios).ContinueWith(_ => anfitrion.EjecutarArranqueAsync().Wait());
        ConsolaNativa.OcultarSiDobleClic();
        if (ModoConsola.AvisoNetFramework() is { } aviso)
            MessageBox.Show(aviso, Textos.T("app.titulo"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        ApplicationConfiguration.Initialize();
        VentanaPrincipal v;
        do
        {
            v = new VentanaPrincipal(servicios, faltan);
            Application.Run(v);
        } while (v.Reiniciar);
        return 0;
    }
}
