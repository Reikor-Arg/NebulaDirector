// SPDX-License-Identifier: GPL-3.0-or-later
using NebulaDirector.Core.Contracts;

namespace NebulaDirector.App.Estado;

/// <summary>Colores de estado compartidos por la vista de Salud y la grilla de Superficie. Pura: solo devuelve colores.</summary>
internal static class ColoresEstado
{
    public static readonly Color Bueno = Color.FromArgb(0x2F, 0x8F, 0x5B);
    public static readonly Color BuenoClaro = Color.FromArgb(0xE3, 0xF3, 0xEA);
    public static readonly Color Precaucion = Color.FromArgb(0xB7, 0x7A, 0x0B);
    public static readonly Color PrecaucionClaro = Color.FromArgb(0xFB, 0xF0, 0xD3);
    public static readonly Color Malo = Color.FromArgb(0xC0, 0x39, 0x2B);
    public static readonly Color MaloClaro = Color.FromArgb(0xFA, 0xE3, 0xDF);
    public static readonly Color Desconocido = Color.FromArgb(0x6B, 0x77, 0x88);
    public static readonly Color DesconocidoClaro = Color.FromArgb(0xEC, 0xEF, 0xF3);

    // Bloques de la superficie.
    public static readonly Color BloquePendiente = Color.FromArgb(0xE3, 0xE7, 0xEC);
    public static readonly Color BloqueOk = Color.FromArgb(0x4C, 0xAF, 0x7D);
    public static readonly Color BloqueLento = Color.FromArgb(0xE8, 0xA8, 0x2E);
    public static readonly Color BloqueError = Color.FromArgb(0xC0, 0x39, 0x2B);

    public static (Color Fondo, Color Texto) Salud(HealthStatus s) => s switch
    {
        HealthStatus.Ok => (BuenoClaro, Bueno),
        HealthStatus.Warning => (PrecaucionClaro, Precaucion),
        HealthStatus.Bad => (MaloClaro, Malo),
        _ => (DesconocidoClaro, Desconocido),
    };

    public static Color Bloque(SurfaceBlockState s) => s switch
    {
        SurfaceBlockState.Ok => BloqueOk,
        SurfaceBlockState.Slow => BloqueLento,
        SurfaceBlockState.Error => BloqueError,
        _ => BloquePendiente,
    };

    /// <summary>Estado de la temperatura de un disco (como lo marcan los programas de salud: menos de 50 bien, hasta 60 precaución).</summary>
    public static HealthStatus Temperatura(int? celsius) => celsius switch
    {
        null => HealthStatus.Unknown,
        < 50 => HealthStatus.Ok,
        < 60 => HealthStatus.Warning,
        _ => HealthStatus.Bad,
    };
}
