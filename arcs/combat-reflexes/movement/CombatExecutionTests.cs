#if !CAPTURE_ONLY || !AUTHORITY_TESTS
#error Demo only
#endif
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    sealed partial class Server {
        internal static void SharedRun(Demo panel,PilotChannel pilot,int fps,int duration){
            var server=new Server("mouse",new Session("mouse",panel,true,PilotChannel.AstraKeys(),true));
            var sensorEvents=new List<string>();
            server.SensorSink=(name,data,state,age)=>sensorEvents.Add(name+"/"+state);
            var token=System.Threading.CancellationToken.None;
            var hud=HudProfile.Load();
            var vision=new CombatVision(PveManeuver.Target,"run",s=>{});
            var clock=new System.Diagnostics.Stopwatch();
            int captures=0,frames=0;
            string dir="arcs/preflight-calibration/drone-astero-317-20261221/";
            using(var empty=new Bitmap(dir+"baseline.png"))
            using(var outPanel=new Bitmap(dir+"idle.png"))
            using(var group=new Bitmap("arcs/combat-reflexes/validator/upholder-clear.png")){
                panel.Width=1920;panel.Height=1008;
                panel.TestDraw=(g,n)=>{
                    captures++;
                    bool low=clock.ElapsedMilliseconds>=duration/3 && clock.ElapsedMilliseconds<2*duration/3;
                    int x=960+hud.Offset,y=1008-hud.Bottom;
                    HudTests.PaintFixture(g,x,y,100,hud);
                    int radius=low?12:29;
                    g.FillEllipse(Brushes.Orange,x-radius,y-radius,2*radius,2*radius);
                    g.DrawImage(group,1920-group.Width,0,group.Width,group.Height);
                    g.DrawImage(low?outPanel:empty,1500,690,420,310);
                };
                try{
                    lock(server.deviceGate){
                        server.hudBound=true;
                        server.HudControl(new Map{{"action","start"},{"fps",fps}},token);
                        server.DroneControl(new Map{{"action","monitor"},{"x",1500},{"y",690},{"width",420},{"height",310},{"guardWarp",true}},token,null);
                        var feed=new CombatFeed(server);
                        int before=captures;
                        clock.Start();
                        while(clock.ElapsedMilliseconds<duration){
                            long start=clock.ElapsedMilliseconds;
                            using(var profile=new CombatFrameProfile()){
                                profile.Feed=feed;profile.RequestedSession=pilot.SessionId;
                                pilot.Call("screenshot",new Map{{"format","png"}});
                                if(profile.Image==null || profile.Hud==null || vision.Read(profile.Image)==null)
                                    throw new Exception("shared read "+vision.Reason);
                                frames++;
                            }
                            int delay=(int)Math.Min(duration-clock.ElapsedMilliseconds,1000/fps-(clock.ElapsedMilliseconds-start));
                            if(delay>0)System.Threading.Thread.Sleep(delay);
                        }
                        clock.Stop();
                        var summary=Json.Parse(Json.Encode(feed.Summary())).AsMap();
                        Console.WriteLine("SHARED target={0} elapsed={1} frames={2} captures={3} hud={4} hudMaxMs={5} drones={6} droneMaxMs={7}",
                            fps,clock.ElapsedMilliseconds,frames,captures-before,summary["hudFrames"],summary["maxHudGapMs"],summary["droneFrames"],summary["maxDroneGapMs"]);
                        Console.WriteLine("CHANGES "+string.Join(" ",sensorEvents.Distinct())+" "+string.Join(" ",server.droneHistory.Alerts));
                        if(captures-before!=frames || !Equals(summary["hudFrames"],frames) ||
                            (int)summary["droneFrames"]<3 || !server.DroneClear() ||
                            !server.droneHistory.Alerts.Contains("all_drones_returned") ||
                            !sensorEvents.Any(s=>s.Contains("CAPACITOR_LOW")) ||
                            !sensorEvents.Any(s=>s.Contains("CAPACITOR_LOW_CLEARED")) || pilot.Effects!=0)
                            throw new Exception("incomplete shared observation "+Json.Encode(summary));
                    }
                    int samples=server.droneSamples,h=server.hud.Samples;
                    System.Threading.Thread.Sleep(1100);
                    lock(server.deviceGate){
                        if(server.droneSamples<=samples || server.hud.Samples<=h || !server.droneGuard)
                            throw new Exception("monitor did not resume");
                    }
                }finally{lock(server.deviceGate){server.StopDrones();server.StopTelemetry();}}
            }
        }
    }

    static partial class CombatExecutionTests
    {
        sealed class Rig : IDisposable
        {
            internal long time;
            internal int inputMs,analysisMs;
            readonly int keep;
            internal bool selected=true,lit,focusSafe=true;
            internal int row;
            internal bool unreadableKeep;
            internal bool hudGap;
            internal PveManeuver group;
            readonly string target;
            internal string mode="none";
            internal readonly Demo panel=new Demo();
            internal readonly InputAuthority owner;
            internal readonly PilotChannel pilot;
            internal readonly FlightPermit permit;
            internal readonly MissionStage stage;
            internal readonly CombatExecutor executor;
            internal readonly List<string> events=new List<string>();
            internal readonly List<string> log=new List<string>();
            internal Rig(bool mwd=false,string allowed="QWE",string mission=null,int range=50000,bool pve=false,string objective=null,int bandMs=30000)
            {
                target=pve?PveManeuver.Target:"A";
                keep=range;
                owner=new InputAuthority(InputAuthority.FlightTimeoutMs,()=>time);
                PilotChannel issued=null;
                permit=new FlightPermit(owner,t=>issued=owner.Grant("combat",1,"run",t,panel),log.Add);
                if(!permit.Claim(true))throw new Exception("claim");
                stage=permit.OpenMission("turn",new PanelLink{Live=permit,MissionOrder=mission??"Combat Demo"});
                stage.Invoke("window","eveos_get_window",new Map());
                stage.Invoke("initial","eveos_screenshot",new Map());
                pilot=issued;
                var profile=HudProfile.Load();
                panel.TestDraw=(g,n)=>{
                    HudTests.PaintFixture(g,640,923,100,profile);
                    if(lit)using(var pen=new Pen(Color.LimeGreen,5))
                        g.DrawEllipse(pen,640+profile.Mwd.X-23,900,46,46);
                };
                panel.AfterEffect=(kind,code)=>{
                    events.Add(kind+code);
                    if(kind=="key.up" || kind=="button.up")time+=inputMs;
                    if(kind=="key.down" && (code==81 || code==87 || code==69))mode=((char)code).ToString();
                };
                var order=new Map{{"op","start"},{"ms",0},{"run","run"},{"ship","317"},{"target",target},
                   {"selection",1},{"revision",1},{"min",13000},{"max",18000},{"orbit",15000},{"keep",keep},
                   {"margin",1000},{"horizonMs",1500},{"ttlMs",30000},{"allowed",allowed}};
                if(objective!=null)order["objective"]=objective;
                if(objective=="band")order=CombatReflex.Order.Astero("run",target,allowed,bandMs,objective);
                if(mission==null)executor=stage.BeginCombat(order,()=>time,()=>selected,mwd);
            }
            internal string Step(int ms,int? distance,int? radial=0,int capacitor=90,int? orbit=15000,string observedTarget=null)
            {
                time=ms;

                var frame=new Map{{"op","frame"},{"captured",ms},{"run","run"},{"ship","317"},
                   {"selection",1},{"revision",1},{"target",observedTarget??target},{"validation","shadow_match"},
                   {"focusSafe",focusSafe},{"mouseBusy",false},{"distance",distance},{"radial",radial},
                   {"mode",mode},{"modeTarget",target},{"modeRange",mode=="W"?orbit:unreadableKeep?(int?)null:keep}};
                return stage.SampleCombat(null,false,image=>{
                    if(image.Width!=panel.Width || image.Height!=panel.Height)throw new Exception("local frame");
                    time+=analysisMs;return new Map{{"frame",frame},{"row",row},{"group",group},{"mwd",lit?"active":"inactive"},
                        {"cap",hudGap?null:(int?)capacitor},{"hudGap",hudGap?"capacitor":null}};
                });
            }
            internal void CheckKeys(string want)
            {
                Console.WriteLine("events "+string.Join(",",events)); Equal(string.Join(",",events),want);
                var sim=Json.Parse(Json.Encode(panel.Describe())).AsMap()["simulation"].AsMap();
                if((int)sim["heldCount"]!=0 || (int)sim["clicks"]!=0 ||
                    (int)sim["cursorX"]!=50 || (int)sim["cursorY"]!=60)throw new Exception("device state");
            }
            public void Dispose(){stage.Dispose();permit.End();owner.Dispose();}
        }
        static void Equal(string got,string wanted)
        {
            if(got!=wanted)throw new Exception("expected "+wanted+" got "+got);
        }
        static void Movement()
        {
            using(var r=new Rig()){
                Equal(r.Step(100,21000),"verify_again");
                Equal(r.Step(200,21000),"Q");
                Equal(r.Step(300,20000),"confirmed");
                for(int t=400;t<=1100;t+=100)Equal(r.Step(t,19000),"maintain");
                Equal(r.Step(1200,16000),"W");
                Equal(r.Step(1300,15500),"confirmed");
                for(int t=1400;t<=2100;t+=100)Equal(r.Step(t,15000),"maintain");
                Equal(r.Step(2200,14000,-1000),"E");
                Equal(r.Step(2300,13000),"confirmed");
                r.CheckKeys("key.down81,key.up81,key.down87,key.up87,key.down69,key.up69");
            }
        }
        static void ModeNoise()
        {
            using(var r=new Rig(true,"QWE",null,30000)){
                r.mode="E";
                Equal(r.Step(100,9165),"verify_again");
                Equal(r.Step(200,9165,-245),"MWD_active");
                r.lit=true;r.mode="W";
                Equal(r.Step(500,null,365),"verify_mode");
                r.mode="E";
                Equal(r.Step(800,9111,365),"verify_mode");
                r.CheckKeys("key.down18,key.down112,key.up112,key.up18");
                Equal(r.Step(1100,9111,365),"module_observed");
                Equal(r.Step(1400,13000,600),"MWD_inactive");
                r.CheckKeys("key.down18,key.down112,key.up112,key.up18,key.down18,key.down112,key.up112,key.up18");
            }
            foreach(bool same in new[]{true,false})using(var r=new Rig()){
                r.mode="E";
                Equal(r.Step(100,11000),"verify_again");
                Equal(r.Step(200,11000),"maintain");
                r.mode="W";
                Equal(r.Step(300,11000),"verify_mode");
                if(!same)r.mode="Q";
                Equal(r.Step(400,11000),same?"external_change":"unstable_mode");
                r.CheckKeys("");
            }
        }
        static void HudNoise()
        {
            using(var r=new Rig(true)){
                r.mode="E";
                Equal(r.Step(100,9165),"verify_again");
                Equal(r.Step(200,9165,-245),"MWD_active");
                r.lit=true;
                Equal(r.Step(500,6766),"verify_mwd");
                Equal(r.Step(800,6766),"module_observed");
                r.lit=false;
                Equal(r.Step(1100,6311),"verify_mwd");
                r.lit=true;
                Equal(r.Step(1400,6311),"verify_mwd");
                Equal(r.Step(1700,6311),"pulse_active");
                Equal(r.Step(2000,6311),"pulse_active");
                r.hudGap=true;
                Equal(r.Step(2300,6311),"await_hud_read");
                Equal(r.Step(2600,6311),"await_hud_read");
                r.hudGap=false;
                Equal(r.Step(2900,14000),"verify_mwd");
                r.CheckKeys("key.down18,key.down112,key.up112,key.up18");
                Equal(r.Step(3200,14000),"MWD_inactive");
                r.CheckKeys("key.down18,key.down112,key.up112,key.up18,key.down18,key.down112,key.up112,key.up18");
            }
            using(var r=new Rig()){
                r.hudGap=true;
                for(int t=100;t<1600;t+=300)Equal(r.Step(t,21000),"await_hud_read");
                Equal(r.Step(1600,21000),"hud_unstable");
                r.CheckKeys("");
            }
            using(var r=new Rig()){
                r.hudGap=true;
                Equal(r.Step(100,21000),"await_hud_read");
                Equal(r.Step(650,21000),"stale");
                r.CheckKeys("");
            }
            using(var r=new Rig()){
                r.panel.Width=1920;r.panel.Height=1008;r.row=249;r.mode="W";
                Equal(r.Step(100,21000),"verify_again");
                Equal(r.Step(400,21000),"selected_Q");
                r.hudGap=true;
                Equal(r.Step(700,21000),"await_hud_read");
                r.hudGap=false;
                Equal(r.Step(1000,21000),"verify_mwd");
                Equal(r.Step(1300,21000),"selected_Q");
                Equal(string.Join(",",r.events),"button.down1,button.up1,button.down1,button.up1");
                Equal(r.Step(1600,21000),"Q");
            }
        }
        static void Module()
        {
            using(var r=new Rig(true)){
                r.mode="E";
                Equal(r.Step(100,7000),"verify_again");
                Equal(r.Step(200,7000,-100,20),"maintain");
                Equal(r.Step(300,7000,-100),"MWD_active");
                for(int i=400;i<=1500;i+=100)Equal(r.Step(i,7000),"await_module");
                r.lit=true;
                Equal(r.Step(1550,7500),"verify_mwd");
                Equal(r.Step(1600,7500),"module_observed");
                Equal(r.Step(1650,11000,2000),"MWD_inactive");
                r.lit=false;
                Equal(r.Step(1750,12000),"verify_mwd");
                Equal(r.Step(1800,12000),"module_observed");
                Equal(r.Step(1850,11000),"maintain");
                Equal(r.Step(1950,15000),"W");
                Equal(r.Step(2050,15000),"confirmed");
                r.CheckKeys("key.down18,key.down112,key.up112,key.up18,key.down18,key.down112,key.up112,key.up18,key.down87,key.up87");
            }
        }
        const string Toggle="key.down18,key.down112,key.up112,key.up18";
        static void StartPulse(Rig r)
        {
            r.mode="E";
            Equal(r.Step(100,9165),"verify_again");
            Equal(r.Step(200,9165,-245),"MWD_active");
            r.lit=true;
            Equal(r.Step(500,6766),"verify_mwd");
            Equal(r.Step(800,6766),"module_observed");
            Equal(r.executor.PulseStatus,"active_last_observed");
        }
        static void PulseNumericGaps()
        {
            foreach(string gap in new[]{"radial","distance","range"})
            foreach(bool low in new[]{true,false})using(var r=new Rig(true,"QWE",null,30000)){
                StartPulse(r);
                r.unreadableKeep=gap=="range";
                int? d=gap=="distance"?(int?)null:6766;
                int? v=gap=="radial"?(int?)null:0;
                int due=low?1400:6200;
                for(int t=1100;t<due;t+=300){
                    r.permit.Pulse();
                    Equal(r.Step(t,d,v,30),"await_"+gap);
                }
                r.CheckKeys(Toggle);
                Equal(r.Step(due,d,v,low?29:90),"MWD_inactive");
                Equal(r.executor.PulseStatus,"shutdown_unverified");
                Equal(r.Step(due+300,d,v,25),"await_"+gap);
                Equal(r.executor.PulseStatus,"shutdown_unverified");
                r.lit=false;
                Equal(r.Step(due+600,d,v,25),"verify_mwd");
                Equal(r.Step(due+900,d,v,25),"module_observed");
                Equal(r.executor.PulseStatus,"inactive_observed");
                // Persistent data loss may yield only after the shutdown was seen.
                Equal(r.Step(due+1200,d,v,90),low?"await_"+gap:"decision_timeout");
                if(!low && (r.executor.WaitingMs<CombatExecutor.DecisionWaitMs ||
                    r.executor.PulseStatus!="inactive_observed"))throw new Exception("unsafe pulse handoff");
                r.CheckKeys(Toggle+","+Toggle);
            }
        }
        static void PulseFeedbackGaps()
        {
            using(var r=new Rig(true)){
                r.mode="E";
                Equal(r.Step(100,7000),"verify_again");
                Equal(r.Step(200,7000),"MWD_active");
                Equal(r.Step(500,7000,null,25),"await_radial");
                Equal(r.executor.PulseStatus,"activation_unverified");
                r.lit=true;
                Equal(r.Step(800,7000,null,25),"verify_mwd");
                Equal(r.Step(1100,7000,null,25),"MWD_inactive");
                for(int t=1400;t<3600;t+=300)Equal(r.Step(t,7000,null,25),"await_radial");
                Equal(r.Step(3600,7000,null,25),"module_timeout");
                Equal(r.executor.PulseStatus,"shutdown_unverified");
                if(!r.log.Contains("combat mwdPulse=shutdown_unverified"))throw new Exception("missing pulse audit");
                r.CheckKeys(Toggle+","+Toggle);
            }
            using(var r=new Rig(true)){
                StartPulse(r);
                r.lit=false;
                Equal(r.Step(1100,null,null,25),"verify_mwd");
                Equal(r.Step(1400,null,null,25),"pulse_ended");
                Equal(r.executor.PulseStatus,"inactive_observed");
                r.CheckKeys(Toggle);
            }
        }
        static void PulseGuards()
        {
            using(var r=new Rig(true)){
                StartPulse(r);
                r.focusSafe=false;
                Equal(r.Step(1100,7000,null,25),"input_busy");
                Equal(r.executor.PulseStatus,"active_last_observed");
                r.CheckKeys(Toggle);
            }
            using(var r=new Rig(true)){
                StartPulse(r);
                r.permit.Stop(true);
                Equal(r.executor.Tick(),"revoked");
                r.CheckKeys(Toggle);
            }
            using(var r=new Rig(true)){
                StartPulse(r);
                r.analysisMs=501;
                Equal(r.Step(1100,null,0,25),"invalid_capture");
                r.CheckKeys(Toggle);
            }
            using(var r=new Rig(true)){
                StartPulse(r);
                r.hudGap=true;
                for(int t=1100;t<2600;t+=300)Equal(r.Step(t,7000,null,25),"await_hud_read");
                Equal(r.Step(2600,7000,null,25),"hud_unstable");
                r.CheckKeys(Toggle);
            }
        }
        static void MissingFeedback()
        {
            using(var r=new Rig(true)){
                r.mode="E";
                r.Step(100,7000);
                Equal(r.Step(200,7000),"MWD_active");
                for(int t=300;t<2700;t+=100)Equal(r.Step(t,7000),"await_module");
                Equal(r.Step(2700,7000),"module_timeout");
                Equal(r.executor.PulseStatus,"activation_unverified");
                Equal(r.executor.Tick(),"revoked");
                r.CheckKeys("key.down18,key.down112,key.up112,key.up18");
            }
            using(var r=new Rig(true)){
                r.mode="E";
                r.Step(100,7000);
                Equal(r.Step(200,7000),"MWD_active");
                r.permit.Stop(true);
                Equal(r.executor.Tick(),"revoked");
                r.CheckKeys("key.down18,key.down112,key.up112,key.up18");
            }
        }
        static void Handoff()
        {
            using(var r=new Rig()){
                r.Step(100,21000);
                Equal(r.Step(200,21000),"Q");
                r.stage.Invoke("resume","eveos_get_window",new Map());
                Equal(r.executor.Tick(),"revoked");
                r.CheckKeys("key.down81,key.up81");
            }
            using(var r=new Rig()){
                r.mode="W";
                Equal(r.Step(100,34000,0,90,30000),"hud_wrong_range");
                r.CheckKeys("");
            }
        }
        static void LeaseExpiry()
        {
            using(var r=new Rig()){
                r.Step(100,21000);
                Equal(r.Step(200,21000),"Q");
                r.time=InputAuthority.FlightTimeoutMs;
                Equal(r.executor.Tick(),"revoked");
                r.permit.Pulse();
                if(r.pilot.Current || r.permit.Claim(true))throw new Exception("expired channel revived");
                r.CheckKeys("key.down81,key.up81");
            }
        }
        static void ManeuverChanged()
        {
            foreach(bool approach in new[]{true,false})using(var r=new Rig(false,"QWE",null,30000)){
                r.panel.Width=1920;r.panel.Height=1008;r.row=268;r.mode="E";
                Equal(r.Step(100,12000,1724),"verify_again");
                Equal(r.Step(400,12000,1724),"selected_W");
                Equal(r.Step(800,null,1845),"await_distance");
                Equal(r.Step(1100,16000,1845),"verify_again");
                Equal(r.Step(1400,16000,1933),"maneuver_changed");
                int d=approach?21000:11000;
                Equal(r.Step(1700,d),"verify_again");
                Equal(string.Join(",",r.events),"button.down1,button.up1");
                if(approach){
                    Equal(r.Step(2000,d),"selected_Q");
                    Equal(r.Step(2300,d),"Q");
                    Equal(r.Step(2600,d),"confirmed");
                    Equal(string.Join(",",r.events),"button.down1,button.up1,button.down1,button.up1,key.down81,key.up81");
                }else{
                    for(int t=2000;t<=3800;t+=300)Equal(r.Step(t,d),"maintain");
                    Equal(string.Join(",",r.events),"button.down1,button.up1");
                }
            }
        }
        static void SelectionExpiry()
        {
            foreach(bool stillClose in new[]{true,false})using(var r=new Rig()){
                r.panel.Width=1920;r.panel.Height=1008;r.row=249;r.mode="W";
                Equal(r.Step(100,16000,-2200),"verify_again");
                Equal(r.Step(400,16000,-2200),"selected_E");
                foreach(int t in new[]{800,1100,1400,1700})Equal(r.Step(t,null),"await_distance");
                Equal(r.Step(2050,12000,-1236),"verify_again");
                Equal(r.Step(2400,12000,-1236),"selection_expired");
                Equal(string.Join(",",r.events),"button.down1,button.up1");
                int d=stillClose?11000:15000;
                Equal(r.Step(2700,d),"verify_again");
                Equal(r.Step(3000,d),stillClose?"selected_E":"maintain");
                if(stillClose){
                    Equal(r.Step(3300,d),"E");
                    Equal(r.Step(3600,d),"confirmed");
                    Equal(string.Join(",",r.events),"button.down1,button.up1,button.down1,button.up1,key.down69,key.up69");
                }else{
                    for(int t=3300;t<=4800;t+=300)Equal(r.Step(t,d),"maintain");
                    Equal(string.Join(",",r.events),"button.down1,button.up1");
                }
            }
        }
        static void TypeCursor()
        {
            using(var r=new Rig()){
                r.panel.Width=1920;r.panel.Height=1008;r.row=230;
                r.analysisMs=220;r.inputMs=380;
                Equal(r.Step(100,29000),"verify_again");
                Equal(r.Step(350,29000),"selected_Q");
                Equal(r.Step(960,30000),"verify_again");
                Equal(r.Step(1210,null),"await_distance");
                Equal(r.Step(1460,30000),"verify_again");
                Equal(r.Step(1710,30000),"Q");
                Equal(string.Join(",",r.events),"button.down1,button.up1,key.down81,key.up81");
            }
            foreach(int distance in new[]{21000,15000,10000})using(var r=new Rig()){
                r.panel.Width=1920;r.panel.Height=1008;r.row=249;
                string key=distance==21000?"Q":distance==15000?"W":"E";
                int code=key[0];
                Equal(r.Step(100,distance),"verify_again");
                Equal(r.Step(200,distance),"selected_"+key);
                Equal(r.Step(300,distance),key);
                Equal(string.Join(",",r.events),"button.down1,button.up1,key.down"+code+",key.up"+code);
            }
            foreach(bool moved in new[]{true,false})using(var r=new Rig()){
                r.panel.Width=1920;r.panel.Height=1008;r.row=230;r.mode="W";
                Equal(r.Step(100,21000),"verify_again");
                Equal(r.Step(200,21000),"selected_Q");
                if(moved)r.row=249;
                Equal(r.Step(300,15000),moved?"selection_moved":"maintain");
                Equal(string.Join(",",r.events),"button.down1,button.up1");
            }
            foreach(int y in new[]{230,249,268}){
                if(MissionStage.CursorBlocksCombat(1608,y) || !MissionStage.CursorBlocksCombat(1508,y) ||
                   !MissionStage.CursorBlocksCombat(1700,y))throw new Exception("column");
                var click=new Map{{"kind","left"},{"x",1608},{"y",y}};
                MissionStage.KeepTypeCursor("normal",click);
                if(click.ContainsKey("moveAway"))throw new Exception("scope");
                MissionStage.KeepTypeCursor("[Combat15] test",click);
                if(!Equals(click.Get("moveAway"),false))throw new Exception("auto move");
                click["moveAway"]=true;
                MissionStage.KeepTypeCursor("[Combat15+MWD] test",click);
                if(!Equals(click.Get("moveAway"),false))throw new Exception("explicit move");
            }
            if(!MissionStage.CursorBlocksCombat(1608,210) || !MissionStage.CursorBlocksCombat(1608,287))
                throw new Exception("row bounds");
        }
        static void Names()
        {
            foreach(bool tooltip in new[]{false,true}){
                using(var b=new Bitmap(1920,1008))
                using(var src=new Bitmap("arcs/combat-reflexes/validator/upholder-"+(tooltip?"tooltip":"clear")+".png")){
                    using(var g=Graphics.FromImage(b))g.DrawImage(src,1920-src.Width,tooltip?14:0,src.Width,src.Height);
                    int left=CombatVision.ItemLeft(b);
                    Console.WriteLine("tooltip="+tooltip+" left="+left);
                    if(Math.Abs(left-1526)>1)throw new Exception("anchor");
                    var v=new CombatVision("Blood Upholder","test",Console.WriteLine);
                    Equal(v.CheckNames(b,left,tooltip?249:268,"BloodUpholder"),tooltip?"overview_occluded":null);
                    if(CombatVision.SelectedDistance(b,left)!=16000)throw new Exception("distance");
                    if(!tooltip){
                        Equal(v.CheckNames(b,left,249,"BloodUpholder"),"overview_name");
                        Equal(v.CheckNames(b,left,249,"BloodHerald"),"selected_name");
                    }
                }
            }
        }
        static void UpholderRows(){
            var v=new CombatVision("Blood Upholder","test",Console.WriteLine);
            int i=0;
            foreach(string file in new[]{"first","second","locked"}){
                using(var b=new Bitmap(1920,1008))
                using(var src=new Bitmap("arcs/combat-reflexes/validator/upholder-"+file+".png")){
                    using(var g=Graphics.FromImage(b))g.DrawImage(src,1220,0,700,330);
                    int row=230+i*19;
                    bool hit=v.UpholderRow(b,row);
                    bool other=v.UpholderRow(b,i==1?268:249);
                    if(!hit || other)throw new Exception("wrong template "+file);
                    Equal(v.CheckNames(b,CombatVision.ItemLeft(b),row,"BloodUpholder"),null);
                    i++;
                }
            }
        }
        static void PostInput(){
            using(var r=new Rig(false,"QWE",null,30000)){
                r.mode="Q"; r.analysisMs=445; r.inputMs=300;
                Equal(r.Step(5,3930,907),"verify_again");
                Equal(r.Step(455,3930,907),"E");
                // The first new capture starts 750ms after the preceding capture.
                Equal(r.Step(1205,null,907),"await_distance");
                Equal(r.Step(1655,5490,907),"verify_again");
                Equal(r.Step(2105,5490,907),"maintain");
                Equal(r.Step(2555,15000,0),"W");
                Equal(r.Step(3305,15000,0),"confirmed");
                r.CheckKeys("key.down69,key.up69,key.down87,key.up87");
            }
            foreach(int lag in new[]{0,501}){
                using(var r=new Rig()){
                    r.mode="Q"; r.inputMs=300;
                    Equal(r.Step(100,7000),"verify_again");
                    Equal(r.Step(200,7000),"E");
                    r.analysisMs=lag;
                    Equal(r.Step(lag==0?1001:501,7000),lag==0?"stale":"invalid_capture");
                    r.CheckKeys("key.down69,key.up69");
                }
            }
        }
        static void NumericGaps(){
            // Flight 34: E is visible but its range is unreadable beyond the HUD timeout.
            using(var r=new Rig(true,"QWE",null,30000)){
                r.mode="W";
                Equal(r.Step(100,11000),"verify_again");
                Equal(r.Step(200,8361),"E");
                r.unreadableKeep=true;
                for(int t=500;t<=3200;t+=300)Equal(r.Step(t,7355,-245),"await_range");
                r.CheckKeys("key.down69,key.up69");
                r.unreadableKeep=false;
                Equal(r.Step(3500,15000),"verify_again");
                Equal(r.Step(3800,15000),"W");
                r.CheckKeys("key.down69,key.up69,key.down87,key.up87");
            }
            using(var r=new Rig()){
                r.mode="Q";
                Equal(r.Step(100,15000),"verify_again");
                Equal(r.Step(200,15000),"W");
                for(int t=500;t<=3200;t+=300)Equal(r.Step(t,15000,0,90,null),"await_range");
                Equal(r.Step(3500,15000,0,90,30000),"hud_wrong_range");
                r.CheckKeys("key.down87,key.up87");
            }
            using(var r=new Rig(false,"QWE",null,30000)){
                r.mode="W";
                Equal(r.Step(100,20000,-1000),"verify_again");
                Equal(r.Step(200,20000,-1000),"maintain");
                Equal(r.Step(300,11000,1000),"maintain");
                Equal(r.Step(400,20000,0),"Q");
                r.CheckKeys("key.down81,key.up81");
            }
            var herald=new CombatVision("Blood Herald","test",Console.WriteLine);
            using(var blank=new Bitmap(290,75)){
                int range;
                Equal(herald.ReadMovement(blank,"BloodHerald",out range),"none");
                blank.SetPixel(145,22,Color.White);
                Equal(herald.ReadMovement(blank,"BloodHerald",out range),"?");
            }
            using(var panel=new Bitmap("arcs/combat-reflexes/movement/herald-panel.png")){
                int left=CombatVision.ItemLeft(panel);
                if(left!=1526 || !herald.ProbeLock(panel,left))throw new Exception("Herald lock");
                using(var g=Graphics.FromImage(panel))g.FillRectangle(Brushes.Black,1420,0,100,92);
                if(herald.ProbeLock(panel,left))throw new Exception("missing lock");
            }
            using(var hud=new Bitmap("arcs/combat-reflexes/movement/upholder-motion-live43.png")){
                int range;
                Equal(herald.ReadMovement(hud,"BloodUpholder",out range),"E");
                if(range!=30000)throw new Exception("Upholder 30");
                var timer=System.Diagnostics.Stopwatch.StartNew();
                for(int j=0;j<50;j++)
                    if(herald.ReadMovement(hud,"BloodUpholder",out range)!="E" || range!=30000)
                        throw new Exception("cached motion");
                Console.WriteLine("BENCH cached movement ms={0:F3}",timer.Elapsed.TotalMilliseconds/50);
                Equal(herald.ReadMovement(hud,"BloodHerald",out range),"?");
                using(var g=Graphics.FromImage(hud))g.Clear(Color.Black);
                Equal(herald.ReadMovement(hud,"BloodUpholder",out range),"none");
                if(range!=0)throw new Exception("stale movement");
            }
            foreach(var file in new[]{"herald-motion.png","herald-motion-live29.png"})
            using(var hud=new Bitmap("arcs/combat-reflexes/movement/"+file)){
                int range;
                Equal(herald.ReadMovement(hud,"BloodHerald",out range),"E");
                if(range!=30000)throw new Exception("Herald 30");
                using(var g=Graphics.FromImage(hud))g.FillRectangle(Brushes.Black,173,38,6,11);
                if(CombatVision.HeraldThirty(hud))throw new Exception("missing zero");
            }
            using(var img=new Bitmap("arcs/combat-reflexes/validator/keep-herald-30.png")){
                var reader=new CombatVision("Blood Herald","test",Console.WriteLine);
                int range;
                Equal(reader.ReadMovement(img,"BloodHerald",out range),"E");
                if(range!=30000)throw new Exception("recorded HUD");
                Equal(reader.ReadMovement(img,"BloodUpholder",out range),"?");
                if(CombatVision.HudRange(img,"-3ekrn",167,38)!=30000 ||
                   CombatVision.HudRange(img,"-20km",167,38)!=20000)throw new Exception("range crop");
            }
            using(var r=new Rig()){
                r.mode="W";
                Equal(r.Step(100,21000,0,90,null),"await_range");
                Equal(r.Step(200,21000),"verify_again");
                Equal(r.Step(300,21000,0,90,30000),"hud_wrong_range");
                r.CheckKeys("");
            }
            using(var r=new Rig(true)){
                r.mode="E";
                Equal(r.Step(100,7000),"verify_again");
                Equal(r.Step(200,7000),"MWD_active");
                for(int t=600;t<=2600;t+=400)Equal(r.Step(t,7000,null),"await_radial");
                Equal(r.Step(2700,null),"module_timeout");
                r.CheckKeys("key.down18,key.down112,key.up112,key.up18");
            }
            using(var r=new Rig()){
                Equal(r.Step(100,21000),"verify_again");
                Equal(r.Step(200,21000),"Q");
                r.mode="none"; // Key sent but the HUD never changed.
                for(int t=600;t<=1800;t+=400)Equal(r.Step(t,null),"await_distance");
                Equal(r.Step(2200,null),"hud_timeout");
                r.CheckKeys("key.down81,key.up81");
            }
            using(var r=new Rig(true)){
                r.mode="E";
                Equal(r.Step(100,7000),"verify_again");
                Equal(r.Step(200,7000,null),"await_radial");
                Equal(r.Step(300,null),"await_distance");
                Equal(r.Step(400,15000),"verify_again");
                r.CheckKeys("");
                Equal(r.Step(500,15000),"W");
                Equal(r.Step(600,null),"await_distance");
                Equal(r.Step(700,15000),"verify_again");
                r.CheckKeys("key.down87,key.up87");
            }
            using(var r=new Rig()){
                Equal(r.Step(100,null),"await_distance");
                r.selected=false;
                Equal(r.Step(200,null),"revoked");
                r.CheckKeys("");
            }
            using(var r=new Rig()){
                Equal(r.Step(100,8000,null),"await_radial");
                r.time=601;
                Equal(r.executor.Tick(),"stale");
                r.CheckKeys("");
            }
        }
        const string Archive="arcs/architecture-2/a2-07/fixtures/";
        static void ItemOcr(){
            var v=new CombatVision(PveManeuver.Target,"ocr",Console.WriteLine);
            int[] expected={5275,16000,4138,11000};
            int index=0;
            foreach(string id in new[]{"first","clear","second","locked"}){
                using(var src=new Bitmap("arcs/combat-reflexes/validator/upholder-"+id+".png"))
                foreach(int shift in new[]{0,-13})
                foreach(int panelX in new[]{1403,1526}){
                    using(var b=new Bitmap(1920,1008)){
                        using(var g=Graphics.FromImage(b))g.DrawImage(src,1920-src.Width+panelX-1526,shift,src.Width,src.Height);
                        int left=CombatVision.ItemLeft(b),top=CombatVision.ItemNameTop(b,left);
                        if(left!=panelX || top!=45+shift || !v.ItemName(b,left,top,"BloodUpholder") ||
                            v.ItemName(b,left,top,"BloodSeeker"))throw new Exception("panel anchor "+id+" "+top);
                        if(CombatNumbers.Selected(b,left+70,top+22)!=expected[index] ||
                            CombatVision.SelectedDistance(b,left)!=expected[index])throw new Exception("unit "+id);
                    }
                }
                index++;
            }
            foreach(int first in new[]{226,230}){
                using(var b=new Bitmap(1920,1008))
                using(var src=new Bitmap("arcs/combat-reflexes/validator/upholder-clear.png")){
                    using(var g=Graphics.FromImage(b))g.DrawImage(src,1920-src.Width,first-230,src.Width,src.Height);
                    int row=first+19;
                    if(CombatNumbers.OverviewDistance(b,row)!=15000)throw new Exception("two digits");
                    // Copy the leading 1 of 15 km one position to the left.
                    for(int y=row-7;y<=row+7;y++)for(int x=1427;x<1433;x++)b.SetPixel(x,y,b.GetPixel(x+6,y));
                    if(CombatNumbers.OverviewDistance(b,row)!=115000)throw new Exception("three digits");
                    using(var g=Graphics.FromImage(b))g.FillRectangle(Brushes.Black,1450,row-6,16,13);
                    if(CombatNumbers.OverviewDistance(b,row)!=null)throw new Exception("absent km");
                }
            }
            foreach(Rectangle missing in new[]{new Rectangle(1614,59,6,14),new Rectangle(1614,59,24,14),
                new Rectangle(1595,59,70,14),new Rectangle(1595,43,110,14),new Rectangle(1602,59,8,14),
                new Rectangle(1596,59,6,14)}){
                using(var b=new Bitmap(1920,1008))
                using(var src=new Bitmap("arcs/combat-reflexes/validator/upholder-clear.png")){
                    using(var g=Graphics.FromImage(b)){
                        g.DrawImage(src,1920-src.Width,0,src.Width,src.Height);
                        g.FillRectangle(Brushes.Black,missing);
                    }
                    int left=CombatVision.ItemLeft(b);
                    if(left==0 || CombatVision.SelectedDistance(b,left)!=0)throw new Exception("partial item "+missing);
                }
            }
        }
        static void RangeOcr(){
            var v=new CombatVision(PveManeuver.Target,"ocr",Console.WriteLine);
            foreach(bool orbit in new[]{false,true}){
                using(var b=new Bitmap(290,75))
                using(var src=new Bitmap(Archive+(orbit?"hud-114034.jpg":"hud-113953.jpg"))){
                    using(var g=Graphics.FromImage(b))g.DrawImage(src,50,-2,src.Width,src.Height);
                    int y=orbit?53:39,x=orbit?168:173,end=orbit?152:157;
                    int range;
                    Equal(v.ReadMovement(b,orbit?"BloodCollector":"BloodSeeker",out range),"?");
                    if(range!=0)throw new Exception("unverified addressee");
                    int[] pixels=new int[290*75];
                    for(int i=0;i<pixels.Length;i++)pixels[i]=b.GetPixel(i%290,i/290).ToArgb();
                    if(CombatVision.ResolveRange(b,pixels,y,end,"",-1,-1)!=(orbit?15000:30000))
                        throw new Exception("missing km");
                    if(CombatVision.ResolveRange(b,pixels,y,end,"-20km",x,y)!=0 ||
                       CombatVision.ResolveRange(b,pixels,y,end,orbit?"-30km":"-15km",x,y)!=0 ||
                       CombatVision.ResolveRange(b,pixels,y-16,end,"",-1,-1)!=0)
                        throw new Exception("contradictory range");
                    pixels[(y+3)*290+x-2]=Color.White.ToArgb();
                    if(CombatVision.ResolveRange(b,pixels,y,end,"",-1,-1)!=0)
                        throw new Exception("accepted a three-digit suffix");
                    if(CombatVision.ResolveRange(b,null,y,end,"-20km",x,y)!=20000)
                        throw new Exception("incorrectly normalised wrong setpoint");
                    // Keep the original mode and NPC but exchange only the range glyphs.
                    using(var other=new Bitmap("assets/combat/templates/range-"+(orbit?"30":"15")+".jpg"))
                    using(var g=Graphics.FromImage(b))
                        g.DrawImage(other,new Rectangle(x,y-1,33,13),orbit?123:118,orbit?40:54,33,13,GraphicsUnit.Pixel);
                    Equal(v.ReadMovement(b,orbit?"BloodSeeker":"BloodCollector",out range),orbit?"W":"E");
                    if(range!=(orbit?30000:15000))throw new Exception("wrong range hidden by mode");
                }
            }
        }
        static void OverviewBeltDistance(){
            var speeds=new[]{new[]{-204,80,5},new[]{-201,104,7},new[]{0,9,115},new[]{58,9,114}};
            // Manually read from the original OverviewCalibration PNGs, 2026-12-23.
            for(int id=64;id<=67;id++){
                var expected=id<66?new[]{113000,118000,118000}:new[]{112000,118000,119000};
                using(var frame=new Bitmap(1920,1008))
                using(var src=new Bitmap("arcs/combat-reflexes/overview-calibration/fixtures/pve-"+id+".png")){
                    using(var g=Graphics.FromImage(frame))g.DrawImage(src,CombatVision.CalibrationArea);
                    for(int i=0;i<3;i++){
                        int? d=CombatNumbers.OverviewDistance(frame,226+i*19);
                        if(d!=expected[i])throw new Exception("frame "+id+" row "+i+" read "+d+" expected "+expected[i]);
                    }
                    var contacts=CombatVision.ReadPirates(frame);
                    if(contacts==null || !contacts.Select(c=>c.Distance.GetValueOrDefault()).SequenceEqual(expected))
                        throw new Exception("combat distances "+id);
                    var info=Json.Parse(Json.Encode(CombatVision.CalibrateOverview(frame,120))).AsMap();
                    var rows=info.Items("rows",3);
                    if(!Equals(info["verified"],3) || !Equals(info["velocities"],3) ||
                        !rows.Select(r=>(int)r.AsMap()["radialMps"]).SequenceEqual(speeds[id-64]) ||
                        !rows.Select(r=>(int)r.AsMap()["distanceM"]).SequenceEqual(expected))
                        throw new Exception("calibration distances "+id);
                    using(var g=Graphics.FromImage(frame))g.FillRectangle(Brushes.Black,1439,256,7,16);
                    if(CombatNumbers.OverviewDistance(frame,264)!=null)throw new Exception("lost final digit accepted");
                }
            }
        }
        static void OverviewBeltRadial(){
            var speeds=new[]{new[]{0,186,155},new[]{0,185,155},new[]{0,183,156},new[]{0,182,156}};
            for(int id=5;id<=8;id++){
                var meters=new[]{77000,id==8?83000:82000,88000};
                using(var frame=new Bitmap(1920,1008))
                using(var src=new Bitmap("arcs/combat-reflexes/overview-calibration/fixtures/belt2-"+id+".png")){
                    using(var g=Graphics.FromImage(frame))g.DrawImage(src,CombatVision.CalibrationArea);
                    var contacts=CombatVision.ReadPirates(frame);
                    if(contacts==null || !contacts.Select(c=>c.Radial??int.MinValue).SequenceEqual(speeds[id-5]) ||
                       !contacts.Select(c=>c.Distance??0).SequenceEqual(meters))throw new Exception("combat readings "+id);
                    var info=Json.Parse(Json.Encode(CombatVision.CalibrateOverview(frame,120))).AsMap();
                    var rows=info.Items("rows",3);
                    if(!Equals(info["velocities"],3) || !rows.Select(r=>(int)r.AsMap()["radialMps"]).SequenceEqual(speeds[id-5]))
                        throw new Exception("calibration radial "+id);
                    using(var g=Graphics.FromImage(frame))g.FillRectangle(Brushes.Black,1788,237,8,36);
                    if(CombatNumbers.Radial(frame,245)!=null || CombatNumbers.Radial(frame,264)!=null)
                        throw new Exception("missing radial units accepted");
                }
            }
        }
        static void OverviewColumnShift(){
            using(var frame=new Bitmap(1920,1008))
            using(var src=new Bitmap("assets/combat/templates/upholder-clear.png")){
                using(var g=Graphics.FromImage(frame))g.DrawImage(src,1220,0,src.Width,src.Height);
                Func<Map> measure=()=>Json.Parse(Json.Encode(CombatVision.CalibrateOverview(frame,120))).AsMap();
                var original=measure();
                if(!Equals(original["verified"],3) || !Equals(original["distances"],3) || !Equals(original["velocities"],3) ||
                   !Equals(original["headers"].AsMap()["Type"].AsMap()["dx"],0))throw new Exception("calibration baseline");
                using(var g=Graphics.FromImage(frame)){
                    g.FillRectangle(Brushes.Black,1566,206,40,11);
                    g.DrawImage(src,new Rectangle(1574,206,22,11),346,206,22,11,GraphicsUnit.Pixel);
                }
                if(!Equals(measure()["headers"].AsMap()["Type"].AsMap()["dx"],-8))throw new Exception("calibration direction");
                using(var g=Graphics.FromImage(frame))g.FillRectangle(Brushes.Black,1376,200,544,86);
                var empty=measure();
                if(empty["headers"].AsMap()["Type"].AsMap()["dx"]!=null || !Equals(empty["verified"],0))
                    throw new Exception("calibration invented missing columns");
            }
            var cache=new CombatVision.PirateCache();
            using(var frame=new Bitmap(1920,1008))
            using(var src=new Bitmap(Archive+"overview-113953.jpg")){
                using(var g=Graphics.FromImage(frame))g.DrawImage(src,1390,214,src.Width,src.Height);
                var before=CombatVision.ReadPirates(frame,cache);
                if(before==null)throw new Exception("old Type layout");
                using(var text=frame.Clone(new Rectangle(1564,214,66,60),frame.PixelFormat))
                using(var g=Graphics.FromImage(frame)){
                    g.FillRectangle(Brushes.Black,1564,214,70,60);
                    g.DrawImage(text,1568,214,66,60);
                }
                var after=CombatVision.ReadPirates(frame,cache);
                if(after==null || !before.Select(r=>r.Name).SequenceEqual(after.Select(r=>r.Name)))
                    throw new Exception("Type shifted by 4 px");
                using(var g=Graphics.FromImage(frame))g.FillRectangle(Brushes.Black,1564,214,70,60);
                if(CombatVision.ReadPirates(frame,cache)!=null || !cache.Failure.Contains("field=type"))
                    throw new Exception("missing Type accepted");
            }
            ScanText.Word first;
            var words=new[]{
                new ScanText.Word{x=1,right=14,y=34,s="22"},
                new ScanText.Word{x=17,right=34,y=34,s="km"},
                new ScanText.Word{x=98,right=192,y=31,s="Approaching"},
                new ScanText.Word{x=115,right=144,y=54,s="Blood"}};
            Equal(CombatVision.MovementHeading(words,out first),"Approaching");
            words[1].right=42;
            Equal(CombatVision.MovementHeading(words,out first),"kmApproaching");
        }
        static void Motion15Hud(){
            // Frame 6 was a separate FULL after handoff. No internal frame was saved.
            const string npc="Sansha'sServant";
            const string dir="arcs/architecture-2/a2-08/ar-00/motion-15/";
            var vision=new CombatVision("Sansha's Servant","offline",Console.WriteLine,true);
            using(var crop=new Bitmap(dir+"servant-30-hud.png")){
                foreach(bool after in new[]{false,true}){
                    using(var b=new Bitmap(1920,1008))
                    using(var panel=new Bitmap(dir+(after?"after":"before")+"-panel.png")){
                        using(var g=Graphics.FromImage(b)){
                            g.DrawImage(panel,1376,0,panel.Width,panel.Height);
                            if(after)g.DrawImage(crop,815,742,crop.Width,crop.Height);
                        }
                        var data=vision.Read(b);
                        if(data==null || !Equals(data["row"],after?226:245))
                            throw new Exception("MOTION-15 row "+vision.Reason);
                        var frame=data["frame"].AsMap();
                        if(!Equals(frame["distance"],after?3362:6694) ||
                           !Equals(frame["mode"],after?"E":"none") ||
                           !Equals(frame["modeRange"],after?(int?)30000:null))
                            throw new Exception("MOTION-15 panel "+Json.Encode(frame));
                    }
                }
                int range;
                Equal(vision.ReadMovement(crop,npc,out range),"E");
                if(range!=30000)throw new Exception("MOTION-15 E read "+range);
                Equal(vision.ReadMovement(crop,"Sansha'sMinion",out range),"?");
                var pixels=Enumerable.Range(0,290*75).Select(i=>crop.GetPixel(i%290,i/290).ToArgb()).ToArray();
                foreach(string raw in new[]{"","-3Ø","-38km","-30km"})
                    if(CombatVision.ResolveRange(crop,pixels,37,161,raw,179,38)!=30000)
                        throw new Exception("MOTION-15 range "+raw);
                foreach(string raw in new[]{"-15km","-20km","-30m","-77km"})
                    if(CombatVision.ResolveRange(crop,pixels,37,161,raw,179,38)!=0)
                        throw new Exception("MOTION-15 contradictory range "+raw);
                foreach(int x in new[]{179,185,197,204}){
                    var damaged=(int[])pixels.Clone();
                    for(int y=37;y<50;y++)Array.Clear(damaged,290*y+x,5);
                    if(CombatVision.ResolveRange(crop,damaged,37,161,"",-1,-1)!=0 ||
                       CombatVision.ResolveRange(crop,damaged,37,161,"-38km",179,38)==30000)
                        throw new Exception("MOTION-15 accepted damaged range at "+x);
                }
                pixels[41*290+176]=Color.White.ToArgb();
                if(CombatVision.ResolveRange(crop,pixels,37,161,"-30km",179,38)!=0)
                    throw new Exception("MOTION-15 three-digit suffix");
            }
        }
        static void SanshaReplay(){
            Motion15Hud();
            const string id="Sansha'sMinion";
            foreach(int number in new[]{7,8}){
                using(var frame=new Bitmap(1920,1008))
                using(var panel=new Bitmap(Archive+"servant-"+number+"-panel.png"))
                using(var hud=new Bitmap(Archive+"servant-"+number+"-hud.png")){
                    using(var g=Graphics.FromImage(frame)){
                        g.DrawImage(panel,1376,0,panel.Width,panel.Height);
                        g.DrawImage(hud,815,742,hud.Width,hud.Height);
                    }
                    var servant=new CombatVision("Sansha's Servant","offline",s=>{},true);
                    int left=CombatVision.ItemLeft(frame),top=CombatVision.ItemNameTop(frame,left);
                    if(!servant.ItemName(frame,left,top,"Sansha'sServant") || servant.ItemName(frame,left,top,id))
                        throw new Exception("Servant on field frame "+number);
                    if(number==8){
                        if(servant.Read(frame)!=null)throw new Exception("accepted inherited 77 km");
                        Equal(servant.Reason,"hud_wrong_range");
                        var conflict=Json.Parse(Json.Encode(servant.HudRangeConflict)).AsMap();
                        if(!Equals(conflict["readM"],77000) || !Equals(conflict["expectedM"],30000) ||
                           !Equals(conflict["mode"],"E"))throw new Exception("missing 77 km diagnostic");
                    }
                    // Simulate stopping the inherited maneuver before a new band order.
                    using(var g=Graphics.FromImage(frame))g.FillRectangle(Brushes.Black,815,742,290,75);
                    var sample=servant.Read(frame);
                    if(servant.HudRangeConflict!=null)throw new Exception("stale range diagnostic");
                    if(sample==null || !Equals(sample["frame"].AsMap()["distance"],number==7?75000:62000))
                        throw new Exception("Servant after stop "+servant.Reason);
                    using(var g=Graphics.FromImage(frame))g.FillRectangle(Brushes.Black,left+130,top-2,29,14);
                    if(servant.ItemName(frame,left,top,"Sansha'sServant"))throw new Exception("damaged Servant");
                }
            }
            Console.WriteLine("PASS Servant: frames 7/8, 77 km guard, simulated stop, damaged name");
            var vision=new CombatVision("Sansha's Minion","offline",s=>{},true);
            var cache=new CombatVision.PirateCache();
            using(var frame=new Bitmap(1920,1008))
            using(var panel=new Bitmap(Archive+"sansha-39.png")){
                using(var g=Graphics.FromImage(frame))g.DrawImage(panel,1376,0,panel.Width,panel.Height);
                Equal(CombatVision.Pirate(frame,226,cache),id);
                Equal(CombatVision.Pirate(frame,245,cache),"Sansha'sServant");
                Equal(CombatVision.Pirate(frame,264,cache),id);
                if(CombatNumbers.OverviewDistance(frame,226)!=120000 || CombatNumbers.Radial(frame,226)!=-1756)
                    throw new Exception("Minion overview");
                if(vision.Read(frame)!=null)throw new Exception("double Minion");
                Equal(vision.Reason,"ambiguous_target");
                using(var item=new Bitmap(Archive+"sansha-43-item.png"))
                using(var check=new Bitmap(frame)){
                    int left=CombatVision.ItemLeft(check),top=CombatVision.ItemNameTop(check,left);
                    if(vision.ItemName(check,left,top,"Sansha'sServant"))throw new Exception("Servant on Minion");
                    using(var g=Graphics.FromImage(check))g.DrawImage(item,1376,0,item.Width,item.Height);
                    if(!vision.ItemName(check,left,top,"Sansha'sServant") || vision.ItemName(check,left,top,id)
                        || CombatVision.SelectedDistance(check,left,top)!=93000)throw new Exception("Servant selected item");
                }
                // Synthetic single target. Keep the different Sansha name next to it.
                using(var g=Graphics.FromImage(frame))g.FillRectangle(Brushes.Black,1376,255,544,19);
                var read=vision.Read(frame);
                if(read==null || !Equals(read["frame"].AsMap()["distance"],120000))
                    throw new Exception("single Minion "+vision.Reason);
                // Replace only the tail, leaving the common prefix and the other field intact.
                foreach(int x in new[]{1477,1566}){
                    using(var g=Graphics.FromImage(frame)){
                        g.DrawImage(panel,1376,0,panel.Width,panel.Height);
                        var tail=new Rectangle(x+47,220,x==1477?34:15,12);
                        g.DrawImage(panel,tail,tail.X-1376,239,tail.Width,12,GraphicsUnit.Pixel);
                    }
                    Equal(CombatVision.Pirate(frame,226,cache),null);
                }
            }
            foreach(string stamp in new[]{"3321","3325"}){
                using(var b=new Bitmap(1920,1008))
                using(var overview=new Bitmap(Archive+"sansha-"+stamp+"-0.jpg")){
                    using(var g=Graphics.FromImage(b))g.DrawImage(overview,1380,100,540,182);
                    Equal(CombatVision.Pirate(b,226),id);
                    if(CombatNumbers.OverviewDistance(b,226)!=(stamp=="3321"?4577:5978) ||
                        CombatNumbers.OverviewDistance(b,245)!=(stamp=="3321"?5421:6007))
                        throw new Exception("compact metres "+stamp);
                    foreach(int x in new[]{1429,1455})using(var damaged=new Bitmap(b)){
                        using(var g=Graphics.FromImage(damaged))g.FillRectangle(Brushes.Black,x,220,x==1429?2:10,13);
                        if(CombatNumbers.OverviewDistance(damaged,226)!=null)throw new Exception("partial metres");
                    }
                }
            }
            foreach(string stamp in new[]{"3325","3409"}){
                using(var crop=new Bitmap(290,75))
                using(var hud=new Bitmap(Archive+"sansha-"+stamp+"-1.jpg")){
                    using(var g=Graphics.FromImage(crop))g.DrawImage(hud,75,18,hud.Width,hud.Height);
                    int range;
                    Equal(vision.ReadMovement(crop,id,out range),stamp=="3325"?"W":"E");
                    if(range!=30000)throw new Exception("Minion range");
                    Equal(vision.ReadMovement(crop,"BloodCollector",out range),"?");
                    foreach(int x in new[]{132,176,183,196})using(var damaged=new Bitmap(crop)){
                        using(var g=Graphics.FromImage(damaged))g.FillRectangle(Brushes.Black,x,stamp=="3325"?51:37,7,14);
                        if(vision.ReadMovement(damaged,id,out range)!="?" && range==30000)
                            throw new Exception("Minion damaged detail "+x);
                    }
                }
            }
            Console.WriteLine("PASS Sansha Minion: identity, ambiguous selection, mixed labels, compact metres, W/E and damaged fields");
        }
        static void NpcReplay(){
            SanshaReplay();
            var reader=new CombatVision(PveManeuver.Target,"replay",Console.WriteLine);
            var cache=new CombatVision.PirateCache();
            string[] ids={"113926","113953","114015","114034","114042","114332"};
            int[] collector={1,1,2,0,2,2};
            int[] selected={-1,1,0,1,1,2};
            int[] km={19,20,26,31,32,35,19,20,26,13,16,16,11,14,20,13,18,28};
            // The highlighted Seeker in overview-114034.jpg reads -1,109 m/s.
            int?[] radial={-411,-1517,null,-547,-585,-575,3089,2204,2453,-1074,-1109,-1678,-1377,-1130,null,203,337,-808};
            for(int j=0;j<ids.Length;j++){
                string id=ids[j];
                using(var frame=new Bitmap(1920,1008))
                using(var overview=new Bitmap(Archive+"overview-"+id+".jpg")){
                    using(var g=Graphics.FromImage(frame))g.DrawImage(overview,1390,214,overview.Width,overview.Height);
                    var rows=CombatVision.ReadPirates(frame,cache);
                    if(rows==null)throw new Exception("missing NPC "+id);
                    for(int i=0;i<3;i++){
                        var c=rows[i];
                        Equal(c.Name,collector[j]==i?"BloodCollector":"BloodSeeker");
                        if(c.Row!=226+19*i || c.Selected!=(selected[j]==i) || c.Distance!=km[j*3+i]*1000 || c.Radial!=radial[j*3+i])
                            throw new Exception("measurement "+id+" "+c.Row+"/"+c.Distance+"/"+c.Radial);
                    }
                    Console.WriteLine("{0} {1}",id,string.Join(" ",rows.Select(c=>c.Row+"/"+c.Name+"/"+c.Distance+"/"+c.Radial+"/"+c.Selected)));
                    // Isolate the range planner from Selected Item on the archived Overview crops.
                    CombatReflex.Plan plan;
                    bool l1,clear;
                    var candidate=new PveManeuver(rows,null,true).RangeChoice(false,out plan,out l1,out clear);
                    if(j==0 ? candidate!=null : candidate==null || plan.Key!="E" ||
                        l1!=(j==4) || clear!=(j==1) ||
                        candidate.Row!=226+19*(j==1?1:0))
                        throw new Exception("MOTION-06 archive "+id);
                    if(j==3){
                        rows[1].Radial=null;
                        candidate=new PveManeuver(rows,null,true).RangeChoice(false,out plan,out l1,out clear);
                        if(!l1 || clear || candidate!=rows[0] || plan.Key!="E")
                            throw new Exception("distance-only after missing radial "+id);
                    }
                    if(j==5 || j==1){
                        // The recorded regions omit Selected Item. Reconstruct just
                        // that panel to exercise the selection gate on the replay.
                        using(var g=Graphics.FromImage(frame))
                        using(var pen=new Pen(Color.FromArgb(20,20,20)))
                        using(var f=new Font("Arial",13,GraphicsUnit.Pixel))
                        using(var hud=new Bitmap(Archive+"hud-"+id+".jpg")){
                            g.DrawLine(pen,1526,24,1526,136);
                            g.DrawString("Blood Collector",f,Brushes.White,1594,40);
                            g.DrawString(km[j*3+collector[j]]+" km",f,Brushes.White,1594,57);
                            g.DrawImage(hud,865,740,hud.Width,hud.Height);
                        }
                        var data=reader.Read(frame);
                        if(data==null)throw new Exception("replay "+reader.Reason);
                        var observation=(PveManeuver)data["group"];
                        string key;
                        var best=observation.Choose(0,out key);
                        if(!observation.Complete || best==null || best.Name!=(j==1?"BloodCollector":"BloodSeeker") || key!=(j==1?"Q":"W"))
                            throw new Exception("replay selection "+id+" "+key);
                    }
                    using(var g=Graphics.FromImage(frame))g.FillRectangle(Brushes.Black,1564,218,66,16);
                    if(CombatVision.ReadPirates(frame,cache)!=null)throw new Exception("unverified Type allowed");
                    // Leave the original hostile marker in place. Neither a player
                    // label nor an unrelated overview object is a catalog NPC.
                    foreach(string label in new[]{"Pilot","Stargate"}){
                        using(var g=Graphics.FromImage(frame))
                        using(var font=new Font("Arial",12,GraphicsUnit.Pixel)){
                            g.FillRectangle(Brushes.Black,1474,218,164,16);
                            g.DrawString(label,font,Brushes.White,1477,219);
                            g.DrawString(label,font,Brushes.White,1566,219);
                        }
                        if(CombatVision.ReadPirates(frame,cache)!=null)throw new Exception("classified "+label);
                    }
                }
            }
            foreach(string id in new[]{"113953","114034","114332"}){
                using(var frame=new Bitmap(290,75))
                using(var hud=new Bitmap(Archive+"hud-"+id+".jpg")){
                    using(var g=Graphics.FromImage(frame))g.DrawImage(hud,50,-2,hud.Width,hud.Height);
                    int range;
                    string mode=reader.ReadMovement(frame,id=="114034"?"BloodSeeker":"BloodCollector",out range);
                    Console.WriteLine("{0} {1}/{2}",id,mode,range);
                    Equal(mode,id=="114034"?"W":"E");
                    if(range!=(id=="114034"?15000:30000))throw new Exception("wrong range "+id);
                }
            }
        }
        static void GroupVision(){
            int[][] expectedRows={new[]{5402,8603,9249},new[]{5348,15000,15000},new[]{6278,3914,10000},new[]{4678,6706,11000}};
            int index=0;
            CombatVision.WarmPirates();
            var cache=new CombatVision.PirateCache();
            foreach(string fixture in new[]{"first","clear","second","locked"}){
                using(var b=new Bitmap(1920,1008))
                using(var src=new Bitmap("arcs/combat-reflexes/validator/upholder-"+fixture+".png")){
                    using(var g=Graphics.FromImage(b))g.DrawImage(src,1920-src.Width,0,src.Width,src.Height);
                    var contacts=CombatVision.ReadPirates(b,cache);
                    if(contacts==null)throw new Exception("NPC missing "+fixture);
                    if(Environment.GetEnvironmentVariable("EVEOS_GROUP_BENCH")=="1"){
                        var timer=System.Diagnostics.Stopwatch.StartNew();
                        for(int j=0;j<10;j++)
                            for(int y=230;y<=268;y+=19)CombatVision.Pirate(b,y);
                        double labels=timer.Elapsed.TotalMilliseconds/10;
                        timer.Restart();
                        for(int j=0;j<10;j++)CombatVision.ReadPirates(b);
                        double rows=timer.Elapsed.TotalMilliseconds/10;
                        timer.Restart();
                        for(int j=0;j<10;j++)CombatVision.ReadPirates(b,cache);
                        Console.WriteLine("BENCH {0} labels_ms={1:F2} rows_ms={2:F2} cached_ms={3:F2}",fixture,labels,rows,timer.Elapsed.TotalMilliseconds/10);
                    }
                    for(int i=0;i<3;i++){
                        Equal(contacts[i].Name,i==(index==2?2:1)?"BloodHerald":"BloodUpholder");
                        if(contacts[i].Distance!=expectedRows[index][i] || !contacts[i].Radial.HasValue)
                            throw new Exception("NPC measurement "+fixture);
                    }
                    if(index<=1){
                        var profile=HudProfile.Load();
                        using(var g=Graphics.FromImage(b)){
                            HudTests.PaintFixture(g,960+profile.Offset,1008-profile.Bottom,100,profile);
                            g.FillEllipse(Brushes.Orange,960+profile.Offset-29,1008-profile.Bottom-29,58,58);
                        }
                        var v=new CombatVision(PveManeuver.Target,"demo",Console.WriteLine);
                        using(var g=Graphics.FromImage(b))g.DrawImage(src,1920-src.Width,0,src.Width,src.Height);
                        var data=v.Read(b);
                        if(data==null)throw new Exception("group read: "+v.Reason);
                        var plan=(PveManeuver)data["group"];
                        string key;
                        var best=plan.Choose(200,out key);
                        if(index==0 && !plan.ItemMatches){
                            if(best!=null)throw new Exception("unverified selected distance");
                        }else if(best==null || best.Row!=230 || key!="E")throw new Exception("group frame decision");
                    }
                    index++;
                    using(var g=Graphics.FromImage(b))g.FillRectangle(Brushes.Black,1390,223,16,15);
                    if(CombatVision.ReadPirates(b,cache)!=null)throw new Exception("unverified icon");
                    using(var g=Graphics.FromImage(b))g.FillRectangle(Brushes.Black,1564,241,66,16);
                    if(CombatVision.Pirate(b,249,cache)!=null)throw new Exception("stale type");
                }
            }
        }
        static void TakeoverAfterClick(){
            using(var r=new Rig(false,"QWE",null,30000,true)){
                r.panel.Width=1920;r.panel.Height=1008;r.row=230;r.mode="W";
                r.group=new PveManeuver(new[]{
                    new PveContact{Row=230,Name="BloodUpholder",Selected=true,Distance=15000,Radial=0},
                    new PveContact{Row=249,Name="BloodHerald",Distance=16000,Radial=-2500},
                    new PveContact{Row=268,Name="BloodUpholder",Distance=27000,Radial=-50}
                },"BloodUpholder",true);
                Equal(r.Step(100,15000),"verify_again");
                Equal(r.Step(350,15000),"selected_E");
                Equal(string.Join(",",r.events),"button.down1,button.up1");
                r.permit.Stop(true);
                Equal(r.executor.Tick(),"revoked");
                if(!r.executor.Stopped || r.pilot.Current)throw new Exception("still active after takeover");
                Equal(string.Join(",",r.events),"button.down1,button.up1");
            }
        }
        static PveManeuver Pair(int a,int b,bool swapped=false,bool selectB=false,bool matches=true){
            return new PveManeuver(new[]{
                new PveContact{Row=swapped?249:230,Name="BloodUpholder",Selected=!selectB,Distance=a,Radial=0},
                new PveContact{Row=swapped?230:249,Name="BloodUpholder",Selected=selectB,Distance=b,Radial=0},
                new PveContact{Row=268,Name="BloodHerald",Distance=27000,Radial=0}
            },"BloodUpholder",matches);
        }
        static PveManeuver DistantOthers(int distance,int radial=0){
            return new PveManeuver(new[]{
                new PveContact{Row=230,Selected=true,Name="BloodCollector",Distance=distance,Radial=radial},
                new PveContact{Row=249,Name="BloodSeeker",Distance=distance+20000,Radial=0},
                new PveContact{Row=268,Name="BloodSeeker",Distance=distance+24000,Radial=0}
            },"BloodCollector",true);
        }
        static void SharedForecast(){
            var map=CombatReflex.Order.Astero("demo",PveManeuver.Target,"QWE",30000,"orbit");
            var order=CombatReflex.Order.Parse(map,0);
            foreach(var mode in new[]{"none","Q","W","E"})
            foreach(int d in new[]{13000,13001,13500,13999,14000,15000,17000,17001,17999,18000,30000})
            foreach(int radial in new[]{-1000,0,1000}){
                var one=order.Decide(d,radial,200,mode);
                CombatReflex.Plan plan;
                var best=DistantOthers(d,radial).Choose(order,200,mode,true,out plan);
                if(best==null || !best.Selected || one.ForecastM!=d+radial*17/10 ||
                    plan.ForecastM!=one.ForecastM)throw new Exception("prediction mismatch");
                bool early=one.Key=="Q" && d<18000 && mode!="Q";
                Equal(plan.Key,early?"W":one.Key);
            }
            Equal(order.Decide(13500,0,0,"E").Key,"E");
            Equal(order.Decide(14000,0,0,"E").Key,"W");
            Equal(order.Decide(17001,0,0,"Q").Key,"Q");
            Equal(order.Decide(17000,0,0,"Q").Key,"W");
            Equal(order.Decide(11000,1000,0,"W").Key,"W");
            Equal(order.Decide(20000,-1000,0,"W").Key,"W");
            Equal(order.Decide(16000,1933,0,"E").Key,"Q");
            CombatReflex.Plan decision;
            DistantOthers(16000,1933).Choose(order,0,"E",true,out decision);
            Equal(decision.Key,"W");
            DistantOthers(13500).Choose(order,0,"E",false,out decision);
            Equal(decision.Key,"W");
            var danger=DistantOthers(13500);
            danger.Contacts[1].Distance=13000;
            if(danger.Choose(order,0,"E",true,out decision).Selected || decision.Key!="E")
                throw new Exception("held E masked a closer threat");
            map["horizonMs"]=500;map["min"]=12000;map["max"]=21000;map["margin"]=500;
            order=CombatReflex.Order.Parse(map,0);
            DistantOthers(20000,1000).Choose(order,250,"E",true,out decision);
            if(decision.Key!="W" || decision.ForecastM!=20750)throw new Exception("order ignored");
        }
        static void BandResort(){
            const string click="button.down1,button.up1";
            foreach(string scenario in new[]{"continue","turn","gap","twice","other","focus","revoked","layout"})
            using(var r=new Rig(false,"WE",null,30000,false,"band")){
                r.mode="E";r.row=226;r.panel.Width=1920;r.panel.Height=1008;
                // MOTION-10 elapsed 15172, 15367, 15831. Only the continuation is synthetic.
                Equal(r.Step(100,17000,1719),"verify_again");
                Equal(r.Step(295,18000,1719),"selected_W");
                r.row=245;
                if(scenario=="other" || scenario=="focus" || scenario=="revoked" || scenario=="layout"){
                    if(scenario=="focus")r.focusSafe=false;
                    if(scenario=="revoked")r.selected=false;
                    if(scenario=="layout")r.row=249;
                    Equal(r.Step(759,18000,1719,90,30000,scenario=="other"?"B":null),
                          scenario=="other"?"target_unconfirmed":scenario=="focus"?"input_busy":
                          scenario=="revoked"?"revoked":"selection_moved");
                    Equal(string.Join(",",r.events),click);
                    continue;
                }
                bool gap=scenario=="gap";
                Equal(r.Step(759,18000,gap?(int?)null:1719),gap?"await_radial":"selection_recheck");
                Equal(string.Join(",",r.events),click);
                if(scenario=="twice")r.row=264;
                if(gap || scenario=="twice")Equal(r.Step(910,19000,1719),"verify_again");
                if(scenario=="turn"){
                    Equal(r.Step(1100,18000,-1200),"maintain");
                    Equal(string.Join(",",r.events),click);
                }else{
                    Equal(r.Step(1100,19000,1719),"selected_W");
                    Equal(string.Join(",",r.events),click+","+click);
                    Equal(r.Step(1300,19000,1719),"W");
                    Equal(r.Step(1500,20000,1719,90,30000),"confirmed");
                    Equal(string.Join(",",r.events),click+","+click+",key.down87,key.up87");
                }
                var stats=Json.Parse(Json.Encode(r.executor.RangeStats)).AsMap();
                if(!Equals(stats["cancelled"],1) || !Equals(stats["selectionRechecks"],1) ||
                   !Equals(stats["confirmedW"],scenario=="turn"?0:1))throw new Exception("resort stats");
            }
        }
        // Virtual clock, six 18–28 km cycles. Suppress the first observation
        // after EVERY key and one unrelated HUD sample every ten seconds.
        static void BandRecovery120(){
            using(var r=new Rig(false,"WE",null,30000,false,"band",120000)){
                r.row=245;r.panel.Width=1920;r.panel.Height=1008;
                string sent="";
                bool feedback=false;
                for(int ms=200;ms<120000;ms+=200){
                    r.time=ms;
                    r.permit.Pulse();
                    int t=ms%20000;
                    int d=18000+Math.Min(t,20000-t);
                    bool gap=feedback || ms%10000==7200;
                    var actual=r.mode;
                    int events=r.events.Count;
                    if(gap)r.mode="?";
                    string outcome=r.Step(ms,d,t<10000?1000:-1000,90,30000);
                    if(r.executor.Stopped)throw new Exception("band stopped at "+ms+" "+outcome);
                    if(gap){
                        Equal(outcome,"await_mode");
                        if(events!=r.events.Count)throw new Exception("input without mode "+ms);
                        r.mode=actual;
                    }
                    feedback=outcome=="W" || outcome=="E";
                    if(feedback)sent+=outcome;
                }
                r.time=120000;
                Equal(r.executor.Tick(),"expired");
                Equal(sent,"EWEWEWEWEWEWE");
                var stats=Json.Parse(Json.Encode(r.executor.RangeStats)).AsMap();
                if(!Equals(stats["modeGaps"],25) || !Equals(stats["confirmedE"],7) ||
                   !Equals(stats["confirmedW"],6) || r.events.Count(e=>e.StartsWith("key.down"))!=13)
                    throw new Exception("band recovery counts "+Json.Encode(stats));
                Console.WriteLine("Virtual band 120s "+Json.Encode(stats));
            }
        }
        static void Motion15C(){
            const string dir="arcs/architecture-2/a2-08/ar-00/motion-15c/";
            int read;
            using(var b=new Bitmap(dir+"after-hud.png")){
                var pixels=Enumerable.Range(0,290*75).Select(i=>b.GetPixel(i%290,i/290).ToArgb()).ToArray();
                // The retained FULL is a JPEG. Inject the inline OCR error
                // recorded by the lossless combat reader, without changing pixels.
                read=CombatVision.ResolveRange(b,pixels,37,161,"-32krn",179,38);
                if(read!=30000)throw new Exception("MOTION-15C setpoint "+read);
                foreach(int d in Enumerable.Range(0,10))
                    if(CombatVision.ResolveRange(b,pixels,37,161,"-3"+d+"km",179,38)!=30000)
                        throw new Exception("final digit conflict "+d);
            }
            // Put real 23 km and 32 km glyphs from the other panel on a
            // blank HUD line. A misleading 30 km text reading must not win.
            using(var panel=new Bitmap(dir+"before-panel.png"))
            foreach(int row in new[]{226,245}){
                using(var b=new Bitmap(290,75)){
                    for(int j=-8;j<=8;j++)for(int i=0;i<47;i++){
                        int g=Math.Max(0,panel.GetPixel(54+i,row+j).G-panel.GetPixel(32,row+j).G);
                        b.SetPixel(177+i,43+j,Color.FromArgb(g,g,g));
                    }
                    var pixels=Enumerable.Range(0,290*75).Select(i=>b.GetPixel(i%290,i/290).ToArgb()).ToArray();
                    Point at;
                    if(CombatNumbers.HudKilometers(pixels,39,161,out at)!=(row==226?23000:32000) ||
                       CombatVision.ResolveRange(b,pixels,39,161,"-30km",180,38)==30000)
                        throw new Exception("false 30 km row "+row);
                }
            }
            // Hybrid replay: CSV timings, row, distance, signed velocity.
            // Simulate the shortcut response with the measured setting above.
            var rows=System.IO.File.ReadLines(dir+"samples.csv").Select(s=>s.Split(',')).Where(f=>f[3]=="combat").ToArray();
            using(var r=new Rig(false,"WE",null,read,false,"band")){
                r.panel.Width=1920;r.panel.Height=1008;r.inputMs=200;
                foreach(var f in rows){
                    r.time=100+int.Parse(f[1])-int.Parse(rows[0][1]);
                    r.permit.Pulse();r.row=int.Parse(f[7]);
                    string result=r.Step((int)r.time,f[6]==""?(int?)null:int.Parse(f[6]),f[9]==""?(int?)null:int.Parse(f[9]));
                    if(r.executor.Stopped)throw new Exception("MOTION-15C "+result+" @"+f[1]);
                }
                var stats=Json.Parse(Json.Encode(r.executor.RangeStats)).AsMap();
                var coverage=stats["distanceOnly"].AsMap();
                if(rows.Length!=57 || !Equals(stats["confirmedE"],1) || !Equals(stats["rangeGaps"],0) ||
                   !Equals(coverage["observedMs"],11083) || !Equals(coverage["bandMs"],4869))
                    throw new Exception("MOTION-15C stats "+Json.Encode(stats));
                Equal(string.Join(",",r.events),"button.down1,button.up1,key.down69,key.up69");
                Console.WriteLine("MOTION-15C hybrid replay "+Json.Encode(stats));
            }
        }
        static void BandModeGap(){
            Motion15C();
            BandRecovery120();
            const string dir="arcs/architecture-2/a2-08/ar-00/motion-15b/";
            var vision=new CombatVision("Sansha's Servant","offline",Console.WriteLine,true);
            using(var b=new Bitmap(1920,1008))
            using(var hud=new Bitmap(dir+"after-hud.png"))
            using(var panel=new Bitmap(dir+"after-panel.png")){
                var profile=HudProfile.Load();
                using(var g=Graphics.FromImage(b)){
                    HudTests.PaintFixture(g,960+profile.Offset,1008-profile.Bottom,100,profile);
                    g.FillEllipse(Brushes.Orange,960+profile.Offset-29,1008-profile.Bottom-29,58,58);
                    g.DrawImage(panel,1376,0,panel.Width,panel.Height);
                    g.DrawImage(hud,815,742,hud.Width,hud.Height);
                }
                var data=vision.Read(b);
                if(data==null)throw new Exception("MOTION-15B "+vision.Reason);
                var obs=data["frame"].AsMap();
                Equal(obs.Str("mode"),"W");
                if(data.Get("hudGap")!=null || !Equals(obs["modeRange"],30000) ||
                   !Equals(obs["distance"],43000) || !Equals(obs["radial"],-1946))
                    throw new Exception("MOTION-15B "+Json.Encode(data));
                int range;
                Equal(vision.ReadMovement(hud,"Sansha'sMinion",out range),"?");
                using(var g=Graphics.FromImage(b))g.FillRectangle(Brushes.Black,815+126,742+51,36,13);
                data=vision.Read(b);
                if(data==null || data["frame"].AsMap().Str("mode")!="?")throw new Exception("damaged name accepted");
                using(var other=new Bitmap(Archive+"sansha-3325-1.jpg"))
                using(var g=Graphics.FromImage(b)){
                    g.FillRectangle(Brushes.Black,815,742,290,75);
                    g.DrawImage(other,new Rectangle(815+75,742+18,other.Width,57),0,0,other.Width,57,GraphicsUnit.Pixel);
                }
                if(vision.Read(b)!=null)throw new Exception("accepted Minion HUD for Servant");
                Equal(vision.Reason,"hud_other_target");
            }
            foreach(var scenario in new[]{"W","E","timeout","focus","target","range","stale","revoked"})
            using(var r=new Rig(false,"WE",null,30000,false,"band")){
                bool keep=scenario=="E";
                int d=keep?1888:48000;
                r.row=245;r.panel.Width=1920;r.panel.Height=1008;
                Equal(r.Step(100,d,-1511),"verify_again");
                Equal(r.Step(300,d,-1511),keep?"selected_E":"selected_W");
                Equal(r.Step(765,d,-1511),keep?"E":"W");
                var events=string.Join(",",r.events);
                Equal(events,"button.down1,button.up1,"+(keep?"key.down69,key.up69":"key.down87,key.up87"));
                r.mode="?";
                Equal(r.Step(1227,d,-1604),"await_mode");
                if(r.executor.LastCommand.modeSeen || r.executor.LastCommand.status!="pending")
                    throw new Exception("blind acknowledgement");
                if(scenario=="timeout"){
                    for(int t=1500;t<2765;t+=300)Equal(r.Step(t,d,-1604),"await_mode");
                    Equal(r.Step(2765,d,-1604),"hud_timeout");
                }else if(scenario=="focus"){r.focusSafe=false;Equal(r.Step(1480,d),"input_busy");}
                else if(scenario=="target")Equal(r.Step(1480,d,observedTarget:"B"),"target_unconfirmed");
                else if(scenario=="range"){r.mode="W";Equal(r.Step(1480,d,orbit:15000),"hud_wrong_range");}
                else if(scenario=="stale")Equal(r.Step(1728,d),"stale");
                else if(scenario=="revoked"){r.selected=false;Equal(r.Step(1480,d),"revoked");}
                else{
                    r.mode=scenario;
                    Equal(r.Step(1480,d,-1604,90,30000),"confirmed");
                    if(r.executor.LastCommand.status!="confirmed")throw new Exception("missing confirmation");
                    var stats=Json.Parse(Json.Encode(r.executor.RangeStats)).AsMap();
                    if(!Equals(stats["confirmed"+scenario],1) || !Equals(stats["gaps"],1) ||
                       !Equals(stats["observedMs"],665))throw new Exception("mode gap coverage "+Json.Encode(stats));
                    r.mode="?";
                    Equal(r.Step(1660,d),"await_mode");
                    r.mode=scenario;
                    Equal(r.Step(1850,d,0,90,30000),"verify_again");
                    Equal(r.Step(2050,d,0,90,30000),"maintain");
                }
                Equal(string.Join(",",r.events),events);
            }
            using(var r=new Rig(false,"WE",null,30000,false,"band")){
                r.mode="?";
                for(int t=100;t<1600;t+=300)Equal(r.Step(t,22000),"await_mode");
                Equal(r.Step(1600,22000),"hud_unstable");
                r.CheckKeys("");
            }
            using(var r=new Rig(false,"WE",null,30000,false,"band")){
                r.row=245;r.panel.Width=1920;r.panel.Height=1008;
                Equal(r.Step(100,48000),"verify_again");
                Equal(r.Step(300,48000),"selected_W");
                r.mode="?";
                Equal(r.Step(600,48000),"await_mode");
                r.mode="none";
                Equal(r.Step(800,48000),"verify_again");
                Equal(r.Step(1000,48000),"selected_W");
                Equal(string.Join(",",r.events),"button.down1,button.up1,button.down1,button.up1");
            }
        }
        static void Band(){
            BandModeGap();
            var args=new Map{{"frame",1},{"target","Blood Collector"},{"allowed","WE"},{"mwd",false},{"objective","band"}};
            if(MissionStage.ValidateCombat(args,"direct",1)!=10000)throw new Exception("band default");
            args["durationSec"]=120;
            if(MissionStage.ValidateCombat(args,"direct",1)!=120000 ||
               MissionStage.ValidateCombat(args,"[Combat15] trial",1)!=15000)throw new Exception("band budget");
            foreach(var bad in new[]{new Map{{"mwd",true}},new Map{{"target",PveManeuver.Target}},
                    new Map{{"allowed","QWE"}},new Map{{"durationSec",121}},new Map{{"durationSec",0}},
                    new Map{{"objective","keep"}}}){
                var copy=new Map(args);
                foreach(var entry in bad)copy[entry.Key]=entry.Value;
                try{MissionStage.ValidateCombat(copy,"direct",1);}
                catch(ArgumentException){continue;}
                catch(InvalidOperationException){continue;}
                throw new Exception("band accepted "+Json.Encode(bad));
            }
            using(var r=new Rig(false,"WE",null,30000,false,"band")){
                r.mode="W";r.row=230;r.panel.Width=1920;r.panel.Height=1008;
                Equal(r.Step(100,26000,-1179,90,30000),"verify_again");
                Equal(r.Step(300,26000,-1179,90,30000),"maintain");
                Equal(r.Step(500,22000,-1111,90,30000),"selected_E");
                Equal(r.Step(700,22000,-1111,90,30000),"E");
                Equal(r.Step(900,21000,-1111),"confirmed");
                Equal(r.Step(1100,19000,null),"await_radial");
                Equal(r.Step(1300,19000,1065),"verify_again");
                Equal(r.Step(1500,19000,1065),"maintain");
                Equal(r.Step(1800,22000,1612),"selected_W");
                Equal(r.Step(2100,22000,1612),"W");
                Equal(r.Step(2300,23000,1612,90,30000),"confirmed");
                Equal(string.Join(",",r.events),"button.down1,button.up1,key.down69,key.up69,button.down1,button.up1,key.down87,key.up87");
                var counts=Json.Parse(Json.Encode(r.executor.RangeStats)).AsMap();
                if(!Equals(counts["minimumM"],19000) || !Equals(counts["observedMs"],1800) ||
                   !Equals(counts["nearMs"],500) || !Equals(counts["bandMs"],1300))
                    throw new Exception("unexpected coverage "+Json.Encode(counts));
                foreach(string field in new[]{"sentE","sentW","confirmedE","confirmedW","gaps"})
                    if(!Equals(counts[field],1))throw new Exception(field);
            }
            using(var r=new Rig(false,"WE",null,30000,false,"band")){
                r.mode="W";
                Equal(r.Step(100,18000,-1000),"hud_wrong_range");
                r.CheckKeys("");
            }
        }
        static void Objectives(){
            foreach(bool group in new[]{false,true})
            foreach(string objective in new[]{"keep","orbit"})
            foreach(string keys in new[]{"WE","QWE"}){
                using(var r=new Rig(false,keys,null,30000,group,objective)){
                    r.mode="E";r.row=230;r.panel.Width=1920;r.panel.Height=1008;
                    if(group)r.group=DistantOthers(30000,-1000);
                    Equal(r.Step(100,30000,-1000),"verify_again");
                    string result=r.Step(400,30000,-1000);
                    if(objective=="keep"){
                        Equal(result,"maintain");
                        if(r.executor.Stopped || r.events.Count!=0)throw new Exception("keep generated input");
                    }else if(keys=="WE"){
                        Equal(result,"outside_delegation");
                        Equal(r.executor.RequiredKey,"Q");
                        if(!r.executor.Stopped || r.events.Count!=0)throw new Exception("unauthorized Q");
                    }else{
                        Equal(result,"selected_Q");
                        Equal(r.Step(700,30000,-1000),"Q");
                        Equal(String.Join(",",r.events),"button.down1,button.up1,key.down81,key.up81");
                    }
                    if(group && !r.log.Exists(s=>s.Contains("forecastM=28500")))throw new Exception("forecast log");
                }
            }
            using(var r=new Rig(false,"WE",null,30000,true,"keep")){
                r.row=230;r.mode="W";r.panel.Width=1920;r.panel.Height=1008;
                r.group=DistantOthers(15000);
                Equal(r.Step(100,15000),"verify_again");
                Equal(r.Step(400,15000),"selected_E");
                Equal(r.Step(700,15000),"E");
                Equal(r.Step(1000,15000),"confirmed");
                Equal(r.Step(1300,15000),"maintain");
                Equal(String.Join(",",r.events),RetreatEvents);
            }
        }
        static void RangeChoice(){
            CombatReflex.Plan plan;bool l1,clear;
            var g=Pair(28000,23000);
            g.Contacts[1].Radial=-1500;
            var choice=g.RangeChoice(false,out plan,out l1,out clear);
            if(l1 || clear || choice.Row!=249 || plan.ForecastM!=20000 || plan.Key!="E")throw new Exception("forecast gate");
            g.Contacts[1].Radial=-1499;
            g.RangeChoice(false,out plan,out l1,out clear);
            if(!clear)throw new Exception("outside threat gate");
            g=Pair(19000,17000);
            g.Contacts[1].Radial=-3000;
            g.Contacts[2].Radial=null;
            choice=g.RangeChoice(false,out plan,out l1,out clear);
            if(!l1 || clear || !choice.Selected || plan.ForecastM!=19000)throw new Exception("group fallback margin");
            if(g.RangeChoice(true,out plan,out l1,out clear).Selected)throw new Exception("recheck margin");
            g.Contacts[1].Distance=16999;
            if(g.RangeChoice(false,out plan,out l1,out clear).Selected)throw new Exception("fallback nearest");
            g.Contacts[2].Distance=null;
            if(g.RangeChoice(false,out plan,out l1,out clear)!=null)throw new Exception("partial group");
            CombatVision.WarmMovement();
            using(var black=new Bitmap(290,75)){
                int range;
                Equal(new CombatVision(PveManeuver.Target,"run",s=>{}).ReadMovement(black,null,out range),"none");
            }
        }
        static void OrbitHandoff(){
            var vision=new CombatVision(PveManeuver.Target,"handoff",Console.WriteLine);
            int reading;
            using(var crop=new Bitmap("arcs/combat-reflexes/overview-calibration/fixtures/orbit-handoff.png"))
                Equal(vision.ReadMovement(crop,"BloodCollector",out reading),"W");
            foreach(int? orbit in new int?[]{null,30000,15000}){
                using(var r=new Rig(false,"E",null,30000,true,"keep")){
                    r.row=230;r.mode="W";r.panel.Width=1920;r.panel.Height=1008;
                    r.group=Pair(22000,15000);
                    Equal(r.Step(100,null,orbit:orbit),"verify_again");
                    Equal(r.Step(350,null,orbit:orbit),"selected_E");
                    r.group=Pair(22000,15000,true,true);
                    Equal(r.Step(600,null,orbit:orbit),"E");
                    r.mode="W";
                    Equal(r.Step(850,null,orbit:orbit),"await_hud");
                    r.mode="E";r.unreadableKeep=true;
                    Equal(r.Step(1100,null),"await_range");
                    Equal(r.executor.LastCommand.status,"await_range");
                    r.unreadableKeep=false;
                    r.Step(1350,null);
                    Equal(r.executor.LastCommand.setpoint,"verified");
                    Equal(String.Join(",",r.events),RetreatEvents);
                }
            }
            using(var r=new Rig(false,"E",null,30000,true,"keep")){
                r.row=230;r.mode="E";r.group=DistantOthers(16000);
                Equal(r.Step(100,null),"verify_again");
                Equal(r.Step(350,null),"maintain");
                var stats=Json.Parse(Json.Encode(r.executor.RangeStats)).AsMap();
                if(!Equals(stats["maintained"],1) || !Equals(stats["proposed"],0) || !Equals(stats["quiet"],0))
                    throw new Exception("existing Keep must count as hold");
                Equal(String.Join(",",r.events),"");
            }
            using(var r=new Rig(false,"E",null,30000,true,"keep")){
                r.row=230;r.mode="W";r.group=DistantOthers(26000);
                for(int i=0;i<28;i++){
                    r.permit.Pulse();
                    string result=r.Step(100+i*240,null,orbit:null);
                    if(result!="verify_again" && result!="range_clear" && result!="range_watch")
                        throw new Exception("inherited orbit stalled "+result);
                }
                Equal(String.Join(",",r.events),"");
            }
            using(var r=new Rig(false,"WE",null,30000,true,"orbit")){
                r.row=230;r.mode="W";r.group=DistantOthers(15000);
                Equal(r.Step(100,null,orbit:null),"await_range");
                Equal(r.Step(350,null,orbit:30000),"hud_wrong_range");
                Equal(String.Join(",",r.events),"");
            }
        }
        static void RangeExecution(){
            OrbitHandoff();
            foreach(bool gap in new[]{false,true})using(var r=new Rig(false,"E",null,30000,true,"keep")){
                r.row=230;r.mode="none";r.panel.Width=1920;r.panel.Height=1008;
                r.group=Pair(22000,15000);
                if(gap)r.group.Contacts[1].Radial=null;
                Equal(r.Step(100,null),"verify_again");
                Equal(r.Step(350,null),"selected_E");
                r.group=Pair(22000,15000,true,true);
                if(gap)r.group.Contacts[1].Radial=null;
                Equal(r.Step(600,null),"E");
                Equal(r.Step(900,null),"mode_only");
                Equal(String.Join(",",r.events),RetreatEvents);
                var stats=Json.Parse(Json.Encode(r.executor.RangeStats)).AsMap();
                if(!Equals(stats[gap?"l1":"l2"],1) || !Equals(stats["rechecks"],1) ||
                    !Equals(stats["proposed"],1) || !Equals(stats["maintained"],0))throw new Exception("range stats");
            }
            using(var r=new Rig(false,"E",null,30000,true,"keep")){
                r.row=230;r.mode="none";r.group=Pair(22000,15000);
                r.panel.Width=1920;r.panel.Height=1008;
                Equal(r.Step(100,null),"verify_again");
                Equal(r.Step(350,null),"selected_E");
                r.group=Pair(22000,15000,true,false);
                Equal(r.Step(600,null),"group_recheck");
                Equal(r.Step(900,null),"verify_again");
                Equal(r.Step(1200,null),"range_watch");
                Equal(String.Join(",",r.events),"button.down1,button.up1");
            }
            using(var r=new Rig(false,"E",null,30000,true,"keep")){
                r.row=230;r.group=Pair(28000,26000);
                r.analysisMs=579;
                Equal(r.Step(20,null),"discard_initial_frame");
                r.analysisMs=0;
                Equal(r.Step(610,null),"verify_again");
                Equal(r.Step(910,null),"range_clear");
                Equal(r.Step(1210,null),"range_watch");
                Equal(r.Step(1610,null),"range_watch");
                Equal(r.Step(1910,null),"range_clear");
                r.analysisMs=501;
                Equal(r.Step(2210,null),"invalid_capture");
                Equal(String.Join(",",r.events),"");
            }
            using(var r=new Rig(false,"E",null,30000,true,"keep")){
                r.row=230;r.group=Pair(22000,15000);r.analysisMs=579;
                Equal(r.Step(20,null),"discard_initial_frame");
                Equal(r.Step(610,null),"invalid_capture");
                Equal(String.Join(",",r.events),"");
            }
        }
        static void GroupMargin(){
            string key;
            foreach(int d in new[]{10000,15000,22000}){
                string expected=d==10000?"E":d==15000?"W":"Q";
                var near=Pair(d+1000,d);
                if(!near.Choose(100,out key).Selected || key!=expected)throw new Exception("margin "+expected);
                var far=Pair(d+1001,d);
                if(far.Choose(100,out key).Selected || key!=expected)throw new Exception("switch "+expected);
            }
            if(Pair(13001,13000).Choose(100,out key).Selected || key!="E")throw new Exception("threat boundary");
            var closing=Pair(12000,12500);
            closing.Contacts[1].Radial=-1200;
            if(closing.Choose(100,out key).Selected || key!="E")throw new Exception("use forecast");
            var departing=Pair(17500,17000);
            departing.Contacts[0].Radial=departing.Contacts[1].Radial=1000;
            if(!departing.Choose(100,out key).Selected || key!="W")throw new Exception("departing orbit");
            departing.Contacts[1].Selected=true;
            if(departing.Choose(100,out key)!=null)throw new Exception("multiple highlights");
        }
        static void GroupResort(){
            using(var r=new Rig(false,"QWE",null,30000,true)){
                r.panel.Width=1920;r.panel.Height=1008;r.row=230;r.mode="E";
                r.group=Pair(10800,11000);
                Equal(r.Step(100,10800),"verify_again");
                for(int t=350;t<=1350;t+=250){
                    bool swapped=t%500==350;
                    r.group=Pair(10800,swapped?10400:11000,swapped);
                    Equal(r.Step(t,10800),"maintain_mode_only");
                }
                r.CheckKeys("");
                if(!r.log.Exists(s=>s.Contains("hudTarget=ambiguous")))throw new Exception("ambiguity not logged");
                // The other contact now wins by more than the margin. Follow the
                // verified selection after it changes row between click and key.
                r.group=Pair(10800,9400,true);
                Equal(r.Step(1600,10800),"verify_again");
                Equal(r.Step(1850,10800),"selected_E");
                r.group=Pair(10800,9400,false,true);
                Equal(r.Step(2100,9400),"E");
                r.group=Pair(10800,9400,true,true);
                Equal(r.Step(2350,9400),"mode_only");
                Equal(r.Step(2600,9400),"maintain_mode_only");
                Equal(string.Join(",",r.events),"button.down1,button.up1,key.down69,key.up69");
            }
        }
        static void GroupSelectionGuard(){
            // Click the nearer Upholder. The old highlight persists and the
            // selection margin now favours it. Never transfer the pending E.
            foreach(bool tie in new[]{false,true})using(var r=new Rig(false,"QWE",null,30000,true)){
                r.panel.Width=1920;r.panel.Height=1008;r.row=230;r.mode="E";
                r.group=Pair(12000,10000);
                Equal(r.Step(100,12000),"verify_again");
                Equal(r.Step(350,12000),"selected_E");
                r.group=Pair(12000,tie?12000:11000);
                Equal(r.Step(600,12000),"group_recheck");
                Equal(string.Join(",",r.events),"button.down1,button.up1");
            }
            // A successful click followed by an unreadable panel leaves the
            // old E on the HUD. It must not count as a hold on the new NPC.
            using(var r=new Rig(false,"QWE",null,30000,true)){
                r.panel.Width=1920;r.panel.Height=1008;r.row=230;r.mode="E";
                r.group=Pair(12000,8000);
                Equal(r.Step(100,12000),"verify_again");
                Equal(r.Step(350,12000),"selected_E");
                r.group=Pair(12000,8000,false,true,false);
                Equal(r.Step(600,8000),"group_recheck");
                r.group=Pair(12000,8000,false,true);
                Equal(r.Step(900,8000),"verify_again");
                Equal(r.Step(1200,8000),"selected_E");
                Equal(string.Join(",",r.events),"button.down1,button.up1,button.down1,button.up1");
                Equal(r.Step(1450,8000),"E");
                Equal(r.Step(1700,8000),"mode_only");
                Equal(r.Step(1950,8000),"maintain_mode_only");
            }
            foreach(bool mismatch in new[]{true,false})using(var r=new Rig(false,"QWE",null,30000,true)){
                r.panel.Width=1920;r.panel.Height=1008;r.row=230;r.mode="E";
                r.group=Pair(12000,8000);
                Equal(r.Step(100,12000),"verify_again");
                Equal(r.Step(350,12000),"selected_E");
                // Wrong selection with the same name, or an unverified Selected Item.
                r.group=Pair(12000,8000,true,mismatch,!mismatch);
                Equal(r.Step(600,12000),"group_recheck");
                Equal(string.Join(",",r.events),"button.down1,button.up1");
            }
        }
        static void GroupModeEvidence(){
            using(var r=new Rig(false,"QWE",null,30000,true)){
                r.row=230;r.mode="W";
                r.group=Pair(15000,15500);
                Equal(r.Step(100,15000),"verify_again");
                // More than the steady-orbit interval. A matching label alone
                // must never emit the maintain result used by orbit confirmation.
                for(int t=500;t<=3700;t+=400){
                    r.group=Pair(15000,15500,t%800==500);
                    Equal(r.Step(t,15000),"maintain_mode_only");
                    Equal(r.executor.GroupHudTarget,"ambiguous");
                }
                r.group=Pair(15000,15500,false,false,false);
                Equal(r.Step(3900,15000),"await_item");
                Equal(r.executor.GroupHudTarget,"unverified");
                r.CheckKeys("");
            }
            using(var r=new Rig(false,"QWE",null,30000,true)){
                r.row=230;r.mode="W";
                r.group=Pair(15000,15500);
                r.group.Contacts[1].Name="BloodDiviner";
                Equal(r.Step(100,15000),"verify_again");
                Equal(r.Step(400,15000),"maintain");
                Equal(r.executor.GroupHudTarget,"unique");
                r.CheckKeys("");
            }
        }
        static Rig SentRetreat(bool duplicate=false){
            var r=new Rig(false,"QWE",null,30000,true);
            try{
                r.panel.Width=1920;r.panel.Height=1008;r.row=230;r.mode="W";
                r.group=Pair(10000,15000);
                if(!duplicate)r.group.Contacts[1].Name="BloodDiviner";
                Equal(r.Step(100,10000),"verify_again");
                Equal(r.Step(400,10000),"selected_E");
                Equal(r.Step(700,10000),"E");
                Equal(r.executor.LastCommand.status,"pending");
                return r;
            }catch{r.Dispose();throw;}
        }
        const string RetreatEvents="button.down1,button.up1,key.down69,key.up69";
        static void IndependentFeedback(){
            foreach(bool duplicate in new[]{false,true})
            foreach(bool speed in new[]{false,true})using(var r=SentRetreat(duplicate)){
                var third=r.group.Contacts[2];
                if(speed)third.Radial=null;else third.Distance=null;
                string gap=speed?"await_radial":"await_distance";
                for(int t=1000;t<=2800;t+=300)Equal(r.Step(t,10000),gap);
                var report=Json.Parse(Json.Encode(r.executor.LastManeuver)).AsMap();
                Equal(report.Str("key"),"E");
                Equal(report.Str("npc"),"BloodUpholder");
                Equal(report.Str("status"),duplicate?"mode_only":"confirmed");
                Equal(report.Str("target"),duplicate?"ambiguous":"unique");
                Equal(report.Str("setpoint"),"verified");
                if(!Equals(report["modeSeen"],true) || r.executor.Stopped ||
                    r.log.Count(l=>l.StartsWith("combat feedback "))!=1)throw new Exception("feedback count");
                Equal(r.executor.ForecastGap,gap);
                third.Radial=0;third.Distance=27000;
                Equal(r.Step(3100,10000),"verify_again");
                Equal(r.Step(3400,10000),duplicate?"maintain_mode_only":"maintain");
                if(r.executor.WaitingMs!=0 || r.executor.ForecastGap!=null)throw new Exception("gap not cleared");
                Equal(String.Join(",",r.events),RetreatEvents);
            }
        }
        static void DisputedFeedback(){
            using(var r=SentRetreat()){
                r.unreadableKeep=true;
                for(int t=1000;t<=2800;t+=300)Equal(r.Step(t,10000),"await_range");
                var feedback=r.executor.LastCommand;
                if(!feedback.modeSeen || r.log.Any(l=>l.StartsWith("combat feedback ")))throw new Exception("premature acknowledgement");
                Equal(feedback.status,"await_range");
                Equal(feedback.setpoint,"unknown");
                r.unreadableKeep=false;
                Equal(r.Step(3100,10000),"verify_again");
                Equal(feedback.status,"confirmed");
                Equal(feedback.setpoint,"verified");
                Equal(String.Join(",",r.events),RetreatEvents);
            }
            using(var r=SentRetreat()){
                r.group.Contacts[0].Selected=false;
                r.group.Contacts[1].Selected=true;
                r.group.Contacts[2].Radial=null;
                for(int t=1000;t<=2500;t+=300)Equal(r.Step(t,10000),"await_radial");
                Equal(r.executor.LastCommand.target,"unverified");
                Equal(r.Step(2800,10000),"hud_timeout");
                Equal(String.Join(",",r.events),RetreatEvents);
            }
            using(var r=new Rig(false,"QWE",null,30000)){
                r.mode="E";
                Equal(r.Step(100,15000),"verify_again");
                Equal(r.Step(400,15000),"W");
                Equal(r.Step(700,15000,0,90,30000),"hud_wrong_range");
                Equal(r.executor.LastCommand.status,"conflict");
                r.CheckKeys("key.down87,key.up87");
            }
        }
        static void DecisionDeadline(){
            using(var r=new Rig(false,"QWE",null,30000,true)){
                r.row=230;r.mode="E";
                r.group=Pair(10000,15000);
                r.group.Contacts[1].Name="BloodDiviner";
                for(int t=100;t<=6100;t+=300){
                    r.permit.Pulse();
                    r.unreadableKeep=t%600==100;
                    r.group.Contacts[2].Radial=r.unreadableKeep?(int?)0:null;
                    Equal(r.Step(t,10000),t==6100?"decision_timeout":r.unreadableKeep?"await_range":"await_radial");
                }
                Equal(r.executor.WaitReason,"await_range");
                if(!r.executor.Stopped || r.executor.WaitingMs!=6000)throw new Exception("decision timeout");
                r.CheckKeys("");
            }
            using(var r=new Rig(false,"QWE",null,30000,true)){
                r.row=230;r.mode="W";
                r.group=Pair(15000,16000);
                r.group.Contacts[1].Name="BloodDiviner";
                r.group.Contacts[2].Radial=null;
                for(int t=100;t<=4900;t+=300){r.permit.Pulse();Equal(r.Step(t,15000),"await_radial");}
                r.group.Contacts[2].Radial=0;
                Equal(r.Step(5200,15000),"verify_again");
                for(int t=5500;t<=12700;t+=300){r.permit.Pulse();Equal(r.Step(t,15000),"maintain");}
                if(r.executor.Stopped || r.executor.WaitingMs!=0)throw new Exception("healthy hold expired");
                r.CheckKeys("");
            }
        }
        static void GroupMovement(){
            bool power;
            if(MissionStage.CombatDuration("[PvE120+MWD] test",out power)!=120000 || !power ||
               MissionStage.CombatDuration("[PvE120] test",out power)!=120000 || power ||
               MissionStage.GroupOrder("[Combat120] test"))throw new Exception("group scope");
            var a=new PveContact{Row=230,Name="BloodUpholder",Selected=true,Distance=15000,Radial=0};
            var b=new PveContact{Row=249,Name="BloodHerald",Distance=16000,Radial=-2500};
            var c=new PveContact{Row=268,Name="BloodUpholder",Distance=27000,Radial=-50};
            var contacts=new[]{a,b,c};
            var group=new PveManeuver(contacts,a.Name,true);
            var crossed=new PveManeuver(new[]{
                new PveContact{Name=c.Name,Row=230,Distance=27000,Radial=-50},
                new PveContact{Name=b.Name,Row=249,Distance=15000,Radial=-2500},
                new PveContact{Name=a.Name,Row=268,Distance=15000,Radial=0}},a.Name,true);
            if(!crossed.Continuous(group,400))throw new Exception("crossed NPCs");
            crossed.Contacts[2].Radial=6000;
            if(crossed.Continuous(group,400))throw new Exception("unverified jump");
            string key;
            if(group.Choose(200,out key)!=b || key!="E")throw new Exception("closing threat");
            using(var r=new Rig(false,"QWE",null,30000,true)){
                r.panel.Width=1920;r.panel.Height=1008;r.row=230;r.mode="W";r.group=group;
                Equal(r.Step(100,15000),"verify_again");
                Equal(r.Step(350,15000),"selected_E");
                b.Row=230;a.Row=249;
                Equal(r.Step(600,15000),"group_recheck");
                Equal(string.Join(",",r.events),"button.down1,button.up1");
                Equal(r.Step(850,15000),"verify_again");
                Equal(r.Step(1100,15000),"selected_E");
                b.Selected=true;a.Selected=false;
                Equal(r.Step(1350,16000),"E");
                Equal(r.Step(1600,16000),"await_hud");
                r.group=new PveManeuver(contacts,b.Name,true);
                Equal(r.Step(1850,16000),"confirmed");
                Equal(string.Join(",",r.events),"button.down1,button.up1,button.down1,button.up1,key.down69,key.up69");
            }
            b.Radial=0;b.Distance=17500;
            if(group.Choose(200,out key)!=a || key!="W")throw new Exception("orbit");
            a.Distance=30000;b.Distance=25000;
            if(group.Choose(200,out key)!=b || key!="Q")throw new Exception("approach");
            c.Radial=null;
            if(group.Choose(200,out key)!=null)throw new Exception("partial group");
            // Same maneuver, two different NPCs of the same type. Require a new
            // click and command even though the HUD text alone cannot distinguish them.
            a.Selected=true;b.Selected=false;
            c.Distance=8000;c.Radial=0;
            using(var r=new Rig(false,"QWE",null,30000,true)){
                r.panel.Width=1920;r.panel.Height=1008;r.row=a.Row;r.mode="E";r.group=group;
                Equal(r.Step(100,30000),"verify_again");
                Equal(r.Step(350,30000),"selected_E");
                var sim=Json.Parse(Json.Encode(r.panel.Describe())).AsMap()["simulation"].AsMap();
                if(!Equals(sim["cursorX"],1608) || !Equals(sim["cursorY"],268))throw new Exception("wrong Type cell");
                c.Selected=true;a.Selected=false;
                Equal(r.Step(600,8000),"E");
                Equal(r.Step(850,8000),"mode_only");
                r.group=new PveManeuver(contacts,a.Name,false);
                Equal(r.Step(1100,8000),"await_item");
                Equal(string.Join(",",r.events),"button.down1,button.up1,key.down69,key.up69");
            }
            foreach(string task in new[]{"[Combat120] Demo","[PvE120] Demo"}){
                using(var r=new Rig(false,"QWE",task)){
                    var args=new Map{{"target",task.StartsWith("[PvE")?"Blood Herald":PveManeuver.Target},
                        {"frame",r.stage.Frame},{"allowed","QWE"},{"mwd",false}};
                    try{r.stage.Invoke("scope","eveos_combat_reflex",args);throw new Exception("wrong scope accepted");}
                    catch(InvalidOperationException e){if(e.Message!="combat_scope")throw;}
                    r.CheckKeys("");
                }
            }
        }
        static void Radial(){
            OverviewBeltRadial();
            foreach(int sign in new[]{1,-1}){
                var vision=new CombatVision("Blood Herald","test",Console.WriteLine);
                if(vision.FilterRadial(sign*2433)!=sign*2433 ||
                   vision.FilterRadial(sign*3200)!=sign*3200 ||
                   vision.FilterRadial(sign*9200)!=null ||
                   vision.FilterRadial(sign*3300)!=sign*3300 ||
                   vision.FilterRadial(sign*5500)!=null ||
                   vision.FilterRadial(sign*5600)!=sign*5600)
                    throw new Exception("radial continuity");
            }
            using(var r=new Rig()){
                r.mode="W";
                Equal(r.Step(100,15000,2433),"verify_again");
                Equal(r.Step(200,15000,3200),"Q");
            }
            int?[][] expected={
                new int?[]{515,-1097,113},new int?[]{1010,60,276},new int?[]{-73,648,-612},
                new int?[]{615,1236,-731},new int?[]{-702,535,556},new int?[]{67,101,null}
            };
            int i=0;
            CombatNumbers.Warm();
            foreach(string file in new[]{"first","second","locked","clear","tooltip","pair"}){
                using(var b=new Bitmap(1920,1008))
                using(var src=new Bitmap("arcs/combat-reflexes/validator/"+(file=="pair"?"pair":"upholder-"+file)+".png")){
                    using(var g=Graphics.FromImage(b))g.DrawImage(src,file=="pair"?840:1920-src.Width,file=="tooltip"?14:file=="pair"?6:0,src.Width,src.Height);
                    for(int j=0;j<3;j++){
                        int? speed=CombatNumbers.Radial(b,230+j*19);
                        if(speed!=expected[i][j])throw new Exception(file+" row "+j+" speed "+speed);
                    }
                    if(i==0){
                        using(var g=Graphics.FromImage(b))g.FillRectangle(Brushes.Black,1746,221,50,19);
                        if(CombatNumbers.Radial(b,230)!=null)throw new Exception("empty became zero");
                    }
                    i++;
                }
            }
        }
        static void Vision()
        {
            if(!MissionStage.CursorBlocksCombat(1508,250) || !MissionStage.CursorBlocksCombat(1508,298) ||
               MissionStage.CursorBlocksCombat(980,480) || MissionStage.CursorBlocksCombat(1508,120))
                throw new Exception("overview hover guard");
            if(CombatVision.Distance("7061m")!=7061 || CombatVision.Distance("3,769m")!=3769 ||
               CombatVision.Distance("3769m")!=3769 || CombatVision.Distance("3769")!=0 ||
               CombatVision.Distance("3,76m")!=0 || CombatVision.Distance("15km")!=15000)
                throw new Exception("distance units");
            using(var b=new Bitmap(1920,1008)){
                var profile=HudProfile.Load();
                using(var g=Graphics.FromImage(b))
                using(var pair=new Bitmap("arcs/combat-reflexes/validator/pair.png"))
                using(var f=new Font("Arial",13,GraphicsUnit.Pixel)){
                    HudTests.PaintFixture(g,960+profile.Offset,1008-profile.Bottom,100,profile);
                    g.FillEllipse(Brushes.Orange,960+profile.Offset-29,1008-profile.Bottom-29,58,58);
                    g.DrawImage(pair,840,6,pair.Width,pair.Height);
                    g.FillRectangle(Brushes.Black,1409,259,60,19);
                    g.DrawString("45 km",f,Brushes.White,1425,259);
                    g.FillRectangle(Brushes.Black,1476,241,72,38);
                    g.DrawString("Approaching",f,Brushes.White,917,763);
                    g.DrawString("Blood Diviner",f,Brushes.White,917,785);
                }
                var v=new CombatVision("Blood Diviner","run",Console.WriteLine);
                Map data;
                using(var buffer=new System.IO.MemoryStream()){
                    b.Save(buffer,System.Drawing.Imaging.ImageFormat.Png);
                    data=v.Analyze(new Map{{"type","image"},{"mimeType","image/png"},
                        {"data",Convert.ToBase64String(buffer.ToArray())}});
                }
                if(data==null)throw new Exception(v.Reason);
                using(var noHud=(Bitmap)b.Clone()){
                    using(var g=Graphics.FromImage(noHud))g.FillRectangle(Brushes.Black,560,830,800,178);
                    var gap=v.Read(noHud);
                    if(gap==null || gap.Get("hudGap")==null)throw new Exception("missing HUD not identified");
                }
                var obs=data["frame"].AsMap();
                Equal(obs.Str("mode"),"Q");
                if(!Equals(obs.Get("distance"),30000) || !Equals(obs.Get("radial"),67))throw new Exception("kinematics");
                using(var g=Graphics.FromImage(b)){
                    g.FillRectangle(Brushes.Black,1410,221,57,19);
                    g.FillRectangle(Brushes.Black,1310,105,70,17);
                }
                var withoutRange=v.Read(b);
                if(withoutRange==null || !Equals(withoutRange["frame"].AsMap().Get("distance"),30000))
                    throw new Exception("selected item must be sufficient");

                using(var g=Graphics.FromImage(b))g.FillRectangle(Brushes.Black,1469,57,62,20);
                var missing=v.Read(b);
                if(missing==null || missing["frame"].AsMap().Get("distance")!=null)throw new Exception("missing selected distance");
                using(var g=Graphics.FromImage(b))g.FillRectangle(Brushes.Black,1290,0,110,130);
                if(v.Read(b)==null)throw new Exception("lock not required: "+v.Reason);
                using(var copy=b.Clone(new Rectangle(1477,224,62,12),b.PixelFormat))
                using(var g=Graphics.FromImage(b))g.DrawImageUnscaled(copy,1477,243);
                if(v.Read(b)!=null || v.Reason!="ambiguous_target")throw new Exception("ambiguous selection");
            }
        }
        static void Duration()
        {
            bool power;
            foreach(string invalid in new[]{null,"[Combat1200] x","[Combat120]x","x [Combat120+MWD] "}){
                if(MissionStage.CombatOrder(invalid))throw new Exception("invalid order");
            }
            foreach(int seconds in new[]{15,120})foreach(bool pulse in new[]{false,true}){
                string task="[Combat"+seconds+(pulse?"+MWD":"")+"] Demo";
                int limit=MissionStage.CombatDuration(task,out power);
                if(limit!=seconds*1000 || power!=pulse)throw new Exception("duration scope");
                var c=new CombatReflex();
                Func<Map,string> step=m=>Json.Parse(Json.Encode(c.Handle(m))).AsMap().Str("reason");
                Equal(step(new Map{{"op","start"},{"ms",0},{"run","run"},{"ship","317"},{"target","A"},
                    {"selection",1},{"revision",1},{"min",13000},{"max",18000},{"orbit",15000},{"keep",30000},
                    {"margin",1000},{"horizonMs",1500},{"ttlMs",limit},{"allowed","QWE"}}),"start");
                for(int ms=250;ms<=limit;ms+=250){
                    string expected=ms==limit?"expired":ms==250?"verify_again":"maintain";
                    Equal(step(new Map{{"op","frame"},{"ms",ms},{"captured",ms},{"run","run"},{"ship","317"},
                        {"selection",1},{"revision",1},{"target","A"},{"validation","shadow_match"},
                        {"focusSafe",true},{"mouseBusy",false},{"authority",true},{"distance",15000},{"radial",0},
                        {"mode","W"},{"modeTarget","A"},{"modeRange",15000}}),expected);
                }
            }
        }
        static void ToolEntry()
        {
            var catalog=PilotReports.Attach(MissionStage.Catalog(RolePolicy.Current));
            if(!catalog.Any(t=>t.AsMap().Str("name")=="eveos_combat_reflex"))throw new Exception("tool_missing");
            foreach(bool power in new[]{false,true}){
                using(var r=new Rig(false,"QWE","[Combat15] Demo")){
                    var input=new Map{{"target","Blood Upholder"},{"frame",r.stage.Frame},{"allowed","WE"},{"mwd",power}};
                    try {
                        string reply=Json.Encode(r.stage.Invoke("combat","eveos_combat_reflex",input));
                        Console.WriteLine(reply);
                        if(power || !reply.Contains("released") || !reply.Contains("freshFullFrameRequired"))
                            throw new Exception("bad_release");
                    } catch(InvalidOperationException e){
                        if(!power || e.Message!="combat_scope")throw;
                    }
                    r.CheckKeys("");
                }
            }
        }
        static void Safety()
        {
            using(var r=new Rig()){
                r.Step(100,10000);r.selected=false;
                Equal(r.Step(200,10000),"revoked");r.CheckKeys("");
            }
            using(var r=new Rig()){
                r.Step(100,10000);r.permit.Stop(true);
                Equal(r.executor.Tick(),"revoked");r.CheckKeys("");
            }
            using(var r=new Rig(false,"WE")){
                r.Step(100,21000);Equal(r.Step(200,21000),"outside_delegation");r.CheckKeys("");
            }
        }
        // This mode is run from a separate deployment with no research tree or device.
        static int AssetProbe(){
            try{
                CombatVision.WarmAssets();
                var reader=new CombatVision("Blood Herald","test",Console.WriteLine);
                foreach(string file in new[]{"first","clear","second","locked"}){
                    using(var b=new Bitmap(1920,1008))
                    using(var src=new Bitmap("fixtures/upholder-"+file+".png")){
                        using(var g=Graphics.FromImage(b))g.DrawImage(src,1920-src.Width,0,src.Width,src.Height);
                        var contacts=CombatVision.ReadPirates(b);
                        if(contacts==null)throw new Exception("missing contacts: "+file);
                        foreach(var c in contacts)
                            Console.WriteLine("{0},{1},{2},{3},{4}",file,c.Row,c.Name,c.Distance,c.Radial);
                    }
                }
                foreach(string file in new[]{"herald-motion","herald-motion-live29","upholder-motion-live43"}){
                    using(var b=new Bitmap("fixtures/"+file+".png")){
                        int range;
                        string name=file.StartsWith("herald")?"BloodHerald":"BloodUpholder";
                        var mode=reader.ReadMovement(b,name,out range);
                        Console.WriteLine("{0},{1},{2},{3}",file,name,mode,range);
                    }
                }
                return 0;
            }catch(Exception e){Console.WriteLine(e.Message);return 1;}
        }
        static int Main(string[] args)
        {
            if(args.Length==1 && args[0]=="--band-hud"){
                try{BandModeGap();Motion15Hud();Console.WriteLine("PASS MOTION-15 W/E and band HUD recovery");return 0;}
                catch(Exception e){Console.WriteLine("FAIL "+e);return 1;}
            }
            if(args.Length==2 && args[0]=="--band-image"){
                var vision=new CombatVision("Blood Collector","test",Console.WriteLine,true);
                using(var image=new Bitmap(args[1])){
                    var data=vision.Read(image);
                    if(data==null){Console.WriteLine(vision.Reason);return 1;}
                    Console.WriteLine(Json.Encode(data));
                    return 0;
                }
            }
            if(args.Length==1 && args[0]=="--assets")return AssetProbe();
            if(args.Length==1 && args[0]=="--npc"){NpcReplay();return 0;}
            if(args.Length==1 && args[0]=="--tactical"){
                TacticalVision();TacticalChoice();TacticalEntry();GroupSelectionGuard();
                Console.WriteLine("PASS tactical replay, selector, MCP shadow and click binding");return 0;
            }
            if(args.Length==1 && args[0]=="--shared"){
                foreach(int fps in new[]{5,10})using(var r=new Rig()){
                    Server.SharedRun(r.panel,r.pilot,fps,15000);
                }
                return 0;
            }
            if(args.Length!=0)return 2;
            int errors=0;
            foreach(Action run in new Action[]{HudTests.HugeBlocked,TacticalVision,TacticalChoice,TacticalEntry,BandResort,Band,OverviewBeltDistance,OverviewColumnShift,RangeChoice,RangeExecution,SharedForecast,Objectives,ItemOcr,RangeOcr,IndependentFeedback,DisputedFeedback,DecisionDeadline,Movement,Module,PulseNumericGaps,PulseFeedbackGaps,PulseGuards,ModeNoise,HudNoise,MissingFeedback,Handoff,LeaseExpiry,Safety,Duration,ToolEntry,ManeuverChanged,SelectionExpiry,TypeCursor,Names,UpholderRows,Radial,NumericGaps,PostInput,Vision,GroupVision,NpcReplay,GroupMovement,GroupMargin,GroupResort,GroupSelectionGuard,GroupModeEvidence,TakeoverAfterClick}){
                try{run();Console.WriteLine("PASS "+run.Method.Name);}
                catch(Exception e){errors++;Console.WriteLine("FAIL "+run.Method.Name+" "+e);}
            }
            return errors;
        }
    }
}
