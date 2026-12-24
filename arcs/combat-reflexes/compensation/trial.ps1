$ErrorActionPreference='Stop'
$OutputEncoding=[Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding=$OutputEncoding
Set-Location $PSScriptRoot
foreach($mode in 'B','D','A','C','E'){
    $sw=[Diagnostics.Stopwatch]::StartNew()
    $inputText=Get-Content "$mode.txt" -Raw -Encoding UTF8
    $inputText | & "$env:LOCALAPPDATA\Programs\OpenAI\Codex\bin\codex.exe" exec --ignore-user-config --skip-git-repo-check --ephemeral -s read-only -m gpt-6.3-astra -c "model_reasoning_effort='low'" --disable memories -C $env:TEMP -o "$PSScriptRoot/$mode.csv" --json - | ForEach-Object {
        $row=$_|ConvertFrom-Json
        if($row.type -eq 'turn.completed'){ [pscustomobject]@{mode=$mode;ms=$sw.ElapsedMilliseconds;usage=$row.usage}|ConvertTo-Json -Depth 4 | Set-Content "$mode.json" -Encoding UTF8 }
        Write-Output "$mode $($row.type) $($row.item.type) $($row.message)"
    }
    if($LASTEXITCODE -ne 0){throw 'trial failed'}
}
