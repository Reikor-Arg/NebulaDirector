// SPDX-License-Identifier: GPL-3.0-or-later
using System.Resources;
using NebulaDirector.App.Consola;
using NebulaDirector.App.Estado;
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Addons;

/// <summary>Un módulo opcional que se carga desde NebulaDirector.Addon.dll (junto al .exe, con el hash fijado al compilar).</summary>
internal interface INebulaAddon
{
    /// <summary>Versión del contrato con el programa. Si no es <see cref="CargadorAddons.VersionContrato"/>, no se carga.</summary>
    int ContractVersion { get; }

    string Id { get; }

    /// <summary>Se llama una sola vez, antes de procesar los argumentos. Si lanza, no queda nada registrado.</summary>
    void Registrar(IAnfitrion host);
}

/// <summary>Lo que el programa ofrece al addon para sumar vistas, acciones, comandos de consola, textos y tareas de arranque.</summary>
internal interface IAnfitrion
{
    Servicios Servicios { get; }

    /// <summary>Una vista a pantalla completa de la ventana con su botón en la barra.</summary>
    void RegistrarVista(VistaAddon vista);

    /// <summary>Una acción en la sección Asistentes del panel izquierdo.</summary>
    void RegistrarAccionAsistente(AccionAsistenteAddon accion);

    /// <summary>Un comando de consola: <paramref name="nombre"/> es la primera palabra; el parser recibe el resto de los argumentos.</summary>
    void RegistrarComando<T>(string nombre, Func<string[], ResultadoArgumentos> parser, Func<Servicios, T, CancellationToken, int> ejecutar) where T : ComandoConsola;

    /// <summary>Una línea (o varias) que la ayuda de la consola agrega a la lista de comandos.</summary>
    void RegistrarAyuda(Func<string> lineas);

    /// <summary>Textos del addon: las claves cuyo prefijo (lo anterior al primer punto) coincide se buscan también acá.</summary>
    void RegistrarTextos(string prefijo, ResourceManager es, ResourceManager en);

    /// <summary>Tarea de mejor esfuerzo que corre al arrancar, después de importar los pools. Nunca tumba la aplicación.</summary>
    void RegistrarArranque(Func<Task> tarea);
}

/// <summary>Lo que la ventana le da a la vista y a las acciones del addon.</summary>
internal interface IContextoVentana
{
    Servicios Servicios { get; }
    IReadOnlyList<DiskView> Discos { get; }
    Form Ventana { get; }
    void VolverADiscos();

    /// <summary>Muestra la vista del addon con ese id.</summary>
    Task MostrarVistaAsync(string id);

    /// <summary>Abre el diálogo sobre la ventana y, al cerrarse, relee los discos.</summary>
    Task MostrarDialogoAsync(Form dialogo);
}

internal interface IVistaAddon
{
    Control Control { get; }

    /// <summary>La ventana pasó a mostrar esta vista.</summary>
    Task MostrarAsync();

    /// <summary>La ventana principal terminó de abrirse y de leer los discos (para pedidos propios del addon al iniciar).</summary>
    Task AlAbrirVentanaAsync();
}

/// <summary>Vista del addon + su botón en la barra (<paramref name="ClaveTexto"/> es una clave de texto).</summary>
internal sealed record VistaAddon(string Id, string ClaveTexto, string Glifo, Func<IContextoVentana, IVistaAddon> Crear);

internal sealed record AccionAsistenteAddon(string Id, string ClaveTexto, string Glifo, Func<IContextoVentana, Task> Ejecutar);
