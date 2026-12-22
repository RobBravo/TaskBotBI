using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Xml;
using System.Xml.Serialization;

namespace TaskBotBI
{
    public sealed class ServiceRequest
    {
        public string Operation { get; set; }
        public string Id { get; set; }
        public ScheduledTask Task { get; set; }
    }

    public sealed class ServiceResponse
    {
        public string Error { get; set; }
        public string EngineError { get; set; }
        public List<ScheduledTask> Tasks { get; set; }
    }

    public static class ServiceChannel
    {
        private const int Limit = 4 * 1024 * 1024;
        private const int Timeout = 5000;
        public static string Name(string sid) { return "TaskBotBI-" + sid; }

        public static void Write<T>(PipeStream stream, T message)
        {
            byte[] body;
            using (var buffer = new MemoryStream())
            {
                new XmlSerializer(typeof(T)).Serialize(buffer, message);
                body = buffer.ToArray();
            }
            if (body.Length > Limit) throw new InvalidDataException("Mensaje demasiado grande.");
            WriteBytes(stream, BitConverter.GetBytes(body.Length));
            WriteBytes(stream, body);
        }

        private static void WriteBytes(PipeStream stream, byte[] data)
        {
            var operation = stream.BeginWrite(data, 0, data.Length, null, null);
            using (var wait = operation.AsyncWaitHandle)
            {
                if (!wait.WaitOne(Timeout)) throw new TimeoutException("El servicio no respondió a tiempo.");
                stream.EndWrite(operation);
            }
        }

        private static byte[] ReadBytes(PipeStream stream, int size)
        {
            var buffer = new byte[size];
            int offset = 0;
            var deadline = DateTime.UtcNow.AddMilliseconds(Timeout);
            while (offset < size)
            {
                int remaining = Math.Max(0, (int)(deadline - DateTime.UtcNow).TotalMilliseconds);
                var operation = stream.BeginRead(buffer, offset, size - offset, null, null);
                int count;
                using (var wait = operation.AsyncWaitHandle)
                {
                    if (!wait.WaitOne(remaining)) throw new TimeoutException("El servicio no respondió a tiempo.");
                    count = stream.EndRead(operation);
                }
                if (count == 0) throw new EndOfStreamException();
                offset += count;
            }
            return buffer;
        }

        public static T Read<T>(PipeStream stream)
        {
            int size = BitConverter.ToInt32(ReadBytes(stream, 4), 0);
            if (size <= 0 || size > Limit) throw new InvalidDataException("Tamaño de mensaje inválido.");
            using (var buffer = new MemoryStream(ReadBytes(stream, size)))
            using (var reader = XmlReader.Create(buffer, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = Limit }))
                return (T)new XmlSerializer(typeof(T)).Deserialize(reader);
        }

