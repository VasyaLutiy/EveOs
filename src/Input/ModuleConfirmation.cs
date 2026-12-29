#if DSCAN
using System;
using System.Collections.Generic;
using System.Drawing;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // One instance belongs to one parsed module request on Huge. Only captures made
    // by its owner count. Neither status calls nor past monitor events vote.
    sealed class ModuleConfirmation
    {
        // Field observations with MWD: activation seen up to ~2.8 s after release,
        // one observed cycle ~9.9 s. Leave room for a fresh, stable series.
        internal const int BeforeMs=2400, OnMs=4000, OffMs=12000, PollMs=100;
        readonly string module,slot,goal;
        readonly Point position;
        string initial,last="unknown";
        long lastAt;
        readonly HashSet<HugeHud> seen=new HashSet<HugeHud>();
        long started,previous,first,lastEvidence;
        int consecutive,samples,gaps;
        bool sent,monitoring;
        internal bool AfterRelease {get{return sent;}}
        internal bool Started {get;private set;}
        internal bool TimedOut {get{return outcome=="timeout";}}
        // The cycle was already running out before any input. Identified tells
        // whether the module itself was seen in the slot by then.
        internal bool Ending {get{return outcome=="cycle_in_progress" && !sent;}}
        internal bool Identified {get;private set;}
        // The latest single reading. It explains a timeout and confirms nothing.
        internal string Last {get;private set;}
        string gap,outcome;
        // before is unknown when the source frame could not be read. The slot
        // then comes from the binding and the series has to prove it.
        internal ModuleConfirmation(HugeHud source,string name,string at,string before,string desired)
        {
            module=name;slot=at;
            position=HugeHud.SlotCenter(slot).Value;
            initial=before;goal=desired;
            Identified=source.Module(module).Name==slot;
            Last="unknown";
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
        string Stop(string reason)
        {
            outcome=reason;
            return "unknown";
        }
        void Note(string state,long now){last=state;lastAt=now;}
        internal void Interrupt(){outcome="interrupted";}
        internal string Cut(string why){return Stop(why);}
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
            if(now-started>=Limit){
                if(now-lastAt<=ShipEvents.FreshMs)Last=last;
                return Stop("timeout");
            }
            if(now<previous || now-previous>ShipEvents.FreshMs)return Stop("stale_sample");
            previous=now;
            if(monitoring!=(live!=null))return Stop("monitor_changed");
            var h=frame==null?null:frame.Huge;
            if(h==null || !h.CompleteBank)return Stop("hud_lost");
            if(!seen.Add(h))return Stop("repeated_sample");
            var icon=h.Module(module);
            string there=h.At(slot);
            if((there!=null && there!=module) || (icon.Name!=null && icon.Name!=slot))
                return Stop("slot_changed");
            if(!icon.Center.HasValue && icon.Reason!="icon_unverified")return Stop("ambiguous_slot");
            // A countdown at the old position can explain a hidden icon during
            // shutdown. It can never establish identity or authorize a gesture.
            if(now-lastEvidence>OnMs)return Stop("identity_lost");
            var marker=h.MarkerAt(position);
            if(marker==HugeHud.Marker.Countdown || live=="deactivating"){
                if(!sent || goal!="inactive")return Stop("cycle_in_progress");
                if(marker==HugeHud.Marker.Countdown)lastEvidence=now;
                Note("deactivating",now);
                return Wait("countdown");
            }
            if(!icon.Center.HasValue)return Wait("icon_obscured");
            lastEvidence=now;
            Identified=true;
            string state=h.IconState(icon);
            if(state=="unknown")return Wait("indicator_unreadable");
            Note(state,now);
            if(initial=="unknown")initial=state;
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
    // Keys of modules that went down and were not proven on the spot (#165). The
    // reflex goes on to the next module and proves each on its ordinary pictures.
    // A key switches a module on and off alike, so until its press is settled
    // nobody presses that slot again, neither the reflex nor the pilot.
    sealed class OpenPresses
    {
        static readonly System.Diagnostics.Stopwatch clock=System.Diagnostics.Stopwatch.StartNew();
        sealed class Press {internal string Desired;internal long At;}
        readonly Dictionary<string,Press> slots=new Dictionary<string,Press>();
        internal void Open(string slot,string desired){lock(slots)slots[slot]=new Press{Desired=desired,At=clock.ElapsedMilliseconds};}
        internal void Settle(string slot){lock(slots)slots.Remove(slot);}
        // Past the limit the effect would be on the screen. Whoever comes then has
        // to see the slot at rest in a series of its own, as before every key.
        internal bool Blocks(string slot){
            lock(slots){
                Press p;
                return slots.TryGetValue(slot,out p) && clock.ElapsedMilliseconds-p.At<PressWatch.Limit(p.Desired=="active");
            }
        }
    }
    // One of them, on the pictures that were taken after the key came up.
    sealed class PressWatch
    {
        internal static int Limit(bool on){return on?ModuleConfirmation.OnMs:ModuleConfirmation.OffMs;}
        readonly bool goal;
        readonly long since;
        bool? last;
        long first;
        int same;
        internal PressWatch(bool on,long releasedAt){goal=on;since=releasedAt;}
        // Null while it is open. What cannot be read proves nothing and ends the
        // series. A module at rest is not proof before its time is over.
        internal string Observe(bool? on,long at){
            if(at<=since)return null;
            if(on!=last){last=on;same=0;}
            if(!on.HasValue)return null;
            if(same++==0)first=at;
            if(same<2 || at-first<(on.Value?200:600))return null;
            return on==goal?"confirmed":at-since>=Limit(goal)?"no_effect":null;
        }
    }
}
#endif
