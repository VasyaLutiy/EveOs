using System;
using System.Collections.Generic;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    static partial class SeniorProgram
    {
        static void AlternateRoute(bool rejectEarlyDock)
        {
            var audit=new List<string>();
            using(var owner=new InputAuthority(5000,()=>0)) {
                var panel=new Demo();
                var channel=owner.Grant("sim",1,"route","turn",panel);
                using(var stage=new FlightStage(channel,new PanelLink(),audit.Add)) {
                    stage.Invoke("window","eveos_get_window",new Map());
                    int n=0;
                    foreach(var step in new[]{"undock","select_sun","warp_zero","select_home","select_home","home_menu","dock","hangar"}) {
                        stage.Invoke("observe"+n,"eveos_screenshot",new Map());
                        bool confirm=step=="hangar";
                        bool early=rejectEarlyDock && n==3;
                        var args=new Map{{"frame",stage.Frame},{"step",early?"dock":step}};
                        if(!confirm) {args["x"]=200+n*25;args["y"]=300;}
                        try { stage.Invoke("action"+n,confirm?"eveos_confirm":"eveos_click",args); }
                        catch(InvalidOperationException ex) {
                            if(!early || ex.Message!="wrong_step") throw;
                            Require(audit.FindAll(x=>x.StartsWith("attempt ")).Count==3,"early Dock sent");
                            return;
                        }
                        Require(!early,"early Dock accepted");
                        n++;
                    }
                    owner.Pause();
                    stage.Validate(Json.Encode(new {status="done",frame=stage.Frame,fact=FlightStage.Home,reason=(string)null}));
                    Require(audit.FindAll(x=>x.StartsWith("sent ")).Count==7,"alternate route");
                }
            }
        }
        static void RemoteStopCheck(bool manual)
        {
            long clock=0;
            using(var owner=new InputAuthority(InputAuthority.FlightTimeoutMs,()=>clock))
            using(var ready=new ManualResetEventSlim())
            using(var resume=new ManualResetEventSlim()) {
                var permit=new FlightPermit(owner,t=>owner.Grant("sim",1,"one",t,new Demo()),s=>{});
                bool rejected=false;
                int starts=0;
                var p=Sample();
                var d=new Director(p,x=>{},null,(link,target)=>{
                    starts++;
                    using(var stage=permit.Open("turn",link)) {
                        link.Attach(()=>owner.Pause(),hint=>true);
                        stage.Invoke("window","eveos_get_window",new Map());
                        stage.Invoke("image","eveos_screenshot",new Map());
                        ready.Set();
                        Require(resume.Wait(5000),"stop not delivered");
                        try {
                            stage.Invoke("late","eveos_click",new Map{
                                {"step","undock"},{"frame",stage.Frame},{"x",100},{"y",200}});
                        } catch(InvalidOperationException ex) {
                            rejected=ex.Message=="flight_closed" || ex.Message=="order_revoked";
                        }
                        link.Detach(false);
                    }
                },100,null,permit);
                d.Receive(Message(1,"/flight",101),101);
                try {
                    Require(ready.Wait(5000),"mock flight start");
                    d.Receive(Message(2,manual?"/takeover":"/stop",102),102);
                    Require(permit.Revoked && permit.Manual==manual && owner.Mode!=ControlMode.Pilot,"stop ineffective");
                } finally { resume.Set(); }
                Settle(d,103);
                permit.Pulse();
                d.Receive(Message(3,"/flight",104),104);
                Require(rejected && owner.Effects==1 && !d.Busy && starts==1 && !p.Running &&
                    owner.Mode==(manual?ControlMode.Manual:ControlMode.Paused),"late input after stop");
            }
        }
        static void RouteChecks()
        {
            using(var owner=new InputAuthority(5000,()=>0)) {
                var permit=new FlightPermit(owner,t=>owner.Grant("sim",1,"one",t,new Demo()),s=>{});
                int launches=0;
                var d=new Director(Sample(),x=>{},context=>{
                    string text=(string)Json.Parse(context).AsMap()["current"];
                    bool route=text.Contains("маршрут") || text.Contains("Солнца");
                    return SeniorBrain.ParseFlight(Json.Encode(new {intent=route?"route":"mission",reply="",
                        order=route?"":text=="/dock"?"Пристыкуйся к исходной станции.":"Выйди из ангара.",skills=new string[0]}));
                },(link,t)=>launches++,100,null,permit);
                int id=0;
                foreach(var text in new[]{"Старшая, отправь Малую до Солнца и обратно","/dock","/undock","Выполни андок","Выполни полный маршрут через звезду домой","/flight"}) {
                    long stamp=101+id;
                    d.Receive(Message(++id,text,stamp),stamp);
                    Settle(d,stamp);
                    Require(!permit.Used && launches==id,"wrong dispatch");
                }
                d.Receive(Message(++id,"/shutdown",109),109);
                Require(d.ShutdownRequested && permit.Revoked && owner.Mode==ControlMode.Paused,"shutdown");
            }
            Console.WriteLine("PASS / natural route, single action, model fallback and explicit /flight");
        }
        static void NewOrderAfterRefusal()
        {
            var audit=new List<string>();
            var trace=new List<string>();
            var channels=new List<PilotChannel>();
            using(var owner=new InputAuthority(5000,()=>0)) {
                var permit=new FlightPermit(owner,t=>{
                    var channel=owner.Grant("sim",1,"run",t,new Demo());
                    channels.Add(channel);
                    return channel;
                },audit.Add);
                int launches=0;
                var p=Sample();
                var d=new Director(p,x=>{},null,(link,target)=>{
                    using(var stage=link.Live.Open("turn"+(++launches),link)) {
                        stage.Invoke("window","eveos_get_window",new Map());
                        stage.Invoke("image","eveos_screenshot",new Map());
                        if(launches==1) throw new InvalidOperationException("pointer_moved");
                        Require(!owner.Accepts(channels[0]) && owner.Accepts(channels[1]),"stale pilot retained");
                    }
                },100,null,permit,trace.Add);
                d.Receive(Message(1,"/flight",101),101);
                d.Receive(Message(2,"/flight",102),102);
                Settle(d,104);
                Require(launches==1 && !permit.Used && !p.Running && owner.Mode==ControlMode.Paused &&
                    trace.Contains("flight_refused_pointer_moved") && d.Status(104).Contains("Жду"),"refusal did not release order");
                d.Receive(Message(1,"/flight",105),105);
                d.Receive(Message(3,"/flight",103),105);
                d.Receive(Message(4,"/flight",104),105);
                Require(!d.Busy && launches==1,"old order replayed");
                d.Receive(Message(5,"/flight",106),106);
                Settle(d,107);
                Require(launches==2 && channels.Count==2 && !permit.Used && owner.Mode==ControlMode.Paused &&
                    audit.FindAll(s=>s=="closed Paused effects=1").Count==2,"new explicit order not isolated");
                owner.Panic();
                d.Receive(Message(6,"/flight",108),108);
                Require(!d.Busy && launches==2 && owner.Mode==ControlMode.Locked,"panic bypass");
            }
            // Only the fresh simulator owner can clear the marker this panic test just created.
            using(var simulation=new InputAuthority(5000,()=>0)) simulation.RecoverAfterInspection();
            Console.WriteLine("PASS / pointer_moved, stale and duplicate commands denied, fresh /flight uses new channel, panic remains locked");
        }
        static void FlightChecks()
        {
            RouteChecks();
            NewOrderAfterRefusal();
            RemoteStopCheck(false);
            RemoteStopCheck(true);
            Console.WriteLine("PASS / Telegram /stop and /takeover before delayed click, no restart or input");
            foreach(bool renewal in new[]{false,true}) {
                long clock=0;
                using(var owner=new InputAuthority(InputAuthority.FlightTimeoutMs,()=>clock)) {
                    var permit=new FlightPermit(owner,t=>owner.Grant("sim",1,"one",t,new Demo()),s=>{});
                    clock=300;
                    permit.Pulse(0); // Reply was delivered at zero, before the event loop processed it.
                    Require(permit.Claim(),"admission");
                    clock=4000;
                    using(var stage=permit.Open("delayed",new PanelLink{Live=permit})) {
                        clock=4999;
                        Require(stage.Renew(owner),"early deadline");
                        if(renewal) {
                            permit.Pulse(4800);
                            clock=9799;
                            Require(stage.Renew(owner),"early renewed deadline");
                        }
                        clock++;
                        Require(!stage.Renew(owner),"late deadline");
                        permit.Pulse(clock);
                        Require(permit.Revoked && owner.Mode==ControlMode.Paused && owner.Effects==0,"late reconnect");
                    }
                }
            }
            Console.WriteLine("PASS / delayed grant and poll, input expires at 5000 ms, late reconnect cannot resume");
            AlternateRoute(false);
            AlternateRoute(true);
            Console.WriteLine("PASS / alternate warp, inspect two station rows, menu Dock, premature Dock denied");
            var steps=new[]{"undock","sun_menu","warp_zero","warp_active","select_home","dock","hangar"};
            foreach(string reason in new[]{null,"station_name_unreadable","untrusted_text","false_done"}) {
                int launches=0;
                using(var owner=new InputAuthority(15000)) {
                    var audit=new List<string>();
                    var permit=new FlightPermit(owner,t=>owner.Grant("synthetic",1,"one",t,new Demo()),audit.Add);
                    var p=Sample();
                    var d=new Director(p,x=>{},null,(link,target)=>{
                        launches++;
                        using(var stage=link.Live.Open("turn",link)) {
                            stage.Invoke("initial","eveos_get_window",new Map());
                            for(int i=0;i<steps.Length;i++) {
                                stage.Invoke("observe"+i,"eveos_screenshot",new Map());
                                if(i==4 && reason!=null) {
                                    owner.Pause();
                                    bool done=reason=="false_done";
                                    var report=stage.Validate(Json.Encode(new {status=done?"done":reason=="untrusted_text"?"blocked":"uncertain",
                                        frame=stage.Frame,fact=done?FlightStage.Home:null,reason=done?null:reason}));
                                    link.Done=Equals(report["status"],"done");
                                    return;
                                }
                                var args=new Map{{"frame",stage.Frame},{"step",steps[i]}};
                                bool confirm=i==3 || i==6;
                                if(!confirm) {args["x"]=100+i*10;args["y"]=200;}
                                stage.Invoke("action"+i,confirm?"eveos_confirm":"eveos_click",args);
                            }
                            owner.Pause();
                            stage.Validate(Json.Encode(new {status="done",frame=stage.Frame,fact=FlightStage.Home,reason=(string)null}));
                            link.Done=true;
                        }
                    },100,null,permit);
                    d.Receive(Message(1,"/flight",100),101);
                    d.Receive(Message(2,"/flight",102),115);
                    d.Receive(Message(3,"/flight",115,11),115);
                    Require(!d.Busy && !permit.Used,"old or foreign live order");
                    d.Receive(Message(4,"/flight",116),116);
                    Settle(d,116,20000);
                    Require(launches==1 && p.Fact.Contains("подтвердила возврат")==(reason==null) &&
                        audit.FindAll(s=>s=="initial_focus").Count==1 &&
                        audit.FindAll(s=>s.StartsWith("sent ")).Count==(reason==null?5:3) &&
                        audit.FindAll(s=>s.StartsWith("reported ")).Count==(reason==null?2:1) && owner.Mode==ControlMode.Paused,
                        "flight failed "+p.Fact);
                    if(reason=="false_done") Require(p.Fact.Contains("unverified_dock"),"early success");
                    else if(reason!=null) {
                        string code=reason=="untrusted_text"?"other":reason;
                        Require(p.Fact.Contains("выбор исходной станции") && p.Fact.Contains("последний кадр") &&
                            p.Fact.Contains(code=="other"?"Точная причина не указана":"Полное имя станции не читается") &&
                            !p.Fact.Contains("untrusted_text") && !audit.Exists(s=>s.Contains("untrusted_text")) &&
                            audit.Exists(s=>s.Contains("step=select_home") && s.EndsWith("reason="+code)),"stop report "+p.Fact);
                    }
                    d.Receive(Message(4,"/flight",117),117);
                    d.Receive(Message(5,"/flight",116),117);
                    Require(!d.Busy && launches==1,"repeated flight");
                    Require(!permit.Used && !permit.Revoked,"previous order still occupied");
                }
            }
            Console.WriteLine("PASS / simulated Telegram order, five MCP clicks, warp and dock reports, one permit");
            Console.WriteLine("PASS / stop at select_home, safe reason and frame, unverified dock rejected");
            using(var owner=new InputAuthority(5000,()=>0)) {
                var panel=new Demo{InBackground=true};
                var channel=owner.Grant("sim",1,"one","test",panel);
                using(var stage=new FlightStage(channel,new PanelLink(),s=>{})) {
                    stage.Invoke("window","eveos_get_window",new Map());
                    Require(panel.InBackground && owner.Effects==0,"inspection activated client");
                    stage.Invoke("first","eveos_screenshot",new Map());
                    stage.Invoke("second","eveos_screenshot",new Map());
                    Require(!panel.InBackground && owner.Effects==1,"expected exactly one activation");
                    panel.InBackground=true;
                    bool refused=false;
                    try { channel.InitialFlightFrame(); }
                    catch(InvalidOperationException e) { refused=e.Message=="initial_focus_used"; }
                    Require(refused,"second activation accepted");
                    refused=false;
                    try { stage.Invoke("click","eveos_click",new Map{{"step","undock"},{"x",200},{"y",300},
                        {"frame",stage.Frame}}); }
                    catch(InvalidOperationException e) { refused=e.Message=="inactive_client"; }
                    Require(refused && panel.InBackground && owner.Effects==1,"input after focus loss");
                }
            }
            Console.WriteLine("PASS / inactive start, one activation, no refocus or click after focus loss");
            foreach(var refusal in new[]{"wrong_step","stale_frame","unexpected_tool","takeover","heartbeat"}) {
                long clock=0;
                using(var owner=new InputAuthority(5000,()=>clock)) {
                    var permit=new FlightPermit(owner,t=>owner.Grant("sim",1,"one",t,new Demo()),s=>{});
                    Require(permit.Claim(),"admission");
                    var link=new PanelLink{Live=permit};
                    using(var stage=permit.Open("test",link)) {
                        stage.Invoke("window","eveos_get_window",new Map());
                        stage.Invoke("image","eveos_screenshot",new Map());
                        if(refusal=="takeover") permit.Stop(true);
                        if(refusal=="heartbeat"){clock=5001;owner.Poll();}
                        var args=new Map{{"step",refusal=="wrong_step"?"dock":"undock"},{"x",200},{"y",300},
                            {"frame",refusal=="stale_frame"?0:stage.Frame}};
                        bool refused=false;
                        try { stage.Invoke("click",refusal=="unexpected_tool"?"eveos_press_key":"eveos_click",args); }
                        catch(InvalidOperationException e) {
                            refused=e.Message==(refusal=="takeover" || refusal=="heartbeat"?"order_revoked":refusal);
                        }
                        Require(refused && owner.Effects==1,"unexpected input after simulated focus "+refusal);
                    }
                }
            }
            Console.WriteLine("PASS / wrong step, stale frame, key, takeover and 5 s heartbeat expiry, no input after initial focus");
        }
    }
}
