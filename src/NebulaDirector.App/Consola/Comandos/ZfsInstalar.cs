// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.DiskOps;
using NebulaDirector.Core.Zfs;

namespace NebulaDirector.App.Consola.Comandos;

/// <summary>zfs install: descarga y verifica OpenZFS for Windows (versión fija) y lo instala.</summary>
internal static class ZfsInstalar
{
    public static int Ejecutar(Servicios s, ComandoZfsInstalar c, CancellationToken ct)
    {
        DiskText t = (k, a) => Textos.T(k, a);
        return Ejecutar(ZfsInstaller.CreateDefault(t), Console.Out, Console.Error, ct);
    }

    /// <summary>Código de salida: 0 = instalado, 2 = no se pudo.</summary>
    internal static int Ejecutar(IZfsInstaller instalador, TextWriter o, TextWriter e, CancellationToken ct)
    {
        try
        {
            var progreso = new ProgresoConsola();
            instalador.InstallAsync(progreso, ct).GetAwaiter().GetResult();
            progreso.Terminar();
            o.WriteLine(Textos.T(instalador.GetState() == ZfsInstallState.NeedsReboot ? "zfs.cli.instalado.reinicio" : "zfs.cli.instalado"));
            return 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or HttpRequestException or TimeoutException or UnauthorizedAccessException)
        {
            e.WriteLine(ex.Message);
            return 2;
        }
    }
}
