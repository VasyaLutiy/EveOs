using System;
using System.IO;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace EveOS
{
    // Local JSON-RPC over newline-delimited UTF-8. Never send diagnostics to stdout.
    sealed partial class Server
    {
        readonly object gate=new object(), outputGate=new object();
        readonly Session session;
        readonly string mode;
        bool initialized;
        bool debug;
        DebugLog log;
        volatile bool stopped;
        string stopReason;
        object activeId;
        Task active;
        CancellationTokenSource cancel;
        readonly StreamWriter output=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false),65536) {
            NewLine="\n", AutoFlush=true
        };
        Server(string m,int pid,bool fast=false,KeyBindings bindings=null) : this(m,new Session(m,pid,fast,bindings)) {}
        internal Server(string m,Session supplied,bool debug=false)
        {
            mode=m; session=supplied; this.debug=debug;
#if DSCAN
            if(Tools.Allows(m,"ship_telemetry",session.PressEnabled,session.CombatEnabled,session.FocusEnabled)){
                session.ObserveFrame=ObserveHud;
                session.ModuleState=name=>hudTimer==null || name!="mwd" && name!="cloak"?null:(string)HudSummary(false)[name];
                session.ModuleSample=SampleModule;
                session.PublishModuleCheck=PublishModuleCheck;
                session.GuardFailed=why=>{
#if MANAGED_FLIGHT && COMBAT_REFLEX
                    reaction=null;
#endif
                    hudBound=false;
                    if(hudTimer!=null)PauseTelemetry(why);
#if DIRECT_PILOT
                    // A quick return must not resurrect a previous scheduled key press.
                    if(scanTimer!=null && !Alert)Disarm(why);
                    if(droneTimer!=null)SuspendDrones(why);
#endif
                };
            }
#endif
        }

        void Write(object response,CallTrace trace=null)
        {
            if (trace==null)
            {
                string plain=Json.Encode(response);
                lock(outputGate) output.WriteLine(plain);
                return;
            }
            long start=Stopwatch.GetTimestamp();
            try
            {
                trace.Delivery="encode_failed";
                string line=Json.Encode(response);
                trace.Fields["serializeMs"]=trace.Since(start);
                trace.Delivery="write_failed";
                start=Stopwatch.GetTimestamp();
                lock(outputGate) output.WriteLine(line);
                trace.Fields["writeMs"]=trace.Since(start);
                trace.Delivery="written";
                trace.Fields["replyBytes"]=Encoding.UTF8.GetByteCount(line)+1;
            }
            finally { trace.Finish(); }
        }
        void Reply(object id,object result,CallTrace trace=null)
        {
#if DIRECT_PILOT || HUGE_SHADOW
            // Dispatcher denials may never reach Session.Call. Only decode errors.
            if(trace!=null && trace.Reason==null){
                try{
                    if(Equals(Field(result,"isError"),true)){
                        trace.Status="rejected";
                        trace.Reason="mcp_refused";
                        var blocks=(System.Collections.Generic.IEnumerable<object>)Field(result,"content");
                        foreach(var block in blocks){
                            var meta=Json.Parse((string)Field(block,"text")).AsMap();
                            trace.Reason=CallTrace.SafeReason(meta.Get("reason") as string)??"mcp_refused";
                            break;
                        }
                    }
                }catch{ /* Diagnostics must not change the reply. */ }
            }
#endif
            Write(new {jsonrpc="2.0", id=id, result=result},trace);
        }
        void Error(object id,int code,string message,CallTrace trace=null) { Write(new {jsonrpc="2.0", id=id, error=new {code=code,message=message}},trace); }
        void Reject(object id,int code,string message,string reason,long received)
        {
            var trace=log==null?null:log.Begin("unknown",null,received);
            if (trace!=null) { trace.Status="rejected"; trace.Reason=reason; }
            Error(id,code,message,trace);
        }

        // Caller holds gate. Keep the first cause even after stdin is closed.
        void MarkStopped(string reason)
        {
            if(stopped) return;
#if REFLEX_PILOT
            FightStop(reason);
#endif
#if DIRECT_PILOT
            var job=directJobs.Current;
            if(job!=null)job.Stop(reason);
#endif
            stopReason=reason;
            stopped=true;
            if (log!=null) log.Stopping(reason);
        }
        void Stop(string reason="eof")
        {
#if REFLEX_PILOT
            FightStop(reason);
#endif
#if DIRECT_PILOT
            var job=directJobs.Current;
            if(job!=null)job.Stop(reason);
#endif
            Task task;
            lock(gate)
            {
                MarkStopped(reason);
#if DSCAN
                scanStop.Cancel();
#endif
                if(cancel!=null) cancel.Cancel();
                task=active;
            }
            try {if(task!=null)task.Wait();}
            finally {
#if REFLEX_PILOT
                FightClose();
#endif
#if DIRECT_PILOT
                directJobs.Close(reason);
#endif
#if HUGE_SHADOW
                shadowJobs.Close(reason);
#endif
            }
#if DSCAN
            lock(deviceGate) { CancelSchedule(); StopDrones(); StopTelemetry(); }
#endif
        }
        void Call(object id,Map p,long received)
        {
            string name=p.Str("name");
#if DIRECT_PILOT
            WakeBind(p);
#endif
            Map args=p.ContainsKey("arguments") ? p.Get("arguments").AsMap() : new Map();
            bool allowed=Tools.Allows(mode,name,session.PressEnabled,session.CombatEnabled,session.FocusEnabled);
#if DIRECT_PILOT
            allowed=name=="combat_reflex" || name=="combat_reflex_async"?DirectAllowed:allowed && RolePolicy.Current.Pilot(name) && session.Bindings.AllowsPilotTool(name);
#endif
#if REFLEX_PILOT
            if(name=="combat_blueprint" && directOrder==null && DirectAllowed){FightRequest(id,args,received);return;}
#endif
            if(!allowed) { Reject(id,-32602,"Unknown tool","unknown_tool",received); return; }
            if(name=="execute_sequence" && Object.Equals(args.Get("stop"),true))
            {
                args.Only("stop");
                Stop("requested");
                Reply(id,Session.Report(new {status="stopped",sessionId=session.Id,
                    releaseSucceeded=!session.ReleaseFailed},session.ReleaseFailed)); return;
            }
            var trace=log==null?null:log.Begin(name,args,received);
            lock(gate)
            {
#if DSCAN
                // A concurrent status read never takes ownership of the active call.
                if(!stopped && cancel!=null && !cancel.IsCancellationRequested){
                    var progress=ModuleStatus(name,args,trace);
                    if(progress!=null){Reply(id,progress,trace);return;}
                }
#endif
                if(stopped || cancel!=null)
                {
                    if (trace!=null) { trace.Status="rejected"; trace.Reason=stopped?"stopped":"busy"; trace.Halted=stopped; }
                    if(trace!=null && stopped) trace.Fields["stopReason"]=stopReason;
                    Reply(id,Session.Report(new {status="rejected",reason=stopped?"stopped":"busy",stopReason=stopReason,
                        inputCompleted=false,releaseSucceeded=!session.ReleaseFailed,visualConfirmed=false,visualStatus="no_frame"},true),trace);
                    return;
                }
                activeId=id;
#if DSCAN
                if(name=="dscan" && args.Count==1 && Object.Equals(args.Get("action"),"stop")) RequestScanStop();
#endif
                cancel=new CancellationTokenSource();
                CancellationToken token=cancel.Token;
                // The reader stays available for cancellation while actions are running.
                active=Task.Run(delegate {
#if DSCAN
                    object result;
#if DIRECT_PILOT
                    result=DirectDispatch(name,args,token,trace,received);
#else
                    lock(deviceGate) {
                        result=TelemetryCall(name,args,token,trace);
                    }
#endif
#else
                    object result=session.Call(name,args,token,trace);
#endif
                    lock(gate)
                    {
                        if (session.Halted)
                        {
                            MarkStopped(session.ReleaseFailed?"release_failed":session.EmergencyReason);
                        }
                        if (trace!=null) trace.Halted=stopped;
                        cancel.Dispose(); cancel=null; activeId=null;
                        try {
                            Reply(id,result,trace);
#if DIRECT_PILOT
                            if(name=="combat_reflex_async" && directJobs.Current!=null &&
                                ReferenceEquals(result,directJobs.Current.Receipt)){
                                if(token.IsCancellationRequested || stopped)directJobs.Close("cancelled");
                                else directJobs.Delivered();
                            }
                            if(name=="reaction_test")ReactionDelivered(result,Stopwatch.GetTimestamp());
#endif
                        }
                        catch
                        {
                            MarkStopped("reply_failed");
                            throw;
                        }
                    }
                });
            }
        }
        void Dispatch(string line)
        {
            long received=Stopwatch.GetTimestamp();
            object request;
            try { request=Json.Parse(line); }
            catch { Reject(null,-32700,"Parse error","parse_error",received); return; }
            var m=request as Map;
            if(m==null || (m.Get("jsonrpc") as string)!="2.0" || !(m.Get("method") is string))
            { Reject(null,-32600,"Invalid request","invalid_request",received); return; }
            string method=(string)m["method"];
            Map p=m.Get("params") as Map;
            if(!m.ContainsKey("id"))
            {
                if(method=="notifications/cancelled" && p!=null)
                    lock(gate) if(cancel!=null && Object.Equals(p.Get("requestId"),activeId)) cancel.Cancel();
                return;
            }
            object id=m["id"];
            if(!(id is string || id is int || id is long)) { Reject(null,-32600,"Invalid id","invalid_id",received); return; }
            if(p==null) p=new Map();
            try
            {
                if(method=="ping") { Reply(id,new {}); return; }
                if(method=="initialize")
                {
                    string version=p.Str("protocolVersion");
                    if(version!="2024-11-05" && version!="2025-03-26" && version!="2025-06-18") version="2025-11-25";
                    initialized=true;
                    Reply(id,new {
                        protocolVersion=version, capabilities=new { tools=new {listChanged=false} },
                        serverInfo=new { name=session.MouseSimulation?"EveOS.MouseDemo":"EveOS", version=mode=="mouse" ? ServerVersion.Mouse : mode=="click" ? "0.1.4" : mode=="hover" ? "0.1.3" : mode=="pointer" ? "0.1.2" : "0.1.1" },
                        instructions=session.MouseSimulation ? "Offline virtual mouse and keyboard. All images are synthetic. No game or desktop input." :
                            mode=="mouse" ?
#if DIRECT_PILOT
                            (directOrder==null?PilotRuntime.Current.TargetSelection.Briefing()+" ":"")+
#endif
                            (session.CombatEnabled && session.FocusEnabled?"For hacking, use hacking_vision for board and utility hints. Compare nodes with slots. Name the board region Board for analysis after clicks. ":"")+
                            (session.EmergencyReason=="ctrl_shift_f12"?"Ctrl+Shift+F12 stops this server. Esc may cancel a current action without stopping the server. Never replay interrupted input. ":"")+
                            "Real mouse. Default speed: "+session.DefaultSpeed+". Use a fresh screenshot for hover, click, drag or scroll. Use get_cursor for move_cursor. Each screenshot or get_cursor replaces the previous source. get_keyboard reads state only. "+
                            (session.FocusEnabled?"When switching from chat to EVE for a requested action, start with focus_game instead of screenshot. It provides a fresh source frame. ":"")+
                            (session.CombatEnabled ? "Combat enabled. Check get_window.combat and actual client bindings. Use a fresh screenshot for shortcut or press_key. Never type into chat." :
                            session.PressEnabled ? "press_key requires a fresh screenshot and permits only "+String.Join(", ",session.Bindings.Names)+"." : "No keyboard input.")+" Inspect the result and never retry input." :
                            mode=="click" ?
                            "Real mouse clicks. Inspect a fresh screenshot before each click. Use its frameId once and a unique operationId. Confirm the result from the returned image. Never replay a click." :
                            mode=="hover" ?
                            "Hover only. Select a visible target from screenshot. Use its sessionId and frameId once. Inspect the returned image for a tooltip. Never retry a movement." :
                            mode=="pointer" ?
                            "Pointer mode. Only move_cursor can move the real cursor. Read get_cursor immediately before a move. Use original client pixels. Never retry a move." :
                            "Mode: "+mode+". get_cursor is a standalone read. Use screenshot before actions. Use original client pixels."
                    });
                    return;
                }
                if(method!="tools/list" && method!="tools/call")
                {
                    if (log!=null) log.UnsupportedMethod(method);
                    Error(id,-32601,"Method not found");
                    return;
                }
                if(!initialized) { Reject(id,-32600,"Initialize first","not_initialized",received);return; }
#if TRIO_FIELD
                FieldRequest(method,id,p);
#else
                if(method=="tools/list") {
                    object catalog=Tools.List(mode,session.DefaultSpeed,session.Bindings,session.FocusEnabled,session.AutoMoveAway);
#if DIRECT_PILOT
                    catalog=DirectCatalog(catalog);
#endif
                    Reply(id,catalog);
                }
                else Call(id,p,received);
#endif
            }
            catch(ArgumentException ex) { Reject(id,-32602,ex.Message,"invalid_params",received); }
        }
        internal void Run()
        {
#if DIRECT_PILOT
            using (directHost=new DirectHost())
#else
            using (var host=mode=="capture" ? null : new InputHost(session.MouseSimulation || mode=="demo",false))
#endif
#if DIRECT_PILOT || HUGE_SHADOW
            using (log=DebugLog.Open(session,errorsOnly:!debug))
#else
            using (log=debug?DebugLog.Open(session):null)
#endif
            using (var escape=session.MonitorsEscape ? new Timer(delegate {
                if (!stopped && session.EmergencyPressed()) Stop(session.EmergencyReason);
            },null,0,20) : null)
            using (var input=new StreamReader(Console.OpenStandardInput(),new UTF8Encoding(false)))
            {
#if DIRECT_PILOT
                directJobs.Diagnostics=log;
                WakeOpen();
#elif HUGE_SHADOW
                shadowJobs.Diagnostics=log;
#endif
                try
                {
                    string line;
                    while((line=input.ReadLine())!=null)
                    {
                        if(line.Length>65536) { Reject(null,-32600,"Request too large","request_too_large",Stopwatch.GetTimestamp()); continue; }
                        if(line.Length!=0) Dispatch(line);
                    }
                }
                finally {
#if DIRECT_PILOT
                    WakeClose();
#endif
                    Stop();
                }
            }
        }
