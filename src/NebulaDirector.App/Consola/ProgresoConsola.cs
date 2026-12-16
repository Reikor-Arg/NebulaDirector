// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.App;
using NebulaDirector.Core.Contracts;
using LogLevel = NebulaDirector.Core.Contracts.LogLevel;

namespace NebulaDirector.App.Consola;

/// <summary>Progreso en una sola línea que se reescribe; los mensajes del log salen en líneas aparte.</summary>
internal sealed class ProgresoConsola : IProgressSink
{
    private readonly object _lock = new();
    private int _largoLinea;
    private long _ultimo;
    private readonly bool _sinErrores;

    /// <param name="sinErrores">No escribe las líneas [Error]: el que llama muestra el motivo en el resumen final.</param>
    public ProgresoConsola(bool sinErrores = false) { _sinErrores = sinErrores; }

    public void Report(ProgressInfo p)
    {
        lock (_lock)
        {
            var ahora = Environment.TickCount64;
            if (ahora - _ultimo < 200 && p.BytesDone < p.BytesTotal) return;
            _ultimo = ahora;
            var linea = $"{Formato.Decimal1(Formato.Porcentaje(p))}%  {Formato.Bytes(p.BytesDone)}/{Formato.Bytes(p.BytesTotal)}  " +
                        $"{Formato.Bytes((long)p.BytesPerSecond)}/s  {Textos.T("cli.restante", Formato.Restante(p))}  {p.CurrentItem ?? p.Phase}";
            Escribir(linea);
        }
    }

    public void Log(LogLevel level, string message)
    {
        if (_sinErrores && level == LogLevel.Error) return;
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
