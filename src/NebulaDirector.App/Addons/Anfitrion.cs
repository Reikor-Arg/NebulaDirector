// SPDX-License-Identifier: GPL-3.0-or-later
using System.Resources;
using NebulaDirector.App.Consola;

namespace NebulaDirector.App.Addons;

/// <summary>Lo que los addons registraron. <see cref="Actual"/> es el que usan la consola y la ventana; null = sin addons.</summary>
internal sealed class Anfitrion : IAnfitrion
{
    public static Anfitrion? Actual { get; set; }

    private sealed record Comando(Func<string[], ResultadoArgumentos> Parser, Type Tipo, Func<Servicios, ComandoConsola, CancellationToken, int> Ejecutar);

    private readonly Dictionary<string, Comando> _comandos = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Type, Comando> _porTipo = new();
    private readonly List<(string Prefijo, ResourceManager Es, ResourceManager En)> _textos = new();

    public Anfitrion(Servicios servicios) { Servicios = servicios; }

    public Servicios Servicios { get; }
    public List<VistaAddon> Vistas { get; } = new();
    public List<AccionAsistenteAddon> Acciones { get; } = new();
    public List<Func<string>> Ayudas { get; } = new();
    public List<Func<Task>> Arranque { get; } = new();

    public void RegistrarVista(VistaAddon vista) => Vistas.Add(vista);
    public void RegistrarAccionAsistente(AccionAsistenteAddon accion) => Acciones.Add(accion);
    public void RegistrarAyuda(Func<string> lineas) => Ayudas.Add(lineas);
    public void RegistrarArranque(Func<Task> tarea) => Arranque.Add(tarea);
    public void RegistrarTextos(string prefijo, ResourceManager es, ResourceManager en) => _textos.Add((prefijo, es, en));

    public void RegistrarComando<T>(string nombre, Func<string[], ResultadoArgumentos> parser, Func<Servicios, T, CancellationToken, int> ejecutar) where T : ComandoConsola
    {
        var c = new Comando(parser, typeof(T), (s, cmd, ct) => ejecutar(s, (T)cmd, ct));
        _comandos[nombre] = c;
        _porTipo[typeof(T)] = c;
    }

    /// <summary>Pasa todo lo registrado en <paramref name="otro"/> a este anfitrión y activa sus textos.</summary>
    public void Absorber(Anfitrion otro)
    {
        Vistas.AddRange(otro.Vistas);
        Acciones.AddRange(otro.Acciones);
        Ayudas.AddRange(otro.Ayudas);
        Arranque.AddRange(otro.Arranque);
        foreach (var (n, c) in otro._comandos) { _comandos[n] = c; _porTipo[c.Tipo] = c; }
        foreach (var t in otro._textos) Textos.RegistrarRecursos(t.Prefijo, t.Es, t.En);
    }

    /// <summary>Null si ningún addon registró ese comando.</summary>
    public ResultadoArgumentos? Parsear(string nombre, string[] resto) =>
        _comandos.TryGetValue(nombre, out var c) ? c.Parser(resto) : null;

    public int? Ejecutar(Servicios s, ComandoConsola cmd, CancellationToken ct) =>
        _porTipo.TryGetValue(cmd.GetType(), out var c) ? c.Ejecutar(s, cmd, ct) : null;

    public IReadOnlyList<string> LineasDeAyuda() => Ayudas.Select(a => a()).ToList();

    /// <summary>Corre las tareas de arranque de los addons una tras otra; si una falla lo deja en arranque.log y sigue.</summary>
    public Task EjecutarArranqueAsync() => Task.Run(async () =>
    {
        foreach (var t in Arranque.ToList())
        {
            try { await t().ConfigureAwait(false); }
            catch (Exception e) { NebulaDirector.App.Arranque.Registrar("falló una tarea de arranque de un addon: " + e.Message); }
        }
    });
}
