using System;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // Single owner, chronological events. No keyboard, mouse, or device capability.
    sealed class CombatReflex
    {
        internal sealed class Plan
        {
            internal readonly string Key;
            internal readonly int ForecastM;
            internal Plan(string key,int forecastM){Key=key;ForecastM=forecastM;}
        }
        internal sealed class Order
        {
            internal string Run, Ship, Target, Allowed, Objective;
            internal int Revision, Selection, Min, Max, Orbit, Keep, Margin, Horizon;
            internal long Until;
            internal static Map Astero(string run,string target,string allowed,int duration,string objective){
                bool band=objective=="band";
                return new Map{{"op","start"},{"ms",0},{"run",run},{"ship","317"},{"target",target},
                    {"selection",1},{"revision",1},{"min",band?20000:13000},{"max",band?30000:18000},{"orbit",band?30000:15000},{"keep",30000},
                    {"margin",band?3000:1000},{"horizonMs",band?3000:1500},{"ttlMs",duration},{"allowed",allowed},{"objective",objective}};
            }
            internal static string ReadObjective(Map m){
                string requested=m.Str("objective","orbit");
                if(requested!="orbit" && requested!="keep" && requested!="band")throw new ArgumentException("invalid_objective");
                return requested;
            }
            internal static Order Parse(Map m, int now)
            {
                m.Only("op ms run ship target revision selection allowed min max orbit keep margin horizonMs ttlMs objective");
                var o=new Order {
                    Objective=ReadObjective(m),
                    Run=m.Str("run"), Ship=m.Str("ship"), Target=m.Str("target"),
                    Revision=m.Num("revision",1,int.MaxValue), Selection=m.Num("selection",1,int.MaxValue),
                    Allowed=m.Str("allowed"), Min=m.Num("min",1,499999), Max=m.Num("max",2,500000),
                    Orbit=m.Num("orbit",1,500000), Keep=m.Num("keep",1,500000),
                    Margin=m.Num("margin",1,100000), Horizon=m.Num("horizonMs",0,5000),
                    Until=(long)now+m.Num("ttlMs",1,3600000)
                };
                var unique=new HashSet<char>();
                foreach(char c in o.Allowed)
                    if("QWE".IndexOf(c)<0 || !unique.Add(c))throw new ArgumentException("invalid_allowed");
                if(o.Objective=="keep" && !o.Allowed.Contains("E"))throw new ArgumentException("invalid_allowed");
                if(o.Objective=="band"){
                    if(o.Allowed!="WE" || o.Min!=20000 || o.Max!=30000 || o.Orbit!=30000 ||
                       o.Keep!=30000 || o.Margin!=3000 || o.Horizon!=3000 || o.Until-now>120000)
                        throw new ArgumentException("invalid_band");
                }else if(o.Min+2*o.Margin>=o.Max || o.Orbit<o.Min || o.Orbit>o.Max || o.Keep<=o.Max)
                    throw new ArgumentException("invalid_ranges");
                return o;
            }
            internal Plan Decide(int distance,int radial,int age,string mode){
                int p=Project(distance,radial,Horizon+age);
                if(Objective=="band"){
                    // Only NarrowToKeep can remove W from a validated band order.
                    if(Allowed=="E")return new Plan("E",p);
                    if(radial<0 && p<Min)return new Plan("E",p);
                    if(radial>0 && p>=Min+Margin)return new Plan("W",p);
                    // At rest or on inherited Approach establish a mode within the grant.
                    return new Plan(mode=="E" || mode=="W"?mode:distance<Min?"E":"W",p);
                }
                if(Objective=="keep")return new Plan("E",p);
                // Coast only when an existing orbit will return inside the band.
                double coast=p+radial*Horizon/1000.0;
                if(mode=="W" && coast>=Min && coast<=Max &&
                    ((p>=Max && p<=Max+Margin && radial<0) || (p<=Min && p>=Min-Margin && radial>0)))
                    return new Plan("W",p);
                if(p<=Min || (mode=="E" && p<Min+Margin))return new Plan("E",p);
                if(p>=Max || (mode=="Q" && p>Max-Margin))return new Plan("Q",p);
                return new Plan("W",p);
            }
        }
        internal static int Project(int distance,int radial,int ms){
            return Math.Max(0,(int)Math.Round(distance+radial*(double)ms/1000.0));
        }
        internal Order CurrentOrder {get{return order;}}
        internal string RequiredKey {get;private set;}

        const int Fresh=500, Confirmation=2000, Cooldown=1000;
        Order order;
        string state="idle", pending, lastMode;
        string suspectMode;
        bool recoveringMode;
        long clock=-1, armedAt, lastCapture=-1, proposedAt=-10000;
        int? forecast;
        int samples;
        // One observation must support both the command address and its setpoint.
        // Keep the evidence after handoff, separately from readiness for another key.
        internal sealed class Feedback {
            public string key {get;private set;}
            public bool modeSeen {get;private set;}
            public string target {get;private set;}
            public string setpoint {get;private set;}
            public string status {get;private set;}
            internal Feedback(string key){
                this.key=key;
                target="unverified";setpoint=key=="Q"?"not_required":"unknown";status="pending";
            }
            internal void Observe(bool matches,bool ambiguous,bool missingRange,bool conflict){
                modeSeen=true;
                target=!matches?"unverified":ambiguous?"ambiguous":"unique";
                if(key!="Q")setpoint=conflict?"conflict":missingRange?"unknown":"verified";
                status=conflict?"conflict":!matches?"await_target":missingRange?"await_range":
                    ambiguous?"mode_only":"confirmed";
            }
        }
        internal Feedback LastCommand {get;private set;}
        internal bool AwaitingMovement {get{return pending!=null;}}
        internal bool NarrowToKeep(){
            if(!Running || order.Objective!="band" || order.Allowed!="WE" ||
                pending!=null || (LastCommand!=null && LastCommand.status!="confirmed"))return false;
            // Preserve cooldown, HUD evidence, freshness and the original deadline.
            order.Allowed="E";
            order.Revision++;
            RequireFreshSamples();
            return true;
        }
        internal string ForecastGap {get;private set;}
        // Discard the old correspondence without extending Until or forgetting
        // an issued command. Never re-arm while feedback is outstanding.
        internal bool Reacquire(long at){
            if(!Running || pending!=null || at<clock || at>=order.Until)return false;
            RequireFreshSamples();
            lastCapture=-1;firstDiscardAt=at;armedAt=at;inputReturned=-1;
            return true;
        }
        internal void RequireFreshSamples(){
            samples=0;
            forecast=null;
        }
        object Result(string reason,string key=null,bool modeConfirmed=false)
        {
            return new {shadow=true,ms=clock,run=order==null?null:order.Run,
                selection=order==null?0:order.Selection,revision=order==null?0:order.Revision,target=order==null?null:order.Target,
                state,reason,key,pending,modeConfirmed,forecastM=forecast};
        }
        object Pause(string reason)
        {
            if(state!="idle" && state!="stopped")state="paused";
            pending=null;
            return Result(reason);
        }
        bool Running {get{return state=="armed" || state=="active" || state=="pending";}}
        long inputReturned=-1,firstDiscardAt=-1;
        // Only the local executor can mark a completed call. This is not a new observation.
        internal void InputReturned(long at)
        {
            if(at<clock || !Running)throw new InvalidOperationException("invalid_input_time");
            inputReturned=at;
        }
        string Expiry(long now,long observed)
        {
            if(now>=order.Until)return "expired";
            if(observed-Math.Max(inputReturned,lastCapture<0?Math.Max(armedAt,firstDiscardAt):lastCapture)>Fresh)return "stale";
            if(pending!=null && now-proposedAt>=Confirmation)return "hud_timeout";
            return null;
        }

        internal sealed class GroupIntent {
            internal readonly Plan Decision;
            internal readonly string Gap;
            internal bool KeepCurrent,MatchesCommand,Ambiguous;
            internal bool Adaptive=false,DistanceOnly=false,Clear=false,BetweenReviews=false;
            internal GroupIntent(Plan plan,bool keep,bool matches,bool ambiguous,string gap){
                Decision=plan;KeepCurrent=keep;MatchesCommand=matches;Ambiguous=ambiguous;
                Gap=gap;
            }
        }
        internal object Handle(Map m,bool inhibitMovement=false,bool prepareOnly=false,bool hudMissing=false,
            string preparedKey=null,GroupIntent group=null)
        {
            forecast=null;
            try {
                string op=m.Str("op");
                if(op=="stop" || op=="revoke"){
                    state="stopped";pending=null;
                    return Result(op);
                }
                if(op=="pause")return Pause("pilot_pause");
                int now=m.Num("ms",0,int.MaxValue);
                if(now<clock)return Pause("clock_regression");
                clock=now;
                if(op=="start" || op=="update"){
                    var next=Order.Parse(m,now);
                    if(order!=null && (next.Run!=order.Run || next.Ship!=order.Ship ||
                        next.Revision<=order.Revision || next.Selection<order.Selection ||
                        (next.Target!=order.Target && next.Selection==order.Selection)))
                        return Pause("invalid_delegation");
                    if(op=="start" ? state!="idle" : order==null || state=="stopped")
                        return Pause("invalid_transition");
                    order=next;state="armed";armedAt=now;lastCapture=-1;
                    pending=lastMode=null;samples=0;inputReturned=firstDiscardAt=-1;
                    LastCommand=null;ForecastGap=null;RequiredKey=null;
                    suspectMode=null;recoveringMode=false;
                    return Result(op);
                }
                if(!Running)return Result("inactive");
                // Compare successive capture times. Processing age is checked separately below.
                string expired=Expiry(now,op=="frame"?m.Num("captured",0,now):now);
                if(expired!=null)return Pause(expired);
                if(op=="tick"){m.Only("op ms");return Result("watching");}
                if(op!="frame")return Pause("unknown_op");
                m.Only("op ms captured run ship revision selection target validation focusSafe mouseBusy authority distance radial mode modeTarget modeRange");
                if(!Equals(m.Get("authority"),true))return Pause("no_authority");
                if(!Equals(m.Get("focusSafe"),true)||!Equals(m.Get("mouseBusy"),false))return Pause("input_busy");
                if(m.Str("run")!=order.Run || m.Str("ship")!=order.Ship ||
                   m.Num("revision",1,int.MaxValue)!=order.Revision)return Pause("wrong_owner");
                if(m.Num("selection",1,int.MaxValue)!=order.Selection || m.Str("target")!=order.Target ||
                   m.Str("validation")!="shadow_match")return Pause("target_unconfirmed");
                int captured=m.Num("captured",0,now);
                bool adaptive=group!=null && group.Adaptive && order.Allowed=="E" && order.Objective=="keep";
                if(captured<armedAt || captured<inputReturned || captured<=lastCapture ||
                    (lastCapture<0 && captured<firstDiscardAt))return Pause("invalid_capture");
                if(now-captured>Fresh){
                    // A single cold OCR pass may exceed the frame budget. No input,
                    // no sample, no extension of the delegation or pending deadlines.
                    if((adaptive || order.Objective=="band") && lastCapture<0 && firstDiscardAt<0 && now-captured<=1000){
                        firstDiscardAt=now;
                        RequireFreshSamples();
                        return Result("discard_initial_frame");
                    }
                    return Pause("invalid_capture");
                }
                if(inputReturned>=0 && captured-lastCapture>Fresh)samples=0;
                inputReturned=-1;
                ForecastGap=null;
                if(hudMissing){
                    // Only the capture clock advances. A gap cannot confirm an action.
                    lastCapture=captured;
                    RequireFreshSamples();
                    ForecastGap="await_hud_read";
                    return Result(ForecastGap);
                }
                string mode=m.Str("mode");
                // A bad HUD label is a missing observation, never evidence of
                // a stop or a successful shortcut. Expiry above still applies.
                if(mode=="?" && order.Objective=="band"){
                    lastCapture=captured;
                    RequireFreshSamples();
                    ForecastGap="await_mode";
                    return Result(ForecastGap);
                }
                if(mode!="none" && mode!="Q" && mode!="W" && mode!="E")return Pause("hud_unknown");
                if(mode!="none" && m.Str("modeTarget")!=order.Target)return Pause("hud_other_target");
                // E-only PvE can inherit any orbit. Its radius neither drives
                // RangeChoice nor confirms E. Still verify the actual E setpoint.
                bool inheritedOrbit=adaptive && mode=="W" && (LastCommand==null || pending=="E");
                bool needsRange=mode=="E" || (mode=="W" && !inheritedOrbit);
                bool missingRange=needsRange && m.Get("modeRange")==null;
                bool matchingKey=LastCommand!=null && captured>proposedAt && mode==LastCommand.key &&
                    (pending!=null || LastCommand.status=="await_range");
                bool address=group==null || group.MatchesCommand;
                bool modeOnly=group!=null && group.Ambiguous;
                if(needsRange && !missingRange){
                    int setpoint=m.Num("modeRange",1,500000);
                    if(setpoint!=(mode=="W"?order.Orbit:order.Keep)){
                        if(matchingKey)LastCommand.Observe(address,modeOnly,false,true);
                        return Pause("hud_wrong_range");
                    }
                }
                lastCapture=captured;
                // Debounce only unsolicited changes between known movement modes.
                // A stop, an identity failure or a bad setpoint still takes priority.
                if(pending==null && lastMode!=null && mode!=lastMode){
                    if(mode=="none" || lastMode=="none" || suspectMode==mode)
                        return Pause("external_change");
                    if(suspectMode!=null || recoveringMode)return Pause("unstable_mode");
                    suspectMode=mode;
                    samples=0;
                    return Result("verify_mode");
                }
                if(suspectMode!=null){
                    suspectMode=null;
                    recoveringMode=true;
                }
                // A visible mode ends the key timeout, but cannot certify an unreadable range.
                bool acknowledged=pending!=null && matchingKey && address;
                if(matchingKey && (pending!=null || address))LastCommand.Observe(address,modeOnly,missingRange,false);
                if(acknowledged){
                    pending=null;lastMode=mode;state="active";
                }
                bool confirmed=matchingKey && address && !missingRange;
                ForecastGap=missingRange?"await_range":group!=null && group.Gap!=null?group.Gap:
                    m.Get("distance")==null?"await_distance":
                    m.Get("radial")==null && !(adaptive && group.DistanceOnly)?"await_radial":null;
                if(ForecastGap!=null){
                    samples=0;
                    return Result(ForecastGap,null,confirmed);
                }
                int d=m.Num("distance",1,500000);
                var plan=group==null?order.Decide(d,m.Num("radial",-10000,10000),now-captured,mode):group.Decision;
                if(group!=null && m.Get("radial")!=null)m.Num("radial",-10000,10000);
                if(plan==null)return Pause("missing_plan");
                forecast=plan.ForecastM;
                // A duplicate HUD label can acknowledge the mode, never a specific NPC.
                if(acknowledged)return Result(modeOnly?"mode_only":"confirmed",null,true);
                if(pending!=null)return Result("await_hud");
                lastMode=mode;
                if(++samples<2)return Result(recoveringMode?"verify_mode":"verify_again",null,confirmed);
                recoveringMode=false;
                state="active";
                if(inhibitMovement)return Result("movement_held");
                string wanted=plan.Key;
                if(wanted==mode && (group==null || group.KeepCurrent))
                    return Result(modeOnly?"maintain_mode_only":"maintain");
                if(adaptive && group.BetweenReviews)return Result("range_watch");
                if(adaptive && group.Clear)return Result("range_clear");
                if(!order.Allowed.Contains(wanted)){
                    RequiredKey=wanted;
                    return Pause("outside_delegation");
                }
                if(now-proposedAt<(adaptive?2000:Cooldown))return Result("cooldown");
                if(prepareOnly)return Result("prepare_selection",wanted);
                // A click is valid only for its original maneuver. Do not start
                // cooldown or wait for HUD confirmation of an unsent command.
                if(preparedKey!=null && wanted!=preparedKey)return Result("maneuver_changed");
                pending=wanted;proposedAt=now;state="pending";
                LastCommand=new Feedback(wanted);
                return Result("would_switch",wanted);
            }
            catch(ArgumentException e){return Pause(e.Message);}
        }
    }
}
