param([switch]$Restricted)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$framework = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
$refs = @('mscorlib','System','System.Core','System.Xml','System.ServiceProcess') | ForEach-Object { '/reference:' + (Join-Path $framework ($_ + '.dll')) }
$testPath = Join-Path $root ('tests\run-service-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $testPath | Out-Null
$exe = Join-Path $testPath 'ServiceTests.exe'
$sources = @('TaskModel.cs','Engine.cs','ServiceChannel.cs','WindowsService.cs') | ForEach-Object { Join-Path $root ('src\' + $_) }
& $compiler /nologo /noconfig /nostdlib+ /codepage:65001 /target:exe @refs "/out:$exe" @sources (Join-Path $root 'tests\ServiceTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Error compilando pruebas del servicio.' }
$data = Join-Path $testPath 'Data'
if ($Restricted) { & $exe $data --restricted } else { & $exe $data }
if ($LASTEXITCODE -ne 0) { throw 'Las pruebas de servicio fallaron.' }
