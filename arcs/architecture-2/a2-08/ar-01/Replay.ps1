$ErrorActionPreference = 'Stop'
$exe = Join-Path ([IO.Path]::GetTempPath()) ("EveOS-AR01-" + [guid]::NewGuid().ToString("N") + ".exe")
try {
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror+ /define:LAB_OFFLINE /r:System.Web.Extensions.dll "/out:$exe" "$PSScriptRoot\HistoryDemo.cs"
    if ($LASTEXITCODE) { throw 'AR-01 compilation failed' }
    & $exe "$PSScriptRoot\..\ar-00\motion-10\combat.csv" "$PSScriptRoot\index.html.in" "$PSScriptRoot\index.html"
    if ($LASTEXITCODE) { throw 'AR-01 reconstruction failed' }
} finally {
    if (Test-Path -LiteralPath $exe) { Remove-Item -LiteralPath $exe }
}
