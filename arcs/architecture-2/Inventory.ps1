# Explicitly support the compiler command forms used in this workspace. Never run CMD.
[CmdletBinding()]
param([switch]$PassThru, [string]$ReportDirectory)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..')).TrimEnd('\')
function ProjectPath([string]$path) {
    $full = [IO.Path]::GetFullPath($path).TrimEnd('\')
    if ($full -eq $root) { return '.' }
    if (!$full.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)) { throw "Outside project: $path" }
    return $full.Substring($root.Length+1)
}
$files = @(Get-ChildItem -Path $root -File -Recurse -Include '*.cmd','*.csproj' |
    Where-Object { (ProjectPath $_.FullName) -notmatch '(^|\\)(bin|obj|\.git|\.codex)\\' } | Sort-Object FullName)
$rows = foreach ($file in $files) {
    $entry = ProjectPath $file.FullName
    $cwd = $file.DirectoryName
    if ($file.Extension -eq '.csproj') {
        if ($entry -ne 'src\EveOS.csproj') {throw "Review new SDK project $entry"}
        [xml]$proj = Get-Content -LiteralPath $file.FullName -Raw
        $tfm = $proj.Project.PropertyGroup.TargetFramework
        $excluded=@($proj.SelectNodes('/Project/ItemGroup/Compile[@Remove]') | ForEach-Object {
            if ($_.Remove -notmatch '^(Reflexes\\Combat|Navigation|Atlas|Flight|Simulation|EventBus)\\\*\*\\\*\.cs$') {throw "Review SDK exclusion: $($_.Remove)"}
            Join-Path $cwd ($Matches[1]+'\')
        })
        $sources = @(Get-ChildItem $cwd -Recurse -File -Filter '*.cs' |
            Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' } | ForEach-Object {
                $path=$_.FullName
                if (!($excluded | Where-Object { $path.StartsWith($_,[StringComparison]::OrdinalIgnoreCase) })) {
                    ProjectPath $path
                }
            })
        [pscustomobject]@{Entry=$entry;Line=0;WorkDir='src';Output="src\bin\Release\$tfm\EveOS.exe";Defines="SDK:$tfm";Sources=$sources;Args=@()}
        continue
    }
    $number=0
    foreach ($line in (Get-Content -LiteralPath $file.FullName)) {
        $number++
        if ($line -match '^@?cd /d "%~dp0([^"]*)"') {
            $cwd=[IO.Path]::GetFullPath($file.DirectoryName+'\'+$Matches[1])
        }
        if ($line -notmatch '/out:') {continue}
        $tail = $line -replace '^@?"(?:%WINDIR%\\Microsoft.NET\\Framework64\\v4.0.30319\\csc.exe|%CSC%)"\s+', '' -replace '\s+\|\| exit /b 1$', ''
        if ($tail -eq $line -or $tail -match '[|&><]') {throw "Unsupported command $entry $number"}
        $tail=$tail.Replace('%senior%','bin\EveOS.Senior.exe').Replace('%checkTarget%','bin\EveOS.Senior.Tests.exe').Replace('%WINDIR%',$env:WINDIR)
        $options=@([regex]::Matches($tail,'(?:[^\s"]+|"[^"]*")+') | ForEach-Object {$_.Value.Replace('"','')})
        $sources=@()
        $defs=''
        $out=''
        $arguments=foreach($arg in $options) {
            if ($arg -match '^/out:(.+)$') {
                $out=ProjectPath (Join-Path $cwd $Matches[1])
                if ($out -notlike 'bin\*.exe') {throw "Unexpected output $out"}
                $arg
            } elseif ($arg -match '^/define:(.+)$') {
                $defs=$Matches[1]
                $arg
            } elseif ($arg -match '\.cs$') {
                $pattern=if ($arg.StartsWith('%~dp0')) {Join-Path $file.DirectoryName $arg.Substring(5)} else {Join-Path $cwd $arg}
                $resolved=@(Get-ChildItem -Path $pattern -File | Sort-Object Name)
                if (!$resolved.Count) {throw "No sources for $pattern"}
                foreach ($item in $resolved) {
                    $relative=ProjectPath $item.FullName
                    $sources+=$relative
                    if ($arg.StartsWith('%~dp0')) { $relative } else { [IO.Path]::Combine([IO.Path]::GetDirectoryName($arg),$item.Name) }
                }
            } else { $arg }
        }
        if (!$sources.Count -or !$out) {throw "Incomplete target $entry $number"}
        [pscustomobject]@{Entry=$entry;Line=$number;WorkDir=(ProjectPath $cwd);Output=$out;Defines=$defs;Sources=$sources;Args=@($arguments)}
    }
}
if (!$rows) {throw 'No targets'}
if ($ReportDirectory) {
    $targets=foreach($r in $rows){
        [pscustomobject]@{Entry=$r.Entry;Line=$r.Line;WorkDir=$r.WorkDir;Output=$r.Output;Defines=$r.Defines;Count=$r.Sources.Count}
    }
    $edges=foreach ($r in $rows) {foreach ($src in $r.Sources) {
        [pscustomobject]@{Source=$src;Entry=$r.Entry;Line=$r.Line;Output=$r.Output}
    }}
    $targets | Export-Csv (Join-Path $ReportDirectory 'targets.csv') -NoTypeInformation -Encoding UTF8
    $edges | Sort-Object Source,Entry,Line | Export-Csv (Join-Path $ReportDirectory 'consumers.csv') -NoTypeInformation -Encoding UTF8
}
if ($PassThru) { $rows } else { "Targets: $($rows.Count). Unique C# files: $(($rows.Sources | Sort-Object -Unique).Count)" }
