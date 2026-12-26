using System;
using System.Drawing;
using System.Linq;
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
        // Cards on the last readable frame, with or without an identity.
        internal int Count {get;private set;}
        long seenAt;
        int next;
        internal CardTracker(){Tracks=new Track[0];}

        // Null cards mean an unreadable frame, not an empty target list.
        internal void Observe(TargetCard[] cards,long captured){
            var old=Tracks;
            if(cards==null || captured-seenAt>GapMs)old=new Track[0];
            if(cards==null){Tracks=old;return;}
            seenAt=captured;Count=cards.Length;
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
    // clicks Overview, never touches another card or, without retarget, one that
    // is not active, yields to the operator's mouse. One order, one gesture at most.
    //
    // A retarget order asks for Keep on this card although Keep is already on
    // and another card may be active. The caption is then the same before and
    // after, names repeat, and a plain click moves the selection just as well.
    // So confirmation needs both halves of the gesture, from different frames:
    // the client showed the hint of E while the key was held, and this card
    // became the active one. Without either the order ends sent_unconfirmed.
    sealed class CardManeuver : IManeuver
    {
        internal const int FreshMs=500,FeedbackMs=2500,LateMs=2000,OrderMs=10000,LeadMs=100,ItemToleranceM=2500;
        // Selected Item belongs to another card that fits better by this much.
        const int NearerM=500;
        // Same card under the key. One printed update moved 2,650 m with MWD.
        const int SameM=3000;
        // Open space left of Overview, away from cards and the HUD.
        internal static readonly Point Space=new Point(1336,300);
        enum Phase { Verify, Feedback, Done }

        readonly PilotChannel pilot;
        readonly Func<long> now;
        readonly Func<bool> current;
        readonly Action<string> audit;
        readonly string key;
        readonly long expires;
        readonly bool retarget;
        internal readonly int Card;
        internal readonly string RequestId;

        Phase phase=Phase.Verify;
        int samples,gestures,proofs;
        long lastCapture=-1,lastGood,sentAt;
        Point? cursor,left;
        bool returned;
        string modeBefore;
        int? before,after,item,captureToGesture,gestureMs;
        long? confirmedMs;
        bool? activeBefore;
        int? rangeBefore;
        bool clicked,unclicked,hint;
        string refused;
        object keyToClick;

        public string Status {get;private set;}
        public string Detail {get;private set;}
        public bool Done {get{return phase==Phase.Done && !left.HasValue;}}
        public bool AwaitingFeedback {get{return phase==Phase.Feedback;}}
        public bool StopRun {get;private set;}
        public int InputMs {get;private set;}

        internal CardManeuver(PilotChannel channel,string request,int cardRef,string mode,Func<long> clock,
            Func<bool> valid,Action<string> log=null,bool again=false)
        {
            if(cardRef<1 || (mode!="W" && mode!="E") || again && mode!="E")throw new ArgumentException("invalid_card_order");
            pilot=channel;RequestId=request;Card=cardRef;key=mode;now=clock;current=valid;audit=log;retarget=again;
            lastGood=now();
            expires=lastGood+OrderMs;
            Status="verify";
        }

        public object Report(){
            return new {requestId=RequestId,cardRef=Card,status=Status,detail=Detail,done=Done,inputEnabled=pilot.Simulation,
                key,modeBefore,gestures,distanceBeforeM=before,distanceAfterM=after,selectedItemM=item,
                captureToGestureMs=captureToGesture,gestureMs,confirmedMs,cursorReturned=gestures>0?(bool?)returned:null,
                retarget=retarget?new {activeBefore,rangeBeforeKm=rangeBefore,hintSeen=hint,keyToClickMs=keyToClick,keepAtMs=KeepAt}:null};
        }
        // End of a proven Keep gesture on the clock of the captures, for
        // ChaseRule.KeepConfirmed. Null for every other order and outcome.
        internal long? KeepAt {get{return Status=="confirmed" && key=="E"?(long?)sentAt:null;}}
        // The click of a retarget is known to be complete, its effect is not.
        string Open {get{return retarget && clicked?"sent_unconfirmed":"unconfirmed";}}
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
            if(phase!=Phase.Done)Finish(phase==Phase.Feedback?Open:"revoked",reason);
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
            if(phase==Phase.Feedback && at-sentAt>=FeedbackMs)Finish(Open,Detail??"hud_timeout");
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
            if(t==null)return Finish(phase==Phase.Feedback?Open:"lock_lost","card_gone");
            if(t.Card.Active==false && !retarget)return Finish(phase==Phase.Feedback?"unconfirmed":"other_active","other_active");
            return phase==Phase.Feedback?Feedback(captured,huge,tracker,t):Prepare(frame,captured,huge,tracker,t,idle);
        }

        string Prepare(int frame,long captured,HugePanelReader.Measurement huge,CardTracker tracker,CardTracker.Track t,bool idle)
        {
            string wait=t.Card.Covered?"card_covered":!t.Card.Active.HasValue?"active_unknown":!t.Card.Distance.HasValue?"distance_unread":
                huge.Mode==null?"mode_unread":null;
            if(wait!=null){samples=0;return State("await_card",wait);}
            // Without a change of mode the gesture could never be confirmed.
            if(huge.Mode==key && !retarget)return Finish("already_in_mode");
            if(!idle){samples=0;return State("await_operator","mouse_moving");}
            if(huge.Mode!=modeBefore || t.Card.Active!=activeBefore){
                modeBefore=huge.Mode;activeBefore=t.Card.Active;rangeBefore=null;samples=0;
            }
            rangeBefore=huge.RangeKm??rangeBefore;
            if(++samples<2)return State("verify_again");
            before=t.Card.Distance;
            long at=now();
            captureToGesture=(int)(at-captured);
            // Closed until the #9 bench and a separate operator decision.
            if(!pilot.Simulation)return Finish("input_closed","would_send_"+key);
            gestures++;
            phase=Phase.Feedback;
            sentAt=at;
            left=t.Card.Portrait;
            var p=t.Card.Portrait;
            int count=tracker.Count;
            if(retarget)pilot.UnderKey(full=>Look(full,t,count));
            string failure;
            try{failure=Send(frame,captured,"click",new Map{
                {"operationId","card-"+Guid.NewGuid().ToString("N")},{"kind","left"},{"x",p.X},{"y",p.Y},
                {"modifier",key},{"modifierLeadMs",LeadMs},{"modifierTailMs",50},{"waitAfterMs",0},
                {"regions",new object[]{new Map{{"name","Card"},{"x",p.X-40},{"y",0},{"width",80},{"height",80}}}}});}
            finally{if(retarget)pilot.UnderKey(null);}
            gestureMs=InputMs;
            sentAt=now();
            // The gesture may have reached the client. Never repeat it.
            if(failure!=null)return Finish(retarget && unclicked?"not_sent":"unconfirmed",refused??failure);
            clicked=true;
            return State("await_hud");
        }

        // Runs under the key, right before the button. A dead target lets its
        // neighbour take the place meanwhile, then nothing may be clicked.
        void Look(Bitmap full,CardTracker.Track t,int count){
            hint=HugePanelReader.KeepHint(full);
            var cards=HugePanelReader.ReadCards(full);
            var c=cards==null || cards.Length!=count?null:cards[t.Card.Slot];
            refused=c==null?"cards_changed":c.Covered?"card_covered":!c.Distance.HasValue?"distance_unread":
                Math.Abs(c.Distance.Value-t.Distance)>SameM?"cards_changed":null;
            if(refused!=null)throw new InvalidOperationException(refused);
        }

        string Feedback(long captured,HugePanelReader.Measurement huge,CardTracker tracker,CardTracker.Track t)
        {
            // A frame from before the end of the gesture proves nothing.
            if(captured<sentAt)return State("await_hud");
            int proof=proofs;
            proofs=0;
            if(huge.Mode!=key)return huge.Mode!=null && huge.Mode!=modeBefore?Finish(Open,"external_change"):
                State("await_hud",huge.Mode==null?"mode_unread":"mode_unchanged");
            if(huge.Issue=="hud_wrong_range")return Finish("conflict",huge.Issue);
            if(huge.Issue!=null)return State("await_hud",huge.Issue);
            if(retarget && t.Card.Active!=true)return State("await_hud",t.Card.Active==false?"card_not_active":"active_unknown");
            // The gesture also fills Selected Item. It must be the same distance.
            item=huge.Evidence.SelectedM;
            after=t.Card.Distance;
            if(!item.HasValue || !after.HasValue)return State("await_hud","addressee_unread");
            if(Math.Abs(item.Value-after.Value)>ItemToleranceM ||
                retarget && tracker.Tracks.Any(o=>o!=t && o.Card.Distance.HasValue &&
                    Math.Abs(item.Value-o.Card.Distance.Value)+NearerM<Math.Abs(item.Value-after.Value)))
                return State("await_hud","addressee_conflict");
            // While a key is held the caption already names the maneuver. One
            // frame may still show that hint, two in a row show the course.
            if((proofs=proof+1)<2)return State("await_hud","confirm_again");
            // A new caption proves the order by itself. The same one does not.
            if(retarget && modeBefore==key && (!rangeBefore.HasValue || rangeBefore==huge.RangeKm)){
                if(!hint)return Finish(Open,"key_unproven");
                if(activeBefore!=false)return Finish(Open,"nothing_changed");
            }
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
                if(tool=="click"){
                    unclicked=Equals(meta.Get("buttonEvents"),0) || Equals(meta.Get("inputEvents"),0);
                    keyToClick=meta.Get("modifierLeadActualMs");
                }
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

    static partial class HugePanelReader
    {
        // While E is held the caption reads "Keep at Range / Click target". Both
        // parts of that heading come from the calibrated "Keeping at Range".
        // On 917 recorded frames all 5 hints scored .94 and more, others .63.
        sealed class HintLabels {
            internal readonly Field keep,atRange;
            internal HintLabels(){
                using(var b=new Bitmap(FileName("motion/N120","hud"))){
                    var r=new Raster(b);
                    keep=new Field(r,127,38,50,28);
                    atRange=new Field(r,228,38,98,28);
                }
            }
        }
        static readonly Lazy<HintLabels> hint=new Lazy<HintLabels>(()=>new HintLabels());
        // False also means unreadable. Only a seen hint proves anything.
        internal static bool KeepHint(Bitmap full){
            if(!Ready || full.Width!=1920 || full.Height!=1008)return false;
            using(var part=full.Clone(new Rectangle(ShipArea.X+150,ShipArea.Y+54,190,38),full.PixelFormat)){
                var b=new Raster(part);
                return hint.Value.keep.Near(b,9,4,4,2,.88) && hint.Value.atRange.Near(b,80,4,4,2,.88);
            }
        }
    }
}
