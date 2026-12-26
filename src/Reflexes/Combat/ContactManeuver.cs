using System;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // What a tracking run needs from any order it carries.
    interface IManeuver
    {
        string Detail {get;}
        bool Done {get;}
        // A sent gesture owns the run until its own feedback deadline.
        bool AwaitingFeedback {get;}
        bool StopRun {get;}
        int InputMs {get;}
        string Signature {get;}
        object Report();
        void Revoke(string reason);
        bool Reacquire();
    }

    // One W or E on Huge for one run-local contact, by explicit model order.
    // The contact is a track, never a name or a row. No module commands, so
    // charge and MWD are neither required nor substituted. Every order ends
    // in one terminal status and never repeats a key.
    sealed class ContactManeuver : IManeuver
    {
        internal const int FreshMs=500,SelectionMs=2000,FeedbackMs=2000,LateMs=2000,OrderMs=10000,Attempts=3;
        const int TypeX=1608,ItemToleranceM=2500;
        enum Phase { Verify, Selected, Feedback, Holding, Done }

        readonly PilotChannel pilot;
        readonly Func<long> now;
        readonly Func<bool> current;
        readonly Action<string> audit;
        readonly CombatReflex.Order band;
        readonly long expires;
        internal readonly int Contact;
        internal readonly string RequestId;

        Phase phase=Phase.Verify;
        int samples,clicks,keys,clickedRow;
        long lastCapture=-1,lastGood,inputReturned=-1,clickAt,sentAt;
        string plan,planMode,key,modeBefore,requiredKey;
        int? distanceBefore,distanceAfter;
        long distanceAfterAt;
        int? captureToClick,captureToKey,keyCall;

        internal string Status {get;private set;}
        public string Detail {get;private set;}
        public bool Done {get{return phase==Phase.Done;}}
        // A sent key owns the contact until its own feedback deadline.
        public bool AwaitingFeedback {get{return phase==Phase.Feedback;}}
        // Only a sustained loss of fresh frames ends the whole run.
        public bool StopRun {get;private set;}
        // Duration of the last gesture, including the capture made by the tool.
        public int InputMs {get;private set;}

        internal ContactManeuver(PilotChannel channel,string request,int contactRef,Func<long> clock,
            Func<bool> valid,Action<string> log=null)
        {
            if(contactRef<1)throw new ArgumentException("invalid_contact");
            pilot=channel;RequestId=request;Contact=contactRef;now=clock;current=valid;audit=log;
            band=CombatReflex.Order.Parse(CombatReflex.Order.Astero("contact",TargetSelector.Target,"WE",OrderMs,"band"),0);
            lastGood=now();
            expires=lastGood+OrderMs;
            Status="verify";
        }

        public object Report(){
            return new {requestId=RequestId,contactRef=Contact,status=Status,detail=Detail,done=Done,
                inputEnabled=pilot.Simulation,key,modeBefore,clicks,keys,requiredKey,
                distanceBeforeM=distanceBefore,distanceAfterM=distanceAfter,
                distanceAfterMs=distanceAfter.HasValue && keys>0?(long?)(distanceAfterAt-sentAt):null,
                captureToClickMs=captureToClick,captureToKeyMs=captureToKey,keyCallMs=keyCall};
        }
        public string Signature {get{return RequestId+"/"+Status+"/"+Detail+"/"+clicks+"/"+keys+"/"+requiredKey;}}

        string State(string status,string detail=null){
            Status=status;Detail=detail;
            return status;
        }
        string Finish(string status,string detail=null){
            phase=Phase.Done;
            if(audit!=null)audit("contact maneuver ref="+Contact+" end="+status+" detail="+(detail??"none")+
                " clicks="+clicks+" keys="+keys);
            return State(status,detail);
        }
        public void Revoke(string reason){
            if(Done)return;
            Finish(phase==Phase.Feedback?"unconfirmed":phase==Phase.Holding?"released":"revoked",reason);
        }
        // Forget the click and its samples. A pending key can never outlive this.
        void Drop(){
            if(phase==Phase.Selected)phase=Phase.Verify;
            samples=0;
            plan=planMode=null;
        }
        // Another gesture or capture in the same run breaks the evidence chain.
        public bool Reacquire(){
            if(phase==Phase.Feedback)return false;
            Drop();
            lastCapture=-1;inputReturned=now();
            return true;
        }

        internal string Observe(int frame,long captured,HugePanelReader.Measurement huge,TargetSelector.Decision d)
        {
            InputMs=0;
            if(Done)return Status;
            if(!current() || !pilot.Current){Revoke("control");return Status;}
            long at=now();
            // Neither a late frame nor a lost panel extends this deadline.
            if(phase==Phase.Feedback && at-sentAt>=FeedbackMs)return Finish("unconfirmed","hud_timeout");
            if((phase==Phase.Verify || phase==Phase.Selected) && at>=expires)return Finish("expired",Status);

            long reference=Math.Max(lastCapture,inputReturned);
            bool late=d.Reason=="invalid_capture" || at-captured>FreshMs || captured<=lastCapture ||
                (reference>=0 && captured-reference>FreshMs);
            lastCapture=Math.Max(lastCapture,captured);
            if(late){
                if(phase!=Phase.Feedback)Drop();
                if(at-lastGood>=LateMs){
                    StopRun=true;
                    // An already observed change of mode stays in the report.
                    return Finish(phase==Phase.Feedback?"unconfirmed":phase==Phase.Holding?"released":"late_frames","late_frames");
                }
                return State(phase==Phase.Feedback?"await_hud":phase==Phase.Holding?"confirmed":"reacquire","late_frame");
            }
            lastGood=at;

            var c=d.Candidates.FirstOrDefault(x=>x.Ref==Contact);
            if(c==null){
                string why=huge.Contacts==null?"layout":
                    d.Candidates.Any(x=>x.Confidence=="ambiguous")?"ambiguous":d.Reason=="incomplete_threat"?d.Reason:"not_tracked";
                return Finish(phase==Phase.Feedback?"unconfirmed":"contact_lost",why);
            }
            if(c.Confidence!="confirmed"){
                Drop();
                return State("await_contact",c.Confidence);
            }
            int? distance=c.Contact.Distance;
            if(phase==Phase.Feedback)return Feedback(captured,huge,d,distance);
            if(phase==Phase.Holding)return Hold(captured,huge,c.Contact,at);
            return Prepare(frame,captured,huge,d,c,at);
        }

        string Prepare(int frame,long captured,HugePanelReader.Measurement huge,TargetSelector.Decision d,
            TargetSelector.Candidate c,long at)
        {
            string mode=huge.Mode;
            if(mode==null || huge.Issue!=null){
                Drop();
                return State("await_mode",huge.Issue??"mode_unknown");
            }
            // A bracket missing for one frame is a gap, not evidence of peace.
            if(c.State<IncomingAggression.Locked){
                Drop();
                return State("not_hostile");
            }
            if(phase==Phase.Selected && at-clickAt>=SelectionMs){
                Drop();
                return State("reacquire","selection_expired");
            }
            int? distance=c.Contact.Distance,radial=c.Contact.Radial;
            string gap=c.Held?"bracket_gap":!distance.HasValue?"await_distance":!radial.HasValue?"await_radial":null;
            if(gap!=null){
                samples=0;
                return State(gap);
            }
            // The inherited course may belong to another contact. Never let it
            // bias the choice, and never count it as control of this one.
            string wanted=band.Decide(distance.Value,radial.Value,(int)(at-captured),"Q").Key;
            if(phase==Phase.Selected && (wanted!=key || mode!=modeBefore)){
                Drop();
                return State("reacquire","maneuver_changed");
            }
            if(wanted!=plan || mode!=planMode){
                samples=0;
                plan=wanted;planMode=mode;
            }
            if(phase==Phase.Selected){
                if(d.SelectedRef!=Contact){
                    samples=0;
                    return State("await_selection",d.SelectedRef.HasValue?"other_contact":null);
                }
                int? item=huge.Evidence.SelectedM;
                if(item.HasValue && Math.Abs(item.Value-distance.Value)>ItemToleranceM){
                    samples=0;
                    return State("await_selection","item_conflict");
                }
                if(c.Contact.Row!=clickedRow){
                    clickedRow=c.Contact.Row;
                    samples=0;
                    return State("selection_recheck","row_moved");
                }
            }
            if(++samples<2)return State("verify_again");
            if(wanted==mode)return Finish("inherited_mode_unverified");
            if(phase==Phase.Verify){
                if(!MissionStage.TypeCell(TypeX,c.Contact.Row))return Finish("row_out_of_reach");
                if(clicks>=Attempts)return Finish("attempts_exhausted",Detail);
            }
            if(!pilot.Simulation){
                // Closed until the #9 bench and a separate operator decision.
                key=wanted;modeBefore=mode;distanceBefore=distance;
                captureToClick=(int)(now()-captured);
                return Finish("input_closed","would_select_"+wanted);
            }
            return phase==Phase.Verify?Click(frame,captured,c.Contact.Row,wanted,mode):
                Press(frame,captured,distance.Value);
        }

        string Click(int frame,long captured,int row,string wanted,string mode)
        {
            long at=now();
            if(at-captured>FreshMs){Drop();return State("reacquire","late_frame");}
            clicks++;
            clickAt=at;
            captureToClick=(int)(at-captured);
            string failure=Send(frame,captured,"click",new Map{
                {"kind","left"},{"x",TypeX},{"y",row},{"moveAway",false},{"waitAfterMs",0},
                {"regions",new object[]{new Map{{"name","Type"},{"x",1570},{"y",row-8},{"width",76},{"height",16}}}}});
            if(failure!=null)return Finish("rejected",failure);
            key=wanted;modeBefore=mode;clickedRow=row;
            phase=Phase.Selected;
            samples=0;
            return State("selecting");
        }

        string Press(int frame,long captured,int distance)
        {
            long at=now();
            if(at-captured>FreshMs){Drop();return State("reacquire","late_frame");}
            keys++;
            phase=Phase.Feedback;
            sentAt=at;
            distanceBefore=distance;
            captureToKey=(int)(at-captured);
            string failure=Send(frame,captured,"shortcut",new Map{
                {"command",key=="W"?"orbit":"keep_at_range"},{"waitAfterMs",0}});
            keyCall=InputMs;
            // The key may have reached the client. Never retry it.
            if(failure!=null)return Finish("unconfirmed",failure);
            return State("await_hud");
        }

        string Feedback(long captured,HugePanelReader.Measurement huge,TargetSelector.Decision d,int? distance)
        {
            if(d.SelectedRef.HasValue && d.SelectedRef!=Contact)return Finish("unconfirmed","selection_changed");
            if(!d.SelectedRef.HasValue)return State("await_hud","selection_unread");
            if(huge.Mode==key){
                if(huge.Issue=="hud_wrong_range")return Finish("conflict",huge.Issue);
                if(huge.Issue!=null)return State("await_hud",huge.Issue);
                Measure(captured,distance);
                phase=Phase.Holding;
                if(audit!=null)audit("contact maneuver ref="+Contact+" confirmed="+modeBefore+">"+key);
                return State("confirmed");
            }
            if(huge.Mode!=null && huge.Mode!=modeBefore)return Finish("unconfirmed","external_change");
            return State("await_hud",huge.Issue);
        }

        // The addressee is known by our own observed change of mode, until the
        // mode changes. Further maneuvers need another order from the model.
        string Hold(long captured,HugePanelReader.Measurement huge,OverviewContact c,long at)
        {
            if(huge.Mode!=null && huge.Mode!=key)return Finish("released","external_change");
            Measure(captured,c.Distance);
            requiredKey=null;
            if(huge.Mode==key && huge.Issue==null && c.Distance.HasValue && c.Radial.HasValue){
                string wanted=band.Decide(c.Distance.Value,c.Radial.Value,(int)(at-captured),key).Key;
                if(wanted!=key)requiredKey=wanted;
            }
            return State("confirmed");
        }
        void Measure(long captured,int? distance){
            if(!distance.HasValue)return;
            distanceAfter=distance;distanceAfterAt=captured;
        }

        // Null means a completed call. The physical effects are still admitted
        // one by one against the age of this capture and the current order.
        string Send(int frame,long captured,string tool,Map args)
        {
            args["sessionId"]=pilot.SessionId;
            args["operationId"]="contact-"+Guid.NewGuid().ToString("N");
            args["sourceFrameId"]=frame;
            long start=now();
            try{
                object result;
                try{
                    pilot.CombatSource(checked((int)captured),now);
                    result=pilot.Call(tool,args);
                }finally{pilot.CombatSource(0,null);}
                var response=Json.Parse(Json.Encode(result)).AsMap();
                var meta=Json.Parse((string)response.Items("content",64)[0].AsMap()["text"]).AsMap();
                if(!Equals(response.Get("isError"),false))return meta.Str("reason","rejected");
                if(!Equals(meta.Get("inputCompleted"),true))return "uncertain";
                if(tool=="click" && (!Equals(meta.Get("sourceFrameId"),frame) ||
                    !Equals(meta.Get("completedClicks"),1) || !Equals(meta.Get("releaseSucceeded"),true)))return "uncertain_click";
                if(tool=="shortcut" && !Equals(meta.Get("command"),args["command"]))return "uncertain";
                return null;
            }catch{
                Finish("unconfirmed","call_failed");
                throw;
            }finally{
                inputReturned=now();
                InputMs=(int)(inputReturned-start);
            }
        }
    }
}
