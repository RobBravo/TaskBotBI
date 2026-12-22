$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$framework = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
$refs = @('mscorlib','System','System.Core','System.Xml') | ForEach-Object { '/reference:' + (Join-Path $framework ($_ + '.dll')) }
$testPath = Join-Path $root ('tests\run-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $testPath | Out-Null
$exe = Join-Path $testPath 'EngineTests.exe'
& $compiler /nologo /noconfig /nostdlib+ /codepage:65001 /target:exe @refs "/out:$exe" (Join-Path $root 'src\TaskModel.cs') (Join-Path $root 'src\Engine.cs') (Join-Path $root 'tests\EngineTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Error de compilación de pruebas.' }
& $exe $testPath
if ($LASTEXITCODE -ne 0) { throw 'Las pruebas fallaron.' }