#if DIRECT_PILOT
        // The reasons about colours are Russian. Nothing else is printed after this.
        static void Rejected(Exception e){
            try{Console.OutputEncoding=new UTF8Encoding(false);}catch(IOException){}
            Console.Error.WriteLine("Pilot profile rejected: "+e.Message);
        }
#endif
        static int Main(string[] args)
        {
#if CAPTURE_ONLY
#if WINDOW_OBSERVATION
            if(args.Length!=1 || args[0]!="--observe-window") return 2;
#else
            if(args.Length!=1 || args[0]!="--capture")
            {
                Console.Error.WriteLine("EveOS.Capture.exe accepts only --capture");
                return 2;
            }
#endif
            var server=new Server("capture",0);
#elif MOUSE_ONLY
#if DIRECT_PILOT
            // Not a server: the window of the pilot around one. It never touches the game.
            if(args.Length>1 && (args[0]==CodexHost.Flag || args[0]==CodexHost.CheckFlag)){
                var rest=new string[args.Length-1];
                Array.Copy(args,1,rest,0,rest.Length);
                try{return args[0]==CodexHost.Flag?CodexHost.Run(rest):CodexHost.Check(rest);}
                catch(Exception e){WakeLog.Write("window_failed",new Map{{"reason",e.GetType().Name}});Console.Error.WriteLine("Codex window: "+e.GetType().Name);return 1;}
            }
            if(args.Length>=1 && args.Length<=2 && args[0]=="--check-profile"){
                try{
                    var keys=PilotChannel.ProfileKeys(PilotProfile.Load(args.Length==2?args[1]:null));
                    bool showKeys=RolePolicy.Current.Pilot("press_key");
                    Console.WriteLine(Json.Encode(new {pilotProfile=keys.PilotInfo,manualFlight=showKeys?keys.PressKeys.ManualFlight:null,allowedKeys=showKeys?keys.Names:new string[0],
                        allowedClickModifiers=keys.ClickModifiers,keyboard=keys.Keyboard.Describe(showKeys),commands=keys.Combat.Commands}));
                    return 0;
                }catch(Exception e){Rejected(e);return 2;}
            }
            string order=null;
            string mission=null;
            Guid grant=Guid.Empty;
#endif
#if REFLEX_PILOT
            bool blueprint=false;
#endif
            bool fast=false,press=false,diagnostics=false,combat=false,focus=false,panic=false,moveAway=false,arrows=false;
            KeyBindings bindings=null;
            var combos=new System.Collections.Generic.List<string>();
            var modifiers=new System.Collections.Generic.List<string>();
            var overrides=new System.Collections.Generic.List<string>();
            const string bindingFlag="--combat-bind=";
            const string clickFlag="--click-modifier=";
            try
            {
                if (args.Length==0 || args[0]!="--mouse") throw new ArgumentException();
                for (int i=1;i<args.Length;i++)
                {
                    string flag=args[i];
#if REFLEX_PILOT
                    if(flag=="--blueprint" && !blueprint){blueprint=true;continue;}
#endif
#if DIRECT_PILOT
                    if(flag.StartsWith("--mission=",StringComparison.Ordinal) && mission==null){
                        mission=flag.Substring("--mission=".Length);
                        continue;
                    }
                    if(flag.StartsWith("--reflex=",StringComparison.Ordinal) && order==null) {
                        order=DirectOrder(flag.Substring(9));
                        continue;
                    }
                    if(flag.StartsWith("--grant=",StringComparison.Ordinal) && grant==Guid.Empty &&
                        Guid.TryParseExact(flag.Substring(8),"N",out grant) && grant!=Guid.Empty)continue;
#endif
                    if (flag=="--fast" && !fast) fast=true;
                    else if (flag=="--focus" && !focus) focus=true;
                    else if (flag=="--panic-chord" && !panic) panic=true;
                    else if (flag=="--move-away" && !moveAway) moveAway=true;
                    else if (flag=="--debug" && !diagnostics) diagnostics=true;
                    else if (flag=="--press" && !press) press=true;
                    else if (flag=="--arrows" && !arrows) arrows=true;
                    else if (flag=="--combat" && !combat) combat=true;
                    else if (flag.StartsWith(bindingFlag,StringComparison.Ordinal)) overrides.Add(flag.Substring(bindingFlag.Length));
                    else if (flag.StartsWith("--combo=",StringComparison.Ordinal)) combos.Add(flag.Substring(8));
                    else if (flag.StartsWith(clickFlag,StringComparison.Ordinal)) modifiers.Add(flag.Substring(clickFlag.Length));
                    else throw new ArgumentException();
                }
                if (!combat && overrides.Count>0) throw new ArgumentException();
#if DIRECT_PILOT
                if(!press || !combat || !focus || overrides.Count!=0)throw new ArgumentException();
                try{
                    var profile=PilotProfile.Load(mission);
                    var runtime=new PilotRuntime(profile,combos.ToArray(),modifiers.ToArray(),arrows);
                    bindings=runtime.Keys;
                    if(order!=null && !bindings.AllowReflex)throw new InvalidDataException("pilot_profile_trial_denied");
                    PilotRuntime.ConfigureDirect(runtime);
                }catch(Exception e){
                    Rejected(e);
                    return 2;
                }
#else
                if (press) bindings=new KeyBindings(combos.ToArray(),modifiers.ToArray(),combat?new CombatProfile(overrides.ToArray()):null,arrows,combat && focus);
                else if (combos.Count!=0 || modifiers.Count!=0 || combat || arrows) throw new ArgumentException();
#endif
            }
            catch(ArgumentException)
            {
                Console.Error.WriteLine("EveOS.Mouse.exe --mouse [--fast] [--debug] [--focus] [--panic-chord] [--move-away] [--press [--arrows] [--combo=Alt+C ...] [--click-modifier=Ctrl ...] [--combat [--combat-bind=command:key ...]]]");
                return 2;
            }
            var server=new Server("mouse",new Session("mouse",0,fast,bindings,focus),diagnostics);
            if(panic) server.session.UsePanicChord();
            server.session.AutoMoveAway=moveAway;
#if DIRECT_PILOT
            if(!panic || !focus || !combat || !press || overrides.Count!=0 ||
                !String.IsNullOrEmpty(Environment.GetEnvironmentVariable("EVEOS_THREAD")))return 2;
            server.directOrder=order;
            server.session.ShowPressKeys=RolePolicy.Current.Pilot("press_key");
            if((order==null)!=(grant==Guid.Empty))return 2;
            server.directGrant=grant;
#if REFLEX_PILOT
            if(blueprint && (order!=null || mission!=null))return 2;
            server.FightOpen=blueprint;
#endif
#endif
#elif CLICK_ONLY
            if(args.Length!=1 || args[0]!="--click")
            {
                Console.Error.WriteLine("EveOS.Click.exe accepts only --click");
                return 2;
            }
            var server=new Server("click",0);
#elif HOVER_ONLY
            if(args.Length!=1 || args[0]!="--hover")
            {
                Console.Error.WriteLine("EveOS.Hover.exe accepts only --hover");
                return 2;
            }
            var server=new Server("hover",0);
#elif POINTER_ONLY
            if(args.Length!=1 || args[0]!="--pointer")
            {
                Console.Error.WriteLine("EveOS.Pointer.exe accepts only --pointer");
                return 2;
            }
            var server=new Server("pointer",0);
#else
            string mode="demo";
            int pid=0;
            if(args.Length==1 && args[0]=="--capture") mode="capture";
            else if(args.Length==2 && args[0]=="--live" && Int32.TryParse(args[1],out pid) && pid>0) mode="live";
            else if(args.Length!=0 && !(args.Length==1 && args[0]=="--demo"))
            {
                Console.Error.WriteLine("EveOS.exe [--demo | --capture | --live PID]");
                return 2;
            }
            var server=new Server(mode,pid);
#endif
            Console.CancelKeyPress+=delegate(object sender,ConsoleCancelEventArgs e) { e.Cancel=true; server.Stop("console_cancel"); };
            try { server.Run(); return 0; }
            catch(IOException e) {
                Console.Error.WriteLine(e.Message=="input_host_busy"?
                    "input_host_busy: EveOS control is in use. Finish the active flight before starting another pilot.":e.GetBaseException().Message);
                return 1;
            }
            catch(Exception e) { Console.Error.WriteLine(e.GetBaseException().Message); return 1; }
        }
    }
}
