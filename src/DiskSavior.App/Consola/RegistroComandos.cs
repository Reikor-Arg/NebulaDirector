using DiskSavior.App.Consola.Comandos;

namespace DiskSavior.App.Consola;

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
        Registrar<ComandoZfsInstalar>(ZfsInstalar.Ejecutar);
        Registrar<ComandoZfsEstado>(ZfsEstado.Ejecutar);
        Registrar<ComandoZfsCrear>(ZfsCrear.Ejecutar);
        Registrar<ComandoZfsPool>(ZfsPool.Ejecutar);
        Registrar<ComandoRaidListar>(RaidListar.Ejecutar);
        Registrar<ComandoRaidOp>(RaidOp.Ejecutar);
        Registrar<ComandoConvertir>(Convertir.Ejecutar);
    }

    private static void Registrar<T>(Func<Servicios, T, CancellationToken, int> f) where T : ComandoConsola =>
        Comandos[typeof(T)] = (s, c, ct) => f(s, (T)c, ct);

    public static int Ejecutar(Servicios s, ComandoConsola c, CancellationToken ct) =>
        Comandos.TryGetValue(c.GetType(), out var f) ? f(s, c, ct) : 2;
}
