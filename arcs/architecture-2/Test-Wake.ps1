# Offline. Messages of EveOS to the pilot (#133): the rule, the words, the line to
# Codex, the arguments of the launcher. No game, no model, no Codex.
# -Record: local recordings of cmd_runners\observe, not published. "folder=2" also
# checks the number of messages.
# -Contact: folder with the crops of the flight of 28 December, not published.
# -Tabs: recordings with the tab for the gates and with Targets, not published.
# -Windows: a recording with Targets in a window of its own, not published.
# -Build: only leave bin\WakeTests.exe for tests\wake_window.py.
param([string[]]$Record=@(),[string]$Contact='',[string[]]$Tabs=@(),[string]$Windows='',[switch]$Build)
$ErrorActionPreference='Stop'
$target=@(& "$PSScriptRoot\Inventory.ps1" -PassThru | Where-Object Entry -eq 'cmd_runners\build\build-pilot.cmd')
if($target.Count -ne 1){throw 'Pilot build missing'}
$Record=@($Record | ForEach-Object {$_ -split ','} | Where-Object {$_})
if($Contact){$Record=@("contact:$((Resolve-Path -LiteralPath $Contact).ProviderPath)")+$Record}
$Record=@($Tabs | ForEach-Object {$_ -split ','} | Where-Object {$_} | ForEach-Object {"tabs:$((Resolve-Path -LiteralPath $_).ProviderPath)"})+$Record
if($Windows){$Record=@("windows:$((Resolve-Path -LiteralPath $Windows).ProviderPath)")+$Record}
Push-Location "$PSScriptRoot\..\.."
$old=$env:TEMP,$env:TMP
try {
    $options=$target[0].Args | Where-Object {$_ -notmatch '^/(main|out):'}
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /define:WAKE_TESTS,DIRECT_GUARD_TESTS,AUTHORITY_TESTS /main:EveOS.WakeTests /out:bin\WakeTests.exe @options "$PSScriptRoot\WakeTests.cs"
    if($LASTEXITCODE){throw 'Compilation failed'}
    if($Build){return}
    # The lock file of the simulator stays apart from other tests.
    $env:TEMP=$env:TMP=(New-Item -ItemType Directory -Path (Join-Path $old[0] "wake-tests-$PID")).FullName
    & .\bin\WakeTests.exe @Record
    if($LASTEXITCODE){throw 'Wake tests failed'}
} finally {
    if($env:TEMP -ne $old[0]){Remove-Item -LiteralPath $env:TEMP -Recurse -Force -ErrorAction SilentlyContinue}
    $env:TEMP,$env:TMP=$old;Pop-Location
}
