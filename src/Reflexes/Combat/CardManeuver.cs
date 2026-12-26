using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // Run-local identity of locked target cards. The client fills places from
    // the right and closes a gap itself, then makes another card active. So a
    // vanished card ends every identity instead of guessing who has moved.
    sealed class CardTracker
    {
        // With MWD one printed update was 2,650 m away from the previous one.
        internal const int StepM=4000,GapMs=1500;
        internal sealed class Track {
            internal int Ref;
            internal TargetCard Card;
            internal int Distance;
            internal long ReadAt;
        }
        internal Track[] Tracks {get;private set;}
        long seenAt;
        int next;
        internal CardTracker(){Tracks=new Track[0];}

        // Null cards mean an unreadable frame, not an empty target list.
        internal void Observe(TargetCard[] cards,long captured){
            var old=Tracks;
            if(cards==null || captured-seenAt>GapMs)old=new Track[0];
            if(cards==null){Tracks=old;return;}
            seenAt=captured;
            bool same=cards.Length>=old.Length && old.All(t=>{
                var c=cards[t.Card.Slot];
                return c.Distance.HasValue?Math.Abs(c.Distance.Value-t.Distance)<=StepM:captured-t.ReadAt<=GapMs;
            });
            Tracks=cards.Select(c=>{
                var t=same?old.FirstOrDefault(o=>o.Card.Slot==c.Slot):null;
                // Never name a card before its first distance is read.
                if(t==null && !c.Distance.HasValue)return null;
                var n=new Track{Ref=t==null?++next:t.Ref,Card=c,
                    Distance=c.Distance??t.Distance,ReadAt=c.Distance.HasValue?captured:t.ReadAt};
                return n;
            }).Where(t=>t!=null).ToArray();
        }
        internal object Report(){
            return Tracks.Select(t=>new {cardRef=t.Ref,slot=t.Card.Slot,active=t.Card.Active,
                distanceM=t.Card.Distance,covered=t.Card.Covered}).ToArray();
        }
    }

    // One W or E for one locked target: hold the key, left click its card. Never
    // clicks Overview, never touches a card that is not the ordered and active
    // one, and yields to the operator's mouse. One order, at most one gesture.
    sealed class CardManeuver : IManeuver
    {
        internal const int FreshMs=500,FeedbackMs=2500,LateMs=2000,OrderMs=10000,LeadMs=100,ItemToleranceM=2500;
        // Open space left of Overview, away from cards and the HUD.
        internal static readonly Point Space=new Point(1336,300);
        enum Phase { Verify, Feedback, Done }

        readonly PilotChannel pilot;
        readonly Func<long> now;
        readonly Func<bool> current;
        readonly Action<string> audit;
        readonly string key;
        readonly long expires;
        internal readonly int Card;
        internal readonly string RequestId;

        Phase phase=Phase.Verify;
        int samples,gestures;
        long lastCapture=-1,lastGood,sentAt;
        Point? cursor,left;
        bool returned;
        string modeBefore;
        int? before,after,item,captureToGesture,gestureMs;
        long? confirmedMs;

        public string Status {get;private set;}
        public string Detail {get;private set;}
        public bool Done {get{return phase==Phase.Done && !left.HasValue;}}
        public bool AwaitingFeedback {get{return phase==Phase.Feedback;}}
        public bool StopRun {get;private set;}
        public int InputMs {get;private set;}

        internal CardManeuver(PilotChannel channel,string request,int cardRef,string mode,Func<long> clock,
            Func<bool> valid,Action<string> log=null)
        {
            if(cardRef<1 || (mode!="W" && mode!="E"))throw new ArgumentException("invalid_card_order");
            pilot=channel;RequestId=request;Card=cardRef;key=mode;now=clock;current=valid;audit=log;
            lastGood=now();
            expires=lastGood+OrderMs;
            Status="verify";
        }

        // The live client stays closed until the #9 bench and a separate operator
        // decision. The trial build is never deployed and allows one E in total.
#if CARD_TRIAL
        static int trial=1;
        bool Admitted(){return pilot.Simulation || (key=="E" && Interlocked.Decrement(ref trial)==0);}
        bool Enabled {get{return pilot.Simulation || Volatile.Read(ref trial)>0;}}
#else
        bool Admitted(){return pilot.Simulation;}
        bool Enabled {get{return pilot.Simulation;}}
#endif

        public object Report(){
            return new {requestId=RequestId,cardRef=Card,status=Status,detail=Detail,done=Done,inputEnabled=Enabled,
                key,modeBefore,gestures,distanceBeforeM=before,distanceAfterM=after,selectedItemM=item,
                captureToGestureMs=captureToGesture,gestureMs,confirmedMs,cursorReturned=gestures>0?(bool?)returned:null};
        }
        public string Signature {get{return RequestId+"/"+Status+"/"+Detail+"/"+gestures+"/"+left.HasValue;}}

        string State(string status,string detail=null){
            Status=status;Detail=detail;
            return status;
        }
        string Finish(string status,string detail=null){
            phase=Phase.Done;
            if(audit!=null)audit("card maneuver ref="+Card+" end="+status+" detail="+(detail??"none")+" gestures="+gestures);
            return State(status,detail);
        }
        public void Revoke(string reason){
            left=null;
            if(phase!=Phase.Done)Finish(phase==Phase.Feedback?"unconfirmed":"revoked",reason);
        }
        // Another capture or call of the same run breaks the evidence chain.
        public bool Reacquire(){
            if(phase==Phase.Feedback)return false;
            samples=0;cursor=null;
            return true;
        }

        // point is the cursor of this very capture. Null means it is unknown.
        internal string Observe(int frame,long captured,HugePanelReader.Measurement huge,CardTracker tracker,Point? point)
        {
            InputMs=0;
            if(Done)return Status;
            if(!current() || !pilot.Current){Revoke("control");return Status;}
            long at=now();
            bool late=at-captured>FreshMs || captured<=lastCapture;
            lastCapture=Math.Max(lastCapture,captured);
            if(phase==Phase.Feedback && at-sentAt>=FeedbackMs)Finish("unconfirmed",Detail??"hud_timeout");
            if(phase==Phase.Verify && at>=expires)return Finish("expired",Status);
            if(late){
                samples=0;
                if(at-lastGood<LateMs)return phase==Phase.Verify?State("reacquire","late_frame"):Status;
                StopRun=true;
                Revoke("late_frames");
                return Status;
            }
            lastGood=at;
            bool idle=point.HasValue && cursor==point;
            cursor=point;
            if(left.HasValue){
                // A hovered card hides its neighbour behind a tooltip. Leave once,
                // and only if nobody has moved the mouse since our own gesture.
                bool ours=point==left;
                left=null;
                if(ours){
                    Leave(frame,captured);
                    if(phase==Phase.Done)return Status;
                }
            }
            if(phase==Phase.Done)return Status;

            var t=tracker.Tracks.FirstOrDefault(x=>x.Ref==Card);
            if(t==null)return Finish(phase==Phase.Feedback?"unconfirmed":"lock_lost","card_gone");
            if(t.Card.Active==false)return Finish(phase==Phase.Feedback?"unconfirmed":"other_active","other_active");
            return phase==Phase.Feedback?Feedback(captured,huge,t):Prepare(frame,captured,huge,t,idle);
        }

        string Prepare(int frame,long captured,HugePanelReader.Measurement huge,CardTracker.Track t,bool idle)
        {
            string wait=t.Card.Covered?"card_covered":t.Card.Active!=true?"active_unknown":!t.Card.Distance.HasValue?"distance_unread":
                huge.Mode==null?"mode_unread":null;
            if(wait!=null){samples=0;return State("await_card",wait);}
            // Without a change of mode the gesture could never be confirmed.
            if(huge.Mode==key)return Finish("already_in_mode");
            if(!idle){samples=0;return State("await_operator","mouse_moving");}
            if(huge.Mode!=modeBefore){modeBefore=huge.Mode;samples=0;}
            if(++samples<2)return State("verify_again");
            before=t.Card.Distance;
            long at=now();
            captureToGesture=(int)(at-captured);
            if(!Admitted())return Finish("input_closed","would_send_"+key);
            gestures++;
            phase=Phase.Feedback;
            sentAt=at;
            left=t.Card.Portrait;
            var p=t.Card.Portrait;
            string failure=Send(frame,captured,"click",new Map{
                {"operationId","card-"+Guid.NewGuid().ToString("N")},{"kind","left"},{"x",p.X},{"y",p.Y},
                {"modifier",key},{"modifierLeadMs",LeadMs},{"modifierTailMs",50},{"waitAfterMs",0},
                {"regions",new object[]{new Map{{"name","Card"},{"x",p.X-40},{"y",0},{"width",80},{"height",80}}}}});
            gestureMs=InputMs;
            sentAt=now();
            // The gesture may have reached the client. Never repeat it.
            if(failure!=null)return Finish("unconfirmed",failure);
            return State("await_hud");
        }

        string Feedback(long captured,HugePanelReader.Measurement huge,CardTracker.Track t)
        {
            // A frame from before the end of the gesture proves nothing.
            if(captured<sentAt)return State("await_hud");
            if(huge.Mode!=key)return huge.Mode!=null && huge.Mode!=modeBefore?Finish("unconfirmed","external_change"):
                State("await_hud",huge.Mode==null?"mode_unread":"mode_unchanged");
            if(huge.Issue=="hud_wrong_range")return Finish("conflict",huge.Issue);
            if(huge.Issue!=null)return State("await_hud",huge.Issue);
            // The gesture also fills Selected Item. It must be the same distance.
            item=huge.Evidence.SelectedM;
            after=t.Card.Distance;
            if(!item.HasValue || !after.HasValue)return State("await_hud","addressee_unread");
            if(Math.Abs(item.Value-after.Value)>ItemToleranceM)return State("await_hud","addressee_conflict");
            confirmedMs=captured-sentAt;
            return Finish("confirmed",modeBefore+">"+key);
        }

        void Leave(int frame,long captured){
            string failure=Send(frame,captured,"hover",new Map{{"x",Space.X},{"y",Space.Y},{"durationMs",0},{"waitAfterMs",0},
                {"regions",new object[]{new Map{{"name","Space"},{"x",Space.X-8},{"y",Space.Y-8},{"width",16},{"height",16}}}}});
            returned=failure==null;
            if(failure!=null && audit!=null)audit("card maneuver cursor stays reason="+failure);
            cursor=null;
        }

        // Null means a completed call. Every physical effect is still admitted
        // against the current order and the age of this capture.
        string Send(int frame,long captured,string tool,Map args)
        {
            args["sessionId"]=pilot.SessionId;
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
                if(tool=="click" && (!Equals(meta.Get("completedClicks"),1) || !Equals(meta.Get("releaseSucceeded"),true)))
                    return "uncertain_click";
                return null;
            }catch{
                Revoke("call_failed");
                throw;
            }finally{InputMs+=(int)(now()-start);}
        }
    }
}
