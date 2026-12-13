// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Native;
using LogLevel = NebulaDirector.Core.Contracts.LogLevel;

namespace NebulaDirector.App.Consola;

/// <summary>Ejecuta los comandos de consola. Código de salida: 0 = OK, 1 = hubo fallas, 2 = abortado (o error de uso).</summary>
internal static class ModoConsola
{
    public static int Ejecutar(string[] args, Servicios s)
    {
        AyudasConsola.ResponderSi = ArgumentosConsola.QuitarSi(ref args);
        var r = ArgumentosConsola.Parsear(args);
        if (r.Comando is null)
        {
            Console.Error.WriteLine(Textos.T(r.ClaveError!, r.ArgsError ?? Array.Empty<object>()));
            Console.Error.WriteLine(Textos.T("cli.ayuda.pista"));
            return 2;
        }

        if (r.Comando is not ComandoAyuda && AvisoNetFramework() is { } aviso) { Console.Error.WriteLine(aviso); return 2; }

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
        catch (PreguntaSinEntradaException) { Console.Error.WriteLine(Textos.T("cli.err.sinentrada")); return 2; }
        catch (Exception e) { Console.Error.WriteLine(Textos.T("error.generico", e.Message)); return 2; }
        finally { Console.CancelKeyPress -= alCancelar; }
    }

    /// <summary>Texto de aviso si el .NET Framework del sistema es más viejo que el mínimo validado; null si está bien.</summary>
    public static string? AvisoNetFramework() => AvisoNetFramework(NetFramework.LeerRelease());

    internal static string? AvisoNetFramework(int release) =>
        NetFramework.EsInsuficiente(release)
            ? Textos.T("netfx.falta", NetFramework.NombreMinimo, release, NetFramework.UrlDescarga)
            : null;
}
