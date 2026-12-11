using TrueCopyClone.App.Consola;
using TrueCopyClone.App.Ventana;
using TrueCopyClone.Core.Native;

namespace TrueCopyClone.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var config = ConfigApp.Cargar();
        Textos.Establecer(config.Idioma is "es" or "en" ? config.Idioma : Textos.IdiomaDelSistema());

        var faltan = Privileges.EnableAll();
        var servicios = Composicion.Crear();

        if (args.Length > 0)
        {
            ConsolaNativa.PrepararSalida();
            if (faltan.Count > 0) Console.Error.WriteLine(Textos.T("priv.faltan", string.Join(", ", faltan)));
            return ModoConsola.Ejecutar(args, servicios);
        }

        ConsolaNativa.OcultarSiDobleClic();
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
