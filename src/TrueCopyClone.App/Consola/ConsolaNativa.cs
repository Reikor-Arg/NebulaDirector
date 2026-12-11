using System.Runtime.InteropServices;

namespace TrueCopyClone.App.Consola;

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

    public static void PrepararSalida()
    {
        try
        {
            if (!Console.IsOutputRedirected) Console.OutputEncoding = System.Text.Encoding.UTF8;
        }
        catch { /* sin consola real */ }
    }
}
