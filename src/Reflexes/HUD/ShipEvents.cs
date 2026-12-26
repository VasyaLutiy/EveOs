#if DSCAN
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // Serialized by deviceGate. Two distinct observations are required for each
    // transition. An unavailable sensor breaks continuity rather than implying OFF.
    sealed class ShipEvents
    {
        sealed class Signal
        {
            internal string Stable,Pending;
            long since,lastKnown;
            internal long GapMs;
            internal void Reset(){ Stable=Pending=null;GapMs=0; }
            internal void Interrupt(long now)
            {
                // A gesture can hold deviceGate past the freshness deadline.
                // Compare the next confirmed observation, never bridge an alarm.
                Pending=null;
                if(Stable==null || now-lastKnown>3000){Reset();return;}
                GapMs=Math.Max(GapMs,now-lastKnown);
            }
            internal void Read(string value,Action<string,string> changed,long now=0,bool dim=false)
            {
                if(dim){
                    if(now-lastKnown>600)Interrupt(now);
                    else if(Pending=="inactive")Pending=null;
                    return;
                }
                if(value==null || value=="unknown"){ Reset();return; }
                if(Stable!=null && now-lastKnown>3000)Reset();
                lastKnown=now;
                if(value==Stable){Pending=null;GapMs=0;return;}
                if(value!=Pending){Pending=value;since=now;return;}
                if((Stable=="active" || Stable=="deactivating") && value=="inactive" && now-since<600)return;
                string before=Stable;
                Stable=value;Pending=null;
                changed(before,value);
                GapMs=0;
            }
        }
        readonly Signal cloak=new Signal(),mwd=new Signal(),cap=new Signal(),armor=new Signal();
        readonly Queue<Map> journal=new Queue<Map>();
        long next,delivered,previous=-1;
        long beforeSample;
        internal string CloakReading {get{return Last.Huge!=null?hugeCloakReading:
            cloak.Stable=="active" && cloak.Pending=="inactive"?"unknown":Last.Cloak;}}
        string hugeCloakReading="unknown";
        Point? hugeCloakPosition;
        long hugeCloakSeen;
        int cloakGaps;
        void BreakCloakTrack(){
            if(hugeCloakPosition.HasValue)cloakGaps++;
            cloak.Reset();hugeCloakPosition=null;
        }
        string HugeCloakSample(HugeHud hud,long at)
        {
            var slot=hud.CloakSlot;
            if(hugeCloakPosition.HasValue && slot.Center.HasValue && hugeCloakPosition!=slot.Center)
                BreakCloakTrack();
            string state=hud.IconState(slot);
            if(state!="unknown"){
                hugeCloakPosition=slot.Center;hugeCloakSeen=at;
                return state;
            }
            if(hud.CompleteBank && slot.Reason=="icon_unverified" && hugeCloakPosition.HasValue &&
                hud.MwdSlot.Center!=hugeCloakPosition){
                var mark=hud.MarkerAt(hugeCloakPosition.Value);
                // A bright pulse may continue, but never establish, an active track.
                if(mark==HugeHud.Marker.Cycle && cloak.Stable=="active" &&
                    cloak.Pending==null && at-hugeCloakSeen<=1200)return "active";
                // The red reactivation timer hides the icon just after it goes
                // dark. Only corroborate an observed switch-off at this slot.
                if(mark==HugeHud.Marker.Countdown && at-hugeCloakSeen<=15000 &&
                    (cloak.Pending=="inactive" || cloak.Stable=="inactive"))return "inactive";
            }
            BreakCloakTrack();
            return "unknown";
        }
        Point? hugeMwdPosition;
        long hugeMwdSeen;
        string hugeMwdReading="unknown";
        internal string MwdReading {get{return Last.Huge!=null?hugeMwdReading:
            mwd.Pending=="inactive" && mwd.Stable=="deactivating"?"deactivating":
            mwd.Stable=="active" && mwd.Pending=="inactive"?"unknown":Last.Mwd;}}
        // Only the monitor can associate a short overlay with an already
        // identified slot. The raw ShipHud stays unavailable to keyboard input.
        string HugeMwdSample(HugeHud hud,long at,out bool uncertain)
        {
            uncertain=false;
            var slot=hud.MwdSlot;
            if(!hud.CompleteBank)return "unknown";
            if(slot.Center.HasValue){
                if(hugeMwdPosition!=slot.Center){
                    mwd.Reset();
                    hugeMwdPosition=slot.Center;
                }
                hugeMwdSeen=at;
            }else if(slot.Reason!="icon_unverified" || !hugeMwdPosition.HasValue ||
                hud.CloakSlot.Center==hugeMwdPosition)return "unknown";
            var marker=hud.MarkerAt(hugeMwdPosition.Value);
            if(marker==HugeHud.Marker.Idle && slot.Center.HasValue)return "inactive";
            // Bright phases can wash out the icon for two 2 Hz samples.
            if(marker==HugeHud.Marker.Cycle && at-hugeMwdSeen<=1200){
                if(slot.Center.HasValue || mwd.Stable=="active")return "active";
                uncertain=true;
            }
            if(marker==HugeHud.Marker.Countdown && at-hugeMwdSeen<=5000 &&
                (mwd.Stable=="active" || mwd.Stable=="deactivating"))return "deactivating";
            if(slot.Center.HasValue)uncertain=true;
            return "unknown";
        }
        internal Map[] Changes(){return journal.Where(e=>(long)e["id"]>beforeSample).ToArray();}
        internal bool ExpectCloak,ExpectMwdOff;
        int watchActive;
        internal ShipHud Last;
        internal readonly HugeFit Fit=new HugeFit();
        internal long At { get { return previous; } }
        internal int Samples,Gaps;
        internal const int FreshMs=800;
        void Event(string name,string from,string to,bool? expected,bool alert,long gap=0)
        {
            if(journal.Count==32) journal.Dequeue();
            var entry=new Map{{"id",++next},{"utc",DateTime.UtcNow.ToString("o")},{"event",name},
                {"from",from},{"to",to},{"expected",expected},{"alert",alert},{"confidence",gap==0?"medium":"partial"}};
            if(gap>0)entry["gapMs"]=gap;
            journal.Enqueue(entry);
        }
        internal void Expect(bool on,bool off)
        {
            if(ExpectMwdOff!=off)watchActive=off && mwd.Stable=="active"?2:0;
            ExpectCloak=on;ExpectMwdOff=off;
        }
        void Threshold(Signal signal,int? value,int low,int clear,string name)
        {
            string state=!value.HasValue?null:value<=low?"low":value>=clear?"normal":signal.Stable;
            signal.Read(state,(a,b)=>{
                if(b=="low" || a!=null) Event(b=="low"?name:name+"_CLEARED",a,b,null,b=="low");
            });
        }
        internal void Add(ShipHud h,long at,HudProfile p)
        {
            beforeSample=next;
            if(h.Huge!=null && (at<=previous || (Last!=null && h.Huge==Last.Huge)))return;
            bool huge=h.Huge!=null;
            if((Last!=null && Last.Huge!=null)!=huge || (huge && at-previous>FreshMs)){
                mwd.Reset();hugeMwdPosition=null;watchActive=0;
                BreakCloakTrack();
            }
            if(previous>=0 && at-previous>FreshMs){
                Gaps++;cloak.Interrupt(at);mwd.Interrupt(at);cap.Reset();armor.Reset();
                if(watchActive>0)watchActive=2;
            }
            previous=at;Last=h;Samples++;
            Fit.Add(h.Huge,at);
            string masking=huge?HugeCloakSample(h.Huge,at):h.Cloak;
            cloak.Read(masking,(a,b)=>{
                if(a==null)return;
                bool lost=b=="inactive" && ExpectCloak && cloak.GapMs==0;
                Event(lost?"CLOAK_LOST":b=="active"?"CLOAK_ON":"CLOAK_OFF",a,b,
                    ExpectCloak && cloak.GapMs==0?(bool?)(b=="active"):null,lost,cloak.GapMs);
            },at,h.Matched && h.Cloak=="unknown");
            hugeCloakReading=huge && cloak.Stable==masking && cloak.Pending==null?masking:"unknown";
            bool obscured=false;
            string propulsion=huge?HugeMwdSample(h.Huge,at,out obscured):h.Mwd;
            if(huge && propulsion=="unknown" && !obscured)hugeMwdPosition=null;
            if(obscured)mwd.Pending=null;
            mwd.Read(propulsion,(a,b)=>{
                watchActive=0;
                bool warn=ExpectMwdOff && b=="active";
                string name=b=="active"?"MWD_ON":b=="deactivating"?"MWD_DEACTIVATING":"MWD_OFF";
                if(warn || a!=null) Event(warn?"PROPULSION_STILL_ACTIVE":name,
                    a,b,ExpectMwdOff?(bool?)(b=="inactive"):null,warn,mwd.GapMs);
            },at,obscured || (h.Matched && propulsion=="unknown"));
            hugeMwdReading=huge && mwd.Stable==propulsion && mwd.Pending==null?propulsion:"unknown";
            if(watchActive>0){
                if(propulsion!="active")watchActive=2;
                else if(--watchActive==0)Event("PROPULSION_STILL_ACTIVE","active","active",false,true);
            }
            Threshold(cap,h.Cap,p.CapLow,p.CapClear,"CAPACITOR_LOW");
            Threshold(armor,h.Matched?h.Armor:null,p.ArmorLow,p.ArmorClear,"REPAIR_REQUIRED");
        }
        internal Map Snapshot(HudProfile p,long now,string pause,bool history)
        {
            long age=now-previous;
            bool fresh=Last!=null && age<=FreshMs && pause==null;
            var h=fresh?Last:new ShipHud();
            var events=journal.Where(e=>(long)e["id"]>delivered).ToArray();
            var data=new Map{{"profile",p.Name},{"ageMs",Last==null?(long?)null:age},{"fresh",fresh},
                {"confidence",h.Confidence},{"shieldPct",h.Shield},{"armorPct",h.Armor},{"hullPct",h.Hull},
                {"capacitorPct",h.Cap},{"cloak",fresh?CloakReading:"unknown"},
                {"mwd",fresh?MwdReading:"unknown"},
                {"alerts",events.Where(e=>(bool)e["alert"]).Select(e=>e["event"]).ToArray()}};
            string why=pause??(!fresh?"stale":h.Reason);
            if(why==null && (Equals(data["cloak"],"unknown") || Equals(data["mwd"],"unknown"))){
                data["confidence"]="partial";why="transition_pending";
            }
            if(why!=null)data["reason"]=why;
            if(h.Huge!=null)data["hugeHud"]=h.Huge.Report(Fit);
            if(cloakGaps>0)data["cloakGaps"]=cloakGaps;
            if(h.Visible)data["hudScalePct"]=(int)Math.Round(h.Scale*100);
            if(h.Propulsion!=null)data["mwdOffsetX"]=h.Propulsion.X;
            if(events.Length!=0)data["events"]=events;
            if(next-delivered>events.Length)data["droppedEvents"]=next-delivered-events.Length;
            if(history) data["history"]=journal.ToArray();
            return data;
        }
        internal void Delivered(){delivered=next;}
    }
}
#endif
