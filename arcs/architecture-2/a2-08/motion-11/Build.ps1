$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..\..\..\..").Path
$exe = Join-Path $PSScriptRoot 'bin\Motion11C.exe'
New-Item -ItemType Directory -Path "$PSScriptRoot\bin" -Force | Out-Null
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror+ /optimize+ /define:LAB_OFFLINE,MOTION07 /main:EveOS.Lab.DemoServer /r:System.Web.Extensions.dll /r:System.Numerics.dll "/out:$exe" "$root\src\Core\Json.cs" "$root\src\Reflexes\Combat\CombatReflex.cs" "$PSScriptRoot\..\ar-00\Arena.cs" "$PSScriptRoot\Flight.cs" "$PSScriptRoot\Host.cs" "$PSScriptRoot\Checks.cs" "$PSScriptRoot\VirtualInput.cs" "$PSScriptRoot\ConflictChecks.cs"
if ($LASTEXITCODE) { throw 'MOTION-11 build failed' }
& $exe --tests
if ($LASTEXITCODE) { throw 'MOTION-11 tests failed' }
