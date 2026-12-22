using System;
using System.Collections.Generic;
using System.Linq;

namespace TaskBotBI
{
    internal sealed class LocalTaskClient : ITaskClient
    {
        private readonly Engine engine;
        private string error;

        public LocalTaskClient(TaskStore store) { engine = new Engine(store); }
        public List<ScheduledTask> Tasks { get { return engine.Tasks; } }
        public bool CanExit { get { return !engine.HasRunning; } }
        public string StatusText { get { return error == null ? "Motor activo | En ejecución mientras la sesión de Windows esté iniciada" : "Error del motor: " + error; } }

        public void Refresh()
        {
            try { engine.Tick(DateTime.UtcNow); error = null; }
            catch (Exception failure) { error = failure.Message; }
        }

        public void SaveTask(ScheduledTask input)
        {
            // Preserve execution state if a timer tick occurred while the editor was open.
            var original = Tasks.SingleOrDefault(t => t.Id == input.Id);
            var task = original == null ? input.Copy() : original.Copy();
            if (original != null && (original.StartLocal != input.StartLocal || original.Frequency != input.Frequency || original.Interval != input.Interval)) task.LastScheduledUtc = null;
            task.Name = input.Name; task.Script = input.Script; task.WorkingDirectory = input.WorkingDirectory;
            task.StartLocal = input.StartLocal; task.Frequency = input.Frequency; task.Interval = input.Interval; task.Enabled = input.Enabled;
            engine.SaveTask(task);
        }

        public void Delete(string id) { engine.Delete(id); }
        public void RunNow(string id) { engine.RunNow(id); }
        public bool IsRunning(string id) { return engine.IsRunning(id); }
        public void Toggle(string id)
        {
            var task = Tasks.Single(t => t.Id == id).Copy(); task.Enabled = !task.Enabled; engine.SaveTask(task);
        }
    }
}
