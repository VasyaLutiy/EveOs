#if REFLEX_SHOW || REFLEX_PILOT
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // The hands of the ambush (#141): quick looks at the table while nobody is
    // locked, one click on a row, one on a card. Everything else is the flight
    // by the blueprint, with its guard, its limits and its report.
    sealed partial class BlueprintFlight
    {
        // From the start of one quick look to the next, as WakeWatch hunts.
        const int GlanceMs=120;
        // The shield, the crowd and the ship are read at this pace meanwhile.
        const int WatchMs=1000;
        // Overview on a picture of its own, without the session. Null: no ambush here.
        internal Func<Bitmap> Glance {get;set;}
        // What the status tells of it, and a word for the pilot who sleeps.
        internal volatile object Lurking;
        internal Action<string> Wake {get;set;}
        Ambush ambush;
        long lookedAt=-1;
        int? cardsBefore;
        bool firing;
        // Why the last full picture forbids any input, null when it does not.
        string calm;
        // On duty (#156): who was seen to arrive. The run then ends as soon as nobody
        // of them can be locked, and the ship goes back to the pilot.
        internal double[][] Arrivals {get{return arrivals;}set{arrivals=value;Lay();}}
        double[][] arrivals;
        // Whether the operator's hand is at rest with the mouse here, see BlueprintDuty.
        internal Func<Point,string> Rested {get;set;}
        // It ended by the operator's hand before anybody was clicked: nothing is lost.
        internal bool Spared {get;private set;}
        internal string Vacant {get;private set;}
        bool Leave(){
            if(arrivals==null || !Report.Began || ambush.Vacant==null)return false;
            Vacant=ambush.Vacant;
            return true;
        }
        // The lock may still come, the click for it is out.
        internal bool Locking {get{return ambush!=null && ambush.Now==Ambush.Phase.Locking;}}
        internal DutyArrival[] Arrived(){
            return ambush==null || arrivals==null?new DutyArrival[0]:ambush.Arrived().Select(a=>new DutyArrival{Name=a.Key,Inside=a.Value[0],Spent=a.Value[1]}).ToArray();
        }
        internal OwnShip Vessel {set{vessel=value;}}
        bool Watching {get{return ambush!=null && ambush.Now==Ambush.Phase.Watch;}}

        void Lay(){
            activeFrames.Clear();
            ambush=plan.Ambush==null?null:new Ambush(plan,AttackProfile.Current,Arrivals);
            lookedAt=-1;cardsBefore=null;calm="still";firing=false;
        }
        static PilotRow[] Table(Bitmap panel){string lost;bool more;return Table(panel,out lost,out more);}
        static PilotRow[] Table(Bitmap panel,out string lost,out bool more){
            HugeOverview.Header layout;
            var rows=HugePanelReader.PilotRows(panel,out layout,out lost);
            more=rows!=null && layout.More;
#if BLUEPRINT_TESTS
            if(Rows!=null && rows!=null)Rows(rows);
#endif
            return rows;
        }
#if BLUEPRINT_TESTS
        // The simulator has no pictures of every speed.
        internal static Action<PilotRow[]> Rows {get;set;}
        // Nor captions with the type of a pilot's ship.
        internal static Action<ChaseRule.Observation> Judged {get;set;}
#endif
        void Watched(Bitmap panel,long at){
            string lost;
            bool more;
            var rows=Table(panel,out lost,out more);
            ambush.Observe(rows,at,lost,more);
        }
        // Between two full pictures. True when the loop has nothing else to do.
        bool Lurk(long at){
            if(!Watching || !Report.Began || order!=null || lookedAt<0 || at-lookedAt>=WatchMs)return false;
            bool seen=false;
            string blind=Blind();
            long when=clock.ElapsedMilliseconds;
            if(blind==null)try{
                using(var panel=Glance()){Watched(panel,when);seen=true;}
            }catch(InvalidOperationException){blind="capture_failed";}
            // The guard has seen that key as well and ends it.
            catch(OperationCanceledException){blind="capture_failed";}
            if(!seen)ambush.Observe(null,when);
            if(ambush.Aim(blind??calm,when)!=null)Strike();
            Told();
            halted.WaitOne((int)Math.Max(0,GlanceMs-(clock.ElapsedMilliseconds-at)));
            return true;
        }
        // Overview stops sorting under the mouse, and a tooltip may cover a row.
        string Blind(){
            var place=rest;
            return place==null || Session.OverviewTable.Contains(place.X,place.Y)?"cursor_over_table":null;
        }
        // The operator's hand while nobody is there only pauses the ambush (#154).
        // It may be long, and they use the mouse meanwhile. The right to press is
        // given back for that time, so nothing can begin, and is asked for anew.
        internal const int RestMs=5000;
        // Why it rests, null when it does not. Until the first picture after it.
        internal volatile string Paused;
        // Then the hand ends the run for good. bound: a gesture may be under way.
        // lasting: this run has clicked somebody or pressed a key for the pilot.
        // Under the gate, so either the hand comes first and nothing begins, or
        // the gesture does and the hand is final.
        bool bound,lasting;
        bool Bind(){if(ambush==null)return true;lock(gate){if(Why!=null)return false;bound=true;return true;}}
        // The gesture is over. Cut short, it stays bound.
        void Unbind(bool lasts){lock(gate){lasting|=lasts;if(Why==null && channel.Current)bound=false;}}
        // A key for the pilot. What it did may last, then the hand is final.
        internal void Own(Action gesture){
            if(!Bind())throw new InvalidOperationException("order_revoked");
            long before=owner.Effects;
            try{gesture();}finally{Unbind(owner.Effects!=before);}
        }
        bool Pauses(string end){
            if(ambush==null || !Piloted || !Report.Began && arrivals==null || !AmbushWords.Hand(end) || Quit!=null || owner.Mode!=ControlMode.Paused)return false;
            // The session has noticed it first, and it was more than the hand.
            if(channel.LostControl && !channel.FocusPaused)return false;
            lock(gate)return !bound && !lasting;
        }
        void Break(string why){
            bool first=Paused==null;
            object seen=Front==null?null:Front.Describe();
            Paused=why;
            Latest=null;channel=null;rest=null;front=null;
            // Whoever was there is judged anew: tracks, reasons, cards, captions.
            state=new RuleTable.State();stays=0;orderWhy=orderTry=null;
            Blank();Lay();
            lock(gate){halt=null;halted.Reset();}
            Lurking=new {state="paused",code=why,reason=AmbushWords.Paused(why),needs=AmbushWords.Needs};
            files.Line(new {type="pause",utc=ChaseWriter.Stamp(DateTime.UtcNow),reason=why,foreground=seen});
            // The hand came back before a single picture: the same pause goes on.
            if(!first)return;
            string text="Засада на паузе: "+AmbushWords.Paused(why)+".";
            say(Stamp()+"  "+text);
            Report.Step(clock.ElapsedMilliseconds,text);
            if(Wake!=null)Wake(text+" "+AmbushWords.Resting);
            sound(false);
        }
        // Null when it may go on. The limit of the run counts on meanwhile.
        string Rest(){
            while(true){
                string end=Settle(Interlocked.Read(ref beganAt)+LimitMs,RestMs);
                // The guard may tell of the same hand a moment later.
                if(end!=null && AmbushWords.Hand(end) && Quit==null){lock(gate){halt=null;halted.Reset();}continue;}
                if(end=="panic")Halt(end);
                return end=="waited_too_long"?"time_over":end;
            }
        }
        void Resume(){
            // Only for the words of the status, nobody is clicked on this picture.
            ambush.Aim(calm,lookedAt);
            Lurking=ambush.Report(firing);
            Paused=null;
            string text="Пауза кончилась, засада смотрит заново.";
            say(Stamp()+"  "+text);
            Report.Step(clock.ElapsedMilliseconds,text);
            files.Line(new {type="resume",utc=ChaseWriter.Stamp(DateTime.UtcNow)});
            sound(true);
        }
#if BLUEPRINT_TESTS
        internal static Action Striking {get;set;}
#endif
        // From here on the hand of the operator is final, also before the click.
        void Strike(){
            if(!Bind())return;
            bool clicked=false;
#if BLUEPRINT_TESTS
            if(Striking!=null)Striking();
#endif
            try{clicked=Attack();}finally{Unbind(clicked);}
        }
        // The quick look only tells that it is time. The row, the cards and the
        // click belong to one fresh frame of the session.
        bool Attack(){
            using(var s=new Shot()){
                if(!Capture(s,false)){ambush.Aim("capture_failed",clock.ElapsedMilliseconds);return Unclicked();}
                Watched(s.Panel,s.At);
                // The ship may be gone since the last full picture.
                var prey=ambush.Aim(Blind()??(vessel.Look(s.Ship)?null:"ship_unseen")??calm,s.At);
                var now=HugePanelReader.ReadCardArea(s.Cards);
                if(prey==null || !ambush.Room(now,cardsBefore))return Unclicked();
                if(clock.ElapsedMilliseconds-s.At>CardManeuver.FreshMs){ambush.Aim("late_frame",s.At);return Unclicked();}
                // The distance was read right there, so nothing covers this place.
                var at=new Point(ChaseSight.PanelArea.X+62,prey.Row.Contact.Row);
                string refused=null;
                bool sent=false,clicked=false;
                sent=Hands(()=>{
                    channel.UnderKey(full=>{
                        refused=Moved(full,prey,ambush.Now==Ambush.Phase.Locking);
                        if(refused!=null)throw new InvalidOperationException(refused);
                    });
                    try{clicked=Send(s,"shortcut",new Map{{"command","lock_target"},{"x",at.X},{"y",at.Y},{"modifierLeadMs",50}},at,ref refused);}
                    finally{channel.UnderKey(null);}
                },at);
                if(sent)Gestures++;
                unclicked=null;
                if(clicked)ambush.Clicked(prey,now.Length,lastAt);
                else ambush.Missed(prey,refused,lastAt);
                files.Line(new {type="strike",n=Keep(s),utc=ChaseWriter.Stamp(s.Utc),x=at.X,y=at.Y,cards=now.Length,clicked,refused,ms=clock.ElapsedMilliseconds-s.At});
                return clicked;
            }
        }
        // The quick look saw the time, the picture of the click did not agree. Each
        // reason once, until a gesture was begun.
        string unclicked;
        bool Unclicked(){
            string why=ambush.Waits;
            if(why==null || why==unclicked)return false;
            unclicked=why;
            string text="Клик по строке не сделан: "+AmbushWords.Wait(why);
            Report.Step(clock.ElapsedMilliseconds,text);
            files.Line(new {type="unclicked",utc=ChaseWriter.Stamp(DateTime.UtcNow),reason=why});
            return false;
        }
        // Under the key, right before the button. The table may be sorted anew
        // since the frame. Only a sign against it stops the click: the mouse is
        // over the row by now, and what that changes is no news.
        // again: a lock that has begun meanwhile must not be touched.
        static string Moved(Bitmap full,PilotTracks.Pilot prey,bool again){
            PilotRow[] rows;
            using(var panel=full.Clone(ChaseSight.PanelArea,full.PixelFormat)){
                // Another window may stand under his table. A click there would be on
                // somebody else, so here not seeing is a sign as well (#184).
                if(!HugePanelReader.Holds(panel,prey.Row.Top,prey.Row.Contact.Row))return "row_covered";
                rows=Table(panel);
            }
            if(rows==null)return null;
            var same=rows.OrderByDescending(r=>HugePanelReader.NameAlike(r.Name,prey.Row.Name)).FirstOrDefault(r=>HugePanelReader.NameAlike(r.Name,prey.Row.Name)>=PilotTracks.SameName);
            if(same!=null)return Math.Abs(same.Contact.Row-prey.Row.Contact.Row)>3?"row_changed":again && same.Lock!=OurLock.None?"lock_began":null;
            return rows.Any(r=>Math.Abs(r.Contact.Row-prey.Row.Contact.Row)<=3)?"row_changed":null;
        }
        // True when the button went down. What it did is told by later pictures.
        bool Send(Shot s,string tool,Map args,Point at,ref string refused){
            args["sessionId"]=channel.SessionId;args["sourceFrameId"]=s.Frame;args["waitAfterMs"]=0;
            args["operationId"]="ambush-"+Guid.NewGuid().ToString("N");
            var area=Rectangle.Intersect(new Rectangle(at.X-20,at.Y-20,40,40),new Rectangle(0,0,1920,1008));
            args["regions"]=new object[]{new Map{{"name","Spot"},{"x",area.X},{"y",area.Y},{"width",area.Width},{"height",area.Height}}};
            Map reply;
            channel.CombatSource(checked((int)s.At),()=>clock.ElapsedMilliseconds);
            try{reply=Reply(channel.Call(tool,args));}
            finally{channel.CombatSource(0,null);}
            string reason=reply.Get("reason") as string;
            if(Operator(reason))Halt("operator_mouse");
            refused=refused??reason;
            return !Equals(reply.Get("buttonEvents"),0) && !Equals(reply.Get("inputEvents"),0);
        }
        // A full picture: the shield and the crowd were judged, now the cards.
        // The rules see only the card of the one the ambush has locked.
        ChaseRule.Observation Ambushed(Shot shot,BlueprintSight.Look look){
            var seen=shot.Read.Seen;
            lookedAt=shot.At;
            Watched(shot.Panel,shot.At);
            ambush.See(seen.Cards,shot.At);
            cardsBefore=seen.Cards==null?(int?)null:seen.Cards.Length;
            look.Released=ambush.Released;
            bool? on;
            firing=look.On.TryGetValue(Blueprint.Module.Weapon,out on) && on==true;
            return new ChaseRule.Observation{At=seen.At,Rows=seen.Rows,Cards=ambush.Shown(),Mode=seen.Mode,Caption=seen.Caption,Stopping=seen.Stopping,
                RangeM=seen.RangeM,OwnMps=seen.OwnMps,MwdOn=seen.MwdOn};
        }
        // Right before the key of a module that works on the target.
        void Aimed(Bitmap full){
            using(var part=full.Clone(HugePanelReader.CardArea,full.PixelFormat)){
                string no=ambush.Holds(HugePanelReader.ReadCardArea(part),()=>Seated(full),clock.ElapsedMilliseconds);
                if(no!=null)throw new InvalidOperationException(no);
            }
        }
        static PilotRow[] Seated(Bitmap full){
            using(var panel=full.Clone(ChaseSight.PanelArea,full.PixelFormat))return Table(panel);
        }
        // He is out of warp and the client locks him not yet (#160).
        void Again(Shot shot){if(calm==null && order==null && ambush.Again(shot.At))Strike();}
        // Another card is active, so the client would fire at somebody else.
        void Pick(Shot shot){
            var card=ambush.Pick(shot.At);
            if(card==null || order!=null || calm!=null || clock.ElapsedMilliseconds-shot.At>CardManeuver.FreshMs)return;
            var at=card.Portrait;
            bool clicked=false;
            bool sent=Hands(()=>{
                string refused=null;
                clicked=Send(shot,"click",new Map{{"kind","left"},{"moveAway",false},{"x",at.X},{"y",at.Y}},at,ref refused);
            },at);
            if(sent)Gestures++;
            if(clicked)ambush.Picked(lastAt);
        }
        // A first frame or a resume can delay Told until a later frame.
        readonly Dictionary<Ambush.Step,Moment> activeFrames=new Dictionary<Ambush.Step,Moment>();
        void RememberActive(Moment m){
            if(ambush==null || Wake==null || ambush.Steps.Count==0)return;
            foreach(var s in ambush.Steps)if(s.What=="active" && s.At==m.At)activeFrames[s]=m;
        }
        // Every step once, with its own time: for the pilot, the log and the report.
        void Told(){
            if(ambush==null)return;
            while(ambush.Steps.Count>0){
                var s=ambush.Steps.Dequeue();
                string text=AmbushWords.Say(s);
                say(Stamp(s.At)+"  "+text);
                Report.Step(s.At,text);
                files.Line(new {type="ambush",utc=ChaseWriter.Stamp(DateTime.UtcNow.AddMilliseconds(s.At-clock.ElapsedMilliseconds)),step=s.What,pilot=s.Pilot,colour=s.Colour,distanceM=s.DistanceM,detail=s.Detail});
                // On duty the end of it is told when the ship goes back.
                if(Wake!=null && s.What=="active"){
                    Moment frame;
                    Wake(AmbushWords.Say(s,false)+(activeFrames.TryGetValue(s,out frame)?frame.Brief(BlueprintName,Now):" Кадр не прочитан. blueprint="+BlueprintName));
                    activeFrames.Remove(s);
                }else if(Wake!=null && arrivals==null && (s.What=="lost" || s.What=="no_card"))Wake(text);
            }
            Lurking=ambush.Report(firing);
        }
    }
}
#endif
