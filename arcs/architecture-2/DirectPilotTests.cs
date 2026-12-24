using System;
using System.IO;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    sealed partial class Server
    {
        static void Check(bool ok,string name){
            if(!ok)throw new Exception(name);
            Console.WriteLine("PASS "+name);
        }
        static void Reject(Action attempt,string name){
            try{attempt();}catch(ArgumentException){Check(true,name);return;}
            catch(InvalidOperationException){Check(true,name);return;}
            throw new Exception(name);
        }
        static Map Metadata(object response)
        {
            var first=Json.Parse(Json.Encode(response)).AsMap().Items("content",16)[0].AsMap();
            return Json.Parse((string)first["text"]).AsMap();
        }
        static Map Evade(Session session,int frame)
        {
            return new Map{{"sessionId",session.Id},{"sourceFrameId",frame},{"operationId","evade-private"},
                {"command","keep_at_range"},{"x",900},{"y",226},{"waitAfterMs",0}};
        }
        static void TestOverviewCalibration()
        {
            var token=CancellationToken.None;
            var device=new Demo{Width=1920,Height=1008};
            var s=new Session("mouse",device,true,RolePolicy.Keys(),true);
            var server=new Server("mouse",s);
            var frame=Metadata(server.DirectCall("screenshot",new Map(),token,null));
            Check(!frame.ContainsKey("overviewCalibration"),"no calibration on FULL");
            var region=new Map{{"name","OverviewCalibration"},{"x",1376},{"y",140},{"width",544},{"height",146}};
            var diagnostic=Metadata(server.DirectCall("screenshot",new Map{{"format","png"},{"regions",new object[]{region}}},token,null));
            Check(diagnostic["overviewCalibration"].AsMap().Str("status")=="unsupported_geometry" &&
                Equals(diagnostic["inputEvents"],0),"calibration read only on unsupported DPI");
        }
        static void TestHoverContract()
        {
            var keys=new PilotRuntime(PilotProfile.Load("motion")).Keys;
            var s=new Session("mouse",new Demo{Width=1920,Height=1008},true,keys,true);
            var server=new Server("mouse",s);
            var tools=Json.Parse(Json.Encode(server.DirectCatalog(Tools.List("mouse","fast",keys,true,true))))
                .AsMap().Items("tools",64).Select(t=>t.AsMap());
            var hover=tools.Single(t=>t.Str("name")=="hover");
            Check(!hover["inputSchema"].AsMap()["properties"].AsMap().ContainsKey("operationId") &&
                ((string)hover["description"]).Contains("Omit operationId") &&
                tools.Single(t=>t.Str("name")=="click")["inputSchema"].AsMap().Items("required",16).Contains("operationId"),
                "motion hover and click have distinct contracts");
            Func<string,Map,Map> call=(tool,args)=>Metadata(server.DirectCall(tool,args,CancellationToken.None,null));
            var frame=call("screenshot",new Map());
            var a=new Map{{"sessionId",s.Id},{"sourceFrameId",frame["frameId"]},{"operationId","private-reference"},
                {"x",1640},{"y",117},{"waitAfterMs",950}};
            var rejected=call("hover",a);
            Check(rejected.Str("reason")=="unexpected_field" && Equals(rejected["inputEvents"],0) &&
                ((string)rejected["recovery"]).Contains("Hover rejects operationId") &&
                !Json.Encode(rejected).Contains("private-reference"),"hover error identifies field without value or movement");
            a.Remove("operationId");
            Check(call("hover",a).Str("reason")=="stale_frame","failed hover consumes source");
            a["sourceFrameId"]=call("screenshot",new Map())["frameId"];
            var result=call("hover",a);
            Check(result.Str("status")=="captured" && Equals(result["motion"].AsMap()["buttonEvents"],0) &&
                Equals(result["motion"].AsMap()["keyEvents"],0),"fresh hover on Demo without buttons or keys");
        }
        static void TestDirectGuard()
        {
            var token=CancellationToken.None;
            var device=new Demo();
            var s=new Session("mouse",device,true,RolePolicy.Keys(),true);
            var server=new Server("mouse",s);
            var frame=Metadata(server.DirectCall("screenshot",new Map(),token,null));
            var order=Evade(s,(int)frame["frameId"]);
            device.Move(51,58);
            var rejected=Metadata(server.DirectCall("shortcut",order,token,null));
            var guard=rejected["pointerGuard"].AsMap();
            Check(rejected.Str("reason")=="pointer_moved" && rejected.Str("status")=="rejected" &&
                (int)rejected["moveAttempts"]==0 && (int)rejected["inputEvents"]==0 && s.LostControl,"guard before move");
            Check(guard.Str("stage")=="move_start" && (int)guard["expectedX"]==50 && (int)guard["expectedY"]==60 &&
                (int)guard["actualX"]==51 && (int)guard["actualY"]==58 && (int)guard["dx"]==1 && (int)guard["dy"]==-2,
                "client coordinates from failed sample");
            var log=Directory.GetFiles(LogFiles.DirectoryPath,"guard-*.jsonl").Single();
            var line=File.ReadAllLines(log).Single();
            var record=Json.Parse(line).AsMap()["failure"].AsMap();
            Check(record.Str("tool")=="shortcut" && record.Str("command")=="keep_at_range" &&
                Equals(record["sourceFrameId"],frame["frameId"]) && record["cursorAgeMs"]!=null &&
                Json.Encode(record["pointerGuard"])==Json.Encode(guard) && !line.Contains("evade-private") &&
                !line.Contains("image") && !line.Contains("base64"),"minimal guard journal without debug");
            device.Move(50,60);
            var args=new Map{{"target","Blood Herald"},{"allowed","WE"},{"mwd",false},{"frame",1}};
            Check(Metadata(server.DirectCombat(args,token)).Str("reason")=="control_lost","loss precedes spent frame");
            var fresh=Metadata(server.DirectCall("screenshot",new Map(),token,null));
            args["frame"]=fresh["frameId"];
            var lost=Metadata(server.DirectCombat(args,token));
            Check(s.CurrentFull(s.DirectFrame) && lost.Str("reason")=="control_lost" &&
                lost.Str("cause")=="pointer_moved" && ((string)lost["recovery"]).Contains("operator"),"FULL cannot restore control");
            foreach(string name in new[]{"shortcut","click","press_key","focus_game","move_cursor","drone","dscan"}){
                var blocked=Metadata(server.DirectCall(name,Evade(s,s.DirectFrame),token,null));
                Check(blocked.Str("reason")=="control_lost" && (int)blocked["inputEvents"]==0,"locked "+name);
            }
            Check((bool)Metadata(server.DirectCall("get_window",new Map(),token,null))["controlLost"] &&
                File.ReadAllLines(log).Length==1,"read-only status and no duplicate incidents");
            foreach(var issue in new[]{"cursor_unavailable","point_obstructed"}){
                bool blocked=issue=="point_obstructed";
                try{
                    PointerFault.Check(null,"verify",50,60,blocked?(int?)50:null,blocked?(int?)60:null,blocked);
                    throw new Exception("missing guard fault");
                }catch(PointerFault ex){
                    var info=Json.Parse(Json.Encode(ex.Describe())).AsMap();
                    var other=new Session("mouse",new Demo(),true,RolePolicy.Keys(),true);
                    other.NoteGuardFailure(ex.Message);
                    Check(ex.Message==issue && other.LostControl && (blocked?Equals(info["dx"],0):info["actualX"]==null &&
                        info["dx"]==null),"distinguish "+issue);
                }
            }
            var next=new Session("mouse",device,true,RolePolicy.Keys(),true);
            var host=new Server("mouse",next);
            Check(Metadata(host.DirectCombat(args,token)).Str("reason")=="fresh_full_frame_required","new session requires FULL");
            var nextFrame=Metadata(host.DirectCall("screenshot",new Map(),token,null));
            Check(Metadata(host.DirectCall("shortcut",order,token,null)).Str("reason")=="wrong_session","old order rejected");
            var accepted=Metadata(host.DirectCall("shortcut",Evade(next,(int)nextFrame["frameId"]),token,null));
            Check(accepted.Str("status")=="captured" && (int)accepted["keyEvents"]==2 &&
                (int)accepted["buttonEvents"]==2 && !next.LostControl,"new session fresh explicit order");
            nextFrame=Metadata(host.DirectCall("screenshot",new Map(),token,null));
            device.AfterEffect=(kind,key)=>{if(kind=="key.down")device.Move(901,226);};
            var interrupted=Evade(next,(int)nextFrame["frameId"]);
            interrupted["operationId"]="after-down";
            var failed=Metadata(host.DirectCall("shortcut",interrupted,token,null));
            Check(failed.Str("status")=="unconfirmed" && failed.Str("reason")=="pointer_moved" &&
                (int)failed["keyEvents"]==2 && (int)failed["buttonEvents"]==0 && (bool)failed["releaseSucceeded"] &&
                !device.Held(69),"interrupted E released once without click");
            var journal=Json.Parse(File.ReadAllLines(log).Last()).AsMap()["failure"].AsMap();
            Check((int)journal["keyEvents"]==2 && (int)journal["buttonEvents"]==0 &&
                (bool)journal["releaseSucceeded"] && journal["pointerGuard"].AsMap().Str("stage")=="wait_at",
                "journal captures interruption after key down");
            using(var owner=new InputAuthority(5000,()=>0)){
                var panel=new Demo();
                PilotChannel ch=null;
                var permit=new FlightPermit(owner,t=>ch=owner.Grant("demo",1,"run",t,panel),line2=>{});
                permit.Claim(true);
                using(permit.OpenMission("direct",new PanelLink{Live=permit,MissionOrder="direct"})){
                    var observed=Metadata(ch.Call("screenshot",new Map()));
                    panel.Move(51,60);
                    var inner=Evade(s,(int)observed["frameId"]);
                    inner["sessionId"]=ch.SessionId;
                    var stopped=Metadata(ch.Call("shortcut",inner));
                    Check(stopped.Str("reason")=="pointer_moved" && (int)stopped["inputEvents"]==0 &&
                        owner.Mode==ControlMode.Paused,"inner lease paused before input");
                }
                permit.End();
                var parent=new Server("mouse",new Session("mouse",new Demo(),true,RolePolicy.Keys(),true));
                parent.InheritControlLoss(permit);
                // The one effect is the displacement injected via the bound Demo above.
                Check(parent.session.ControlLossReason=="pointer_moved" && owner.Effects==1 &&
                    Metadata(parent.DirectCombat(args,token)).Str("reason")=="control_lost","mission loss reaches parent");
                var renewed=new FlightPermit(owner,t=>owner.Grant("demo",2,"new",t,new Demo()),line2=>{});
                var reply=Metadata(DirectMission(renewed,"direct",args,token));
                Check(reply.Str("status")=="released" && renewed.ControlLossReason==null &&
                    parent.session.LostControl && owner.Mode==ControlMode.Paused,"fresh mission does not reopen old session");
            }
            var local=Environment.GetEnvironmentVariable("LOCALAPPDATA");
            try {
                Environment.SetEnvironmentVariable("LOCALAPPDATA",log);
                var panel=new Demo();
                var unlogged=new Session("mouse",panel,true,RolePolicy.Keys(),true);
                var baseline=Metadata(unlogged.Call("screenshot",new Map(),token));
                panel.Move(49,60);
                var refusal=Metadata(unlogged.Call("shortcut",Evade(unlogged,(int)baseline["frameId"]),token));
                Check(unlogged.LostControl && refusal.Str("reason")=="pointer_moved" && (int)refusal["inputEvents"]==0,
                    "journal unavailable still blocks input");
            }finally{Environment.SetEnvironmentVariable("LOCALAPPDATA",local);}
        }
        static void TestFocusReturn(){
            var token=CancellationToken.None;
            var d=new Demo();
            var s=new Session("mouse",d,true,RolePolicy.Keys(),true);
            var server=new Server("mouse",s);
            Func<string,Map,Map> call=(name,a)=>Metadata(server.DirectCall(name,a,token,null));
            var before=call("screenshot",new Map());
            var old=Evade(s,(int)before["frameId"]);
            d.InBackground=true;
            // Reproduce the timer-first failure from the field without starting a real timer.
            server.hudProfile=HudProfile.Load();
            server.hud=new ShipEvents();
            server.hudWidth=d.Width;server.hudHeight=d.Height;server.hudDpi=d.Dpi;
            server.hudTimer=new Timer(_=>{},null,Timeout.Infinite,Timeout.Infinite);
            server.scanTimer=new Timer(_=>{},null,Timeout.Infinite,Timeout.Infinite);
            server.droneTimer=new Timer(_=>{},null,Timeout.Infinite,Timeout.Infinite);
            long scheduled=0;
            server.HudTick(server.hudTimer,200,ref scheduled);
            var paused=call("get_window",new Map());
            Check(s.FocusPaused && Equals(paused["focusPaused"],true) && Equals(paused["controlLost"],false) &&
                server.hudTimer==null && server.hudPause=="focus_or_geometry_changed" && s.DirectFrame==0 &&
                d.InBackground,"HUD tick pauses without stealing focus");
            Check(server.scanTimer==null && server.droneTimer==null && server.dronePause!=null,
                "pause disarms old schedules");
            var trial=new Map{{"target","Blood NPC"},{"allowed","E"},{"objective","keep"},{"mwd",false},{"frame",before["frameId"]}};
            server.directOrder=DirectOrder("PvE120");
            Check(call("combat_reflex",trial).Str("reason")=="focus_paused" && server.directUsed==0 &&
                call("shortcut",old).Str("reason")=="focus_paused","pause blocks input and preserves unused trial");
            var rejected=call("screenshot",new Map());
            Check(rejected.Str("reason")=="wrong_foreground_client" && s.FocusPaused &&
                ((string)rejected["recovery"]).Contains("focus_game"),"inactive screenshot keeps recoverable pause");
            d.InBackground=false;
            call("screenshot",new Map());
            Check(s.FocusPaused && d.Held(69)==false && call("shortcut",old).Str("reason")=="focus_paused",
                "ordinary FULL cannot resume or replay");
            d.InBackground=true;
            d.Key(17,true);
            Check(call("focus_game",new Map()).Str("reason")=="modifier_held" && s.FocusPaused && d.InBackground,
                "operator modifier prevents refocus");
            d.Key(17,false);
            var returned=call("focus_game",new Map());
            Check(Equals(returned.Get("focusResumed"),true) && !d.InBackground && !s.LostControl &&
                s.CurrentFull((int)returned["frameId"]) && Equals(returned["sessionId"],s.Id) &&
                Equals(returned["keyEvents"],0) && Equals(returned["buttonEvents"],0) && server.hudTimer==null,
                "pilot focus_game returns fresh FULL in same session without restarting monitors");
            Check(call("shortcut",old).Str("reason")=="stale_frame","pre-pause input invalidated");
            var frame=call("screenshot",new Map());
            var next=Evade(s,(int)frame["frameId"]);
            next["operationId"]="new-after-focus";
            Check(call("shortcut",next).Str("status")=="captured","new decision after return");
            d.InBackground=true;
            call("screenshot",new Map());
            server.directUsed=1;
            call("focus_game",new Map());
            Check(!s.LostControl && call("combat_reflex",trial).Str("reason")=="order_used","focus does not renew used trial");
            d.AfterEffect=(kind,key)=>{if(kind=="key.down")d.InBackground=true;};
            var interrupted=Evade(s,(int)call("screenshot",new Map())["frameId"]);
            interrupted["operationId"]="interrupted-gesture";
            var result=call("shortcut",interrupted);
            Check(s.LostControl && !s.FocusPaused && !d.Held(69) && Equals(result["releaseSucceeded"],true) &&
                call("focus_game",new Map()).Str("reason")=="control_lost","focus lost during gesture remains hard stop");
            s.NoteGuardFailure("focus_lost",true);
            Check(!s.FocusPaused,"later passive event cannot downgrade hard stop");
            foreach(string issue in new[]{"geometry_changed","focus_or_geometry_changed","wrong_foreground_client","operator_input","pointer_moved"}){
                var another=new Session("mouse",new Demo(),true,RolePolicy.Keys(),true);
                var host=new Server("mouse",another);
                another.NoteGuardFailure("focus_lost",true);
                another.NoteGuardFailure(issue);
                Check(!another.FocusPaused && Metadata(host.DirectCall("focus_game",new Map(),token,null)).Str("reason")=="control_lost",
                    "pause escalates "+issue);
            }
            foreach(bool release in new[]{true,false}){
                var halted=new Session("mouse",new Demo(),true,RolePolicy.Keys(),true);
                var host=new Server("mouse",halted);
                halted.NoteGuardFailure("focus_lost",true);
                halted.StopScanFault(release);
                Check(Metadata(host.DirectCall("focus_game",new Map(),token,null)).Str("reason")=="stopped" &&
                    halted.Halted && halted.LostControl,"no return after stop releaseFailed="+release);
            }
            using(var owner=new InputAuthority(5000,()=>0)){
                PilotChannel ch=null;
                var permit=new FlightPermit(owner,t=>ch=owner.Grant("demo",1,"run",t,new Demo()),line=>{});
                permit.Claim(true);
                using(permit.OpenMission("direct",new PanelLink{Live=permit,MissionOrder="direct"})){
                    ch.NoteFocusLoss(); // ActiveWindow failed between combat ticks.
                }
                permit.End();
                var outer=new Session("mouse",new Demo{InBackground=true},true,RolePolicy.Keys(),true);
                var parent=new Server("mouse",outer);
                parent.InheritControlLoss(permit);
                Check(outer.FocusPaused && owner.Effects==0,"passive combat focus loss reaches parent as pause");
                var back=Metadata(parent.DirectCall("focus_game",new Map(),token,null));
                Check(Equals(back.Get("focusResumed"),true) && !outer.LostControl && owner.Mode==ControlMode.Paused,
                    "focus returns to pilot without reopening combat lease");
            }
        }
        static void TestSelectionPolicy(){
            const string baseYaml="version: 1\npilot: Test\nship: Test\nmission: test\nships:\n  Test: keyboard.json\n"+
                "capabilities:\n  range: [keep_at_range]\nmissions:\n  test: [range]\n";
            const string rules="targetSelection:\n  threatM: 20000\n  lookAheadMs: 2000\n  switchAdvantageM: 2000\n";
            Func<string,PilotRuntime> fromYaml=text=>new PilotRuntime(new PilotProfile(baseYaml+text,
                name=>File.ReadAllText(KeyboardProfile.PathName())));
            var initial=fromYaml("");
            var tuned=fromYaml(rules.Replace("switchAdvantageM: 2000","switchAdvantageM: 1000"));
            var rows=new[]{
                new OverviewContact{Row=229,Distance=26000,Radial=0,Selected=true,Icon=NpcIcon.SmallTriangle,Bracket=IncomingAggression.Aggressing},
                new OverviewContact{Row=248,Distance=24500,Radial=0,Icon=NpcIcon.SmallTriangle,Bracket=IncomingAggression.Aggressing}};
            Func<PilotRuntime,TargetSelector.Decision> decide=runtime=>{
                var selector=new TargetSelector(runtime.TargetSelection);
                selector.Observe(rows,0);
                return selector.Observe(rows,400);
            };
            Check(decide(initial).Reason=="keep_selection" && decide(tuned).Reason=="would_select",
                "1500 m gain: keep at 2000, switch at 1000");
            Check(tuned.TargetSelection.Briefing().Contains("1000 m") &&
                initial.Keys.Names.SequenceEqual(tuned.Keys.Names) && !tuned.Keys.AllowReflex,
                "pilot briefing changes without grants");
            Check(decide(fromYaml(rules.Replace("threatM: 20000","threatM: 25000"))).Reason=="would_select",
                "threat tier independent of switch margin");
            rows[1].Radial=-500;
            Check(decide(initial).Reason=="would_select" &&
                decide(fromYaml(rules.Replace("lookAheadMs: 2000","lookAheadMs: 0"))).Reason=="keep_selection",
                "forecast window changes ranking");
            rows[1].Radial=null;
            Check(decide(initial).DistanceOnly && decide(initial).Reason=="keep_selection","missing radial remains unknown");
            foreach(string bad in new[]{rules.Replace("2000\n","-1\n"),rules.Replace("Ms: 2000","Ms: 5001"),
                rules.Replace("threatM:","unknown:"),rules+"  threatM: 10\n","targetSelection:\n"}){
                try{fromYaml(bad);throw new Exception("invalid targeting profile accepted");}
                catch(InvalidDataException){}
            }
            Check(true,"invalid targeting profile rejected");
        }
        internal static void DemoRestrictedProfile()
        {
            TestSelectionPolicy();
            var runtime=new PilotRuntime(PilotProfile.Load("shadow-03"));
            var keys=runtime.Keys;
            PilotRuntime.ConfigureDirect(runtime);
            Check(Prompts.PilotInstructions(true,true,true).Contains(runtime.TargetSelection.Briefing()),
                "Flight pilot receives validated selection policy");
            var host=new Server("mouse",new Session("mouse",new Demo(),true,keys,true));
            var direct=Json.Parse(Json.Encode(host.DirectCatalog(Tools.List("mouse","fast",keys,true,true)))).AsMap();
            var tools=direct.Items("tools",64).Select(t=>t.AsMap()).ToArray();
            var flight=MissionStage.Catalog(RolePolicy.Current).Select(t=>Json.Parse(Json.Encode(t)).AsMap().Str("name")).ToArray();
            foreach(string name in new[]{"combat_reflex","type_bookmark","dscan","drone"}){
                Check(!tools.Any(t=>t.Str("name")==name) && !flight.Contains("eveos_"+name) &&
                    !MissionStage.Allowed("eveos_"+name,RolePolicy.Current),"profile denies "+name);
            }
            var props=tools.Single(t=>t.Str("name")=="press_key")["inputSchema"].AsMap()["properties"].AsMap();
            Check(!props.ContainsKey("module") && props["key"].AsMap().Items("enum",1).Single().Equals("E"),
                "profile MCP schema has E only");
            Check(flight.Contains("eveos_shortcut") && flight.Contains("eveos_ship_telemetry") &&
                Object.ReferenceEquals(keys,RolePolicy.Keys()),"shared pilot profile");
        }
        internal static void DemoDirect()
        {
            TestOverviewCalibration();
            TestHoverContract();
            TestDirectGuard();
            TestFocusReturn();
            var keys=RolePolicy.Keys();
            var s=new Session("mouse",new Demo(),true,keys,true);
            var server=new Server("mouse",s);
            var catalog=Json.Parse(Json.Encode(server.DirectCatalog(Tools.List("mouse","fast",keys,true,true)))).AsMap();
            var tools=catalog.Items("tools",64).Select(t=>t.AsMap().Str("name")).ToArray();
            var flight=MissionStage.Catalog(RolePolicy.Current).Select(t=>Json.Parse(Json.Encode(t)).AsMap().Str("name")).ToArray();
            foreach(var name in new[]{"ship_telemetry","drone","dscan","hacking_vision","combat_reflex"})
                Check(tools.Contains(name) && flight.Contains("eveos_"+name),name);
            Check(tools.Select(n=>"eveos_"+n).OrderBy(n=>n).SequenceEqual(flight.OrderBy(n=>n)),"catalog parity");
            var policy=File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","pilot-control","permissions.json"));
            foreach(var permission in new[]{"dispatch_pilot","click","press_key","shortcut","screenshot","get_window"}){
                var reduced=RolePolicy.Parse(policy.Replace("\""+permission+"\",",""));
                Check(!MissionStage.Allowed("eveos_combat_reflex",reduced),"deny without "+permission);
            }
            var args=new Map{{"target","Blood Herald"},{"allowed","WE"},{"mwd",false},{"frame",7}};
            Check(Json.Encode(server.DirectCombat(args,CancellationToken.None)).Contains("fresh_full_frame_required"),"default pilot requires frame, no flag");
            const string observe="[Observe] Test";
            Check(MissionStage.Catalog(RolePolicy.Current,observe).Length==2,"observer catalog");
            Reject(()=>MissionStage.ValidateCombat(args,observe,7),"observe cannot delegate");
            Reject(()=>MissionStage.ValidateCombat(args,"[Combat1200] x",7),"invalid trial cannot fall through");
            Reject(()=>MissionStage.ValidateCombat(args,null,7),"missing order");
            Check(MissionStage.ValidateCombat(args,"Maneuver",7)>120000,"regular mission");
            foreach(string schema in new[]{Json.Encode(server.DirectCatalog(Tools.List("mouse","fast",keys,true,true))),
                Json.Encode(MissionStage.Catalog(RolePolicy.Current))})
                Check(schema.Contains("\"objective\"") && schema.Contains("\"orbit\"") &&
                    schema.Contains("\"keep\""),"objective in pilot tools");
            var keep=new Map(args){{"objective","keep"}};
            var range=new Map(keep);
            range["allowed"]="E";
            Reject(()=>MissionStage.ValidateCombat(range,"direct",7),"E alone requires group");
            range["target"]=PveManeuver.Target;
            Check(MissionStage.ValidateCombat(range,"direct",7)>0 &&
                MissionStage.ValidateCombat(range,DirectOrder("PvE120"),7)==120000,"MOTION-06 direct and trial");
            Reject(()=>MissionStage.ValidateCombat(range,observe,7),"E observe");
            var minimal=RolePolicy.Parse(policy.Replace("\"maneuver\", \"group\", \"mwd\"","\"maneuver\""));
            Reject(()=>MissionStage.ValidateCombat(range,"direct",7,minimal),"E requires group authority");
            Reject(()=>MissionStage.ValidateCombat(range,"direct",8),"E source");
            range["mwd"]=true;
            Reject(()=>MissionStage.ValidateCombat(range,"direct",7),"E cannot delegate MWD");
            range["mwd"]=false;range["objective"]="orbit";
            Reject(()=>MissionStage.ValidateCombat(range,"direct",7),"E requires keep");
            Check(MissionStage.ValidateCombat(keep,"direct",7)>0 &&
                MissionStage.ValidateCombat(keep,DirectOrder("Combat15"),7)==15000,"keep preserves scope");
            Reject(()=>MissionStage.ValidateCombat(keep,observe,7),"keep cannot override observe");
            keep["allowed"]="W";
            Reject(()=>MissionStage.ValidateCombat(keep,"direct",7),"keep requires E");
            keep["objective"]="orbit";
            Check(MissionStage.ValidateCombat(keep,"direct",7)>0,"orbit accepts W");
            keep["objective"]="approach";
            Reject(()=>MissionStage.ValidateCombat(keep,"direct",7),"unknown objective");
            foreach(var npc in new[]{"Blood Seeker","Blood Collector",PveManeuver.CatalogGroup}){
                args["target"]=npc;
                Check(Json.Encode(server.DirectCatalog(Tools.List("mouse","fast",keys,true,true))).Contains(npc) &&
                    Json.Encode(MissionStage.Catalog(RolePolicy.Current)).Contains(npc) &&
                    MissionStage.ValidateCombat(args,"direct",7)>0,"catalog "+npc);
            }
            Reject(()=>MissionStage.ValidateCombat(args,"direct",7,minimal),"catalog group right required");
            Reject(()=>MissionStage.ValidateCombat(args,DirectOrder("PvE120"),7),"trial group not widened");
            args["target"]="Blood Unknown";
            Reject(()=>MissionStage.ValidateCombat(args,"direct",7),"unknown name");
            Check(!MissionStage.Allowed("eveos_combat_reflex",RolePolicy.Parse(policy.Replace("\"maneuver\", ",""))),"disabled reflex");
            args["target"]=PveManeuver.Target;
            Reject(()=>MissionStage.ValidateCombat(args,"Maneuver",7,minimal),"no group right");
            Check(MissionStage.ValidateCombat(args,"direct",7)>120000,"pilot chooses group");
            args["mwd"]=true;
            Reject(()=>MissionStage.ValidateCombat(args,"direct",7,minimal),"no group or module right");
            args["target"]="Blood Herald";
            Reject(()=>MissionStage.ValidateCombat(args,"direct",7,minimal),"no module right");
            Check(MissionStage.ValidateCombat(args,"direct",7)>120000,"pilot chooses MWD");
            args["mwd"]=false;
            Check(MissionStage.ReviewBudget(280000)==5000 && MissionStage.ReviewBudget(300000)==0,"mission budget");
            var orbit=new MissionStage.MovementConfirmation();
            for(int ms=0;ms<3000;ms+=250)if(orbit.Ready(ms,true))throw new Exception("early orbit");
            Check(!orbit.Ready(3000,false) && !orbit.Ready(3250,true) && !orbit.Ready(4000,true),"orbit gap");
            for(int ms=4250;ms<7000;ms+=250)orbit.Ready(ms,true);
            Check(orbit.Ready(7000,true),"orbit settled");
            Reject(()=>DirectOrder("Combat15] extra"),"unknown scope");
            server.directOrder=DirectOrder("Combat15");
            server.reason="dscan_alert";
            Check(Json.Encode(server.DirectCombat(args,CancellationToken.None)).Contains("dscan_alert") && server.Alert,"D-scan interlock");
            server.reason=null;
            Check(Json.Encode(server.DirectCombat(args,CancellationToken.None)).Contains("fresh_full_frame_required"),"no frame");
            s.Call("screenshot",new Map(),CancellationToken.None,null);
            Check(s.CurrentFull(s.DirectFrame),"full frame");
            var bandTrial=new Map{{"frame",s.DirectFrame},{"target","Blood Collector"},{"objective","band"},
                {"allowed","WE"},{"mwd",false},{"durationSec",120}};
            server.directOrder=null;
            var shadow=new Map(bandTrial);
            shadow["target"]=TargetSelector.Target;
            Check(MissionStage.ValidateCombat(shadow,"direct",s.DirectFrame)==120000 &&
                Json.Encode(server.DirectCatalog(Tools.List("mouse","fast",keys,true,true))).Contains(TargetSelector.Target),
                "regular shadow catalog");
            Reject(()=>MissionStage.ValidateCombat(shadow,"direct",s.DirectFrame,minimal),"shadow group authorization");
            var invalidBand=new Map(bandTrial);
            invalidBand["target"]=PveManeuver.CatalogGroup;
            var trace=new CallTrace(null,20,System.Diagnostics.Stopwatch.GetTimestamp());
            string deniedBand=Json.Encode(server.DirectCombat(invalidBand,CancellationToken.None,trace));
            Check(deniedBand.Contains("combat_scope") && trace.Status=="rejected" &&
                trace.Reason=="combat_scope" && trace.Stage=="guard" && s.CurrentFull(s.DirectFrame),
                "trace invalid group band before effects");
            server.directOrder=DirectOrder("Combat15");
            var minion=new Map(bandTrial);
            minion["target"]="Sansha's Minion";
            Check(MissionStage.ValidateCombat(minion,"direct",s.DirectFrame)==120000,"Sansha direct band");
            Reject(()=>MissionStage.ValidateCombat(minion,DirectOrder("Combat120"),s.DirectFrame),"Blood-only grant");
            minion["target"]="Sansha's Servant";
            Check(MissionStage.ValidateCombat(minion,"direct",s.DirectFrame)==120000,"Servant direct band");
            minion["target"]="Sansha's Unknown";
            Reject(()=>MissionStage.ValidateCombat(minion,"direct",s.DirectFrame),"uncatalogued Sansha");
            server.directOrder=DirectOrder("PvE120");
            var groupSchema=Json.Encode(server.DirectCatalog(Tools.List("mouse","fast",keys,true,true)));
            Check(!groupSchema.Contains("\"band\"") && !groupSchema.Contains("\"Blood Collector\"") &&
                  groupSchema.Contains("\"Blood NPC\""),"MOTION-10 group schema");
            var rejection=Json.Encode(server.DirectCombat(bandTrial,CancellationToken.None));
            Check(rejection.Contains("combat_scope") && rejection.Contains("group_only") &&
                  server.directUsed==0 && s.CurrentFull(s.DirectFrame),"group rejection before input");
            server.directOrder=DirectOrder("Combat120");
            var soloSchema=Json.Encode(server.DirectCatalog(Tools.List("mouse","fast",keys,true,true)));
            Check(soloSchema.Contains("\"band\"") && soloSchema.Contains("\"Blood Collector\"") &&
                  !soloSchema.Contains("\"Blood NPC\"") &&
                  MissionStage.ValidateCombat(bandTrial,server.directOrder,s.DirectFrame)==120000,"MOTION-10 solo");
            server.directOrder=DirectOrder("Combat15");
            s.InvalidateScanSource();
            Check(!s.CurrentFull(s.DirectFrame),"invalidate");
            Reject(()=>MissionStage.ValidateCombat(args,server.directOrder,8),"stale");
            args["mwd"]=true;
            Reject(()=>MissionStage.ValidateCombat(args,server.directOrder,7),"MWD");
            Check(MissionStage.ValidateCombat(args,DirectOrder("Combat120+MWD"),7)==120000,"120s");
            Reject(()=>MissionStage.ValidateCombat(args,DirectOrder("PvE120+MWD"),7),"group scope");
            args["mwd"]=false;
            var root=Path.Combine(Path.GetTempPath(),"EveOS-"+Guid.NewGuid().ToString("N"));
            var grant=Guid.NewGuid();
            Check(Consume(root,grant) && !Consume(root,grant),"MCP restart");
            File.Delete(Path.Combine(root,grant.ToString("N")+".used"));Directory.Delete(root);
            using(var owner=new InputAuthority(5000,()=>0)){
                Func<FlightPermit> create=()=>new FlightPermit(owner,t=>owner.Grant("demo",1,"run",t,new Demo()),line=>{});
                var read=create();
                Check(read.Claim(true),"observer lease");
                using(var stage=read.OpenMission("observer",new PanelLink{Live=read,MissionOrder=observe})){
                    stage.Invoke("window","eveos_get_window",new Map());
                    stage.Invoke("frame","eveos_screenshot",new Map());
                    try{stage.Invoke("unexpected","eveos_ship_telemetry",new Map());throw new Exception("telemetry accepted");}
                    catch(InvalidOperationException ex){Check(ex.Message=="observation_only","observer dispatch guard");}
                }
                read.End();
                lock(server.deviceGate){
                    try{
                        server.hudBound=true;
                        server.HudControl(new Map{{"action","start"},{"fps",5}},CancellationToken.None);
                        var shared=new CombatFeed(server);
                        int before=server.hud.Samples;
                        var result=DirectMission(create(),"direct",args,CancellationToken.None,shared);
                        Check(server.hud.Samples>before && server.hudTimer!=null &&
                            Json.Encode(result).Contains("hudFrames") && owner.Effects==0,"Direct shared HUD without input");
                        var cancelled=create();
                        Reject(()=>DirectMission(cancelled,"direct",args,new CancellationToken(true),new CombatFeed(server)),"cancel shared");
                        Check(server.hudTimer!=null && cancelled.Revoked && owner.Effects==0,"monitor retained after cancel");
                    }finally{server.StopTelemetry();}
                }
                for(int n=0;n<2;n++){
                    var normal=create();
                    var request=new Map(args);
                    if(n==1)request["objective"]="keep";
                    var response=DirectMission(normal,"direct",request,CancellationToken.None);
                    var released=Metadata(response);
                    Check(released.Str("objective")==(n==0?"orbit":"keep") &&
                        released.Str("allowed")=="WE" && released.ContainsKey("requiredKey") &&
                        released["requiredKey"]==null,"objective returned through Direct "+n);
                    Check(Json.Encode(response).Contains("released") && owner.Mode==ControlMode.Paused && owner.Effects==0,"fresh automatic lease "+n);
                }
                var adaptive=new Map(args);
                adaptive["target"]=PveManeuver.Target;adaptive["allowed"]="E";
                adaptive["objective"]="keep";adaptive["mwd"]=false;
                var releasedRange=Metadata(DirectMission(create(),"direct",adaptive,CancellationToken.None));
                Check(releasedRange.Str("allowed")=="E" && releasedRange.Str("objective")=="keep" &&
                    releasedRange["rangeStats"].AsMap().Str("profile")=="pve_keep_1hz" &&
                    releasedRange.Str("mwdPulse")=="not_requested" && owner.Mode==ControlMode.Paused &&
                    owner.Effects==0,"MOTION-06 Direct profile and handoff without valid HUD");
                var permit=create();
                var reply=DirectMission(permit,server.directOrder,args,CancellationToken.None);
                Check(Json.Encode(reply).Contains("released") && owner.Mode==ControlMode.Paused && owner.Effects==0,"Demo handoff without valid HUD");
                Reject(()=>DirectMission(permit,server.directOrder,args,CancellationToken.None),"spent permit");
                var stopped=create();
                Reject(()=>DirectMission(stopped,server.directOrder,args,new CancellationToken(true)),"cancel");
                Check(stopped.Revoked && owner.Effects==0,"no input");
            }
        }
    }
    static class DirectPilotTests {
        static int Main(){
            var temp=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"DirectPilot-"+Guid.NewGuid().ToString("N")));
            Environment.SetEnvironmentVariable("TMP",temp.FullName);
            Environment.SetEnvironmentVariable("TEMP",temp.FullName);
            Environment.SetEnvironmentVariable("LOCALAPPDATA",temp.FullName);
            try{Server.DemoDirect();Server.DemoRestrictedProfile();return 0;}
            catch(Exception error){Console.Error.WriteLine(error);return 1;}
        }
    }
}
