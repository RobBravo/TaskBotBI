using System.Collections.Generic;

namespace TaskBotBI
{
    internal interface ITaskClient
    {
        List<ScheduledTask> Tasks { get; }
        string StatusText { get; }
        bool CanExit { get; }
        void Refresh();
        void SaveTask(ScheduledTask task);
        void Delete(string id);
        void RunNow(string id);
        void Toggle(string id);
        bool IsRunning(string id);
    }
}
