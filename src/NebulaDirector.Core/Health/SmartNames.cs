// SPDX-License-Identifier: GPL-3.0-or-later
namespace NebulaDirector.Core.Health;

/// <summary>
/// Nombres de los atributos SMART ATA (es / en). Fuente: convenciones de uso común en smartmontools (drivedb.h) y
/// CrystalDiskInfo; el significado de algunos ids varía por fabricante, acá va el más extendido.
/// </summary>
internal static class SmartNames
{
    private static readonly Dictionary<int, (string Es, string En)> Table = new()
    {
        [0x01] = ("Tasa de errores de lectura", "Read Error Rate"),
        [0x02] = ("Rendimiento", "Throughput Performance"),
        [0x03] = ("Tiempo de arranque del motor", "Spin-Up Time"),
        [0x04] = ("Ciclos de arranque/parada", "Start/Stop Count"),
        [0x05] = ("Sectores reasignados", "Reallocated Sectors Count"),
        [0x07] = ("Tasa de errores de posicionamiento", "Seek Error Rate"),
        [0x08] = ("Tiempo de posicionamiento", "Seek Time Performance"),
        [0x09] = ("Horas encendido", "Power-On Hours"),
        [0x0A] = ("Reintentos de arranque del motor", "Spin Retry Count"),
        [0x0B] = ("Reintentos de calibración", "Recalibration Retries"),
        [0x0C] = ("Ciclos de encendido", "Power Cycle Count"),
        [0xAA] = ("Bloques malos disponibles", "Available Reserved Space"),
        [0xAB] = ("Fallas de programación", "Program Fail Count"),
        [0xAC] = ("Fallas de borrado", "Erase Fail Count"),
        [0xAD] = ("Desgaste de bloques (borrados)", "Wear Leveling Count"),
        [0xAE] = ("Apagados inesperados", "Unexpected Power Loss Count"),
        [0xAF] = ("Fallas de programación (peor caso)", "Program Fail Count (Worst Case)"),
        [0xB1] = ("Desgaste (rango de nivelación)", "Wear Range Delta"),
        [0xB3] = ("Bloques de reserva usados", "Used Reserved Block Count"),
        [0xB4] = ("Bloques de reserva sin usar", "Unused Reserved Block Count"),
        [0xB5] = ("Fallas de programación", "Program Fail Count"),
        [0xB6] = ("Fallas de borrado", "Erase Fail Count"),
        [0xB7] = ("Errores SATA de la interfaz", "SATA Downshift / Interface Error Count"),
        [0xB8] = ("Errores de extremo a extremo", "End-to-End Error"),
        [0xBB] = ("Errores incorregibles informados", "Reported Uncorrectable Errors"),
        [0xBC] = ("Comandos agotados por tiempo", "Command Timeout"),
        [0xBD] = ("Escrituras con altura de vuelo alta", "High Fly Writes"),
        [0xBE] = ("Temperatura del flujo de aire", "Airflow Temperature"),
        [0xBF] = ("Errores por golpes", "G-Sense Error Rate"),
        [0xC0] = ("Retracciones por apagado", "Power-Off Retract Count"),
        [0xC1] = ("Ciclos de estacionado de cabezas", "Load/Unload Cycle Count"),
        [0xC2] = ("Temperatura", "Temperature"),
        [0xC3] = ("Errores corregidos por ECC", "Hardware ECC Recovered"),
        [0xC4] = ("Eventos de reasignación", "Reallocation Event Count"),
        [0xC5] = ("Sectores pendientes de reasignar", "Current Pending Sector Count"),
        [0xC6] = ("Sectores incorregibles", "Offline Uncorrectable Sector Count"),
        [0xC7] = ("Errores CRC de la interfaz", "UltraDMA CRC Error Count"),
        [0xC8] = ("Tasa de errores de escritura", "Write Error Rate"),
        [0xC9] = ("Errores incorregibles de lectura", "Soft Read Error Rate"),
        [0xCA] = ("Vida restante / errores de marca", "Percent Lifetime Remaining / Data Address Mark Errors"),
        [0xE1] = ("Escrituras del host", "Host Writes"),
        [0xE8] = ("Reserva disponible", "Available Reserved Space"),
        [0xE9] = ("Desgaste del medio", "Media Wearout Indicator"),
        [0xF0] = ("Tiempo de vuelo de cabezas", "Head Flying Hours"),
        [0xF1] = ("Total de LBA escritas", "Total LBAs Written"),
        [0xF2] = ("Total de LBA leídas", "Total LBAs Read"),
        [0xF9] = ("Escrituras NAND", "NAND Writes"),
        [0xFA] = ("Lecturas NAND con error", "Read Error Retry Rate"),
    };

    public static string Get(int id, bool english)
    {
        if (Table.TryGetValue(id, out var n)) return english ? n.En : n.Es;
        return (english ? "Unknown attribute " : "Atributo desconocido ") + $"0x{id:X2}";
    }
}
