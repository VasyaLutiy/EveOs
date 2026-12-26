# Exercise the updater embedded in the actual GUI with local Git and a disposable EveElite.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath("$PSScriptRoot\..\..")
$assembly = [Reflection.Assembly]::LoadFile("$root\EveOS.Starter.exe")
$update = $assembly.GetType('EveOS.Starter.Catalog').GetMethod('UpdateDev',[Reflection.BindingFlags]'Static,NonPublic')
$reader = $assembly.GetType('EveOS.Starter.PilotVersion').GetMethod('Read',[Reflection.BindingFlags]'Static,NonPublic')
$fixture = Join-Path $root ('bin\update-test-' + [guid]::NewGuid().ToString('N'))
$remote = "$fixture\source"
$client = "$fixture\local dev"
$profileDir = "$fixture\profile"
$target = "$profileDir\EveElite\AGENTS.md"

function Invoke-FixtureGit {
    & git -c user.name=StarterTest -c user.email=test@example.invalid @args
    if ($LASTEXITCODE) { throw "Fixture git failed: $args" }
}
function Test-Version([string]$case,[bool]$verified,[string]$expected) {
    $result = $reader.Invoke($null,@($client))
    $flags = [Reflection.BindingFlags]'Instance,NonPublic'
    $title = $result.GetType().GetField('Title',$flags).GetValue($result)
    if ($result.GetType().GetField('Verified',$flags).GetValue($result) -ne $verified -or !$title.Contains($expected)) {
        throw "$case - $title"
    }
    Write-Output "PASS $case - $title"
}
function Test-Update([string]$case,[int]$code,[string]$expected) {
    $info = $update.Invoke($null,@($client))
    $info.EnvironmentVariables['USERPROFILE'] = $profileDir
    $job = [Diagnostics.Process]::Start($info)
    try {
        $job.StandardInput.Close()
        $out = $job.StandardOutput.ReadToEndAsync()
        $err = $job.StandardError.ReadToEndAsync()
        if (!$job.WaitForExit(60000)) { $job.Kill(); throw "Timeout: $case" }
        $text = $out.Result + $err.Result
        if ($job.ExitCode -ne $code -or !$text.Contains($expected) -or $text.Contains('#< CLIXML')) {
            throw "$case ($($job.ExitCode)): $text"
        }
        Write-Output "PASS $case"
    } finally { $job.Dispose() }
}

[void][IO.Directory]::CreateDirectory($fixture)
try {
    [void][IO.Directory]::CreateDirectory("$profileDir\EveElite")
    [IO.File]::WriteAllText($target,"<!-- EveOS generated from pilot.md + direct.md / SHA256=E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855 -->`n")
    Invoke-FixtureGit init -q -b dev $remote
    foreach ($dir in 'cmd_runners\build','tools','pilot-control\prompts') {
        [void][IO.Directory]::CreateDirectory("$remote\$dir")
    }
    Copy-Item "$root\src" $remote -Recurse
    foreach ($file in 'cmd_runners\build\build-pilot.cmd','tools\PilotKnowledge.ps1','pilot-control\prompts\pilot.md','pilot-control\direct.md','.gitattributes') {
        Copy-Item "$root\$file" "$remote\$file"
    }
    [IO.File]::WriteAllText("$remote\note",'original')
    [IO.File]::WriteAllText("$remote\version",'old')
    Invoke-FixtureGit -C $remote add .
    Invoke-FixtureGit -C $remote commit -qm 'Merge pull request #92 from test/fix'
    Invoke-FixtureGit clone -q $remote $client
    [IO.File]::WriteAllText("$remote\version",'new')
    Invoke-FixtureGit -C $remote commit -qam 'Merge pull request #95 from test/ui'
    Invoke-FixtureGit -C $client switch -qc other
    Test-Update 'wrong branch' 1 'ветке dev'
    Invoke-FixtureGit -C $client switch -q dev
    [IO.File]::WriteAllText("$client\.git\starter-update.lock",'busy')
    Test-Update 'concurrent update' 1 'другое обновление'
    Remove-Item -LiteralPath "$client\.git\starter-update.lock"
    [IO.File]::WriteAllText("$client\version",'local')
    Test-Update 'conflicting edit' 1 'Git не смог'
    if ((Get-Content "$client\version") -ne 'local' -or (Test-Path "$client\bin")) { throw 'Conflict not preserved' }
    if (Test-Path "$client\.git\starter-update.lock") { throw 'Lock left behind' }
    Invoke-FixtureGit -C $client restore version
    [IO.File]::WriteAllText("$client\note",'keep')
    Test-Version 'no EXE' $false 'не собран'
    Test-Update 'fast forward, real build and isolated publish' 0 'Published EveElite'
    if ((Get-Content "$client\note") -ne 'keep' -or (Get-Content "$client\version") -ne 'new' -or
        !(Test-Path "$client\bin\EveOS.DirectPilot.Profile.v4.exe")) { throw 'Unexpected build or checkout' }
    $exe = "$client\bin\EveOS.DirectPilot.Profile.v4.exe"
    $head = (Invoke-FixtureGit -C $client rev-parse HEAD).Substring(0,7)
    Test-Version 'code PR differs from latest UI merge' $true "dev $head  ·  код PR #92"
    [IO.File]::AppendAllText($exe,'changed')
    Test-Version 'replaced EXE' $false 'изменён'
    Remove-Item -LiteralPath "$exe.build"
    Test-Version 'missing version' $false 'неизвестна'
    [IO.File]::WriteAllText("$client\src\local.cs",'// untracked')
    Test-Update 'local sources' 0 'Локальные изменения'
    Test-Version 'no confirmation of local build' $false 'неизвестна'
    Remove-Item -LiteralPath "$client\src\local.cs"
    Test-Update 'already current' 0 'OK EveElite'
    Test-Version 'restored' $true 'PR #92'
    Add-Content $target 'local'
    Test-Update 'edited instructions' 1 'local edits'
    if ((Get-Content $target -Tail 1) -ne 'local') { throw 'Instructions overwritten' }
    Set-Content "$client\cmd_runners\build\build-pilot.cmd" '@exit /b 17' -Encoding Ascii
    Test-Update 'failed build' 1 'кодом 17'
    Invoke-FixtureGit -C $client commit -qam local
    Test-Update 'local commit ahead' 1 'коммиты вне'
} finally {
    if ((Split-Path -Parent $fixture) -eq "$root\bin" -and (Split-Path -Leaf $fixture) -match '^update-test-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $fixture -Recurse -Force
    }
}
