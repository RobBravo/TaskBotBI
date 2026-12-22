[CmdletBinding()]
param(
    [switch]$Tray,
    [switch]$SelfTest,
    [switch]$UiSelfTest,
    [string]$DataPath = (Join-Path $env:LOCALAPPDATA 'TaskBotBI\ScriptData')
)

$ErrorActionPreference = 'Stop'
$script:TaskFile = Join-Path $DataPath 'tasks.json'
$script:Tasks = @()
$script:Running = @{}
$script:Exiting = $false
$script:ScriptFile = $PSCommandPath

function Import-Tasks {
    [void](New-Item -ItemType Directory -Path $DataPath -Force)
    if (Test-Path -LiteralPath $script:TaskFile) {
        $script:Tasks = @(Get-Content -LiteralPath $script:TaskFile -Raw | ConvertFrom-Json)
        foreach ($task in $script:Tasks) { if ($task.Status -eq 'En ejecución') { $task.Status = 'Interrumpida' } }
    }
}

function Save-Tasks {
    $json = ConvertTo-Json -InputObject @($script:Tasks) -Depth 6
    $temporary = $script:TaskFile + '.tmp'
    [IO.File]::WriteAllText($temporary, $json, [Text.Encoding]::UTF8)
    if (Test-Path -LiteralPath $script:TaskFile) { [IO.File]::Replace($temporary, $script:TaskFile, ($script:TaskFile + '.bak')) }
    else { [IO.File]::Move($temporary, $script:TaskFile) }
}

function Convert-LocalToUtc([datetime]$Date) {
    $local = [datetime]::SpecifyKind($Date, [DateTimeKind]::Unspecified)
    while ([TimeZoneInfo]::Local.IsInvalidTime($local)) { $local = $local.AddMinutes(1) }
    [TimeZoneInfo]::ConvertTimeToUtc($local, [TimeZoneInfo]::Local)
}

function Get-LatestDue($Task, [datetime]$Now) {
    $startLocal = [datetime]$Task.StartLocal
    $start = Convert-LocalToUtc $startLocal
    if ($Now -lt $start) { return $null }
    if ($Task.Frequency -eq 'Una vez') { return $start }
    if ($Task.Frequency -in @('Minutos','Horas')) {
        $minutes = [int]$Task.Interval
        if ($Task.Frequency -eq 'Horas') { $minutes *= 60 }
        return $start.AddMinutes([math]::Floor(($Now - $start).TotalMinutes / $minutes) * $minutes)
    }
    $days = [int]$Task.Interval
    if ($Task.Frequency -eq 'Semanas') { $days *= 7 }
    $offset = [math]::Floor(($Now.ToLocalTime().Date - $startLocal.Date).TotalDays / $days)
    $due = Convert-LocalToUtc ($startLocal.AddDays($offset * $days))
    if ($due -gt $Now) { $due = Convert-LocalToUtc ($startLocal.AddDays(($offset - 1) * $days)) }
    if ($due -ge $start -and $due -le $Now) { return $due }
}

function Get-NextDue($Task) {
    if (-not $Task.Enabled) { return $null }
    $now = [datetime]::UtcNow
    $latest = Get-LatestDue $Task $now
    if ($null -eq $latest) { return Convert-LocalToUtc ([datetime]$Task.StartLocal) }
    if (-not $Task.LastScheduledUtc -or $latest -gt ([datetime]$Task.LastScheduledUtc).ToUniversalTime()) { return $latest }
    switch ($Task.Frequency) {
        'Una vez' { return $null }
        'Minutos' { return $latest.AddMinutes($Task.Interval) }
        'Horas' { return $latest.AddHours($Task.Interval) }
        default {
            $days = [int]$Task.Interval
            if ($Task.Frequency -eq 'Semanas') { $days *= 7 }
            $start = [datetime]$Task.StartLocal
            $offset = [math]::Floor(($latest.ToLocalTime().Date - $start.Date).TotalDays / $days)
            return Convert-LocalToUtc ($start.AddDays(($offset + 1) * $days))
        }
    }
}

