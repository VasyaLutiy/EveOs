# Build the managed Flight executable and warm its assets, without launching the service.
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$targets=@(& (Join-Path $PSScriptRoot 'Inventory.ps1') -PassThru | Where-Object Entry -eq 'cmd_runners\flight\Run-Flight.cmd')
if ($targets.Count -ne 1 -or $targets[0].WorkDir -ne '.' -or $targets[0].Output -ne 'bin\EveOS.Flight.exe') {
    throw 'Review the Flight build entry point'
}
$target=$targets[0]
$assets=@(& (Join-Path $PSScriptRoot 'CombatAssets.ps1'))
$assets+=[pscustomobject]@{Path='assets\motion\astero-speed.csv'}
$work=Join-Path ([IO.Path]::GetTempPath()) ('EveOS-flight-build-'+[guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory $work)
[void][IO.Directory]::CreateDirectory("$work\bin")
"Scratch: $work"
foreach ($relative in ($target.Sources + $assets.Path)) {
    if ($relative -notmatch '^(src|pilot-control|assets)\\') {throw "Unexpected Flight input: $relative"}
    $path=Join-Path $work $relative
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
    Copy-Item -LiteralPath (Join-Path $root $relative) -Destination $path
}
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
Push-Location $work
try {
    $options=$target.Args
    & $csc @options
    if ($LASTEXITCODE) {throw 'Flight compilation failed'}
    # The probe shares bin with Flight so its BaseDirectory matches production.
    @'
using System.Reflection;
class Probe {
    static void Main(){
        var host=Assembly.LoadFrom("bin/EveOS.Flight.exe");
        var vision=host.GetType("EveOS.CombatVision",true);
        vision.GetMethod("WarmAssets",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,null);
        System.Activator.CreateInstance(host.GetType("EveOS.SpeedReader",true),true);
    }
}
'@ | Set-Content -LiteralPath 'Probe.cs' -Encoding ASCII
    & $csc /nologo /platform:x64 /out:bin\Probe.exe Probe.cs
    if ($LASTEXITCODE) {throw 'Probe compilation failed'}
    & .\bin\Probe.exe
    if ($LASTEXITCODE -or (Test-Path -LiteralPath 'arcs')) {throw 'Isolated warm-up failed'}
    "PASS Flight without arcs: $($target.Sources.Count) sources, $($assets.Count) assets"
} finally {Pop-Location}
