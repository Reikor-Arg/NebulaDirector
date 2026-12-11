using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TrueCopyClone.App.Consola;

/// <summary>Un exe WinExe no tiene consola: se engancha a la del proceso padre o, si no hay, crea una.</summary>
internal static class ConsolaNativa
{
    private const int AttachParentProcess = -1;
    private const int StdInput = -10, StdOutput = -11, StdError = -12;

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AttachConsole(int processId);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AllocConsole();
    [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int which);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetStdHandle(int which, IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    private static bool Valido(IntPtr h) => h != IntPtr.Zero && h != new IntPtr(-1);

    /// <summary>True si abrió una consola nueva (AllocConsole): conviene esperar una tecla antes de cerrarla.</summary>
    public static bool Preparar()
    {
        var creada = false;
        var salidaRedirigida = Valido(GetStdHandle(StdOutput));
        if (!salidaRedirigida || !Valido(GetStdHandle(StdInput)))
        {
            if (!AttachConsole(AttachParentProcess))
            {
                AllocConsole();
                creada = true;
            }
        }

        // Lo que ya viene redirigido (pipe, archivo) se respeta; el resto se apunta a la consola.
        Reenganchar(StdOutput, "CONOUT$", salidaRedirigida, esEntrada: false);
        Reenganchar(StdError, "CONOUT$", Valido(GetStdHandle(StdError)), esEntrada: false);
        Reenganchar(StdInput, "CONIN$", Valido(GetStdHandle(StdInput)), esEntrada: true);

        try
        {
            if (!Console.IsOutputRedirected) Console.OutputEncoding = System.Text.Encoding.UTF8;
        }
        catch { /* sin consola real */ }
        var salida = new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)) { AutoFlush = true };
        var error = new StreamWriter(Console.OpenStandardError(), new System.Text.UTF8Encoding(false)) { AutoFlush = true };
        Console.SetOut(salida);
        Console.SetError(error);
        return creada;
    }

    private static void Reenganchar(int cual, string dispositivo, bool yaValido, bool esEntrada)
    {
        if (yaValido) return;
        const uint genericRead = 0x80000000, genericWrite = 0x40000000, shareRW = 3, openExisting = 3;
        var h = CreateFileW(dispositivo, esEntrada ? genericRead : genericRead | genericWrite, shareRW, IntPtr.Zero, openExisting, 0, IntPtr.Zero);
        if (Valido(h)) SetStdHandle(cual, h);
    }
}
