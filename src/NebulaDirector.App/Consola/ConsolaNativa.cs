// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;

namespace NebulaDirector.App.Consola;

/// <summary>El exe es de consola: desde cmd espera y devuelve el código. Con doble clic se oculta la consola.</summary>
internal static class ConsolaNativa
{
    private const int SwHide = 0;

    [DllImport("kernel32.dll")] private static extern uint GetConsoleProcessList(uint[] processList, uint count);
    [DllImport("kernel32.dll")] private static extern IntPtr GetConsoleWindow();
    [DllImport("kernel32.dll")] private static extern bool FreeConsole();
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);

    /// <summary>Si este proceso es el único de su consola (doble clic), la oculta y la libera.</summary>
    public static void OcultarSiDobleClic()
    {
        var lista = new uint[2];
        if (GetConsoleProcessList(lista, (uint)lista.Length) != 1) return;
        var ventana = GetConsoleWindow();
        if (ventana != IntPtr.Zero) ShowWindow(ventana, SwHide);
        FreeConsole();
    }

    /// <summary>
    /// Salida en UTF-8 (sin BOM) siempre. En una consola real se fija la página de códigos; con la salida redirigida
    /// (tubería o archivo) Windows usaría la página OEM y "°C" saldría "øC", así que se reemplazan los escritores estándar.
    /// </summary>
    public static void PrepararSalida()
    {
        var utf8 = new System.Text.UTF8Encoding(false);
        try
        {
            if (!Console.IsOutputRedirected || !Console.IsErrorRedirected) Console.OutputEncoding = utf8;
        }
        catch (IOException) { /* sin consola real */ }
        if (Console.IsOutputRedirected)
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true });
        if (Console.IsErrorRedirected)
            Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true });
    }
}
