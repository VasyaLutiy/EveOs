# One normal mission per log. An emergency stop needs a separate manual review.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Path,[Parameter(Mandatory)][ValidateSet('Observe','Combat15','Archive45')][string]$Scenario)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$records=@(Get-Content -LiteralPath $Path -Encoding UTF8 | Where-Object {$_ -match '\S'})
$lines=@($records | ForEach-Object {
    if($_ -notmatch '^\d{4}-\d\d-\d\dT\S+Z (.+)$'){throw 'Unexpected record format'}
    $Matches[1]
})
function Find-Record([string]$pattern){
    $indices=@(for($i=0;$i -lt $lines.Count;$i++){if($lines[$i] -match $pattern){$i}})
    if($indices.Count -ne 1){throw "Expected one record: $pattern"}
    $indices[0]
}
$start=Find-Record '^order '
$end=Find-Record '^closed '
if(!($lines -match '^pilot_result ')){
    $failure=$lines | Where-Object {$_ -match '^(refused |denied |combat fault )'} | Select-Object -Last 1
    throw "No final pilot report. $failure / $($lines[$end]). Inspect the log. Do not resend."
}
$done=Find-Record '^pilot_result '
if($start -ne 0 -or $lines[0] -ne 'order pilot_mission' -or $end -ne $lines.Count-1 -or
    $done -ge $end -or $lines[$end] -notmatch '^closed Paused effects=\d+$' -or
    $lines[$done] -notmatch '^pilot_result done observation=(\d+)$'){throw 'Expected one completed mission, closed Paused'}
$lastFrame=[int]$Matches[1]
$after=$start
if($Scenario -eq 'Observe'){
    if($lines -match '^combat ' -or $lines[$end] -ne 'closed Paused effects=0'){throw 'Unexpected effect or delegation'}
}else{
    $delegate=Find-Record '^combat delegated '
    $release=Find-Record '^combat released$'
    $after=Find-Record '^combat end='
    $scope=if($Scenario -eq 'Combat15'){'False limitMs=15000'}else{'True limitMs=120000'}
    if($delegate -ge $release -or $release -ge $after -or $after -ge $done -or
        $lines[$delegate] -notmatch ("^combat delegated frame=(\d+) mwd="+$scope+'$')){throw 'Wrong scope or release order'}
    $firstFrame=[int]$Matches[1]
    $elapsed=([DateTimeOffset]::Parse($records[$release].Split(' ')[0])-[DateTimeOffset]::Parse($records[$delegate].Split(' ')[0])).TotalSeconds
    $limit=if($Scenario -eq 'Combat15'){15}else{120}
    if($elapsed -lt 0 -or $elapsed -gt $limit){throw 'Duration outside scope. Review final cycle and input timestamps manually'}
    if($lastFrame -le $firstFrame -or !($lines[0..$delegate] -match "^ok (screenshot|focus_game) observation=$firstFrame ")) {throw 'Missing initial observation'}
    if($lines[$after] -notmatch '^combat end=\S+ samples=[1-9]\d* effects=\d+$'){throw 'Missing samples'}
    if($lines[($after+1)..$done] -match '^combat '){throw 'Combat continued after release'}
    $lines[$after]
}
if($after -ge $done -or !($lines[$after..$done] -match "^ok screenshot observation=$lastFrame effects=0 frameId=$lastFrame ")){throw 'Missing final screenshot'}
"PASS $Scenario frame=$lastFrame $($lines[$end])"
