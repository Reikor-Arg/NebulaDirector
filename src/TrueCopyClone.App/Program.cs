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
            var consolaNueva = ConsolaNativa.Preparar();
            if (faltan.Count > 0) Console.Error.WriteLine(Textos.T("priv.faltan", string.Join(", ", faltan)));
            var codigo = ModoConsola.Ejecutar(args, servicios);
            if (consolaNueva)
            {
                // Consola propia: se cierra con el proceso, así que hay que dejar leer el resultado.
                Console.Error.WriteLine(Textos.T("cli.tecla"));
                try { Console.ReadKey(true); } catch { }
            }
            return codigo;
        }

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
