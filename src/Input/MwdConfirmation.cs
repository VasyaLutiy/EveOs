#if DSCAN
using System;
using System.Collections.Generic;
using System.Drawing;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // One instance belongs to one parsed Huge MWD request. Only captures made
    // by its owner count. Neither status calls nor past monitor events vote.
    sealed class MwdConfirmation
    {
        // Field observations: activation seen up to ~2.8 s after release,
        // one observed cycle ~9.9 s. Leave room for a fresh, stable series.
        internal const int BeforeMs=2400, OnMs=4000, OffMs=12000, PollMs=100;
        readonly string slot,goal,initial;
        readonly Point position;
        readonly HashSet<HugeHud> seen=new HashSet<HugeHud>();
        long started,previous,first,lastEvidence;
        int consecutive,samples,gaps;
        bool sent,monitoring;
        internal bool AfterRelease {get{return sent;}}
        internal bool Started {get;private set;}
        internal bool TimedOut {get{return outcome=="timeout";}}
        string gap,outcome;
        internal MwdConfirmation(HugeHud source,string before,string desired)
        {
            slot=source.MwdSlot.Name;
            position=source.MwdSlot.Center.Value;
            initial=before;goal=desired;
            seen.Add(source);
        }
        internal int Limit {get{return !sent?BeforeMs:goal=="active"?OnMs:OffMs;}}
        internal void Begin(long now,bool after,bool monitored)
        {
            sent=after;
            Started=true;
            if(!after)monitoring=monitored;
            started=previous=lastEvidence=now;
            first=0;consecutive=samples=gaps=0;
            outcome=gap=null;
        }
        string Stop(string reason){outcome=reason;return "unknown";}
        internal void Interrupt(){outcome="interrupted";}
        string Wait(string reason)
        {
            if(reason!=null){gaps++;gap=reason;}
            consecutive=0;
            return null;
        }
        // null asks for another sample. "unknown" is terminal and never
        // authorizes input. In particular, a countdown is not an idle icon.
        internal string Observe(ShipHud frame,long now,string live)
        {
            if(outcome!=null)throw new InvalidOperationException("check_completed");
            if(frame!=null)samples++;
            if(now-started>=Limit)return Stop("timeout");
            if(now<previous || now-previous>ShipEvents.FreshMs)return Stop("stale_sample");
            previous=now;
            if(monitoring!=(live!=null))return Stop("monitor_changed");
            var h=frame==null?null:frame.Huge;
            if(h==null || !h.CompleteBank)return Stop("hud_lost");
            if(!seen.Add(h))return Stop("repeated_sample");
            var icon=h.MwdSlot;
            if(h.CloakSlot.Name==slot || (icon.Name!=null && icon.Name!=slot))
                return Stop("slot_changed");
            if(!icon.Center.HasValue && icon.Reason!="icon_unverified")return Stop("ambiguous_slot");
            // A countdown at the old position can explain a hidden icon during
            // shutdown. It can never establish identity or authorize a gesture.
            if(now-lastEvidence>OnMs)return Stop("identity_lost");
            var marker=h.MarkerAt(position);
            if(marker==HugeHud.Marker.Countdown || live=="deactivating"){
                if(!sent || goal!="inactive")return Stop("cycle_in_progress");
                if(marker==HugeHud.Marker.Countdown)lastEvidence=now;
                return Wait("countdown");
            }
            if(!icon.Center.HasValue)return Wait("icon_obscured");
            if(icon.Center.Value!=position)return Stop("slot_changed");
            lastEvidence=now;
            string state=h.IconState(icon);
            if(state=="unknown")return Wait("indicator_unreadable");
            if(!sent && state!=initial)return Stop("state_changed");
            if(sent && state!=goal)return Wait(null);
            if(consecutive++==0)first=now;
            if(state=="active" ? consecutive<2 || now-first<200 : consecutive<4 || now-first<600)
                return null;
            if(monitoring && live!=state){
                if(gap==null)gap="monitor_pending";
                return null;
            }
            outcome="stable";
            return state;
        }
        internal object Report(long now)
        {
            return new {phase=sent?"after_release":"before_input",elapsedMs=now-started,limitMs=Limit,
                samples,gaps,lastGap=gap,result=outcome??"waiting",monitoring};
        }
        internal void Trace(Map fields,long now)
        {
            if(fields==null)return;
            string prefix=sent?"moduleConfirm":"moduleCheck";
            fields[prefix+"Ms"]=now-started;
            fields[prefix+"Samples"]=samples;
            fields[prefix+"Gaps"]=gaps;
            if(gap!=null)fields[prefix+"LastGap"]=gap;
            fields[prefix+"Result"]=outcome??"interrupted";
        }
    }
}
#endif
