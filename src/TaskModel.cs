using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Serialization;

namespace TaskBotBI
{
    public enum Frequency { Once, Minutes, Hours, Daily, Weekly }

    public sealed class ScheduledTask
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Script { get; set; }
        public string WorkingDirectory { get; set; }
        public DateTime StartLocal { get; set; }
        public Frequency Frequency { get; set; }
        public int Interval { get; set; }
        public bool Enabled { get; set; }
        public DateTime? LastScheduledUtc { get; set; }
        public DateTime? LastRunUtc { get; set; }
        public string Status { get; set; }
        public string LogPath { get; set; }

        public ScheduledTask() { Id = Guid.NewGuid().ToString("N"); Interval = 1; Enabled = true; }
        public ScheduledTask Copy() { return (ScheduledTask)MemberwiseClone(); }
    }

    public static class Schedule
    {
        private static DateTime LocalToUtc(DateTime date)
        {
            date = DateTime.SpecifyKind(date, DateTimeKind.Unspecified);
            while (TimeZoneInfo.Local.IsInvalidTime(date)) date = date.AddMinutes(1);
            return TimeZoneInfo.ConvertTimeToUtc(date, TimeZoneInfo.Local);
        }

        public static DateTime? LatestDue(ScheduledTask task, DateTime nowUtc)
        {
            var start = LocalToUtc(task.StartLocal);
            if (nowUtc < start) return null;
            if (task.Frequency == Frequency.Once) return start;
            if (task.Frequency == Frequency.Minutes || task.Frequency == Frequency.Hours)
            {
                var minutes = task.Interval * (task.Frequency == Frequency.Hours ? 60L : 1L);
                var span = TimeSpan.FromMinutes(minutes);
                return start.AddTicks(((nowUtc - start).Ticks / span.Ticks) * span.Ticks);
            }
            var days = task.Interval * (task.Frequency == Frequency.Weekly ? 7 : 1);
            var localNow = nowUtc.ToLocalTime();
            var offset = (localNow.Date - task.StartLocal.Date).Days / days;
            var candidate = LocalToUtc(task.StartLocal.AddDays(offset * days));
            if (candidate > nowUtc && offset > 0) candidate = LocalToUtc(task.StartLocal.AddDays((offset - 1) * days));
            return candidate <= nowUtc ? (DateTime?)candidate : null;
        }

        public static DateTime? Next(ScheduledTask task, DateTime nowUtc)
        {
            if (!task.Enabled) return null;
            if (task.LastScheduledUtc.HasValue && task.LastScheduledUtc.Value > nowUtc) nowUtc = task.LastScheduledUtc.Value;
            var latest = LatestDue(task, nowUtc);
            if (latest == null) return LocalToUtc(task.StartLocal);
            if (task.LastScheduledUtc == null || latest > task.LastScheduledUtc) return latest;
            if (task.Frequency == Frequency.Once) return null;
            if (task.Frequency == Frequency.Minutes || task.Frequency == Frequency.Hours)
                return latest.Value.AddMinutes(task.Interval * (task.Frequency == Frequency.Hours ? 60L : 1L));
            var days = task.Interval * (task.Frequency == Frequency.Weekly ? 7 : 1);
            var offset = (latest.Value.ToLocalTime().Date - task.StartLocal.Date).Days / days;
            return LocalToUtc(task.StartLocal.AddDays((offset + 1) * days));
        }

        public static void Validate(ScheduledTask task)
        {
            Guid id;
            if (!Guid.TryParseExact(task.Id, "N", out id) || !Enum.IsDefined(typeof(Frequency), task.Frequency)) throw new ArgumentException("Identificador o frecuencia inválidos.");
            if (String.IsNullOrWhiteSpace(task.Name)) throw new ArgumentException("Indique el nombre de la tarea.");
            if (String.IsNullOrWhiteSpace(task.Script) || !Path.IsPathRooted(task.Script) || !Path.GetExtension(task.Script).Equals(".bat", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Indique la ruta absoluta de un archivo .bat.");
            if (!(task.Script.StartsWith(@"\\") || (task.Script.Length > 2 && task.Script[1] == ':' && task.Script[2] == '\\')) || task.Script.IndexOfAny(new[] { '%', '"', '\r', '\n' }) >= 0)
                throw new ArgumentException("Use una ruta absoluta de Windows sin comillas ni signos de porcentaje.");
            if (task.Interval < 1 || task.Interval > 999) throw new ArgumentException("La frecuencia debe estar entre 1 y 999.");
            if (!String.IsNullOrWhiteSpace(task.WorkingDirectory) && (task.WorkingDirectory.Length < 3 || task.WorkingDirectory[1] != ':' || task.WorkingDirectory[2] != '\\'))
                throw new ArgumentException("La carpeta de trabajo debe ser una ruta local absoluta.");
        }
    }

    public sealed class TaskStore
    {
        private readonly string file;
        private readonly XmlSerializer serializer = new XmlSerializer(typeof(List<ScheduledTask>));
        public string DirectoryPath { get; private set; }

        public TaskStore(string directory)
        {
            DirectoryPath = directory;
            Directory.CreateDirectory(directory);
            file = Path.Combine(directory, "tasks.xml");
        }

        public List<ScheduledTask> Load()
        {
            if (!File.Exists(file)) return new List<ScheduledTask>();
            List<ScheduledTask> tasks;
            using (var stream = File.OpenRead(file)) tasks = (List<ScheduledTask>)serializer.Deserialize(stream);
            foreach (var task in tasks) Schedule.Validate(task);
            if (tasks.Select(t => t.Id).Distinct().Count() != tasks.Count) throw new InvalidDataException("Hay tareas con identificadores duplicados.");
            return tasks;
        }

        public void Save(List<ScheduledTask> tasks)
        {
            string temp = file + ".tmp";
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                serializer.Serialize(stream, tasks);
                stream.Flush(true);
            }
            if (File.Exists(file)) File.Replace(temp, file, file + ".bak");
            else File.Move(temp, file);
        }
    }
}
