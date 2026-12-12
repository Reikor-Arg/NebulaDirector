using DiskSavior.App;
using DiskSavior.Core.Contracts;
using LogLevel = DiskSavior.Core.Contracts.LogLevel;

namespace DiskSavior.App.Consola;

/// <summary>Ejecuta los comandos de consola. Código de salida: 0 = OK, 1 = hubo fallas, 2 = abortado (o error de uso).</summary>
internal static class ModoConsola
{
    public static int Ejecutar(string[] args, Servicios s)
    {
        var r = ArgumentosConsola.Parsear(args);
        if (r.Comando is null)
        {
            Console.Error.WriteLine(Textos.T(r.ClaveError!, r.ArgsError ?? Array.Empty<object>()));
            Console.Error.WriteLine(Textos.T("cli.ayuda.pista"));
            return 2;
        }

        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler alCancelar = (_, e) =>
        {
            e.Cancel = true;
            if (!cts.IsCancellationRequested) { Console.Error.WriteLine(); Console.Error.WriteLine(Textos.T("cli.cancelando")); cts.Cancel(); }
        };
        Console.CancelKeyPress += alCancelar;
        try
        {
            return RegistroComandos.Ejecutar(s, r.Comando, cts.Token);
        }
        catch (OperationCanceledException) { Console.Error.WriteLine(Textos.T("fin.cancelado")); return 2; }
        catch (Exception e) { Console.Error.WriteLine(Textos.T("error.generico", e.Message)); return 2; }
        finally { Console.CancelKeyPress -= alCancelar; }
    }
}
