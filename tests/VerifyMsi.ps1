param(
    [string]$MsiPath = (Join-Path $PSScriptRoot '..\dist\TaskBotBI.Tray.msi'),
    [string]$ExePath = (Join-Path $PSScriptRoot '..\dist\TaskBotBI.Tray.exe')
)
$ErrorActionPreference = 'Stop'
$msi = (Resolve-Path -LiteralPath $MsiPath).Path
$exe = (Resolve-Path -LiteralPath $ExePath).Path
$installer = New-Object -ComObject WindowsInstaller.Installer
function Call-Com($Object, [string]$Member, [string]$Kind, [object[]]$Arguments = @()) {
    $Object.GetType().InvokeMember($Member,$Kind,$null,$Object,$Arguments)
}
$database = Call-Com $installer OpenDatabase InvokeMethod @($msi,0)
function Read-MsiValue([string]$Sql) {
    $view = Call-Com $database OpenView InvokeMethod @($Sql)
    try {
        [void](Call-Com $view Execute InvokeMethod)
        $record = Call-Com $view Fetch InvokeMethod
        if ($null -eq $record) { return $null }
        Call-Com $record StringData GetProperty @(1)
    } finally { [void](Call-Com $view Close InvokeMethod) }
}
function Assert-Equal($Actual, $Expected, [string]$Description) {
    if ($Actual -ne $Expected) { throw "$Description. Esperado: $Expected. Actual: $Actual" }
    Write-Output "PASS: $Description"
}
Assert-Equal (Read-MsiValue 'SELECT `Value` FROM `Property` WHERE `Property` = ''ProductVersion''') '3.0.0' 'Version del producto'
Assert-Equal (Read-MsiValue 'SELECT `Value` FROM `Property` WHERE `Property` = ''ALLUSERS''') $null 'Paquete por usuario'
Assert-Equal (Read-MsiValue 'SELECT `DefaultDir` FROM `Directory` WHERE `Directory` = ''INSTALLDIR''') 'TrayApp' 'Directorio de la aplicacion'
Assert-Equal (Read-MsiValue 'SELECT `Directory_Parent` FROM `Directory` WHERE `Directory` = ''TaskBotBIDir''') 'LocalAppDataFolder' 'Instalacion bajo LocalAppData'
Assert-Equal (Read-MsiValue 'SELECT `Value` FROM `Registry` WHERE `Registry` = ''StartupEntry''') '"[#TrayExe]" --tray' 'Inicio automatico con argumento --tray'
Assert-Equal (Read-MsiValue 'SELECT `Name` FROM `Registry` WHERE `Registry` = ''StartupEntry''') 'TaskBotBITray' 'Nombre del registro de inicio'
Assert-Equal (Read-MsiValue 'SELECT `Root` FROM `Registry` WHERE `Registry` = ''StartupEntry''') '1' 'Registro HKCU'
Assert-Equal (Read-MsiValue 'SELECT `Target` FROM `Shortcut` WHERE `Shortcut` = ''TaskBotBIShortcut''') '[#TrayExe]' 'Acceso directo de menu Inicio'
Assert-Equal (Read-MsiValue 'SELECT `Cabinet` FROM `Media` WHERE `DiskId` = 1') '#payload.cab' 'Gabinete embebido'
Assert-Equal (Read-MsiValue 'SELECT `Name` FROM `_Tables` WHERE `Name` = ''CustomAction''') $null 'Sin acciones personalizadas'
Assert-Equal (Read-MsiValue 'SELECT `Name` FROM `_Tables` WHERE `Name` = ''ServiceInstall''') $null 'Sin registro de servicios'
$summary = Call-Com $database SummaryInformation GetProperty @(0)
Assert-Equal (Call-Com $summary Property GetProperty @(15)) 10 'Resumen comprimido y sin elevacion'

# Extract the embedded cabinet via the Windows Installer native API. No product is installed.
if (-not ('TaskBotBI.MsiExtract' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Runtime.InteropServices;
namespace TaskBotBI {
    public static class MsiExtract {
        [DllImport("msi.dll", CharSet=CharSet.Unicode)] static extern uint MsiOpenDatabase(string path, IntPtr persist, out uint database);
        [DllImport("msi.dll", CharSet=CharSet.Unicode)] static extern uint MsiDatabaseOpenView(uint database, string sql, out uint view);
        [DllImport("msi.dll")] static extern uint MsiViewExecute(uint view, uint record);
        [DllImport("msi.dll")] static extern uint MsiViewFetch(uint view, out uint record);
        [DllImport("msi.dll")] static extern uint MsiRecordReadStream(uint record, uint field, byte[] buffer, ref uint size);
        [DllImport("msi.dll")] static extern uint MsiCloseHandle(uint handle);
        static void Check(uint result) { if (result != 0) throw new InvalidOperationException("MSI error " + result); }
        public static void ReadCabinet(string input, string output) {
            uint db = 0, view = 0, record = 0;
            try {
                Check(MsiOpenDatabase(input, IntPtr.Zero, out db));
                Check(MsiDatabaseOpenView(db, "SELECT `Data` FROM `_Streams` WHERE `Name` = 'payload.cab'", out view));
                Check(MsiViewExecute(view, 0)); Check(MsiViewFetch(view, out record));
                using (var file = File.Create(output)) {
                    byte[] buffer = new byte[8192];
                    while (true) { uint length = (uint)buffer.Length; Check(MsiRecordReadStream(record, 1, buffer, ref length)); if (length == 0) break; file.Write(buffer, 0, (int)length); }
                }
            } finally { if(record != 0) MsiCloseHandle(record); if(view != 0) MsiCloseHandle(view); if(db != 0) MsiCloseHandle(db); }
        }
    }
}
'@
}
$directory = Split-Path -Parent $msi
$extract = Join-Path $directory ('msi-verify-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $extract | Out-Null
try {
    $cab = Join-Path $extract 'payload.cab'
    [TaskBotBI.MsiExtract]::ReadCabinet($msi,$cab)
    $payload = Join-Path $extract 'payload'
    New-Item -ItemType Directory $payload | Out-Null
    & "$env:WINDIR\System32\tar.exe" -xf $cab -C $payload
    if ($LASTEXITCODE -ne 0) { throw 'No se pudo extraer el gabinete MSI.' }
    Assert-Equal (Get-FileHash -LiteralPath (Join-Path $payload 'TrayExe')).Hash (Get-FileHash -LiteralPath $exe).Hash 'Binario extraido coincide con el ejecutable original'
} finally {
    $resolved = (Resolve-Path -LiteralPath $extract).Path
    if ([IO.Path]::GetDirectoryName($resolved) -eq $directory -and [IO.Path]::GetFileName($resolved).StartsWith('msi-verify-')) { Remove-Item -LiteralPath $resolved -Recurse -Force }
}
