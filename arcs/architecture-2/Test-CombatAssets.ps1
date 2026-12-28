# Run only the capture-only test harness, from a fresh deployment without arcs.
[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$BuildRoot)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$BuildRoot=(Resolve-Path -LiteralPath $BuildRoot).Path
$files=@(& (Join-Path $PSScriptRoot 'CombatAssets.ps1'))
$expected=@(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'a2-03\recognition.txt'))
$work=Join-Path ([IO.Path]::GetTempPath()) ('EveOS-assets-'+[guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory $work)
"Scratch: $work"
function Copy-ProbeFile([string]$source,[string]$destination) {
    $target=Join-Path $work $destination
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
    Copy-Item -LiteralPath (Join-Path $BuildRoot $source) -Destination $target
}
foreach ($file in $files) {
    if ((Get-FileHash -LiteralPath (Join-Path $BuildRoot $file.Path)).Hash -ne $file.SHA256) {
        throw "Wrong payload: $($file.Path)"
    }
    Copy-ProbeFile $file.Path $file.Path
}
foreach ($path in 'bin\CombatExecutionTests.exe','telemetry\Astero-317.json','telemetry\keyboard.json','telemetry\keyboard-kestrel.json','telemetry\overview-colours.json','pilot-control\pilot.yaml') {Copy-ProbeFile $path $path}
foreach ($name in 'first','clear','second','locked') {
    Copy-ProbeFile "arcs\combat-reflexes\validator\upholder-$name.png" "fixtures\upholder-$name.png"
}
foreach ($name in 'herald-motion','herald-motion-live29','upholder-motion-live43') {
    Copy-ProbeFile "arcs\combat-reflexes\movement\$name.png" "fixtures\$name.png"
}
Push-Location $work
try {
    if (Test-Path -LiteralPath 'arcs') {throw 'Unexpected research tree'}
    $observed=@(& .\bin\CombatExecutionTests.exe --assets)
    if ($LASTEXITCODE -ne 0 -or $observed.Count -ne 15 -or ($observed -join '|') -cne ($expected -join '|')) {
        throw "Recognition changed: $observed"
    }
    'PASS 12 NPC measurements and 3 movement readings without arcs'
    # Check a data-only change in the private copy. The artificial label is
    # a wiring test, not a new live NPC or a claim of recognition accuracy.
    $catalog=Join-Path $work 'assets\combat\templates\npcs.csv'
    $original=[IO.File]::ReadAllBytes($catalog)
    try {
        $text=[Text.Encoding]::UTF8.GetString($original).Replace('Blood Upholder,','Fixture Raider,')
        [IO.File]::WriteAllText($catalog,$text)
        $changed=@(& .\bin\CombatExecutionTests.exe --assets)
        $status=$LASTEXITCODE
        # Only the Overview rows are relabeled. The last three probes explicitly
        # pass their own original name to the movement reader.
        $wanted=$expected -creplace ',BloodUpholder,(?=[0-9])',',FixtureRaider,'
        if ($status -ne 0 -or ($changed -join '|') -cne ($wanted -join '|')) {
            throw "Data-only NPC profile failed: $changed"
        }
        'PASS data-only NPC profile in isolated copy'
    } finally {[IO.File]::WriteAllBytes($catalog,$original)}
    foreach ($file in $files) {
        # Only rename our private file copy. Each invocation has a new, cold cache.
        $path=Join-Path $work $file.Path
        $expectedError='combat_asset_missing: '+$file.Path.Substring('assets\combat\'.Length).Replace('\','/')
        [IO.File]::Move($path,$path+'.absent')
        try {
            $reply=@(& .\bin\CombatExecutionTests.exe --assets)
            if ($LASTEXITCODE -ne 1 -or $reply.Count -ne 1 -or $reply[0] -cne $expectedError) {
                throw "Expected $expectedError, got $reply"
            }
        } finally { [IO.File]::Move($path+'.absent',$path) }
    }
    "PASS $($files.Count) missing assets rejected at warm-up"
} finally { Pop-Location }
