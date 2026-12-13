// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Estado;

/// <summary>
/// Discos leídos + elemento seleccionado. Lo comparten la tabla, el mapa y el panel; sin WinForms.
/// La selección se recuerda por identidad (disco por UniqueId/serie, partición por GUID u offset), no por número: al releer los discos
/// sigue apuntando a lo mismo aunque Windows renumere, y si ya no existe queda el disco (o nada si desapareció el disco).
/// </summary>
internal sealed class EstadoDiscos
{
    private sealed record Clave(string Disco, string? Particion, long? OffsetLibre, bool ParticionPerdida);

    private IReadOnlyList<DiskView> _discos = Array.Empty<DiskView>();
    private ElementoRef? _elegido;
    private Clave? _clave;

    /// <summary>Se dispara cuando cambian los discos o la selección.</summary>
    public event EventHandler? Cambio;

    public IReadOnlyList<DiskView> Discos => _discos;

    public ElementoRef? Elegido => _elegido;

    public void Cargar(IReadOnlyList<DiskView> discos)
    {
        _discos = discos;
        if (_elegido is not null)
        {
            _clave ??= CrearClave(_elegido);   // se eligió antes de leer: se interpreta contra los discos nuevos
            if (_clave is null) _elegido = null; else Reubicar(_clave);
        }
        Cambio?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Busca de nuevo lo elegido en los discos actuales y actualiza los números.</summary>
    private void Reubicar(Clave k)
    {
        var d = _discos.FirstOrDefault(x => Identidad.Disco(x.Disk) == k.Disco && x.Disk.Number == _elegido!.Disco)
                ?? Unico(_discos.Where(x => Identidad.Disco(x.Disk) == k.Disco).ToList());
        if (d is null) { _elegido = null; _clave = null; return; }            // el disco ya no está
        var soloDisco = new ElementoRef(d.Disk.Number);
        if (k.ParticionPerdida) { _elegido = soloDisco; _clave = new Clave(k.Disco, null, null, false); return; }
        if (k.Particion is { } pid)
        {
            var p = d.Partitions.FirstOrDefault(x => Identidad.Particion(x.Info) == pid);
            if (p is null) { _elegido = soloDisco; _clave = new Clave(k.Disco, null, null, false); return; }   // la partición desapareció: queda el disco
            _elegido = new ElementoRef(d.Disk.Number, p.Info.Number);
            return;
        }
        if (k.OffsetLibre is { } o)
        {
            if (d.Unallocated.All(u => u.Offset != o)) { _elegido = soloDisco; _clave = new Clave(k.Disco, null, null, false); return; }
            _elegido = new ElementoRef(d.Disk.Number, null, o);
            return;
        }
        _elegido = soloDisco;
    }

    private static DiskView? Unico(List<DiskView> l) => l.Count == 1 ? l[0] : null;

    public void Seleccionar(ElementoRef? elemento)
    {
        if (Equals(_elegido, elemento)) return;
        _elegido = elemento;
        _clave = elemento is null ? null : CrearClave(elemento);
        Cambio?.Invoke(this, EventArgs.Empty);
    }

    private Clave? CrearClave(ElementoRef r)
    {
        var d = _discos.FirstOrDefault(x => x.Disk.Number == r.Disco);
        if (d is null) return null;
        var disco = Identidad.Disco(d.Disk);
        if (r.Particion is { } n)
        {
            var p = d.Partitions.FirstOrDefault(x => x.Info.Number == n);
            return p is null ? new Clave(disco, null, null, true) : new Clave(disco, Identidad.Particion(p.Info), null, false);
        }
        return new Clave(disco, null, r.OffsetLibre, false);
    }

    public Seleccion Seleccion => _elegido is null ? Seleccion.Ninguna : Resolver(_elegido);

    private Seleccion Resolver(ElementoRef r)
    {
        var disco = _discos.FirstOrDefault(d => d.Disk.Number == r.Disco);
        if (disco is null) return Seleccion.Ninguna;
        if (r.Particion is { } n)
            return new Seleccion(disco, disco.Partitions.FirstOrDefault(p => p.Info.Number == n));
        if (r.OffsetLibre is { } o)
            return new Seleccion(disco, null, disco.Unallocated.FirstOrDefault(u => u.Offset == o));
        return new Seleccion(disco);
    }
}
