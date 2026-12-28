# Compiles every csc target of every .cmd, about half a minute. Runs none of them, leaves bin alone.
# A shared source with a new dependency breaks the lists nobody builds daily.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$csc="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$targets=@(& "$PSScriptRoot\Inventory.ps1" -PassThru | Where-Object Entry -like '*.cmd')
$out=Join-Path ([IO.Path]::GetTempPath()) ('EveOS-all-'+[guid]::NewGuid().ToString('N')+'.exe')
$failed=0
try {
    foreach($target in $targets){
        Push-Location (Join-Path $root $target.WorkDir)
        try {
            $options=@($target.Args | Where-Object {$_ -notlike '/out:*'})
            $said=& $csc "/out:$out" @options
            if($LASTEXITCODE){$failed++;"FAIL $($target.Entry):$($target.Line)";$said | Select-Object -First 3}
        } finally {Pop-Location}
    }
} finally {Remove-Item -LiteralPath $out -ErrorAction SilentlyContinue}
if($failed){throw "$failed of $($targets.Count) targets do not compile"}
"PASS $($targets.Count) targets compile"
