namespace NebulaDirector.App.Consola.Comandos;

internal static class Ayuda
{
    public static int Ejecutar(Servicios s, ComandoAyuda c, CancellationToken ct) { Console.WriteLine(Textos.T("cli.ayuda")); return 0; }
}
