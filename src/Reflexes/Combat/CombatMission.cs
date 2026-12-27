using System;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    sealed partial class Server
    {
        bool combatCapture;
        internal bool CombatScanActive {get{lock(deviceGate)return scanTimer!=null || Alert;}}
        internal void SetCombatCapture(bool enabled){
            lock(deviceGate){
                if(enabled && (stopped || session.Halted || CombatScanActive))
                    throw new InvalidOperationException("combat_unavailable");
                combatCapture=enabled;
                droneGeneration++;
                if(!enabled)session.InvalidateScanSource();
            }
        }
        // Runs on the capture worker under the monitor owner's deviceGate. Direct
        // retains its outer gate while the temporary channel owns all input.
        internal sealed class CombatFeed
        {
            readonly Server owner;
            long nextDrone,priorHud=-1,priorDrone=-1,maxHudGap,maxDroneGap;
            int hudFrames,droneFrames;
            internal CombatFeed(Server server){owner=server;}
            internal bool NeedsDronePanel(){
                return owner.droneTimer!=null && owner.scanClock.ElapsedMilliseconds>=nextDrone;
            }
            internal void Observe(System.Drawing.Bitmap frame,int dpi,ShipHud reading,bool panel,long age,string utc){
                var s=owner;
                if(!System.Threading.Monitor.IsEntered(s.deviceGate))throw new InvalidOperationException("monitor_owner");
                if(s.stopped || s.session.Halted)return;
                long at=s.scanClock.ElapsedMilliseconds-age;
                if(s.hudTimer!=null){
                    try{
                        if(frame.Width!=s.hudWidth || frame.Height!=s.hudHeight || dpi!=s.hudDpi)
                            throw new InvalidOperationException("geometry_changed");
                        if(reading==null)s.ReadHud(frame,at,"combat");
                        else {
                            s.AddHudSample(reading,at);
                            s.RecordMotion(frame,reading,at,"combat");
                        }
                        s.hudShared++;s.hudPath="shared";hudFrames++;
                        if(priorHud>=0)maxHudGap=Math.Max(maxHudGap,at-priorHud);
                        priorHud=at;
                    }catch(Exception ex){s.PauseTelemetry(ex.Message);}
                }
                if(!panel || s.droneTimer==null)return;
                // An older timer OCR may still be waiting to publish. Invalidate
                // its generation before publishing measurements from this frame.
                s.droneGeneration++;
                // Schedule on the monitor cadence. Skip missed slots after a stall.
                nextDrone=nextDrone==0 || at-nextDrone>=500?at+500:nextDrone+500;
                try{
                    if(frame.Width!=s.droneWidth || frame.Height!=s.droneHeight || dpi!=s.droneDpi)
                        throw new InvalidOperationException("geometry_changed");
                    using(var part=frame.Clone(s.droneBounds,System.Drawing.Imaging.PixelFormat.Format32bppRgb)){
                        var drones=DroneReading.Read(part);
                        if(!s.distanceBounds.IsEmpty)
                            using(var distance=frame.Clone(s.distanceBounds,System.Drawing.Imaging.PixelFormat.Format32bppRgb))
                                drones.Measure(distance,s.controlRange);
                        s.Publish(drones,at,utc,EncodePanel(part));
                    }
                    droneFrames++;
                    if(priorDrone>=0)maxDroneGap=Math.Max(maxDroneGap,at-priorDrone);
                    priorDrone=at;
                }catch(Exception ex){s.PauseDrones(ex.Message);}
            }
            internal object Summary(){
                var s=owner;
                lock(s.deviceGate){
                    long age=s.scanClock.ElapsedMilliseconds-s.droneAt;
                    var last=s.droneHistory.Last;
                    bool fresh=last!=null && age<2000 && s.dronePause==null;
                    return new {hudFrames,droneFrames,maxHudGapMs=maxHudGap,maxDroneGapMs=maxDroneGap,hudRunning=s.hudTimer!=null,
                        hud=s.hud==null?null:s.HudSummary(true),
                        drones=new {running=s.droneTimer!=null,reason=s.dronePause,
                            ageMs=last==null?(long?)null:age,fresh,inSpace=fresh?(int?)last.Space:null,
                            alerts=new System.Collections.Generic.List<string>(s.droneHistory.Alerts)}};
                }
            }
            internal string Counts(){
                return "combat monitors hud="+hudFrames+" hudMaxMs="+maxHudGap+
                    " drones="+droneFrames+" droneMaxMs="+maxDroneGap;
            }
        }
    }

    // One profile per synchronous local MCP observation. Wall time to confirmation
    // spans frames and must never be summed with the exclusive stage durations.
    internal sealed class CombatFrameProfile : IDisposable
    {
        [ThreadStatic] static CombatFrameProfile current;
        readonly CombatFrameProfile previous;
        static readonly string[] names=("other channel capture scale session crop encode base64 metaEncode jsonEncode jsonParse metaParse base64Decode pngDecode hud highlight movement selectedDistance itemName overviewName targetLock radial decision input overviewDistance distanceFallback").Split(' ');
        readonly long[] ticks=new long[names.Length];
        readonly bool[] seen=new bool[names.Length];
        readonly long start;
        long last;
        int phase;
        internal long ConfirmationMs=-1;
        internal int OriginFrame;
        internal int Source;
        // One synchronous screenshot on this worker and session. Never exposed as an MCP argument.
        internal string RequestedSession;
        internal bool FullOverview;
        internal long Received;
        internal Server.CombatFeed Feed;
        internal ShipHud Hud;
        internal static ShipHud HudFor(System.Drawing.Bitmap frame){
            return current!=null && current.Image==frame?current.Hud:null;
        }
        internal System.Drawing.Bitmap Image;
        internal int ImageId;
        internal static CombatFrameProfile TakeRequest(string session){
            var p=current;
            if(p==null || p.RequestedSession==null || p.RequestedSession!=session)return null;
            p.RequestedSession=null;
            return p;
        }
        internal void Store(int id,System.Drawing.Bitmap frame){
            Image=(System.Drawing.Bitmap)frame.Clone();
            ImageId=id;
        }
        static long Stamp(){return System.Diagnostics.Stopwatch.GetTimestamp();}
        internal CombatFrameProfile(){
            previous=current;current=this;
            start=last=Stamp();
        }
        internal static void Mark(string name){
            var p=current;
            if(p==null || names[p.phase]=="input")return;
            p.Move(name);
        }
        void Move(string name){
            long now=Stamp();
            ticks[phase]+=now-last;seen[phase]=true;
            int index=Array.IndexOf(names,name);
            phase=index<0?0:index;
            last=now;
        }
        internal static void EndInput(){if(current!=null)current.Move("decision");}
        internal static void Confirm(int origin,long elapsed){
            if(current!=null){current.ConfirmationMs=elapsed;current.OriginFrame=origin;}
        }
        internal static string Header{
            get{return "frame,result,startTicks,totalMs,originFrame,confirmationMs,"+string.Join("Ms,",names)+"Ms";}
        }
        static string Ms(long t){
            return (t*1000.0/System.Diagnostics.Stopwatch.Frequency).ToString("F3",System.Globalization.CultureInfo.InvariantCulture);
        }
        internal string Csv(int frameId,string result){
            Move("other");
            var fields=new string[ticks.Length];
            for(int i=0;i<fields.Length;i++)fields[i]=seen[i]?Ms(ticks[i]):"";
            return frameId+","+result.Replace(",","_")+","+start+","+Ms(last-start)+","+
                (ConfirmationMs<0?",":OriginFrame+","+ConfirmationMs)+","+string.Join(",",fields);
        }
        public void Dispose(){current=previous;if(Image!=null)Image.Dispose();}
    }

    // One thread owns capture, analysis and execution for the entire delegation.
    sealed partial class MissionStage
    {
        internal const int TurnBudgetMs=300000;
        internal Func<long> MissionClock {get;set;}
        bool fullCombatFrame,trialUsed;
        internal Server.CombatFeed DirectMonitors {get;set;}
        Server.CombatFeed Monitors;
        // Normal delegations yield on confirmed movement. The original turn deadline
        // still bounds the worker while the model is blocked in a synchronous call.
        internal static int ReviewBudget(long elapsed)
        {
            if(elapsed<0 || elapsed>=TurnBudgetMs-15000)return 0;
            return TurnBudgetMs-15000-(int)elapsed;
        }
        internal sealed class MovementConfirmation
        {
            long first=-1,last=-1;
            internal bool Ready(long ms,bool confirmed)
            {
                if(!confirmed || ms<=last || ms-last>500)first=-1;
                last=ms;
                if(!confirmed)return false;
                if(first<0)first=ms;
                return ms-first>=3000;
            }
        }
        internal static bool CombatRights(RolePolicy rights)
        {
            return rights.Dispatch && rights.Reflex("maneuver") && rights.Pilot("click") && rights.Pilot("shortcut") && rights.Pilot("press_key");
        }
        static bool CombatAllowed(RolePolicy rights){
            return CombatRights(rights) && RolePolicy.Keys().AllowReflex;
        }
        static bool PulseAllowed(RolePolicy rights){
            return rights.Reflex("mwd") && Array.IndexOf(RolePolicy.Keys().Keyboard.Modules,"mwd")>=0;
        }
        internal static bool TrialTarget(string task,string target){
            return GroupOrder(task)?target==PveManeuver.Target:
                !PveManeuver.IsGroup(target) && CombatVision.Blood(target.Replace(" ",""));
        }
        internal static object CombatTool(string name="eveos_combat_reflex",string prefix="",string task=null,RolePolicy rights=null)
        {
            rights=rights??RolePolicy.Current;
            bool power;
            int duration=CombatDuration(task,out power);
            bool groupOnly=GroupOrder(task),groups=rights.Reflex("group") && (duration==0 || groupOnly);
            bool pulse=PulseAllowed(rights) && (duration==0 || power);
            var targets=Array.FindAll(CombatVision.Targets(),t=>
                (duration==0 || TrialTarget(task,t)) && (groups || !PveManeuver.IsGroup(t)));
            var properties=new Map{
                {"frame",new {type="integer",minimum=1}},
                {"target",new {type="string",@enum=targets}},
                {"objective",new {type="string",@enum=groupOnly?new[]{"orbit","keep"}:new[]{"orbit","keep","band"}}},
                {"allowed",new {type="string",@enum=groups?new[]{"QWE","WE","W","E"}:new[]{"QWE","WE","W"}}},
                {"mwd",pulse?(object)new {type="boolean"}:new {type="boolean",@enum=new[]{false}}}};
            if(!groupOnly)properties["durationSec"]=new {type="integer",minimum=1,maximum=duration==0?120:duration/1000,
                description="Only for band. Synchronous, returns on expiry or guard."};
            string scope=groupOnly?"Group trial only. Target must be Blood NPC. Single-target band is unavailable. ":
                duration>0?"Single Blood NPC by unique name only. No group. ":"Choose one listed NPC or an authorized group. ";
            return new {name,
                description=prefix+scope+"Synchronous Astero 317 maneuver. Huge HUD is observation only. Do not start on Huge. Only within the current authorized mission. Never use while observing only. Start desired HUD and drone monitors before delegation. "+
                    (groupOnly?"":"For continuous single-target maneuvering, choose objective band, one unique named NPC, allowed WE, mwd false. Verify BOTH Orbit and Keep defaults 30 km. durationSec defaults to 10 within mission. E on projected closing below 20 km, W on projected opening to 23 km, otherwise hold W/E. Synchronous until expiry or guard. ")+
                    "For objective orbit (default, seek 15 km) or keep (maintain E at 30 km, requires E), use W, WE or QWE. Verify Keep 30 km for E and Orbit 15 km for W in these profiles. They may return on steady mode or review. "+
                    (groups?"Blood NPC and NPC group require three verified NPCs, duplicates allowed. Blood NPC requires all Blood. MOTION-06 uses a group, keep, E alone and mwd false. E-only evaluates threats at up to 1 Hz within 20 km now or in 2 s, falls back to nearest on missing radial speed and may wait outside the gate. It may inherit any orbit. ":"")+
                    (groups && duration==0?"Any hostile NPC is SHADOW ONLY for band, WE, mwd false. Observes incoming aggression and proposes a selection without any input. No initial selection needed. Never use this diagnostic as an actual maneuver. ":"")+
                    (pulse?"One MWD pulse only if permitted with E included in WE or QWE for orbit or keep. ":"Set mwd false. ")+
                    "For actual maneuvers follow these steps. "+SelectionHint+" Returns on loss of tracking or revocation. Mode confirmation does not guarantee actual distance. On outside_delegation inspect requiredKey, never expand authority automatically. Inspect monitors, take a new full screenshot, reassess and never replay failed input. Explicit trial orders further restrict scope.",
                inputSchema=new {type="object",additionalProperties=false,required=new[]{"frame","target","allowed","mwd"},properties}};
        }
        bool ActiveWindow()
        {
            var raw=Json.Parse(Json.Encode(channel.Call("get_window",new Map()))).AsMap();
            if(!Equals(raw.Get("isError"),false))return false;
            var meta=Json.Parse((string)raw.Items("content",64)[0].AsMap()["text"]).AsMap();
            var w=meta["window"].AsMap();
            return Equals(meta.Get("sessionId"),channel.SessionId) && Equals(w.Get("active"),true) &&
                Equals(w.Get("found"),true) && !Equals(w.Get("ambiguous"),true) && !Equals(w.Get("minimized"),true);
        }
        object RunCombat(Map args)
        {
            bool trial=CombatOrder(link.MissionOrder);
            // A watching run needs no picture of the caller, it takes its own.
            bool watching=backgroundCombat!=null && backgroundCombat.Tracking;
            int duration=ValidateCombat(args,link.MissionOrder,watching?args.Num("frame",1,int.MaxValue):Frame,policy);
            PilotProgram.Verify((watching || fullCombatFrame) && (!trial || !trialUsed),"combat_denied");
            if(trial)trialUsed=true;
            string target=args.Str("target"),keys=args.Str("allowed");
            bool pulse=(bool)args["mwd"];
            return ExecuteCombat(duration,target,keys,pulse,trial,CombatReflex.Order.ReadObjective(args));
        }
        internal static int ValidateCombat(Map args,string task,int frame,RolePolicy rights=null)
        {
            args.Only("frame target allowed mwd objective durationSec");
            string objective=CombatReflex.Order.ReadObjective(args);
            string target=args.Str("target"),keys=args.Str("allowed");
            bool pulse=Equals(args.Get("mwd"),true);
            bool power;
            int duration=CombatDuration(task,out power);
            rights=rights??RolePolicy.Current;
            bool group=PveManeuver.IsGroup(target);
            bool shadow=target==TargetSelector.Target;
            if(shadow)PilotProgram.Verify(duration==0 && objective=="band","combat_scope");
            if(duration==0){
                PilotProgram.Verify(!String.IsNullOrWhiteSpace(task) && !ObserveOnly(task) &&
                    !task.TrimStart().StartsWith("[",StringComparison.Ordinal) &&
                    task.IndexOf("[Combat",StringComparison.OrdinalIgnoreCase)<0 &&
                    task.IndexOf("[PvE",StringComparison.OrdinalIgnoreCase)<0,"combat_scope");
                duration=ReviewBudget(0);
                power=rights.Reflex("mwd");
            } else PilotProgram.Verify(TrialTarget(task,target),"combat_scope");
            if(objective=="band"){
                PilotProgram.Verify((!group || shadow) && keys=="WE" && !pulse,"combat_scope");
                duration=Math.Min(duration,args.Num("durationSec",1,120,10)*1000);
            }else PilotProgram.Verify(!args.ContainsKey("durationSec"),"combat_scope");
            PilotProgram.Verify((objective!="keep" || keys.Contains("E")) &&
                CombatAllowed(rights) && frame>0 && (!group || rights.Reflex("group")) &&
                (!pulse || PulseAllowed(rights)) &&
                (!pulse || power && keys.Contains("E")) && args.Get("mwd") is bool &&
                (shadow || Array.IndexOf(CombatVision.Targets(),target)>=0) &&
                (keys=="QWE" || keys=="WE" || keys=="W" ||
                 (keys=="E" && group && objective=="keep" && !pulse)) && Equals(args.Get("frame"),frame),"combat_scope");
            return duration;
        }
        object ExecuteCombat(int duration,string target,string keys,bool pulse,bool trial,string objective)
        {
            // The shadow reader needs digit templates only. Live movement
            // still requires the full set before granting any combat input.
            try{
                if(target==TargetSelector.Target)CombatNumbers.Warm();
                else{
                    CombatVision.WarmAssets();
                    if(keys=="E" || objective=="band")CombatVision.WarmMovement();
                }
            }catch(System.IO.InvalidDataException e){
                audit("combat blocked="+e.Message);
                throw;
            }
            if(MissionClock!=null){
                int budget=ReviewBudget(MissionClock());
                PilotProgram.Verify(budget>0 && (!trial || duration<=budget),"mission_deadline");
                duration=Math.Min(budget,duration);
            }
            contactTracker=null;cardTracker=new CardTracker();motionState=new HugePanelReader.MotionState();sideSource=-1;
            if(target==TargetSelector.Target)return ObserveTactical(duration);
            var run=backgroundCombat;
            if(run!=null){
                duration=Math.Min(duration,run.Remaining);
                PilotProgram.Verify(duration>0 && !run.Stopping,"expired");
            }
            var steady=new MovementConfirmation();
            var watch=System.Diagnostics.Stopwatch.StartNew();
            bool band=objective=="band";
            var vision=new CombatVision(target,channel.Run,audit,band);
            var order=CombatReflex.Order.Astero(channel.Run,target,keys,duration,objective);
            long initial=channel.Effects;
            string reason=trial || band?"elapsed":"review";
            bool deadlineReached=false;
            int samples=0;
            CombatExecutor exec;
            try {
                exec=BeginCombat(order,()=>watch.ElapsedMilliseconds,
                    ()=>{
                        if(link.Stopping || !channel.Current || (run!=null && run.Stopping))return false;
                        if(watch.ElapsedMilliseconds<duration)return true;
                        deadlineReached=true;
                        return false;
                    },pulse);
                while(!exec.Stopped && watch.ElapsedMilliseconds<duration){
                    if(run!=null){
                        if(link.Stopping || !channel.Current){reason="revoked";break;}
                        if(run.Stopping){reason=run.StopReason??"elapsed";break;}
                        ServicePilot(run,exec.Reacquire);
                        if(!channel.Current){reason="revoked";break;}
                        if(run.Stopping){reason=run.StopReason??"elapsed";break;}
                        run.Boundary(exec);
                    }
                    long start=watch.ElapsedMilliseconds;
#if DIRECT_PILOT
                    if(DirectPulse!=null)DirectPulse();
#endif
                    if(!ActiveWindow()){
#if DIRECT_PILOT
                        channel.NoteFocusLoss();
#endif
                        reason="focus_lost";break;
                    }
                    string result=SampleCombat(null,true,vision.Read,vision);
                    samples++;
                    if(result=="unconfirmed"){reason=vision.Reason;break;}
                    if(combat==null || exec.Stopped){
                        // The last capture can straddle the limit. Only the deadline
                        // branch of the live guard may relabel a revocation.
                        reason=result=="revoked" && deadlineReached?"elapsed":result;
                        break;
                    }
                    if(!trial && !band && steady.Ready(watch.ElapsedMilliseconds,confirmedObjective)){
                        reason=objective=="keep"?"keep_mode_confirmed":"orbit_confirmed";break;
                    }
                    int wait=(int)(100-(watch.ElapsedMilliseconds-start));
                    if(wait>0){
                        if(run==null)System.Threading.Thread.Sleep(wait);
                        else run.Token.WaitHandle.WaitOne(Math.Min(wait,run.Remaining));
                    }
                }
            } finally {ReleaseCombat();}
            audit("combat end="+reason+" samples="+samples+" effects="+(channel.Effects-initial)+
                " objective="+objective+" allowed="+keys+" requiredKey="+(exec.RequiredKey??"none"));
            return new {success=true,contentItems=new[]{new {type="inputText",text=Json.Encode(new {
                status=run!=null && channel.Failed?"locked":"released",reason,samples,limitMs=duration,elapsedMs=watch.ElapsedMilliseconds,effects=channel.Effects-initial,
                dialogue=run==null?null:run.Dialogue(),
                freshFullFrameRequired=true,verifyMwd=pulse,mwdPulse=exec.PulseStatus,
                objective=run!=null && run.Revision==2?"keep":objective,allowed=run!=null && run.Revision==2?"E":keys,
                requiredKey=exec.RequiredKey,lastManeuver=exec.LastManeuver,forecastGap=exec.ForecastGap,
                hudRangeConflict=vision.HudRangeConflict,lastModeIssue=vision.LastModeIssue,
                decisionWaitMs=exec.WaitingMs,decisionWaitReason=exec.WaitReason,
                lastGroupHudTarget=exec.GroupHudTarget,rangeStats=exec.RangeStats,monitors=Monitors.Summary()})}}};
        }
        long sideSource=-1;
        int sideFrame;
        void ServicePilot(CombatRun run,Func<bool> reacquire){
            run.Service((name,args)=>{
                if(link.Stopping || !channel.Current || run.Stopping || !ActiveWindow()){
                    run.Stop("control_lost");
                    return Server.AsyncDenied("control_lost");
                }
                string action=args.Get("action") as string;
                bool gesture=name=="drone" && (action=="recall" || action=="launch" || action=="engage");
                if(gesture && CombatOrder(link.MissionOrder))return Server.AsyncDenied("combat_scope");
                if(gesture && (sideSource<0 || run.Now-sideSource>500 ||
                    !Equals(args.Get("sourceFrameId"),sideFrame) || !Equals(args.Get("sessionId"),channel.SessionId)))
                    return Server.AsyncDenied("fresh_full_frame_required");
                if((gesture || name=="screenshot") && reacquire!=null && !reacquire())
                    return Server.AsyncDenied("await_feedback");
                long at=run.Now;
                if(gesture){
                    channel.CombatSource(checked((int)sideSource),()=>run.Now);
                    sideSource=-1;
                }
                long before=channel.Effects;
                object result;
                try{result=channel.Call(name,args);}
                finally{if(gesture)channel.CombatSource(0,null);}
                if(name=="screenshot"){
                    sideSource=-1;
                    var raw=Json.Parse(Json.Encode(result)).AsMap();
                    if(Equals(raw.Get("isError"),false) && !args.ContainsKey("regions") &&
                        (!args.ContainsKey("profile") || Equals(args.Get("profile"),"FULL"))){
                        var meta=Json.Parse((string)raw.Items("content",64)[0].AsMap()["text"]).AsMap();
                        sideFrame=meta.Num("frameId",Frame+1,int.MaxValue);
                        sideSource=at;
                    }
                }
                if(gesture && reacquire!=null)reacquire();
                run.SideResult(name,action,channel.Effects-before);
                audit("combat concurrent="+name+" action="+action+" effects="+(channel.Effects-before));
                return result;
            },()=>sideSource<0?0:(int)Math.Max(0,500-(run.Now-sideSource)));
            if(sideSource>=0 && reacquire!=null)reacquire();
            sideSource=-1;
        }

        TargetSelector contactTracker;
        CardTracker cardTracker=new CardTracker();
        // Cursor of the last capture, to notice the operator's mouse.
        System.Drawing.Point? frameCursor;
        HugePanelReader.Measurement lastHuge;
        HugePanelReader.MotionState motionState=new HugePanelReader.MotionState();
        TargetSelector.Decision PublishContacts(CombatRun run,CombatFrameProfile profile,long stamp,
            HugePanelReader.Measurement huge=null){
            if(contactTracker==null)contactTracker=new TargetSelector(PilotRuntime.Current.TargetSelection);
            var hud=profile.Hud??ShipHud.Read(profile.Image,HudProfile.Load(),960,907,120);
            if(huge==null && hud.Huge!=null)huge=HugePanelReader.ReadFull(profile.Image);
            var rows=huge==null?OverviewSensor.Read(profile.Image):huge.Contacts;
            cardTracker.Observe(huge==null?null:HugePanelReader.ReadCards(profile.Image),stamp);
            if(huge==null)huge=new HugePanelReader.Measurement();
            lastHuge=huge;
            int age=checked((int)(run.Now-stamp));
            var decision=contactTracker.Observe(rows,(int)stamp,age);
            // Both crops come from this capture, never from the last HUD event.
            long now=run.Now;
            motionState.Update(huge.Evidence,decision,hud.Huge==null?"huge_unrecognized":huge.Issue,
                hud.Huge==null?null:huge.RangeKm,stamp,stamp,now);
            var sample=new {trackingOnly=true,inputEnabled=false,hudTargetConfirmed=motionState.Target.HasValue,
                motionTargetRef=motionState.Target,motion=motionState.Report(huge.Evidence,stamp,stamp,now),
                overview=decision.Report(rows),cards=cardTracker.Report(),selectedKm=huge.SelectedKm,velocityColumnsDx=huge.ColumnShift,
                // The client may keep the old order of the rows meanwhile.
                cursorOnOverview=frameCursor.HasValue && Overview.Contains(frameCursor.Value),
                mode=huge.Mode,setpointKm=huge.RangeKm,motionIssue=huge.Issue,shieldPct=hud.Shield,
                huge=hud.Huge==null?null:hud.Huge.Report(),ageMs=age};
            run.Publish(Frame,stamp,sample,motionState.Target+"/"+motionState.Reason+"/"+(motionState.UnknownMs>=2000)+"/"+
                decision.Reason+"/"+decision.ChoiceRef+"/"+decision.SelectedRef+"/"+huge.Mode+"/"+huge.RangeKm+"/"+huge.Issue+"/"+hud.Shield,
                decision.Reason,huge.Issue=="calibration_missing",rows!=null && Array.Exists(rows,r=>r.Icon!=NpcIcon.Unknown),
                sample.cursorOnOverview);
            return decision;
        }
        // A diagnostic delegation has no CombatExecutor. Reuse the same
        // capture/authority checks, but never build an input-enabled order.
        object ObserveTactical(int duration){
            var permit=CheckCombatReady(false,backgroundCombat!=null);
            Monitors=DirectMonitors??channel.CombatMonitors();
            var run=backgroundCombat;
            if(run!=null){
                duration=Math.Min(duration,run.Remaining);
                if(!HugePanelReader.Ready)audit("combat huge calibration unavailable");
            }
            var selector=new TargetSelector(PilotRuntime.Current.TargetSelection);
            audit("tactical shadow policy="+Json.Encode(selector.Policy.Report()));
            var watch=System.Diagnostics.Stopwatch.StartNew();
            var initial=channel.Effects;
            int samples=0,stable=0;
            string reason="elapsed";
            TargetSelector.Decision last=null;
            IManeuver maneuver=null;
            try{
                while(watch.ElapsedMilliseconds<duration){
                    if(run!=null){
                        if(run.Stopping){reason=run.StopReason??"elapsed";break;}
                        long served=run.Now;
                        ServicePilot(run,maneuver==null?(Func<bool>)null:maneuver.Reacquire);
                        if(run.Stopping){reason=run.StopReason??"elapsed";break;}
                        // Apply an order only here, between complete observations.
                        var next=run.TakeManeuver(()=>maneuver==null || !maneuver.AwaitingFeedback);
                        if(next!=null){
                            if(maneuver!=null){
                                maneuver.Revoke("replaced");
                                run.Maneuver(maneuver.Report(),maneuver.Signature);
                            }
                            Func<bool> valid=()=>!link.Stopping && !permit.Revoked && channel.Current && !run.Stopping;
                            maneuver=next.Card>0?
                                (IManeuver)new CardManeuver(channel,next.RequestId,next.Card,next.Key,()=>run.Now,valid,audit,next.Retarget):
                                new ContactManeuver(channel,next.RequestId,next.Contact,()=>run.Now,valid,audit);
                            run.Maneuver(maneuver.Report(),maneuver.Signature);
                        }
                        if(maneuver!=null && !maneuver.Done && contactTracker!=null)
                            contactTracker.Excuse((int)(run.Now-served)+maneuver.InputMs);
                    }
#if DIRECT_PILOT
                    if(DirectPulse!=null)DirectPulse();
#endif
                    if(link.Stopping || permit.Revoked || !channel.Current){reason="revoked";break;}
                    if(!ActiveWindow()){
#if DIRECT_PILOT
                        channel.NoteFocusLoss();
#endif
                        reason="focus_lost";break;
                    }
                    int captured=checked((int)watch.ElapsedMilliseconds);
                    long stamp=run==null?0:run.Now;
                    using(var profile=new CombatFrameProfile{FullOverview=true}){
                        Map block;
                        string issue;
                        bool skip=false;
                        try{issue=CaptureObservation(profile,true,true,out block);}
                        catch(Exception){
                            // The capture itself can be the first to meet the loss.
                            if(run==null || !run.Stopping && !link.Stopping && !permit.Revoked && channel.Current)throw;
                            reason=run.Stopping?run.StopReason??"elapsed":channel.LostControl?"control_lost":"revoked";
                            break;
                        }
                        if(run!=null && OperatorMouse(issue)){
                            // Nothing of a prepared gesture survives the operator's
                            // mouse. Watching alone sends nothing and goes on.
                            if(maneuver!=null && !maneuver.Done){
                                maneuver.Revoke(issue);
                                run.Maneuver(maneuver.Report(),maneuver.Signature);
                            }
                            skip=issue=="input_busy";
                            if(skip)run.Skip(issue,stamp);
                            issue=null;
                        }
                        if(issue!=null){reason=issue;break;}
                        if(run!=null && !skip){
                            if(!channel.Current || link.Stopping){reason="revoked";break;}
                            if(run.Stopping){reason=run.StopReason??"elapsed";break;}
                            last=PublishContacts(run,profile,stamp);
                            samples++;
                            if(last.Stable)stable++;
                            if(maneuver!=null && !maneuver.Done){
                                try{
                                    var card=maneuver as CardManeuver;
                                    if(card!=null)card.Observe(Frame,stamp,lastHuge,cardTracker,frameCursor);
                                    else ((ContactManeuver)maneuver).Observe(Frame,stamp,lastHuge,last);
                                }
                                finally{run.Maneuver(maneuver.Report(),maneuver.Signature);}
                                if(maneuver.StopRun){reason=maneuver.Detail;break;}
                            }
                        }else if(run==null){
                            var rows=OverviewSensor.Read(profile.Image);
                            if(link.Stopping || permit.Revoked || !channel.Current){reason="revoked";break;}
                            if(watch.ElapsedMilliseconds>=duration)break;
                            int age=checked((int)watch.ElapsedMilliseconds)-captured;
                            if(age>500){reason="invalid_capture";break;}
                            last=selector.Observe(rows,captured,age);
                            samples++;
                            if(last.Stable)stable++;
                            audit("tactical shadow frame="+Frame+" captured="+captured+
                                " result="+Json.Encode(last.Report(rows)));
                            if(rows==null){reason="layout";break;}
                        }
                    }
                    int delay=(int)Math.Min(100-(watch.ElapsedMilliseconds-captured),duration-watch.ElapsedMilliseconds);
                    if(delay>0){
                        if(run==null)System.Threading.Thread.Sleep(delay);
                        else run.Token.WaitHandle.WaitOne(Math.Min(delay,run.Remaining));
                    }
                }
            }finally{
                if(maneuver!=null && !maneuver.Done){
                    maneuver.Revoke(run.StopReason??reason);
                    run.Maneuver(maneuver.Report(),maneuver.Signature);
                }
                verified=false;awaitingFrame=true;fullCombatFrame=false;
                audit("tactical shadow end="+reason+" samples="+samples+" effects="+(channel.Effects-initial));
            }
            return new {success=true,contentItems=new[]{new {type="inputText",text=Json.Encode(new {
                status=maneuver==null?"shadow":"released",shadowOnly=maneuver==null,targetSelection=selector.Policy.Report(),reason,samples,stableSamples=stable,limitMs=duration,
                elapsedMs=watch.ElapsedMilliseconds,effects=channel.Effects-initial,freshFullFrameRequired=true,
                lastDecision=last==null || reason!="elapsed"?null:last.Summary(),monitors=Monitors.Summary()})}}};
        }
        // Fixed 1920x1008 client layout used by CombatVision.
        internal const string SelectionHint="Select one NPC in the first three Overview rows by single left-click in Type, right of Name, moveAway=false. Single-target mode requires a unique name. No target lock required. Verify Selected Item, HUD and Overview on a fresh frame. The reflex re-clicks that Type cell and rechecks selection before each Q/W/E.";
        internal static int CombatDuration(string order,out bool power){
            power=false;
            if(order==null)return 0;
            if(GroupOrder(order)){
                power=order.StartsWith("[PvE120+MWD] ",StringComparison.Ordinal);
                return 120000;
            }
            foreach(int seconds in new[]{15,120}){
                string prefix="[Combat"+seconds;
                if(order.StartsWith(prefix+"] ",StringComparison.Ordinal))return seconds*1000;
                if(order.StartsWith(prefix+"+MWD] ",StringComparison.Ordinal)){
                    power=true;
                    return seconds*1000;
                }
            }
            return 0;
        }
        internal static bool GroupOrder(string order){
            return order!=null && (order.StartsWith("[PvE120] ",StringComparison.Ordinal) ||
                order.StartsWith("[PvE120+MWD] ",StringComparison.Ordinal));
        }
        internal static bool CombatOrder(string order){
            bool power;
            return CombatDuration(order,out power)>0;
        }
        internal static bool TypeCell(int x,int y){
            return x>=1570 && x<=1646 && y>=221 && y<=277;
        }
        static readonly System.Drawing.Rectangle Overview=System.Drawing.Rectangle.FromLTRB(1376,150,1920,1008);
        internal static bool CursorBlocksCombat(int x,int y){
            return x>=1376 && y>=150 && !TypeCell(x,y);
        }
        // Stops any gesture. Only a held button also makes a frame unusable for
        // watching: the camera or a window may be moving. Lost focus is not
        // here, it ends the run.
        static bool OperatorMouse(string issue){
            return issue=="input_busy" || issue=="cursor_outside" || issue=="cursor_on_overview";
        }
        internal static void KeepTypeCursor(string order,Map args){
            if(CombatOrder(order) && Equals(args.Get("kind"),"left") && !args.ContainsKey("modifier") &&
                args.Get("x") is int && args.Get("y") is int && TypeCell((int)args["x"],(int)args["y"]))
                args["moveAway"]=false;
        }
        Func<long> combatClock;
        bool confirmedObjective;
        internal string SampleCombat(Func<Map,Map> analyze,bool live=false,Func<System.Drawing.Bitmap,Map> local=null,CombatVision vision=null)
        {
            confirmedObjective=false;
            using(var profile=new CombatFrameProfile()){
                string result="fault";
                try{
                    result=SampleProfiled(analyze,live,profile,local,vision);
                    return result;
                } finally {
                    audit("combat profile="+profile.Csv(profile.Source,result));
                }
            }
        }
        string CaptureObservation(CombatFrameProfile profile,bool live,bool local,out Map block)
        {
            block=null;
            CombatFrameProfile.Mark("channel");
            if(local){profile.RequestedSession=channel.SessionId;profile.Feed=Monitors;}
            object reply;
            try{reply=channel.Call("screenshot",new Map{{"format","png"}});}
            finally{profile.RequestedSession=null;}
            CombatFrameProfile.Mark("jsonEncode");
            string encoded=Json.Encode(reply);
            CombatFrameProfile.Mark("jsonParse");
            var raw=Json.Parse(encoded).AsMap();
            var blocks=raw.Items("content",64);
            if(!profile.FullOverview || backgroundCombat!=null && combat!=null)profile.Received=combatClock();
            CombatFrameProfile.Mark("metaParse");
            var meta=Json.Parse((string)blocks[0].AsMap()["text"]).AsMap();
            PilotProgram.Verify(Equals(raw.Get("isError"),false) &&
                (local ? blocks.Length==1 && profile.Image!=null :
                 blocks.Length==2 && Equals(blocks[1].AsMap().Get("type"),"image")) &&
                Equals(meta.Get("sessionId"),channel.SessionId),"combat_bad_frame");
            Frame=meta.Num("frameId",Frame+1,int.MaxValue);
            profile.Source=Frame;
            CombatFrameProfile.Mark("other");
            if(local)PilotProgram.Verify(profile.ImageId==Frame,"combat_frame_mismatch");
            else block=blocks[1].AsMap();
            if(live){
                var cursor=meta["cursor"].AsMap();
                frameCursor=cursor.Get("x") is int && cursor.Get("y") is int?
                    new System.Drawing.Point((int)cursor["x"],(int)cursor["y"]):(System.Drawing.Point?)null;
                if(!Equals(meta.Get("dpi"),120) ||
                    !Equals(meta.Get("clientWidth"),1920) || !Equals(meta.Get("clientHeight"),1008)){
                    ReleaseCombat();return "layout";
                }
                if(!Equals(cursor.Get("leftPressed"),false) || !Equals(cursor.Get("rightPressed"),false) ||
                    !Equals(cursor.Get("middlePressed"),false)){
                    ReleaseCombat();return "input_busy";
                }
                if(!Equals(cursor.Get("insideClient"),true)){
                    ReleaseCombat();return "cursor_outside";
                }
                if(CursorBlocksCombat(cursor.Num("x",0,1919),cursor.Num("y",0,1007))){
                    ReleaseCombat();return "cursor_on_overview";
                }
            }
            return null;
        }
        string SampleProfiled(Func<Map,Map> analyze,bool live,CombatFrameProfile profile,Func<System.Drawing.Bitmap,Map> local,CombatVision vision)
        {
            var active=combat;
            if(active==null)return "revoked";
            try {
                int captured=checked((int)combatClock());
                var run=backgroundCombat;
                long capturedAt=run==null?0:run.Now;
                if(run!=null)profile.FullOverview=true;
                Map block;
                string issue=CaptureObservation(profile,live,local!=null,out block);
                if(issue!=null)return issue;
                long received=profile.Received;
                // Seeing Huge latches this run into observation even if HUD
                // recognition later flickers. No implicit return to classic input.
                if(run!=null && run.Tracking){
                    PublishContacts(run,profile,capturedAt);
                    return "tracking_only";
                }
                var data=local!=null?local(profile.Image):analyze(block);
                if(data==null && run!=null && vision!=null && channel.Current && !run.Stopping){
                    string gap=vision.Reason;
                    if((gap==ShipHud.HugeReason || gap=="highlight" || gap=="overview_occluded" ||
                        gap=="overview_name_or_type" || gap=="overview_name" || gap=="both_names" ||
                        gap=="selected_layout" || gap=="selected_name" || gap=="ambiguous_target" ||
                        gap=="hud_other_target") && active.Reacquire()){
                        if(gap==ShipHud.HugeReason){
                            run.TrackOnly();
                            PublishContacts(run,profile,capturedAt,vision.HugeSample);
                        }
                        else run.Publish(Frame,capturedAt,new {decision="reacquire",reason=gap,inputEnabled=false},gap);
                        return "reacquire";
                    }
                }
                if(data==null){ReleaseCombat();return "unconfirmed";}
                var observation=data["frame"].AsMap();
                if(run!=null)observation["revision"]=run.Revision;
                if(live){observation["focusSafe"]=true;observation["mouseBusy"]=false;}
                observation["captured"]=captured;
                long analyzed=combatClock();
                CombatFrameProfile.Mark("decision");
                string reason=active.Observe(Frame,observation,data.Str("mwd"),
                    data.Get("hudGap")==null?(int?)data.Num("cap",0,100):null,
                    live?data.Num("row",226,268):data.Num("row",0,268,0),data.Get("group") as PveManeuver);
                CombatFrameProfile.Mark("other");
                if(run!=null){
                    int? distance=observation.Get("distance") as int?, radial=observation.Get("radial") as int?;
                    int? shield=profile.Hud==null?null:profile.Hud.Shield;
                    string zone=!distance.HasValue?"unknown":distance<20000?"near":distance>30000?"far":"band";
                    var mode=observation.Get("mode");
                    var sample=new {distanceM=distance,radialMps=radial,zone,mode,rangeM=observation.Get("modeRange"),
                        shieldPct=shield,decision=reason,feedback=active.LastManeuver,effects=channel.Effects};
                    run.Publish(Frame,capturedAt,sample,zone+"/"+mode+"/"+reason+"/"+shield+"/"+
                        (radial.HasValue?Math.Sign(radial.Value).ToString():"?"));
                }
                confirmedObjective=reason=="maintain" && Equals(observation.Get("mode"),active.Objective=="keep"?"E":"W") &&
                    Equals(data.Get("mwd"),"inactive");
                audit("combat frame="+Frame+" result="+reason+" captureMs="+(received-captured)+
                    " analysisMs="+(analyzed-received)+" decisionAndInputMs="+(combatClock()-analyzed));
                if(active.Stopped)ReleaseCombat();
                return reason;
            } catch(Exception error){
                ReleaseCombat();
                audit("combat fault frame="+Frame+" type="+error.GetType().Name+
                    " method="+(error.TargetSite==null?"unknown":error.TargetSite.Name));
                throw;
            }
        }
        CombatExecutor combat;
        partial void ReleaseCombat()
        {
            var old=System.Threading.Interlocked.Exchange(ref combat,null);
            if(old==null)return;
            old.Stop("mission_handoff");
            if(old.WaitReason!=null)audit("combat decisionWaitMs="+old.WaitingMs+" reason="+old.WaitReason);
            verified=false;
            awaitingFrame=true;
            if(old.PulseStatus!="not_requested")audit("combat mwdPulse="+old.PulseStatus);
            if(Monitors!=null)audit(Monitors.Counts());
            audit("combat released");
        }
        FlightPermit CheckCombatReady(bool mwd,bool watching=false)
        {
            var permit=link.Live;
            PilotProgram.Verify(permit!=null && permit.Used && !permit.Revoked && !link.Stopping &&
                !failed && identified && (watching || observed && verified && !awaitingFrame) && combat==null &&
                policy.Dispatch && policy.Pilot("click") && policy.Pilot("shortcut") && (!mwd || policy.Pilot("press_key")),
                "combat_denied");
            return permit;
        }
        internal CombatExecutor BeginCombat(Map order,Func<long> clock,Func<bool> selectionCurrent,bool mwd)
        {
            var permit=CheckCombatReady(mwd);
            CombatExecutor next=null;
            next=new CombatExecutor(channel,order,clock,
                ()=>combat==next && !link.Stopping && !permit.Revoked && selectionCurrent(),
                CombatReflex.Order.ReadObjective(order)=="band"?30000:15000,mwd,audit);
            combatClock=clock;combat=next;
            Monitors=DirectMonitors??channel.CombatMonitors();
            verified=false;
            audit("combat profileHeader="+CombatFrameProfile.Header+" frequency="+System.Diagnostics.Stopwatch.Frequency);
            audit("combat delegated frame="+Frame+" mwd="+mwd+" limitMs="+order["ttlMs"]+
                " objective="+next.Objective+" allowed="+order["allowed"]);
            return next;
        }
    }
}
