#if !ASYNC_COMBAT_TESTS || !AUTHORITY_TESTS
#error Only for the offline Demo build.
#endif
using System;
using System.Drawing;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
#if DIRECT_PILOT
    sealed class TestWire : StreamWriter {
        internal readonly ManualResetEventSlim Blocked=new ManualResetEventSlim(),Continue=new ManualResetEventSlim();
        internal string Line;
        internal bool Stall;
        internal TestWire():base(Stream.Null){}
        public override void WriteLine(string line){
            if(Stall){
                Blocked.Set();
                if(!Continue.Wait(5000))throw new IOException("blocked_pipe_timeout");
            }
            Line=line;
        }
    }
    sealed partial class Server
    {
        readonly TestWire testWire;
        internal Server(Demo device,FlightPermit permit):this("mouse",new Session("mouse",device,true,RolePolicy.Keys(),true)){
            TestPermit=permit;
            output=testWire=new TestWire();
        }
        internal void TestTransport(int frame){
            Dispatch(Json.Encode(new {jsonrpc="2.0",method="initialize",id=1,@params=new {protocolVersion="2025-06-18"}}));
            Action<int,Map> request=(id,a)=>{
                testWire.Blocked.Reset();testWire.Continue.Reset();
                Dispatch(Json.Encode(new {jsonrpc="2.0",method="tools/call",id,
                    @params=new {name="combat_reflex_async",arguments=a}}));
                if(!testWire.Blocked.Wait(2000))throw new Exception("reply not blocked");
            };
            testWire.Stall=true;
            try{
                request(2,new Map{{"op","start"},{"requestId","wire"},{"frame",frame},{"durationSec",6},
                    {"target","Blood Collector"},{"objective","band"},{"allowed","WE"},{"mwd",false}});
                var job=directJobs.Current;
                Thread.Sleep(300);
                if(TestPermit.Used || job==null)throw new Exception("worker started before reply");
                testWire.Continue.Set();
                if(!active.Wait(2000))throw new Exception("start delivery");
                var receipt=AsyncCombatTests.Meta(Json.Parse(testWire.Line).AsMap()["result"]);
                if(!SpinWait.SpinUntil(()=>(int)AsyncCombatTests.Meta(job.Read(0,false))["samples"]>=2,2500))
                    throw new Exception("no frames after delivery");
                request(3,new Map{{"op","exchange"},{"run",receipt.Str("run")},{"after",0}});
                int before=(int)AsyncCombatTests.Meta(job.Read(0,false))["samples"];
                Thread.Sleep(1250);
                var snapshot=AsyncCombatTests.Meta(job.Read(0,false));
                if((int)snapshot["samples"]<=before+4 || (int)snapshot["maxGapMs"]>400)
                    throw new Exception("blocked output stopped worker");
                var close=System.Threading.Tasks.Task.Run(()=>Stop("eof"));
                if(!SpinWait.SpinUntil(()=>job.Done,1200))throw new Exception("EOF queued behind output");
                testWire.Continue.Set();
                if(!close.Wait(2000))throw new Exception("EOF did not return");
                Console.WriteLine("PASS Direct JSON-RPC stalled accepted, blocked exchange, EOF before pipe drain");
            }finally{testWire.Continue.Set();}
        }
        internal FlightPermit TestPermit {get;set;}
        internal CombatRuns TestJobs {get{return directJobs;}}
        internal void DemoEof(){Stop("eof");}
        internal object DemoDispatch(string name,Map args){
            return DirectDispatch(name,args,CancellationToken.None,null,0);
        }
        CombatRun DemoCombat(Map request,Map order,int ms){
            return new CombatRun(request,ms,false,r=>{
                lock(deviceGate){
                    session.InvalidateScanSource();
                    return AsyncCombatTests.Meta(DirectMission(TestPermit,"direct",order,
                        CancellationToken.None,new CombatFeed(this),r));
                }
            });
        }
    }
