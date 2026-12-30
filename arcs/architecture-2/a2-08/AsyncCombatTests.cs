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
        internal static volatile Func<string,string,Map> Synthetic;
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
            var reply=stage.Invoke("call"+(++calls),"eveos_"+name,args);
            var block=Json.Parse(Json.Encode(reply)).AsMap().Items("contentItems",64)[0].AsMap();
            return Json.Parse((string)block["text"]).AsMap();
        }
#endif
        AsyncCombatTests(bool prepareW=false,bool huge=false){
            pauseClick=prepareW;
            if(prepareW)mode="E";
            panel.AfterEffect=(kind,code)=>{
                if(kind=="key.down"){keys.Add(code);if(code==69 || code==87)mode=((char)code).ToString();}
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
        Map Start(int seconds=5,bool deliver=true,bool track=false){
            var args=new Map{{"op","start"},{"requestId","test"},{"frame",frame},{"durationSec",seconds},
                {"target","Blood Collector"},{"objective","band"},{"allowed","WE"},{"mwd",false}};
            if(track)args.Remove("target");
            Verify(Call(new Map(args){{"other",1}}).Str("status")=="rejected","unknown field");
            var bad=new Map(args);bad["frame"]=frame+1;
            if(!track)Verify(Call(bad).Str("status")=="rejected","bad FULL");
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
            var direct=Json.Parse(Json.Encode(MissionStage.AsyncTool("combat_reflex_async",null))).AsMap()["description"] as string;
            var trial=Json.Parse(Json.Encode(MissionStage.AsyncTool("combat_reflex_async","[Combat120] direct"))).AsMap()["description"] as string;
            var flight=Json.Parse(Json.Encode(MissionStage.AsyncTool("eveos_combat_reflex_async",null))).AsMap()["description"] as string;
            Verify(direct.Contains("explicit operator request") && direct.Contains("omit target") &&
                direct.Contains("trackingOnly=true") && direct.Contains("only exchange or stop") &&
                !direct.Contains("Never during observation-only tasks") && !trial.Contains("omit target") &&
                flight.Contains("Never during observation-only tasks"),"timing scope in MCP catalog");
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
        // Compare fresh OCR against both #54 archives. The historical numeric
        // stream remains a separate check of timing, without the new readings.
        static void Replay54(string dir){
            var vision=new CombatVision("Blood Herald","demo",line=>{},true);
            var tracker=new TargetSelector();
            var pixels=new TargetSelector();
            int count=0,stable=0,radials=0,confirmed=0,added=0;
            bool group=false;
            int selected=0,ranges=0,missing=0,ambiguous=0;
            foreach(var line in File.ReadLines(Path.Combine(dir,"samples.jsonl"))){
                var sample=Json.Parse(line).AsMap();
                if(sample.Get("panel")==null)continue;
                string suffix=((int)sample["slot"]).ToString("D4")+".png";
                var motion=sample["motion"].AsMap();
                OverviewContact[] measured;
                using(var frame=new Bitmap(1920,1008))
                using(var panel=new Bitmap(Path.Combine(dir,"panel-"+suffix)))
                using(var ship=new Bitmap(Path.Combine(dir,"ship-"+suffix))){
                    using(var g=Graphics.FromImage(frame)){
                        g.DrawImage(panel,new Rectangle(1376,0,544,610),0,0,544,610,GraphicsUnit.Pixel);
                        g.DrawImage(ship,new Rectangle(620,602,640,406),0,0,640,406,GraphicsUnit.Pixel);
                    }
                    if(count==0)group=Equals(sample["panel"].AsMap()["shadow"].AsMap()["rows"],3);
                    if(group){
                        int slot=(int)sample["slot"];
                        Verify(vision.Read(frame)==null && vision.Reason==ShipHud.HugeReason,"input guard "+suffix);
                        measured=vision.HugeSample.Contacts;
                        var proof=vision.HugeSample.Evidence;
                        Verify(!proof.CaptionRow.HasValue,"do not bind same-name peers "+suffix);
                        if(slot==165)Verify(proof.SelectedM==6987 && vision.HugeSample.RangeKm==25,"separate item and setpoint");
                        var choice=pixels.Observe(measured,(int)sample["atMs"],(int)sample["panel"].AsMap()["ageMs"]);
                        count++;
                        if(vision.HugeLayout==null){
                            Verify(slot==120 && !choice.Stable && choice.Choice==null,"layout gap");
                            missing++;
                            continue;
                        }
                        Verify(measured.Length==3 && choice.Contacts.Length==3,"group geometry "+suffix);
                        var ids=choice.Candidates.Where(x=>x.Ref.HasValue).Select(x=>x.Ref).ToArray();
                        Verify(ids.Length==ids.Distinct().Count(),"duplicate contact "+suffix);
                        var marked=measured.SingleOrDefault(x=>x.Selected);
                        if(marked!=null){
                            selected++;
                            if(marked.Distance.HasValue)ranges++;
                        }
                        if(choice.Stable){
                            Verify(choice.ChoiceRef.HasValue,"missing track "+suffix);
                            confirmed++;
                        }
                        if(choice.Reason=="ambiguous"){
                            Verify(!choice.Stable && choice.Choice==null,"ambiguous choice "+suffix);
                            ambiguous++;
                        }
                        if(slot==42)Verify(marked.Distance==17000 && choice.Choice.Contact.Distance==13000 &&
                            choice.SelectedRef.HasValue && choice.SelectedRef!=choice.ChoiceRef,"highlight differs from recommendation");
                        if(slot==165)Verify(marked.Distance==8174 && measured.Min(x=>x.Distance)==7752 &&
                            choice.SelectedRef==null && choice.Choice==null,"close peers");
                        if(slot==290)Verify(marked.Distance==12000,"late highlight");
                        continue;
                    }
                    Verify(vision.Read(frame)==null && vision.Reason==ShipHud.HugeReason &&
                        vision.HugeLayout!=null && vision.HugeLayout.Row==229 &&
                        Equals(vision.HugeLayout.Left,motion["velocityColumnsDx"]),"geometry "+suffix);
                    var reading=vision.HugeSample;
                    measured=reading.Contacts;
                    Verify(measured!=null && reading.ColumnShift==vision.HugeLayout.Left && Equals(reading.Mode,motion.Get("mode")) &&
                        Equals(reading.RangeKm,motion.Get("setpointKm")) && Equals(reading.SelectedKm,motion.Get("selectedKm")),
                        "HUD or layout "+suffix);
                }
                var saved=sample["panel"].AsMap();
                var shadow=saved["shadow"].AsMap();
                var rows=((object[])shadow["candidates"]).Concat((object[])shadow["skipped"])
                    .Select(item=>item.AsMap()).Select(row=>new OverviewContact{Row=(int)row["row"],Selected=(bool)row["selected"],
                    Icon=(NpcIcon)Enum.Parse(typeof(NpcIcon),row.Str("icon")),
                    Bracket=(IncomingAggression)Enum.Parse(typeof(IncomingAggression),row.Str("observed")),
                    Distance=(int?)row.Get("distanceM"),Velocity=(int?)row.Get("velocityMps"),Radial=(int?)row.Get("radialMps")}).ToArray();
                Verify(measured.Length==rows.Length,"row count "+suffix);
                foreach(var old in rows){
                    var current=measured.Single(x=>x.Row==old.Row);
                    Verify(current.Icon==old.Icon && current.Bracket==old.Bracket &&
                        current.Selected==old.Selected && current.Distance==old.Distance &&
                        (!old.Radial.HasValue || current.Radial==old.Radial) &&
                        (!old.Velocity.HasValue || current.Velocity==old.Velocity),"OCR regression "+suffix);
                    if(current.Radial.HasValue && current.Distance.HasValue){
                        radials++;
                        if(!old.Radial.HasValue){
                            Verify(current.Radial<=-1000 && current.Radial>=-2000,"lost sign or separator "+suffix);
                            added++;
                        }
                    }
                }
                if(pixels.Observe(measured,(int)sample["atMs"],(int)saved["ageMs"]).Stable)confirmed++;
                var d=tracker.Observe(rows,(int)sample["atMs"],(int)saved["ageMs"]);
                Verify(d.Stable==(bool)shadow["decision"].AsMap()["stable"],"timing "+suffix);
                count++;
                if(d.Stable)stable++;
            }
            if(group){
                string totals=String.Join("/",count,missing,selected,ranges,confirmed,ambiguous);
                // Reader v9 had 120/1/108/100/58/14. Frame 120 has a lit heading.
                Verify(totals=="120/0/109/106/81/5","group frames/gaps/selected/ranges/stable/ambiguous "+totals);
                Console.WriteLine("PASS "+Host+" #54 group "+totals);
                return;
            }
            Verify(count==120 && stable==108 && radials==118 && confirmed==110 && added==1 ||
                count==67 && stable==59 && radials==67 && confirmed==62 && added==35,
                "incomplete #54 replay "+count+"/"+stable+"/"+radials+"/"+confirmed+"/"+added);
            Console.WriteLine("PASS "+Host+" #54 geometry="+count+" stable (numeric replay)="+stable+" OCR stable="+confirmed+" radial="+radials);
        }
        static void HugeGeometry(){
            const string root="arcs/architecture-2/a2-08/ar-00/huge-hud/samples/";
            var vision=new CombatVision("Blood Herald","demo",line=>{},true);
            using(var frame=new Bitmap(1920,1008))
            using(var panel=new Bitmap(root+"G-panel.png"))
            using(var ship=new Bitmap(root+"G-hud.png"))
            using(var g=Graphics.FromImage(frame)){
                g.DrawImage(ship,620,602,640,406);
                g.DrawImage(panel,new Rectangle(1376,0,panel.Width,panel.Height),0,0,panel.Width,panel.Height,GraphicsUnit.Pixel);
                // The cut ends in the middle of the window, which goes on below.
                using(var free=panel.Clone(new Rectangle(0,218,panel.Width,1),panel.PixelFormat))
                    for(int y=panel.Height;y<610;y++)g.DrawImageUnscaled(free,1376,y);
                Verify(vision.Read(frame)==null && vision.Reason==ShipHud.HugeReason &&
                    vision.HugeLayout!=null && vision.HugeLayout.Row==229 && vision.HugeLayout.Left==0,
                    "Huge headings before input guard");
                g.FillRectangle(Brushes.Black,1376,204,544,12);
                Verify(vision.Read(frame)==null && vision.Reason==ShipHud.HugeReason &&
                    vision.HugeLayout==null,"no stale layout");
            }
            using(var native=new Bitmap(2400,1261)){
                using(var g=Graphics.FromImage(native))g.Clear(Color.White);
                using(var fast=CombatRegions.ScaleCombat(native))
                    Verify(fast.GetPixel(1550,204).G==255,"fast capture lost headings");
            }
            Console.WriteLine("PASS "+Host+" Huge row 229, missing headings, no command");
        }
        static void ContactTiming(){
            var tracker=new TargetSelector();
            var rows=new[]{new OverviewContact{Row=229,Distance=30000,Velocity=0,Radial=0,
                Icon=NpcIcon.SmallTriangle,Bracket=IncomingAggression.Aggressing}};
            tracker.Observe(rows,0);
            Verify(tracker.Observe(rows,600).Stable,"600 ms correspondence");
            Verify(tracker.Observe(rows,1300,500).Stable,"700 ms correspondence");
            Verify(!tracker.Observe(rows,2001).Stable,"701 ms break");
            Verify(tracker.Observe(rows,2401,501).Reason=="invalid_capture","stale age");
            Verify(!tracker.Observe(rows,2801).Stable,"reset after stale age");
            Console.WriteLine("PASS "+Host+" contact interval and age");
        }
        static void StepZero(int seconds){
            var stats=new TrackingTiming();
            stats.Add(500,null,"layout",missing:true);
            var single=Json.Parse(Json.Encode(stats.Report())).AsMap()["gap"].AsMap();
            Verify(Equals(single["count"],0) && single["maxMs"]==null && single["p95Ms"]==null,"no invented gap");
            stats.Add(501,500,"invalid_capture");
            stats.Add(200,501,"layout");
            stats.Add(100,700,"watch");
            stats.Add(300,701,"watch");
            var check=Json.Parse(Json.Encode(stats.Report())).AsMap();
            var age=check["age"].AsMap();var gap=check["gap"].AsMap();
            Verify(Equals(check["layout"],2) && Equals(check["calibrationMissing"],1) && Equals(check["invalidCapture"],1) &&
                Equals(age["over500"],1) && Equals(age["p50Ms"],300) && Equals(age["p95Ms"],501) &&
                Equals(gap["over500"],3) && Equals(gap["over700"],1) && Equals(gap["p50Ms"],501) &&
                Equals(gap["maxMs"],701),"strict bounds and nearest rank");
            var series=new TrackingTiming();
            for(int i=20;i>0;i--)series.Add(i,null,"watch");
            Verify(Equals(Json.Parse(Json.Encode(series.Report())).AsMap()["age"].AsMap()["p95Ms"],19),"p95 below max");

            using(var t=new AsyncCombatTests(false,true)){
                const string path="arcs/architecture-2/a2-08/ar-00/huge-hud/samples/motion/Keep30Shift-";
                using(var g=Graphics.FromImage(t.panel.TestBoard))
                using(var panel=new Bitmap(path+"panel.png"))
                using(var ship=new Bitmap(path+"hud.png")){
                    g.DrawImage(ship,HugePanelReader.ShipArea,0,0,640,406,GraphicsUnit.Pixel);
                    g.DrawImage(panel,new Rectangle(1376,0,544,610),0,0,544,610,GraphicsUnit.Pixel);
                }
                // Simulate the MCP launch from a workspace with no local calibration.
                string cwd=Directory.GetCurrentDirectory();
                try{
                    Directory.SetCurrentDirectory(Path.GetTempPath());
                    Verify(Equals(t.Start(seconds,true,true)["trackingOnly"],true),"tracking only");
#if !DIRECT_PILOT
                    // The Flight director normally pulses the permit independently
                    // of model exchanges. Keep that link alive on the Demo host.
                    while(!t.jobs.Current.Done && t.jobs.Current.Remaining>0){
                        t.permit.Pulse();
                        Thread.Sleep(250);
                    }
#endif
                    t.jobs.Current.Join();
                }finally{Directory.SetCurrentDirectory(cwd);}
                var last=t.Read();
                Verify(last.Str("reason")=="elapsed" && last.Get("result")!=null,"step 0 terminated "+Json.Encode(last));
                var result=last["result"].AsMap();
                var timing=result["timing"].AsMap();
                int n=(int)last["samples"];
                Verify(n>=2 && Equals(result["samples"],n) && Equals(result.Get("effects"),0) &&
                    t.owner.Effects==0 && last.Str("reason")=="elapsed" &&
                    Equals(timing["age"].AsMap()["count"],n) && Equals(timing["gap"].AsMap()["count"],n-1) &&
                    Equals(timing["gap"].AsMap()["maxMs"],last["maxGapMs"]) &&
                    Equals(timing["layout"],0) && Equals(timing["calibrationMissing"],0) &&
                    Equals(timing["npcFrames"],n) && timing.ContainsKey("buildCommit") &&
                    Json.Encode(timing)==Json.Encode(t.Read()["result"].AsMap()["timing"]),"complete final timing "+Json.Encode(result));
                Console.WriteLine("PASS "+Host+" step 0 samples="+n+" effects=0 "+Json.Encode(timing));
            }
        }
        static void Trials(bool longPause){
            StepZero(3);
            ContactTiming();
            HugeGeometry();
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
                t.Start(4);
                var sample=t.Wait(x=>(int)x["samples"]>=2);
                Verify(Equals(sample.Get("trackingOnly"),true) && t.Change(sample).Str("reason")=="observation_only" &&
                    Equals(sample["latest"].AsMap().Get("inputEnabled"),false) && t.owner.Effects==0,
                    "Huge should observe without sending");
                t.End();
                Console.WriteLine("PASS "+Host+" Huge observed, maneuver blocked");
            }
            Tracking();
            ContactManeuvers();
        }
        // A labelled Demo pair, not a live binding heuristic. The panel and
        // both captions independently name Sansha's Savage. The two HUD crops
        // are fixtures, not a chronological recording of a command.
        static void BoundPair(){
            const string root="arcs/architecture-2/a2-08/ar-00/huge-hud/samples/motion/";
            const string npc="Sansha's Savage";
            using(var owner=new InputAuthority(10000))
            using(var board=new Bitmap(1920,1008))
            using(var panel=new Bitmap(root+"Metres-panel.png"))
            using(var orbit=new Bitmap(root+"Orbit-hud.png"))
            using(var keep=new Bitmap(root+"Keep30Shift-hud.png")){
                int ms=0;
                var keys=new List<int>();
                var demo=new Demo{Width=1920,Height=1008,TestDpi=120,TestBoard=board};
                demo.AfterEffect=(kind,code)=>{if(kind=="key.down")keys.Add(code);};
                var channel=owner.Grant("demo",1,"bound","test",demo);
                var order=CombatReflex.Order.Astero("bound",npc,"WE",5000,"band");
                var exec=new CombatExecutor(channel,order,()=>ms,()=>channel.Current,30000,false);
                var selector=new TargetSelector();
                string result="";
                for(int i=0;i<12 && result!="confirmed";i++){
                    ms+=100;
                    using(var g=Graphics.FromImage(board)){
                        g.DrawImage(panel,new Rectangle(1376,0,544,610),0,0,544,610,GraphicsUnit.Pixel);
                        g.DrawImage(keys.Count==0?orbit:keep,HugePanelReader.ShipArea,0,0,640,406,GraphicsUnit.Pixel);
                    }
                    var shot=Meta(channel.Call("screenshot",new Map{{"format","png"}}));
                    var measurement=HugePanelReader.ReadFull(board);
                    string mode=measurement.Mode,issue=measurement.Issue;
                    int? km=measurement.RangeKm;
                    var rows=measurement.Contacts;
                    var d=selector.Observe(rows,ms);
                    if(!d.Stable)continue;
                    var contact=d.Choice.Contact;
                    Verify(rows.Length==1 && contact.Selected && contact.Row==229 &&
                        contact.Distance==9184 && contact.Radial==-400 && issue==null && km==30 &&
                        mode==(keys.Count==0?"W":"E"),"bound pair "+issue+" "+mode+" "+km);
                    var observation=new Map{{"op","frame"},{"run","bound"},{"ship","317"},{"captured",ms},
                        {"selection",1},{"revision",1},{"target",npc},{"validation","shadow_match"},
                        {"distance",contact.Distance},{"radial",contact.Radial},{"mode",mode},
                        {"modeTarget",npc},{"modeRange",km*1000},{"focusSafe",true},{"mouseBusy",false}};
                    // Explicit Demo instrumentation for uncalibrated module and capacitor.
                    result=exec.Observe((int)shot["frameId"],observation,"inactive",90,contact.Row);
                    Verify(!exec.Stopped,"bound executor stopped "+result);
                }
                Verify(result=="confirmed" && keys.SequenceEqual(new[]{69}),"bound pair "+result);
                exec.Stop("done");
                Console.WriteLine("PASS "+Host+" labelled Huge OCR pair: one E, subsequent Keep 30");
            }
        }
        static void Tracking(){
            BoundPair();
            using(var t=new AsyncCombatTests(true)){
                t.Start(8);
                Verify(t.clicked.Wait(3500),"no prepared click");
                var source=Synthetic;
                Synthetic=(id,target)=>null;
                t.resume.Set();
                var gap=t.Wait(x=>Equals(x["latest"].AsMap().Get("decision"),"reacquire"));
                Thread.Sleep(750);
                Verify(t.keys.Count==0 && t.Read().Str("state")=="running","stale action on OCR loss");
                Synthetic=(id,target)=>{
                    var renewed=source(id,target);
                    renewed["frame"].AsMap()["radial"]=0;
                    return renewed;
                };
                t.Wait(x=>(int)x["samples"]>(int)gap["samples"]+3 &&
                    Equals(x["latest"].AsMap().Get("decision"),"maintain"));
                t.End();
                Verify(t.keys.Count==0,"old W replayed");
                Console.WriteLine("PASS "+Host+" OCR gap after click, reacquired without old W");
            }
            using(var t=new AsyncCombatTests()){
                t.Start(8);
                var sample=t.Wait(x=>(int)x["samples"]>=3);
                var image=t.Call(new Map(),"screenshot");
                var response=t.Call(new Map{{"action","recall"},{"sessionId",image["sessionId"]},
                    {"operationId","active-recall"},{"sourceFrameId",image["frameId"]}},"drone");
                Verify(t.keys.Count(k=>k==82)==1,"active recall "+Json.Encode(response));
                var next=t.Wait(x=>(int)x["samples"]>(int)sample["samples"]+3);
                Verify(next["latest"].AsMap().ContainsKey("shieldPct"),"shield missing");
                Verify(next.Items("events",64).Select(e=>e.AsMap()).Any(e=>e.Str("kind")=="pilot_call" &&
                    Equals(e["data"].AsMap().Get("action"),"recall")),"missing recall event");
                t.End();
                Console.WriteLine("PASS "+Host+" active recall, continued samples maxGapMs="+next["maxGapMs"]);
            }
            using(var t=new AsyncCombatTests(false,true)){
                Verify(Equals(t.Start(60,true,true).Get("trackingOnly"),true),"tracking receipt");
                var empty=t.Wait(x=>(int)x["samples"]>=2);
                Verify(t.Change(empty).Str("reason")=="observation_only","no implicit arm");
                using(var g=Graphics.FromImage(t.panel.TestBoard))
                using(var panel=new Bitmap("arcs/architecture-2/a2-08/ar-00/huge-hud/samples/motion/Keep30Shift-panel.png"))
                using(var ship=new Bitmap("arcs/architecture-2/a2-08/ar-00/huge-hud/samples/motion/Keep30Shift-hud.png")){
                    g.DrawImage(ship,HugePanelReader.ShipArea,0,0,640,406,GraphicsUnit.Pixel);
                    g.DrawImage(panel,new Rectangle(1376,0,panel.Width,panel.Height),0,0,panel.Width,panel.Height,GraphicsUnit.Pixel);
                }
                var seen=t.Wait(x=>Equals(x["latest"].AsMap()["overview"].AsMap()["decision"].AsMap()["stable"],true));
                Verify(t.owner.Effects==0 && seen["latest"].AsMap().Get("huge")!=null,"anonymous Huge");
                var snapshot=seen["latest"].AsMap();
                var motion=snapshot["motion"].AsMap();
                Verify(Equals(snapshot["hudTargetConfirmed"],true) && Equals(snapshot["inputEnabled"],false) &&
                    Equals(snapshot["velocityColumnsDx"],-3) && Equals(motion["ownSpeedMps"],118) &&
                    Equals(motion["selectedM"],30000) && motion["motionTargetRef"]!=null &&
                    Equals(motion["motionTargetRef"],snapshot["overview"].AsMap()["decision"].AsMap()["selectedRef"]),
                    "shared target binding without input");
                var invalid=t.Call(new Map{{"action","recall"}},"drone");
                Verify(invalid.Str("reason")=="fresh_full_frame_required","stale drone");
                var image=t.Call(new Map(),"screenshot");
                var recall=t.Call(new Map{{"action","recall"},{"sessionId",image["sessionId"]},
                    {"operationId","recall-58"},{"sourceFrameId",image["frameId"]}},"drone");
                Verify(t.keys.Count(k=>k==82)==1,"drone "+Json.Encode(recall));
                Verify(t.Read().Str("state")=="running","run lost");
                t.End();
                Console.WriteLine("PASS "+Host+" empty to stable, Huge HUD, screenshot and one drone recall");
            }
        }
        static int Main(string[] args){
            var temp=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"AsyncCombat-"+Guid.NewGuid().ToString("N")));
            foreach(var key in new[]{"TEMP","TMP","LOCALAPPDATA"})Environment.SetEnvironmentVariable(key,temp.FullName);
            try{
#if COMBAT_READINESS
                Readiness(args);
#else
                if(args.Length==2 && args[0]=="--replay54")Replay54(args[1]);
                else if(args.Contains("--step0"))StepZero(60);
                else if(args.Contains("--tracking"))Tracking();
                else if(args.Contains("--chase"))ChaseRules();
                else if(args.Length>=2 && args[0]=="--chase-replay")
                    ChaseReplay(args[1],args.Length>2?int.Parse(args[2]):30,args.Contains("all"),
                        args.Where(a=>a.StartsWith("cruise=")).Select(a=>(int?)int.Parse(a.Substring(7))).FirstOrDefault(),
                        args.Select(ChaseSight.Propulsion).FirstOrDefault(p=>p.HasValue)??ChaseRule.Propulsion.Unknown);
                else if(args.Contains("--contact"))ContactManeuvers();
                else if(args.Contains("--watch"))OperatorMouse(args.Length>1?int.Parse(args[1]):-1);
                else Trials(args.Contains("--long"));
#endif
                return 0;
            }
            catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