        public static NamedPipeServerStream CreateServer(string sid)
        {
            var owner = new SecurityIdentifier(sid);
            var security = new PipeSecurity();
            security.SetAccessRuleProtection(true, false);
            security.SetOwner(owner);
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
            security.AddAccessRule(new PipeAccessRule(owner, PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
            return new NamedPipeServerStream(Name(sid), PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, security);
        }

        public static ServiceResponse Call(string sid, ServiceRequest request)
        {
            using (var pipe = new NamedPipeClientStream(".", Name(sid), PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification))
            {
                pipe.Connect(800);
                var owner = (SecurityIdentifier)pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier));
                if (owner.Value != sid) throw new UnauthorizedAccessException("El canal no pertenece a la cuenta de Windows actual.");
                Write(pipe, request);
                var response = Read<ServiceResponse>(pipe);
                if (!String.IsNullOrEmpty(response.Error)) throw new InvalidOperationException(response.Error);
                return response;
            }
        }
    }

    public sealed class ServiceEngine : IDisposable
    {
        private readonly string sid;
        private readonly Engine engine;
        private readonly object gate = new object();
        private readonly ManualResetEvent stop = new ManualResetEvent(false);
        private readonly ManualResetEvent failure = new ManualResetEvent(false);
        private readonly Thread scheduler;
        private readonly Thread listener;
        private string engineError;

        public ServiceEngine(string sid, string data)
        {
            if (WindowsIdentity.GetCurrent().User.Value != sid) throw new UnauthorizedAccessException("La identidad del servicio no coincide con el propietario.");
            this.sid = sid;
            engine = new Engine(new TaskStore(data));
            scheduler = new Thread(ScheduleLoop) { IsBackground = true, Name = "TaskBotBI Scheduler" };
            listener = new Thread(Listen) { IsBackground = true, Name = "TaskBotBI IPC" };
        }

        public void Start() { scheduler.Start(); listener.Start(); }
        public void WaitForFailure() { failure.WaitOne(); }

        private void ScheduleLoop()
        {
            while (!stop.WaitOne(0))
            {
                lock (gate)
                {
                    try { engine.Tick(DateTime.UtcNow); engineError = null; }
                    catch (Exception error) { engineError = error.Message; }
                }
                stop.WaitOne(1000);
            }
        }

        private void Listen()
        {
            int failures = 0;
            while (!stop.WaitOne(0))
            {
                bool created = false;
                try
                {
                    using (var pipe = ServiceChannel.CreateServer(sid))
                    {
                        created = true; failures = 0;
                        var connection = pipe.BeginWaitForConnection(null, null);
                        using (var ready = connection.AsyncWaitHandle)
                        {
                            if (WaitHandle.WaitAny(new WaitHandle[] { ready, stop }) == 1) return;
                            pipe.EndWaitForConnection(connection);
                        }
                        var request = ServiceChannel.Read<ServiceRequest>(pipe);
                        string caller = null;
                        pipe.RunAsClient(() => { using (var identity = WindowsIdentity.GetCurrent(true)) if (identity != null) caller = identity.User.Value; });
                        if (caller != sid) throw new UnauthorizedAccessException("Cuenta no autorizada.");
                        ServiceResponse response;
                        lock (gate) response = Dispatch(request);
                        ServiceChannel.Write(pipe, response);
                    }
                }
                catch (Exception) { if (!created && ++failures >= 5) { failure.Set(); return; } if (stop.WaitOne(200)) return; }
            }
        }

        private ServiceResponse Dispatch(ServiceRequest request)
        {
            try
            {
                switch (request.Operation)
                {
                    case "list": break;
                    case "save": SaveConfig(request.Task); break;
                    case "delete": engine.Delete(request.Id); break;
                    case "run": engine.RunNow(request.Id); break;
                    case "toggle":
                        var task = engine.Tasks.Single(t => t.Id == request.Id).Copy();
                        task.Enabled = !task.Enabled;
                        engine.SaveTask(task);
                        break;
                    default: throw new InvalidOperationException("Operación inválida.");
                }
                return new ServiceResponse { EngineError = engineError, Tasks = engine.Tasks.Select(t => t.Copy()).ToList() };
            }
            catch (Exception error) { return new ServiceResponse { Error = error.Message }; }
        }

        private void SaveConfig(ScheduledTask input)
        {
            if (input == null) throw new ArgumentException("Faltan los datos de la tarea.");
            var original = engine.Tasks.SingleOrDefault(t => t.Id == input.Id);
            var task = original == null ? new ScheduledTask { Id = input.Id } : original.Copy();
            if (original == null || original.StartLocal != input.StartLocal || original.Frequency != input.Frequency || original.Interval != input.Interval) task.LastScheduledUtc = null;
            task.Name = input.Name; task.Script = input.Script; task.WorkingDirectory = input.WorkingDirectory;
            task.StartLocal = input.StartLocal; task.Frequency = input.Frequency; task.Interval = input.Interval; task.Enabled = input.Enabled;
            engine.SaveTask(task);
        }

        public void Dispose()
        {
            stop.Set();
            listener.Join(6000); scheduler.Join(6000);
        }
    }
}
