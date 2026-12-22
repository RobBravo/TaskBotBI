using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class Installer
{
    private static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TaskBotBI");
    private static readonly string AppDir = Path.Combine(Root, "App");
    private static readonly string App = Path.Combine(AppDir, "TaskBotBI.exe");
    private static readonly string Setup = Path.Combine(AppDir, "TaskBotBI.Setup.exe");
    private static readonly string StartMenu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "TaskBotBI.lnk");
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\TaskBotBI";

    [STAThread]
    private static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        try
        {
            if (args.Length == 3 && args[0] == "--service-install") { ServiceRegistration.Install(args[1], args[2]); return 0; }
            if (args.Length == 2 && args[0] == "--service-remove") { ServiceRegistration.Remove(args[1]); return 0; }
            if (args.Length == 2 && args[0] == "--remove-worker") { WaitForParent(Int32.Parse(args[1])); Remove(); return 0; }
            if (args.Length == 1 && args[0] == "--uninstall")
            {
                if (MessageBox.Show("¿Desinstalar TaskBotBI y detener su servicio? Se conservarán sus tareas y registros.", "TaskBotBI", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 0;
                string worker = Path.Combine(Path.GetTempPath(), "TaskBotBI-Uninstall-" + Guid.NewGuid().ToString("N") + ".exe");
                File.Copy(Assembly.GetExecutingAssembly().Location, worker);
                Process.Start(new ProcessStartInfo(worker, "--remove-worker " + Process.GetCurrentProcess().Id) { UseShellExecute = false });
                return 0;
            }
            if (MessageBox.Show("Instalar TaskBotBI para " + WindowsIdentity.GetCurrent().Name + ". El servicio se iniciará con Windows incluso al cerrar sesión. Se requieren permisos de administrador y su contraseña de Windows.", "Instalador de TaskBotBI", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return 0;
            using (AcquireInstallLock())
            {
                string dataPath = Path.Combine(Root, "Data"); Directory.CreateDirectory(dataPath);
                RunElevated("--service-install " + WindowsIdentity.GetCurrent().User.Value + " \"" + dataPath + "\"");
                WaitForService(WindowsIdentity.GetCurrent().User.Value);
                Install();
            }
            if (MessageBox.Show("TaskBotBI se instaló correctamente. ¿Abrir ahora?", "TaskBotBI", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes) Process.Start(App);
            return 0;
        }
        catch (Exception error) { MessageBox.Show(error.Message, "Error de instalación", MessageBoxButtons.OK, MessageBoxIcon.Error); return 1; }
    }

    private static void RunElevated(string arguments)
    {
        RunElevated(Assembly.GetExecutingAssembly().Location, arguments);
    }

    private static void RunElevated(string executable, string arguments)
    {
        using (var process = Process.Start(new ProcessStartInfo(executable, arguments) { UseShellExecute = true, Verb = "runas" }))
        {
            if (process == null) throw new InvalidOperationException("No se pudo iniciar el asistente de servicio.");
            process.WaitForExit();
            if (process.ExitCode != 0) throw new InvalidOperationException("No se completó la operación del servicio.");
        }
    }

    private static void WaitForService(string sid)
    {
        Exception last = null;
        for (int attempt = 0; attempt < 12; attempt++)
        {
            try { TaskBotBI.ServiceChannel.Call(sid, new TaskBotBI.ServiceRequest { Operation = "list" }); return; }
            catch (Exception error) { last = error; Thread.Sleep(400); }
        }
        throw new InvalidOperationException("El servicio quedó registrado, pero no respondió. Revise Servicios de Windows y vuelva a ejecutar el instalador para reparar la configuración. " + last.Message);
    }

    private static Mutex AcquireInstallLock()
    {
        bool created;
        var mutex = new Mutex(true, @"Global\TaskBotBI-" + WindowsIdentity.GetCurrent().User.Value, out created);
        if (!created)
        {
            mutex.Dispose(); throw new InvalidOperationException("Cierre TaskBotBI desde su icono de notificación antes de continuar.");
        }
        return mutex;
    }

    private static void Install()
    {
        Directory.CreateDirectory(AppDir);
        using (var source = Assembly.GetExecutingAssembly().GetManifestResourceStream("TaskBotBI.Payload"))
        {
            if (source == null) throw new InvalidDataException("El instalador no contiene la aplicación.");
            using (var target = File.Create(App + ".new")) source.CopyTo(target);
        }
        if (File.Exists(App)) File.Replace(App + ".new", App, null); else File.Move(App + ".new", App);
        string current = Assembly.GetExecutingAssembly().Location;
        if (!String.Equals(current, Setup, StringComparison.OrdinalIgnoreCase)) File.Copy(current, Setup, true);
        using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            key.SetValue("DisplayName", "TaskBotBI"); key.SetValue("DisplayVersion", "2.0.0"); key.SetValue("Publisher", "TaskBotBI");
            key.SetValue("InstallLocation", AppDir); key.SetValue("DisplayIcon", App); key.SetValue("UninstallString", "\"" + Setup + "\" --uninstall");
            key.SetValue("NoModify", 1); key.SetValue("NoRepair", 1);
        }
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic shortcut = shell.CreateShortcut(StartMenu); shortcut.TargetPath = App; shortcut.WorkingDirectory = AppDir; shortcut.Description = "TaskBotBI - Tareas programadas"; shortcut.Save();
        using (var key = Registry.CurrentUser.CreateSubKey(RunKey)) key.SetValue("TaskBotBI", "\"" + App + "\" --tray");
    }

    private static void WaitForParent(int pid)
    {
        try { using (var parent = Process.GetProcessById(pid)) if (!parent.WaitForExit(10000)) throw new InvalidOperationException("No se pudo cerrar el desinstalador anterior."); }
        catch (ArgumentException) { }
    }

    private static void Remove()
    {
        using (AcquireInstallLock())
        {
            string sid = WindowsIdentity.GetCurrent().User.Value;
            string helper = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "TaskBotBI", sid, "TaskBotBI.Admin.exe");
            if (!File.Exists(helper)) throw new FileNotFoundException("No se encontró el asistente administrativo protegido. Repare la instalación primero.");
            RunElevated(helper, "--service-remove " + sid);
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey, true)) if (key != null) key.DeleteValue("TaskBotBI", false);
            File.Delete(StartMenu); File.Delete(App); File.Delete(Setup);
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
            if (Directory.Exists(AppDir) && Directory.GetFileSystemEntries(AppDir).Length == 0) Directory.Delete(AppDir);
        }
        MessageBox.Show("TaskBotBI se desinstaló. Las tareas y registros permanecen en " + Path.Combine(Root, "Data"), "TaskBotBI");
    }
}
