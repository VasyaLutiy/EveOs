#if CAPTURE_ONLY
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    static partial class SeniorProgram
    {
        static Map AsJson(object data){return Json.Parse(Json.Encode(data)).AsMap();}
        static Map BusSnapshot(EventBus bus)
        {
            return AsJson(bus.Request(new Map{{"action","snapshot"}},()=>false))["snapshot"].AsMap();
        }
        static Map BusRead(EventBus bus,Map c,int timeout=0,string topic=null)
        {
            var m=new Map{{"action","wait_events"},{"after",c},{"timeoutMs",timeout}};
            if(topic!=null)m["types"]=new object[]{topic};
            return AsJson(bus.Request(m,()=>false));
        }
        static int CheckEvents()
        {
            long ms=0;
            var config=Json.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,"..","pilot-control","event-bus.json"))).AsMap();
            config["capacity"]=16;
            config["enabled"]=true;
            config["defaultTopics"]=new object[]{"mission.closed","pilot.needs_help","scan.threat","hud.alert"};
            config["sensors"]=new object[]{"hud","drone","scan"};
            var bus=new EventBus(config,()=>ms);
            var before=BusSnapshot(bus)["cursor"].AsMap();
            var gen=bus.Begin("flight-1");
            bus.Pilot(gen,"mission.started",null);
            var wait=Task.Run(()=>BusRead(bus,before,5000));
            for(int i=0;i<9000;i++){
                ms+=100;
                bus.Observe(gen,"hud",new {capacitorPct=90+i%10},"baseline",0);
            }
            var snap=BusSnapshot(bus);
            Require(Equals(snap["cursor"].AsMap()["seq"],2) && !wait.IsCompleted,"unwanted_wake");
            Require(Equals(snap["sensors"].AsMap()["hud"].AsMap()["status"],"fresh"),"missing_hud");
            ms+=801;
            var old=BusSnapshot(bus)["sensors"].AsMap()["hud"].AsMap();
            Require(Equals(old["status"],"stale") && old["value"]==null,"stale_hud");
            bus.Close(gen,"done",null);
            Require(wait.Wait(1000) && wait.Result.Items("events",1)[0].AsMap().Str("type")=="mission.closed","missed_close");
            var c=wait.Result["cursor"].AsMap();
            Require(Equals(BusRead(bus,c)["timedOut"],true),"duplicate_close");
            Require(BusRead(bus,before).Items("events",1).Length==1,"late_subscriber");
            Console.WriteLine("PASS 9000 samples / 900 simulated seconds, no telemetry wake, one completion and replay");

            ms+=25000;
            var idle=BusSnapshot(bus);
            Require(idle["missionId"]==null && idle["sensors"].AsMap()["hud"].AsMap().Str("status")=="stopped","blind_gap");
            var gen2=bus.Begin("flight-2");
            bus.Observe(gen,"hud",new {cloak="inactive"},"alert:lost",0);
            bus.Close(gen,"failed",null);
            Require(BusSnapshot(bus)["sensors"].AsMap()["hud"].AsMap().Str("status")=="unknown","pilot_leak");
            bus.Observe(gen2,"scan",new {hits=1},"threat",0);
            bus.Observe(gen2,"scan",new {hits=1},"threat",0);
            bus.Observe(gen2,"scan",new {hits=0},"clear",0);
            bus.Observe(gen2,"scan",new {hits=1},"threat",0);
            bus.Observe(gen2,"drone",new {space=0},"0",0);
            bus.Observe(gen2,"drone",new {space=4},"4",0);
            bus.Observe(gen2,"hud",new {cloak="inactive"},"alert:lost",0);
            Require(BusRead(bus,c,0,"drone.changed").Items("events",1).Length==1,"drone_change");
            var alarms=BusRead(bus,c);
            Require(alarms.Items("events",3).Length==3,"debounce");
            Console.WriteLine("PASS 25s handoff, old publisher and close ignored, scan rearmed, HUD and drone transition");
            var report=new PilotReports();
            report.Published=(x,help)=>bus.Pilot(gen2,help?"pilot.needs_help":"pilot.report",new {frame=x.Frame});
            report.Image(1,DateTime.UtcNow.Ticks);
            var args=new Map{{"report",new Map{{"frame",1},{"summary","Need a decision"},{"needsHelp",true}}}};
            Require(report.Take(args,s=>{}).Count==0,"report_sent_to_mouse");
            bus.Close(gen2,"blocked",null);
            var pair=BusRead(bus,alarms["cursor"].AsMap());
            Require(String.Join(",",pair.Items("events",2).Select(e=>e.AsMap().Str("type")))=="pilot.needs_help,mission.closed","help_order");
            c=pair["cursor"].AsMap();
            var gen3=bus.Begin("flight-3");
            for(int i=0;i<18;i++)bus.Pilot(gen3,"pilot.report",new {frame=i});
            var gap=BusRead(bus,c);
            Require(gap.Str("error")=="gap" && gap["snapshot"].AsMap().Str("pilotRun")==gen3,"history_overrun");
            Require(BusRead(new EventBus(config,()=>ms),c).Str("error")=="bus_changed","bus_restart");
            var current=BusSnapshot(bus)["cursor"].AsMap();
            bus.Revoke("takeover",true);bus.Revoke("stop",true);
            var revoke=BusRead(bus,current,0,"pilot.report").Items("events",1);
            Require(revoke[0].AsMap().Str("type")=="control.revoked","hidden_revocation");
            var audit=AsJson(bus.Request(new Map{{"action","event_log"}},()=>false));
            Require(Equals(audit["truncated"],true) && !Json.Encode(audit).Contains("flight-") &&
                audit.Items("rows",16).All(x=>!x.AsMap().ContainsKey("data")),"private_audit");
            ms+=86400001;
            Require(BusRead(bus,current).Str("error")=="gap","expired_journal");
            bus.Stop();
            Require(BusRead(bus,current).Str("error")=="cancelled","stop_wait");
            Console.WriteLine("PASS help before close, bounded history, restart, revocation bypasses filters, shutdown");
            config["telegramReview"]=true;
            CheckReview(new EventBus(config,()=>ms));
            config["operatorInbox"]=true;
            CheckOperator(new EventBus(config,()=>ms));
            return 0;
        }
        static void CheckReview(EventBus bus)
        {
            using(var owner=new InputAuthority(5000,()=>0))
            using(var ready=new ManualResetEventSlim())
            using(var end=new ManualResetEventSlim()){
                var permit=new FlightPermit(owner,t=>owner.Grant("test",1,"run",t,new Demo()),s=>{});
                PanelLink active=null;
                int reviews=0;
                var director=new Director(Sample(),x=>{},s=>new Intent("mission","","Observe"),(l,t)=>{
                    active=l;ready.Set();end.Wait(6000);
                },100,null,permit);
                director.Events=bus;
                director.ReviewModel=(batch,token)=>{
                    Interlocked.Increment(ref reviews);
                    var events=AsJson(batch).Items("events",2);
                    return events.Length==2?"combined":"one";
                };
                try{
                    director.Receive(Message(1,"Observe",101),101);
                    for(int i=0;i<500 && !ready.IsSet;i++){director.Tick(101);Thread.Sleep(2);}
                    Require(ready.IsSet && active.Sensor!=null,"private_channel_missing");
                    Drain(director);
                    for(int i=0;i<9000;i++){
                        active.Sensor("hud",new {armorPct=100},"baseline",0);
                        director.Tick(101);
                    }
                    Require(reviews==0 && !director.HasOutput,"unwanted_model_turn");
                    active.Sensor("scan",new {hits=1},"threat",0);
                    active.Sensor("hud",new {cloak="inactive"},"alert:cloak",0);
                    for(int i=0;i<500 && !director.HasOutput;i++){director.Tick(102);Thread.Sleep(2);}
                    Require(reviews==1 && director.HasOutput && director.Pop()=="combined","batch_missing");
                    Require(BusSnapshot(bus)["missionId"]==null && owner.Effects==0,"private_channel_leak");
                    Console.WriteLine("PASS mock Telegram mission / zero idle reviews, two alarms coalesced, one read-only review, private scope");
                }finally{
                    end.Set();director.Halt(false);Settle(director,103);
                }
            }
        }
    }
}
#endif
