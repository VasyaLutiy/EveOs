using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // Compile only in the isolated test executable. No desktop device, host lease, or pipe.
    sealed partial class Server
    {
        static void Require(bool ok,string reason){if(!ok)throw new Exception(reason);}
        static Map Body(object reply){
            var first=Json.Parse(Json.Encode(reply)).AsMap().Items("content",2)[0].AsMap();
            Require(first.Str("type")=="text","text first");
            return Json.Parse((string)first["text"]).AsMap();
        }
        static void TestReaction()
        {
            var demo=new Demo{Width=1920,Height=1008};
            demo.BindInput((kind,code,effect)=>{throw new Exception("unexpected effect");});
            var s=new Session("mouse",demo,true,RolePolicy.Keys(),true);
            var server=new Server("mouse",s);
            Func<Map,object> call=a=>server.DirectCall("reaction_test",a,CancellationToken.None,null);
            var start=new Map{{"action","start"},{"mode","numbers"},{"count",2}};
            Require(Equals(Body(call(start)).Get("reason"),"screenshot_required"),"initial observation");
            var frame=Body(server.DirectCall("screenshot",new Map(),CancellationToken.None,null));
            var first=call(start);
            var f=Body(first);
            Require(f.Get("frameId")==null && f.Get("sequence") is int,"no source");
            var a1=new Map{{"action","answer"},{"sequence",1},{"ticket",f.Str("ticket")},{"decision","E"},{"mwd",true}};
            Require(Equals(Body(call(a1)).Get("reason"),"unmatched_answer"),"early answer");
            server.ReactionDelivered(first,Stopwatch.GetTimestamp());
            Require(Equals(Body(call(start)).Get("reason"),"trial_running"),"overlap");
            var bad=new Map(a1);bad["ticket"]="wrong";
            Require(Equals(Body(call(bad)).Get("reason"),"unmatched_answer"),"wrong ticket");
            bad=new Map(a1);bad["decision"]="Alt+F1";
            Require(Equals(Body(call(bad)).Get("reason"),"invalid_decision"),"unexpected decision");
            var second=call(a1);
            server.ReactionDelivered(second,Stopwatch.GetTimestamp());
            Require(Equals(Body(call(a1)).Get("reason"),"unmatched_answer"),"replay");
            Require(s.CurrentFull((int)frame["frameId"]),"input source changed");
            var summary=Body(call(new Map{{"action","stop"}}));
            Require(Equals(summary["answered"],1) && Equals(summary["inputEvents"],0),"stop");
            demo.InBackground=true;
            Require(Equals(Field(call(start),"isError"),true) && s.FocusPaused && server.reaction==null,"lost focus");
            var policy=File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","pilot-control","permissions.json"));
            foreach(var key in new[]{"screenshot","get_window","ship_telemetry"}){
                string reduced=policy.Replace("\""+key+"\",","").Replace(",\r\n    \""+key+"\"","").Replace(",\n    \""+key+"\"","");
                Require(!RolePolicy.Parse(reduced).Pilot("reaction_test"),"missing permission "+key);
            }
            Console.Error.WriteLine("Reaction guards OK");
        }
        static void MeasureBus(){
            var bus=EventBus.Load();
            var run=bus.Begin("lab");
            bus.Pilot(run,"mission.started",null);
            var ms=new double[100];
            for(int i=-5;i<ms.Length;i++){
                bus.Observe(run,"hud",new {shieldPct=100-i%3,mwd="inactive",sample=i},"baseline",0);
                long begin=Stopwatch.GetTimestamp();
                var reply=bus.Request(new Map{{"action","snapshot"}},()=>false);
                var hud=Json.Parse(Json.Encode(reply)).AsMap()["snapshot"].AsMap()["sensors"].AsMap()["hud"].AsMap();
                double elapsed=1000.0*(Stopwatch.GetTimestamp()-begin)/Stopwatch.Frequency;
                Require(Equals(hud["status"],"fresh") && Equals(hud["value"].AsMap()["sample"],i),"bus observation");
                if(i>=0)ms[i]=elapsed;
            }
            Array.Sort(ms);
            Console.Error.WriteLine("EventBus snapshot + JSON, n=100 median={0:F4} p95={1:F4} max={2:F4} ms",(ms[49]+ms[50])/2,ms[94],ms[99]);
        }
        public static void ReactionDemo() {
            TestReaction();
            MeasureBus();
            var device=new Demo{Width=1920,Height=1008};
            device.BindInput((kind,code,effect)=>{throw new Exception("unexpected effect");});
            var server=new Server("mouse",new Session("mouse",device,true,RolePolicy.Keys(),true));
            try {
                string line;
                while((line=Console.ReadLine())!=null)server.Dispatch(line);
            }finally{server.Stop();}
        }
    }
    static class ReactionTests {
        static void Main(){Server.ReactionDemo();}
    }
}
