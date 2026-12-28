# Compile only the inventoried C# lines, never execute launchers or live clients.
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..')).TrimEnd('\')
$targets=@(& (Join-Path $PSScriptRoot 'Inventory.ps1') -PassThru | Where-Object {$_.Line -gt 0})
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$stage=Join-Path ([IO.Path]::GetTempPath()) ('EveOS-A2-'+[guid]::NewGuid().ToString('N'))
[void](New-Item $stage -ItemType Directory)
"Scratch: $stage"
function Copy-InputFile([string]$relative) {
    $dst=[IO.Path]::GetFullPath((Join-Path $stage $relative))
    if (!$dst.StartsWith($stage+'\',[StringComparison]::OrdinalIgnoreCase)) { throw $relative }
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dst))
    Copy-Item -LiteralPath (Join-Path $root $relative) -Destination $dst
}
$base='arcs\combat-reflexes'
$data=@('telemetry\Astero-317.json','telemetry\keyboard.json','telemetry\keyboard-kestrel.json','telemetry\overview-colours.json','telemetry\drone-font-13.json',
    'pilot-control\event-bus.json','pilot-control\permissions.json','pilot-control\pilot.yaml')
$data+=@(& (Join-Path $PSScriptRoot 'CombatAssets.ps1') | ForEach-Object { $_.Path })
# Original PNGs are independent test inputs, not the runtime template source.
foreach ($pattern in @("$base\movement\*.png","$base\validator\*.png",'arcs\preflight-calibration\drone-astero-317-20261221\*.png',
    'arcs\preflight-calibration\drone-astero-317-20261221\calibration.json','tests\fixtures\drones\DroneReflex-*.png','navigator\3857798.*')) {
    $data+=@(Get-ChildItem -Path (Join-Path $root $pattern) -File | ForEach-Object {$_.FullName.Substring($root.Length+1)})
}
foreach($file in (($targets.Sources+$data) | Sort-Object -Unique)) {Copy-InputFile $file}
Push-Location $stage
try {
    $manifest=Get-ChildItem -Recurse -File | Sort-Object FullName | ForEach-Object {
        (Get-FileHash -Algorithm SHA256 -LiteralPath $_.FullName).Hash+'  '+$_.FullName.Substring($stage.Length+1)
    }
    $manifest | Set-Content 'inputs.sha256' -Encoding ASCII
    $summary=@()
    foreach ($r in $targets) {
        $id=$r.Entry+'#'+$r.Line
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName((Join-Path $stage $r.Output)))
        Push-Location (Join-Path $stage $r.WorkDir)
        try {
            $options=$r.Args
            $messages=& $csc @options
            $code=$LASTEXITCODE
        } finally { Pop-Location }
        $messages | Add-Content 'compile.log' -Encoding UTF8
        if ($code -ne 0) { "FAIL $id"; $messages | Select-Object -First 3 }
        $summary+=[pscustomobject]@{Action='compile';Name=$id;ExitCode=$code}
    }
    $failures=@($summary | Where-Object ExitCode -ne 0)
    "Compiled $($targets.Count-$failures.Count)/$($targets.Count)"
    foreach ($suite in 'Smoke','NavigatorTests','EveOS.ControlTests','HudTests','EveOS.MovementBench','CombatExecutionTests','DroneTests') {
        $exe=Join-Path $stage "bin\$suite.exe"
        if (!(Test-Path -LiteralPath $exe)) {$code=-1} else {
            $options=@()
            if ($suite -eq 'EveOS.MovementBench') {$options=@('--test')}
            $ErrorActionPreference='Continue'
            try {
                & $exe @options *> "$suite.log"
                $code=$LASTEXITCODE
            } finally { $ErrorActionPreference='Stop' }
        }
        "$suite exit $code"
        $summary+=[pscustomobject]@{Action='test';Name=$suite;ExitCode=$code}
    }
    $summary | Export-Csv 'results.csv' -NoTypeInformation -Encoding UTF8
    if (@($summary | Where-Object ExitCode -ne 0).Count) {exit 1}
} finally { Pop-Location }
