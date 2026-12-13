// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Consola;

/// <summary>Piezas que comparten los comandos de consola.</summary>
internal static class AyudasConsola
{
    /// <summary>Muestra la salud y, si algo no está Ok, pregunta si se sigue.</summary>
    public static (bool Seguir, IReadOnlyList<DiskHealth> Salud) ChequeoPrevio(Servicios s, IEnumerable<int> discos)
    {
        Console.WriteLine(Textos.T("salud.chequeando"));
        var salud = Operaciones.ChequearSalud(s, discos);
        if (!Operaciones.HayProblemas(salud)) return (true, salud);
        foreach (var h in salud) Console.WriteLine(Operaciones.TextoSalud(h));
        return (Preguntar(Textos.T("salud.aviso") + " " + Textos.T("cli.sino")), salud);
    }

    /// <summary>--yes / -y: las preguntas no destructivas se responden que sí. No cubre las confirmaciones de borrado.</summary>
    public static bool ResponderSi { get; set; }

    public static bool Preguntar(string pregunta) =>
        Preguntar(pregunta, ResponderSi, Console.IsInputRedirected, Console.ReadLine);

    /// <summary>Con --yes responde sí. Sin --yes y con la entrada redirigida no pregunta: lanza <see cref="PreguntaSinEntradaException"/>.</summary>
    internal static bool Preguntar(string pregunta, bool responderSi, bool entradaRedirigida, Func<string?> leer)
    {
        if (responderSi) { Console.WriteLine(pregunta + " " + Textos.T("cli.respondido.si")); return true; }
        if (entradaRedirigida) throw new PreguntaSinEntradaException();
        Console.Write(pregunta + " ");
        var resp = leer()?.Trim().ToLowerInvariant();
        return resp is "s" or "si" or "sí" or "y" or "yes";
    }

    public static int Cerrar(Servicios s, Report informe, IReadOnlyList<DiskHealth> salud)
    {
        Console.WriteLine(Operaciones.Resumen(informe));
        foreach (var l in Operaciones.Fallas(informe)) Console.Error.WriteLine("  " + l);
        try { Console.WriteLine(Textos.T("fin.informe", Operaciones.EscribirInforme(s, informe, salud))); }
        catch (Exception e) { Console.Error.WriteLine(Textos.T("fin.informe.error", e.Message)); }
        return Operaciones.CodigoSalida(informe);
    }
}

/// <summary>Hay que preguntar algo pero no hay quien conteste (entrada redirigida) y no vino --yes.</summary>
internal sealed class PreguntaSinEntradaException : Exception
{
    public PreguntaSinEntradaException() : base("Pregunta sin entrada interactiva y sin --yes.") { }
}
