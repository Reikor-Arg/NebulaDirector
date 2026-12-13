// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.RegularExpressions;
using NebulaDirector.Core.Contracts;
using NebulaDirector.Core.Surface;
using LogLevel = NebulaDirector.Core.Contracts.LogLevel;

namespace NebulaDirector.App.Estado;

internal sealed record ResultadoSuperficie(SurfaceResult Resultado, string? RutaInforme, string? ErrorInforme);

/// <summary>
/// Una Prueba de superficie desde la ventana: corre ISurfaceTest en otro hilo, junta el progreso y arma el informe HTML al final.
/// El Core entrega el mapa completo solo al terminar; mientras corre, los ilegibles se leen del registro ("en el byte N").
/// </summary>
internal sealed partial class SesionSuperficie
{
    private readonly ISurfaceTest _prueba;
    private readonly IReportWriter? _informes;
    private readonly string _dirInformes;
    private readonly HashSet<long> _bytesIlegibles = new();
    private readonly object _candado = new();

    public SesionSuperficie(ISurfaceTest prueba, IReportWriter? informes, string dirInformes)
    {
        _prueba = prueba; _informes = informes; _dirInformes = dirInformes;
        Progreso.AlRegistrar = AlRegistrar;
    }

    public ProgresoAcumulado Progreso { get; } = new();

    [GeneratedRegex(@"en el byte (\d+)")]
    private static partial Regex ByteIlegible();

    private void AlRegistrar(LogLevel nivel, string mensaje)
    {
        if (nivel != LogLevel.Warning || ByteIlegible().Match(mensaje) is not { Success: true } m || !long.TryParse(m.Groups[1].Value, out var b)) return;
        lock (_candado) _bytesIlegibles.Add(b);
    }

    /// <summary>Mapa para dibujar ahora, con <paramref name="celdas"/> celdas como máximo.</summary>
    public SurfaceBlockState[] MapaParcial(int celdas)
    {
        var p = Progreso.Ultimo;
        if (p is null || p.ItemsTotal <= 0) return Array.Empty<SurfaceBlockState>();
        long bloque = p.ItemsDone > 0 ? Math.Max(1, p.BytesDone / p.ItemsDone) : Math.Max(1, p.BytesTotal / p.ItemsTotal);
        long[] bytes;
        lock (_candado) bytes = _bytesIlegibles.ToArray();
        var malos = bytes.Select(b => b / bloque).Distinct().ToList();
        return GrillaSuperficie.Parcial(p.ItemsTotal, p.ItemsDone, malos, celdas);
    }

    public async Task<ResultadoSuperficie> EjecutarAsync(DiskInfo disco, CancellationToken ct)
    {
        var inicio = DateTime.UtcNow;
        SurfaceResult r;
        SurfaceDetail d;
        if (_prueba is SurfaceTest real)
            (r, d) = await real.RunDetailedAsync(disco, Progreso, ct).ConfigureAwait(false);
        else
        {
            r = await _prueba.RunAsync(disco, Progreso, ct).ConfigureAwait(false);
            d = new SurfaceDetail(new double[r.Map.Blocks.Count], Array.Empty<long>(), false, 0, 0, DateTime.UtcNow - inicio);
        }
        if (_informes is null) return new ResultadoSuperficie(r, null, null);
        try { return new ResultadoSuperficie(r, _informes.WriteHtml(SurfaceReports.FromSurface(disco, r, d, inicio), _dirInformes), null); }
        catch (Exception e) { return new ResultadoSuperficie(r, null, e.Message); }
    }
}
