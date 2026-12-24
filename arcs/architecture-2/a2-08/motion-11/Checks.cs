#if !LAB_OFFLINE
#error Offline simulator only
#endif
using System;
using System.Linq;
using System.IO;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS.Lab {
    static partial class Checks {
        static void Assert(bool ok,string msg){if(!ok)throw new InvalidDataException(msg);}
        static Map Reply(VirtualFlight f,Map prior,string choice){
            return new Map{{"op","exchange"},{"run",f.Run},{"after",prior["through"]},
                {"basedOnFrame",prior["frame"]},{"ifRevision",prior["revision"]},
                {"eventId",f.Signal},{"targetEpoch",1},{"decision",choice},{"requestId","test"}};
        }
        static void Scenario(string type,int delay){
            var f=new VirtualFlight(type,15400);
            Map before=null;
            for(int t=0;t<=VirtualFlight.Duration;t+=200){
                f.Tick(t);
                if(t==15000)before=f.Read(0,t);
                int readAt=15000+delay;
                if(t!=readAt/200*200)continue;
                var s=f.Read((int)before["through"],readAt);
                var signals=((Map[])s["events"]).Where(e=>e.ContainsKey("eventId") &&
                    e.Str("kind").StartsWith("drone.")).ToArray();
                if(type=="none"){Assert(signals.Length==0,"false positive");continue;}
                Assert(signals.Length==2 && signals[0].Str("eventId")==signals[1].Str("eventId") &&
                    signals[1].Str("value")==type && !Equals(s["frame"],before["frame"]),"history");
                string want=delay>10000?"expired_signal":type=="confirmed"?"queued":"recorded";
                string decision=type=="confirmed"?"keep":"hold";
                Assert(f.Submit(Reply(f,s,decision),readAt)==want,"response");
            }
            Assert(f.Frame==600 && f.MaxGap==200 && f.Reason=="elapsed","continuity");
            Assert(f.Revision==(type=="confirmed" && delay<=10000?2:1),"revision");
            if(f.Revision==2)Assert(f.Mode=="E" && f.Commands==f.Confirmed,"feedback");
            Console.WriteLine("PASS: {0} after {1} ms, revision {2}, {3} virtual keys",type,delay,f.Revision,f.Commands);
        }
        static void ServerLifecycle(){
            string folder=Path.Combine(Path.GetTempPath(),"Motion11-"+Guid.NewGuid().ToString("N"));
            string path=null;
            try{
                using(var host=new DemoHost(folder,"none",0)){
                    var start=new Map{{"op","start"},{"requestId","s"}};
                    var accepted=host.Invoke(start).AsMap();
                    string run=accepted.Str("run");
                    path=Path.Combine(folder,run+".json");
                    Assert(ReferenceEquals(host.Invoke(start),accepted),"retry spawned flight");
                    bool rejected=false;
                    try{host.Invoke(new Map{{"op","stop"},{"requestId","s"},{"run",run}});}
                    catch(ArgumentException e){rejected=e.Message=="request_id_conflict";}
                    Assert(rejected,"id conflict");
                    var stop=new Map{{"op","stop"},{"requestId","z"},{"run",run}};
                    var reply=host.Invoke(stop).AsMap();
                    Assert(reply.Str("state")=="released" && reply.Str("reason")=="pilot_stop","stop");
                    Assert(ReferenceEquals(reply,host.Invoke(stop)),"stop replay");
                    var read=new Map{{"op","exchange"},{"run",run},{"after",reply["through"]}};
                    Assert(Equals(host.Invoke(read).AsMap()["frame"],reply["frame"]),"late frame");
                }
                Assert(File.Exists(path),"no recorder");
            }finally{
                if(path!=null && File.Exists(path))File.Delete(path);
                if(Directory.Exists(folder))Directory.Delete(folder);
            }
            Console.WriteLine("PASS: duplicate start, conflicting request, duplicate stop, final read, recorder");
        }
        static void ScenarioStart(string launch,bool pin,string expected){
            string dir=Path.Combine(Path.GetTempPath(),"Motion11-"+Guid.NewGuid().ToString("N"));
            string file=null;
            try{
                using(var host=new DemoHost(dir,launch,15400)){
                    var start=new Map{{"op","start"},{"requestId","test-start"}};
                    if(pin)start["scenario"]="conflict";
                    if(launch=="confirmed" && pin){
                        bool refused=false;
                        try{host.Invoke(start);}
                        catch(ArgumentException ex){refused=ex.Message=="scenario_mismatch";}
                        Assert(refused,"conflict silently replaced by confirmed");
                        start.Remove("scenario"); // rejected request must not consume the run or receipt
                    }
                    var accepted=host.Invoke(start).AsMap();
                    string run=accepted.Str("run");
                    file=Path.Combine(dir,run+".json");
                    Assert(accepted.Str("scenario")==expected && accepted.Str("state")=="accepted","scenario receipt");
                    var final=host.Invoke(new Map{{"op","stop"},{"run",run},{"requestId","finish"}}).AsMap();
                    Assert(final.Str("scenario")==expected,"scenario drift");
                }
                var record=Json.Parse(File.ReadAllText(file)).AsMap();
                var actual=record["summary"].AsMap().Str("variant");
                Assert(record.Str("launchMode")==launch && record.Str("scenario")==expected,"scenario audit");
                Assert(expected=="blind"?new[]{"confirmed","false_alarm","none"}.Contains(actual):
                    actual==expected,"wrong executed scenario");
            }finally{
                if(file!=null && File.Exists(file))File.Delete(file);
                if(Directory.Exists(dir))Directory.Delete(dir);
            }
        }
        internal static void Run(){
            ServerLifecycle();
            ScenarioStart("blind",false,"blind");
            ScenarioStart("blind",true,"conflict");
            ScenarioStart("conflict",true,"conflict");
            ScenarioStart("conflict",false,"conflict");
            ScenarioStart("confirmed",true,"confirmed");
            Console.WriteLine("PASS 11C: pinned start, blind mode, CLI conflict, mismatch rejected before timer, recorder");
            Conflicts();
            foreach(var type in new[]{"confirmed","false_alarm","none"})Scenario(type,3000);
            foreach(int ms in new[]{5000,10000,31233})Scenario("confirmed",ms);
            // Invalidate a pending W click before the next movement frame.
            var conflict=new VirtualFlight("confirmed",8000);
            for(int t=0;t<15000;t+=200){
                conflict.Tick(t);
                if(conflict.Prepared=="W"){
                    var packet=conflict.Read(0,t);
                    Assert(conflict.Submit(Reply(conflict,packet,"keep"),t+1)=="queued","revision queue");
                }
            }
            Assert(conflict.Revision==2 && conflict.Commands==1 && conflict.Mode=="E" &&
                conflict.Log.Any(e=>Equals(e["kind"],"click_cancelled")),"old W after revision");
            Console.WriteLine("PASS: revision revoked prepared W");
            var f=new VirtualFlight("confirmed",200,1);
            for(int i=0;i<=1200;i+=200)f.Tick(i);
            var a=f.Read(0,1200);
            Assert((int)a["lost"]>0 && Json.Encode(a)==Json.Encode(f.Read(0,1200)),"lost");
            var change=Reply(f,a,"keep");
            change["ifRevision"]=2;
            Assert(f.Submit(change,1200)=="stale_revision","version");
            change["ifRevision"]=1;
            Assert(f.Submit(change,11500)=="stale_frame","stale frame");
            var v=new VirtualFlight("none",0);
            v.Tick(0);v.Tick(200);
            Assert(v.Prepared=="E","expected click");
            v.Stop(201,"revoke");v.Tick(400);
            Assert(v.Commands==0 && v.Prepared==null && v.Frame==2,"input after revoke");
            var stall=new VirtualFlight("none",0);
            stall.Tick(0);stall.Tick(600);
            Assert(stall.Reason=="capture_gap","host stall");
            Console.WriteLine("PASS: gap, duplicate read, version, stale frame, revoke between select and key, stall");
        }
    }
}
