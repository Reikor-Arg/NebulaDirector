using TrueCopyClone.App;
using TrueCopyClone.Core.Contracts;
using LogLevel = TrueCopyClone.Core.Contracts.LogLevel;

namespace TrueCopyClone.App.Consola;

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
            return r.Comando switch
            {
                ComandoAyuda => Ayuda(),
                ComandoDiscos => Discos(s),
                ComandoSalud c => Salud(s, c),
                ComandoCopia c => Copiar(s, c, cts.Token),
                ComandoClon c => Clonar(s, c, cts.Token),
                _ => 2,
            };
        }
        catch (OperationCanceledException) { Console.Error.WriteLine(Textos.T("fin.cancelado")); return 2; }
        catch (Exception e) { Console.Error.WriteLine(Textos.T("error.generico", e.Message)); return 2; }
        finally { Console.CancelKeyPress -= alCancelar; }
    }

    private static int Ayuda() { Console.WriteLine(Textos.T("cli.ayuda")); return 0; }

    private static int Discos(Servicios s)
    {
        var discos = s.Discos.GetDisks();
        if (discos.Count == 0) { Console.WriteLine(Textos.T("cli.disks.vacio")); return 0; }
        foreach (var d in discos)
            Console.WriteLine($"{Operaciones.DescripcionDisco(d)} - {d.Style.ToString().ToUpperInvariant()}");
        return 0;
    }

    private static int Salud(Servicios s, ComandoSalud c)
    {
        var h = Operaciones.ChequearSalud(s, new[] { c.Disco })[0];
        Console.WriteLine(Operaciones.TextoSalud(h));
        return h.Status == HealthStatus.Ok ? 0 : 1;
    }

    /// <summary>Muestra la salud y, si algo no está Ok, pregunta si se sigue.</summary>
    private static (bool Seguir, IReadOnlyList<DiskHealth> Salud) ChequeoPrevio(Servicios s, IEnumerable<int> discos)
    {
        Console.WriteLine(Textos.T("salud.chequeando"));
        var salud = Operaciones.ChequearSalud(s, discos);
        if (!Operaciones.HayProblemas(salud)) return (true, salud);
        foreach (var h in salud) Console.WriteLine(Operaciones.TextoSalud(h));
        return (Preguntar(Textos.T("salud.aviso") + " " + Textos.T("cli.sino")), salud);
    }

    private static bool Preguntar(string pregunta)
    {
        Console.Write(pregunta + " ");
        var resp = Console.ReadLine()?.Trim().ToLowerInvariant();
        return resp is "s" or "si" or "sí" or "y" or "yes";
    }

    private static int Copiar(Servicios s, ComandoCopia c, CancellationToken ct)
    {
        var (seguir, salud) = ChequeoPrevio(s, Operaciones.DiscosDeRutas(s, c.Origen, c.Destino));
        if (!seguir) { Console.WriteLine(Textos.T("fin.cancelado")); return 2; }

        var progreso = new ProgresoConsola();
        var opciones = new CopyOptions(c.Origen, c.Destino, c.Conflictos, c.UsarInstantanea);
        var informe = s.Copia.RunAsync(opciones, new ResolverConsola(progreso), progreso, ct).GetAwaiter().GetResult();
        progreso.Terminar();
        return Cerrar(s, informe, salud);
    }

    private static int Clonar(Servicios s, ComandoClon c, CancellationToken ct)
    {
        var plan = s.Clon.Plan(new CloneOptions(c.DiscoOrigen, c.DiscoDestino, c.Convertir));
        Console.WriteLine(Operaciones.TextoPlan(plan));
        if (!SerieDestino.Coincide(plan.Destination, c.ConfirmarSerie))
        {
            var d = plan.Destination;
            Console.Error.WriteLine(Textos.T("cli.err.serie", d.Number, d.Model, Formato.Bytes(d.SizeBytes),
                SerieDestino.Esperada(d) ?? "-", Textos.T(SerieDestino.UsaUniqueId(d) ? "cli.err.serie.uid" : "cli.err.serie.serial"), c.ConfirmarSerie));
            return 2;
        }
        var (seguir, salud) = ChequeoPrevio(s, new[] { c.DiscoOrigen, c.DiscoDestino });
        if (!seguir) { Console.WriteLine(Textos.T("fin.cancelado")); return 2; }

        var progreso = new ProgresoConsola();
        var informe = s.Clon.RunAsync(plan, progreso, ct).GetAwaiter().GetResult();
        progreso.Terminar();
        return Cerrar(s, informe, salud);
    }

    private static int Cerrar(Servicios s, Report informe, IReadOnlyList<DiskHealth> salud)
    {
        Console.WriteLine(Operaciones.Resumen(informe));
        foreach (var l in Operaciones.Fallas(informe)) Console.Error.WriteLine("  " + l);
        try { Console.WriteLine(Textos.T("fin.informe", Operaciones.EscribirInforme(s, informe, salud))); }
        catch (Exception e) { Console.Error.WriteLine(Textos.T("fin.informe.error", e.Message)); }
        return Operaciones.CodigoSalida(informe);
    }
}

