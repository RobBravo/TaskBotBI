using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace TaskBotBI
{
    public sealed class Engine
    {
        private readonly TaskStore store;
        private readonly Dictionary<string, RunningTask> running = new Dictionary<string, RunningTask>();
        public List<ScheduledTask> Tasks { get; private set; }

        private sealed class RunningTask
        {
            public Process Process;
            public StreamWriter Log;
            public string LogError;
            public volatile bool OutputClosed;
            public volatile bool ErrorClosed;
            public DateTime? ExitedUtc;
            public DateTime StartedUtc;
        }

        public Engine(TaskStore store)
        {
            this.store = store;
            Tasks = store.Load();
            bool changed = false;
            foreach (var task in Tasks.Where(t => t.Status == "En ejecución")) { task.Status = "Interrumpida"; changed = true; }
            if (changed) store.Save(Tasks);
        }

        public bool IsRunning(string id) { return running.ContainsKey(id); }
        public bool HasRunning { get { return running.Count > 0; } }

        public void SaveTask(ScheduledTask task)
        {
            Schedule.Validate(task);
            if (IsRunning(task.Id)) throw new InvalidOperationException("La tarea está en ejecución.");
            var updated = new List<ScheduledTask>(Tasks);
            int index = updated.FindIndex(t => t.Id == task.Id);
            if (index < 0) updated.Add(task); else updated[index] = task;
            store.Save(updated);
            Tasks = updated;
        }

        public void Delete(string id)
        {
            if (IsRunning(id)) throw new InvalidOperationException("La tarea está en ejecución.");
            var updated = Tasks.Where(t => t.Id != id).ToList();
            store.Save(updated); Tasks = updated;
        }

        public void Tick(DateTime now)
        {
            foreach (var item in running.ToArray())
            {
                var run = item.Value;
                if (!run.Process.HasExited) continue;
                if (!run.ExitedUtc.HasValue) run.ExitedUtc = now;
                if ((!run.OutputClosed || !run.ErrorClosed) && now - run.ExitedUtc.Value < TimeSpan.FromSeconds(5)) continue;
                var task = Tasks.Single(t => t.Id == item.Key);
                var elapsed = Schedule.LatestDue(task, now);
                if (elapsed.HasValue && elapsed.Value >= run.StartedUtc && (!task.LastScheduledUtc.HasValue || elapsed > task.LastScheduledUtc)) task.LastScheduledUtc = elapsed;
                task.Status = "Código de salida " + run.Process.ExitCode + (run.LogError == null ? "" : " | Error de registro: " + run.LogError);
                store.Save(Tasks);
                lock (run) { if (run.Log != null) { run.Log.Dispose(); run.Log = null; } }
                run.Process.Dispose();
                running.Remove(item.Key);
            }
            foreach (var task in Tasks)
            {
                if (!task.Enabled || IsRunning(task.Id)) continue;
                DateTime? due = Schedule.LatestDue(task, now);
                if (due.HasValue && (!task.LastScheduledUtc.HasValue || due > task.LastScheduledUtc)) Start(task, due);
            }
        }

        public void RunNow(string id)
        {
            if (IsRunning(id)) throw new InvalidOperationException("La tarea ya está en ejecución.");
            Start(Tasks.Single(t => t.Id == id), null);
        }

        private void Start(ScheduledTask task, DateTime? occurrence)
        {
            if (IsRunning(task.Id)) return;
            var previous = task.Copy();
            string logDirectory = Path.Combine(store.DirectoryPath, "logs");
            Directory.CreateDirectory(logDirectory);
            task.LogPath = Path.Combine(logDirectory, task.Id + "-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + ".txt");
            task.LastRunUtc = DateTime.UtcNow;
            if (occurrence.HasValue) task.LastScheduledUtc = occurrence;
            task.Status = "En ejecución";
            try { store.Save(Tasks); }
            catch { Tasks[Tasks.IndexOf(task)] = previous; throw; }

            var run = new RunningTask { StartedUtc = task.LastRunUtc.Value };
            try
            {
                Schedule.Validate(task);
                string directory = task.WorkingDirectory;
                if (String.IsNullOrWhiteSpace(directory)) directory = task.Script.StartsWith(@"\\") ? store.DirectoryPath : Path.GetDirectoryName(task.Script);
                run.Log = new StreamWriter(task.LogPath, false, System.Text.Encoding.UTF8) { AutoFlush = true };
                run.Log.WriteLine("Inicio: " + DateTimeOffset.Now + " | Usuario: " + System.Security.Principal.WindowsIdentity.GetCurrent().Name);
                run.Process = new Process();
                run.Process.StartInfo = new ProcessStartInfo
                {
                    FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                    Arguments = "/d /v:off /s /c \"\"" + task.Script + "\"\"",
                    WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true
                };
                run.Process.OutputDataReceived += (sender, args) => { if (args.Data == null) run.OutputClosed = true; else WriteLog(run, args.Data, ""); };
                run.Process.ErrorDataReceived += (sender, args) => { if (args.Data == null) run.ErrorClosed = true; else WriteLog(run, args.Data, "[stderr] "); };
                run.Process.Start();
                running.Add(task.Id, run);
                run.Process.StandardInput.Close();
                run.Process.BeginOutputReadLine();
                run.Process.BeginErrorReadLine();
            }
            catch (Exception error)
            {
                if (running.ContainsKey(task.Id)) { run.LogError = error.Message; return; }
                if (run.Process != null) run.Process.Dispose();
                if (run.Log != null) run.Log.Dispose();
                task.Status = "Error de inicio: " + error.Message;
                store.Save(Tasks);
            }
        }

        private static void WriteLog(RunningTask run, string line, string prefix)
        {
            if (line == null) return;
            lock (run)
            {
                try { if (run.Log != null) run.Log.WriteLine(prefix + line); }
                catch (IOException error) { run.LogError = error.Message; }
            }
        }
    }
}
