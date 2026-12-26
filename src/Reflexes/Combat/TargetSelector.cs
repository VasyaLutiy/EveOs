using System;
using System.Linq;
using System.Collections.Generic;

namespace EveOS {
    // Deliberately has no PilotChannel, command or input API. One instance per run.
    internal sealed class TargetSelector {
        internal const string Target="Any hostile NPC";
        internal readonly TargetSelectionPolicy Policy;
        readonly bool legacy,tracks;
        int nextRef;
        readonly List<byte[]> types=new List<byte[]>();
        internal TargetSelector(TargetSelectionPolicy policy=null,bool legacy=false,bool tracks=true){
            Policy=policy??TargetSelectionPolicy.Default;
            this.legacy=legacy;this.tracks=tracks && !legacy;
        }
        const int FreshMs=500;
        // Reuse the band policy without arming a controller. A prediction
        // that depends on the inherited HUD mode cannot propose a key.
        static readonly CombatReflex.Order Band=CombatReflex.Order.Parse(
            CombatReflex.Order.Astero("preview",Target,"WE",1000,"band"),0);
        internal sealed class Candidate {
            internal OverviewContact Contact;
            internal IncomingAggression State;
            internal bool Held,InBandRisk;
            internal int Forecast;
            internal int? Ref;
            internal string Confidence;
            internal Candidate Prior;
            internal object Report(){
                var c=Contact;
                return new {row=c.Row,icon=c.Icon.ToString(),observed=c.Bracket.ToString(),
                    incoming=State.ToString(),held=Held,selected=c.Selected,distanceM=c.Distance,
                    velocityMps=c.Velocity,radialMps=c.Radial,forecastM=Forecast,threat=InBandRisk};
            }
        }
        internal sealed class Decision {
            internal string Reason;
            internal Candidate Choice;
            internal object[] Contacts;
            internal int? SelectedRef;
            internal int? ChoiceRef {get{return Choice==null?null:Choice.Ref;}}
            internal bool Stable,DistanceOnly;
            internal string BandSignal;
            internal int? BandForecast;
            internal Candidate[] Candidates=new Candidate[0];
            internal object Summary(){
                if(Contacts!=null)return new {reason=Reason,stable=Stable,distanceOnly=DistanceOnly,
                    bandSignal=BandSignal,bandForecastM=BandForecast,choiceRef=ChoiceRef,selectedRef=SelectedRef,
                    choice=Choice==null?null:Choice.Report()};
                return new {reason=Reason,stable=Stable,distanceOnly=DistanceOnly,
                    bandSignal=BandSignal,bandForecastM=BandForecast,
                    choice=Choice==null?null:Choice.Report()};
            }
            internal object Report(OverviewContact[] rows){
                var all=rows??new OverviewContact[0];
                var candidates=Candidates.Select(c=>c.Report()).ToArray();
                var skipped=all.Where(c=>!Candidates.Any(a=>a.Contact==c)).Select(c=>new {
                    row=c.Row,icon=c.Icon.ToString(),observed=c.Bracket.ToString(),
                    distanceM=c.Distance,selected=c.Selected}).ToArray();
                if(Contacts!=null)return new {decision=Summary(),rows=all.Length,candidates,skipped,contacts=Contacts};
                return new {decision=Summary(),rows=all.Length,candidates,skipped};
            }
        }
        // Mark references describe the visible Type prefix, never an OCR name
        // or a unique hull. Both counters are local to this selector/run.
        int? TypeRef(byte[] mark){
            if(mark==null || mark.Length==0)return null;
            for(int i=0;i<types.Count;i++)if(OverviewSensor.SameType(mark,types[i]))return i+1;
            if(types.Count>=128)return null;
            types.Add(mark);
            return types.Count;
        }
        object ContactReport(OverviewContact c,Decision d,int at,int age){
            var candidate=d.Candidates.FirstOrDefault(a=>a.Contact==c);
            string kind=c.Icon!=NpcIcon.Unknown?"npc":c.PlayerOutline?"player":"unknown";
            return new {row=c.Row,kind,shipTypeRef=TypeRef(c.TypeMark),contactRef=candidate==null?null:candidate.Ref,
                confidence=candidate==null?"unverified":candidate.Confidence,capturedMs=at,ageMs=age,
                incoming=c.Bracket.ToString(),selected=c.Selected,distanceM=c.Distance,
                radialMps=c.Radial,velocityMps=c.Velocity};
        }
        // No identity survives a competing match, missing silhouette, or
        // a change in the number of indistinguishable peers. Keep row reports.
        void Identify(Decision result,OverviewContact[] rows,int at,int age,int ms){
            var frame=result.Candidates;
            foreach(var c in frame){
                var mark=c.Contact.TypeMark;
                if(mark==null || mark.Length==0){
                    c.Confidence="type_unknown";
                    continue;
                }
                var prior=c.Prior;
                bool crowded=frame.Any(other=>other!=c && Residual(other,c,0)<=500);
                bool competition=prior==null && previous.Any(old=>Residual(old,c,ms)!=int.MaxValue);
                if(crowded || competition){
                    c.Confidence="ambiguous";
                    c.Prior=null;
                    continue;
                }
                int peers=rows.Count(x=>x.Icon==c.Contact.Icon && OverviewSensor.SameType(x.TypeMark,mark));
                int known=frame.Count(x=>OverviewSensor.SameType(x.Contact.TypeMark,mark));
                int before=previous.Count(x=>OverviewSensor.SameType(x.Contact.TypeMark,mark));
                if(peers!=known || (before!=0 && before!=known)){
                    c.Confidence="ambiguous";
                    c.Prior=null;
                    continue;
                }
                bool continued=prior!=null && prior.Ref.HasValue;
                c.Ref=continued?prior.Ref:++nextRef;
                c.Confidence=continued?"confirmed":"tentative";
            }
            if(rows.Count(r=>r.Selected)==1){
                var selected=frame.FirstOrDefault(c=>c.Contact.Selected);
                if(selected!=null)result.SelectedRef=selected.Ref;
            }
            result.Contacts=rows.Select(c=>ContactReport(c,result,at,age)).ToArray();
        }
        Candidate[] previous=new Candidate[0];
        Candidate previousBest;
        int last=-1;
        bool lastDistanceOnly;

