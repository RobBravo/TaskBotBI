using System;
using System.IO;
using System.Linq;
using System.Threading;
using TaskBotBI;

internal static class TrayTests
{
    private static int Main(string[] args)
    {
        string directory = args[0];
        Directory.CreateDirectory(directory);
        var script = Path.Combine(directory, "manual test.bat");
        File.WriteAllText(script, "@echo off\r\necho tray-manual\r\nwhoami\r\nexit /b 4\r\n");
        var client = new LocalTaskClient(new TaskStore(directory));
        var task = new ScheduledTask { Name = "Manual", Script = script, StartLocal = DateTime.Now.AddHours(2), Frequency = Frequency.Daily };
        client.SaveTask(task);
        var edit = client.Tasks.Single().Copy();
        client.RunNow(task.Id);
        Assert(!client.CanExit, "La bandeja permanece activa durante una ejecución");
        for (int i = 0; i < 50 && !client.CanExit; i++) { Thread.Sleep(100); client.Refresh(); }
        Assert(client.CanExit, "Finalización de la prueba manual");
        var completed = client.Tasks.Single();
        Assert(completed.Status == "Código de salida 4", "Código de salida del BAT ejecutado a demanda");
        Assert(!completed.LastScheduledUtc.HasValue, "La prueba manual conserva el horario programado");
        Assert(File.ReadAllText(completed.LogPath).Contains("tray-manual"), "Registro de salida disponible");
        edit.Name = "Renombrada"; client.SaveTask(edit);
        Assert(client.Tasks.Single().Status == completed.Status, "La edición conserva el estado de ejecución actualizado");
        client.Toggle(task.Id); Assert(!client.Tasks.Single().Enabled, "Pausa de tarea");
        client.Delete(task.Id); Assert(client.Tasks.Count == 0, "Eliminación de tarea");
        return 0;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        Console.WriteLine("OK: " + message);
    }
}
