using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Principal;
#if !TRAY
using System.ServiceProcess;
#endif
using System.Threading;
using System.Windows.Forms;

namespace TaskBotBI
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
#if !TRAY
            if (args.Length == 3 && args[0] == "--service") { ServiceBase.Run(new TaskBotService(args[1], args[2])); return 0; }
            if (args.Length == 3 && args[0] == "--worker") return TaskBotService.RunWorker(args[1], args[2]);
#endif
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string sid = WindowsIdentity.GetCurrent().User.Value;
            string openEvent = @"Local\TaskBotBI-Open-" + sid;
            bool first;
            using (var mutex = new Mutex(true, @"Global\TaskBotBI-" + sid, out first))
            {
                if (!first)
                {
                    if (!args.Contains("--tray"))
                    {
                        EventWaitHandle signal;
                        if (EventWaitHandle.TryOpenExisting(openEvent, out signal)) { using (signal) signal.Set(); }
                        else MessageBox.Show("TaskBotBI ya se está ejecutando en otra sesión. Abra su icono en el área de notificación.", "TaskBotBI");
                    }
                    return 0;
                }
                try
                {
                    using (var signal = new EventWaitHandle(false, EventResetMode.AutoReset, openEvent))
                    {
#if TRAY
                    // A previously installed service must be removed before sharing its task store.
                    using (var service = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\TaskBotBI-" + sid))
                        if (service != null) throw new InvalidOperationException("La edición Servicio de TaskBotBI sigue instalada. Desinstálela desde Aplicaciones instaladas antes de usar la edición Bandeja. Si Windows solicita un reinicio, complételo. Sus tareas se conservarán.");
                    string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TaskBotBI", "Data");
                    Application.Run(new MainForm(new LocalTaskClient(new TaskStore(data)), args.Contains("--tray"), signal));
#else
                    Application.Run(new MainForm(new ServiceClient(sid), args.Contains("--tray"), signal));
#endif
                    }
                }
                catch (Exception error) { MessageBox.Show(error.Message, "TaskBotBI - Error", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            }
            return 0;
        }
    }

    internal sealed class MainForm : Form
    {
        private readonly ITaskClient engine;
        private readonly DataGridView grid = new DataGridView();
        private readonly NotifyIcon tray;
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        private readonly Label status = new Label();
        private bool exiting;
        private readonly bool startHidden;
        private readonly EventWaitHandle openSignal;
        private bool hiding;

        public MainForm(ITaskClient engine, bool startHidden, EventWaitHandle openSignal)
        {
            this.engine = engine; this.startHidden = startHidden;
            this.openSignal = openSignal;
            Text = "TaskBotBI | Tareas programadas"; Size = new Size(1080, 620); MinimumSize = new Size(790, 430);
            StartPosition = FormStartPosition.CenterScreen; Font = new Font("Segoe UI", 10); BackColor = Color.FromArgb(244, 247, 250);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1, Padding = new Padding(20) };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 76)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 47));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            Controls.Add(layout);
            var header = new Panel { Dock = DockStyle.Fill };
            header.Controls.Add(new Label { Text = "Tareas programadas", Font = new Font("Segoe UI", 22, FontStyle.Bold), ForeColor = Color.FromArgb(25, 40, 58), AutoSize = true, Location = new Point(0, 0) });
            header.Controls.Add(new Label { Text = "Usuario de ejecución: " + WindowsIdentity.GetCurrent().Name, AutoSize = true, ForeColor = Color.FromArgb(75, 93, 111), Location = new Point(3, 42) });
            layout.Controls.Add(header, 0, 0);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            AddButton(actions, "+ Nueva tarea", () => Edit(null), true);
            AddButton(actions, "Editar", () => Edit(Selected()));
            AddButton(actions, "Ejecutar ahora", () => engine.RunNow(Selected().Id));
            AddButton(actions, "Activar / pausar", () => engine.Toggle(Selected().Id));
            AddButton(actions, "Ver registro", () => OpenLog(Selected().LogPath));
            AddButton(actions, "Eliminar", () => { var task = Selected(); if (MessageBox.Show("¿Eliminar la tarea " + task.Name + "?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) engine.Delete(task.Id); });
            layout.Controls.Add(actions, 0, 1);
            grid.Dock = DockStyle.Fill; grid.BackgroundColor = Color.White; grid.BorderStyle = BorderStyle.None;
            grid.ReadOnly = true; grid.AllowUserToAddRows = false; grid.AllowUserToDeleteRows = false; grid.RowHeadersVisible = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect; grid.MultiSelect = false; grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            grid.EnableHeadersVisualStyles = false; grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(35, 58, 81); grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.White;
            grid.ColumnHeadersHeight = 38; grid.RowTemplate.Height = 33; grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(239, 244, 248);
            grid.Columns.Add("name", "Tarea"); grid.Columns.Add("frequency", "Frecuencia"); grid.Columns.Add("next", "Próxima ejecución"); grid.Columns.Add("last", "Última ejecución"); grid.Columns.Add("status", "Estado");
            grid.CellDoubleClick += (sender, args) => { if (args.RowIndex >= 0) Guard(() => Edit(Selected())); };
            layout.Controls.Add(grid, 0, 2); status.Dock = DockStyle.Fill; status.TextAlign = ContentAlignment.MiddleLeft; layout.Controls.Add(status, 0, 3);
            var menu = new ContextMenuStrip(); menu.Items.Add("Abrir TaskBotBI", null, (s, e) => ShowWindow()); menu.Items.Add("Actualizar estado", null, (s, e) => Tick());
#if TRAY
            menu.Items.Add("Salir de TaskBotBI", null, (s, e) => ExitApp());
#else
            menu.Items.Add("Salir de la interfaz", null, (s, e) => ExitApp());
#endif
            tray = new NotifyIcon { Icon = SystemIcons.Application, Text = "TaskBotBI", Visible = true, ContextMenuStrip = menu };
            tray.DoubleClick += (s, e) => ShowWindow(); Icon = SystemIcons.Application;
            timer.Interval = 2000; timer.Tick += (s, e) => Tick(); timer.Start(); RefreshGrid();
            if (startHidden) { WindowState = FormWindowState.Minimized; ShowInTaskbar = false; }
            Shown += (s, e) => { if (this.startHidden) HideToTray(); Tick(); };
            Resize += (s, e) => { if (WindowState == FormWindowState.Minimized) HideToTray(); };
            FormClosing += (s, e) => { if (!exiting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; HideToTray(); } };
            FormClosed += (s, e) => { timer.Stop(); tray.Dispose(); };
        }

        private void AddButton(FlowLayoutPanel panel, string label, Action action, bool primary = false)
        {
            var button = new Button { Text = label, AutoSize = true, Height = 36, FlatStyle = FlatStyle.Flat, Padding = new Padding(6, 0, 6, 0), BackColor = primary ? Color.FromArgb(25, 100, 155) : Color.White, ForeColor = primary ? Color.White : Color.FromArgb(25, 40, 58) };
            button.FlatAppearance.BorderColor = Color.FromArgb(192, 205, 215);
            button.Click += (s, e) => Guard(action); panel.Controls.Add(button);
        }

        private void Guard(Action action)
        {
            try { action(); RefreshGrid(); }
            catch (Exception error) { MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        private void Tick()
        {
            if (openSignal != null && openSignal.WaitOne(0)) ShowWindow();
            try { engine.Refresh(); RefreshGrid(); }
            catch (Exception error) { status.Text = "Error de conexión o ejecución: " + error.Message; }
        }

        private ScheduledTask Selected()
        {
            if (grid.CurrentRow == null) throw new InvalidOperationException("Seleccione una tarea.");
            return engine.Tasks.Single(t => t.Id == (string)grid.CurrentRow.Tag);
        }

        private void RefreshGrid()
        {
            string selected = grid.CurrentRow == null ? null : (string)grid.CurrentRow.Tag;
            grid.Rows.Clear();
            foreach (var task in engine.Tasks)
            {
                var next = Schedule.Next(task, DateTime.UtcNow);
                int index = grid.Rows.Add(task.Name, TaskEditor.FrequencyText(task), Display(next), Display(task.LastRunUtc), task.Enabled ? task.Status ?? "Pendiente" : "Pausada");
                grid.Rows[index].Tag = task.Id;
                if (task.Id == selected) grid.CurrentCell = grid.Rows[index].Cells[0];
            }
            status.Text = engine.Tasks.Count + " tareas   |   " + engine.StatusText;
        }

        private static string Display(DateTime? date) { return date.HasValue ? date.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm") : "—"; }
        private void Edit(ScheduledTask original)
        {
            if (original != null && engine.IsRunning(original.Id)) throw new InvalidOperationException("La tarea está en ejecución.");
            using (var editor = new TaskEditor(original)) if (editor.ShowDialog(this) == DialogResult.OK) engine.SaveTask(editor.Task);
        }
        private void HideToTray()
        {
            if (hiding) return;
            hiding = true;
            try { Hide(); ShowInTaskbar = false; }
            finally { hiding = false; }
        }
        private void ShowWindow() { WindowState = FormWindowState.Normal; ShowInTaskbar = true; Show(); Activate(); }
        private void ExitApp()
        {
            if (!engine.CanExit) { MessageBox.Show("Hay tareas en ejecución. Espere a que terminen antes de salir.", Text); return; }
#if TRAY
            if (engine.Tasks.Any(t => t.Enabled) && MessageBox.Show("Las tareas programadas se pausarán hasta que vuelva a abrir TaskBotBI. ¿Salir?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
#endif
            exiting = true; Close();
        }

        private static void OpenLog(string file)
        {
            if (String.IsNullOrEmpty(file) || !File.Exists(file)) throw new InvalidOperationException("Aún no hay registro disponible.");
            string logRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TaskBotBI", "Data", "logs") + Path.DirectorySeparatorChar;
            string full = Path.GetFullPath(file);
            if (!full.StartsWith(logRoot, StringComparison.OrdinalIgnoreCase) || !String.Equals(Path.GetExtension(full), ".txt", StringComparison.OrdinalIgnoreCase) || full.IndexOf('"') >= 0)
                throw new InvalidOperationException("Ruta de registro inválida.");
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe"), "\"" + full + "\"") { UseShellExecute = false });
        }
    }
}
