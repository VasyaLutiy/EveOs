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
            device.AfterEffect=(kind,key)=>{if(kind=="key.down")device.Nudge(1,-2);};
            var rejected=Metadata(server.DirectCall("shortcut",order,token,null));
            device.AfterEffect=null;
            var guard=rejected["pointerGuard"].AsMap();
            Check(rejected.Str("reason")=="pointer_moved" && rejected.Str("status")=="unconfirmed" &&
                (int)rejected["keyEvents"]==2 && (int)rejected["buttonEvents"]==0 && s.LostControl && !s.FocusPaused,
                "guard after key down is exact");
            Check(guard.Str("stage")=="wait_at" && (int)guard["expectedX"]==900 && (int)guard["expectedY"]==226 &&
                (int)guard["actualX"]==901 && (int)guard["actualY"]==224 && (int)guard["dx"]==1 && (int)guard["dy"]==-2,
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
                    panel.Move(235,60);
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
                    Metadata(parent.DirectCombat(args,token)).Str("reason")=="focus_paused","mission pause reaches parent");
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
                panel.Move(39,60);
                var refusal=Metadata(unlogged.Call("shortcut",Evade(unlogged,(int)baseline["frameId"]),token));
                Check(unlogged.LostControl && refusal.Str("reason")=="pointer_moved" && (int)refusal["inputEvents"]==0,
                    "journal unavailable still blocks input");
            }finally{Environment.SetEnvironmentVariable("LOCALAPPDATA",local);}
        }
        // One fresh Demo per case. Only JSON replies and Demo state are checked, so the
        // same cases can also be compiled against an older Session and Pointer.
        sealed class SoftRig
        {
            internal readonly Demo D=new Demo();
            internal readonly Session S;
            internal readonly Server Host;
            // Cursor at every button.down. This is where the click lands.
            internal readonly System.Collections.Generic.List<System.Drawing.Point> Downs=
                new System.Collections.Generic.List<System.Drawing.Point>();
            internal Action<string,int> Then;
            int op;
            internal SoftRig(int x=850,int y=328)
            {
                D.Move(x,y);
                S=new Session("mouse",D,true,RolePolicy.Keys(),true);
                S.UsePanicChord();
                Host=new Server("mouse",S);
                D.AfterEffect=(kind,code)=>{
                    if(kind=="button.down")Downs.Add(D.Cursor);
                    if(Then!=null)Then(kind,code);
                };
            }
            internal Map Call(string name,Map args){return Metadata(Host.DirectCall(name,args,CancellationToken.None,null));}
            internal Map Window(){return Call("get_window",new Map());}
            internal Map Focus(){return Call("focus_game",new Map());}
            internal int Clicks(){return (int)Window()["window"].AsMap()["simulation"].AsMap()["clicks"];}
            internal int Keys(){return (int)Window()["window"].AsMap()["simulation"].AsMap()["keys"];}
            internal Map Source(params object[] more)
            {
                var frame=Call("screenshot",new Map());
                var a=new Map{{"sessionId",S.Id},{"sourceFrameId",frame["frameId"]},{"operationId","soft-"+(++op)},{"waitAfterMs",120}};
                for(int i=0;i<more.Length;i+=2)a[(string)more[i]]=more[i+1];
                return a;
            }
            internal Map Click(params object[] more)
            {
                var a=Source("x",900,"y",226,"kind","left","durationMs",0);
                for(int i=0;i<more.Length;i+=2)a[(string)more[i]]=more[i+1];
                return a;
            }
            internal bool Held(){return new[]{1,2,16,17,18,69,123}.Any(D.Held);}
            internal bool Paused(Map reply,string cause,bool sent)
            {
                var w=Window();
                string text=reply.Get("recovery") as string;
                return Equals(reply.Get("focusPaused"),true) && reply.Str("reason")==cause && Equals(reply["releaseSucceeded"],true) &&
                    text!=null && text.Contains("focus_game") && text.Contains("WAS sent")==sent &&
                    Equals(w["focusPaused"],true) && Equals(w["controlLost"],false) && Equals(w.Get("pausedAfterInput"),sent) &&
                    Call("click",Click()).Str("reason")=="focus_paused" && !Held();
            }
            internal bool Hard(string reason)
            {
                var w=Window();
                return Equals(w["controlLost"],true) && Equals(w["focusPaused"],false) && (string)w["controlLossReason"]==reason &&
                    Focus().Str("reason")=="control_lost" && !Held();
            }
        }
        static void Moved(SoftRig r) { r.D.Nudge(-185,-259); }
        static void TestSoftPause()
        {
            const string geometry="focus_or_geometry_changed";
            int failures=0;
            Action<string,Func<bool>> run=(name,test)=>{
                string why="";
                bool ok=false;
                try{ok=test();}catch(Exception ex){why=" "+ex.GetType().Name+" "+ex.Message;}
                Console.WriteLine((ok?"PASS ":"FAIL ")+name+why);
                if(!ok)failures++;
            };
            Func<int,int,System.Drawing.Point> at=(x,y)=>new System.Drawing.Point(x,y);

            run("1 px before a click proceeds to its own target",()=>{
                var r=new SoftRig();
                var a=r.Click();
                r.D.Nudge(1,0);
                var m=r.Call("click",a);
                return m.Str("status")=="captured" && (int)m["buttonEvents"]==2 && r.Downs.Single()==at(900,226) &&
                    (int)m["cursorDrift"].AsMap()["dx"]==1 && Equals(r.Window()["focusPaused"],false);
            });
            run("1 px with the cursor already on target is corrected before the button",()=>{
                var r=new SoftRig();
                var a=r.Click("x",850,"y",328);
                r.D.Nudge(1,0);
                return r.Call("click",a).Str("status")=="captured" && r.Downs.Single()==at(850,328);
            });
            run("jitter right after SetCursorPos and in the pre-click wait still clicks on target",()=>{
                var r=new SoftRig();
                var a=r.Click("durationMs",200);
                int n=0;
                r.D.AfterMove=()=>{r.D.Nudge(n%2==0?1:-1,n%2==0?-1:1);n++;};
                r.Then=(kind,code)=>{if(kind=="button.down")r.D.AfterMove=null;};
                var m=r.Call("click",a);
                // The last correction may itself be nudged, then the click is refused, never misplaced.
                return n>0 && (m.Str("status")=="captured"?r.Downs.Single()==at(900,226):
                    r.Downs.Count==0 && Equals(m["focusPaused"],true));
            });
            run("-1 px in the wait before the button still clicks on target",()=>{
                var r=new SoftRig();
                var a=r.Click("x",850,"y",328,"speed","normal");
                // Travel is zero, so the shift falls into the 35 ms wait or the check before the press.
                int reads=0;
                r.D.OnVerify=()=>{if(++reads==3)r.D.Nudge(-1,0);};
                var m=r.Call("click",a);
                return reads>3 && m.Str("status")=="captured" && r.Downs.Single()==at(850,328) &&
                    (int)m["cursorDrift"].AsMap()["dx"]==-1;
            });
            run("focus lost before Alt+P sends nothing and resumes",()=>{
                var r=new SoftRig();
                string key=r.S.Bindings.Names.First(k=>k.StartsWith("Alt+"));
                var a=r.Source("key",key);
                if(r.S.Bindings.PressKeys.Select(a).Name=="shortcut")a["uiReady"]=true;
                r.D.InBackground=true;
                var m=r.Call("press_key",a);
                r.D.InBackground=false;
                return (int)m["keyEvents"]==0 && m.Str("status")=="rejected" && r.Paused(m,geometry,false) &&
                    Equals(r.Focus().Get("focusResumed"),true) && r.Keys()==0;
            });
            run("a single nudge at the end of travel still clicks on target",()=>{
                var r=new SoftRig();
                var a=r.Click();
                r.D.AfterMove=()=>{r.D.AfterMove=null;r.D.Nudge(-3,2);};
                return r.Call("click",a).Str("status")=="captured" && r.Downs.Single()==at(900,226);
            });
            run("a slow steady push is the operator, not jitter",()=>{
                var r=new SoftRig();
                var a=r.Click("durationMs",1500);
                r.D.AfterMove=()=>r.D.Nudge(1,0);
                var m=r.Call("click",a);
                r.D.AfterMove=null;
                return r.Downs.Count==0 && r.Paused(m,"pointer_moved",false);
            });
            run("6 px before a click pauses, 5 px does not",()=>{
                foreach(int dx in new[]{5,6}){
                    var r=new SoftRig();
                    var a=r.Click();
                    r.D.Nudge(dx,0);
                    if((r.Call("click",a).Str("status")=="captured")!=(dx==5) || r.Downs.Count!=(dx==5?1:0))return false;
                }
                return true;
            });
            run("real movement before events pauses, resumes and repeats nothing",()=>{
                var r=new SoftRig();
                var old=r.Click();
                Moved(r);
                var m=r.Call("click",old);
                if((int)m["inputEvents"]!=0 || m.Str("status")!="rejected" || !r.Paused(m,"pointer_moved",false))return false;
                var log=File.ReadAllLines(Directory.GetFiles(LogFiles.DirectoryPath,"guard-*.jsonl").Single()).Last();
                if(!log.Contains("\"outcome\":\"pause\""))return false;
                var back=r.Focus();
                bool resumed=Equals(back.Get("focusResumed"),true) && back.Get("checkPreviousInput")==null &&
                    r.S.CurrentFull((int)back["frameId"]) && r.Clicks()==0 && r.D.Cursor==at(665,69);
                var stale=new Map(old);
                stale["operationId"]="new-order-old-frame";
                bool refused=r.Call("click",stale).Str("reason")=="stale_frame";
                old["sourceFrameId"]=r.Call("screenshot",new Map())["frameId"];
                refused&=r.Call("click",old).Str("reason")=="operation_already_seen" && r.Clicks()==0;
                return resumed && refused && r.Call("click",r.Click()).Str("status")=="captured" && r.Clicks()==1;
            });
            run("focus lost before the request and during travel pauses and resumes",()=>{
                foreach(bool during in new[]{false,true}){
                    var r=new SoftRig();
                    var a=r.Click();
                    if(during)r.D.AfterMove=()=>r.D.InBackground=true;
                    else r.D.InBackground=true;
                    var m=r.Call("click",a);
                    r.D.AfterMove=null;
                    if((int)m["moveAttempts"]!=(during?1:0) || (int)m["buttonEvents"]!=0)return false;
                    r.D.InBackground=false;
                    if(!r.Paused(m,geometry,false))return false;
                    r.D.InBackground=true;
                    if(!Equals(r.Focus().Get("focusResumed"),true) || r.D.InBackground || r.Clicks()!=0)return false;
                }
                return true;
            });
            run("after a complete click a moved mouse or lost focus pauses and says check",()=>{
                foreach(string tool in new[]{"click","shortcut"})foreach(bool focus in new[]{false,true}){
                    var r=new SoftRig();
                    var a=tool=="click"?r.Click():Evade(r.S,(int)r.Call("screenshot",new Map())["frameId"]);
                    a["waitAfterMs"]=200;
                    r.Then=(kind,code)=>{
                        if(kind!=(tool=="click"?"button.up":"key.up"))return;
                        if(focus)r.D.InBackground=true;else Moved(r);
                    };
                    var m=r.Call(tool,a);
                    r.Then=null;r.D.InBackground=false;
                    if(!Equals(m["inputCompleted"],true) || (int)m["buttonEvents"]!=2 || m.Str("status")!="unconfirmed" ||
                       !r.Paused(m,focus?geometry:"pointer_moved",true))return false;
                    var back=r.Focus();
                    if(!Equals(back.Get("checkPreviousInput"),true) || r.Clicks()!=1 ||
                       !Equals(r.Window().Get("pausedAfterInput"),false))return false;
                }
                return true;
            });
            run("after a complete key a lost focus pauses the same way",()=>{
                var r=new SoftRig();
                var a=r.Source("key","F12");
                r.Then=(kind,code)=>{if(kind=="key.up")r.D.InBackground=true;};
                var m=r.Call("press_key",a);
                r.Then=null;r.D.InBackground=false;
                return (int)m["keyEvents"]==2 && Equals(m["inputCompleted"],true) && r.Paused(m,geometry,true) &&
                    Equals(r.Focus().Get("checkPreviousInput"),true) && r.Keys()==1;
            });
            run("a moved mouse neither cancels a key nor cuts its hold",()=>{
                foreach(string when in new[]{"before","key.down","key.up"}){
                    var r=new SoftRig();
                    var a=r.Source("key","F12","holdMs",120);
                    var from=r.D.Cursor;
                    if(when=="before")Moved(r);
                    r.Then=(kind,code)=>{if(kind==when)Moved(r);};
                    var m=r.Call("press_key",a);
                    if(m.Str("status")!="captured" || !Equals(m["holdCompleted"],true) || (int)m["completedMoves"]!=0 ||
                       r.D.Cursor!=at(from.X-185,from.Y-259) || r.Keys()!=1 || !Equals(r.Window()["controlLost"],false) ||
                       !Equals(r.Window()["focusPaused"],false))return false;
                }
                return true;
            });
            run("1 px during and between plain presses completes the click",()=>{
                foreach(string kind in new[]{"left","right","double"})foreach(string when in new[]{"button.down","button.up"})
                foreach(int turn in kind=="double"?new[]{1,2}:new[]{1}){
                    var r=new SoftRig();
                    var a=r.Click("kind",kind);
                    int seen=0,presses=kind=="double"?2:1;
                    r.Then=(what,code)=>{if(what==when && ++seen==turn)r.D.Nudge(1,0);};
                    var m=r.Call("click",a);
                    if(m.Str("status")!="captured" || !Equals(m["inputCompleted"],true) || !Equals(m["releaseSucceeded"],true) ||
                       (int)m["buttonEvents"]!=2*presses || (int)m["completedClicks"]!=presses ||
                       (int)m["cursorDrift"].AsMap()["dx"]!=1 || r.Downs.Count!=presses || r.Downs.Any(p=>p!=at(900,226)) ||
                       r.Held() || !Equals(r.Window()["controlLost"],false) || !Equals(r.Window()["focusPaused"],false)){
                        Console.WriteLine("  "+kind+" "+when+" "+turn+" "+Json.Encode(m));return false;
                    }
                }
                return true;
            });
            run("interrupted input stays a hard loss",()=>{
                Func<string,Action<SoftRig>,string,string,bool> cut=(tool,harm,when,reason)=>{
                    var r=new SoftRig();
                    var a=tool=="press_key"?r.Source("key","F12","holdMs",300):
                        tool=="shortcut"?Evade(r.S,(int)r.Call("screenshot",new Map())["frameId"]):
                        tool=="drag"?r.Source("x",900,"y",226,"toX",1000,"toY",300,"durationMs",0,"dragMs",200):
                        r.Click("kind",when=="button.up"?"double":"left");
                    r.Then=(kind,code)=>{if(kind==when){r.Then=null;harm(r);}};
                    var m=r.Call(tool,a);
                    r.D.InBackground=false;
                    return m.Str("status")=="unconfirmed" && Equals(m["inputCompleted"],false) &&
                        Equals(m["releaseSucceeded"],true) && ((string)m["recovery"]).Contains("restart") && r.Hard(reason);
                };
                return cut("click",r=>r.D.Nudge(20,0),"button.down","pointer_moved") &&
                    cut("drag",r=>r.D.Nudge(1,0),"button.down","pointer_moved") &&
                    cut("shortcut",r=>r.D.Nudge(1,0),"button.down","pointer_moved") &&
                    cut("click",r=>r.D.InBackground=true,"button.down",geometry) &&
                    cut("click",r=>r.D.Nudge(20,0),"button.up","pointer_moved") &&
                    cut("shortcut",r=>r.D.Nudge(1,0),"key.down","pointer_moved") &&
                    cut("press_key",r=>r.D.InBackground=true,"key.down",geometry);
            });
            run("panic stays hard before input and during a pause",()=>{
                foreach(bool paused in new[]{false,true}){
                    var r=new SoftRig();
                    var a=r.Click();
                    if(paused){Moved(r);r.Call("click",a);}
                    foreach(int code in new[]{17,16,123})r.D.Key(code,true);
                    var m=paused?r.Focus():r.Call("click",a);
                    foreach(int code in new[]{123,16,17})r.D.Key(code,false);
                    if(m.Str("reason")!="panic_stop" || !r.S.Halted || r.Focus().Str("reason")!="stopped" || r.Downs.Count!=0)return false;
                }
                return true;
            });
            run("failed release stays hard",()=>{
                var r=new SoftRig();
                var a=r.Click();
                r.D.FailRelease=true;
                return Equals(r.Call("click",a)["releaseSucceeded"],false) && r.S.Halted && r.Focus().Str("reason")=="stopped";
            });
            run("changed geometry is hard before input and during a pause",()=>{
                foreach(bool paused in new[]{false,true}){
                    var r=new SoftRig();
                    var a=r.Click();
                    if(paused){Moved(r);if(!Equals(r.Call("click",a)["focusPaused"],true))return false;}
                    r.D.LoseFocus=true;
                    if(paused)r.Focus();else r.Call("click",a);
                    r.D.LoseFocus=false;
                    if(!r.Hard(geometry) || r.Clicks()!=0)return false;
                }
                return true;
            });
            run("focus_game yields to a moving mouse and works after quiet",()=>{
                var r=new SoftRig();
                var a=r.Click();
                Moved(r);
                r.Call("click",a);
                r.D.Nudge(-2000,0);
                r.D.InBackground=true;
                r.D.TestIdleMs=0;
                int polls=0;
                r.D.OnQuietPoll=()=>{if(++polls>1)r.D.Nudge(7,0);};
                var clock=System.Diagnostics.Stopwatch.StartNew();
                var m=r.Focus();
                if(m.Str("reason")!="operator_mouse_active" || !Equals(m["retryable"],true) || (int)m["retryAfterMs"]!=2500 ||
                   (int)m["inputEvents"]!=0 || !((string)m["recovery"]).Contains("again") || clock.ElapsedMilliseconds>2400 ||
                   r.D.Cursor!=at(665-2000+7,69) || !r.D.InBackground || !Equals(r.Window()["focusPaused"],true))return false;
                // A resting mouse may still tremble.
                r.D.OnQuietPoll=()=>r.D.Nudge(++polls%2==0?1:-1,0);
                clock.Restart();
                var back=r.Focus();
                return clock.ElapsedMilliseconds>=2500 && clock.ElapsedMilliseconds<8000 && Equals(back.Get("focusResumed"),true) &&
                    r.D.Cursor==at(640,512) && Equals(back["cursorMoved"],true) && r.Clicks()==0;
            });
            run("focus_game does not wait when the desktop was already idle",()=>{
                var r=new SoftRig();
                var a=r.Click();
                Moved(r);
                r.Call("click",a);
                r.D.TestIdleMs=2600;
                var clock=System.Diagnostics.Stopwatch.StartNew();
                return Equals(r.Focus().Get("focusResumed"),true) && clock.ElapsedMilliseconds<1500;
            });
            run("(1,5) px during focus_game is tolerated, a hand is a pause",()=>{
                foreach(bool hand in new[]{false,true}){
                    var r=new SoftRig();
                    r.D.OnCapture=()=>{r.D.OnCapture=null;if(hand)Moved(r);else r.D.Nudge(1,5);};
                    var m=r.Focus();
                    if(hand?!r.Paused(m,"pointer_moved",false):!Equals(m.Get("active"),true) || (int)m["cursorDrift"].AsMap()["dy"]!=5)return false;
                }
                return true;
            });
            run("jitter in hover and move_cursor reaches the target",()=>{
                var r=new SoftRig();
                var a=r.Source("x",900,"y",226);
                a.Remove("operationId");
                r.D.Nudge(-1,0);
                if(r.Call("hover",a).Str("status")!="captured" || r.D.Cursor!=at(900,226))return false;
                var move=new Map{{"sessionId",r.S.Id},{"cursorId",r.Call("get_cursor",new Map())["cursorId"]},{"x",700},{"y",300}};
                r.D.Nudge(1,1);
                return r.Call("move_cursor",move).Str("status")=="verified" && r.D.Cursor==at(700,300);
            });
            run("a pause from a gesture stops the monitors",()=>{
                var r=new SoftRig();
                r.Host.scanTimer=new Timer(_=>{},null,Timeout.Infinite,Timeout.Infinite);
                r.Host.droneTimer=new Timer(_=>{},null,Timeout.Infinite,Timeout.Infinite);
                var a=r.Click();
                Moved(r);
                var m=r.Call("click",a);
                return Equals(m["focusPaused"],true) && r.Host.scanTimer==null && r.Host.droneTimer==null;
            });
            run("focus lost in the check before warp is a pause",()=>{
                var r=new SoftRig();
                r.Host.droneBounds=new System.Drawing.Rectangle(100,100,200,100);
                r.Host.droneWidth=r.D.Width;r.Host.droneHeight=r.D.Height;r.Host.droneDpi=r.D.Dpi;
                r.Host.droneGuard=true;
                var a=r.Source("command","warp");
                r.D.InBackground=true;
                var m=r.Call("shortcut",a);
                return m.Str("reason")=="drone_check_unavailable" && r.Keys()==0 && Equals(r.Window()["focusPaused"],true);
            });
            // #179: the pilot looks while the operator reads the chat.
            // changed: the client itself is another one, or has another size.
            Func<SoftRig,string,bool,Map> looks=(r,how,changed)=>{
                r.D.InBackground=!changed;r.D.LoseFocus=changed;
                try{
                    if(how=="timer"){
                        var t=new Timer(_=>{},null,Timeout.Infinite,Timeout.Infinite);
                        long next=0;
                        r.Host.hudProfile=HudProfile.Load();r.Host.hud=new ShipEvents();
                        r.Host.hudWidth=r.D.Width;r.Host.hudHeight=r.D.Height;r.Host.hudDpi=r.D.Dpi;
                        r.Host.hudTimer=t;
                        r.Host.HudTick(t,200,ref next);
                        return r.Host.hudTimer==null?null:new Map{{"reason","the timer runs"}};
                    }
                    if(how=="drone timer"){
                        r.Host.droneBounds=new System.Drawing.Rectangle(100,100,200,100);
                        r.Host.droneWidth=r.D.Width;r.Host.droneHeight=r.D.Height;r.Host.droneDpi=r.D.Dpi;
                        var t=r.Host.droneTimer=new Timer(_=>{},null,Timeout.Infinite,Timeout.Infinite);
                        r.Host.DroneTick(t);
                        return r.Host.droneTimer==null?null:new Map{{"reason","the timer runs"}};
                    }
                    var args=new Map();
                    if(how=="ship_telemetry")args["action"]="sample";
                    if(how=="drone"){args["action"]="monitor";args["x"]=100;args["y"]=100;args["width"]=200;args["height"]=100;}
                    return r.Call(how,args);
                }finally{r.D.InBackground=r.D.LoseFocus=false;}
            };
            Func<SoftRig,string,Map> look=(r,how)=>looks(r,how,false);
            Func<SoftRig,bool> free=r=>{
                var w=r.Window();
                return Equals(w["focusPaused"],false) && Equals(w["controlLost"],false) && w["foreground"]==null && r.S.RestDue && r.S.DirectFrame==0;
            };
            foreach(string kind in new[]{"screenshot","get_cursor","get_keyboard","ship_telemetry","drone","timer","drone timer"}){
                string how=kind;
                run("another window under a look is no pause: "+how,()=>{
                    var r=new SoftRig();
                    var before=r.Click();
                    var no=look(r,how);
                    if(no!=null && no.Str("reason")!="wrong_foreground_client" && no.Str("reason")!=geometry){Console.WriteLine("  "+Json.Encode(no));return false;}
                    if(how=="screenshot" && (((string)no["recovery"]).Contains("nothing is paused")==false || no["foreground"]==null))return false;
                    // The picture from before may not be used, and a new one is enough.
                    if(!free(r) || r.Call("click",before).Str("reason")!="stale_frame" || r.Clicks()!=0)return false;
                    return r.Call("click",r.Click()).Str("status")=="captured" && r.Clicks()==1 && !r.S.RestDue;
                });
            }
            foreach(string kind in new[]{"screenshot","ship_telemetry","drone","timer","drone timer"}){
                string how=kind;
                run("another client under a look is a loss for good: "+how,()=>{
                    var r=new SoftRig();
                    r.Click();
                    looks(r,how,true);
                    return r.Hard(geometry) && !r.S.RestDue;
                });
            }
            run("the stop keys after a refused look still stop",()=>{
                var r=new SoftRig();
                r.Click();
                look(r,"screenshot");
                var a=r.Click();
                foreach(int k in new[]{17,16,123})r.D.Key(k,true);
                var no=r.Call("click",a);
                foreach(int k in new[]{123,16,17})r.D.Key(k,false);
                return no.Str("reason")=="panic_stop" && r.S.Halted && r.Downs.Count==0 && r.Focus().Str("reason")=="stopped";
            });
            run("a refused look keeps an older pause, only focus_game ends it",()=>{
                var r=new SoftRig();
                var a=r.Click();
                Moved(r);
                r.Call("click",a);
                look(r,"screenshot");look(r,"timer");
                r.Call("screenshot",new Map());
                return r.S.FocusPaused && r.Call("click",r.Click()).Str("reason")=="focus_paused" &&
                    Equals(r.Focus().Get("focusResumed"),true) && r.Call("click",r.Click()).Str("status")=="captured";
            });
            run("D-scan pauses as before",()=>{
                var r=new SoftRig();
                r.D.InBackground=true;
                r.Call("dscan",new Map{{"action","preview"},{"x",0},{"y",0},{"width",300},{"height",200}});
                return r.S.FocusPaused;
            });
            foreach(string kind in new[]{"click","press_key","shortcut","hover","move_cursor","focus_game"}){
                string tool=kind;
                run("after a refused look the mouse must rest: "+tool,()=>{
                    var r=new SoftRig();
                    look(r,"screenshot");
                    r.D.TestIdleMs=0;
                    int polls=0;
                    Func<Map> gesture=()=>{
                        if(tool=="focus_game")return r.Focus();
                        if(tool=="click")return r.Call(tool,r.Click());
                        if(tool=="move_cursor")return r.Call(tool,new Map{{"sessionId",r.S.Id},{"cursorId",r.Call("get_cursor",new Map())["cursorId"]},{"x",700},{"y",300}});
                        if(tool=="press_key"){
                            var a=r.Source("key","E");
                            if(r.S.Bindings.PressKeys.Select(a).Name=="shortcut")a["uiReady"]=true;
                            return r.Call(tool,a);
                        }
                        var b=r.Source("x",900,"y",226);
                        if(tool=="hover")b.Remove("operationId");else b["command"]="keep_at_range";
                        return r.Call(tool,b);
                    };
                    r.D.OnQuietPoll=()=>{if(++polls>1)r.D.Nudge(7,0);};
                    var clock=System.Diagnostics.Stopwatch.StartNew();
                    var no=gesture();
                    if(no.Str("reason")!="operator_mouse_active" || no.Str("status")!="rejected" || (int)no["inputEvents"]!=0 ||
                       !((string)no["recovery"]).Contains("using the mouse") || ((string)no["recovery"]).StartsWith("Paused") ||
                       clock.ElapsedMilliseconds>2400 || r.D.Cursor!=at(857,328) || r.Clicks()+r.Keys()!=0 || r.Held() ||
                       r.S.LostControl || !r.S.RestDue){Console.WriteLine("  "+Json.Encode(no));return false;}
                    // It trembles, that is rest. The second gesture waits for nothing.
                    r.D.OnQuietPoll=()=>r.D.Nudge(++polls%2==0?1:-1,0);
                    clock.Restart();
                    var yes=gesture();
                    long first=clock.ElapsedMilliseconds;
                    clock.Restart();
                    if(r.S.RestDue || r.S.LostControl || first<2500 || yes.Get("reason") as string!=null){Console.WriteLine("  "+first+" ms "+Json.Encode(yes));return false;}
                    return r.Call("click",r.Click()).Str("status")=="captured" && clock.ElapsedMilliseconds<2400;
                });
            }
            run("after a refused look a window lost in a gesture pauses as before",()=>{
                foreach(bool during in new[]{false,true}){
                    var r=new SoftRig();
                    look(r,"screenshot");
                    var a=r.Click();
                    if(during)r.D.AfterMove=()=>r.D.InBackground=true;
                    else r.D.InBackground=true;
                    var m=r.Call("click",a);
                    r.D.AfterMove=null;r.D.InBackground=false;
                    if(!r.Paused(m,geometry,false) || r.Clicks()!=0)return false;
                }
                return true;
            });
            if(failures!=0)throw new Exception("soft pause: "+failures+" failed");
        }
        // #150: which program was in front when the input stopped, and which key was held.
        static void TestForeground(){
            Func<Map,Map> fact=m=>m.Get("foreground")==null?null:m["foreground"].AsMap();
            Func<Map[]> log=()=>Directory.GetFiles(LogFiles.DirectoryPath,"guard-*.jsonl").SelectMany(File.ReadAllLines)
                .Select(l=>Json.Parse(l).AsMap()).ToArray();
            Func<SoftRig,Map[]> of=r=>log().Where(l=>Equals(l["sessionId"],r.S.Id)).Select(l=>l["failure"].AsMap()).ToArray();
            using(var me=System.Diagnostics.Process.GetCurrentProcess())
                Check(Foreground.NameOf(me.Id)==me.ProcessName && new Foreground(me.Id).Process==me.ProcessName,"process named without path");
            Check(Foreground.NameOf(0)=="unknown" && Foreground.NameOf(Int32.MaxValue)=="unknown" &&
                new Foreground(()=>{throw new Exception("private-title");}).Process=="unknown","inaccessible process is unknown");

            var a=new SoftRig();
            a.D.InBackground=true;
            // A refused look used to pause the session (#179). Now it only says who is in
            // front, and the pause of the checks below comes from a refused click.
            var seen=a.Call("screenshot",new Map());
            var look=of(a).Single();
            Check(seen.Str("reason")=="wrong_foreground_client" && fact(seen).Str("process")=="rival" && fact(seen).Count==2 &&
                look.Str("tool")=="screenshot" && look.Str("outcome")=="refused" && fact(look).Str("process")=="rival" &&
                Json.Encode(look["foreground"])==Json.Encode(seen["foreground"]) && fact(a.Window())==null && !a.S.LostControl,
                "a refused screenshot names the program in answer and log, no pause");
            a=new SoftRig();
            var late=a.Click();
            a.D.InBackground=true;
            var no=a.Call("click",late);
            var line=of(a).Single();
            Check(no.Str("reason")=="focus_or_geometry_changed" && fact(no).Str("process")=="rival" && line.Str("outcome")=="pause" &&
                Json.Encode(line["foreground"])==Json.Encode(no["foreground"]) && fact(no).Count==2 &&
                Json.Encode(fact(a.Window()))==Json.Encode(fact(no)),"click, window and log tell the same program and time");
            a.D.Rival=()=>"second";
            no=a.Call("shortcut",new Map{{"command","private-command"}});
            line=of(a).Last();
            Check(no.Str("reason")=="focus_paused" && fact(no).Str("process")=="second" && of(a).Length==2 && line.Str("outcome")=="refused" &&
                line["command"]==null && line.Str("cause")=="focus_or_geometry_changed" && fact(line).Str("process")=="second" &&
                fact(a.Window()).Str("process")=="rival","refusal names who is there now, window who began the pause");
            a.D.InBackground=false;
            Check(a.Call("click",new Map()).Get("foreground")==null && of(a).Length==2 && a.S.FocusPaused,"paused with EVE in front names nobody");
            Check(Equals(a.Focus().Get("focusResumed"),true) && a.Window()["foreground"]==null,"return clears the name");

            foreach(string kind in new[]{"missing","slow"}){
                var r=new SoftRig();
                var gate=new ManualResetEvent(false);
                r.D.Rival=()=>{if(kind=="slow")gate.WaitOne(5000);throw new Exception("private-title");};
                var order=Evade(r.S,(int)r.Call("screenshot",new Map())["frameId"]);
                long lost=0,released=-1;
                var clock=System.Diagnostics.Stopwatch.StartNew();
                r.Then=(what,code)=>{
                    if(what=="key.down"){lost=clock.ElapsedMilliseconds;r.D.InBackground=true;}
                    if(what=="key.up")released=clock.ElapsedMilliseconds;
                };
                var cut=r.Call("shortcut",order);
                long whole=clock.ElapsedMilliseconds-lost;
                gate.Set();
                Check(r.S.LostControl && !r.S.FocusPaused && !r.Held() && released>=0 && released-lost<100 && whole<1000 &&
                    Equals(cut["releaseSucceeded"],true) && r.Clicks()==0 && fact(cut).Str("process")=="unknown" &&
                    of(r).Single().Str("outcome")=="control_lost" && !Json.Encode(cut).Contains("private-title"),
                    "key released at once, "+kind+" name is unknown ("+(released-lost)+" ms)");
            }

            var hand=new SoftRig();
            var old=hand.Click();
            Moved(hand);
            Check(hand.Call("click",old).Str("reason")=="pointer_moved" && hand.Window()["foreground"]==null &&
                of(hand).Single()["foreground"]==null,"a moved mouse names no program");

            foreach(var held in new[]{new{Keys=new[]{17},Name="Ctrl"},new{Keys=new[]{16},Name="Shift"},new{Keys=new[]{18},Name="Alt"},
                new{Keys=new[]{92},Name="Win"},new{Keys=new[]{17,16},Name="Ctrl+Shift"}}){
                var r=new SoftRig();
                var click=r.Click();
                // The operator holds the right one, ours is the left.
                foreach(int k in held.Keys){r.D.Key(k,true);if(k!=92)r.D.Key(k==16?161:k==17?163:165,true);}
                var m=r.Call("click",click);
                line=of(r).Single();
                Check(m.Str("reason")=="modifier_held" && m.Str("heldModifier")==held.Name && line.Str("heldModifier")==held.Name &&
                    line.Str("reason")=="modifier_held" && line.Str("outcome")=="refused" && !r.S.LostControl && r.Clicks()==0,"held "+held.Name);
            }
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
            // The tick used to pause the session (#179). Now it stops the timers and spends
            // the picture, and the pause of the checks below comes from a refused click.
            var lateClick=new Map{{"sessionId",s.Id},{"operationId","late-click"},{"kind","left"},{"x",900},{"y",226}};
            long scheduled=0;
            server.HudTick(server.hudTimer,200,ref scheduled);
            Check(!s.LostControl && s.RestDue && server.hudTimer==null && server.scanTimer==null && server.droneTimer==null &&
                server.hudPause=="focus_or_geometry_changed" && s.DirectFrame==0 && d.InBackground &&
                Equals(call("get_window",new Map())["focusPaused"],false) && call("shortcut",old).Str("reason")=="stale_frame",
                "HUD tick stops the timers, spends the picture and does not pause");
            d.InBackground=false;
            lateClick["sourceFrameId"]=call("screenshot",new Map())["frameId"];
            d.InBackground=true;
            server.hudTimer=new Timer(_=>{},null,Timeout.Infinite,Timeout.Infinite);
            server.scanTimer=new Timer(_=>{},null,Timeout.Infinite,Timeout.Infinite);
            server.droneTimer=new Timer(_=>{},null,Timeout.Infinite,Timeout.Infinite);
            Check(Equals(call("click",lateClick)["focusPaused"],true) && s.FocusPaused,"a click without the window pauses");
            var paused=call("get_window",new Map());
            Check(s.FocusPaused && Equals(paused["focusPaused"],true) && Equals(paused["controlLost"],false) &&
                paused["foreground"].AsMap().Str("process")=="rival" &&
                server.hudTimer==null && server.hudPause=="focus_or_geometry_changed" && s.DirectFrame==0 &&
                d.InBackground,"the pause steals no focus");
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
                Check(outer.Front==null && outer.FocusPaused && owner.Effects==0,"passive combat focus loss reaches parent as pause");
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
            TestSoftPause();
            TestForeground();
            TestFocusReturn();
            var keys=RolePolicy.Keys();
            var s=new Session("mouse",new Demo(),true,keys,true);
            var server=new Server("mouse",s);
            var catalog=Json.Parse(Json.Encode(server.DirectCatalog(Tools.List("mouse","fast",keys,true,true)))).AsMap();
            var tools=catalog.Items("tools",64).Select(t=>t.AsMap().Str("name")).ToArray();
            var flight=MissionStage.Catalog(RolePolicy.Current).Select(t=>Json.Parse(Json.Encode(t)).AsMap().Str("name")).ToArray();
            foreach(var name in new[]{"ship_telemetry","drone","dscan","hacking_vision","combat_reflex"})
                Check(tools.Contains(name) && flight.Contains("eveos_"+name),name);
            // The fight by a blueprint (#129) belongs to DirectPilot alone.
            Check(tools.Count(n=>n=="combat_blueprint")==1 && !flight.Any(n=>n.Contains("blueprint")),"the blueprint tool only in DirectPilot");
            Check(tools.Where(n=>n!="combat_blueprint").Select(n=>"eveos_"+n).OrderBy(n=>n).SequenceEqual(flight.OrderBy(n=>n)),"catalog parity");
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
