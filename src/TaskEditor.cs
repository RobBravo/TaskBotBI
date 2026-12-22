using System;
using System.Drawing;
using System.Windows.Forms;

namespace TaskBotBI
{
    internal sealed class TaskEditor : Form
    {
        private readonly TextBox name = new TextBox();
        private readonly TextBox script = new TextBox();
        private readonly TextBox directory = new TextBox();
        private readonly DateTimePicker start = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "dd/MM/yyyy HH:mm", ShowUpDown = true };
        private readonly ComboBox frequency = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly NumericUpDown interval = new NumericUpDown { Minimum = 1, Maximum = 999 };
        private readonly CheckBox enabled = new CheckBox { Text = "Tarea activa", AutoSize = true };
        public ScheduledTask Task { get; private set; }
        private readonly ScheduledTask original;
        private static readonly string[] Frequencies = { "Una vez", "Minutos", "Horas", "Días", "Semanas" };

        public TaskEditor(ScheduledTask original)
        {
            this.original = original;
            Task = original == null ? new ScheduledTask { StartLocal = DateTime.Now.AddMinutes(5), Frequency = Frequency.Daily } : original.Copy();
            Text = original == null ? "Nueva tarea" : "Editar tarea"; ClientSize = new Size(570, 390); StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; Font = new Font("Segoe UI", 10);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 3, RowCount = 9 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150)); layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
            for (int i = 0; i < 7; i++) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 37));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            Controls.Add(layout);
            AddRow(layout, 0, "Nombre", name, null); name.Text = Task.Name;
            AddRow(layout, 1, "Archivo .bat", script, () => { using (var dialog = new OpenFileDialog { Filter = "Archivos BAT (*.bat)|*.bat", CheckFileExists = true }) if (dialog.ShowDialog(this) == DialogResult.OK) script.Text = dialog.FileName; }); script.Text = Task.Script;
            AddRow(layout, 2, "Carpeta de trabajo", directory, () => { using (var dialog = new FolderBrowserDialog()) if (dialog.ShowDialog(this) == DialogResult.OK) directory.Text = dialog.SelectedPath; }); directory.Text = Task.WorkingDirectory;
            AddRow(layout, 3, "Fecha y hora inicial", start, null); start.Value = Task.StartLocal;
            frequency.Items.AddRange(Frequencies); frequency.SelectedIndex = (int)Task.Frequency;
            AddRow(layout, 4, "Frecuencia", frequency, null); AddRow(layout, 5, "Repetir cada", interval, null); interval.Value = Task.Interval;
            frequency.SelectedIndexChanged += (s, e) => interval.Enabled = frequency.SelectedIndex != 0; interval.Enabled = frequency.SelectedIndex != 0;
            enabled.Checked = Task.Enabled; layout.Controls.Add(enabled, 1, 6);
            var help = new Label { Text = "Si la hora ya pasó, se ejecutará una vez al iniciar o reanudar el motor. Para recursos de red use rutas UNC (\\\\servidor\\carpeta).", ForeColor = Color.FromArgb(80, 95, 110), Dock = DockStyle.Fill };
            layout.Controls.Add(help, 0, 7); layout.SetColumnSpan(help, 3);
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
            var save = new Button { Text = "Guardar", AutoSize = true }; var cancel = new Button { Text = "Cancelar", DialogResult = DialogResult.Cancel, AutoSize = true };
            save.Click += (s, e) => Save(); buttons.Controls.Add(save); buttons.Controls.Add(cancel); layout.Controls.Add(buttons, 0, 8); layout.SetColumnSpan(buttons, 3); AcceptButton = save; CancelButton = cancel;
        }

        private static void AddRow(TableLayoutPanel layout, int row, string label, Control field, Action browse)
        {
            layout.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
            field.Dock = DockStyle.Fill; layout.Controls.Add(field, 1, row);
            if (browse == null) layout.SetColumnSpan(field, 2);
            else { var button = new Button { Text = "Examinar", Dock = DockStyle.Fill }; button.Click += (s, e) => browse(); layout.Controls.Add(button, 2, row); }
        }

        private void Save()
        {
            Task.Name = name.Text.Trim(); Task.Script = script.Text.Trim(); Task.WorkingDirectory = directory.Text.Trim();
            Task.StartLocal = new DateTime(start.Value.Year, start.Value.Month, start.Value.Day, start.Value.Hour, start.Value.Minute, 0);
            Task.Frequency = (Frequency)frequency.SelectedIndex; Task.Interval = (int)interval.Value; Task.Enabled = enabled.Checked;
            try
            {
                Schedule.Validate(Task);
                if (original != null && (original.StartLocal != Task.StartLocal || original.Frequency != Task.Frequency || original.Interval != Task.Interval)) Task.LastScheduledUtc = null;
                DialogResult = DialogResult.OK; Close();
            }
            catch (Exception error) { MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        public static string FrequencyText(ScheduledTask task)
        {
            return task.Frequency == Frequency.Once ? "Una vez" : "Cada " + task.Interval + " " + Frequencies[(int)task.Frequency].ToLowerInvariant();
        }
    }
}
