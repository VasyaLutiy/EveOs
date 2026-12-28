# Reproduce review observations using the existing isolated synthetic device.
$ErrorActionPreference="Stop"
$root=[IO.Path]::GetFullPath("$PSScriptRoot\..\..\..")
$stage=Join-Path $env:TEMP ("EveOS-review-"+[Guid]::NewGuid().ToString("N"))
$target=@(& "$PSScriptRoot\..\Inventory.ps1" -PassThru | Where-Object Entry -eq 'arcs\combat-reflexes\movement\test-execution.cmd')
if($target.Count -ne 1 -or $target[0].Defines -notmatch 'CAPTURE_ONLY' -or $target[0].Defines -notmatch 'AUTHORITY_TESTS'){throw 'Simulator only'}
$target=$target[0]
foreach($file in ($target.Sources+@('telemetry\Astero-317.json','telemetry\keyboard.json','telemetry\keyboard-kestrel.json','telemetry\overview-colours.json','pilot-control\permissions.json','pilot-control\pilot.yaml','telemetry\drone-font-13.json','assets\combat\templates\npcs.csv'))){
    $dst=Join-Path $stage $file
    [void][IO.Directory]::CreateDirectory((Split-Path $dst))
    Copy-Item -LiteralPath (Join-Path $root $file) -Destination $dst
}
[void][IO.Directory]::CreateDirectory("$stage\bin")
$insert=@'
        static int Main(string[] args)
        {
            try{
                using(var r=new Rig(true)){
                    r.mode="E";
                    Equal(r.Step(100,9165),"verify_again");
                    Equal(r.Step(200,9165,-245),"MWD_active");
                    r.lit=true;
                    Equal(r.Step(500,6766),"verify_mwd");
                    Equal(r.Step(800,6766),"module_observed");
                    string last="";
                    for(int t=1100;t<=7400;t+=300){r.permit.Pulse();last=r.Step(t,6766,null,25);}
                    Console.WriteLine("MWD after 7200 ms, cap 25%, radial missing: "+last+" / "+String.Join(",",r.events));
                    Console.WriteLine("Next tick, radial restored: "+r.Step(7700,6766,0,25));
                }
                using(var r=new Rig(false,"W")){
                    r.Step(100,30000);
                    Console.WriteLine("W only at 30 km, zero radial: "+r.Step(400,30000));
                }
                using(var r=new Rig(false,"QWE",null,30000,true)){
                    r.mode="E";r.row=230;
                    var a=new PveContact{Row=230,Name="BloodUpholder",Selected=true,Distance=10000,Radial=0};
                    var b=new PveContact{Row=249,Name=a.Name,Distance=21000,Radial=0};
                    var c=new PveContact{Row=268,Name="BloodHerald",Distance=27000,Radial=0};
                    r.group=new PveManeuver(new[]{a,b,c},b.Name,true);
                    r.Step(100,10000);
                    Console.WriteLine("Selected A, following B, same label: "+r.Step(400,10000)+" / events="+r.events.Count);
                }
                return 0;
            }catch(Exception e){Console.WriteLine(e);return 1;}
        }
        static int OriginalMain(string[] args)
'@
$file="$stage\arcs\combat-reflexes\movement\CombatExecutionTests.cs"
$src=[IO.File]::ReadAllText($file)
if(!$src.Contains('        static int Main(string[] args)')){throw 'Review entry point changed'}
[IO.File]::WriteAllText($file,$src.Replace('        static int Main(string[] args)',$insert))
$oldTemp=$env:TEMP
$oldTmp=$env:TMP
Push-Location $stage
try{
    $env:TEMP=$stage
    $env:TMP=$stage
    $options=$target.Args
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" @options
    if($LASTEXITCODE){throw 'Build failed'}
    & .\bin\CombatExecutionTests.exe
    if($LASTEXITCODE){throw 'Probe failed'}
    $direct=@(& "$PSScriptRoot\..\Inventory.ps1" -PassThru | Where-Object Entry -eq 'cmd_runners\build\build-pilot.cmd')
    if($direct.Count -ne 1){throw 'Missing pilot target'}
    foreach($file in $direct[0].Sources){
        $dst=Join-Path $stage $file
        [void][IO.Directory]::CreateDirectory((Split-Path $dst))
        Copy-Item -LiteralPath (Join-Path $root $file) -Destination $dst
    }
    @'
using System;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace EveOS {
    sealed partial class Server {
        public static void Review(){
            var session=new Session("mouse",new Demo(),true,RolePolicy.Keys(),true);
            var s=new Server("mouse",session);
            session.NoteGuardFailure("pointer_moved");
            session.Call("screenshot",new Map(),CancellationToken.None,null);
            var a=new Map{{"frame",session.DirectFrame},{"target","Blood Herald"},{"allowed","WE"},{"mwd",false}};
            Console.WriteLine("New full frame after pointer_moved: "+session.CurrentFull(session.DirectFrame)+
                " / "+Json.Encode(s.DirectCombat(a,CancellationToken.None)));
            Console.WriteLine("Plain task, scope budget (ms): "+
                MissionStage.ValidateCombat(a,"Observe only. No maneuvers.",session.DirectFrame));
            Console.WriteLine("Tagged observation tool count: "+MissionStage.Catalog(RolePolicy.Current,"[Observe] Test").Length);
        }
    }
    static class DemoReview { static void Main(){Server.Review();} }
}
'@ | Set-Content Review.cs -Encoding ASCII
    $options=$direct[0].Args | Where-Object {$_ -notmatch '^/(main|out):'}
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /main:EveOS.DemoReview /out:bin\Review.exe @options Review.cs
    if($LASTEXITCODE){throw 'Direct probe compilation failed'}
    & .\bin\Review.exe
    if($LASTEXITCODE){throw 'Direct probe failed'}
}finally{$env:TEMP=$oldTemp; $env:TMP=$oldTmp; Pop-Location}
