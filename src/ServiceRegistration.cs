using System;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class ServiceRegistration
{
    private const uint ScManagerConnect = 1, ScManagerCreateService = 2;
    private const uint ServiceAllAccess = 0xF01FF, ServiceWin32OwnProcess = 0x10, Automatic = 2, ErrorNormal = 1;

    public static void Install(string sidText, string dataPath)
    {
        EnsureAdministrator();
        var sid = ValidateSid(sidText);
        string validatedDataPath = ValidateDataPath(sid, dataPath);
        string account = ((NTAccount)sid.Translate(typeof(NTAccount))).Value;
        using (var password = PromptPassword(account))
        {
            if (password == null) throw new OperationCanceledException("Instalación cancelada.");
            IntPtr secret = Marshal.SecureStringToGlobalAllocUnicode(password);
            try { InstallCore(sid, validatedDataPath, account, secret); }
            finally { Marshal.ZeroFreeGlobalAllocUnicode(secret); }
        }
    }

    private static void InstallCore(SecurityIdentifier sid, string validatedDataPath, string account, IntPtr password)
    {
        string service = Name(sid);
        VerifyCredentials(sid, account, password, 2);
        GrantServiceLogon(sid);
        VerifyCredentials(sid, account, password, 5);
        string directory = ProtectedDirectory(sid, true);
        string executable = Path.Combine(directory, "TaskBotBI.exe");
        string command = Quote(executable) + " --service " + sid.Value + " " + Quote(validatedDataPath);
        IntPtr manager = OpenSCManager(null, null, ScManagerConnect | ScManagerCreateService);
        if (manager == IntPtr.Zero) ThrowLastError();
        IntPtr handle = IntPtr.Zero;
        bool created = false;
        bool existing = false;
        string temporary = executable + ".new";
        string backup = executable + ".bak";
        bool updatedBinary = false;
        try
        {
            handle = OpenService(manager, service, ServiceAllAccess);
            if (handle == IntPtr.Zero && Marshal.GetLastWin32Error() != 1060) ThrowLastError();
            if (handle != IntPtr.Zero) { existing = true; Stop(service); }
            RejectReparse(executable); RejectReparse(temporary); RejectReparse(backup);
            using (var source = Assembly.GetExecutingAssembly().GetManifestResourceStream("TaskBotBI.Payload"))
            using (var target = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (source == null) throw new InvalidDataException("El instalador no contiene la aplicación.");
                source.CopyTo(target);
            }
            if (File.Exists(executable)) File.Replace(temporary, executable, backup); else File.Move(temporary, executable);
            updatedBinary = true;
            ProtectFile(executable, sid);
            InstallAdminHelper(directory, sid);
            if (handle == IntPtr.Zero)
            {
                handle = CreateService(manager, service, "TaskBotBI - " + account, ServiceAllAccess, ServiceWin32OwnProcess, Automatic, ErrorNormal, command, null, IntPtr.Zero, null, account, password);
                if (handle == IntPtr.Zero) ThrowLastError();
                created = true;
            }
            else if (!ChangeServiceConfig(handle, ServiceWin32OwnProcess, Automatic, ErrorNormal, command, null, IntPtr.Zero, null, account, password, "TaskBotBI - " + account)) ThrowLastError();
            ConfigureRecovery(handle);
            using (var controller = new ServiceController(service))
            {
                controller.Start();
                controller.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
            }
            if (File.Exists(backup)) File.Delete(backup);
        }
        catch (Exception error)
        {
            try
            {
                if (created) { Stop(service); if (!DeleteService(handle)) ThrowLastError(); }
                if (updatedBinary && File.Exists(backup)) File.Replace(backup, executable, null);
                else if (updatedBinary && !existing) File.Delete(executable);
                if (File.Exists(temporary)) File.Delete(temporary);
                if (existing)
                {
                    using (var controller = new ServiceController(service))
                    {
                        if (controller.Status == ServiceControllerStatus.Stopped) controller.Start();
                        controller.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
                    }
                }
            }
            catch (Exception rollback) { throw new InvalidOperationException(error.Message + " No se pudo restaurar por completo el estado previo del servicio: " + rollback.Message, error); }
            throw;
        }
        finally { if (handle != IntPtr.Zero) CloseServiceHandle(handle); CloseServiceHandle(manager); }
    }

    public static void Remove(string sidText)
    {
        EnsureAdministrator();
        var sid = ValidateSid(sidText);
        string service = Name(sid);
        IntPtr manager = OpenSCManager(null, null, ScManagerConnect);
        if (manager == IntPtr.Zero) ThrowLastError();
        IntPtr handle = IntPtr.Zero;
        try
        {
            handle = OpenService(manager, service, ServiceAllAccess);
            if (handle == IntPtr.Zero)
            {
                if (Marshal.GetLastWin32Error() != 1060) ThrowLastError();
            }
            else { Stop(service); if (!DeleteService(handle)) ThrowLastError(); }
        }
        finally { if (handle != IntPtr.Zero) CloseServiceHandle(handle); CloseServiceHandle(manager); }
        string directory = ProtectedDirectory(sid, false);
        if (Directory.Exists(directory))
        {
            foreach (string name in new[] { "TaskBotBI.exe", "TaskBotBI.exe.new", "TaskBotBI.exe.bak" })
            { string file = Path.Combine(directory, name); RejectReparse(file); File.Delete(file); }
            if (Directory.GetFileSystemEntries(directory).Length == 0) Directory.Delete(directory);
        }
    }

    private static string Name(SecurityIdentifier sid) { return "TaskBotBI-" + sid.Value; }
    private static void EnsureAdministrator()
    {
        if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) throw new UnauthorizedAccessException("La administración del servicio requiere privilegios de administrador.");
    }
    private static SecurityIdentifier ValidateSid(string text)
    {
        var sid = new SecurityIdentifier(text);
        if (!sid.IsAccountSid()) throw new ArgumentException("Se requiere una cuenta de usuario Windows.");
        sid.Translate(typeof(NTAccount));
        return sid;
    }
    private static string ValidateDataPath(SecurityIdentifier sid, string dataPath)
    {
        string full = Path.GetFullPath(dataPath);
        string profile;
        using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\" + sid.Value))
            profile = key == null ? null : key.GetValue("ProfileImagePath") as string;
        if (String.IsNullOrEmpty(profile)) throw new ArgumentException("No se encontró el perfil de Windows de la cuenta.");
        string profilePrefix = Path.GetFullPath(profile).TrimEnd('\\') + "\\";
        if (!Path.IsPathRooted(dataPath) || !full.StartsWith(profilePrefix, StringComparison.OrdinalIgnoreCase) || !full.EndsWith(@"\TaskBotBI\Data", StringComparison.OrdinalIgnoreCase) || full.IndexOf('"') >= 0) throw new ArgumentException("La ruta de datos debe estar en el perfil de Windows de la cuenta.");
        return full;
    }
    private static string Quote(string text) { if (text.IndexOf('"') >= 0) throw new ArgumentException("Ruta inválida."); return "\"" + text + "\""; }
    private static void Stop(string service)
    {
        using (var controller = new ServiceController(service))
        {
            if (controller.Status == ServiceControllerStatus.Stopped) return;
            if (controller.Status != ServiceControllerStatus.StopPending) controller.Stop();
            controller.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
        }
    }
    private static string ProtectedDirectory(SecurityIdentifier sid, bool create)
    {
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string root = Path.Combine(programFiles, "TaskBotBI");
        string directory = Path.Combine(root, sid.Value);
        RejectReparse(programFiles); RejectReparse(root); RejectReparse(directory);
        if (create) { CreateProtected(root); CreateProtected(directory); }
        return directory;
    }
    private static void CreateProtected(string directory)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        foreach (WellKnownSidType type in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(type, null), FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        if (!Directory.Exists(directory)) Directory.CreateDirectory(directory, security);
        else { RejectReparse(directory); Directory.SetAccessControl(directory, security); }
    }
    private static void ProtectFile(string path, SecurityIdentifier sid)
    {
        var security = new FileSecurity();
        security.SetAccessRuleProtection(true, false);
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        foreach (WellKnownSidType type in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(type, null), FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        File.SetAccessControl(path, security);
    }

    private static void InstallAdminHelper(string directory, SecurityIdentifier sid)
    {
        string helper = Path.Combine(directory, "TaskBotBI.Admin.exe");
        string temporary = helper + ".new";
        RejectReparse(helper); RejectReparse(temporary);
        using (var source = Assembly.GetExecutingAssembly().GetManifestResourceStream("TaskBotBI.AdminPayload"))
        {
            if (source == null) throw new InvalidDataException("Falta el asistente administrativo.");
            using (var target = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None)) source.CopyTo(target);
        }
        if (File.Exists(helper)) File.Replace(temporary, helper, null); else File.Move(temporary, helper);
        ProtectFile(helper, sid);
    }
    private static void RejectReparse(string path)
    {
        if ((Directory.Exists(path) || File.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("No se permiten puntos de reanálisis en la ruta protegida del servicio.");
    }
    private static SecureString PromptPassword(string account)
    {
        using (var form = new Form { Text = "Credenciales del servicio", Width = 460, Height = 200, StartPosition = FormStartPosition.CenterScreen, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false })
        using (var label = new Label { Text = "Contraseña de Windows de " + account + " (no el PIN). Windows la conservará para iniciar el servicio.", Left = 16, Top = 16, Width = 414, Height = 48 })
        using (var field = new TextBox { UseSystemPasswordChar = true, Left = 16, Top = 65, Width = 414 })
        using (var accept = new Button { Text = "Aceptar", DialogResult = DialogResult.OK, Left = 250, Top = 105, Width = 85 })
        using (var cancel = new Button { Text = "Cancelar", DialogResult = DialogResult.Cancel, Left = 345, Top = 105, Width = 85 })
        {
            form.Controls.AddRange(new Control[] { label, field, accept, cancel }); form.AcceptButton = accept; form.CancelButton = cancel;
            if (form.ShowDialog() != DialogResult.OK) return null;
            var password = new SecureString();
            foreach (char character in field.Text) password.AppendChar(character);
            field.Clear(); password.MakeReadOnly(); return password;
        }
    }
    private static void VerifyCredentials(SecurityIdentifier sid, string account, IntPtr password, int logonType)
    {
        string[] parts = account.Split(new[] { '\\' }, 2);
        IntPtr token;
        if (!LogonUser(parts.Length == 2 ? parts[1] : account, parts.Length == 2 ? parts[0] : null, password, logonType, 0, out token)) ThrowLastError();
        try { using (var identity = new WindowsIdentity(token)) if (!sid.Equals(identity.User)) throw new UnauthorizedAccessException("Las credenciales no corresponden a la cuenta indicada."); }
        finally { CloseHandle(token); }
    }
    private static void GrantServiceLogon(SecurityIdentifier sid)
    {
        var attributes = new LsaObjectAttributes(); attributes.Length = (uint)Marshal.SizeOf(typeof(LsaObjectAttributes));
        IntPtr policy;
        uint result = LsaOpenPolicy(IntPtr.Zero, ref attributes, 0x810, out policy);
        if (result != 0) throw new Win32Exception((int)LsaNtStatusToWinError(result));
        byte[] bytes = new byte[sid.BinaryLength]; sid.GetBinaryForm(bytes, 0);
        IntPtr ptr = Marshal.StringToHGlobalUni("SeServiceLogonRight");
        try
        {
            int length = "SeServiceLogonRight".Length * sizeof(char);
            var rights = new[] { new LsaUnicodeString { Buffer = ptr, Length = (ushort)length, MaximumLength = (ushort)(length + sizeof(char)) } };
            result = LsaAddAccountRights(policy, bytes, rights, 1);
            if (result != 0) throw new Win32Exception((int)LsaNtStatusToWinError(result));
        }
        finally { Marshal.FreeHGlobal(ptr); LsaClose(policy); }
    }
    private static void ThrowLastError() { throw new Win32Exception(Marshal.GetLastWin32Error()); }
    private static void ConfigureRecovery(IntPtr service)
    {
        var action = new ServiceAction { Type = 1, Delay = 30000 };
        IntPtr pointer = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(ServiceAction)) * 4);
        try
        {
            int size = Marshal.SizeOf(typeof(ServiceAction));
            for (int i = 0; i < 3; i++) Marshal.StructureToPtr(action, IntPtr.Add(pointer, size * i), false);
            Marshal.StructureToPtr(new ServiceAction(), IntPtr.Add(pointer, size * 3), false);
            var actions = new FailureActions { ResetPeriod = 86400, Count = 4, Actions = pointer };
            if (!ChangeServiceConfig2(service, 2, ref actions)) ThrowLastError();
            int enabled = 1;
            if (!ChangeServiceConfig2Flag(service, 3, ref enabled)) ThrowLastError();
            if (!ChangeServiceConfig2Flag(service, 4, ref enabled)) ThrowLastError();
        }
        finally { Marshal.FreeHGlobal(pointer); }
    }
    [StructLayout(LayoutKind.Sequential)] private struct ServiceAction { public int Type; public uint Delay; }
    [StructLayout(LayoutKind.Sequential)] private struct FailureActions { public uint ResetPeriod; public IntPtr RebootMessage, Command; public uint Count; public IntPtr Actions; }
    [StructLayout(LayoutKind.Sequential)] private struct LsaObjectAttributes { public uint Length; public IntPtr RootDirectory, ObjectName; public uint Attributes; public IntPtr SecurityDescriptor, SecurityQualityOfService; }
    [StructLayout(LayoutKind.Sequential)] private struct LsaUnicodeString { public ushort Length, MaximumLength; public IntPtr Buffer; }
    [DllImport("advapi32.dll")] private static extern uint LsaOpenPolicy(IntPtr system, ref LsaObjectAttributes attributes, uint access, out IntPtr policy);
    [DllImport("advapi32.dll")] private static extern uint LsaAddAccountRights(IntPtr policy, byte[] sid, LsaUnicodeString[] rights, uint count);
    [DllImport("advapi32.dll")] private static extern uint LsaClose(IntPtr policy);
    [DllImport("advapi32.dll")] private static extern uint LsaNtStatusToWinError(uint status);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool LogonUser(string username, string domain, IntPtr password, int type, int provider, out IntPtr token);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr OpenSCManager(string machine, string database, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr OpenService(IntPtr manager, string service, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateService(IntPtr manager, string name, string display, uint access, uint type, uint start, uint error, string path, string group, IntPtr tag, string dependencies, string account, IntPtr password);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool ChangeServiceConfig(IntPtr service, uint type, uint start, uint error, string path, string group, IntPtr tag, string dependencies, string account, IntPtr password, string display);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool ChangeServiceConfig2(IntPtr service, uint info, ref FailureActions actions);
    [DllImport("advapi32.dll", EntryPoint = "ChangeServiceConfig2W", SetLastError = true)] private static extern bool ChangeServiceConfig2Flag(IntPtr service, uint info, ref int enabled);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool DeleteService(IntPtr service);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool CloseServiceHandle(IntPtr service);
}
