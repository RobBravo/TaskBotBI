using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using TaskBotBI;

internal static class EngineTests
{
    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        Console.WriteLine("OK: " + message);
    }

    private static void Main(string[] args)
    {
        var directory = args[0];
        Directory.CreateDirectory(directory);
        var script = Path.Combine(directory, "test batch.bat");
        File.WriteAllText(script, "@echo off\r\necho taskbotbi-output\r\necho taskbotbi-error 1>&2\r\nwhoami\r\nexit /b 7\r\n");
        var task = new ScheduledTask { Name = "Prueba", Script = script, StartLocal = DateTime.Now.AddMinutes(-45), Frequency = Frequency.Minutes, Interval = 15 };
        var now = DateTime.UtcNow;
        var due = Schedule.LatestDue(task, now).Value;
        Assert(due <= now && now - due < TimeSpan.FromMinutes(15), "Intervalo de minutos anclado");
        task.LastScheduledUtc = due;
        Assert(Schedule.Next(task, now) == due.AddMinutes(15), "Siguiente ocurrencia");
        task.Frequency = Frequency.Once;
        Assert(!Schedule.Next(task, now).HasValue, "Tarea única ya ejecutada");
        task.Frequency = Frequency.Daily; task.Interval = 1; task.StartLocal = DateTime.Today.AddHours(8).AddDays(-3);
        Assert(Schedule.LatestDue(task, now).Value.ToLocalTime().Hour == 8, "Recurrencia diaria local");
        task.Frequency = Frequency.Weekly;
        Assert(Schedule.LatestDue(task, now).Value.ToLocalTime().DayOfWeek == task.StartLocal.DayOfWeek, "Recurrencia semanal");
        task.Frequency = Frequency.Once; task.StartLocal = DateTime.Now.AddMinutes(-1); task.LastScheduledUtc = null;
        var store = new TaskStore(directory);
        var engine = new Engine(store);
        engine.SaveTask(task);
        Assert(store.Load().Count == 1, "Persistencia inicial");
        engine.Tick(DateTime.UtcNow);
        Assert(engine.IsRunning(task.Id), "Inicio real del BAT con espacios en la ruta");
        for (int i = 0; i < 100 && engine.HasRunning; i++) { Thread.Sleep(100); engine.Tick(DateTime.UtcNow); }
        Assert(!engine.HasRunning, "Finalización del proceso");
        var result = store.Load()[0];
        Assert(result.Status.Contains("7"), "Código de salida real");
        var log = File.ReadAllText(result.LogPath);
        Assert(log.Contains("taskbotbi-output") && log.Contains("taskbotbi-error"), "Captura de stdout y stderr");
        var identity = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
        Assert(Array.Exists(File.ReadAllLines(result.LogPath), line => line.Trim().Equals(identity, StringComparison.OrdinalIgnoreCase)), "whoami del BAT coincide con la identidad de Windows");
        engine = new Engine(store); engine.Tick(DateTime.UtcNow);
        Assert(!engine.HasRunning, "La tarea única no se repite al reiniciar");
        engine.Delete(task.Id); Assert(store.Load().Count == 0, "Eliminación persistente");
    }
}
