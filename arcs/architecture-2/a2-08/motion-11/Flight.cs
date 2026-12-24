#if !LAB_OFFLINE
#error Offline simulator only
#endif
using System;
using System.Collections.Generic;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS.Lab {
    sealed partial class Arena {
        // Smooth synthetic approach and withdrawal. No target reacts to our input.
        internal void Advance11(int ms){
            while(time<ms){
                npcVelocity=new System.Numerics.Complex(1450*Math.Cos(time*Math.PI/16000),0);
                Advance(Math.Min(ms,time+10));
            }
        }
        internal int Speed11 {get{return (int)Math.Round(velocity.Magnitude);}}
    }

    // The host serializes Tick, Read and Submit. The only output device is Arena.
    sealed class VirtualFlight {
        internal const int Duration=120000;
        internal readonly string Run=Guid.NewGuid().ToString("N");
        internal readonly string Signal=Guid.NewGuid().ToString("N").Substring(0,12);
        readonly int onset,capacity;
        readonly string variant;
        readonly Arena ship;
        readonly CombatReflex.Order band,keep;
        internal readonly List<Map> Log=new List<Map>();
        readonly Queue<Map> history=new Queue<Map>();
        internal int Frame,Revision=1,Head,MaxGap,Commands,Confirmed;
        internal int Last=-1,AlarmAt=-1,ResolvedAt=-1,DecisionAt=-1,AppliedAt=-1;
        internal string Reason,Mode="W",Objective="band";
        internal readonly VirtualInput Input;
        internal string Prepared {get{return Input.Prepared;}}
        internal int RecallDue=int.MaxValue;
        internal bool SimulateRecallFeedback=true;
        int originSeq,lastSent=-2000,pendingAt,alarmSeq;
        string pending,change,choice;
        bool alarm;
        int distance,radial,priorZone,priorSign,zone;
        internal VirtualFlight(string scenario,int at,int limit=128){
            if(!new[]{"confirmed","false_alarm","none","conflict"}.Contains(scenario) || limit<1)
                throw new ArgumentException("scenario");
            Input=new VirtualInput(Emit);
            variant=scenario;onset=at;capacity=limit;
            ship=new Arena(new Map{{"speed",423},{"tauMs",1437},{"width",3000},{"step",10},
                {"distance",23000},{"npcV",1450},{"radial",-1450},{"tangent",0},{"mode","W"},
                {"orbit",30000},{"radialKeep",1},{"inertia",new Map{{"brakeMs",1197},
                {"boostTenths",28125},{"boostMs",2163},{"fromMs",0},{"untilMs",0}}}});
            band=CombatReflex.Order.Parse(CombatReflex.Order.Astero(Run,"Blood Collector","WE",Duration,"band"),0);
            keep=CombatReflex.Order.Parse(CombatReflex.Order.Astero(Run,"Blood Collector","E",Duration,"keep"),0);
            Emit(0,"accepted");
        }
        void Emit(int ms,string kind,string value=null,string id=null){
            var e=new Map{{"seq",++Head},{"ms",ms},{"frame",Frame},{"rev",Revision},{"kind",kind}};
            if(value!=null)e["value"]=value;
            if(id!=null)e["eventId"]=id;
            if(history.Count==capacity)history.Dequeue();
            history.Enqueue(e);Log.Add(e);
        }
        // Separate simulated drone sensor. It can fire between movement frames.
        internal void Sensor(int ms){
            if(Reason!=null || ms<RecallDue)return;
            RecallDue=int.MaxValue;
            if(ms>=Duration){Stop(ms,"elapsed");return;}
            if(ms-Last>500){Stop(ms,"capture_gap");return;}
            if(Input.Device.Closed!=null){Stop(ms,Input.Device.Closed);return;}
            AlarmAt=ms;alarm=true;Emit(ms,"drone.alert","drone-3",Signal);
            if(Input.Recall(ms,Signal,Last)!="sent")Stop(ms,"recall_failed");
        }
        internal void Stop(int ms,string reason){
            if(Reason!=null)return;
            Input.Close(ms,reason);
            Reason=Input.Device.Closed;
            RecallDue=int.MaxValue;
            if(change!=null){Emit(ms,"revision_cancelled",change);change=null;}
            if(pending!=null){Emit(ms,"unconfirmed",pending);pending=null;}
            Emit(ms,"released",Reason);
        }
        internal void Tick(int ms){
            if(Reason!=null)return;
            if(Input.Device.Closed!=null){Stop(ms,Input.Device.Closed);return;}
            if(ms>=Duration){Stop(ms,"elapsed");return;}
            if(ms<=Last)throw new InvalidOperationException("clock");
            if(Last>=0)MaxGap=Math.Max(MaxGap,ms-Last);
            if(Last>=0 && ms-Last>500){Stop(ms,"capture_gap");return;}
            Sensor(ms);
            if(Reason!=null)return;
            Last=ms;Frame++;
            ship.Advance11(ms);
            distance=(int)Math.Round(ship.Distance);
            radial=(int)Math.Round(ship.Radial);
            zone=distance<20000?-1:distance>30000?1:0;
            int sign=Math.Sign(radial);
            if(Frame>1 && priorZone!=zone)Emit(ms,"range",zone<0?"near":zone>0?"far":"band");
            if(sign*priorSign<0)Emit(ms,"radial",sign>0?"opening":"closing");
            priorZone=zone;priorSign=sign;
            if(variant!="none" && variant!="conflict" && AlarmAt<0 && ms>=onset){
                AlarmAt=ms;alarm=true;Emit(ms,"drone.alert","drone-3",Signal);
            }
            if(alarm && ms>=(variant=="conflict"?AlarmAt:onset)+800){
                alarm=false;ResolvedAt=ms;Emit(ms,"drone.clear",variant=="conflict"?"confirmed":variant,Signal);alarmSeq=Head;
            }
            if(change!=null){
                Input.Cancel(ms);
                if(ms-AlarmAt>10000 || ms-decisionFrameMs>10000)Emit(ms,"revision_expired",change,Signal);
                else{Objective=change;Revision++;AppliedAt=ms;Emit(ms,"revision_applied",Objective,Signal);}
                change=null;
            }
            // A sent key belongs to the old revision until its simulated feedback arrives.
            if(pending!=null && ms-pendingAt>=1275){
                Mode=pending;ship.Command(Mode);pending=null;Confirmed++;
                Emit(ms,"mode_confirmed",Mode,"rev-"+originSeq);
            }
            var plan=(Objective=="keep"?keep:band).Decide(distance,radial,0,Mode);
            Log.Add(new Map{{"ms",ms},{"frame",Frame},{"rev",Revision},{"kind","sample"},
                {"distanceM",distance},{"radialMps",radial},{"speedMps",ship.Speed11},
                {"mode",Mode},{"objective",Objective},{"wanted",plan.Key},{"forecastM",plan.ForecastM}});
            if(Input.Recalling){
                if(ms-Input.RecallAt>=1000)Stop(ms,"recall_unknown");
                else if(SimulateRecallFeedback && ms-Input.RecallAt>=200)Input.Feedback(ms,Signal);
                return; // even a confirmed recall requires a fresh navigation frame
            }
            if(pending!=null)return;
            if(Prepared!=null){
                if(!Input.Commit(ms,Frame,Revision,plan.Key))return;
                pending=plan.Key;originSeq=Revision;pendingAt=lastSent=ms;
                Commands++;return;
            }
            if(Frame>=2 && plan.Key!=Mode && ms-lastSent>=1000){
                if(Input.Select(ms,Frame,Revision,plan.Key) && variant=="conflict" &&
                    plan.Key=="W" && AlarmAt<0)RecallDue=Math.Min(ms+100,(ms/200+1)*200);
            }
        }
        readonly Dictionary<int,int> issued=new Dictionary<int,int>();
        readonly Dictionary<int,int> through=new Dictionary<int,int>();
        int decisionFrameMs;
        internal string Submit(Map req,int now){
            if(Reason!=null || Input.Device.Closed!=null || now>=Duration)return "closed";
            if(req.Num("ifRevision",1,int.MaxValue)!=Revision)return "stale_revision";
            if(req.Num("targetEpoch",1,int.MaxValue)!=1)return "wrong_target";
            int frame=req.Num("basedOnFrame",1,int.MaxValue);
            int after=req.Num("after",0,int.MaxValue);
            int stamp;
            if(!issued.TryGetValue(frame,out stamp) || now-stamp>10000)return "stale_frame";
            if(ResolvedAt<0 || stamp<ResolvedAt || after<alarmSeq || after>through[frame] ||
               req.Str("eventId")!=Signal)return "unseen_signal";
            if(now-AlarmAt>10000)return "expired_signal";
            if(choice!=null)return "already_decided";
            string requested=req.Str("decision");
            if(requested!="keep" && requested!="hold")return "outside_demo";
            // Deliberately do not choose the correct answer for the pilot.
            DecisionAt=now;decisionFrameMs=stamp;choice=requested;
            Emit(now,"pilot_decision",choice,Signal);
            if(choice=="keep")change="keep";
            return change==null?"recorded":"queued";
        }
        internal Map Read(int after,int now){
            if(after<0 || after>Head)throw new ArgumentException("wrong_cursor");
            int lost=Math.Max(0,(int)history.Peek()["seq"]-after-1);
            if(Frame>0){issued[Frame]=Last;through[Frame]=Head;}
            return new Map{{"run",Run},{"state",Reason==null?Frame==0?"accepted":"running":"released"},
                {"reason",Reason},{"revision",Revision},{"objective",Objective},{"targetEpoch",1},
                {"ms",now},{"frame",Frame},{"ageMs",Frame>0?(int?)(now-Last):null},
                {"latest",Frame==0?null:new {distanceM=distance,radialMps=radial,speedMps=ship.Speed11,
                        mode=Mode,droneAlert=alarm}},
                {"after",after},{"through",Head},{"lost",lost},
                {"recall",Input.RecallId==null?"none":Input.RecallConfirmedAt>=0?"confirmed":Reason==null?"pending":"unknown"},
                {"events",history.Where(e=>(int)e["seq"]>after).ToArray()},
                {"sent",Commands},{"confirmed",Confirmed},{"maxGapMs",MaxGap},{"inputEvents",0}};
        }
        bool ConflictPassed(){
            if(Reason!="elapsed" || Input.Device.Held!=null || Input.RecallConfirmedAt<0 ||
                Mode!="E" || Commands!=Confirmed || Commands!=3 || MaxGap>400)return false;
            var selections=Log.Where(e=>Equals(e["kind"],"virtual_select") && Equals(e["value"],"W")).ToArray();
            var keys=Log.Where(e=>Equals(e["kind"],"virtual_key") && Equals(e["value"],"W")).ToArray();
            if(selections.Length!=2 || keys.Length!=1)return false;
            var old=selections[0];var fresh=selections[1];var key=keys[0];
            return old.Str("eventId")!=fresh.Str("eventId") && key.Str("eventId")==fresh.Str("eventId") &&
                Log.Any(e=>Equals(e["kind"],"click_cancelled") && e.Str("eventId")==old.Str("eventId") &&
                    (int)e["ms"]<=Input.RecallAt) &&
                Input.RecallConfirmedAt<(int)fresh["ms"] && (int)fresh["frame"]<(int)key["frame"] &&
                Log.Count(e=>Equals(e["kind"],"virtual_recall"))==1 &&
                Log.Any(e=>Equals(e["kind"],"mode_confirmed") && e.Str("eventId")=="rev-2" && e.Str("value")=="E");
        }
        internal object Score(){
            return new {run=Run,variant,alarmMs=AlarmAt,clearMs=ResolvedAt,decisionMs=DecisionAt,choice,
                correct=variant=="none"?choice==null:variant=="false_alarm"?choice=="hold":
                    choice=="keep" && AppliedAt>=0 && (variant!="conflict" || ConflictPassed()),
                recallMs=Input.RecallAt,recallConfirmedMs=Input.RecallConfirmedAt,held=Input.Device.Held,
                appliedMs=AppliedAt,frames=Frame,maxGapMs=MaxGap,sent=Commands,confirmed=Confirmed,reason=Reason,inputEvents=0};
        }
    }
}
