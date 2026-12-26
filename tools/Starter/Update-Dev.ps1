# Embedded in Starter. The working directory is the installation being updated.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$env:GIT_TERMINAL_PROMPT = '0'
$env:GCM_INTERACTIVE = 'never'

function Assert-DevCheckout([string]$expected) {
    if (!(Test-Path -LiteralPath '.git') -or (git branch --show-current) -cne 'dev') {
        throw 'Откройте Starter из корня рабочей копии на ветке dev.'
    }
    $pilot = Join-Path $PWD 'bin\EveOS.DirectPilot.Profile.v4.exe'
    if (Get-Process -Name 'EveOS.DirectPilot.Profile.v4' -ErrorAction SilentlyContinue |
        Where-Object { !$_.Path -or $_.Path -eq $pilot }) {
        throw 'Завершите сессию DirectPilot и повторите обновление.'
    }
    if ($expected -and (git rev-parse HEAD) -cne $expected) { throw 'Коммит изменился во время обновления.' }
    foreach ($state in 'MERGE_HEAD','CHERRY_PICK_HEAD','REVERT_HEAD','rebase-apply','rebase-merge') {
        $path = git rev-parse --git-path $state
        if ($LASTEXITCODE -or (Test-Path -LiteralPath $path)) { throw 'Завершите текущую операцию Git.' }
    }
}

$step = '1/3  Обновление dev'
$lock = $null
try {
    Write-Output $step
    Assert-DevCheckout
    $lockPath = git rev-parse --git-path starter-update.lock
    if ($LASTEXITCODE) { throw 'Не найден каталог Git.' }
    try {
        $lock = [IO.FileStream]::new($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($lockPath),
            [IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None,1,[IO.FileOptions]::DeleteOnClose)
    } catch [IO.IOException] { throw 'Не удалось занять каталог Git. Проверьте, не идёт ли другое обновление.' }
    $remote = git config --get branch.dev.remote
    if (!$remote -or $remote -eq '.' -or $remote.StartsWith('-') -or
        (git config --get branch.dev.merge) -cne 'refs/heads/dev') {
        throw 'Для dev нужна отслеживаемая ветка dev удалённого репозитория.'
    }
    $ref = "refs/remotes/$remote/dev"
    git fetch --no-tags --no-recurse-submodules $remote "+refs/heads/dev:$ref"
    if ($LASTEXITCODE) { throw "Не удалось получить $remote/dev. Проверьте сеть и доступ Git." }
    $commit = git rev-parse --verify "$ref^{commit}"
    if ($LASTEXITCODE) { throw 'Не найден коммит dev.' }
    Assert-DevCheckout
    git merge-base --is-ancestor HEAD $commit
    if ($LASTEXITCODE) { throw "В локальной dev есть коммиты вне $remote/dev. Проверьте историю вручную." }
    git -c merge.autoStash=false merge --ff-only --no-overwrite-ignore --no-edit $commit
    if ($LASTEXITCODE) { throw 'Git не смог обновить dev. Проверьте сообщения выше и локальные изменения.' }
    $version = $commit.Substring(0,8)
    Write-Output "dev · $version"

    $step = '2/3  Сборка DirectPilot'
    Write-Output $step
    Assert-DevCheckout $commit
    & .\cmd_runners\build\build-pilot.cmd
    if ($LASTEXITCODE) { throw "Сборка завершилась с кодом $LASTEXITCODE. Инструкции не опубликованы." }

    $step = '3/3  Публикация инструкций Малой'
    Write-Output $step
    Assert-DevCheckout $commit
    & .\tools\PilotKnowledge.ps1 -Publish
    Write-Output "Готово · dev $version · DirectPilot собран, инструкции проверены."
} catch {
    [Console]::Error.WriteLine("$step · $($_.Exception.Message)")
    exit 1
} finally {
    if ($lock) { $lock.Dispose() }
}
