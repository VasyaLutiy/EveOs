# Enumerate declared resources without inspecting operator state or private directories.
[CmdletBinding()]
param([string]$ReportDirectory,[switch]$RuntimeOnly,[switch]$PassThru)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..')).TrimEnd('\')
function Measure-Resource([string]$kind,[string]$consumer,[string]$relative,[string]$expected='') {
    $path=[IO.Path]::GetFullPath((Join-Path $root $relative))
    if (!$path.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)) {throw $relative}
    $status='missing'
    $digest=''
    if (Test-Path -LiteralPath $path -PathType Leaf) {
        $digest=(Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash
        $status=if($expected -and $expected -ne $digest){'mismatch'}else{'present'}
    }
    [pscustomobject]@{Kind=$kind;Consumer=$consumer;Path=$relative;Status=$status;SHA256=$digest}
}
function Read-ResourceMap {
    $base='arcs\combat-reflexes'
    foreach ($entry in (& (Join-Path $PSScriptRoot 'CombatAssets.ps1'))) {
        Measure-Resource combat $entry.Consumer $entry.Path $entry.SHA256
    }
    foreach ($p in 'keyboard.json','keyboard-kestrel.json','overview-colours.json','drone-font-13.json','Astero-317.json') {Measure-Resource runtime Mouse "telemetry\$p"}
    Measure-Resource runtime MotionRecorder 'assets\motion\astero-speed.csv'
    foreach ($p in 'permissions.json','event-bus.json','pilot.yaml') {Measure-Resource runtime Flight "pilot-control\$p"}
    foreach ($p in 'tsv','celestial.tsv','celestial.gz') {Measure-Resource package Navigator "navigator\3857798.$p"}
    $prompts=[IO.File]::ReadAllText((Join-Path $root 'src\Flight\Pilot\Prompts.cs'))
    $list=[regex]::Match($prompts,'(?s)Names\s*=\s*\{([^}]+)\}').Groups[1].Value
    if (!$list) {throw 'Review prompt declaration'}
    foreach ($m in [regex]::Matches($list,'"([^"]+)"')) {
        Measure-Resource runtime Prompts ('pilot-control\prompts\'+$m.Groups[1].Value.Replace('/','\')+'.md')
    }
    $folder=Join-Path $root 'pilot\skills'
    $policy=Get-Content -LiteralPath (Join-Path $root 'pilot-control\permissions.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $skills=@($policy.skills | Where-Object {$_ -ne 'learned'})
    $skills+=@(Get-ChildItem -LiteralPath $folder -Directory -Filter 'eve-*' | ForEach-Object Name)
    foreach ($name in ($skills | Sort-Object -Unique)) {
        if($name.Length -gt 64 -or $name -cnotmatch '^eve-[a-z0-9]+(-[a-z0-9]+)*$'){throw "Invalid pilot skill: $name"}
        Measure-Resource runtime SkillLibrary "pilot\skills\$name\SKILL.md"
    }
    if ($RuntimeOnly) {return}
    foreach ($file in 'servant-30-hud','before-panel','after-panel') {
        Measure-Resource fixture CombatExecutionTests "arcs\architecture-2\a2-08\ar-00\motion-15\$file.png"
    }
    foreach ($file in 'after-hud','after-panel') {
        Measure-Resource fixture CombatExecutionTests "arcs\architecture-2\a2-08\ar-00\motion-15b\$file.png"
    }
    foreach ($file in 'after-hud.png','before-panel.png','samples.csv') {
        Measure-Resource fixture CombatExecutionTests "arcs\architecture-2\a2-08\ar-00\motion-15c\$file"
    }
    foreach ($file in 'servant-7-panel','servant-7-hud','servant-8-panel','servant-8-hud') {
        Measure-Resource fixture CombatExecutionTests "arcs\architecture-2\a2-07\fixtures\$file.png"
    }
    foreach ($file in 'sansha-39.png','sansha-43-item.png','sansha-3321-0.jpg','sansha-3325-0.jpg','sansha-3325-1.jpg','sansha-3409-1.jpg') {
        Measure-Resource fixture CombatExecutionTests "arcs\architecture-2\a2-07\fixtures\$file"
    }
    foreach ($id in '113926','113953','114015','114034','114042','114332') {
        Measure-Resource fixture CombatExecutionTests "arcs\architecture-2\a2-07\fixtures\overview-$id.jpg"
        if($id -in '113953','114034','114332'){Measure-Resource fixture CombatExecutionTests "arcs\architecture-2\a2-07\fixtures\hud-$id.jpg"}
    }
    foreach ($name in '34-400','49-396','18-full') {Measure-Resource fixture HudTests "bin\dscan-field\$name.jpg"}
    $cal='arcs\preflight-calibration\drone-astero-317-20261221'
    Measure-Resource fixture DroneTests "$cal\calibration.json"
    $data=Get-Content (Join-Path $root "$cal\calibration.json") -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($sample in $data.samples) {
        Measure-Resource fixture DroneTests "$cal\$([IO.Path]::GetFileNameWithoutExtension($sample.file)).png"
    }
    $tests=Get-Content (Join-Path $root 'tests\DroneTests.cs') -Raw
    foreach ($m in [regex]::Matches($tests,'"(DroneReflex-[^"]+\.png)"')) {Measure-Resource fixture DroneTests ('tests\fixtures\drones\'+$m.Groups[1].Value)}
    foreach ($file in 'keep-herald-30','upholder-first','upholder-second','upholder-locked','upholder-tooltip') {
        Measure-Resource fixture CombatExecutionTests "$base\validator\$file.png"
    }
}
$rows=@(Read-ResourceMap)
if ($PassThru) {return $rows}
if ($ReportDirectory) {$rows | Export-Csv (Join-Path $ReportDirectory 'resources.csv') -NoTypeInformation -Encoding UTF8}
$rows | Group-Object Kind,Status | ForEach-Object {"$($_.Name) = $($_.Count)"}
$issues=@($rows | Where-Object Status -ne 'present')
$issues | ForEach-Object {"$($_.Status) $($_.Path)"}
if ($issues.Count) {exit 1}
