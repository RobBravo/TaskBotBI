param(
    [string]$InputExe = (Join-Path $PSScriptRoot 'dist\TaskBotBI.Tray.exe'),
    [string]$OutputMsi = (Join-Path $PSScriptRoot 'dist\TaskBotBI.Tray.msi')
)

$ErrorActionPreference = 'Stop'
$inputPath = (Resolve-Path -LiteralPath $InputExe).Path
$outputPath = [IO.Path]::GetFullPath($OutputMsi)
$outputDirectory = Split-Path -Parent $outputPath
New-Item -ItemType Directory -Force $outputDirectory | Out-Null
$work = Join-Path $outputDirectory ('msi-build-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null

# Windows Installer's native API avoids the need for any external installer SDK.
if (-not ('TaskBotBI.MsiDatabase' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

namespace TaskBotBI {
    public static class MsiDatabase {
        [DllImport("msi.dll", CharSet=CharSet.Unicode)] public static extern uint MsiOpenDatabase(string path, IntPtr persist, out uint database);
        [DllImport("msi.dll", CharSet=CharSet.Unicode)] public static extern uint MsiDatabaseOpenView(uint database, string sql, out uint view);
        [DllImport("msi.dll")] public static extern uint MsiViewExecute(uint view, uint record);
        [DllImport("msi.dll")] public static extern uint MsiViewFetch(uint view, out uint record);
        [DllImport("msi.dll")] public static extern uint MsiCreateRecord(uint fields);
        [DllImport("msi.dll", CharSet=CharSet.Unicode)] public static extern uint MsiRecordSetString(uint record, uint field, string value);
        [DllImport("msi.dll", CharSet=CharSet.Unicode)] public static extern uint MsiRecordSetStream(uint record, uint field, string file);
        [DllImport("msi.dll")] public static extern uint MsiDatabaseCommit(uint database);
        [DllImport("msi.dll")] public static extern uint MsiCloseHandle(uint handle);
        [DllImport("msi.dll", CharSet=CharSet.Unicode)] public static extern uint MsiGetSummaryInformation(uint database, string path, uint updates, out uint summary);
        [DllImport("msi.dll", CharSet=CharSet.Unicode)] public static extern uint MsiSummaryInfoSetProperty(uint summary, uint property, uint dataType, int intValue, IntPtr fileTime, string stringValue);
        [DllImport("msi.dll")] public static extern uint MsiSummaryInfoPersist(uint summary);
    }
}
'@
}

function Assert-MsiResult([uint32]$Result, [string]$Operation) {
    if ($Result -ne 0) { throw "$Operation (Windows Installer error $Result)." }
}

function Invoke-MsiSql([string]$Sql, [uint32]$Record = 0) {
    [uint32]$view = 0
    Assert-MsiResult ([TaskBotBI.MsiDatabase]::MsiDatabaseOpenView($database, $Sql, [ref]$view)) "Open MSI SQL: $Sql"
    try {
        Assert-MsiResult ([TaskBotBI.MsiDatabase]::MsiViewExecute($view, $Record)) "Execute MSI SQL: $Sql"
    } finally {
        [void][TaskBotBI.MsiDatabase]::MsiCloseHandle($view)
    }
}

function Add-MsiRow([string]$Table, [string[]]$Columns, [object[]]$Values) {
    $literal = foreach ($value in $Values) {
        if ($null -eq $value) { 'NULL' }
        elseif ($value -is [string]) { "'" + $value.Replace("'", "''") + "'" }
        else { $value.ToString([Globalization.CultureInfo]::InvariantCulture) }
    }
    $names = ($Columns | ForEach-Object { '`' + $_ + '`' }) -join ', '
    Invoke-MsiSql ('INSERT INTO `{0}` ({1}) VALUES ({2})' -f $Table, $names, ($literal -join ', '))
}

$databasePath = Join-Path $work 'TaskBotBI.Tray.msi'
$cabinetPath = Join-Path $work 'payload.cab'
$productCode = '{4DC60177-F58E-4C18-9F2E-E72FEF666843}'
$upgradeCode = '{2135FAA3-C558-48CC-BD58-1C47060A6E94}'
$componentCode = '{5CE7F18F-8683-48C0-B34B-15B33F74A133}'
$shortcutCode = '{B25BE647-D923-4910-8F34-0DB457D857C3}'
$packageCode = [Guid]::NewGuid().ToString('B').ToUpperInvariant()
[uint32]$database = 0

try {
    # Cabinet member names must match the File table's primary keys.
    Copy-Item -LiteralPath $inputPath -Destination (Join-Path $work 'TrayExe')
    $directive = Join-Path $work 'payload.ddf'
    @'
.OPTION EXPLICIT
.Set CabinetNameTemplate=payload.cab
.Set DiskDirectoryTemplate=.
.Set Cabinet=on
.Set Compress=on
.Set CompressionType=MSZIP
TrayExe TrayExe
'@ | Set-Content -LiteralPath $directive -Encoding ascii
    Push-Location $work
    try {
        & "$env:WINDIR\System32\makecab.exe" /F payload.ddf | Out-Null
        if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $cabinetPath)) { throw 'No se pudo crear el gabinete MSI.' }
    } finally { Pop-Location }

    Assert-MsiResult ([TaskBotBI.MsiDatabase]::MsiOpenDatabase($databasePath, [IntPtr]3, [ref]$database)) 'Create MSI database'
    $tables = @(
        'CREATE TABLE `Property` (`Property` CHAR(72) NOT NULL, `Value` CHAR(0) NOT NULL LOCALIZABLE PRIMARY KEY `Property`)',
        'CREATE TABLE `Directory` (`Directory` CHAR(72) NOT NULL, `Directory_Parent` CHAR(72), `DefaultDir` CHAR(255) NOT NULL LOCALIZABLE PRIMARY KEY `Directory`)',
        'CREATE TABLE `Component` (`Component` CHAR(72) NOT NULL, `ComponentId` CHAR(38), `Directory_` CHAR(72) NOT NULL, `Attributes` SHORT NOT NULL, `Condition` CHAR(255), `KeyPath` CHAR(72) PRIMARY KEY `Component`)',
        'CREATE TABLE `Feature` (`Feature` CHAR(38) NOT NULL, `Feature_Parent` CHAR(38), `Title` CHAR(64) LOCALIZABLE, `Description` CHAR(255) LOCALIZABLE, `Display` SHORT, `Level` SHORT NOT NULL, `Directory_` CHAR(72), `Attributes` SHORT NOT NULL PRIMARY KEY `Feature`)',
        'CREATE TABLE `FeatureComponents` (`Feature_` CHAR(38) NOT NULL, `Component_` CHAR(72) NOT NULL PRIMARY KEY `Feature_`, `Component_`)',
        'CREATE TABLE `File` (`File` CHAR(72) NOT NULL, `Component_` CHAR(72) NOT NULL, `FileName` CHAR(255) NOT NULL LOCALIZABLE, `FileSize` LONG NOT NULL, `Version` CHAR(72), `Language` CHAR(20), `Attributes` SHORT, `Sequence` SHORT NOT NULL PRIMARY KEY `File`)',
        'CREATE TABLE `Media` (`DiskId` SHORT NOT NULL, `LastSequence` SHORT NOT NULL, `DiskPrompt` CHAR(64) LOCALIZABLE, `Cabinet` CHAR(255), `VolumeLabel` CHAR(32), `Source` CHAR(72) PRIMARY KEY `DiskId`)',
        'CREATE TABLE `Registry` (`Registry` CHAR(72) NOT NULL, `Root` SHORT NOT NULL, `Key` CHAR(255) NOT NULL LOCALIZABLE, `Name` CHAR(255) LOCALIZABLE, `Value` CHAR(0) LOCALIZABLE, `Component_` CHAR(72) NOT NULL PRIMARY KEY `Registry`)',
        'CREATE TABLE `Shortcut` (`Shortcut` CHAR(72) NOT NULL, `Directory_` CHAR(72) NOT NULL, `Name` CHAR(128) NOT NULL LOCALIZABLE, `Component_` CHAR(72) NOT NULL, `Target` CHAR(72) NOT NULL, `Arguments` CHAR(255), `Description` CHAR(255) LOCALIZABLE, `Hotkey` SHORT, `Icon_` CHAR(72), `IconIndex` SHORT, `ShowCmd` SHORT, `WkDir` CHAR(72), `DisplayResourceDLL` CHAR(255), `DisplayResourceId` SHORT, `DescriptionResourceDLL` CHAR(255), `DescriptionResourceId` SHORT PRIMARY KEY `Shortcut`)',
        'CREATE TABLE `InstallExecuteSequence` (`Action` CHAR(72) NOT NULL, `Condition` CHAR(255), `Sequence` SHORT PRIMARY KEY `Action`)',
        'CREATE TABLE `InstallUISequence` (`Action` CHAR(72) NOT NULL, `Condition` CHAR(255), `Sequence` SHORT PRIMARY KEY `Action`)',
        'CREATE TABLE `Upgrade` (`UpgradeCode` CHAR(38) NOT NULL, `VersionMin` CHAR(20), `VersionMax` CHAR(20), `Language` CHAR(255), `Attributes` LONG NOT NULL, `Remove` CHAR(255), `ActionProperty` CHAR(72) NOT NULL PRIMARY KEY `UpgradeCode`, `VersionMin`, `VersionMax`, `Language`, `Attributes`)',
        'CREATE TABLE `LaunchCondition` (`Condition` CHAR(255) NOT NULL, `Description` CHAR(255) NOT NULL LOCALIZABLE PRIMARY KEY `Condition`)'
    )
    foreach ($sql in $tables) { Invoke-MsiSql $sql }

    $properties = [ordered]@{
        ProductName = 'TaskBotBI Tray'; ProductCode = $productCode; UpgradeCode = $upgradeCode
        ProductVersion = '3.0.0'; ProductLanguage = '1033'; Manufacturer = 'TaskBotBI'
        INSTALLLEVEL = '1'; ARPNOMODIFY = '1'; ARPCOMMENTS = 'Planificador propio de tareas en la bandeja de Windows.'
        SecureCustomProperties = 'OLDTASKBOTBI;NEWTASKBOTBI'
    }
    foreach ($property in $properties.GetEnumerator()) { Add-MsiRow Property @('Property','Value') @($property.Key,$property.Value) }
    foreach ($row in @(
        @('TARGETDIR',$null,'SourceDir'), @('LocalAppDataFolder','TARGETDIR','.'),
        @('TaskBotBIDir','LocalAppDataFolder','TaskBotBI'), @('INSTALLDIR','TaskBotBIDir','TrayApp'),
        @('ProgramMenuFolder','TARGETDIR','.')
    )) { Add-MsiRow Directory @('Directory','Directory_Parent','DefaultDir') $row }
    Add-MsiRow Component @('Component','ComponentId','Directory_','Attributes','KeyPath') @('TrayApp',$componentCode,'INSTALLDIR',4,'StartupEntry')
    Add-MsiRow Component @('Component','ComponentId','Directory_','Attributes','KeyPath') @('MenuShortcut',$shortcutCode,'ProgramMenuFolder',4,'MenuRegistry')
    Add-MsiRow Feature @('Feature','Title','Description','Display','Level','Directory_','Attributes') @('MainFeature','TaskBotBI Tray','Programador de tareas',1,1,'INSTALLDIR',0)
    Add-MsiRow FeatureComponents @('Feature_','Component_') @('MainFeature','TrayApp')
    Add-MsiRow FeatureComponents @('Feature_','Component_') @('MainFeature','MenuShortcut')
    Add-MsiRow File @('File','Component_','FileName','FileSize','Attributes','Sequence') @('TrayExe','TrayApp','TASKBO~1.EXE|TaskBotBI.exe',[int](Get-Item -LiteralPath $inputPath).Length,16384,1)
    Add-MsiRow Media @('DiskId','LastSequence','Cabinet') @(1,1,'#payload.cab')
    Add-MsiRow Registry @('Registry','Root','Key','Name','Value','Component_') @('StartupEntry',1,'Software\Microsoft\Windows\CurrentVersion\Run','TaskBotBITray','"[#TrayExe]" --tray','TrayApp')
    Add-MsiRow Registry @('Registry','Root','Key','Name','Value','Component_') @('MenuRegistry',1,'Software\TaskBotBI\Tray','Installed','#1','MenuShortcut')
    Add-MsiRow Shortcut @('Shortcut','Directory_','Name','Component_','Target','Description','ShowCmd','WkDir') @('TaskBotBIShortcut','ProgramMenuFolder','TASKBO~1|TaskBotBI Tray','MenuShortcut','[#TrayExe]','Abrir TaskBotBI',1,'INSTALLDIR')
    Add-MsiRow Upgrade @('UpgradeCode','VersionMax','Attributes','ActionProperty') @($upgradeCode,'3.0.0',0,'OLDTASKBOTBI')
    Add-MsiRow Upgrade @('UpgradeCode','VersionMin','Attributes','ActionProperty') @($upgradeCode,'3.0.0',2,'NEWTASKBOTBI')
    Add-MsiRow LaunchCondition @('Condition','Description') @('NOT NEWTASKBOTBI','Ya esta instalada una version mas reciente de TaskBotBI Tray.')
    Add-MsiRow LaunchCondition @('Condition','Description') @('NOT ALLUSERS','TaskBotBI Tray se instala unicamente para el usuario actual.')

    $execute = @(
        @('FindRelatedProducts',$null,25), @('LaunchConditions',$null,100), @('ValidateProductID',$null,700),
        @('CostInitialize',$null,800), @('FileCost',$null,900), @('CostFinalize',$null,1000),
        @('InstallValidate',$null,1400), @('RemoveExistingProducts','OLDTASKBOTBI',1401),
        @('InstallInitialize',$null,1500), @('ProcessComponents',$null,1600), @('UnpublishFeatures',$null,1800),
        @('RemoveRegistryValues',$null,2600), @('RemoveShortcuts',$null,3200), @('RemoveFiles',$null,3500),
        @('RemoveFolders',$null,3600), @('InstallFiles',$null,4000), @('CreateShortcuts',$null,4500),
        @('WriteRegistryValues',$null,5000), @('RegisterUser',$null,6000), @('RegisterProduct',$null,6100),
        @('PublishFeatures',$null,6300), @('PublishProduct',$null,6400), @('InstallFinalize',$null,6600)
    )
    foreach ($row in $execute) { Add-MsiRow InstallExecuteSequence @('Action','Condition','Sequence') $row }
    foreach ($row in @(@('FindRelatedProducts',$null,25), @('LaunchConditions',$null,100), @('ValidateProductID',$null,700), @('CostInitialize',$null,800), @('FileCost',$null,900), @('CostFinalize',$null,1000), @('ExecuteAction',$null,1300))) {
        Add-MsiRow InstallUISequence @('Action','Condition','Sequence') $row
    }

    [uint32]$record = [TaskBotBI.MsiDatabase]::MsiCreateRecord(2)
    try {
        Assert-MsiResult ([TaskBotBI.MsiDatabase]::MsiRecordSetString($record, 1, 'payload.cab')) 'Set cabinet stream name'
        Assert-MsiResult ([TaskBotBI.MsiDatabase]::MsiRecordSetStream($record, 2, $cabinetPath)) 'Set cabinet stream'
        Invoke-MsiSql 'INSERT INTO `_Streams` (`Name`, `Data`) VALUES (?, ?)' $record
    } finally { [void][TaskBotBI.MsiDatabase]::MsiCloseHandle($record) }

    [uint32]$summary = 0
    Assert-MsiResult ([TaskBotBI.MsiDatabase]::MsiGetSummaryInformation($database, $null, 12, [ref]$summary)) 'Open MSI summary'
    try {
        foreach ($row in @(@(2,'Installation Database'), @(3,'TaskBotBI Tray'), @(4,'TaskBotBI'), @(5,'Installer,MSI'), @(6,'Per-user installation'), @(7,'Intel;1033'), @(9,$packageCode), @(18,'Windows Installer'))) {
            Assert-MsiResult ([TaskBotBI.MsiDatabase]::MsiSummaryInfoSetProperty($summary,$row[0],30,0,[IntPtr]::Zero,$row[1])) "Set MSI summary $($row[0])"
        }
        foreach ($row in @(@(14,200), @(15,10), @(19,2))) {
            Assert-MsiResult ([TaskBotBI.MsiDatabase]::MsiSummaryInfoSetProperty($summary,$row[0],3,$row[1],[IntPtr]::Zero,$null)) "Set MSI summary $($row[0])"
        }
        Assert-MsiResult ([TaskBotBI.MsiDatabase]::MsiSummaryInfoPersist($summary)) 'Persist MSI summary'
    } finally { [void][TaskBotBI.MsiDatabase]::MsiCloseHandle($summary) }

    Assert-MsiResult ([TaskBotBI.MsiDatabase]::MsiDatabaseCommit($database)) 'Commit MSI database'
    [void][TaskBotBI.MsiDatabase]::MsiCloseHandle($database)
    $database = 0
    Copy-Item -LiteralPath $databasePath -Destination $outputPath -Force
    $hash = (Get-FileHash -LiteralPath $outputPath -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText($outputPath + '.sha256', $hash + '  ' + [IO.Path]::GetFileName($outputPath) + "`n", [Text.Encoding]::ASCII)
    Get-Item -LiteralPath $outputPath | Select-Object Name,Length,FullName
} finally {
    if ($database) { [void][TaskBotBI.MsiDatabase]::MsiCloseHandle($database) }
    # Only remove the unique build directory created inside the requested output directory.
    $resolvedWork = (Resolve-Path -LiteralPath $work).Path
    if ([IO.Path]::GetDirectoryName($resolvedWork) -eq [IO.Path]::GetFullPath($outputDirectory) -and [IO.Path]::GetFileName($resolvedWork).StartsWith('msi-build-')) {
        Remove-Item -LiteralPath $resolvedWork -Recurse -Force
    }
}
