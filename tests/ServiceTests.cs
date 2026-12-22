using System;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using TaskBotBI;

internal static class ServiceTests
{
    private static int Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--worker") return TaskBotService.RunWorker(args[1], args[2]);
        string sid = WindowsIdentity.GetCurrent().User.Value;
        string data = args[0];
        Directory.CreateDirectory(data);
        try
        {
            if (args.Length > 1 && args[1] == "--restricted")
            {
                using (var worker = RestrictedWorker.Start(sid, data)) Exercise(sid, data, worker);
            }
            else
            {
                using (var engine = new ServiceEngine(sid, data)) { engine.Start(); Exercise(sid, data, null); }
            }
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static void Exercise(string sid, string data, RestrictedWorker worker)
    {
        ServiceResponse response = null;
        for (int attempt = 0; attempt < 12; attempt++)
        {
            try { response = ServiceChannel.Call(sid, new ServiceRequest { Operation = "list" }); break; }
            catch (TimeoutException) { if (worker != null && worker.Wait(0)) throw new Exception("El trabajador restringido terminó antes de iniciar el canal."); Thread.Sleep(200); }
        }
        Assert(response != null && response.Tasks.Count == 0, "Canal del servicio disponible para el propietario");
        string script = Path.Combine(data, "manual test.bat");
        File.WriteAllText(script, "@echo off\r\necho prueba manual\r\nwhoami\r\nexit /b 3\r\n");
        var task = new ScheduledTask { Name = "Prueba manual", Script = script, StartLocal = DateTime.Now.AddHours(2), Frequency = Frequency.Daily, Enabled = true };
        response = ServiceChannel.Call(sid, new ServiceRequest { Operation = "save", Task = task });
        Assert(response.Tasks.Count == 1, "Alta mediante IPC");
        response = ServiceChannel.Call(sid, new ServiceRequest { Operation = "run", Id = task.Id });
        Assert(response.Tasks.Single().Status == "En ejecución", "Ejecución a demanda fuera del horario");
        for (int i = 0; i < 30; i++)
        {
            Thread.Sleep(200);
            response = ServiceChannel.Call(sid, new ServiceRequest { Operation = "list" });
            if (response.Tasks.Single().Status.StartsWith("Código de salida")) break;
        }
        var result = response.Tasks.Single();
        Assert(result.Status == "Código de salida 3", "Resultado del BAT comunicado por el servicio");
        Assert(!result.LastScheduledUtc.HasValue, "La prueba manual no consumió la próxima ocurrencia programada");
        Assert(File.ReadAllLines(result.LogPath).Any(line => line.Trim().Equals(WindowsIdentity.GetCurrent().Name, StringComparison.OrdinalIgnoreCase)), "El BAT conserva la cuenta de Windows");
        response = ServiceChannel.Call(sid, new ServiceRequest { Operation = "toggle", Id = task.Id });
        Assert(!response.Tasks.Single().Enabled, "Pausa mediante IPC");
        response = ServiceChannel.Call(sid, new ServiceRequest { Operation = "delete", Id = task.Id });
        Assert(response.Tasks.Count == 0, "Eliminación mediante IPC");
    }

    private static void Assert(bool condition, string description)
    {
        if (!condition) throw new Exception(description);
        Console.WriteLine("OK: " + description);
    }
}
