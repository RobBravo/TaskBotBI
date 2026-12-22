using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;

namespace TaskBotBI
{
    internal sealed class TaskBotService : ServiceBase
    {
        private readonly string sid;
        private readonly string data;
        private RestrictedWorker worker;
        private Thread monitor;
        private readonly ManualResetEvent stopping = new ManualResetEvent(false);

        public TaskBotService(string sid, string data)
        {
            this.sid = sid; this.data = data;
            ServiceName = ServiceChannel.Name(sid); CanStop = true; CanShutdown = true; AutoLog = false;
        }

        protected override void OnStart(string[] args)
        {
            if (WindowsIdentity.GetCurrent().User.Value != sid) throw new UnauthorizedAccessException("La cuenta del servicio no coincide con su propietario.");
            worker = RestrictedWorker.Start(sid, data);
            if (worker.Wait(1000)) { worker.Dispose(); throw new InvalidOperationException("El proceso de tareas terminó durante el inicio."); }
            monitor = new Thread(MonitorWorker) { IsBackground = true };
            monitor.Start();
        }

        private void MonitorWorker()
        {
            while (!stopping.WaitOne(1000))
            {
                if (worker.Wait(0))
                {
                    ExitCode = 1;
                    Stop();
                    return;
                }
            }
        }

        protected override void OnStop() { StopWorker(); }
        protected override void OnShutdown() { StopWorker(); }

        private void StopWorker()
        {
            stopping.Set();
            if (monitor != null && Thread.CurrentThread != monitor) monitor.Join(3000);
            if (worker != null) { worker.Dispose(); worker = null; }
        }

        public static int RunWorker(string sid, string data)
        {
            try { RestrictedWorker.ValidateIdentity(sid); }
            catch { return 1; }
            try
            {
                using (var engine = new ServiceEngine(sid, data))
                {
                    engine.Start();
                    engine.WaitForFailure();
                }
                return 1;
            }
            catch (Exception error)
            {
                try { File.AppendAllText(Path.Combine(data, "service-error.log"), DateTimeOffset.Now + " " + error.Message + Environment.NewLine); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                return 1;
            }
        }
    }

    internal sealed class RestrictedWorker : IDisposable
    {
        private IntPtr process;
        private IntPtr job;
        private static readonly string[] PrivilegedGroups = { "S-1-5-32-544", "S-1-5-32-547", "S-1-5-32-548", "S-1-5-32-549", "S-1-5-32-550", "S-1-5-32-551", "S-1-5-32-556", "S-1-5-32-578" };

        private RestrictedWorker(IntPtr process, IntPtr job) { this.process = process; this.job = job; }

