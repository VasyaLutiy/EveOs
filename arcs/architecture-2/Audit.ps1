# Read-only inventory of direct C# inputs in cmd_runners scripts and selected runtime assets.
[CmdletBinding()]
param([switch]$Details)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$missing = @()
$targets = 0
foreach ($cmd in (Get-ChildItem -LiteralPath (Join-Path $root 'cmd_runners') -Recurse -File -Filter '*.cmd' | Sort-Object Name)) {
    foreach ($line in (Get-Content -LiteralPath $cmd.FullName)) {
        if ($line -notmatch '/out:("[^"]+"|\S+)') { continue }
        $output = $Matches[1]
        $targets++
        $inputs = @([regex]::Matches($line, '(?i)(?<!\S)"?([a-z0-9_.*\\/-]+\.cs)"?(?=\s|$)') |
            ForEach-Object { $_.Groups[1].Value })
        if (!$inputs.Count) { throw "Unsupported compiler arguments in $($cmd.Name)" }
        $sources = foreach ($pattern in $inputs) {
            $paths = @(Get-ChildItem -Path (Join-Path $root $pattern) -File -ErrorAction SilentlyContinue)
            if (!$paths.Count) { $missing += "$($cmd.Name) -> $pattern" }
            foreach ($path in $paths) { $path.FullName.Substring($root.Length+1) }
        }
        '{0} -> {1} ({2} C# files)' -f $cmd.Name,$output,@($sources).Count
        if ($Details) { $sources | Sort-Object | ForEach-Object { "  $_" } }
    }
}
if (!$targets) { throw 'No compiler commands found' }
$combat = @(& (Join-Path $PSScriptRoot 'CombatAssets.ps1') | ForEach-Object { $_.Path })
$assets = $combat + @('telemetry\Astero-317.json','pilot-control\permissions.json','pilot-control\pilot.yaml','telemetry\keyboard.json','telemetry\keyboard-kestrel.json','telemetry\overview-colours.json',
    'pilot-control\event-bus.json','navigator\3857798.tsv',
    'navigator\3857798.celestial.tsv','navigator\3857798.celestial.gz')
foreach ($file in $assets) {
    if ($Details) { "  $file" }
    if (!(Test-Path -LiteralPath (Join-Path $root $file) -PathType Leaf)) { $missing += $file }
}
"Compiler commands: $targets. Asset references: $($assets.Count), including $($combat.Count) under assets/combat."
if ($missing.Count) { throw ("Missing inputs: " + ($missing -join ', ')) }