#endif
    sealed partial class AsyncCombatTests : IDisposable
    {
        internal static Func<string,string,Map> Synthetic;
        internal static Map Meta(object result){
            var raw=Json.Parse(Json.Encode(result)).AsMap();
            return Json.Parse((string)raw.Items("content",16)[0].AsMap()["text"]).AsMap();
        }
        static void Verify(bool ok,string reason){
            if(!ok)throw new Exception(reason);
        }
        readonly Demo panel=new Demo{Width=1920,Height=1008,TestDpi=120};
        readonly InputAuthority owner=new InputAuthority(5000);
        readonly FlightPermit permit;
        readonly CombatRuns jobs;
        readonly int frame;
        readonly List<int> keys=new List<int>();
        readonly ManualResetEventSlim clicked=new ManualResetEventSlim(),resume=new ManualResetEventSlim();
        readonly bool pauseClick;
        volatile string mode="W";
        string run;
#if DIRECT_PILOT
        readonly Server server;
        const string Host="Direct";
        Map Call(Map args,string name="combat_reflex_async"){return Meta(server.DemoDispatch(name,args));}
#else
        int calls;
        readonly MissionStage stage;
        const string Host="Flight";
        Map Call(Map args,string name="combat_reflex_async"){
            return MissionStage.UnwrapMission(stage.Invoke("call"+(++calls),"eveos_"+name,args));
        }
#endif
        AsyncCombatTests(bool prepareW=false,bool huge=false){
            pauseClick=prepareW;
            if(prepareW)mode="E";
            panel.AfterEffect=(kind,code)=>{
                if(kind=="key.down"){keys.Add(code);mode=((char)code).ToString();}
            };
            if(huge){
                panel.TestBoard=new Bitmap(1920,1008);
                using(var g=Graphics.FromImage(panel.TestBoard))
                using(var ship=new Bitmap("arcs/architecture-2/a2-08/ar-00/huge-hud/samples/G-hud.png"))
                    g.DrawImage(ship,620,602,640,406);
                using(var full=panel.Capture())
                    Verify(ShipHud.Read(full,HudProfile.Load(),960,907,120).Huge!=null,"bad Huge fixture");
            }
            Synthetic=(id,target)=>new Map{
                {"frame",new Map{{"op","frame"},{"run",id},{"ship","317"},{"selection",1},{"revision",1},
                    {"target",target},{"validation","shadow_match"},{"distance",26000},{"radial",prepareW?600:0},
                    {"mode",mode},{"modeTarget",target},{"modeRange",30000}}},
                {"mwd","inactive"},{"cap",90},{"row",230}};
            permit=new FlightPermit(owner,t=>owner.Grant("demo",1,"demo",t,panel),line=>{
                if(pauseClick && line.Contains(" result=selected_W ")){
                    clicked.Set();resume.Wait(1500);
                }
            });
#if DIRECT_PILOT
            server=new Server(panel,permit);
            jobs=server.TestJobs;
            frame=(int)Call(new Map(),"screenshot")["frameId"];
#else
            Verify(permit.Claim(true),"claim");
            stage=permit.OpenMission("turn",new PanelLink{Live=permit,MissionOrder="Demo"});
            stage.Invoke("window","eveos_get_window",new Map());
            stage.Invoke("frame","eveos_screenshot",new Map());
            frame=stage.Frame;jobs=stage.Jobs;
#endif
        }
        Map Start(int seconds=5,bool deliver=true){
            var args=new Map{{"op","start"},{"requestId","test"},{"frame",frame},{"durationSec",seconds},
                {"target","Blood Collector"},{"objective","band"},{"allowed","WE"},{"mwd",false}};
            Verify(Call(new Map(args){{"other",1}}).Str("status")=="rejected","unknown field");
            var bad=new Map(args);bad["frame"]=frame+1;
            Verify(Call(bad).Str("status")=="rejected","bad FULL");
            bad=new Map(args);bad["mwd"]=true;
            Verify(Call(bad).Str("status")=="rejected","MWD");
            var watch=Stopwatch.StartNew();
            var receipt=Call(args);
            long latency=watch.ElapsedMilliseconds;
            Verify(receipt.Get("state") as string=="accepted",Json.Encode(receipt));
            run=receipt.Str("run");
            Verify(Call(args).Str("run")==run,"repeat");
            args["durationSec"]=seconds+1;
            Verify(Call(args).Str("reason")=="request_conflict","conflict");
            Verify(Read().Str("state")=="starting" && owner.Effects==0,"delivery gate");
            if(deliver)jobs.Delivered();
            Console.WriteLine(Host+" acceptedMs="+latency);
            return receipt;
        }
        Map Read(int after=0){return Call(new Map{{"op","exchange"},{"run",run},{"after",after}});}
        Map Change(Map state,string request="keep",int rev=1){
            return Call(new Map{{"op","exchange"},{"run",run},{"requestId",request},
                {"ifRevision",rev},{"targetEpoch",1},{"basedOnFrame",state["frameSeq"]},
                {"change",new Map{{"objective","keep"},{"allowed","E"}}}});
        }
        Map Wait(Func<Map,bool> ready){
            var watch=Stopwatch.StartNew();
            for(;;){
                var sample=Read();
                if(ready(sample))return sample;
                Verify(sample.Str("state")!="stopped" && watch.ElapsedMilliseconds<4200,"wait "+Json.Encode(sample));
                Thread.Sleep(50);
            }
        }
        Map End(){
            Call(new Map{{"op","stop"},{"run",run}});
            jobs.Current.Join();
            var last=Read();
            Verify(last.Str("state")=="stopped" && !panel.Held(69) && !panel.Held(87) && !panel.Held(1),"release");
            return last;
        }
        public void Dispose(){
            resume.Set();
            jobs.Close("dispose");
#if !DIRECT_PILOT
            stage.Dispose();
#endif
            permit.End();owner.Dispose();Synthetic=null;
            if(panel.TestBoard!=null)panel.TestBoard.Dispose();
            clicked.Dispose();resume.Dispose();
        }
        static void Protocol(){
            var r=new CombatRun(new Map{{"requestId","demo"}},10000,true,x=>new Map());
            for(int i=1;i<=75;i++)r.Publish(i,i,new {index=i},i.ToString());
            var first=Meta(r.Read(0));
            Verify((int)first["lost"]==11 && first.Items("events",64).Length==64 &&
                (int)Meta(r.Read(75))["through"]==75 && (int)Meta(r.Read(2))["lost"]==9,"history");
            Verify(Meta(r.Read(76)).Str("reason")=="future_cursor","future");
            r.Stop("abandoned");
            Verify(r.Done,"no delivery");
            bool sent=false;
            var active=new CombatRun(new Map{{"requestId","ttl"}},25,false,x=>new Map());
            try{active.Admit(active.Now-501,()=>sent=true);}catch(OperationCanceledException){}
            Thread.Sleep(30);
            try{active.Admit(active.Now,()=>sent=true);}catch(OperationCanceledException){}
            active.Delivered();
            Verify(!sent && active.Done && Meta(active.Read(0)).Str("reason")=="expired","source age and deadline");
        }
        static void Trials(bool longPause){
            Protocol();
#if DIRECT_PILOT
            using(var t=new AsyncCombatTests())t.server.TestTransport(t.frame);
#endif
            using(var t=new AsyncCombatTests()){
                t.Start(5,false);t.jobs.Close("reply_failed");t.jobs.Delivered();
                Verify(t.owner.Effects==0 && t.Read().Str("reason")=="reply_failed","no lost acceptance");
            }
            using(var t=new AsyncCombatTests()){
                t.Start(longPause?55:6);
                var first=t.Wait(s=>(int)s["samples"]>=2);
                Verify(t.Call(new Map(),"focus_game").Str("reason")=="combat_busy","focus blocked");
                Verify(t.Call(new Map(),"screenshot").Str("reason")=="combat_busy","capture blocked");
                Verify(t.Call(new Map(),"click").Str("reason")=="combat_busy","input blocked");
                Verify(t.Call(new Map{{"op","stop"},{"run","other"}}).Str("reason")=="wrong_run","wrong run");
                foreach(int pause in longPause?new[]{5000,10000,31233}:new[]{1250}){
                    var until=Stopwatch.StartNew();
                    while(until.ElapsedMilliseconds<pause){
#if !DIRECT_PILOT
                        t.permit.Pulse();
#endif
                        Thread.Sleep((int)Math.Max(1,Math.Min(500,pause-until.ElapsedMilliseconds)));
                    }
                    var sw=Stopwatch.StartNew();
                    var last=t.Read((int)first["through"]);
                    Console.WriteLine(Host+" pause="+pause+" readMs="+sw.ElapsedMilliseconds+" frames="+last["samples"]+" maxGapMs="+last["maxGapMs"]);
                    Verify(last.Str("state")=="running" && (int)last["samples"]>(int)first["samples"]+3 &&
                        (int)last["maxGapMs"]<=400,"blocked during pause "+Json.Encode(last));
                    if(pause>10000)Verify(t.Change(first).Str("reason")=="stale_basis","stale model frame");
                    first=last;
                }
                Verify(t.Change(first,"wrong",2).Str("reason")=="wrong_revision","wrong version");
                Verify(t.Change(first).Str("state")=="queued" && t.Change(first).Str("state")=="queued","keep once");
                // The next frame can already say "maintain" before Flight polls.
                // Require the actual transition from this revision in the exchange history.
                t.Wait(s=>(int)s["revision"]==2 && s.Items("events",64).Select(e=>e.AsMap()).Any(e=>
                    (int)e["revision"]==2 && e.Str("kind")=="observation" &&
                    e["data"].AsMap().Str("decision")=="confirmed" && e["data"].AsMap().Str("mode")=="E"));
                var end=t.End();
                Verify(t.keys.SequenceEqual(new[]{69}) && (int)end["result"].AsMap()["rangeStats"].AsMap()["confirmedE"]==1,
                    "one confirmed E "+Json.Encode(end));
                Console.WriteLine("PASS "+Host+" same run, revision 2, one confirmed E");
            }
            foreach(string action in new[]{"change","stop","takeover","focus","close"}){
                using(var t=new AsyncCombatTests(true)){
                    t.Start();
                    Verify(t.clicked.Wait(3500),"click "+Json.Encode(t.Read()));
                    var s=t.Read();
                    if(action=="change")Verify(t.Change(s).Str("state")=="queued","pending change");
                    if(action=="stop")t.Call(new Map{{"op","stop"},{"run",t.run}});
                    if(action=="takeover")t.permit.Stop(true);
                    if(action=="focus")t.panel.InBackground=true;
                    if(action=="close"){
                        var close=System.Threading.Tasks.Task.Run(()=>{
#if DIRECT_PILOT
                            t.server.DemoEof();
#else
                            t.stage.Dispose();
#endif
                        });
                        Verify(SpinWait.SpinUntil(()=>t.jobs.Current.Stopping,500),"close did not revoke");
                        t.resume.Set();
                        Verify(close.Wait(2500),"close deadlock");
                    }
                    t.resume.Set();
                    if(action=="change")t.Wait(m=>(int)m["revision"]==2 && (int)m["samples"]>=5);
                    else t.jobs.Current.Join();
                    var end=t.End();
                    Verify(t.keys.Count==0 && (action!="focus" || end.Str("reason")=="focus_lost" ||
                        end.Str("reason")=="focus_paused"),"old W "+Json.Encode(end));
                    Console.WriteLine("PASS "+Host+" "+action+" after click, no old W");
                }
            }
            using(var t=new AsyncCombatTests()){
                t.Start(1);
                t.jobs.Current.Join();
                var last=t.Read();
                Verify(t.owner.Effects==0 && (int)last["samples"]>1 && (int)last["elapsedMs"]<1600 &&
                    (int)last["elapsedMs"]>=950,"bad deadline "+Json.Encode(last));
                Verify(t.Call(new Map(),"click").Str("reason")!="combat_busy","not released");
                Console.WriteLine("PASS "+Host+" expiry, new source required");
            }
            using(var t=new AsyncCombatTests(false,true)){
                t.Start();t.jobs.Current.Join();
                var end=t.Read();
                Verify(end.Str("reason")==ShipHud.HugeReason && t.owner.Effects==0,"Huge "+Json.Encode(end));
                Console.WriteLine("PASS "+Host+" Huge blocked");
            }
        }
        static int Main(string[] args){
            var temp=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"AsyncCombat-"+Guid.NewGuid().ToString("N")));
            foreach(var key in new[]{"TEMP","TMP","LOCALAPPDATA"})Environment.SetEnvironmentVariable(key,temp.FullName);
            try{
#if COMBAT_READINESS
                Readiness(args);
#else
                Trials(args.Contains("--long"));
#endif
                return 0;
            }
            catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
