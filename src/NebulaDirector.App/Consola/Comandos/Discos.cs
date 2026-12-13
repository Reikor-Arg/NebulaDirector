// SPDX-License-Identifier: GPL-3.0-or-later
namespace NebulaDirector.App.Consola.Comandos;

internal static class Discos
{
    public static int Ejecutar(Servicios s, ComandoDiscos c, CancellationToken ct)
    {
        var discos = s.Discos.GetDisks();
        if (discos.Count == 0) { Console.WriteLine(Textos.T("cli.disks.vacio")); return 0; }
        foreach (var d in discos)
            Console.WriteLine($"{Operaciones.DescripcionDisco(d)} - {d.Style.ToString().ToUpperInvariant()}");
        return 0;
    }
}
