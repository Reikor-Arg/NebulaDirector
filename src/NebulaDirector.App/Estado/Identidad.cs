// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Estado;

/// <summary>
/// Identidad de un disco y de una partición que no depende de la numeración de Windows (que cambia al borrar, reiniciar o conectar discos).
/// Sirve para que la selección y las operaciones sigan hablando del mismo disco aunque se vuelva a leer el layout.
/// </summary>
internal static class Identidad
{
    /// <summary>UniqueId, o la serie si no hay, o modelo y tamaño como último recurso.</summary>
    public static string Disco(DiskInfo d) =>
        !string.IsNullOrWhiteSpace(d.UniqueId) ? "U:" + d.UniqueId.Trim()
        : !string.IsNullOrWhiteSpace(d.Serial) ? "S:" + d.Serial.Trim()
        : $"M:{d.Model}|{d.SizeBytes}";

    /// <summary>GUID GPT si lo tiene; si no (MBR), posición, largo y tipo.</summary>
    public static string Particion(PartitionInfo p) =>
        p.GptId is { } g && g != Guid.Empty ? "G:" + g : $"O:{p.Offset}:{p.Length}:{p.MbrType}";

    /// <summary>El disco de <paramref name="original"/> entre los actuales. Si hay dos iguales, solo el que conserva el número; si no, null.</summary>
    public static DiskView? BuscarDisco(IEnumerable<DiskView> actuales, DiskInfo original)
    {
        var id = Disco(original);
        var c = actuales.Where(d => Disco(d.Disk) == id).ToList();
        return c.Count <= 1 ? c.FirstOrDefault() : c.FirstOrDefault(d => d.Disk.Number == original.Number);
    }

    public static PartitionView? BuscarParticion(DiskView disco, PartitionInfo original)
    {
        var id = Particion(original);
        return disco.Partitions.FirstOrDefault(p => Particion(p.Info) == id);
    }

    /// <summary>
    /// Comprueba contra el layout recién leído que el disco (y la partición, si se da) siguen siendo los elegidos: misma identidad,
    /// mismo número, misma posición y misma letra. Devuelve la clave del texto del motivo, o null si todo coincide.
    /// </summary>
    public static string? Revalidar(IReadOnlyList<DiskView> actuales, DiskInfo disco, PartitionInfo? particion = null)
    {
        var d = BuscarDisco(actuales, disco);
        if (d is null || d.Disk.Number != disco.Number) return "ui.reval.disco";
        if (particion is null) return null;
        var p = BuscarParticion(d, particion);
        if (p is null || p.Info.Number != particion.Number || p.Info.Offset != particion.Offset) return "ui.reval.particion";
        if (!string.Equals(p.Info.DriveLetter ?? "", particion.DriveLetter ?? "", StringComparison.OrdinalIgnoreCase)) return "ui.reval.letra";
        return null;
    }
}
