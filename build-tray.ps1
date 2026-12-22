$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$framework = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path $framework) -or !(Test-Path $compiler)) { throw 'Se requiere .NET Framework 4.8 Developer Pack y el compilador de Windows.' }
$out = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $out | Out-Null
$references = @('mscorlib','System','System.Core','System.Drawing','System.Windows.Forms','System.Xml') | ForEach-Object { '/reference:' + (Join-Path $framework ($_ + '.dll')) }
$sources = @('Program.cs','TaskModel.cs','Engine.cs','TaskEditor.cs','TaskClient.cs','LocalTaskClient.cs','TrayAssemblyInfo.cs') | ForEach-Object { Join-Path $root ('src\' + $_) }
$app = Join-Path $out 'TaskBotBI.Tray.exe'
& $compiler /nologo /noconfig /nostdlib+ /optimize+ /warn:4 /codepage:65001 /target:winexe /platform:anycpu /define:TRAY @references "/win32manifest:$(Join-Path $root 'src\app.manifest')" "/out:$app" @sources
if ($LASTEXITCODE -ne 0) { throw 'La compilación de la edición Bandeja falló.' }
Get-Item $app | Select-Object Name,Length,FullName
