# Compile the standalone WPF window with the local .NET Framework compiler.
[CmdletBinding()]
param([switch]$Preview,[switch]$Smoke)
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$target=Join-Path $root 'EveOS.Starter.exe'
$temp=Join-Path $root ('EveOS.Starter.'+[guid]::NewGuid().ToString('N')+'.exe')
function Test-EveStarter([string]$flag) {
    $psi=New-Object Diagnostics.ProcessStartInfo($temp,$flag)
    $psi.WorkingDirectory=$root
    $psi.UseShellExecute=$false
    $psi.CreateNoWindow=$true
    $psi.RedirectStandardOutput=$true
    $psi.RedirectStandardError=$true
    $psi.StandardOutputEncoding=[Text.Encoding]::UTF8
    $psi.StandardErrorEncoding=[Text.Encoding]::UTF8
    $job=[Diagnostics.Process]::Start($psi)
    try {
        $result=$job.StandardOutput.ReadToEndAsync()
        $errors=$job.StandardError.ReadToEndAsync()
        if(!$job.WaitForExit(20000)){$job.Kill();throw 'Starter check timed out'}
        if($job.ExitCode){throw "Starter $flag failed: $($errors.Result)"}
        $result.Result.Trim()
    } finally {$job.Dispose()}
}
try {
    & "$fx\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /warn:4 /warnaserror+ /codepage:65001 "/out:$temp" /r:System.Xaml.dll /r:System.IO.Compression.FileSystem.dll "/r:$fx\WPF\WindowsBase.dll" "/r:$fx\WPF\PresentationCore.dll" "/r:$fx\WPF\PresentationFramework.dll" "/resource:$PSScriptRoot\Starter.xaml,Starter.xaml" "$PSScriptRoot\Catalog.cs" "$PSScriptRoot\Starter.cs" "$PSScriptRoot\FlightTest.cs" "$PSScriptRoot\FlightPanel.cs"
    if($LASTEXITCODE){throw 'Starter compilation failed'}
    Test-EveStarter '--check'
    if($Preview){
        [void][IO.Directory]::CreateDirectory((Join-Path $root 'bin'))
        Test-EveStarter '--preview'
        Test-EveStarter '--compact'
    }
    if($Smoke){Test-EveStarter '--smoke'}
    if([IO.File]::Exists($target)){
        $previous=Join-Path $root 'bin\EveOS.Starter.previous'
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($previous))
        [IO.File]::Replace($temp,$target,$previous)
    }
    else{[IO.File]::Move($temp,$target)}
    "Ready: $target"
} finally {
    if([IO.File]::Exists($temp)){[IO.File]::Delete($temp)}
}
