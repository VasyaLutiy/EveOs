#if MANAGED_FLIGHT && COMBAT_REFLEX
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // One dispatcher per MCP session or Flight turn. Only the dispatcher admits
    // starts. The worker never reads requests, writes RPC replies or renews a turn.
    sealed class CombatRuns
    {
        readonly Dictionary<string,CombatRun> starts=new Dictionary<string,CombatRun>();
        internal DebugLog Diagnostics {get;set;}
        internal volatile CombatRun Current;
        internal bool Busy {get{var r=Current;return r!=null && !r.Done;}}

        internal static object Tool(string name,bool shadow=false,int seconds=120,bool trial=false)
        {
            var fields=new Map{
                {"op",new {type="string",@enum=new[]{"start","exchange","stop"}}},
                {"requestId",new {type="string",maxLength=96}},
                {"run",new {type="string"}},{"after",new {type="integer",minimum=0}},
                {"durationSec",new {type="integer",minimum=1,maximum=seconds}}};
            if(shadow)fields.Add("pid",new {type="integer",minimum=1});
            else {
                fields.Add("frame",new {type="integer",minimum=1});
                fields.Add("target",new {type="string"});
                fields.Add("objective",new {type="string",@enum=new[]{"band"}});
                fields.Add("allowed",new {type="string",@enum=new[]{"WE"}});
                fields.Add("mwd",new {type="boolean",@enum=new[]{false}});
                fields.Add("ifRevision",new {type="integer",minimum=1});
                fields.Add("targetEpoch",new {type="integer",minimum=1});
                fields.Add("basedOnFrame",new {type="integer",minimum=1});
                fields.Add("change",new {type="object",required=new[]{"objective","allowed"},
                    additionalProperties=false,properties=new {objective=new {type="string",@enum=new[]{"keep","band"}},
                        allowed=new {type="string",@enum=new[]{"E","WE"}},contactRef=new {type="integer",minimum=1}}});
            }
            return new {name,description=(shadow?
#if MOTION_11D
                "MOTION-11E-1. Overview reader v"+HugePanelReader.MotionReaderVersion+". Passive Huge observation. Start with the actual foreground EVE pid after checking FULL. No preset maneuver, selection or name required. No input or focus change. Never act on proposals. "+
                "Read latest.lastPanelDecision.contacts even when choice is absent. Rows can reorder. Never treat a row as an identity. "+
                "Compare choiceRef, selectedRef and motionTargetRef separately. Check panelAgeMs and hudAgeMs, then latest.motion.binding.block and prolonged. A missing target is unknown. In latest.motion Q means Approach. Distinguish bandMinKm (lower boundary), setpointKm (observed) and recommendedSetpointKm (conditional on same target). Do not infer a missing range. "+
                "Compare two distinct running frames and report run and result.dir. One start per operator task. A new task may use a fresh requestId for the same pid after reading stopped (requested or duration). Never restart automatically. ":
#else
                "One passive Huge test. Start with actual foreground EVE pid after checking FULL. No input or focus change. Never act on proposals. ":
#endif
                (trial?"One restricted trial. Single named Blood NPC only. ":
                    name=="combat_reflex_async"?
                    "DirectPilot permits observation-only timing on Huge by explicit operator request. "+
                    "For this measurement omit target, require trackingOnly=true and use only exchange or stop after start. "+
                    "The required WE field grants no input. No change, drone command or extra screenshot. "+
                    "Otherwise use only for authorized combat tasks. ":
                    "For sustained range control within the current authorized task. Never during observation-only tasks. ")+
                "Astero 317 only. On Huge a contact alone never grants movement. shieldPct is always null on Huge, expected and not a reason to stop. The operator watches shield. Read latest.huge.defence.shield.pct (plusMinus, reason if null). shieldArcWhitePct is approximate. "+
                (trial?"": "To track contacts even before an encounter omit target, no FULL frame is needed then. This grants no movement. The operator's mouse does not end such a run, but revokes an active order. A held button skips frames, see paused, skippedFrames and ageMs. With latest.cursorOnOverview=true rows are read, their order may be old. Focus loss ends the run. At stopped read result.timing (buildCommit, age, gap, skipped, cursorOnOverview, invalidCapture, layout, calibrationMissing, npcFrames) and result.effects. "+
                    "Within an authorized combat task, to request one W or E on a tracked hostile contact, exchange with new requestId, ifRevision, targetEpoch, basedOnFrame and change {objective:band,allowed:WE,contactRef}. Use contactRef from latest.overview.contacts, never a row or name. "+
                    "Then read maneuver. confirmed needs an observed mode change. On unconfirmed, contact_lost or inherited_mode_unverified reassess, never repeat automatically. input_closed means the live client accepts no reflex input yet. ")+
                "Use objective band, allowed WE, mwd false. D-scan idle. "+
                "For maneuver on classic HUD verify both defaults 30 km and specify one selected, verified NPC from the synchronous reflex catalog. No groups or players. "+
                "During combat delegation use latest for shield and contacts. Screenshot, ship_telemetry status/sample and drone status remain available. "+
                (trial?"":"For separately authorized drone input use this run's FULL screenshot within 500 ms. Never retry uncertain input. ")+
                "To narrow once to keep on the same NPC, exchange with new requestId, ifRevision, targetEpoch, basedOnFrame from a recent exchange and change {objective:keep,allowed:E}. Verify applied revision and HUD separately. ")+
                "op=start requires unique requestId and durationSec. Accepted is a receipt only. Poll via op=exchange with run and after=0 then through, or op=stop with run. Read until stopped. Stop ends delegation, not the ship's course. Never repeat interrupted input.",
                annotations=new {readOnlyHint=shadow,destructiveHint=!shadow},
                inputSchema=new {type="object",additionalProperties=false,required=new[]{"op"},properties=fields}};
        }
        internal object Call(Map args,Func<Map,CombatRun> prepare)
        {
            try {
                string op=args.Str("op");
                if(op=="start"){
                    string id=args.Str("requestId");
                    CombatRun prior;
                    if(starts.TryGetValue(id,out prior)){
                        if(!prior.Same(args))return Server.AsyncDenied("request_conflict");
                        return prior.Receipt;
                    }
                    if(Busy)return Server.AsyncDenied("combat_busy");
                    if(starts.Count>=32)return Server.AsyncDenied("session_limit");
                    var run=prepare(args);
                    run.Diagnostics=Diagnostics;
                    starts.Add(id,run);
                    Current=run;
                    return run.Receipt;
                }
                var current=Current;
                if(current==null || args.Str("run")!=current.Id)return Server.AsyncDenied("wrong_run");
                if(op=="stop"){
                    args.Only("op run");
                    current.Stop("requested");
                    return current.Read(0,false);
                }
                if(op!="exchange")return Server.AsyncDenied("invalid_op");
                if(args.ContainsKey("change"))return args["change"].AsMap().ContainsKey("contactRef") || args["change"].AsMap().ContainsKey("cardRef")?
                    current.Engage(args):current.Change(args);
                args.Only("op run after");
                return current.Read(args.Num("after",0,int.MaxValue));
            } catch(ArgumentException ex){return Server.AsyncDenied(ex.Message);}
            catch(InvalidOperationException ex){return Server.AsyncDenied(ex.Message);}
        }
        internal void Delivered(){
            var r=Current;
            if(r!=null)r.Delivered();
        }
        internal void Close(string reason){
            var r=Current;
            if(r!=null){r.Stop(reason);r.Join();}
        }
    }

    sealed partial class Server
    {
        internal static object AsyncDenied(string reason){return Denied(reason);}
    }

    sealed partial class MissionStage
    {
        internal readonly CombatRuns Jobs=new CombatRuns();
        CombatRun backgroundCombat;

        // Without a target a run only watches: no input, its own frames, so it
        // does not depend on what the caller has seen last.
        internal static bool Watching(Map args){
            return !args.ContainsKey("target") || Equals(args.Get("target"),TargetSelector.Target);
        }
        internal static Map AsyncBand(Map args,string scope,int frame,RolePolicy policy,out int duration){
            var order=new Map(args);
            order.Remove("op");order.Remove("requestId");
            if(!order.ContainsKey("target"))order["target"]=TargetSelector.Target;
            if(Watching(args))order["frame"]=frame=1;
            PilotProgram.Verify(order.Str("objective")=="band" &&
                (order.Str("target")==TargetSelector.Target || !PveManeuver.IsGroup(order.Str("target"))) &&
                !GroupOrder(scope),"band_only");
            int requested=order.Num("durationSec",1,120);
            duration=ValidateCombat(order,scope,frame,policy);
            PilotProgram.Verify(duration==requested*1000,"combat_duration");
            return order;
        }
        internal static object AsyncTool(string name,string scope){
            bool power;
            int limit=CombatDuration(scope,out power);
            return CombatRuns.Tool(name,false,limit==0?120:limit/1000,limit!=0);
        }
        internal static Map UnwrapMission(object response){
            var block=Json.Parse(Json.Encode(response)).AsMap().Items("contentItems",1)[0].AsMap();
            return Json.Parse((string)block["text"]).AsMap();
        }
        object AsyncCall(Map args){
            var raw=Jobs.Call(args,request=>{
                int ms;
                var order=AsyncBand(request,link.MissionOrder,Frame,policy,out ms);
                bool watching=Watching(request);
                CheckCombatReady(false,watching);
                PilotProgram.Verify((watching || fullCombatFrame) && !trialUsed && channel.Current && !channel.ScanActive,"combat_denied");
                PilotProgram.Verify(MissionClock==null || ReviewBudget(MissionClock())>=ms,"mission_deadline");
                return new CombatRun(request,ms,false,r=>UnwrapMission(BackgroundMission(order,r)));
            });
            return RolePolicy.Reply(Json.Parse(Json.Encode(raw)).AsMap());
        }
        internal object BackgroundMission(Map order,CombatRun run){
            try{
                channel.Background(run);
                backgroundCombat=run;
                audit("combat async run="+run.Id+" frame="+Frame+" target="+order.Str("target"));
                return RunCombat(order);
            } finally {
                backgroundCombat=null;
                verified=false;awaitingFrame=true;fullCombatFrame=false;
                channel.Background(null);
            }
        }
    }

    // Only targetless tracking. Store two durations per sample for at most
    // 120 seconds, then sort once at completion, never during exchange.
    sealed class TrackingTiming
    {
        readonly List<long> ages=new List<long>(),gaps=new List<long>();
        int invalidCapture,layout,calibrationMissing,npcFrames,cursorFrames,busy,pauses;
        long pausedMs,longestPause;
        // The operator's mouse is neither a late frame nor a slow reader.
        internal void Skip(){busy++;}
        internal void Resume(long ms){pauses++;pausedMs+=ms;longestPause=Math.Max(longestPause,ms);}
        internal void Add(long age,long? gap,string reason,bool missing=false,bool npc=false,bool cursor=false){
            ages.Add(age);
            if(gap.HasValue)gaps.Add(gap.Value);
            if(reason=="invalid_capture")invalidCapture++;
            if(reason=="layout")layout++;
            if(missing)calibrationMissing++;
            if(npc)npcFrames++;
            if(cursor)cursorFrames++;
        }
        // Nearest rank. No interval exists until the second capture.
        static object Distribution(List<long> values){
            values.Sort();
            int n=values.Count;
            return new {count=n,p50Ms=n==0?(long?)null:values[(n-1)/2],
                p95Ms=n==0?(long?)null:values[(95*n-1)/100],maxMs=n==0?(long?)null:values[n-1],
                over500=values.Count(x=>x>500),over700=values.Count(x=>x>700)};
        }
        internal object Report(){
            // git archive substitutes the commit at packaging time. A plain
            // checkout must not claim the current HEAD for an older binary.
            string stamp="$Format:%H$";
            return new {buildCommit=stamp.Length==40?stamp:null,age=Distribution(ages),
                gap=Distribution(gaps),invalidCapture,layout,calibrationMissing,npcFrames,cursorOnOverview=cursorFrames,
                skipped=new {inputBusy=busy,pauses,totalMs=pausedMs,longestMs=longestPause}};
        }
    }

    sealed class CombatRun
    {
        readonly object sync=new object();
        readonly Stopwatch clock=Stopwatch.StartNew();
        readonly int limit;
        readonly bool shadow;
        volatile bool tracking;
        internal bool Tracking {get{return tracking;}}
        internal void TrackOnly(){
            lock(sync){
                if(tracking)return;
                tracking=true;
                if(pending){pending=false;Event("change_cancelled",null);}
                Event("tracking_only",new {reason=ShipHud.HugeReason});
            }
        }
        internal void SideResult(string name,string action,long effects){
            lock(sync)Event("pilot_call",new {name,action,effects});
        }
        sealed class SideCall {
            internal string Name;
            internal Map Args;
            internal object Reply;
        }
        SideCall queued;
        // A concurrent caller has no device lease. The owner executes the request
        // between complete samples and never while a click/key is in progress.
        internal object Alongside(string name,Map args){
            string action=args.Get("action") as string;
            if(name!="screenshot" && !(name=="drone" && (action=="status" || action=="drone_status" ||
                action=="recall" || action=="launch" || action=="engage")) &&
                !(name=="ship_telemetry" && (action=="status" || action=="sample")))return Server.AsyncDenied("combat_busy");
            lock(sync){
                if(shadow || thread==null || queued!=null || Done || Stopping || stop!=null)
                    return Server.AsyncDenied("combat_busy");
                var call=new SideCall{Name=name,Args=new Map(args)};
                queued=call;
                Monitor.PulseAll(sync);
                while(call.Reply==null && !Done){
                    Monitor.Wait(sync,100);
                    if(queued==call && (Stopping || stop!=null)){queued=null;break;}
                }
                return call.Reply??Server.AsyncDenied("combat_revoked");
            }
        }
        internal void Service(Func<string,Map,object> invoke,Func<int> hold){
            for(;;){
                SideCall call;
                lock(sync){
                    if(stop!=null || Stopping || Done)return;
                    if(queued==null){
                        int delay=Math.Min(hold(),Remaining);
                        if(delay<=0)return;
                        Monitor.Wait(sync,delay);
                        continue;
                    }
                    call=queued;queued=null;
                }
                object reply=null;
                try{reply=invoke(call.Name,call.Args);}
                finally{
                    lock(sync){
                        call.Reply=reply??Server.AsyncDenied("combat_revoked");
                        Monitor.PulseAll(sync);
                    }
                }
            }
        }
        readonly Map start;
        readonly Func<CombatRun,Map> execute;
        readonly Queue<object> events=new Queue<object>();
        readonly Queue<object> reads=new Queue<object>();
        readonly Queue<KeyValuePair<int,long>> frames=new Queue<KeyValuePair<int,long>>();
        readonly CancellationTokenSource cancel=new CancellationTokenSource();
        Thread thread;
        string stop,signature;
        int seq,frame,revision=1,count,exchanges,distinct,lastRead;
        long captured=-1,maxGap,finished,deliveredAt=-1,stopAt=-1;
        Map result;
        object latest,changeReceipt;
        readonly TrackingTiming timing;
        string changeId;
        int changeFrame;
        long changeUntil;
        bool pending;
        internal readonly string Id=Guid.NewGuid().ToString("N");
        internal DebugLog Diagnostics {get;set;}
        internal readonly object Receipt;
        internal volatile bool Done;
        internal bool Stopping {get{return cancel.IsCancellationRequested || Remaining<=0;}}
        internal CancellationToken Token {get{return cancel.Token;}}
        internal int Remaining {get{return (int)Math.Max(0,limit-clock.ElapsedMilliseconds);}}
        internal long Now {get{return clock.ElapsedMilliseconds;}}
        internal int Revision {get{lock(sync)return revision;}}
        internal string StopReason {get{lock(sync)return stop;}}

        internal CombatRun(Map args,int duration,bool passive,Func<CombatRun,Map> body){
            tracking=!passive && MissionStage.Watching(args);
            if(tracking)timing=new TrackingTiming();
            start=new Map(args);limit=duration;shadow=passive;execute=body;
            Receipt=Session.Report(new {state="accepted",run=Id,requestId=args.Str("requestId"),
                revision=1,targetEpoch=1,after=0,limitMs=limit,observationOnly=shadow,trackingOnly=tracking},false);
        }
        internal bool Same(Map args){return start.Count==args.Count && start.All(x=>Equals(x.Value,args.Get(x.Key)));}
#if MOTION_11D
        // A new run replaces Current, the only run accessible to exchange/stop.
        bool terminalRead;
        internal void CheckNextShadow(int pid){
            lock(sync){
                if(!shadow || !Done || result==null || !Equals(result.Get("status"),"stopped") || !Equals(result.Get("run"),Id) ||
                    !Equals(result.Get("observationOnly"),true) || !Equals(result.Get("inputEvents"),0) ||
                    (stop!="requested" && stop!="duration") ||
                    (!Equals(result.Get("reason"),"requested") && !Equals(result.Get("reason"),"duration")))
                    throw new ArgumentException("session_closed");
                if(!terminalRead)throw new ArgumentException("read_previous_result");
                if(!Equals(start.Get("pid"),pid))throw new ArgumentException("wrong_foreground_client");
            }
        }
#endif
        // No worker, captures or input before successful delivery of accepted.
        internal void Delivered(){
            lock(sync){
                if(thread!=null || Done)return;
                if(Remaining==0){Finish("expired",null);return;}
                deliveredAt=Now;
                thread=new Thread(Work){IsBackground=true,Name="Combat Reflex"};
                try{thread.Start();}
                catch{thread=null;Finish("worker_start_failed",null);}
            }
        }
        void Work(){
            Map final=null;
            string reason="worker_failed";
            try{
                if(!Stopping){
                    final=execute(this);
                    reason=final.Str("reason","finished");
                }else reason="expired";
            }catch(Exception e){
                reason=e is OperationCanceledException?"cancelled":"worker_failed";
                final=new Map{{"error",e.GetBaseException().Message},{"freshFullFrameRequired",true}};
            }
            lock(sync)Finish(reason,final);
        }
        void Finish(string reason,Map final){
            Resume(Now);
            result=final;finished=Now;
            if(timing!=null && result!=null)result["timing"]=timing.Report();
            if(stop==null)stop=reason;
            if(pending){pending=false;Event("change_cancelled",null);}
            Event("stopped",new {reason=stop});
            Done=true;
            Monitor.PulseAll(sync);
            if(Diagnostics!=null){
                // A simultaneous stop request must not hide a worker fault.
                string outcome=reason=="cancelled" && stop=="requested"?stop:reason;
                if(outcome!="requested" && outcome!="duration" && outcome!="elapsed" && outcome!="review" &&
                    outcome!="finished" && outcome!="keep_mode_confirmed" && outcome!="orbit_confirmed"){
                    Diagnostics.CombatFailure(shadow?"combat_shadow_async":"combat_reflex_async",Id,outcome,
                        shadow?(int?)0:final==null?null:final.Get("inputEvents") as int?);
                }
            }
        }
        internal void Stop(string reason){
            lock(sync){
                if(Done || stop!=null)return;
                stop=reason;stopAt=Now;
                if(thread==null)Finish(reason,null);
            }
            cancel.Cancel();
        }
        internal void Join(){
            Thread t;
            lock(sync)t=thread;
            if(t!=null && t!=Thread.CurrentThread)t.Join();
        }
        // Invoked on each physical effect. Releases bypass this gate and are
        // checked by InputAuthority against the actual held keys and buttons.
        internal void Admit(long at,Action send){
            lock(sync){
                if(shadow || Done || stop!=null || pending || Remaining==0 ||
                    at<0 || at>Now || Now-at>500)throw new OperationCanceledException("combat_revoked");
                send();
            }
        }
        void Event(string kind,object data){
            if(events.Count==64)events.Dequeue();
            events.Enqueue(new {seq=++seq,ms=Now,frameSeq=frame,capturedMs=captured,revision,kind,data});
        }
        // A picture was taken and not read. Earlier data stays, its age grows.
        string paused;
        long pausedAt;
        int skipped,pauseFrom;
        internal void Skip(string reason,long at){
            lock(sync){
                if(Done)return;
                if(paused==null){paused=reason;pausedAt=at;pauseFrom=skipped;}
                skipped++;
                if(timing!=null)timing.Skip();
            }
        }
        void Resume(long at){
            if(paused==null)return;
            if(timing!=null)timing.Resume(at-pausedAt);
            Event("observation_skipped",new {reason=paused,frames=skipped-pauseFrom,sinceMs=pausedAt,ms=at-pausedAt});
            paused=null;
        }
        internal void Publish(int id,long at,object observation,string transition,string reason=null,
            bool calibrationMissing=false,bool npc=false,bool cursorOnOverview=false){
            lock(sync){
                if(Done)return;
                if(timing!=null)timing.Add(Now-at,captured<0 || paused!=null?(long?)null:at-captured,reason,calibrationMissing,npc,cursorOnOverview);
                Resume(at);
                if(captured>=0)maxGap=Math.Max(maxGap,at-captured);
                frame=id;captured=at;latest=observation;count++;
                if(transition!=signature){signature=transition;Event("observation",observation);}
            }
        }
        // Evidence of polling is independent of event count. A constant course
        // can give the pilot multiple fresh views without producing a transition.
        internal object Dialogue(){
            lock(sync)return new {run=Id,requestId=start["requestId"],acceptedSentMs=deliveredAt,
                stopRequestedMs=stopAt<0?(long?)null:stopAt,exchanges,distinctFramesRead=distinct,
                omitted=exchanges-reads.Count,views=reads.ToArray()};
        }
        internal object Read(int after,bool exchange=true){
            object snapshot;
            lock(sync){
                if(after>seq)return Server.AsyncDenied("future_cursor");
#if MOTION_11D
                if(Done)terminalRead=true;
#endif
                int oldest=seq-events.Count;
                if(exchange && !Done && stop==null && frame>0){
                    exchanges++;
                    if(frame!=lastRead){
                        lastRead=frame;distinct++;
                        frames.Enqueue(new KeyValuePair<int,long>(frame,captured));
                        while(frames.Count>128)frames.Dequeue();
                    }
                    if(reads.Count==160)reads.Dequeue();
                    reads.Enqueue(new {atMs=Now,frameSeq=frame,capturedMs=captured,revision,after,through=seq,
                        lost=Math.Max(0,oldest-after)});
                }
                snapshot=new {run=Id,state=Done?"stopped":stop!=null?"stopping":count==0?"starting":"running",
                    reason=stop,observationOnly=shadow,trackingOnly=tracking,target=start.Get("target"),revision,targetEpoch=1,
                    objective=shadow?null:tracking?"track":revision==1?"band":"keep",allowed=shadow || tracking?null:revision==1?"WE":"E",
                    exchanges,distinctFramesRead=distinct,
                    changePending=pending,elapsedMs=Done?finished:Now,limitMs=limit,frameSeq=frame,
                    capturedMs=captured<0?(long?)null:captured,ageMs=captured<0?(long?)null:Now-captured,
                    samples=count,skippedFrames=skipped,paused=paused==null?null:new {reason=paused,sinceMs=Now-pausedAt},
                    maxGapMs=maxGap,latest,maneuver,after,through=seq,lost=Math.Max(0,oldest-after),
                    events=events.Skip(Math.Max(0,after-oldest)).ToArray(),result};
            }
            return Session.Report(snapshot,false);
        }
        internal object Change(Map args){
            if(shadow || tracking)return Server.AsyncDenied("observation_only");
            args.Only("op run requestId after change ifRevision targetEpoch basedOnFrame");
            var next=args.Get("change").AsMap();
            next.Only("objective allowed");
            if(next.Str("objective")!="keep" || next.Str("allowed")!="E")return Server.AsyncDenied("combat_scope");
            string id=args.Str("requestId");
            int source=args.Num("basedOnFrame",1,int.MaxValue);
            int expected=args.Num("ifRevision",1,int.MaxValue);
            int epoch=args.Num("targetEpoch",1,int.MaxValue);
            lock(sync){
                if(tracking)return Server.AsyncDenied("observation_only");
                if(id==changeId)return source==changeFrame && epoch==1 && expected==1?
                    changeReceipt:Server.AsyncDenied("request_conflict");
                if(id==start.Str("requestId"))return Server.AsyncDenied("request_conflict");
                if(Done || stop!=null || Remaining==0)return Server.AsyncDenied("not_running");
                if(epoch!=1 || expected!=1 || revision!=expected || changeId!=null)
                    return Server.AsyncDenied("wrong_revision");
                if(args.Num("after",0,int.MaxValue,0)>seq)return Server.AsyncDenied("future_cursor");
                var basis=frames.FirstOrDefault(f=>f.Key==source);
                if(basis.Key==0 || Now-basis.Value>=10000)return Server.AsyncDenied("stale_basis");
                changeUntil=basis.Value+10000;changeFrame=source;changeId=id;pending=true;
                Event("change_queued",new {requestId=id,basedOnFrame=source});
                return changeReceipt=Session.Report(new {state="queued",run=Id,requestId=id,ifRevision=expected},false);
            }
        }
        internal sealed class ManeuverOrder {
            internal string RequestId;
            // Exactly one of Contact and Card is set. Key belongs to a card.
            internal int Contact,Card,Frame,Revision;
            internal string Key;
            // Only for E on a card: allowed although Keep is already on.
            internal bool Retarget;
            internal object Receipt;
        }
        readonly Dictionary<string,ManeuverOrder> maneuvers=new Dictionary<string,ManeuverOrder>();
        ManeuverOrder engage;
        object maneuver;
        string maneuverState;
        // One order, at most one key. A repeated requestId returns the first
        // receipt and can never produce another gesture.
        internal object Engage(Map args){
            args.Only("op run requestId after change ifRevision targetEpoch basedOnFrame");
            var next=args.Get("change").AsMap();
            bool card=next.ContainsKey("cardRef");
            next.Only(card?"objective allowed cardRef retarget":"objective allowed contactRef");
            string objective=next.Str("objective"),allow=next.Str("allowed");
            // A card order names the maneuver itself. Not in the catalog of the
            // pilot until the real model bench #9.
            if(card?(objective!="keep" || allow!="E") && (objective!="orbit" || allow!="W"):objective!="band" || allow!="WE")
                return Server.AsyncDenied("combat_scope");
            bool retarget=next.ContainsKey("retarget");
            if(retarget && (!Equals(next["retarget"],true) || allow!="E"))return Server.AsyncDenied("combat_scope");
            var order=new ManeuverOrder{RequestId=args.Str("requestId"),Contact=card?0:next.Num("contactRef",1,int.MaxValue),
                Card=card?next.Num("cardRef",1,int.MaxValue):0,Key=card?allow:null,Retarget=retarget,
                Frame=args.Num("basedOnFrame",1,int.MaxValue),Revision=args.Num("ifRevision",1,int.MaxValue)};
            int epoch=args.Num("targetEpoch",1,int.MaxValue);
            lock(sync){
                // Only a run started without a target processes these orders.
                if(shadow || !tracking || timing==null)return Server.AsyncDenied("observation_only");
                ManeuverOrder prior;
                if(maneuvers.TryGetValue(order.RequestId,out prior))
                    return prior.Contact==order.Contact && prior.Card==order.Card && prior.Key==order.Key && prior.Retarget==order.Retarget && prior.Frame==order.Frame && prior.Revision==order.Revision && epoch==1?
                        prior.Receipt:Server.AsyncDenied("request_conflict");
                if(order.RequestId==start.Str("requestId"))return Server.AsyncDenied("request_conflict");
                if(Done || stop!=null || Remaining==0)return Server.AsyncDenied("not_running");
                if(epoch!=1 || revision!=order.Revision || pending)return Server.AsyncDenied("wrong_revision");
                if(args.Num("after",0,int.MaxValue,0)>seq)return Server.AsyncDenied("future_cursor");
                if(maneuvers.Count>=16)return Server.AsyncDenied("session_limit");
                var basis=frames.FirstOrDefault(f=>f.Key==order.Frame);
                if(basis.Key==0 || Now-basis.Value>=10000)return Server.AsyncDenied("stale_basis");
                changeUntil=basis.Value+10000;engage=order;pending=true;
                maneuvers.Add(order.RequestId,order);
                Event("change_queued",new {requestId=order.RequestId,basedOnFrame=order.Frame,contactRef=order.Contact,cardRef=order.Card});
                return order.Receipt=Session.Report(new {state="queued",run=Id,requestId=order.RequestId,
                    ifRevision=order.Revision,contactRef=order.Contact,cardRef=order.Card},false);
            }
        }
        internal ManeuverOrder TakeManeuver(Func<bool> free){
            lock(sync){
                if(!pending || engage==null || stop!=null || Done || Remaining==0)return null;
                var order=engage;
                engage=null;pending=false;
                string reason=Now>=changeUntil?"stale_basis":!free()?"await_feedback":null;
                if(reason!=null){
                    Event("change_rejected",new {requestId=order.RequestId,reason});
                    return null;
                }
                revision++;
                Event("change_applied",new {requestId=order.RequestId,contactRef=order.Contact,cardRef=order.Card});
                return order;
            }
        }
        internal void Maneuver(object report,string state){
            lock(sync){
                maneuver=report;
                if(state==maneuverState)return;
                maneuverState=state;
                Event("maneuver",report);
            }
        }
        // Only the owner thread mutates the executor, before the next capture.
        internal void Boundary(CombatExecutor executor){
            lock(sync){
                if(!pending || stop!=null || Done || Remaining==0)return;
                pending=false;
                if(Now>=changeUntil || !executor.NarrowToKeep()){
                    Event("change_rejected",new {requestId=changeId,reason=Now>=changeUntil?"stale_basis":"await_feedback"});
                    return;
                }
                revision++;
                Event("change_applied",new {requestId=changeId,objective="keep",allowed="E"});
            }
        }
    }
}
#endif
