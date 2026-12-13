// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Estado;

/// <summary>Qué eligió el usuario, con los números de la lectura actual. <see cref="EstadoDiscos"/> lo recuerda por identidad (ver <see cref="Identidad"/>) y lo renumera al releer.</summary>
public sealed record ElementoRef(int Disco, int? Particion = null, long? OffsetLibre = null);

/// <summary>La selección resuelta contra los discos actuales. Solo uno de Particion / Libre viene con valor.</summary>
public sealed record Seleccion(DiskView? Disco, PartitionView? Particion = null, UnallocatedSpace? Libre = null)
{
    public static readonly Seleccion Ninguna = new((DiskView?)null);
}
