using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class AdminProgram
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length != 2 || args[0] != "--service-remove") throw new ArgumentException("Operación de servicio inválida.");
            ServiceRegistration.Remove(args[1]);
            string path = Assembly.GetExecutingAssembly().Location;
            string retired = Path.Combine(Path.GetDirectoryName(path), "TaskBotBI.Admin-" + Guid.NewGuid().ToString("N") + ".obsolete.exe");
            if (MoveFileEx(path, retired, 0)) MoveFileEx(retired, null, 4);
            return 0;
        }
        catch (Exception error) { MessageBox.Show(error.Message, "TaskBotBI", MessageBoxButtons.OK, MessageBoxIcon.Error); return 1; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string existing, string replacement, int flags);
}
