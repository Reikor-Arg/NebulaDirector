using DiskSavior.Core.Contracts;

namespace DiskSavior.App.Estado;

/// <summary>Discos leídos + elemento seleccionado. Lo comparten la tabla, el mapa y el panel; sin WinForms.</summary>
internal sealed class EstadoDiscos
{
    private IReadOnlyList<DiskView> _discos = Array.Empty<DiskView>();
    private ElementoRef? _elegido;

    /// <summary>Se dispara cuando cambian los discos o la selección.</summary>
    public event EventHandler? Cambio;

    public IReadOnlyList<DiskView> Discos => _discos;

    public ElementoRef? Elegido => _elegido;

    public void Cargar(IReadOnlyList<DiskView> discos)
    {
        _discos = discos;
        if (_elegido is not null && Resolver(_elegido).Disco is null) _elegido = null;   // el disco ya no está
        else if (_elegido is not null && Resolver(_elegido) is { Particion: null, Libre: null } && (_elegido.Particion is not null || _elegido.OffsetLibre is not null))
            _elegido = new ElementoRef(_elegido.Disco);                                  // desapareció la partición o el hueco: queda el disco
        Cambio?.Invoke(this, EventArgs.Empty);
    }

    public void Seleccionar(ElementoRef? elemento)
    {
        if (Equals(_elegido, elemento)) return;
        _elegido = elemento;
        Cambio?.Invoke(this, EventArgs.Empty);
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
