using System.Collections.Generic;
using System.Linq;

namespace TaskBotBI
{
    internal sealed class ServiceClient
    {
        private readonly string sid;
        public List<ScheduledTask> Tasks { get; private set; }
        public string EngineError { get; private set; }
        public bool Online { get; private set; }

        public ServiceClient(string sid) { this.sid = sid; Tasks = new List<ScheduledTask>(); }
        private void Send(ServiceRequest request)
        {
            try
            {
                var response = ServiceChannel.Call(sid, request);
                Tasks = response.Tasks; EngineError = response.EngineError; Online = true;
            }
            catch { Online = false; throw; }
        }
        public void Refresh() { Send(new ServiceRequest { Operation = "list" }); }
        public void SaveTask(ScheduledTask task) { Send(new ServiceRequest { Operation = "save", Task = task }); }
        public void Delete(string id) { Send(new ServiceRequest { Operation = "delete", Id = id }); }
        public void RunNow(string id) { Send(new ServiceRequest { Operation = "run", Id = id }); }
        public void Toggle(string id) { Send(new ServiceRequest { Operation = "toggle", Id = id }); }
        public bool IsRunning(string id) { return Tasks.Any(t => t.Id == id && t.Status == "En ejecución"); }
    }
}
