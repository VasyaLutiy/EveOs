using System;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // One controller per channel. Only a trusted adapter supplies observations.
    // No generic shortcut, target selection, or direct keyboard endpoint.
    sealed class CombatExecutor
    {
        readonly PilotChannel pilot;
        readonly CombatReflex controller=new CombatReflex();
        readonly Func<long> now;
        readonly Func<bool> selectionCurrent;
        readonly int desired;
        readonly bool allowPulse;
        readonly bool groupOrder;
        internal readonly bool Adaptive;
        long nextReview;
        bool selectionDirty;
        int l1,l2,quiet,maintained,proposed,rechecks,discarded,cancelled;
        int sentE,sentW,confirmedE,confirmedW,gaps,modeGaps,selectionRechecks,bandRow;
        // Measurement coverage is independent of eligibility for control.
        // Neither accumulator supplies any evidence to the controller.
        sealed class Coverage {
            internal int nearMs,bandMs,farMs;
            internal int? minimumM;
            int lastSample=-1,lastDistance;
            internal int observedMs {get{return nearMs+bandMs+farMs;}}
            internal void Observe(int at,int? distance){
                if(!distance.HasValue){lastSample=-1;return;}
                int delta=at-lastSample;
                if(lastSample>=0 && delta>0 && delta<=500){
                    if(lastDistance<20000)nearMs+=delta;
                    else if(lastDistance>30000)farMs+=delta;
                    else bandMs+=delta;
                }
                lastSample=at;
                lastDistance=distance.Value;
                minimumM=Math.Min(minimumM??lastDistance,lastDistance);
            }
        }
        readonly Coverage control=new Coverage(),distanceOnly=new Coverage();
        int rangeGaps,radialGaps,distanceGaps;
        void TrackBand(Map frame,string result){
            int at=frame.Num("captured",0,int.MaxValue);
            int? d=frame.Get("distance") as int?;
            if(result=="discard_initial_frame" || d<1 || d>500000)d=null;
            distanceOnly.Observe(at,d);
            control.Observe(at,result=="verify_mode" || ForecastGap!=null?null:d);
            if(ForecastGap=="await_range")rangeGaps++;
            if(ForecastGap=="await_radial")radialGaps++;
            if(ForecastGap=="await_distance")distanceGaps++;
        }
        bool counted;
        internal object RangeStats {
            get{
                if(Objective=="band")return new {profile="band_20_30",sentE,sentW,confirmedE,confirmedW,
                    maintained,gaps,modeGaps,rangeGaps,radialGaps,distanceGaps,cancelled,selectionRechecks,
                    control.minimumM,control.nearMs,control.bandMs,control.farMs,control.observedMs,
                    distanceOnly=new {distanceOnly.minimumM,distanceOnly.nearMs,distanceOnly.bandMs,
                        distanceOnly.farMs,distanceOnly.observedMs}};
                return !Adaptive?null:new {profile="pve_keep_1hz",l1,l2,quiet,maintained,proposed,rechecks,discarded,cancelled};
            }
        }
        readonly Action<string> audit;
        string commandNpc,previousChoice;
        bool previousSelected;
        PveContact preparedContact;
        int preparedCapture;
        internal string GroupHudTarget {get;private set;}
        internal CombatReflex.Feedback LastCommand {get;private set;}
        internal string ForecastGap {get{return controller.ForecastGap;}}
        internal string RequiredKey {get{return controller.RequiredKey;}}
        internal string Objective {get{return controller.CurrentOrder.Objective;}}
        internal object LastManeuver {
            get {
                if(LastCommand==null)return null;
                return new {LastCommand.key,LastCommand.modeSeen,LastCommand.setpoint,LastCommand.target,
                    LastCommand.status,npc=lastSentNpc};
            }
        }
        string lastSentNpc;
        // Longest observed incomplete run was 5.09 s. Allow recovery plus two samples.
        internal const int DecisionWaitMs=6000;
        long waitingSince=-1;
        internal long WaitingMs {get;private set;}
        internal string WaitReason {get;private set;}
        bool DecisionExpired(){
            if(waitingSince<0)return false;
            WaitingMs=now()-waitingSince;
            // Finish the owned pulse and its feedback under the existing guards.
            return WaitingMs>=DecisionWaitMs && !ownsPulse && awaiting==null;
        }
        PveManeuver priorGroup;
        int priorCapture;
        readonly long expires;
        string awaiting;
        long sentAt;
        bool stopped,used,ownsPulse;
        long pulseAt;
        string pulseStatus="not_requested";
        internal string PulseStatus {get{return pulseStatus;}}
        int lastFrame;
        internal CombatExecutor(PilotChannel channel,Map order,Func<long> milliseconds,
            Func<bool> current,int preferredM,bool mwd,Action<string> log=null)
        {
            if(order.Str("target")==TargetSelector.Target)throw new ArgumentException("shadow_only");
            groupOrder=PveManeuver.IsGroup(order.Str("target"));
            if(CombatReflex.Order.ReadObjective(order)=="band" && (groupOrder || mwd))
                throw new ArgumentException("bad_delegation");
            Adaptive=groupOrder && order.Str("allowed")=="E";
            if(Adaptive && (mwd || CombatReflex.Order.ReadObjective(order)!="keep" ||
                order.Num("keep",1,500000)!=30000))throw new ArgumentException("bad_delegation");
            audit=log;
            pilot=channel;now=milliseconds;selectionCurrent=current;
            desired=preferredM;allowPulse=mwd && order.Str("allowed").Contains("E");
            expires=(long)order.Num("ms",0,int.MaxValue)+order.Num("ttlMs",1,3600000);
            if(order.Str("run")!=pilot.Run || order.Str("op")!="start" ||
               preferredM<order.Num("min",1,500000) || preferredM>order.Num("max",1,500000) ||
               preferredM!=order.Num("orbit",1,500000) || !pilot.Current ||
               Decode(controller.Handle(order)).Str("reason")!="start")
                throw new ArgumentException("bad_delegation");
        }
        static Map Decode(object x){return Json.Parse(Json.Encode(x)).AsMap();}
        internal string Stop(string reason)
        {
            stopped=true;awaiting=null;
            controller.Handle(new Map{{"op","revoke"}});
            return reason;
        }
        internal bool Stopped {get{return stopped;}}
        internal bool Reacquire(){
            if(stopped || ownsPulse || awaiting!=null || !controller.Reacquire(now()))return false;
            if(clickedRow!=0)cancelled++;
            clickedRow=clickReplyFrame=bandRow=0;
            preparedKey=null;
            previousMwd=null;
            return true;
        }
        internal bool NarrowToKeep(){
            if(stopped || !controller.NarrowToKeep())return false;
            if(clickedRow!=0)cancelled++;
            clickedRow=clickReplyFrame=0;
            preparedKey=null;
            return true;
        }
        bool Current(){return !stopped && pilot.Current && selectionCurrent();}
        internal string Tick()
        {
            if(!Current())return Stop("revoked");
            var result=Decode(controller.Handle(new Map{{"op","tick"},{"ms",checked((int)now())}}));
            if(result.Str("state")=="paused")return Stop(result.Str("reason"));
            if(awaiting!=null && now()-sentAt>=2500)return Stop("module_timeout");
            if(uncertainSince>=0 && now()-uncertainSince>=HudRecoveryMs)return Stop("hud_unstable");
            if(DecisionExpired())return Stop("decision_timeout");
            return "watching";
        }
        int lastCommandFrame;
        long lastCommandAt;
        int clickedRow,clickReplyFrame;
        string preparedKey;
        const int HudRecoveryMs=1500;
        long uncertainSince=-1;
        string previousMwd;
        internal string Observe(int frameId,Map frame,string mwd,int? capacitor,int row=0,PveManeuver group=null)
        {
            string result=ObserveFrame(frameId,frame,mwd,capacitor,row,group);
            if(Objective=="band" && !stopped){
                TrackBand(frame,result);
                if(result=="E" || result=="W"){
                    if(result=="E")sentE++;else sentW++;
                    counted=false;
                }
                if(!counted && LastCommand!=null && LastCommand.status=="confirmed"){
                    if(LastCommand.key=="E")confirmedE++;else confirmedW++;
                    counted=true;
                }
                if(result=="maintain")maintained++;
                if(ForecastGap!=null)gaps++;
                if(ForecastGap=="await_mode")modeGaps++;
                if(result=="maneuver_changed" || result=="selection_expired")cancelled++;
            }
            if(stopped)return result;
            if(Adaptive){
                if(result=="discard_initial_frame"){
                    discarded++;priorGroup=null;previousChoice=null;previousMwd=null;
                }
                if(result=="group_recheck" || result=="selection_expired")cancelled++;
            }
            bool moduleProgress=ForecastGap==null && (result=="pulse_active" || result=="pulse_ended" ||
                result=="MWD_active" || result=="MWD_inactive" || result=="module_observed");
            if(moduleProgress || result=="maintain" || result=="maintain_mode_only" || result=="confirmed" ||
                result=="mode_only" || result=="Q" || result=="W" || result=="E" ||
                (Adaptive && (result=="range_clear" || result=="range_watch" || result=="cooldown"))){
                waitingSince=-1;WaitingMs=0;WaitReason=null;
            }else{
                if(waitingSince<0)waitingSince=now();
                WaitingMs=now()-waitingSince;
                WaitReason=ForecastGap??result;
            }
            return result;
        }
        string ObserveFrame(int frameId,Map frame,string mwd,int? capacitor,int row,PveManeuver group)
        {
            if(!Current())return Stop("revoked");
            if(frameId<=lastFrame || frame.Str("op")!="frame")return Stop("invalid_source");
            lastFrame=frameId;
            var f=new Map(frame);
            f["ms"]=checked((int)now());
            f["authority"]=pilot.Current;
            bool prepared=clickedRow!=0;
            if(groupOrder!=(group!=null))return Stop("group_scope");
            CombatReflex.GroupIntent intent=null;
            PveContact best=null;
            bool changed=false;
            if(group!=null){
                CombatReflex.Plan decisionPlan=null;
                int stamp=f.Num("captured",0,int.MaxValue);
                int age=Math.Max(0,Math.Min((int)f["ms"]-stamp,500));
                bool continuous=group.Continuous(priorGroup,Math.Max(0,Math.Min(stamp-priorCapture,1500)));
                priorGroup=group;priorCapture=stamp;
                GroupHudTarget=group.HudTarget;
                bool matched=GroupHudTarget!="unverified";
                bool addressed=matched && !selectionDirty;
                bool distanceOnly=false,clear=false;
                if(continuous){
                    if(Adaptive)best=group.RangeChoice(prepared,out decisionPlan,out distanceOnly,out clear);
                    else best=group.Choose(controller.CurrentOrder,age,f.Get("mode") as string,addressed,out decisionPlan);
                }
                string choiceKey=decisionPlan==null?null:decisionPlan.Key;
                string choice=best==null?null:best.Name+"/"+best.Row+"/"+choiceKey;
                // A row is a current click coordinate only. Compare tactical decisions
                // across frames, including a change from holding to switching contacts.
                string plan=best==null?null:best.Name+"/"+choiceKey;
                bool selected=best!=null && best.Selected;
                if(plan!=previousChoice || (!prepared && selected!=previousSelected))
                    controller.RequireFreshSamples();
                previousChoice=plan;
                previousSelected=selected;
                intent=new CombatReflex.GroupIntent(decisionPlan,selected && addressed,
                    matched && group.MovingOn==commandNpc,GroupHudTarget=="ambiguous",
                    best!=null?null:(Adaptive?group.RangeGap:group.MissingMeasurement)??"await_continuity");
                intent.Adaptive=Adaptive;
                intent.DistanceOnly=distanceOnly;
                intent.Clear=clear;
                intent.BetweenReviews=Adaptive && !prepared && (int)f["ms"]<nextReview;
                f["distance"]=best==null?null:best.Distance;
                f["radial"]=best==null?null:best.Radial;
                if(best!=null)row=best.Row;
                changed=prepared && (clear || best==null || !best.Selected || preparedKey!=choiceKey ||
                    !group.MatchesClick(preparedContact,best,stamp-preparedCapture));
                if(Adaptive && audit!=null)audit("range frame="+frameId+" level="+(best==null?"gap":distanceOnly?"L1":"L2")+
                    " clear="+clear+" prepared="+prepared+" deferred="+intent.BetweenReviews+" changed="+changed);
                if(audit!=null)audit("pve frame="+frameId+" choice="+(choice??"await_group")+
                    " continuous="+continuous+" forecastM="+(decisionPlan==null?"?":decisionPlan.ForecastM.ToString())+
                    " hudTarget="+GroupHudTarget);
            }
#if !AUTHORITY_TESTS
            if(row==0)return Stop("missing_row");
#endif
            if(row!=0 && row!=230 && row!=249 && row!=268 &&
#if ASYNC_COMBAT_TESTS
                row!=229 &&
#endif
                row!=226 && row!=245 && row!=264)return Stop("invalid_row");
            if(prepared && frameId<=clickReplyFrame)return Stop("selection_not_fresh");
            bool moved=prepared && group==null && clickedRow!=row;
            if(moved){
                // Single-target vision has checked the unique highlighted NPC and Selected Item.
                // Discard the entire click binding. Never transfer a pending key to a new row.
                if(Objective!="band" || row==0 || Math.Abs(clickedRow-row)%19!=0)
                    return Stop("selection_moved");
                if(audit!=null)audit("band selection_recheck frame="+frameId+" from="+clickedRow+
                    " to="+row+" cancelled="+preparedKey);
                clickedRow=clickReplyFrame=0;
                preparedKey=null;
                prepared=false;
                selectionRechecks++;
                cancelled++;
            }
            if(Objective=="band" && row!=bandRow){
                // The new row needs two complete samples, including after another resort.
                controller.RequireFreshSamples();
                bandRow=row;
            }
            // Inhibit before Handle: an unsent key must never arm the HUD timeout.
            bool selectionExpired=prepared && (int)f["ms"]-lastCommandAt>=2000;
            bool missing=!capacitor.HasValue || (mwd!="active" && mwd!="inactive" && mwd!="deactivating");
            bool unstable=missing || previousMwd!=mwd;
            bool initial=previousMwd==null && uncertainSince<0 && !missing;
            previousMwd=missing?null:mwd;
            bool expired=DecisionExpired();
            var decision=Decode(controller.Handle(f,unstable || changed || moved || selectionExpired || awaiting!=null || ownsPulse || expired,
                row!=0 && !prepared,missing,prepared?preparedKey:null,intent));
            string reason=decision.Str("reason");
            if(Objective=="band" && audit!=null)audit("band frame="+frameId+" captured="+f["captured"]+
                " ms="+f["ms"]+" distance="+f.Get("distance")+" radial="+f.Get("radial")+
                " forecastM="+decision.Get("forecastM")+" mode="+f.Get("mode")+" decision="+reason+
                " key="+decision.Get("key"));
            if(decision.Str("state")=="paused")return Stop(reason);
            if(Adaptive){
                if(reason=="discard_initial_frame")return reason;
                if(prepared)rechecks++;
                if(!prepared && !intent.BetweenReviews && (reason=="prepare_selection" || reason=="maintain" ||
                    reason=="maintain_mode_only" || reason=="range_clear")){
                    if(intent.Clear)quiet++;
                    if(reason=="maintain" || reason=="maintain_mode_only")maintained++;
                    if(reason=="prepare_selection")proposed++;
                    if(intent.DistanceOnly)l1++;else l2++;
                    nextReview=(int)f["ms"]+(reason=="prepare_selection"?2000:1000);
                }
            }
            if(Equals(decision.Get("modeConfirmed"),true)){
                // A cancelled click cannot inherit feedback from the previous addressee.
                if(group!=null && commandNpc!=null)selectionDirty=false;
                CombatFrameProfile.Confirm(lastCommandFrame,now()-lastCommandAt);
                if(audit!=null && LastCommand!=null)audit("combat feedback frame="+frameId+" key="+LastCommand.key+
                    " status="+LastCommand.status+" target="+LastCommand.target+" setpoint="+LastCommand.setpoint+
                    " forecastGap="+(ForecastGap??"none"));
            }
            if(awaiting!=null && now()-sentAt>=2500)return Stop("module_timeout");
            if(uncertainSince>=0 && now()-uncertainSince>=HudRecoveryMs)return Stop("hud_unstable");
            if(expired){
                WaitReason=ForecastGap??WaitReason;
                return Stop("decision_timeout");
            }
            if(reason=="await_mode"){
                // A sent key keeps its original confirmation deadline. Without a
                // pending key the existing short HUD recovery budget bounds waits.
                if(!controller.AwaitingMovement && uncertainSince<0)uncertainSince=now();
                if(prepared)cancelled++;
                clickedRow=clickReplyFrame=0;
                preparedKey=null;
                return reason;
            }
            if(unstable && !initial){
                if(uncertainSince<0)uncertainSince=now();
                clickedRow=clickReplyFrame=0;
                preparedKey=null;
                if(reason=="verify_mode")return reason;
                return missing?"await_hud_read":"verify_mwd";
            }
            uncertainSince=-1;
            if(moved && reason=="verify_again")return "selection_recheck";
            if(selectionExpired || changed || reason=="maneuver_changed"){
                clickedRow=clickReplyFrame=0;
                preparedKey=null;
                controller.RequireFreshSamples();
                return selectionExpired?"selection_expired":changed?"group_recheck":reason;
            }
            if(reason=="verify_mode"){
                // Drop the prepared click. No movement or module input on a disputed HUD.
                clickedRow=0;
                return reason;
            }
            // A slow click may reset the controller's sample count. Preserve only
            // the selection across revalidation, never a forecast or key command.
            bool numericGap=ForecastGap!=null;
            if(prepared && (reason=="verify_again" || numericGap))return reason;
            clickedRow=0;
            int capture=f.Num("captured",0,int.MaxValue);
            // Module feedback, elapsed time and charge do not depend on movement OCR.
            // Only a forecast from this same complete observation may end a pulse early.
            bool justConfirmed=false;
            if(awaiting!=null){
                if(mwd!=awaiting || capture<=sentAt)return numericGap?reason:"await_module";
                CombatFrameProfile.Mark("decision");
                CombatFrameProfile.Confirm(lastCommandFrame,now()-lastCommandAt);
                ownsPulse=awaiting=="active";
                awaiting=null;
                pulseStatus=ownsPulse?"active_last_observed":"inactive_observed";
                if(!ownsPulse)return "module_observed";
                justConfirmed=true;
            }
            if(ownsPulse){
                if(mwd=="inactive"){ownsPulse=false;pulseStatus="inactive_observed";return "pulse_ended";}
                if(mwd=="deactivating"){pulseStatus="deactivating_last_observed";return "await_module";}
                if(mwd!="active")return Stop("module_unknown");
                pulseStatus="active_last_observed";
                if(now()-pulseAt>=6000 || capacitor<30 ||
                    (!numericGap && decision.Num("forecastM",0,1000000)>=desired-2000))
                    return Module(frameId,capture,"inactive");
                if(justConfirmed)return "module_observed";
                return numericGap?reason:"pulse_active";
            }
            if(numericGap)return reason;
            string key=decision.Get("key") as string;
            if(key!=null){
                if(reason=="prepare_selection"){
                    if(group!=null){
                        preparedContact=best.Snapshot();
                        preparedCapture=capture;
                        selectionDirty=true;
                        commandNpc=null;
                    }
                    clickedRow=row;
                    preparedKey=key;
                    return Send(frameId,capture,"click",new Map{
                        {"kind","left"},{"x",1608},{"y",row},{"moveAway",false},{"waitAfterMs",0},
                        {"regions",new object[]{new Map{{"name","Type"},{"x",1570},{"y",row-8},{"width",76},{"height",16}}}}
                    },"selected_"+key);
                }
                if(prepared && key!=preparedKey)return Stop("invalid_preparation");
                if(group!=null){
                    if(!prepared || best==null || !best.Selected ||
                        !group.MatchesClick(preparedContact,best,capture-preparedCapture))return Stop("group_selection");
                    commandNpc=best.Name;
                }
                string command=key=="Q"?"approach":key=="W"?"orbit":key=="E"?"keep_at_range":null;
                if(command==null)return Stop("invalid_key");
                string sent=Send(frameId,capture,"shortcut",new Map{{"command",command},{"waitAfterMs",0}},key);
                if(!stopped){
                    LastCommand=controller.LastCommand;
                    lastSentNpc=commandNpc??f.Str("target");
                }
                return sent;
            }
            if(!allowPulse || (reason!="maintain" && reason!="maintain_mode_only") || f.Str("mode")!="E")return reason;
            int forecast=decision.Num("forecastM",0,1000000);
            // Reserve time to observe the pulse and request shutdown before handoff.
            if(!used && expires-now()>=9000 && mwd=="inactive" && capacitor>=40 && capacitor<=100 &&
                forecast<desired-3000 && f.Num("radial",-10000,10000)<=0){
                used=true;pulseAt=now();
                return Module(frameId,capture,"active");
            }

            return reason;
        }
        string Module(int frame,int captured,string target)
        {
            awaiting=target;sentAt=now();
            pulseStatus=target=="active"?"activation_unverified":"shutdown_unverified";
            return Send(frame,captured,"press_key",
                new Map{{"module","mwd"},{"desired",target},{"uiReady",true}},"MWD_"+target);
        }
        string Send(int frame,int captured,string tool,Map args,string label)
        {
            args["sessionId"]=pilot.SessionId;
            args["operationId"]="reflex-"+Guid.NewGuid().ToString("N");
            args["sourceFrameId"]=frame;
            if(!Current() || now()>=expires || now()-captured>500 || now()<captured)return Stop("recheck_failed");
            try{
                lastCommandFrame=frame;lastCommandAt=now();
                CombatFrameProfile.Mark("input");
                object result;
                try{
                    pilot.CombatSource(captured,now);
                    result=pilot.Call(tool,args);
                }
                finally{pilot.CombatSource(0,null);CombatFrameProfile.EndInput();}
                var response=Decode(result);
                var meta=Json.Parse((string)response.Items("content",64)[0].AsMap()["text"]).AsMap();
                if(!Equals(response.Get("isError"),false))return Stop(meta.Str("reason","rejected"));
                if(tool=="click" && (!Equals(meta.Get("sourceFrameId"),frame) ||
                    !Equals(meta.Get("completedClicks"),1) || !Equals(meta.Get("releaseSucceeded"),true) ||
                    !Equals(meta.Get("inputCompleted"),true)))return Stop("uncertain_click");
                if(tool=="click")clickReplyFrame=meta.Num("frameId",frame+1,int.MaxValue);
                if(tool=="shortcut" && (!Equals(meta.Get("inputCompleted"),true) ||
                    !Equals(meta.Get("command"),args["command"])))return Stop("uncertain");
                controller.InputReturned(now());
                return label;
            }
            catch{Stop("call_failed");throw;}
        }
    }
}