        // Short-lived correspondence only for filtering flicker and requiring
        // two consistent decisions. A row number is never an object ID.
        int Residual(Candidate old,Candidate now,int ms){
            var a=old.Contact;var b=now.Contact;
            if(a.Icon!=b.Icon ||
                (a.Radial.HasValue && b.Radial.HasValue && Math.Abs(a.Radial.Value-b.Radial.Value)>1000) ||
                (a.Velocity.HasValue && b.Velocity.HasValue && Math.Abs(a.Velocity.Value-b.Velocity.Value)>1000))
                return int.MaxValue;
            int expected=a.Radial.HasValue?CombatReflex.Project(a.Distance.Value,a.Radial.Value,ms):a.Distance.Value;
            int delta=Math.Abs(expected-b.Distance.Value);
            if(delta>2500 || (!legacy && !OverviewSensor.SameType(a.TypeMark,b.TypeMark)))return int.MaxValue;
            return delta;
        }
        Candidate Match(Candidate current,Candidate[] frame,int ms){
            Candidate closest=null;
            int min=int.MaxValue;
            foreach(var prior in previous){
                int d=Residual(prior,current,ms);
                if(d<min){min=d;closest=prior;}
            }
            if(closest==null || previous.Any(c=>c!=closest && Residual(c,current,ms)<=min+500) ||
                frame.Any(c=>c!=current && Residual(closest,c,ms)<=min+500))return null;
            return closest;
        }
        // Our own gesture and the capture inside its tool delay the next frame.
        // Extend one correspondence by that time only, never the frame's age.
        int excused;
        internal void Excuse(int ms){excused=Math.Max(0,Math.Min(ms,600));}
        internal void Reset(){
            previous=new Candidate[0];previousBest=null;last=-1;
        }
        internal Decision Observe(OverviewContact[] rows,int captured,int age=0){
            // A late frame is still a true picture of its own capture time. Keep
            // the track through it, but offer no choice, signal or evidence.
            bool late=tracks && rows!=null && captured>=0 && captured>last && age>FreshMs;
            int bound=700+excused;
            excused=0;
            if(!late && (rows==null || captured<0 || captured<=last || age<0 || age>FreshMs)){
                Reset();
                return new Decision{Reason=rows==null?"layout":"invalid_capture"};
            }
            int ms=captured-last;
            // A 2 Hz panel on a 5 Hz stream alternates 400 and 600 ms.
            // This bound controls correspondence only. FreshMs still limits age.
            if(ms>bound)Reset();
            last=captured;
            var eligible=rows.Where(c=>c.Icon!=NpcIcon.Unknown && c.Bracket!=IncomingAggression.Unknown &&
                c.Distance>0 && c.Distance<=500000 && !(c.Radial < -10000 || c.Radial>10000) &&
                !(c.Velocity<0 || c.Velocity>10000)).Select(c=>new Candidate{Contact=c,State=c.Bracket}).ToArray();
            var result=new Decision{Candidates=eligible};
            foreach(var c in eligible)c.Prior=Match(c,eligible,ms);
            if(tracks)Identify(result,rows,captured,age,ms);
            if(late){
                bool broken=rows.Count(c=>c.Selected)>1 || rows.Any(c=>c.Icon!=NpcIcon.Unknown &&
                    c.Bracket>=IncomingAggression.Locked && !(c.Distance>0 && c.Distance<=500000));
                foreach(var c in eligible)c.Prior=null;
                previous=broken?new Candidate[0]:eligible;
                previousBest=null;
                return new Decision{Reason="invalid_capture"};
            }
            // Carry a disappeared bracket for just one fresh frame. A positive
            // red -> yellow transition is immediate. Never carry mixed pixels.
            foreach(var c in eligible)if(c.State==IncomingAggression.NoneObserved){
                var prior=c.Prior;
                if(prior!=null && prior.Contact.Bracket>IncomingAggression.NoneObserved){
                    c.State=prior.Contact.Bracket;c.Held=true;
                }
            }
            // Compare peers at one horizon. A missing radial is not zero.
            foreach(var tier in eligible.GroupBy(c=>c.State)){
                bool distanceOnly=tier.Any(c=>!c.Contact.Radial.HasValue);
                foreach(var c in tier){
                    int d=c.Contact.Distance.Value;
                    c.Forecast=distanceOnly?d:CombatReflex.Project(d,c.Contact.Radial.Value,Policy.LookAheadMs);
                    c.InBandRisk=Math.Min(c.Forecast,d)<=Policy.ThreatM;
                }
            }
            // Losing an aggressor's range does not prove the other NPC is
            // now the best target. Keep measured peers in the report only.
            bool incomplete=!legacy && rows.Any(c=>c.Icon!=NpcIcon.Unknown &&
                c.Bracket>=IncomingAggression.Locked && !(c.Distance>0 && c.Distance<=500000));
            if(incomplete || eligible.Length==0 || rows.Count(c=>c.Selected)>1){
                previous=new Candidate[0];previousBest=null;
                result.Reason=incomplete?"incomplete_threat":eligible.Length==0?"no_candidate":"ambiguous_selection";
                return result;
            }
            var best=eligible.OrderByDescending(c=>c.State).ThenByDescending(c=>c.InBandRisk)
                .ThenBy(c=>c.Forecast).ThenByDescending(c=>c.Contact.Selected).First();
            var selected=eligible.FirstOrDefault(c=>c.Contact.Selected);
            // Incoming aggression takes precedence. Within a tier avoid
            // switching until the alternative reaches the configured advantage.
            if(selected!=null && selected.State==best.State && selected.InBandRisk==best.InBandRisk &&
                best.Forecast+Policy.SwitchAdvantageM>selected.Forecast)best=selected;
            result.DistanceOnly=eligible.Any(c=>c.State==best.State && !c.Contact.Radial.HasValue);
            bool tie=!best.Contact.Selected && eligible.Any(c=>c!=best && c.State==best.State &&
                c.InBandRisk==best.InBandRisk && c.Forecast==best.Forecast);
            var match=best.Prior;
            bool ambiguous=best.Confidence=="ambiguous";
            if(ambiguous || (tracks && best.Contact.TypeMark!=null && best.Confidence!="confirmed"))match=null;
            result.Stable=!tie && !best.Held && best.State!=IncomingAggression.NoneObserved &&
                previousBest!=null && match==previousBest && !match.Held && match.State==best.State &&
                match.Contact.Selected==best.Contact.Selected && lastDistanceOnly==result.DistanceOnly &&
                match.InBandRisk==best.InBandRisk;
            result.Reason=tie || ambiguous?"ambiguous":best.Held?"bracket_gap":best.State==IncomingAggression.NoneObserved?"watch":
                !result.Stable?"verify_again":best.Contact.Selected?"keep_selection":"would_select";
            if(!tie && !ambiguous)result.Choice=best;
            if(result.Stable && best.Contact.Radial.HasValue){
                var c=best.Contact;
                var orbit=Band.Decide(c.Distance.Value,c.Radial.Value,age,"W");
                var keep=Band.Decide(c.Distance.Value,c.Radial.Value,age,"E");
                result.BandForecast=orbit.ForecastM;
                result.BandSignal=orbit.Key==keep.Key?orbit.Key:"mode_dependent";
            }
            // Break the links so a long observation retains only one frame.
            foreach(var c in eligible)c.Prior=null;
            previous=eligible;
            previousBest=tie || ambiguous?null:best;
            lastDistanceOnly=result.DistanceOnly;
            return result;
        }
    }
}
