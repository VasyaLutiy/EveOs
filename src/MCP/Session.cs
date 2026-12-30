using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace EveOS
{
    sealed class RegionSpec
    {
        public string Name;
        public Rectangle Bounds;
        public static List<RegionSpec> Read(Map args, int w, int h)
        {
            var list = new List<RegionSpec>();
            if (!args.ContainsKey("regions"))
            {
                list.Add(new RegionSpec { Name="client", Bounds=new Rectangle(0,0,w,h) });
                return list;
            }
            long total=0;
            foreach (object item in args.Items("regions", 8))
            {
                Map r = item.AsMap();
                r.Only("name x y width height");
                string name = r.Str("name");
                if (list.Any(v => v.Name == name)) throw new ArgumentException("duplicate_region");
                int x = r.Num("x",0,w-1), y = r.Num("y",0,h-1);
                var rect = new Rectangle(x,y,r.Num("width",1,w-x),r.Num("height",1,h-y));
                total += (long)rect.Width * rect.Height;
                if (total > 20000000) throw new ArgumentException("too_many_pixels");
                list.Add(new RegionSpec { Name=name, Bounds=rect });
            }
            return list;
        }
    }

    sealed class Session
    {
        readonly Device device;
        readonly PointerMotion pointer;
        readonly CaptureProfiles profiles;
        readonly string mode;
        public readonly string DefaultSpeed;
        public readonly KeyBindings Bindings;
        public bool PressEnabled { get { return Bindings!=null; } }
        // Visibility of the press_key tool. Other tools may share KeyBindings.
        internal bool ShowPressKeys=true;
#if DSCAN
        // Prefer the smallest complete image already in this reply. A partial crop
        // (or two disjoint crops) cannot provide a reading. Never capture again here.
        static object SpeedDisplayHint(Rectangle display,List<RegionSpec> regions)
        {
            int? index=null;
            long best=long.MaxValue;
            for(int i=0;i<regions.Count;i++){
                var box=regions[i].Bounds;
                long area=(long)box.Width*box.Height;
                if(area>=best || !box.Contains(display))continue;
                index=i;
                best=area;
            }
            return new {imageIndex=index,region=new {name="ownSpeed",x=display.X,y=display.Y,
                width=display.Width,height=display.Height}};
        }
#endif
        // The reflex on duty wants the ship (#156): what was pressed is finished and
        // released as ever, only the waiting for its picture is over.
        internal bool Hurry {get;set;}
        const string Hurried="reflex_took_the_ship";
        bool cutShort;
        bool Cut(){return Hurry && (cutShort=true);}
        public bool CombatEnabled { get { return PressEnabled && Bindings.Combat!=null; } }
        public readonly bool FocusEnabled;
        public bool MouseSimulation { get { return mode=="mouse" && device is Demo; } }
#if DSCAN
        internal Device ScanDevice { get { return device; } }
        internal Action<Bitmap> ObserveFrame { get; set; }
        ShipHud keyboardSource;
        internal Func<string,string> ModuleState;
        internal Func<ShipHud> ModuleSample;
        internal Action<object> PublishModuleCheck;
        string ReadSeries(ModuleRequest request,string op,int frame,int x,int y,CancellationToken token,
            CallTrace trace,long releasedAt)
        {
            var check=request.Verification;
            bool sent=releasedAt>=0;
            long start=sent?releasedAt:clock.ElapsedMilliseconds;
            check.Begin(start,sent,ModuleState!=null && ModuleState(request.Name)!=null);
            try {
                for(;;){
                    pointer.CheckAt(x,y,token);
                    long now=clock.ElapsedMilliseconds;
                    var sample=now-start>=check.Limit?null:ModuleSample();
                    pointer.CheckAt(x,y,token);
                    string live=ModuleState==null?null:ModuleState(request.Name);
                    now=clock.ElapsedMilliseconds;
                    string result=check.Observe(sample,now,live);
                    if(result!=null)return result;
                    if(PublishModuleCheck!=null)PublishModuleCheck(new {sessionId=Id,operationId=op,sourceFrameId=frame,
                        module=request.Name,slot=request.Slot,desired=request.Desired,verification=check.Report(now)});
                    int remaining=check.Limit-(int)(clock.ElapsedMilliseconds-start);
                    if(remaining>0)pointer.WaitAt(x,y,Math.Min(ModuleConfirmation.PollMs,remaining),token,cut:Cut);
                    if(!cutShort)continue;
                    // Before the press nothing goes down. After it only its proof is missing.
                    if(!sent)throw new InvalidOperationException(Hurried);
                    // The reflex must not press it again meanwhile.
                    Presses.Open(request.Slot,request.Desired);
                    return check.Cut(Hurried);
                }
            } catch {
                check.Interrupt();
                throw;
            } finally {
                check.Trace(trace==null?null:trace.Fields,clock.ElapsedMilliseconds);
                if(PublishModuleCheck!=null)PublishModuleCheck(null);
            }
        }
        // A screenshot provides the address and the expected initial state.
        // Huge requires independent fresh observations on each side of one
        // gesture. These captures never create another usable input frame.
        string ReadModule(ModuleRequest request,int x,int y,CancellationToken token)
        {
            if(!request.Huge)return request.State(ModuleSample());
            string first=null;
            long previous=clock.ElapsedMilliseconds;
            ShipHud last=keyboardSource;
            for(int i=0;;i++){
                if(i!=0)pointer.WaitAt(x,y,200,token);
                pointer.CheckAt(x,y,token);
                var sample=ModuleSample();
                pointer.CheckAt(x,y,token);
                long at=clock.ElapsedMilliseconds;
                if(sample==null || sample==last || sample.Huge==null || sample.Huge==last.Huge ||
                    at-previous>ShipEvents.FreshMs)return "unknown";
                string state=request.State(sample);
                if(state=="unknown" || (first!=null && first!=state))return "unknown";
                first=state;
                // Four observations cover the 600 ms minimum off interval.
                if(i>=(first=="inactive"?3:1))return first;
                previous=at;last=sample;
            }
        }
        internal Action<string> GuardFailed { get; set; }
        internal void InvalidateScanSource()
        {
            usableFrame=0;
            pointerSource=null;
            pointer.Invalidate();
        }
        internal PointerMotion ScanPointer { get { return pointer; } }
        internal void StopScanFault(bool releaseFailed) { Halted=true; ReleaseFailed|=releaseFailed; }
#endif
        readonly Dictionary<string,int> operations = new Dictionary<string,int>();
        int sourceCall,sourceImage,lastChangeCall;
        long sourceAt,changedAt;
        string lastChange;
        readonly Stopwatch clock = Stopwatch.StartNew();
        public readonly string Id = Guid.NewGuid().ToString("N");
        public bool Halted { get; private set; }
        internal volatile string ControlLossReason;
        internal bool LostControl { get { return ControlLossReason!=null; } }
        // passiveFocus: no key or click was cut short, focus_game may resume.
        // inputSent: a whole gesture went out just before, its effect is unknown.
        // source: a caller outside of Session.Call, which writes its own line.
        // front: who stood in front of EVE, seen by another device than ours.
        // look: somebody only wanted to see, no input was asked for.
        internal void NoteGuardFailure(string reason,bool passiveFocus=false,bool inputSent=false,string source=null,Foreground front=null,bool look=false)
        {
#if DIRECT_PILOT
            bool wasLost=LostControl;
            if(front==null && AboutFront(reason))front=device.Front;
#endif
            if(reason=="focus_or_geometry_changed" || reason=="wrong_foreground_client" ||
#if DIRECT_PILOT
                reason=="no_foreground_window" ||
#endif
                reason=="pointer_moved" || reason=="cursor_unavailable" || reason=="geometry_changed" || reason=="cursor_outside_client" ||
                reason=="operator_input" || reason=="point_obstructed" || reason=="eve_focus_timeout" || reason=="focus_lost")
            {
#if DIRECT_PILOT
                // EVE was not in front of a look (#179). Nothing was cut short, so there is
                // no pause. The older picture is spent and the timers stop as in a pause.
                if(look && passiveFocus && !LostControl && !EveryLookPauses){
                    RestDue=true;
                    usableFrame=DirectFrame=0;
                    pointerSource=null;
                    if(pointer!=null)pointer.Invalidate();
                    if(source!=null && front!=null)
                        GuardLog.Record(Id,new {tool=source,reason,outcome="refused",foreground=front.Describe()});
#if DSCAN
                    if(GuardFailed!=null)GuardFailed(reason);
#endif
                    return;
                }
                // A passive pause can escalate to a hard loss, never the reverse.
                if(!LostControl || (FocusPaused && !passiveFocus)){
                    FocusPaused=passiveFocus;
                    PausedAfterInput=passiveFocus && inputSent;
                    ControlLossReason=reason;
                    if(!wasLost)Front=null;
                    usableFrame=DirectFrame=0;
                    pointerSource=null;
                    if(pointer!=null)pointer.Invalidate();
                }
                // Who took the focus first explains the pause. Later ones are in the log.
                if(Front==null)Front=front;
                if(source!=null && front!=null)
                    GuardLog.Record(Id,new {tool=source,reason,outcome=FocusPaused?"pause":"control_lost",foreground=front.Describe()});
#else
                if(!LostControl)ControlLossReason=reason;
#endif
#if DSCAN
                if(GuardFailed!=null)GuardFailed(reason);
#endif
            }
        }
        public bool ReleaseFailed { get; private set; }
        public bool MonitorsEscape { get { return mode=="live" || pointer!=null; } }
        public bool EmergencyPressed() { return MonitorsEscape && device.EmergencyHeld(); }
        internal string EmergencyReason { get { return device.PanicChord?"ctrl_shift_f12":"escape"; } }
        internal void UsePanicChord() { device.PanicChord=true; }
        internal bool AutoMoveAway { get; set; }
        // The operator's mouse ends any input of the reflex, a key as well.
        internal bool ReflexInput { get; set; }
        // One look at the client while the key of a modified click is held.
        internal Action<Bitmap> UnderKey { get; set; }
#if DSCAN
        // Shared by the sessions of one pilot. Swift: the caller proves the module on
        // its own pictures, the key is not waited for.
        internal OpenPresses Presses=new OpenPresses();
        internal bool Swift { get; set; }
#endif
        static readonly Point[] AwayOffsets={new Point(0,48),new Point(0,-48),new Point(48,0),new Point(-48,0)};
        // The client stops sorting Overview while the cursor is over the table.
        // Tabs, headings and rows of the fixed 1920x1008 layout. The title bar is
        // left out, its button opens a menu. One jump to the open space where the
        // card gesture also returns, so nothing on the way is hovered.
        internal static readonly Rectangle OverviewTable=Rectangle.FromLTRB(1376,168,1920,610);
        internal static readonly Point OpenSpace=new Point(1336,300);
        const int MaxAge = 30000;
        long lastAt;
        int counter, usableFrame;
#if DIRECT_PILOT
        internal bool FocusPaused {get;private set;}
        internal bool PausedAfterInput {get;private set;}
        // A look was refused since the last gesture (#179). The operator had another
        // window, so the mouse may be in use: it has to rest before the next gesture.
        internal bool RestDue {get;private set;}
        // An order of the reflex has no pilot who looks again, it ends as before.
        internal bool EveryLookPauses {get;set;}
        // Same check and same limit as focus_game (#91). Refuses before anything is sent.
        internal void AwaitRest(CancellationToken token)
        {
            if(!RestDue)return;
            try{pointer.AwaitRest(token,delegate{if(Hurry)throw new InvalidOperationException(Hurried);});}
            catch(InvalidOperationException e){Stirred(e.Message);throw;}
            RestDue=false;
        }
        // The mouse moved while a call of the pilot waited for it to rest. Whoever counts
        // the rest himself takes moves during a call for our own.
        internal Action HandSeen {get;set;}
        bool Stirred(string reason)
        {
            if(reason!="operator_mouse_active")return false;
            if(HandSeen!=null)HandSeen();
            return true;
        }
        // Since this pause or loss began, null when EVE never left the foreground.
        internal Foreground Front {get;private set;}
        static bool AboutFront(string reason)
        {
            return reason=="focus_lost" || reason=="focus_or_geometry_changed" || reason=="wrong_foreground_client" ||
                reason=="no_foreground_window" || reason=="eve_focus_timeout";
        }
        internal Foreground LookInFront(){return device.LookInFront();}
        // A call refused only because of the pause has not looked at the device.
        internal object RefusedInFront(string tool,string command,string refusal)
        {
            var front=device.LookInFront();
            if(front==null)return null;
            // Only a name of ours, never whatever the request holds.
            if(command!=null && (Bindings==null || Bindings.Combat==null || !Bindings.Combat.Commands.Contains(command)))command=null;
            var seen=front.Describe();
            GuardLog.Record(Id,new {tool,command,reason=refusal,cause=ControlLossReason,outcome="refused",foreground=seen});
            return seen;
        }
        internal const string FocusRecovery="Paused, control is not lost. No key or click was cut short. Do not repeat the cancelled gesture. If the operator's task still stands, call focus_game once. Inspect its new FULL and decide again. Restart required monitors explicitly.";
        internal const string SentRecovery="Paused, control is not lost. The input WAS sent in full and released, its effect is unknown. Do not repeat it. Call focus_game once and check the effect on its new FULL before any new decision. Restart required monitors explicitly.";
        internal const string MouseRecovery="The operator is using the mouse, the cursor was not taken. Wait 3 s and call focus_game again. After three refusals tell the operator and wait.";
        internal const string RestRecovery="The operator is using the mouse, nothing was sent. Not paused. Wait 3 s, take a new full screenshot and decide again. After three refusals tell the operator and wait.";
        internal const string LookRecovery="EVE is not in front. Nothing was sent and nothing is paused. Do not repeat the call at once: the operator uses another window. If the operator's task still stands, call focus_game once, or take a new full screenshot when EVE is in front again. Restart required monitors explicitly.";
        internal const string CoveredRecovery=" Another window lies over the point inside EVE. The operator has to close or move it first, focus_game does not. Tell them.";
        internal string StateRecovery {get{return !FocusPaused?ControlRecovery:PauseRecovery(PausedAfterInput,ControlLossReason);}}
        internal static string PauseRecovery(bool sent,string cause){return (sent?SentRecovery:FocusRecovery)+(cause=="point_obstructed"?CoveredRecovery:"");}
        internal const string ControlRecovery="Stop. Do not retry or refocus. The operator must restart Direct Pilot and issue a new order. Then obtain a new full frame.";
        internal int DirectFrame {get;private set;}
        internal bool CurrentFull(int frame){return frame>0 && frame==DirectFrame && frame==usableFrame;}
#endif
        string Recovery(string fallback)
        {
#if DIRECT_PILOT
            if(LostControl && !ReleaseFailed && !Halted)return StateRecovery;
#endif
            return fallback;
        }
        List<RegionSpec> pointerSource;
        bool UsesImageTarget { get { return mode=="hover" || mode=="click" || mode=="mouse"; } }
        public Session(string mode, int pid,bool fast=false,KeyBindings bindings=null,bool focus=false) : this(mode,mode=="demo" ? (Device)new Demo() : new EveWindow(pid,bindings),fast,bindings,focus) {}
        internal Session(string mode, Device device,bool fast=false,KeyBindings bindings=null,bool focus=false)
        {
            this.mode=mode;
            FocusEnabled=mode=="mouse" && focus;
            DefaultSpeed=mode=="mouse" && fast ? "fast" : "normal";
            Bindings=mode=="mouse"?bindings:null;
            profiles=new CaptureProfiles(mode!="demo");
            this.device=device;
            if (mode=="pointer" || UsesImageTarget) pointer=new PointerMotion(device);
        }
        public static object Report(object details, bool error)
        {
            return new { content=new object[] { new { type="text", text=Json.Encode(details) } }, isError=error };
        }
        void SourceChanged(CallTrace trace,string action)
        {
            if (trace==null) return;
            lastChangeCall=trace.Id;
            lastChange=action;
            changedAt=Stopwatch.GetTimestamp();
            if (action=="screenshot" || action=="get_cursor" || action=="focus_game")
            {
                sourceCall=trace.Id; sourceAt=changedAt; sourceImage=0;
            }
        }
        void CheckOperation(string op,CallTrace trace)
        {
            int first;
            if (operations.TryGetValue(op,out first))
            {
                if (trace!=null) trace.Fields["operationCallId"]=first;
                throw new InvalidOperationException("operation_already_seen");
            }
            if (operations.Count>=50000) throw new InvalidOperationException("restart_session");
        }
        void ReserveOperation(string op,CallTrace trace)
        {
            operations.Add(op,trace==null?0:trace.Id);
            if (trace!=null) trace.Fields["operationCallId"]=trace.Id;
        }
        static void WaitForFocus(EveWindow win,int wait,CancellationToken token,CallTrace trace)
        {
            if (trace==null) { win.WaitForActive(wait,token); return; }
            trace.Stage="focus";
            long t=Stopwatch.GetTimestamp();
            try { win.WaitForActive(wait,token); }
            finally { trace.Fields["focusWaitMs"]=trace.Since(t); }
            trace.Stage="observe";
        }
        public object Call(string tool, Map args, CancellationToken token,CallTrace trace=null,Func<Bitmap,string> verifyImage=null)
        {
            string requestedTool=tool,command=null;
            bool focus=tool=="focus_game",preparing=false;
            bool hacking=tool=="hacking_vision";
            if (focus || hacking) tool="screenshot";
            bool shortcut=tool=="shortcut";
            if (shortcut) tool=args.ContainsKey("x") || args.ContainsKey("y") ? "click" : "press_key";
            var win = device as EveWindow;
            var exec = new Execution(device, token);
            string op=null;
            bool attempted=false;
            cutShort=false;
            bool checkingDevice=false;
            bool readingKeyboard=false;
            bool moving=false;
            bool canWait=mode=="capture" || pointer!=null;
            bool gestureTool=tool=="click" || tool=="drag" || tool=="scroll";
            bool targeting=tool=="hover" || gestureTool;
            bool bookmark=tool=="type_bookmark";
            bool keyTool=tool=="press_key" || bookmark;
            Map keyArgs=requestedTool=="press_key"?args:null;
            var variant=keyArgs!=null && Bindings!=null?Bindings.PressKeys.Select(keyArgs):null;
            bool fromFrame=targeting || keyTool;
            bool inputCompleted=false;
            string visualStatus="no_frame";
            KeyPress press=null;
#if DSCAN
            ModuleRequest module=null;
            long releasedAt=-1;
#endif
            string speed=DefaultSpeed;
            MouseGesture gesture=null;
            int sourceFrame=0, targetX=0, targetY=0, targetWait=0;
            long waited=0;
            object motion=null,awayMotion=null;
            Point? away=null;
            Map cursor=null;
            bool tabs=false;
            try
            {
                if (trace!=null)
                {
                    device.Trace=trace;
                    trace.Enter();
                    if (MouseSimulation) trace.Geometry(0,0,device.Width,device.Height,(uint)device.Dpi);
                    if ((fromFrame || tool=="move_cursor") && sourceCall!=0)
                    {
                        trace.Fields["latestSourceCallId"]=sourceCall;
                        trace.Fields["latestSourceAgeMs"]=trace.Since(sourceAt);
                        if (sourceImage!=0) trace.Fields["latestFrameId"]=sourceImage;
                        trace.Fields["lastSourceChange"]=lastChange;
                        trace.Fields["lastChangeCallId"]=lastChangeCall;
                        trace.Fields["sinceChangeMs"]=trace.Since(changedAt);
                    }
                }
                if (pointer!=null) pointer.AnyPosition=requestedTool=="press_key" && !ReflexInput;
                if (!Tools.Allows(mode,requestedTool,PressEnabled,CombatEnabled,FocusEnabled)) throw new ArgumentException("unknown_tool");
#if DIRECT_PILOT
                // After a click on a tab the short picture is enough (#184).
                if (args.ContainsKey("profile") && (tool=="click" || tool=="hover" || shortcut))
                {
                    if (args.Str("profile").ToUpperInvariant()!=CaptureProfiles.Tabs) throw new ArgumentException("invalid_profile");
                    if (args.ContainsKey("regions")) throw new ArgumentException("tabs_rejects_regions");
                    if (device.Width!=1920 || device.Height!=1008 || device.Dpi!=120) throw new ArgumentException("profile_geometry_mismatch");
                    args=new Map(args);
                    args.Remove("profile");
                    tabs=true;
                }
#endif
                if (focus) args.Only("waitForActiveMs");
                if (hacking) args.Only("format");
                bool sampleForMove=tool=="get_cursor" && Tools.Allows(mode,"move_cursor");
                if (pointer!=null && (tool=="screenshot" || sampleForMove))
                {
                    pointer.Invalidate();
                    usableFrame=0;
                    SourceChanged(trace,requestedTool);
                }
                token.ThrowIfCancellationRequested();
                if (win != null) win.Enter();
                if (tool=="get_window")
                {
                    if (mode=="demo" && args.Count!=0)
                    {
                        args.Only("demoA demoB");
                        bool match=((Demo)device).Match(args.Str("demoA"),args.Str("demoB"));
                        return Report(new {mode=mode,sessionId=Id, window=device.Describe(),verified=match},false);
                    }
                    args.Only("");
                    if (CombatEnabled)
                        return Report(new {mode=mode,sessionId=Id,defaultSpeed=DefaultSpeed,pressEnabled=ShowPressKeys,
                            emergencyStop=EmergencyReason,escCancelsOnly=device.PanicChord,
#if DIRECT_PILOT
                            controlLost=LostControl && !FocusPaused,controlLossReason=ControlLossReason,
                            focusPaused=FocusPaused,pausedAfterInput=PausedAfterInput,
                            foreground=Front==null?null:Front.Describe(),
                            recovery=LostControl?Recovery("stopped"):null,
#endif
                            autoMoveAway=AutoMoveAway,
                            manualFlight=ShowPressKeys?Bindings.PressKeys.ManualFlight:null,
                            allowedKeys=ShowPressKeys?Bindings.Names:new string[0],allowedClickModifiers=Bindings.ClickModifiers,combat=Bindings.Combat.Describe(),
#if DSCAN
                            pilotProfile=Bindings.PilotInfo,keyboard=Bindings.Keyboard==null?null:Bindings.Keyboard.Describe(ShowPressKeys),keyboardError=Bindings.KeyboardError,
#endif
                            window=device.Describe(),profiles=profiles.Describe()},false);
                    if (mode=="mouse")
                        return Report(new {mode=mode,sessionId=Id,defaultSpeed=DefaultSpeed,pressEnabled=PressEnabled,
                            allowedKeys=PressEnabled?Bindings.Names:new string[0],
                            allowedClickModifiers=PressEnabled?Bindings.ClickModifiers:new string[0],
                            window=device.Describe(),profiles=profiles.Describe()},false);
                    return Report(new {mode=mode,sessionId=Id,window=device.Describe(),profiles=profiles.Describe()},false);
                }
                if (tool=="get_keyboard")
                {
                    args.Only("keys waitForActiveMs");
                    int wait=args.Num("waitForActiveMs",0,30000,0);
                    var keys=args.ContainsKey("keys")
                        ? args.Items("keys",Tools.MaxKeyboardKeys).Select(k=>k as string).ToArray()
                        : new string[0];
                    if (keys.Any(k=>!Step.ObservableKeys.Contains(k))) throw new ArgumentException("unsupported_key");
                    if (keys.Distinct().Count()!=keys.Length) throw new ArgumentException("duplicate_key");
                    readingKeyboard=true;
                    if (win!=null) WaitForFocus(win,wait,token,trace);
                    token.ThrowIfCancellationRequested();
                    var sample=device.ReadKeyboard(keys);
                    token.ThrowIfCancellationRequested();
                    sample["mode"]=mode;
                    sample["sessionId"]=Id;
                    return Report(sample,false);
                }
                if (tool=="get_cursor")
                {
                    args.Only(canWait ? "waitForActiveMs" : "");
                    if (canWait && win!=null)
                        WaitForFocus(win,args.Num("waitForActiveMs",0,30000,0),token,trace);
                    token.ThrowIfCancellationRequested();
                    if (trace!=null && sampleForMove) sourceAt=Stopwatch.GetTimestamp();
                    var sample=sampleForMove ? pointer.Observe(clock.ElapsedMilliseconds) : device.ReadCursor();
                    token.ThrowIfCancellationRequested();
                    sample["mode"]=mode;
                    sample["sessionId"]=Id;
                    return Report(sample,false);
                }
                if (tool=="move_cursor" && pointer!=null)
                {
                    if (mode=="mouse" && usableFrame!=0) throw new InvalidOperationException("get_cursor_required");
#if DIRECT_PILOT
                    AwaitRest(token);
#endif
                    moving=true;
                    if (trace!=null) trace.Stage="move";
                    object result=pointer.Move(args,Id,clock.ElapsedMilliseconds,token,mode,false,speed);
                    inputCompleted=true; visualStatus="not_checked";
                    if (trace!=null) trace.Status="verified";
                    return Report(result,false);
                }
                bool action = tool != "screenshot" && !fromFrame;
                if (fromFrame)
                {
                    if (args.Str("sessionId")!=Id) throw new InvalidOperationException("wrong_session");
                    if (gestureTool || (keyTool && variant==null))
                    {
                        op=args.Str("operationId");
                        CheckOperation(op,trace);
                    }
                    sourceFrame=args.Num("sourceFrameId",1,int.MaxValue);
                    if (sourceFrame!=usableFrame || pointerSource==null) throw new InvalidOperationException("stale_frame");
                    // Spend a matching source before validating the rest. Replays never move.
                    usableFrame=0;
                    SourceChanged(trace,"consumed");
                    if(variant!=null){
                        op=args.Str("operationId");
                        CheckOperation(op,trace);
                        variant.Validate(args);
                    }
                }
                if (shortcut)
                {
                    args=Bindings.Combat.Translate(args,targeting,out command);
                    if (trace!=null) trace.Fields["command"]=command;
                }
                if (keyTool)
                {
#if DSCAN
                    if(variant!=null && Bindings.Keyboard!=null)
                        module=Bindings.Keyboard.Prepare(ref args,variant,keyboardSource,trace==null?null:trace.Fields);
                    if(module!=null && Presses.Blocks(module.Slot))throw new InvalidOperationException("module_press_open");
#endif
                    press=bookmark?new KeyPress(args,device):new KeyPress(args,Bindings);
                    targetWait=args.Num("waitAfterMs",0,PointerMotion.MaxWaitMs,bookmark?250:KeyPress.DefaultWaitMs);
                }
                else if (targeting)
                {
                    if (mode=="mouse") speed=MouseTiming.Resolve(tool,ref args,DefaultSpeed);
                    targetX=args.Num("x",0,device.Width-1);
                    targetY=args.Num("y",0,device.Height-1);
                    if(mode=="mouse" && tool=="click")
                    {
                        bool left=args.Str("kind")=="left",plain=left && !args.ContainsKey("modifier");
                        bool table=device.Width==1920 && device.Height==1008 && OverviewTable.Contains(targetX,targetY);
                        // A click under a key, such as a lock, leaves only the table.
                        // The gesture has released the button and the key by then.
                        bool enabled=AutoMoveAway && (plain || left && table);
                        if(args.ContainsKey("moveAway"))
                        {
                            if(!(args["moveAway"] is bool)) throw new ArgumentException("invalid_moveAway");
                            enabled=(bool)args["moveAway"];
                            if(enabled && !plain) throw new ArgumentException("move_away_requires_plain_left");
                            args.Remove("moveAway");
                        }
                        if(enabled)
                        {
                            if(table)away=OpenSpace;
                            else foreach(var offset in AwayOffsets)
                            {
                                var candidate=new Point(targetX+offset.X,targetY+offset.Y);
                                if(pointerSource.Any(r=>r.Bounds.Contains(targetX,targetY) && r.Bounds.Contains(candidate)))
                                { away=candidate; break; }
                            }
                            if(trace!=null) trace.Fields["moveAwayPlanned"]=away.HasValue;
                        }
                    }
                    if (gestureTool)
                    {
                        gesture=new MouseGesture(tool,args,targetX,targetY,device.Width,device.Height,speed,Bindings);
                        var look=UnderKey;
                        if (look!=null && gesture.Modifier!=null)
                            gesture.UnderKey=delegate { using (var held=device.Capture()) look(held); };
                    }
                    else args.Only("sessionId sourceFrameId x y durationMs waitAfterMs regions format");
                    targetWait=args.Num("waitAfterMs",0,PointerMotion.MaxWaitMs,tool=="hover" ? 1000 : tool=="click" ? 700 : 350);
                    if (!pointerSource.Any(r=>r.Bounds.Contains(targetX,targetY)))
                        throw new ArgumentException("target_not_in_source");
                    if (tool=="drag" && !pointerSource.Any(r=>r.Bounds.Contains(targetX,targetY) &&
                        r.Bounds.Contains(gesture.EndX,gesture.EndY))) throw new ArgumentException("drag_not_in_source");
                }
                string profile=tabs ? CaptureProfiles.Tabs : args.ContainsKey("profile") ? args.Str("profile").ToUpperInvariant() : null;
                bool configure=profile!=null && args.ContainsKey("regions");
                string format=args.Str("format","jpeg");
                if (format!="jpeg" && format!="png") throw new ArgumentException("invalid_format");
                if (action)
                {
                    args.Only("sessionId sourceFrameId operationId steps waitAfterMs regions format stop");
                    if (args.ContainsKey("stop") && (tool!="execute_sequence" || !Object.Equals(args.Get("stop"),false)))
                        throw new ArgumentException("invalid_stop");
                    if (mode!="live" && mode!="demo") throw new InvalidOperationException("actions_disabled");
                    if (args.Str("sessionId")!=Id) throw new InvalidOperationException("wrong_session");
                    op=args.Str("operationId");
                    CheckOperation(op,trace);
                    if (args.Num("sourceFrameId",1,int.MaxValue)!=usableFrame)
                        throw new InvalidOperationException("stale_frame");
                }
                else if (!fromFrame)
                {
                    args.Only(canWait ? "regions format profile waitForActiveMs" : "regions format profile");
                    usableFrame=0;
                    if (focus)
                    {
                        int wait=args.Num("waitForActiveMs",0,30000,15000);
                        preparing=true;
                        pointer.Prepare(wait,token
#if DIRECT_PILOT
                            ,FocusPaused || RestDue
#endif
                        );
#if DIRECT_PILOT
                        RestDue=false;
#endif
                    }
                    else if (canWait && win!=null) WaitForFocus(win,args.Num("waitForActiveMs",0,30000,0),token,trace);
                    if (UsesImageTarget)
                    {
                        if (trace!=null) sourceAt=Stopwatch.GetTimestamp();
                        cursor=pointer.Observe(clock.ElapsedMilliseconds,focus);
                        if (focus)
                        {
                            targetX=(int)cursor["x"]; targetY=(int)cursor["y"];
                            if (!(bool)cursor["insideClient"]) throw new InvalidOperationException("cursor_outside_client");
                            pointer.CheckAt(targetX,targetY,token);
                        }
                        if (mode=="mouse") cursor.Remove("cursorId");
                    }
                    else device.BeginFrame();
                }
                var regions=profiles.Resolve(profile,args,device.Width,device.Height,device.Dpi);
                KeyBurst burst=null;
                if(keyTool && args.ContainsKey("burst")) {
                    if(requestedTool!="press_key" || verifyImage!=null || args.ContainsKey("waitAfterMs") || regions.Count!=1)
                        throw new ArgumentException("invalid_burst");
                    burst=new KeyBurst(args["burst"].AsMap(),regions[0],format);
                }
#if DIRECT_PILOT
                if (fromFrame || action) AwaitRest(token);
#endif
                var start=clock.ElapsedMilliseconds;
                if (trace!=null)
                {
                    trace.Fields["format"]=format;
                    trace.Fields["regionCount"]=regions.Count;
                    if (fromFrame && burst==null) trace.Fields["waitAfterMs"]=targetWait;
                    if (targeting) trace.Fields["speed"]=speed;
                    if (gesture!=null)
                    {
                        trace.Fields["kind"]=gesture.Kind;
                    }
                    if (press!=null) { trace.Fields["key"]=press.Name; trace.Fields["holdMs"]=press.HoldMs; }
                    trace.Stage="before_input";
                }
                if (keyTool)
                {
                    pointer.ConsumeStationarySource(start,out targetX,out targetY);
                    ReserveOperation(op,trace);
#if DSCAN
                    if(module!=null){
                        pointer.CheckAt(targetX,targetY,token);
                        if(ModuleSample==null)throw new InvalidOperationException("module_profile_unrecognized");
                        string reading=module.Verification==null?ReadModule(module,targetX,targetY,token):
                            ReadSeries(module,op,sourceFrame,targetX,targetY,token,trace,-1);
                        if(trace!=null)trace.Fields["moduleBeforeInput"]=reading;
                        bool needed=module.NeedsPress(reading,ModuleState);
                        pointer.CheckAt(targetX,targetY,token);
                        if(needed && UnderKey!=null){
                            using(var last=device.Capture())UnderKey(last);
                            pointer.CheckAt(targetX,targetY,token);
                        }
                        if(clock.ElapsedMilliseconds-lastAt>MaxAge)throw new InvalidOperationException("expired_frame");
                        if(!needed){
                            string settled=module.Ending?"pending":"already_satisfied";
                            visualStatus=module.Ending?"pending":"confirmed";
                            if(trace!=null){trace.Status=module.Ending?"unconfirmed":"verified";trace.Fields["moduleResult"]=settled;}
                            return module.Reply(Id,op,sourceFrame,settled,module.Ending?"deactivating":module.Before,0,0,clock.ElapsedMilliseconds-start,
                                module.Progress(clock.ElapsedMilliseconds));
                        }
                    }
#endif
                    if(burst!=null) {
                        var series=burst.Run(device,press,pointer,targetX,targetY,token,trace,Id,op,sourceFrame,ref counter);
                        inputCompleted=press.InputCompleted;visualStatus="not_checked";
                        return series;
                    }
#if DSCAN
                    // Open before the key goes down: a hand may end this call right after it.
                    bool open=Swift && module!=null && module.Verification!=null;
                    if(open)Presses.Open(module.Slot,module.Desired);
                    try{press.Run(device,pointer,targetX,targetY,token);}
                    finally{if(open && !press.Attempted)Presses.Settle(module.Slot);}
                    if(module!=null && module.Verification!=null)releasedAt=clock.ElapsedMilliseconds;
#else
                    press.Run(device,pointer,targetX,targetY,token);
#endif
                    inputCompleted=press.InputCompleted;
#if DSCAN
                    if(open){
                        press.VerifyReleased(device);
                        visualStatus="not_checked";
                        if(trace!=null)trace.Fields["moduleResult"]="sent";
                        return module.Reply(Id,op,sourceFrame,"sent","unknown",press.Events,0,clock.ElapsedMilliseconds-start);
                    }
#endif
                    if (trace!=null) trace.Waiting();
                    waited=pointer.WaitAt(targetX,targetY,targetWait,token,cut:Cut);
                }
                else if (targeting)
                {
                    if (gesture==null && !regions.Any(r=>r.Bounds.Contains(targetX,targetY)))
                        throw new ArgumentException("target_not_in_output");
                    if (gesture!=null) gesture.CheckKeyAvailable(device);
                    if (gesture!=null) ReserveOperation(op,trace);
                    moving=true;
                    if (trace!=null) trace.Stage="move";
                    motion=pointer.Move(args,Id,start,token,mode,true,speed);
                    inputCompleted=gesture==null;
                    if (gesture!=null)
                    {
                        if (trace!=null) trace.Stage="before_input";
                        gesture.Run(device,pointer,targetX,targetY,token);
                        inputCompleted=true;
                        targetX=gesture.EndX;
                        targetY=gesture.EndY;
                        if(away.HasValue)
                        {
                            if(trace!=null) trace.Stage="move_away";
                            awayMotion=pointer.MoveAway(targetX,targetY,away.Value.X,away.Value.Y,token);
                            targetX=away.Value.X;
                            targetY=away.Value.Y;
                            if(trace!=null) trace.Fields["movedAway"]=true;
                        }
                    }
                    if (trace!=null) trace.Waiting();
                    waited=pointer.WaitAt(targetX,targetY,targetWait,token,cut:Cut);
                }
                if (action)
                {
                    int wait=args.Num("waitAfterMs",0,5000,0);
                    var steps=Step.Parse(tool,args,device.Width,device.Height,wait);
                    if (clock.ElapsedMilliseconds-lastAt > MaxAge) throw new InvalidOperationException("expired_frame");
                    checkingDevice=true;
                    exec.Check();
                    ReserveOperation(op,trace);
                    attempted=true;
                    usableFrame=0;
                    exec.Run(steps,wait);
                    inputCompleted=exec.InputCompleted;
                }
                token.ThrowIfCancellationRequested();
                long before=clock.ElapsedMilliseconds;
                if (trace!=null)
                {
                    if (fromFrame) trace.Fields["waitedMs"]=waited;
                    trace.Fields["stepsAndWaitMs"]=before-start;
                    trace.Capturing();
                }
#if DSCAN
                if(module!=null){
                    pointer.CheckAt(targetX,targetY,token);
                    string sample=module.Verification==null?ReadModule(module,targetX,targetY,token):
                        ReadSeries(module,op,sourceFrame,targetX,targetY,token,trace,releasedAt);
                    long captured=clock.ElapsedMilliseconds;
                    string observed;
                    string outcome=module.Result(sample,ModuleState,out observed);
                    pointer.CheckAt(targetX,targetY,token);
                    press.VerifyReleased(device);
                    visualStatus=outcome;
                    if(trace!=null){
                        trace.Fields["captureMs"]=captured-before;
                        trace.Fields["moduleObserved"]=observed;
                        trace.Fields["moduleResult"]=outcome;
                        trace.Status=outcome=="confirmed"?"verified":"unconfirmed";
                    }
                    return module.Reply(Id,op,sourceFrame,outcome,observed,press.Events,
                        clock.ElapsedMilliseconds-captured,clock.ElapsedMilliseconds-start,
                        module.Progress(clock.ElapsedMilliseconds));
                }
#endif
#if COMBAT_REFLEX
                CombatFrameProfile.Mark("capture");
                var localFrame=requestedTool=="screenshot" && args.Count==1 && format=="png"
                    ? CombatFrameProfile.TakeRequest(Id) : null;
                var combatWindow=device as EveWindow;
                // The optimized combat crop omits the drone window. On a due
                // drone tick use one full capture instead of a second capture.
                bool dronePanel=localFrame!=null && localFrame.Feed!=null && localFrame.Feed.NeedsDronePanel();
                using (var frame=localFrame!=null && combatWindow!=null && !dronePanel && !localFrame.FullOverview
                    ? combatWindow.CaptureCombat() : device.Capture())
#else
                using (var frame=device.Capture())
#endif
                {
#if COMBAT_REFLEX
                    CombatFrameProfile.Mark("session");
#endif
                    long received=clock.ElapsedMilliseconds;
                    if (trace!=null) { trace.Fields["captureMs"]=received-before; trace.Stage="verify_frame"; }
                    var when=DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture);
                    if (fromFrame || focus) pointer.CheckAt(targetX,targetY,token);
#if DSCAN
#if COMBAT_REFLEX
                    if(localFrame==null || localFrame.Feed==null)
#endif
                    if(ObserveFrame!=null)ObserveFrame(frame);
                    if(cursor!=null && Bindings!=null && Bindings.Keyboard!=null)
                        keyboardSource=Bindings.Keyboard.Read(frame,device.Dpi);
#endif
                    int current=++counter;
                    Map vision=null;
                    var boardRegion=hacking?regions[0]:mode=="mouse"?
                        regions.FirstOrDefault(r=>String.Equals(r.Name,"Board",StringComparison.OrdinalIgnoreCase)):null;
                    // Existing Astra board crops also work without renaming them. Avoid
                    // scanning every full desktop-sized frame on the normal capture path.
                    bool automatic=boardRegion==null && FocusEnabled && CombatEnabled;
                    if(automatic)
                        boardRegion=regions.FirstOrDefault(r=>r.Bounds.Width>=716 && r.Bounds.Width<=800 &&
                            r.Bounds.Height>=516 && r.Bounds.Height<=600);
                    if(boardRegion!=null)
                    {
                        if(trace!=null) trace.Stage="hacking_vision";
                        Rectangle bounds;
                        vision=HackingVision.Analyze(frame,boardRegion.Bounds,current,token,out bounds);
                        if(trace!=null) {
                            trace.Fields["hackingVisionMs"]=vision["analysisMs"];
                            trace.Fields["hackingStatus"]=vision["status"];
                        }
                        if(hacking && bounds.IsEmpty) {
                            pointer.Invalidate();
                            device.Check();
                            token.ThrowIfCancellationRequested();
                            vision.Remove("frameId");
                            return Report(new {mode=mode,sessionId=Id,status=vision["status"],inputEvents=0,hackingVision=vision},false);
                        }
                        if(hacking) regions=new List<RegionSpec>{new RegionSpec{Name="Board",Bounds=bounds}};
                        if(automatic && bounds.IsEmpty) vision=null;
                    }
                    string tabsMissing=null;
#if DIRECT_PILOT
                    if(profile==CaptureProfiles.Tabs)
                    {
                        var place=HugePanelReader.TabsWindow(frame,out tabsMissing);
                        if(place.HasValue)regions=new List<RegionSpec>{new RegionSpec{Name="Tabs",Bounds=place.Value}};
                    }
#endif
                    var content=new List<object> { null };
                    var details=new List<object>();
                    long size=0;
                    long cropTicks=0,encodeTicks=0,base64Ticks=0;
                    if (trace!=null) trace.Stage="encode";
#if COMBAT_REFLEX
                    if(localFrame!=null){
                        token.ThrowIfCancellationRequested();
                        localFrame.Store(current,frame);
                    }else
#endif
                    foreach (var region in regions)
                    {
                        token.ThrowIfCancellationRequested();
#if COMBAT_REFLEX
                        CombatFrameProfile.Mark("crop");
#endif
                        Rectangle rect=region.Bounds;
                        long stamp=trace==null?0:Stopwatch.GetTimestamp();
                        using (var part=regions.Count==1 && rect.Width==frame.Width && rect.Height==frame.Height
                                ? null : frame.Clone(rect, PixelFormat.Format32bppRgb))
                        using (var buffer=new MemoryStream())
                        {
                            if (trace!=null) { cropTicks+=Stopwatch.GetTimestamp()-stamp; stamp=Stopwatch.GetTimestamp(); }
#if COMBAT_REFLEX
                            CombatFrameProfile.Mark("encode");
#endif
                            (part ?? frame).Save(buffer, format=="png" ? ImageFormat.Png : ImageFormat.Jpeg);
                            if (trace!=null) encodeTicks+=Stopwatch.GetTimestamp()-stamp;
#if COMBAT_REFLEX
                            CombatFrameProfile.Mark("session");
#endif
                            size+=buffer.Length;
                            if(size>24000000) throw new InvalidOperationException("image_response_too_large");
                            details.Add(new {name=region.Name, imageIndex=content.Count-1, x=rect.X,y=rect.Y,
                                width=rect.Width,height=rect.Height, bytes=buffer.Length});
                            if (trace!=null) stamp=Stopwatch.GetTimestamp();
#if COMBAT_REFLEX
                            CombatFrameProfile.Mark("base64");
#endif
                            content.Add(new {type="image", mimeType="image/"+format,
                                data=Convert.ToBase64String(buffer.GetBuffer(),0,(int)buffer.Length)});
#if COMBAT_REFLEX
                            CombatFrameProfile.Mark("session");
#endif
                            if (trace!=null) base64Ticks+=Stopwatch.GetTimestamp()-stamp;
                        }
                    }
                    if (trace!=null)
                    {
                        trace.Fields["cropMs"]=CallTrace.Ms(cropTicks);
                        trace.Fields["encodeMs"]=CallTrace.Ms(encodeTicks);
                        trace.Fields["base64Ms"]=CallTrace.Ms(base64Ticks);
                        trace.Stage="verify_result";
                    }
                    if (fromFrame || focus) pointer.CheckAt(targetX,targetY,token);
                    else device.Check();
                    if (keyTool) press.VerifyReleased(device);
                    token.ThrowIfCancellationRequested();
#if COMBAT_REFLEX
                    if(localFrame!=null && localFrame.Feed!=null){
                        localFrame.Hud=cursor!=null && Bindings!=null && Bindings.Keyboard!=null?keyboardSource:null;
                        localFrame.Feed.Observe(frame,device.Dpi,localFrame.Hud,dronePanel,clock.ElapsedMilliseconds-received,when);
                        token.ThrowIfCancellationRequested();
                    }
#endif
                    long ready=clock.ElapsedMilliseconds;
                    var meta=new Map {
                        {"mode",mode},{"sessionId",Id},{"frameId",current},{"operationId",op},
                        {"status",fromFrame?"captured":action?"executed":"observed"},
                        {"completedSteps",fromFrame?1:exec.Completed},
                        {"inputEvents",keyTool?press.Events:targeting?pointer.Completed+(gesture==null?0:gesture.Events+gesture.WheelEvents+gesture.KeyEvents):exec.Events},
                        {"clientWidth",device.Width},{"clientHeight",device.Height},{"dpi",device.Dpi},
                        {"profile",profile},{"calibratedThisCall",configure},
                        {"imageBytes",size},{"pixels",regions.Sum(r=>r.Bounds.Width*r.Bounds.Height)},
                        {"receivedUtc",when},{"receivedMonotonicMs",received},{"maxSourceAgeMs",MaxAge},
                        {"stepsAndWaitMs",before-start},{"captureMs",received-before},{"encodeAndPackMs",ready-received},
                        {"regions",details}
                    };
                    if(vision!=null) meta["hackingVision"]=vision;
                    if(tabsMissing!=null) meta["tabsWindow"]=new {found=false,reason=tabsMissing,next="This is the whole right side. Take profile=FULL."};
                    if(cutShort)meta["waitCut"]=Hurried;
#if COMBAT_REFLEX
                    if(requestedTool=="screenshot" && localFrame==null && regions.Count==1 &&
                       regions[0].Name=="OverviewCalibration" && regions[0].Bounds==CombatVision.CalibrationArea){
                        meta["overviewCalibration"]=CombatVision.CalibrateOverview(frame,device.Dpi);
                    }
#endif
#if DSCAN
                    if(cursor!=null && keyboardSource!=null && Bindings!=null && Bindings.Keyboard!=null){
                        meta["keyboardFit"]=Bindings.Keyboard.Fit(keyboardSource,ShowPressKeys);
                        // ShipHud.ReadArea already validated the client geometry and DPI.
                        if(ShowPressKeys && Bindings.PressKeys.ManualFlight!=null && keyboardSource.Huge!=null)
                            meta["ownSpeedDisplay"]=SpeedDisplayHint(keyboardSource.Huge.SpeedDisplay,regions);
                    }
#endif
                    if (cursor!=null) meta["cursor"]=cursor;
                    if (pointer!=null && pointer.Drifted) meta["cursorDrift"]=pointer.Drift;
                    if (focus)
                    {
                        meta["active"]=true;
                        meta["foregroundAccepted"]=device.ForegroundAccepted;
                        meta["focusWaitMs"]=pointer.FocusWaitMs;
                        meta["cursorMoved"]=pointer.Completed!=0;
                        meta["inputEvents"]=meta["completedMoves"]=pointer.Completed;
                        meta["keyEvents"]=meta["buttonEvents"]=meta["wheelEvents"]=0;
                    }
                    if (shortcut) meta["command"]=command;
                    if (fromFrame)
                    {
                        meta["sourceFrameId"]=sourceFrame;
                        meta["waitAfterMs"]=targetWait;
                        meta["waitedMs"]=waited;
                    }
                    if (keyTool)
                    {
                        meta["key"]=press.Name;
                        meta["holdMs"]=press.HoldMs;
                        meta["heldMs"]=press.HeldMs;
                        meta["holdCompleted"]=press.HoldCompleted;
                        meta["keyPressMs"]=press.ElapsedMs;
                        meta["keyEvents"]=press.Events;
                        meta["completedPresses"]=1;
                        if(bookmark){
                            meta.Remove("holdMs");meta.Remove("holdCompleted");meta.Remove("heldMs");
                            meta["charactersSent"]=press.Events/2;meta["completedPresses"]=press.Events/2;
                            meta["textVerified"]=false;meta["saveSubmitted"]=false;
                        }
                        meta["releaseSucceeded"]=true;
                        meta["completedMoves"]=meta["buttonEvents"]=meta["wheelEvents"]=0;
                    }
                    if (targeting)
                    {
                        if (mode=="mouse") meta["speed"]=speed;
                        meta["motion"]=motion;
                        if(tool=="click" && mode=="mouse")
                        {
                            meta["movedAway"]=awayMotion!=null;
                            if(awayMotion!=null) meta["moveAwayMotion"]=awayMotion;
                        }
                        if (gesture!=null)
                        {
                            meta["kind"]=gesture.Kind;
                            meta[tool+"Ms"]=gesture.ElapsedMs;
                            meta["completedClicks"]=gesture.Completed;
                            meta["completedMoves"]=pointer.Completed;
                            meta["buttonEvents"]=gesture.Events;
                            meta["releaseSucceeded"]=!gesture.ReleaseFailed;
                            meta["keyEvents"]=gesture.KeyEvents;
                            gesture.DescribeModifier(meta);
                            meta["wheelEvents"]=gesture.WheelEvents;
                            if (tool=="drag") meta["dragMotion"]=gesture.DragMotion;
                            if (tool=="scroll") meta["ticksSent"]=gesture.TicksSent;
                        }
                    }
                    if(fromFrame || action || focus){
                        if(focus) inputCompleted=true;
                        visualStatus="not_checked";
                        if(verifyImage!=null){
                            try{visualStatus=verifyImage(frame);}
                            catch(Exception){visualStatus="ocr_unavailable";}
                        }
                        meta["inputCompleted"]=inputCompleted;
                        meta["releaseSucceeded"]=!ReleaseFailed && exec.Released;
                        meta["visualConfirmed"]=visualStatus=="confirmed";
                        meta["visualStatus"]=visualStatus;
                    }
#if COMBAT_REFLEX
                    CombatFrameProfile.Mark("metaEncode");
#endif
#if DIRECT_PILOT
                    bool resumed=focus && FocusPaused && !Halted && !ReleaseFailed;
                    if(resumed){
                        token.ThrowIfCancellationRequested();
                        meta["focusResumed"]=true;
                        meta["focusPaused"]=false;
                        meta["controlLost"]=false;
                        // The gesture before the pause went out. Check it first, never resend it.
                        if(PausedAfterInput)meta["checkPreviousInput"]=true;
                    }
#endif
                    content[0]=new {type="text",text=Json.Encode(meta)};
                    // No update for invalid crops, aborted requests or failed encodings.
                    if (configure) profiles.Save(profile,device.Width,device.Height,device.Dpi,regions);
                    lastAt=received;
                    if (cursor!=null) pointerSource=regions;
#if WINDOW_OBSERVATION
                    usableFrame=0;
#else
                    usableFrame=fromFrame?0:current;
#if DIRECT_PILOT
                    DirectFrame=tool=="screenshot" && !args.ContainsKey("regions") &&
                        (!args.ContainsKey("profile") || Equals(args.Get("profile"),"FULL")) ? current : 0;
                    if(resumed && CurrentFull(current)){
                        FocusPaused=PausedAfterInput=false;
                        ControlLossReason=null;
                        Front=null;
                    }
#endif
#endif
                    if (trace!=null)
                    {
                        trace.Status=(string)meta["status"];
                        trace.Fields["frameId"]=current;
                        trace.Fields["encodeAndPackMs"]=ready-received;
                        trace.Fields["pixels"]=meta["pixels"];
                        trace.Fields["imageBytes"]=size;
                        if (cursor!=null) sourceImage=current;
                    }
#if COMBAT_REFLEX
                    CombatFrameProfile.Mark("channel");
#endif
                    return new {content=content,isError=false};
                }
            }
            catch(Exception e)
            {
                var fault=e as PointerFault;
                object pointerGuard=fault==null?null:fault.Describe();
                var modifiers=e as ModifierHeld;
                string heldModifier=modifiers==null?null:modifiers.Keys;
#if DIRECT_PILOT
                var front=AboutFront(e.Message)?device.Front:null;
                bool wasLost=LostControl,wasPaused=FocusPaused;
#endif
                bool observation=requestedTool=="screenshot" || requestedTool=="get_cursor" ||
                    requestedTool=="get_keyboard" || requestedTool=="hacking_vision" || requestedTool=="get_window";
                bool pause=(observation && e is FocusUnavailable) ||
                    ((observation || (preparing && pointer.Attempts==0)) && e.Message=="eve_focus_timeout");
                bool sent=false,look=observation && pause;
#if DIRECT_PILOT
                // Nothing pressed yet, or everything pressed and released: nothing is left
                // half done, so a lost focus or a moved mouse is only a pause. A changed
                // geometry, DPI or client is neither of these exceptions and stays hard.
                bool started=attempted || (press!=null && press.Attempted) || (gesture!=null && gesture.Attempted);
                bool unreleased=!exec.Released || (gesture!=null && gesture.ReleaseFailed) || (press!=null && press.ReleaseFailed);
                sent=started && !unreleased && (press!=null?press.InputCompleted:inputCompleted);
                pause|=(!started || sent) && !unreleased &&
                    (e is FocusUnavailable || fault!=null || e.Message=="cursor_outside_client");
#endif
                NoteGuardFailure(e.Message,pause,sent,look:look);
                // A stale request arriving late must not invalidate the newer frame.
                if (checkingDevice || readingKeyboard || e is OperationCanceledException || (UsesImageTarget && tool=="screenshot")) usableFrame=0;
                if (pointer!=null && (readingKeyboard || preparing || e is OperationCanceledException)) pointer.Invalidate();
                bool emergency=e is OperationCanceledException && e.Message=="escape" && MonitorsEscape;
                if (!exec.Released || (gesture!=null && gesture.ReleaseFailed) ||
                    (press!=null && press.ReleaseFailed)) ReleaseFailed=true;
                if (emergency || ReleaseFailed) Halted=true;
                inputCompleted|=exec.InputCompleted || (press!=null && press.InputCompleted);
                string why=emergency ? (device.PanicChord?"panic_stop":"escape_stop") :
                    e is OperationCanceledException && e.Message!="escape_cancelled" ? "cancelled" : e.Message;
#if DIRECT_PILOT
                // Everything is released by now.
                object foreground=front==null?null:front.Describe();
                if(trace!=null && front!=null)trace.Fields["foreground"]=front.Process;
                bool stirring=preparing?Stirred(why):why=="operator_mouse_active";
                bool incident=LostControl && (!wasLost || (wasPaused && !FocusPaused));
                if(incident || foreground!=null || heldModifier!=null)
                {
                    GuardLog.Record(Id,new {tool=requestedTool,command,reason=incident?ControlLossReason:why,
                        outcome=!incident?"refused":FocusPaused?"pause":"control_lost",foreground,heldModifier,
                        sourceFrameId=sourceFrame,pointerGuard,
                        cursorAgeMs=pointer!=null && (fromFrame || tool=="move_cursor")?
                            (long?)pointer.SampleAge(clock.ElapsedMilliseconds):null,
                        moveAttempts=moving || preparing?pointer.Attempts:0,
                        completedMoves=moving || preparing?pointer.Completed:0,
                        keyEvents=press!=null?press.Events:gesture==null?0:gesture.KeyEvents,
                        buttonEvents=gesture==null?0:gesture.Events,wheelEvents=gesture==null?0:gesture.WheelEvents,
                        inputCompleted,releaseSucceeded=!ReleaseFailed});
                }
#endif
                if (trace!=null)
                {
                    if(heldModifier!=null)trace.Fields["heldModifier"]=heldModifier;
                    trace.Fail(why,e,Halted,ReleaseFailed);
                    if (readingKeyboard || e is OperationCanceledException || tool=="screenshot" || tool=="get_cursor")
                        SourceChanged(trace,"invalidated");
                }
                if (keyTool)
                {
                    int events=press==null?0:press.Events;
#if DSCAN
                    // Focus loss or revocation can happen between release and
                    // the first new capture. Do not report a stable precheck as its outcome.
                    if(releasedAt>=0 && !module.Verification.AfterRelease){
                        module.Verification.Begin(releasedAt,true,false);
                        module.Verification.Interrupt();
                        module.Verification.Trace(trace==null?null:trace.Fields,clock.ElapsedMilliseconds);
                    }
#endif
                    string keyVariant=null,missingField=null,unexpectedField=null;
                    if(variant!=null){
                        keyVariant=variant.Name;
                        if(why=="unexpected_field"){
                            string extra=keyArgs.Keys.FirstOrDefault(k=>!variant.Fields.Contains(k));
                            if(extra!=null)unexpectedField=PressKeyContract.SafeField(extra);
                        }
                        if(why=="verify_module_binding" && !keyArgs.ContainsKey("bindingVerified"))missingField="bindingVerified";
                        else if(why=="ui_not_ready" && !keyArgs.ContainsKey("uiReady"))missingField="uiReady";
                        else missingField=PressKeyContract.Common.Concat(variant.Required)
                            .FirstOrDefault(k=>why=="invalid_"+k && !keyArgs.ContainsKey(k));
                        if(trace!=null){
                            trace.Fields["keyVariant"]=keyVariant;
                            if(missingField!=null)trace.Fields["missingField"]=missingField;
                            if(unexpectedField!=null)trace.Fields["unexpectedField"]=unexpectedField;
                        }
                    }
                    return Report(new {mode=mode,sessionId=Id,operationId=op,sourceFrameId=sourceFrame,
                        keyVariant,missingField,unexpectedField,
#if DSCAN
                        module=module==null?null:module.Name,
                        slot=module==null?null:module.Slot,desired=module==null?null:module.Desired,
                        verification=module==null?null:module.Progress(clock.ElapsedMilliseconds),
#endif
                        status=press!=null && press.Attempted?"unconfirmed":"rejected",reason=why,pointerGuard,heldModifier,
                        inputCompleted,visualConfirmed=false,visualStatus,
                        holdMs=press==null?(int?)null:press.HoldMs,heldMs=press==null?null:press.HeldMs,
                        holdCompleted=press!=null && press.HoldCompleted,keyPressMs=press==null?0:press.ElapsedMs,
                        completedPresses=press!=null && press.Completed?1:0,inputEvents=events,keyEvents=events,
                        completedMoves=0,buttonEvents=0,wheelEvents=0,releaseSucceeded=!ReleaseFailed,
#if DIRECT_PILOT
                        focusPaused=FocusPaused,foreground,
#endif
                        recovery=Recovery(ReleaseFailed?"Check the physical keyboard. Server stopped.":
                            why=="module_press_open"?"The reflex has just pressed the key of this module, a second press would undo the first. Nothing was sent. Check the module on a fresh frame, it is free again in a few seconds.":
#if DIRECT_PILOT
                            stirring?RestRecovery:
#endif
                            "Stop. Do not retry the key.")},true);
                }
                if (gestureTool)
                {
                    int moves=moving?pointer.Attempts:0;
                    int buttons=gesture==null?0:gesture.Events;
                    int keys=gesture==null?0:gesture.KeyEvents;
                    int wheel=gesture==null?0:gesture.WheelEvents;
                    int completed=moving?pointer.Completed:0;
                    return Report(new {mode=mode,sessionId=Id,operationId=op,sourceFrameId=sourceFrame,
                        status=moves>0 || (gesture!=null && gesture.Attempted)?"unconfirmed":"rejected",
                        inputCompleted,visualConfirmed=false,visualStatus,
                        reason=why,pointerGuard,heldModifier,moveAttempts=moves,completedMoves=completed,completedClicks=gesture==null?0:gesture.Completed,
                        inputEvents=completed+buttons+wheel+keys,buttonEvents=buttons,keyEvents=keys,wheelEvents=wheel,
                        modifier=gesture==null?null:gesture.Modifier,modifierHeldMs=gesture==null?null:gesture.ModifierHeldMs,
                        modifierLeadActualMs=gesture==null?null:gesture.ModifierLeadActualMs,
                        modifierTailActualMs=gesture==null?null:gesture.ModifierTailActualMs,
                        ticksSent=gesture==null?0:gesture.TicksSent,
                        releaseSucceeded=!ReleaseFailed,
#if DIRECT_PILOT
                        focusPaused=FocusPaused,foreground,
#endif
                        recovery=Recovery(ReleaseFailed?"Check the physical mouse and keyboard. Server stopped.":
#if DIRECT_PILOT
                            stirring?RestRecovery:
#endif
                            "Stop. Do not retry the gesture.")},true);
                }
#if DIRECT_PILOT
                if (preparing && why=="operator_mouse_active")
                    return Report(new { mode=mode,sessionId=Id,status="rejected",reason=why,focusPaused=FocusPaused,
                        retryable=true,retryAfterMs=PointerMotion.QuietMs,cursorMoved=false,inputCompleted=false,
                        releaseSucceeded=!ReleaseFailed,visualConfirmed=false,visualStatus,moveAttempts=0,completedMoves=0,
                        inputEvents=0,buttonEvents=0,keyEvents=0,wheelEvents=0,
                        recovery=(FocusPaused?"Paused. ":"Not paused. ")+MouseRecovery },true);
#endif
                if (preparing && why=="eve_focus_timeout" && pointer.Attempts==0)
                    return Report(new { mode=mode,sessionId=Id,status="rejected",reason=why,
                        active=false,cursorMoved=false,foregroundAccepted=device.ForegroundAccepted,
                        inputCompleted=false,releaseSucceeded=!ReleaseFailed,visualConfirmed=false,visualStatus,
                        focusWaitMs=pointer.FocusWaitMs,moveAttempts=0,completedMoves=0,
                        inputEvents=0,buttonEvents=0,keyEvents=0,wheelEvents=0,
#if DIRECT_PILOT
                        focusPaused=FocusPaused,foreground,
#endif
                        recovery=Recovery("Stop. Ask the operator to switch to EVE via Alt+Tab. No manual cursor movement needed. Do not retry automatically.") },true);
                if (moving || preparing)
                    return Report(new { mode=mode,sessionId=Id,status=pointer.Attempts>0?"unconfirmed":"rejected",
                        inputCompleted,releaseSucceeded=!ReleaseFailed,visualConfirmed=false,visualStatus,
                        reason=why,pointerGuard,heldModifier,moveAttempts=pointer.Attempts,completedMoves=pointer.Completed,inputEvents=pointer.Completed,
                        buttonEvents=0,keyEvents=0,wheelEvents=0,
#if DIRECT_PILOT
                        focusPaused=FocusPaused,foreground,
#endif
                        recovery=Recovery("Stop. Do not retry the movement.")
#if DIRECT_PILOT
                            // An older pause has a cause of its own, and this window comes on top.
                            +(FocusPaused && why=="point_obstructed" && ControlLossReason!=why?CoveredRecovery:"")
#endif
                        },true);
                string advice=attempted?"Observe again. Do not replay input.":"Check arguments or observe again.";
#if DIRECT_PILOT
                if(look)advice=LookRecovery;
                else if(stirring)advice=RestRecovery;
#endif
                if(tool=="hover" && why=="unexpected_field" && args.ContainsKey("operationId")){
                    if(trace!=null)trace.Fields["unexpectedField"]="operationId";
                    advice="Hover rejects operationId. The source frame was consumed. Do not retry automatically. "+
                        "For a new hover decision, inspect a fresh screenshot and use sessionId, sourceFrameId, x and y. A tooltip was not verified.";
                }
                return Report(new {mode=mode, sessionId=Id,operationId=op, status=attempted?"unconfirmed":"rejected",
                    inputCompleted,visualConfirmed=false,visualStatus,
                    reason=why,pointerGuard,heldModifier,completedSteps=exec.Completed,inputEvents=exec.Events,releaseSucceeded=exec.Released,
#if DIRECT_PILOT
                    foreground,
#endif
                    recovery=Recovery(advice)},true);
            }
            finally
            {
                if (win!=null) win.Leave();
                if (pointer!=null) { pointer.ResetDrift(); pointer.AnyPosition=false; }
                if (trace!=null)
                {
                    device.Trace=null;
                    if(fromFrame || focus || tool=="move_cursor" || attempted){
                        trace.Fields["inputCompleted"]=inputCompleted;
                        trace.Fields["visualConfirmed"]=visualStatus=="confirmed";
                        trace.Fields["visualStatus"]=visualStatus;
                    }
                    if (trace.Fields.ContainsKey("consumedCursor") && !(trace.Reason=="cancelled" || trace.Reason=="escape_stop" || trace.Reason=="escape_cancelled" || trace.Reason=="panic_stop"))
                        SourceChanged(trace,"consumed");
                    if (gesture!=null)
                    {
                        trace.Fields[tool+"Ms"]=gesture.ElapsedMs;
                        trace.Fields["completedClicks"]=gesture.Completed;
                        gesture.DescribeModifier(trace.Fields);
                    }
                    if (press!=null)
                    {
                        trace.Fields["heldMs"]=press.HeldMs;
                        trace.Fields["holdCompleted"]=press.HoldCompleted;
                        trace.Fields["keyPressMs"]=press.ElapsedMs;
                    }
                    trace.Leave();
                }
            }
        }
    }
}
