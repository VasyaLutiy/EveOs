# Offline consistency check. Does not start Codex, EVE or the input server.
[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$elite=Join-Path $env:USERPROFILE 'EveElite'
$utf8=New-Object Text.UTF8Encoding($false,$true)
function Read-EveKnowledgeFile([string]$path){
    $text=[IO.File]::ReadAllText($path,$utf8)
    if (!$text.Trim() -or $text.Contains([char]0)){throw "Invalid document: $path"}
    $text
}
& (Join-Path $PSScriptRoot 'PilotKnowledge.ps1')
$deployed=Read-EveKnowledgeFile (Join-Path $elite 'AGENTS.md')
foreach($entry in 'Start-Astra-Mouse.cmd','Resume-Astra-Mouse.cmd'){
    $cmd=Read-EveKnowledgeFile (Join-Path $elite $entry)
    $path=[regex]::Match($cmd,'(?im)^\s*set "LAUNCHER=%~dp0([^"]+)"').Groups[1].Value
    if(!$path -or [IO.Path]::GetFullPath((Join-Path $elite $path)) -ne (Join-Path $root 'cmd_runners\pilot\Resume-Astra-Mouse.cmd')){
        throw "Different pilot workspace: $entry"
    }
}
$registry=Read-EveKnowledgeFile (Join-Path $root 'src\Flight\Pilot\Prompts.cs')
$list=[regex]::Match($registry,'(?s)Names\s*=\s*\{([^}]+)\}').Groups[1].Value
$templates=@([regex]::Matches($list,'"([^"]+)"') | ForEach-Object {$_.Groups[1].Value})
if(!$templates.Count){throw 'No prompt registry'}
foreach($key in $templates){
    $path=Join-Path $root "pilot-control\prompts\$key.md"
    if ((Get-Item -LiteralPath $path).Length -gt 65536){throw "Oversize: $key"}
    [void](Read-EveKnowledgeFile $path)
}
"OK registered templates: $($templates.Count)"
$policy=(Read-EveKnowledgeFile (Join-Path $root 'pilot-control\permissions.json')) | ConvertFrom-Json
$folder=Join-Path $root 'pilot\skills'
$declared=Read-EveKnowledgeFile (Join-Path $root 'src\Flight\Pilot\RolePolicy.cs')
$explicit=[regex]::Match($declared,'const string Bundles="([^"]+)"').Groups[1].Value.Split(' ')
if(!$explicit[0]){throw 'Review explicitly authorized skill names'}
$required=@($policy.skills | Where-Object {$_ -ne 'learned'})
$active=@{}
foreach($dir in Get-ChildItem -LiteralPath $folder -Directory){
    $name=$dir.Name
    if($name.Length -gt 64 -or $name -cnotmatch '^eve-[a-z0-9]+(-[a-z0-9]+)*$'){throw "Invalid skill name: $name"}
    $file=Get-Item -LiteralPath (Join-Path $dir.FullName 'SKILL.md')
    if(($dir.Attributes -bor $file.Attributes) -band [IO.FileAttributes]::ReparsePoint){throw "Linked skill: $name"}
    if($file.Length -gt 65536){throw "Oversize skill: $name"}
    $body=(Read-EveKnowledgeFile $file.FullName).Replace("`r`n","`n")
    if($body -cnotmatch '(?s)\A---\n(.+?)\n---\n\s*\S'){throw "Missing skill header or body: $name"}
    $head=$Matches[1]
    if($head -cnotmatch "(?m)^name:[ \t]*$name[ \t]*$" -or [regex]::Matches($head,'(?m)^name:').Count -ne 1 -or
        $head -cnotmatch '(?m)^description:[ \t]*\S'){throw "Header mismatch: $name"}
    if($required -notcontains $name -and ($explicit -contains $name -or $policy.skills -notcontains 'learned')){continue}
    $active[$name]=$body
    $revision=(Get-FileHash -LiteralPath $file.FullName).Hash
    $native=Join-Path $env:USERPROFILE ".codex\skills\$name\SKILL.md"
    if((Test-Path -LiteralPath $native) -and (Get-FileHash -LiteralPath $native).Hash -ne $revision){
        Write-Warning "Different native Codex copy of $name. Pilot source is $($file.FullName)"
    }
    "$name $($revision.Substring(0,12))"
}
foreach($name in $required){if(!$active.ContainsKey($name)){throw "Missing pilot skill: $name"}}
foreach($text in $deployed,(Read-EveKnowledgeFile (Join-Path $root 'pilot-control\prompts\senior.md'))){
    foreach($key in [regex]::Matches($text,'\beve-[a-z0-9]+(?:-[a-z0-9]+)*\b')){
        if(!$active.ContainsKey($key.Value)){throw "Unresolvable skill: $($key.Value)"}
    }
}
$owners=@($active.Keys | Where-Object {$active[$_] -match '(?m)^## Safe Spot\b'})
if($owners.Count -ne 1 -or $owners[0] -ne 'eve-flight'){throw 'Check the Safe Spot procedure owner'}
$probe=Read-EveKnowledgeFile (Join-Path $env:USERPROFILE '.codex\skills\eve-probe-drag\SKILL.md')
if(!$probe.Contains((Join-Path $root 'docs').Replace('\','/'))){throw 'Check probe skill references'}
foreach($name in 'HACKING','DSCAN','NAVIGATOR'){
    if(!(Test-Path -LiteralPath (Join-Path $root "docs\$name.md") -PathType Leaf)){throw "Missing manual $name"}
}
"OK pilot launchers, $($active.Count) active skills, command references, Safe Spot, probe manuals"
