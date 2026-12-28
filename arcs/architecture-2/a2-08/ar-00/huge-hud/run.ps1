# Offline experiment. Compile the same production readers as CombatExecutionTests.
param([ValidateRange(1,100)][int]$Repeat=1,[switch]$LiveArchive,[string]$ShadowPanel,[switch]$BuildShadow,[switch]$BuildMotion,[string]$CompileTo)
$ErrorActionPreference='Stop'
$oldPath=$env:Path
Push-Location (Join-Path $PSScriptRoot '..\..\..\..\..')
try{
 $cache="$pwd\bin\motion-ocr"
 if(!(Test-Path "$cache\package\lib\net48\Tesseract.dll") -or !(Test-Path "$cache\best\eng.traineddata")){
   throw 'Prepare ../radial-ocr/run.ps1 -Fetch -ModelSet best first'
 }
 $line=(Get-Content arcs/combat-reflexes/movement/test-execution.cmd | Where-Object { $_ -match 'csc.exe' } | Select-Object -First 1)
 $arguments=[Regex]::Matches($line,'(?:[^\s"]+|"[^"]*")+')| ForEach-Object {[Environment]::ExpandEnvironmentVariables($_.Value.Replace('"',''))}
 $arguments=$arguments[1..($arguments.Length-1)] | Where-Object { $_ -notmatch '^(?:tests\\|arcs\\|/main:|/out:)' }|ForEach-Object { $_.Replace(',AUTHORITY_TESTS','').Replace(',FLIGHT_CHECKS','') }
 if($BuildShadow -or $BuildMotion){
   $arguments=$arguments | ForEach-Object { $_.Replace('/define:','/define:HUGE_SHADOW,TRIO_FIELD,') }
   # Standard and restricted missions share one capture-only reader.
   $out='bin\EveOS.HugeShadow.v12.exe'
   if($CompileTo){$out=$CompileTo}
   $arguments+=@('/define:MOTION_11D',"$PSScriptRoot\Motion11D.cs","$PSScriptRoot\..\..\ContactContinuityTests.cs")
   & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /main:EveOS.HugeShadow "/out:$out" "/r:$cache\package\lib\net48\Tesseract.dll" @arguments "$PSScriptRoot\HugeBench.cs" "$PSScriptRoot\HugeShadow.cs"
   if($LASTEXITCODE){throw 'shadow build'}
   if($CompileTo){return}
   & ".\$out" --test
   if($LASTEXITCODE){throw 'shadow test'}
   return
 }
 & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /main:EveOS.HugePanelReader /out:bin\EveOS.HugeBench.exe "/r:$cache\package\lib\net48\Tesseract.dll" @arguments "$PSScriptRoot\HugeBench.cs"
 if($LASTEXITCODE){throw 'build'}
 $env:Path="$cache\package\x64;$oldPath"
 if(!(Test-Path "$env:WINDIR\System32\vcruntime140_1.dll")){
   $vc=Get-ChildItem "$env:LOCALAPPDATA\Python\pythoncore-*-64\vcruntime140_1.dll" -ErrorAction SilentlyContinue | Where-Object { (Get-AuthenticodeSignature $_.FullName).Status -eq 'Valid' } |Select-Object -First 1
   if(!$vc){throw 'Microsoft VC++ x64 runtime missing'}
   $env:Path="$($vc.DirectoryName);$env:Path"
 }
 if($ShadowPanel){
   if($LiveArchive -or $Repeat -ne 1){throw 'Use -ShadowPanel on its own'}
   & .\bin\EveOS.HugeBench.exe $PSScriptRoot 1 0 (Resolve-Path -LiteralPath $ShadowPanel).Path
 }else{
  & .\bin\EveOS.HugeBench.exe $PSScriptRoot $Repeat ([int]$LiveArchive.IsPresent)
 }
 if($LASTEXITCODE){throw 'test'}
}finally{$env:Path=$oldPath;Pop-Location}
