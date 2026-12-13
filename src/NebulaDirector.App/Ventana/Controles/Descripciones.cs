// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Ventana.Controles;

/// <summary>Textos de discos y particiones que comparten la tabla y el mapa.</summary>
internal static class Descripciones
{
    public static string Estilo(PartitionStyleKind e) => Textos.T("ui.estilo." + e.ToString().ToLowerInvariant());

    public static string Tipo(PartitionView p)
    {
        var partes = new List<string> { Textos.T("ui.tipo." + p.Kind.ToString().ToLowerInvariant()) };
        foreach (var m in new[] { LayoutMarks.System, LayoutMarks.BitLocker, LayoutMarks.Dynamic, LayoutMarks.PoolMember, LayoutMarks.ZfsMember })
            if (p.Marks.HasFlag(m) && !(m == LayoutMarks.System && p.Kind == PartitionKind.System)) partes.Add(Textos.T("ui.marca." + m.ToString().ToLowerInvariant()));
        return string.Join(", ", partes);
    }

    /// <summary>La letra de unidad como se muestra ("D:"). El contrato guarda la letra sola ("D"); los dos puntos se agregan solo acá.</summary>
    public static string Letra(string letra) => char.ToUpperInvariant(letra.Trim()[0]) + ":";

    /// <summary>"C: Windows", la letra sola, la etiqueta o, si no hay nada, el tipo (EFI, MSR...).</summary>
    public static string Nombre(PartitionView p)
    {
        var letra = p.Info.DriveLetter;
        if (!string.IsNullOrWhiteSpace(letra)) return string.IsNullOrEmpty(p.Label) ? Letra(letra) : $"{Letra(letra)} {p.Label}";
        return !string.IsNullOrEmpty(p.Label) ? p.Label : Textos.T("ui.tipo." + p.Kind.ToString().ToLowerInvariant());
    }

    public static string Disco(DiskView d) =>
        Textos.T("ui.fila.disco", d.Disk.Number, d.Disk.Model, Estilo(d.Disk.Style), Formato.Bytes(d.Disk.SizeBytes));

    public static string Sistema(PartitionView p) => string.IsNullOrEmpty(p.Info.FileSystem) ? "-" : p.Info.FileSystem!;

    public static string Usado(PartitionView p) => p.UsedBytes is { } u ? Formato.Bytes(u) : "-";

    public static string Libre(PartitionView p) => p.UsedBytes is { } u ? Formato.Bytes(Math.Max(0, p.Info.Length - u)) : "-";
}