/// <summary>Progreso en una sola línea que se reescribe; los mensajes del log salen en líneas aparte.</summary>
internal sealed class ProgresoConsola : IProgressSink
{
    private readonly object _lock = new();
    private int _largoLinea;
    private long _ultimo;

    public void Report(ProgressInfo p)
    {
        lock (_lock)
        {
            var ahora = Environment.TickCount64;
            if (ahora - _ultimo < 200 && p.BytesDone < p.BytesTotal) return;
            _ultimo = ahora;
            var linea = $"{Formato.Porcentaje(p):0.0}%  {Formato.Bytes(p.BytesDone)}/{Formato.Bytes(p.BytesTotal)}  " +
                        $"{Formato.Bytes((long)p.BytesPerSecond)}/s  {Textos.T("cli.restante", Formato.Restante(p))}  {p.CurrentItem ?? p.Phase}";
            Escribir(linea);
        }
    }

    public void Log(LogLevel level, string message)
    {
        lock (_lock)
        {
            Limpiar();
            var w = level == LogLevel.Info ? Console.Out : Console.Error;
            w.WriteLine($"[{level}] {message}");
        }
    }

    /// <summary>Borra la línea de progreso para poder escribir otra cosa (preguntas, mensajes).</summary>
    public void Limpiar()
    {
        if (_largoLinea == 0) return;
        Console.Write("\r" + new string(' ', _largoLinea) + "\r");
        _largoLinea = 0;
    }

    public void Terminar() { lock (_lock) { Limpiar(); } }

    private void Escribir(string linea)
    {
        var ancho = 80;
        try { if (!Console.IsOutputRedirected) ancho = Console.WindowWidth; } catch { }
        if (linea.Length > ancho - 1) linea = linea[..(ancho - 1)];
        Console.Write("\r" + linea.PadRight(_largoLinea));
        _largoLinea = linea.Length;
    }

    public object Candado => _lock;
}

/// <summary>Pregunta los Conflictos por consola.</summary>
internal sealed class ResolverConsola : IConflictResolver
{
    private readonly ProgresoConsola _progreso;
    public ResolverConsola(ProgresoConsola progreso) => _progreso = progreso;

    public ConflictDecision Resolve(ConflictInfo info)
    {
        lock (_progreso.Candado)
        {
            _progreso.Limpiar();
            Console.WriteLine(Textos.T("conflicto.texto", info.RelativePath));
            Console.WriteLine("  " + Textos.T("conflicto.origen", Formato.Bytes(info.SourceSize), Formato.Fecha(info.SourceModifiedUtc)));
            Console.WriteLine("  " + Textos.T("conflicto.destino", Formato.Bytes(info.DestinationSize), Formato.Fecha(info.DestinationModifiedUtc)));
            while (true)
            {
                Console.Write(Textos.T("cli.conflicto") + " ");
                var linea = Console.ReadLine();
                if (linea is null) return new ConflictDecision(ConflictAction.Skip, true); // sin entrada: no se pisa nada
                linea = linea.Trim();
                var todos = linea.EndsWith('*');
                linea = linea.TrimEnd('*').Trim();
                var accion = linea switch
                {
                    "1" => ConflictAction.Overwrite,
                    "2" => ConflictAction.Skip,
                    "3" => ConflictAction.CreateNumbered,
                    _ => (ConflictAction?)null,
                };
                if (accion is { } a) return new ConflictDecision(a, todos);
            }
        }
    }
}
