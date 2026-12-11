using System.Runtime.InteropServices;
using TrueCopyClone.Core.Native;

namespace TrueCopyClone.App;

internal static class Program
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int processId);

    [STAThread]
    private static int Main(string[] args)
    {
        Privileges.EnableAll();

        if (args.Length > 0)
        {
            AttachConsole(-1);
            Console.WriteLine("pendiente");
            return 0;
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new Form { Text = "TrueCopyClone" });
        return 0;
    }
}
