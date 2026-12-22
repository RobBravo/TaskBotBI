$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$framework = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
$refs = @('mscorlib','System','System.Core','System.Xml') | ForEach-Object { '/reference:' + (Join-Path $framework ($_ + '.dll')) }
$testPath = Join-Path $root ('tests\run-tray-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $testPath | Out-Null
$exe = Join-Path $testPath 'TrayTests.exe'
$sources = @('TaskModel.cs','Engine.cs','TaskClient.cs','LocalTaskClient.cs') | ForEach-Object { Join-Path $root ('src\' + $_) }
& $compiler /nologo /noconfig /nostdlib+ /codepage:65001 /target:exe @refs "/out:$exe" @sources (Join-Path $root 'tests\TrayTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Error compilando pruebas de la bandeja.' }
& $exe $testPath
if ($LASTEXITCODE -ne 0) { throw 'Las pruebas de bandeja fallaron.' }
