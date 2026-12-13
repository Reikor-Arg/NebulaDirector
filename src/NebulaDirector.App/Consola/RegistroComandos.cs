// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App.Consola.Comandos;

namespace NebulaDirector.App.Consola;

/// <summary>Un comando de consola = una línea acá + un archivo en Comandos/. Código de salida: 0 = OK, 1 = fallas, 2 = abortado.</summary>
internal static class RegistroComandos
{
    private static readonly Dictionary<Type, Func<Servicios, ComandoConsola, CancellationToken, int>> Comandos = new();

    static RegistroComandos()
    {
        Registrar<ComandoAyuda>(Ayuda.Ejecutar);
        Registrar<ComandoDiscos>(Discos.Ejecutar);
        Registrar<ComandoSalud>(Salud.Ejecutar);
        Registrar<ComandoCopia>(Copia.Ejecutar);
        Registrar<ComandoClon>(Clon.Ejecutar);
        Registrar<ComandoPartListar>(PartListar.Ejecutar);
        Registrar<ComandoPartOp>(PartOp.Ejecutar);
        Registrar<ComandoPartAchicar>(PartAchicar.Ejecutar);
        Registrar<ComandoSuperficie>(Superficie.Ejecutar);
        Registrar<ComandoChequeo>(Chequeo.Ejecutar);
        Registrar<ComandoZfsInstalar>(SoloConZfs<ComandoZfsInstalar>(ZfsInstalar.Ejecutar));
        Registrar<ComandoZfsEstado>(SoloConZfs<ComandoZfsEstado>(ZfsEstado.Ejecutar));
        Registrar<ComandoZfsCrear>(SoloConZfs<ComandoZfsCrear>(ZfsCrear.Ejecutar));
        Registrar<ComandoZfsPool>(SoloConZfs<ComandoZfsPool>(ZfsPool.Ejecutar));
        Registrar<ComandoRaidListar>(RaidListar.Ejecutar);
        Registrar<ComandoRaidOp>(RaidOp.Ejecutar);
        Registrar<ComandoConvertir>(Convertir.Ejecutar);
    }

    /// <summary>Los comandos zfs no corren donde OpenZFS no anda (compilación &lt; 17763): mensaje claro y salida 2. La ayuda (zfs sin subcomando) sí se muestra.</summary>
    internal static Func<Servicios, T, CancellationToken, int> SoloConZfs<T>(Func<Servicios, T, CancellationToken, int> f) where T : ComandoConsola =>
        (s, c, ct) =>
        {
            if (s.ZfsSoportado || c is ComandoZfsEstado { Ayuda: true }) return f(s, c, ct);
            Console.Error.WriteLine(Textos.T("zfs.err.version"));
            return 2;
        };

    private static void Registrar<T>(Func<Servicios, T, CancellationToken, int> f) where T : ComandoConsola =>
        Comandos[typeof(T)] = (s, c, ct) => f(s, (T)c, ct);

    public static int Ejecutar(Servicios s, ComandoConsola c, CancellationToken ct) =>
        Comandos.TryGetValue(c.GetType(), out var f) ? f(s, c, ct) : Addons.Anfitrion.Actual?.Ejecutar(s, c, ct) ?? 2;
}