        public static RestrictedWorker Start(string sid, string data)
        {
            IntPtr source = IntPtr.Zero, token = IntPtr.Zero, job = IntPtr.Zero, groupBuffer = IntPtr.Zero;
            var nativeSids = new IntPtr[0];
            PROCESS_INFORMATION process = new PROCESS_INFORMATION();
            try
            {
                Check(OpenProcessToken(GetCurrentProcess(), 0x000F01FF, out source), "Abrir token del servicio");
                string[] groupsToDisable = GroupsToDisable(source);
                nativeSids = new IntPtr[groupsToDisable.Length];
                bool alreadySafe;
                using (var identity = WindowsIdentity.GetCurrent()) alreadySafe = IsSafe(identity, source);
                if (!alreadySafe)
                {
                    int size = Marshal.SizeOf(typeof(SID_AND_ATTRIBUTES));
                    if (groupsToDisable.Length > 0) groupBuffer = Marshal.AllocHGlobal(size * groupsToDisable.Length);
                    for (int i = 0; i < groupsToDisable.Length; i++)
                    {
                        nativeSids[i] = AllocateSid(groupsToDisable[i]);
                        Marshal.StructureToPtr(new SID_AND_ATTRIBUTES { Sid = nativeSids[i] }, IntPtr.Add(groupBuffer, i * size), false);
                    }
                    Check(CreateRestrictedToken(source, 1, (uint)groupsToDisable.Length, groupBuffer, 0, IntPtr.Zero, 0, IntPtr.Zero, out token), "Crear token restringido");
                    if (ReadIntegrity(token) > 8192) SetMediumIntegrity(token);
                    int uiAccess, returned;
                    Check(GetTokenInformationValue(token, 26, out uiAccess, sizeof(int), out returned), "Consultar acceso de interfaz");
                    if (uiAccess != 0) { int zero = 0; Check(SetTokenInformationValue(token, 26, ref zero, sizeof(int)), "Desactivar acceso de interfaz"); }
                    using (var filtered = new WindowsIdentity(token))
                        if (!IsSafe(filtered, token)) throw new UnauthorizedAccessException("No se obtuvo un token sin privilegios administrativos.");
                    ProtectHost(source);
                }

                string executable = Process.GetCurrentProcess().MainModule.FileName;
                string command = "\"" + executable + "\" --worker " + sid + " \"" + data + "\"";
                var startup = new STARTUPINFO { cb = Marshal.SizeOf(typeof(STARTUPINFO)) };
                // The worker starts suspended so no child can escape before the job owns it.
                const uint flags = 0x08000004;
                bool created = alreadySafe
                    ? CreateProcess(executable, new StringBuilder(command), IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero, Path.GetDirectoryName(executable), ref startup, out process)
                    : CreateProcessAsUser(token, executable, new StringBuilder(command), IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero, Path.GetDirectoryName(executable), ref startup, out process);
                if (!alreadySafe && !created && Marshal.GetLastWin32Error() == 1314)
                    created = CreateProcessWithToken(token, 0, executable, new StringBuilder(command), flags, IntPtr.Zero, Path.GetDirectoryName(executable), ref startup, out process);
                Check(created, "Iniciar proceso restringido");
                job = CreateJobObject(IntPtr.Zero, null);
                Check(job != IntPtr.Zero, "Crear grupo de procesos");
                var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION(); limits.BasicLimitInformation.LimitFlags = 0x2000;
                Check(SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION))), "Configurar grupo de procesos");
                Check(AssignProcessToJobObject(job, process.hProcess), "Asignar proceso de tareas");
                Check(ResumeThread(process.hThread) != UInt32.MaxValue, "Reanudar proceso de tareas");
                var result = new RestrictedWorker(process.hProcess, job); process.hProcess = IntPtr.Zero; job = IntPtr.Zero;
                return result;
            }
            finally
            {
                if (process.hProcess != IntPtr.Zero) { TerminateProcess(process.hProcess, 1); CloseHandle(process.hProcess); }
                if (process.hThread != IntPtr.Zero) CloseHandle(process.hThread);
                if (job != IntPtr.Zero) CloseHandle(job);
                if (source != IntPtr.Zero) CloseHandle(source);
                if (token != IntPtr.Zero) CloseHandle(token);
                if (groupBuffer != IntPtr.Zero) Marshal.FreeHGlobal(groupBuffer);
                foreach (IntPtr pointer in nativeSids) if (pointer != IntPtr.Zero) Marshal.FreeHGlobal(pointer);
            }
        }

        private static IntPtr AllocateSid(string value)
        {
            var sid = new SecurityIdentifier(value); var bytes = new byte[sid.BinaryLength]; sid.GetBinaryForm(bytes, 0);
            IntPtr address = Marshal.AllocHGlobal(bytes.Length); Marshal.Copy(bytes, 0, address, bytes.Length); return address;
        }

        private static void SetMediumIntegrity(IntPtr token)
        {
            IntPtr sid = AllocateSid("S-1-16-8192");
            try
            {
                var label = new SID_AND_ATTRIBUTES { Sid = sid, Attributes = 0x20 };
                Check(SetTokenInformation(token, 25, ref label, Marshal.SizeOf(typeof(SID_AND_ATTRIBUTES)) + new SecurityIdentifier("S-1-16-8192").BinaryLength), "Reducir nivel de integridad");
            }
            finally { Marshal.FreeHGlobal(sid); }
        }

        private static int ReadIntegrity(IntPtr token)
        {
            int length;
            GetTokenInformation(token, 25, IntPtr.Zero, 0, out length);
            IntPtr buffer = Marshal.AllocHGlobal(length);
            try
            {
                Check(GetTokenInformation(token, 25, buffer, length, out length), "Consultar nivel de integridad");
                var label = (SID_AND_ATTRIBUTES)Marshal.PtrToStructure(buffer, typeof(SID_AND_ATTRIBUTES));
                string value = new SecurityIdentifier(label.Sid).Value;
                return Int32.Parse(value.Substring(value.LastIndexOf('-') + 1));
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        public static void ValidateIdentity(string sid)
        {
            using (var identity = WindowsIdentity.GetCurrent())
            {
                if (identity.User.Value != sid) throw new UnauthorizedAccessException("Identidad de ejecución incorrecta.");
                if (!IsSafe(identity, identity.Token)) throw new UnauthorizedAccessException("El proceso de tareas conserva privilegios elevados.");
            }
        }

        private static bool IsSafe(WindowsIdentity identity, IntPtr token)
        {
            if (GroupsToDisable(token).Length > 0) return false;
            if (ReadIntegrity(token) > 8192) return false;
            int uiAccess, returned;
            Check(GetTokenInformationValue(token, 26, out uiAccess, sizeof(int), out returned), "Consultar acceso de interfaz");
            if (uiAccess != 0) return false;
            int length;
            GetTokenInformation(token, 3, IntPtr.Zero, 0, out length);
            IntPtr buffer = Marshal.AllocHGlobal(length);
            try
            {
                Check(GetTokenInformation(token, 3, buffer, length, out length), "Consultar privilegios del token");
                LUID allowed;
                Check(LookupPrivilegeValue(null, "SeChangeNotifyPrivilege", out allowed), "Consultar privilegio de recorrido");
                int count = Marshal.ReadInt32(buffer);
                int size = Marshal.SizeOf(typeof(LUID_AND_ATTRIBUTES));
                for (int i = 0; i < count; i++)
                {
                    var privilege = (LUID_AND_ATTRIBUTES)Marshal.PtrToStructure(IntPtr.Add(buffer, sizeof(int) + i * size), typeof(LUID_AND_ATTRIBUTES));
                    if (privilege.Luid.LowPart != allowed.LowPart || privilege.Luid.HighPart != allowed.HighPart) return false;
                }
                return true;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        private static string[] GroupsToDisable(IntPtr token)
        {
            int length;
            GetTokenInformation(token, 2, IntPtr.Zero, 0, out length);
            IntPtr buffer = Marshal.AllocHGlobal(length);
            try
            {
                Check(GetTokenInformation(token, 2, buffer, length, out length), "Consultar grupos del token");
                int count = Marshal.ReadInt32(buffer), size = Marshal.SizeOf(typeof(SID_AND_ATTRIBUTES));
                var groups = new System.Collections.Generic.List<string>();
                for (int i = 0; i < count; i++)
                {
                    var group = (SID_AND_ATTRIBUTES)Marshal.PtrToStructure(IntPtr.Add(buffer, IntPtr.Size + i * size), typeof(SID_AND_ATTRIBUTES));
                    string sid = new SecurityIdentifier(group.Sid).Value;
                    if ((group.Attributes & 0x10) == 0 && PrivilegedGroups.Contains(sid)) groups.Add(sid);
                }
                return groups.ToArray();
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        private static void ProtectHost(IntPtr token)
        {
            IntPtr security;
            uint size;
            // Keep the user's unprivileged worker from reopening privileged service handles.
            Check(ConvertStringSecurityDescriptorToSecurityDescriptor("D:P(D;;WDWO;;;OW)(A;;GA;;;SY)(A;;GA;;;BA)", 1, out security, out size), "Crear seguridad del servicio");
            try
            {
                Check(SetKernelObjectSecurity(GetCurrentProcess(), 4, security), "Proteger proceso del servicio");
                Check(SetKernelObjectSecurity(token, 4, security), "Proteger token del servicio");
            }
            finally { LocalFree(security); }
        }

        public bool Wait(int milliseconds) { return WaitForSingleObject(process, (uint)milliseconds) == 0; }
        public void Dispose()
        {
            if (job != IntPtr.Zero) { CloseHandle(job); job = IntPtr.Zero; }
            if (process != IntPtr.Zero) { WaitForSingleObject(process, 4000); CloseHandle(process); process = IntPtr.Zero; }
        }

        private static void Check(bool result, string action) { if (!result) throw new Win32Exception(Marshal.GetLastWin32Error(), action + ": " + new Win32Exception(Marshal.GetLastWin32Error()).Message); }

        [StructLayout(LayoutKind.Sequential)] private struct SID_AND_ATTRIBUTES { public IntPtr Sid; public uint Attributes; }
        [StructLayout(LayoutKind.Sequential)] private struct LUID { public uint LowPart; public int HighPart; }
        [StructLayout(LayoutKind.Sequential)] private struct LUID_AND_ATTRIBUTES { public LUID Luid; public uint Attributes; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct STARTUPINFO
        {
            public int cb; public string lpReserved, lpDesktop, lpTitle; public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags; public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }
        [StructLayout(LayoutKind.Sequential)] private struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public uint dwProcessId, dwThreadId; }
        [StructLayout(LayoutKind.Sequential)] private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit; public uint LimitFlags; public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize; public uint ActiveProcessLimit; public UIntPtr Affinity; public uint PriorityClass, SchedulingClass;
        }
        [StructLayout(LayoutKind.Sequential)] private struct IO_COUNTERS { public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount; }
        [StructLayout(LayoutKind.Sequential)] private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION { public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation; public IO_COUNTERS IoInfo; public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed; }

        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool CreateRestrictedToken(IntPtr existing, uint flags, uint count, IntPtr sids, uint deleteCount, IntPtr privileges, uint restrictCount, IntPtr restricted, out IntPtr token);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool LookupPrivilegeValue(string system, string name, out LUID luid);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string descriptor, uint revision, out IntPtr result, out uint size);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool SetKernelObjectSecurity(IntPtr handle, uint info, IntPtr security);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr pointer);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(IntPtr token, int type, IntPtr value, int length, out int returned);
        [DllImport("advapi32.dll", EntryPoint = "GetTokenInformation", SetLastError = true)] private static extern bool GetTokenInformationValue(IntPtr token, int type, out int value, int length, out int returned);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool SetTokenInformation(IntPtr token, int type, ref SID_AND_ATTRIBUTES value, int length);
        [DllImport("advapi32.dll", EntryPoint = "SetTokenInformation", SetLastError = true)] private static extern bool SetTokenInformationValue(IntPtr token, int type, ref int value, int length);
        [DllImport("advapi32.dll", EntryPoint = "CreateProcessAsUserW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CreateProcessAsUser(IntPtr token, string application, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string directory, ref STARTUPINFO startup, out PROCESS_INFORMATION process);
        [DllImport("advapi32.dll", EntryPoint = "CreateProcessWithTokenW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CreateProcessWithToken(IntPtr token, uint logonFlags, string application, StringBuilder commandLine, uint flags, IntPtr environment, string directory, ref STARTUPINFO startup, out PROCESS_INFORMATION process);
        [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CreateProcess(string application, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string directory, ref STARTUPINFO startup, out PROCESS_INFORMATION process);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int type, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, uint length);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern uint ResumeThread(IntPtr thread);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateProcess(IntPtr process, uint exitCode);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    }
}
