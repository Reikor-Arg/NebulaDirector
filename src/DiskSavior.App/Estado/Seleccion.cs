using DiskSavior.Core.Contracts;

namespace DiskSavior.App.Estado;

/// <summary>Qué eligió el usuario, por clave estable (sobrevive a que se vuelvan a leer los discos).</summary>
public sealed record ElementoRef(int Disco, int? Particion = null, long? OffsetLibre = null);

/// <summary>La selección resuelta contra los discos actuales. Solo uno de Particion / Libre viene con valor.</summary>
public sealed record Seleccion(DiskView? Disco, PartitionView? Particion = null, UnallocatedSpace? Libre = null)
{
    public static readonly Seleccion Ninguna = new((DiskView?)null);
}
