$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$framework = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path $framework) -or !(Test-Path $compiler)) { throw 'Se requiere .NET Framework 4.8 Developer Pack y el compilador de Windows.' }
$out = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $out | Out-Null
$refs = @('mscorlib','System','System.Core','System.Drawing','System.Windows.Forms','System.Xml','Microsoft.CSharp','System.ServiceProcess') | ForEach-Object { '/reference:' + (Join-Path $framework ($_ + '.dll')) }
$common = @('/nologo','/noconfig','/nostdlib+','/optimize+','/warn:4','/codepage:65001','/target:winexe','/platform:anycpu',('/win32manifest:' + (Join-Path $root 'src\app.manifest'))) + $refs
$sources = @('Program.cs','TaskModel.cs','Engine.cs','TaskEditor.cs','TaskClient.cs','WindowsService.cs','ServiceChannel.cs','ServiceClient.cs') | ForEach-Object { Join-Path $root ('src\' + $_) }
$app = Join-Path $out 'TaskBotBI.exe'
& $compiler @common "/out:$app" @sources
if ($LASTEXITCODE -ne 0) { throw 'La compilación de TaskBotBI falló.' }
$setup = Join-Path $out 'TaskBotBI.Setup.exe'
$admin = Join-Path $out 'TaskBotBI.Admin.exe'
& $compiler @common "/out:$admin" (Join-Path $root 'src\AdminProgram.cs') (Join-Path $root 'src\ServiceRegistration.cs')
if ($LASTEXITCODE -ne 0) { throw 'La compilación del asistente administrativo falló.' }
& $compiler @common "/out:$setup" "/resource:$app,TaskBotBI.Payload" "/resource:$admin,TaskBotBI.AdminPayload" (Join-Path $root 'src\Installer.cs') (Join-Path $root 'src\ServiceRegistration.cs') (Join-Path $root 'src\ServiceChannel.cs') (Join-Path $root 'src\TaskModel.cs') (Join-Path $root 'src\Engine.cs')
if ($LASTEXITCODE -ne 0) { throw 'La compilación del instalador falló.' }
Get-Item $app,$setup | Select-Object Name,Length,FullName