function Assert-Task($Task) {
    if ([string]::IsNullOrWhiteSpace($Task.Name)) { throw 'Indique el nombre de la tarea.' }
    if ($Task.Script -notmatch '^(?:[A-Za-z]:\\|\\\\)[^%"\r\n]+\.bat$') { throw 'Indique una ruta absoluta de un BAT, sin comillas ni signos de porcentaje.' }
    if ($Task.WorkingDirectory -and $Task.WorkingDirectory -notmatch '^[A-Za-z]:\\') { throw 'La carpeta de trabajo debe ser local y absoluta.' }
    if ($Task.Frequency -notin @('Una vez','Minutos','Horas','Días','Semanas') -or $Task.Interval -lt 1 -or $Task.Interval -gt 999) { throw 'Frecuencia inválida.' }
}

function Invoke-TaskRun($Task, $Occurrence = $null) {
    Assert-Task $Task
    if ($script:Running.ContainsKey($Task.Id)) { throw 'La tarea ya está en ejecución.' }
    $logDir = Join-Path $DataPath 'logs'
    [void](New-Item -ItemType Directory -Path $logDir -Force)
    $prefix = Join-Path $logDir ($Task.Id + '-' + [datetime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff'))
    $old = @($Task.LastScheduledUtc, $Task.LastRunUtc, $Task.Status, $Task.LogPath, $Task.ErrorPath)
    if ($null -ne $Occurrence) { $Task.LastScheduledUtc = $Occurrence.ToUniversalTime().ToString('o') }
    $Task.LastRunUtc = [datetime]::UtcNow.ToString('o')
    $Task.Status = 'En ejecución'; $Task.LogPath = $prefix + '.out.txt'; $Task.ErrorPath = $prefix + '.err.txt'
    try { Save-Tasks } catch {
        $Task.LastScheduledUtc = $old[0]; $Task.LastRunUtc = $old[1]; $Task.Status = $old[2]; $Task.LogPath = $old[3]; $Task.ErrorPath = $old[4]; throw
    }
    try {
        $directory = $Task.WorkingDirectory
        if (-not $directory) { $directory = if ($Task.Script.StartsWith('\\')) { $DataPath } else { Split-Path -Parent $Task.Script } }
        $arguments = '/d /v:off /s /c ""' + $Task.Script + '""'
        $process = Start-Process -FilePath (Join-Path $env:WINDIR 'System32\cmd.exe') -ArgumentList $arguments -WorkingDirectory $directory -RedirectStandardOutput $Task.LogPath -RedirectStandardError $Task.ErrorPath -WindowStyle Hidden -PassThru
        # Retain the process handle so the exit code remains available after termination.
        $null = $process.Handle
        $script:Running[$Task.Id] = $process
    } catch { $Task.Status = 'Error: ' + $_.Exception.Message; Save-Tasks }
}

function Update-Engine {
    $now = [datetime]::UtcNow
    foreach ($task in $script:Tasks) {
        if ($script:Running.ContainsKey($task.Id)) {
            $process = $script:Running[$task.Id]
            if (-not $process.HasExited) { continue }
            $process.WaitForExit()
            $task.Status = 'Código de salida ' + $process.ExitCode
            $due = Get-LatestDue $task $now
            if ($due -and $due -ge ([datetime]$task.LastRunUtc).ToUniversalTime()) { $task.LastScheduledUtc = $due.ToString('o') }
            Save-Tasks
            $process.Dispose(); $script:Running.Remove($task.Id)
        }
        if (-not $task.Enabled) { continue }
        $due = Get-LatestDue $task $now
        if ($due -and (-not $task.LastScheduledUtc -or $due -gt ([datetime]$task.LastScheduledUtc).ToUniversalTime())) { Invoke-TaskRun $task $due }
    }
}

function New-TaskObject {
    [pscustomobject]@{ Id = [guid]::NewGuid().ToString('N'); Name = ''; Script = ''; WorkingDirectory = ''; StartLocal = [datetime]::Now.AddMinutes(5).ToString('s'); Frequency = 'Días'; Interval = 1; Enabled = $true; LastScheduledUtc = $null; LastRunUtc = $null; Status = 'Pendiente'; LogPath = $null; ErrorPath = $null }
}

function Invoke-SelfTest {
    Import-Tasks
    if ($script:Tasks.Count -ne 0) { throw 'Use una carpeta de prueba vacía.' }
    $bat = Join-Path $DataPath 'test script.bat'
    [IO.File]::WriteAllText($bat, "@echo off`r`necho TaskBotBI-OK`r`necho TaskBotBI-ERROR 1>&2`r`nwhoami`r`nexit /b 7`r`n", [Text.Encoding]::ASCII)
    $task = New-TaskObject; $task.Name = 'Prueba'; $task.Script = $bat; $task.StartLocal = [datetime]::Now.AddHours(2).ToString('s')
    $script:Tasks = @($task); Save-Tasks; Invoke-TaskRun $task
    for ($i = 0; $i -lt 100 -and $script:Running.Count; $i++) { Start-Sleep -Milliseconds 100; Update-Engine }
    if ($task.Status -ne 'Código de salida 7' -or $task.LastScheduledUtc -or !(Select-String -LiteralPath $task.LogPath -SimpleMatch 'TaskBotBI-OK') -or !(Select-String -LiteralPath $task.ErrorPath -SimpleMatch 'TaskBotBI-ERROR')) { throw 'Prueba manual falló.' }
    $who = [Security.Principal.WindowsIdentity]::GetCurrent().Name
    if (!(Get-Content -LiteralPath $task.LogPath | Where-Object { $_.Trim() -ieq $who })) { throw 'Identidad de ejecución incorrecta.' }
    $task.StartLocal = [datetime]::Now.AddMinutes(-2).ToString('s'); $task.Frequency = 'Una vez'; Save-Tasks; Update-Engine
    for ($i = 0; $i -lt 100 -and $script:Running.Count; $i++) { Start-Sleep -Milliseconds 100; Update-Engine }
    if (-not $task.LastScheduledUtc -or $script:Running.Count -or $task.Status -ne 'Código de salida 7') { throw 'Prueba de ejecución programada falló.' }
    Import-Tasks; if ($script:Tasks.Count -ne 1 -or -not $script:Tasks[0].LastScheduledUtc) { throw 'Prueba de persistencia falló.' }
    Write-Output 'OK: BAT manual, BAT programado, credenciales, código de salida, stdout, stderr, persistencia.'
}

if ($SelfTest) { Invoke-SelfTest; return }

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
[Windows.Forms.Application]::EnableVisualStyles()
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$created = $false
$mutex = New-Object Threading.Mutex($true, ('Global\TaskBotBI-' + $sid), [ref]$created)
if (-not $created) { [void][Windows.Forms.MessageBox]::Show('TaskBotBI ya se está ejecutando. Revise el icono de notificación.'); $mutex.Dispose(); return }

function Show-TaskEditor($Existing) {
    $task = if ($null -eq $Existing) { New-TaskObject } else { $Existing.PSObject.Copy() }
    $editor = New-Object Windows.Forms.Form; $editor.Text = 'Configurar tarea'; $editor.Size = New-Object Drawing.Size(610, 390); $editor.StartPosition = 'CenterParent'; $editor.FormBorderStyle = 'FixedDialog'
    $fields = @{}
    $rows = @(@('Name','Nombre'),@('Script','Archivo BAT'),@('WorkingDirectory','Carpeta de trabajo'),@('StartLocal','Fecha y hora inicial'),@('Frequency','Frecuencia'),@('Interval','Repetir cada'))
    for ($i = 0; $i -lt $rows.Count; $i++) {
        $key = $rows[$i][0]; $label = New-Object Windows.Forms.Label; $label.Text = $rows[$i][1]; $label.SetBounds(14, (20 + $i * 43), 145, 24); $editor.Controls.Add($label)
        if ($key -eq 'StartLocal') { $control = New-Object Windows.Forms.DateTimePicker; $control.Format = 'Custom'; $control.CustomFormat = 'dd/MM/yyyy HH:mm'; $control.Value = [datetime]$task.StartLocal }
        elseif ($key -eq 'Frequency') { $control = New-Object Windows.Forms.ComboBox; $control.DropDownStyle = 'DropDownList'; $control.Items.AddRange(@('Una vez','Minutos','Horas','Días','Semanas')); $control.SelectedItem = $task.Frequency }
        elseif ($key -eq 'Interval') { $control = New-Object Windows.Forms.NumericUpDown; $control.Minimum = 1; $control.Maximum = 999; $control.Value = [int]$task.Interval }
        else { $control = New-Object Windows.Forms.TextBox; $control.Text = [string]$task.$key }
        $control.SetBounds(165, (18 + $i * 43), 410, 27); $fields[$key] = $control; $editor.Controls.Add($control)
    }
    $active = New-Object Windows.Forms.CheckBox; $active.Text = 'Tarea activa'; $active.Checked = $task.Enabled; $active.SetBounds(165, 277, 220, 24); $editor.Controls.Add($active)
    $save = New-Object Windows.Forms.Button; $save.Text = 'Guardar'; $save.SetBounds(390, 310, 85, 30); $save.DialogResult = 'OK'; $editor.Controls.Add($save); $editor.AcceptButton = $save
    $cancel = New-Object Windows.Forms.Button; $cancel.Text = 'Cancelar'; $cancel.SetBounds(485, 310, 85, 30); $cancel.DialogResult = 'Cancel'; $editor.Controls.Add($cancel); $editor.CancelButton = $cancel
    try {
        if ($editor.ShowDialog($script:Form) -ne 'OK') { return $null }
        $task.Name = $fields.Name.Text.Trim(); $task.Script = $fields.Script.Text.Trim(); $task.WorkingDirectory = $fields.WorkingDirectory.Text.Trim()
        $task.StartLocal = $fields.StartLocal.Value.ToString('s'); $task.Frequency = [string]$fields.Frequency.SelectedItem; $task.Interval = [int]$fields.Interval.Value; $task.Enabled = $active.Checked
        Assert-Task $task
        if ($null -ne $Existing) {
            if ($script:Running.ContainsKey($Existing.Id)) { throw 'La tarea comenzó a ejecutarse mientras se editaba. Espere a que termine.' }
            $task.LastRunUtc = $Existing.LastRunUtc; $task.Status = $Existing.Status; $task.LogPath = $Existing.LogPath; $task.ErrorPath = $Existing.ErrorPath
            $task.LastScheduledUtc = if ($Existing.StartLocal -ne $task.StartLocal -or $Existing.Frequency -ne $task.Frequency -or $Existing.Interval -ne $task.Interval) { $null } else { $Existing.LastScheduledUtc }
        }
        return $task
    } finally { $editor.Dispose() }
}

function Get-SelectedTask {
    if ($null -eq $script:Grid.CurrentRow) { throw 'Seleccione una tarea.' }
    $id = $script:Grid.CurrentRow.Tag
    $script:Tasks | Where-Object Id -eq $id | Select-Object -First 1
}

function Refresh-Grid {
    $selected = if ($script:Grid.CurrentRow) { $script:Grid.CurrentRow.Tag } else { $null }
    $script:Grid.Rows.Clear()
    foreach ($task in $script:Tasks) {
        $next = Get-NextDue $task; $nextText = if ($next) { $next.ToLocalTime().ToString('dd/MM/yyyy HH:mm') } else { '-' }
        $frequencyText = if ($task.Frequency -eq 'Una vez') { 'Una vez' } else { 'Cada ' + $task.Interval + ' ' + $task.Frequency.ToLowerInvariant() }
        $row = $script:Grid.Rows.Add($task.Name, $frequencyText, $nextText, $(if ($task.Enabled) { $task.Status } else { 'Pausada' }))
        $script:Grid.Rows[$row].Tag = $task.Id
        if ($task.Id -eq $selected) { $script:Grid.CurrentCell = $script:Grid.Rows[$row].Cells[0] }
    }
    $script:Status.Text = 'Motor activo | ' + $script:Tasks.Count + ' tareas | Sesión de Windows: ' + [Security.Principal.WindowsIdentity]::GetCurrent().Name
}

function Toggle-Startup {
    $folder = [Environment]::GetFolderPath([Environment+SpecialFolder]::Startup)
    $link = Join-Path $folder 'TaskBotBI PowerShell.lnk'
    if (Test-Path -LiteralPath $link) {
        if ([Windows.Forms.MessageBox]::Show('¿Quitar el inicio automático de esta edición?', 'TaskBotBI', 'YesNo') -eq 'Yes') { Remove-Item -LiteralPath $link }
        return
    }
    if ([Windows.Forms.MessageBox]::Show('¿Crear un acceso directo en la carpeta Inicio de su cuenta para abrir TaskBotBI al iniciar sesión?', 'TaskBotBI', 'YesNo') -ne 'Yes') { return }
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($link); $shortcut.TargetPath = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $shortcut.Arguments = '-NoProfile -File "' + $script:ScriptFile + '" -Tray'; $shortcut.WorkingDirectory = Split-Path -Parent $script:ScriptFile; $shortcut.Description = 'TaskBotBI PowerShell'; $shortcut.WindowStyle = 7; $shortcut.Save()
}

try {
    if (Test-Path ('HKLM:\SYSTEM\CurrentControlSet\Services\TaskBotBI-' + $sid)) { throw 'Desinstale primero la edición Servicio para evitar ejecutar tareas duplicadas.' }
    Import-Tasks
    $script:Form = New-Object Windows.Forms.Form; $script:Form.Text = 'TaskBotBI PowerShell'; $script:Form.Size = New-Object Drawing.Size(960, 540); $script:Form.StartPosition = 'CenterScreen'; $script:Form.Font = New-Object Drawing.Font('Segoe UI', 10)
    $script:Grid = New-Object Windows.Forms.DataGridView; $script:Grid.Dock = 'Fill'; $script:Grid.ReadOnly = $true; $script:Grid.AllowUserToAddRows = $false; $script:Grid.MultiSelect = $false; $script:Grid.RowHeadersVisible = $false; $script:Grid.SelectionMode = 'FullRowSelect'; $script:Grid.AutoSizeColumnsMode = 'Fill'
    foreach ($column in @('Tarea','Frecuencia','Próxima ejecución','Estado')) { [void]$script:Grid.Columns.Add($column,$column) }
    $script:Status = New-Object Windows.Forms.Label; $script:Status.Dock = 'Bottom'; $script:Status.Height = 30; $script:Status.TextAlign = 'MiddleLeft'
    $buttons = New-Object Windows.Forms.FlowLayoutPanel; $buttons.Dock = 'Top'; $buttons.Height = 46; $buttons.WrapContents = $false
    $commands = @(
        @('Nueva tarea', { $task = Show-TaskEditor $null; if ($task) { $script:Tasks += $task; Save-Tasks } }),
        @('Editar', { $old = Get-SelectedTask; if ($script:Running.ContainsKey($old.Id)) { throw 'La tarea está en ejecución.' }; $task = Show-TaskEditor $old; if ($task) { $script:Tasks = @($script:Tasks | ForEach-Object { if ($_.Id -eq $task.Id) { $task } else { $_ } }); Save-Tasks } }),
        @('Ejecutar ahora', { Invoke-TaskRun (Get-SelectedTask) }),
        @('Activar / pausar', { $task = Get-SelectedTask; $task.Enabled = -not $task.Enabled; Save-Tasks }),
        @('Ver registro', { $task = Get-SelectedTask; if (!$task.LogPath -or !(Test-Path -LiteralPath $task.LogPath)) { throw 'Aún no hay registro.' }; Start-Process -FilePath (Join-Path $env:WINDIR 'System32\notepad.exe') -ArgumentList ('"' + $task.LogPath + '"') }),
        @('Ver errores', { $task = Get-SelectedTask; if (!$task.ErrorPath -or !(Test-Path -LiteralPath $task.ErrorPath)) { throw 'Aún no hay registro de errores.' }; Start-Process -FilePath (Join-Path $env:WINDIR 'System32\notepad.exe') -ArgumentList ('"' + $task.ErrorPath + '"') }),
        @('Eliminar', { $task = Get-SelectedTask; if ($script:Running.ContainsKey($task.Id)) { throw 'La tarea está en ejecución.' }; if ([Windows.Forms.MessageBox]::Show('¿Eliminar la tarea?', 'TaskBotBI', 'YesNo') -eq 'Yes') { $script:Tasks = @($script:Tasks | Where-Object Id -ne $task.Id); Save-Tasks } }),
        @('Inicio automático', { Toggle-Startup })
    )
    foreach ($command in $commands) {
        $button = New-Object Windows.Forms.Button; $button.Text = $command[0]; $button.AutoSize = $true; $button.Height = 35; $button.Tag = $command[1]
        $button.Add_Click({ param($sender,$eventArgs) try { & $sender.Tag; Refresh-Grid } catch { [void][Windows.Forms.MessageBox]::Show($_.Exception.Message, 'TaskBotBI') } }); $buttons.Controls.Add($button)
    }
    $script:Form.Controls.Add($script:Grid); $script:Form.Controls.Add($script:Status); $script:Form.Controls.Add($buttons)
    $trayIcon = New-Object Windows.Forms.NotifyIcon; $trayIcon.Icon = [Drawing.SystemIcons]::Application; $trayIcon.Text = 'TaskBotBI PowerShell'; $trayIcon.Visible = $true
    $menu = New-Object Windows.Forms.ContextMenuStrip
    $open = $menu.Items.Add('Abrir TaskBotBI'); $open.Add_Click({ $script:Form.WindowState = 'Normal'; $script:Form.ShowInTaskbar = $true; $script:Form.Show(); $script:Form.Activate() })
    $exit = $menu.Items.Add('Salir'); $exit.Add_Click({ if ($script:Running.Count) { [void][Windows.Forms.MessageBox]::Show('Espere a que terminen las tareas.'); return }; $script:Exiting = $true; $script:Form.Close() })
    $trayIcon.ContextMenuStrip = $menu; $trayIcon.Add_DoubleClick({ $script:Form.WindowState = 'Normal'; $script:Form.ShowInTaskbar = $true; $script:Form.Show(); $script:Form.Activate() })
    $script:Form.Add_FormClosing({ param($sender,$eventArgs) if (!$script:Exiting -and $eventArgs.CloseReason -eq 'UserClosing') { $eventArgs.Cancel = $true; $sender.Hide() } })
    $script:Form.Add_Resize({ if ($script:Form.WindowState -eq 'Minimized') { $script:Form.Hide() } })
    if ($Tray) { $script:Form.WindowState = 'Minimized'; $script:Form.ShowInTaskbar = $false; $script:Form.Add_Shown({ $script:Form.Hide() }) }
    $timer = New-Object Windows.Forms.Timer; $timer.Interval = 2000; $timer.Add_Tick({ try { Update-Engine; Refresh-Grid } catch { $script:Status.Text = 'Error: ' + $_.Exception.Message } }); $timer.Start()
    Refresh-Grid
    if ($UiSelfTest) { Write-Output 'OK: interfaz, controles y bandeja inicializados.'; $script:Form.Dispose() }
    else { [Windows.Forms.Application]::Run($script:Form) }
} catch { if ($UiSelfTest) { throw }; [void][Windows.Forms.MessageBox]::Show($_.Exception.Message, 'TaskBotBI') }
finally { if ($timer) { $timer.Stop(); $timer.Dispose() }; if ($trayIcon) { $trayIcon.Dispose() }; $mutex.Dispose() }
