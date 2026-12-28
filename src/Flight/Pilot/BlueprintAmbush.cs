#if REFLEX_SHOW || REFLEX_PILOT
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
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
        bool Watching {get{return ambush!=null && ambush.Now==Ambush.Phase.Watch;}}

        void Lay(){
            ambush=plan.Ambush==null?null:new Ambush(plan,AttackProfile.Current);
            lookedAt=-1;cardsBefore=null;calm="still";firing=false;
        }
        static PilotRow[] Table(Bitmap panel){
            HugeOverview.Header layout;
            return HugePanelReader.PilotRows(panel,out layout);
        }
        // Between two full pictures. True when the loop has nothing else to do.
        bool Lurk(long at){
            if(!Watching || !Report.Began || order!=null || lookedAt<0 || at-lookedAt>=WatchMs)return false;
            PilotRow[] rows=null;
            string blind=Blind();
            long when=clock.ElapsedMilliseconds;
            if(blind==null)try{
                using(var panel=Glance()){rows=Table(panel);}
            }catch(InvalidOperationException){blind="capture_failed";}
            // The guard has seen that key as well and ends it.
            catch(OperationCanceledException){blind="capture_failed";}
            ambush.Observe(rows,when);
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
        // The quick look only tells that it is time. The row, the cards and the
        // click belong to one fresh frame of the session.
        void Strike(){
            using(var s=new Shot()){
                if(!Capture(s,false)){ambush.Aim("capture_failed",clock.ElapsedMilliseconds);return;}
                ambush.Observe(Table(s.Panel),s.At);
                var prey=ambush.Aim(Blind()??calm,s.At);
                var now=HugePanelReader.ReadCardArea(s.Cards);
                if(prey==null || !ambush.Room(now,cardsBefore))return;
                if(clock.ElapsedMilliseconds-s.At>CardManeuver.FreshMs){ambush.Aim("late_frame",s.At);return;}
                // The distance was read right there, so nothing covers this place.
                var at=new Point(ChaseSight.PanelArea.X+62,prey.Row.Contact.Row);
                string refused=null;
                bool sent=false,clicked=false;
                sent=Hands(()=>{
                    channel.UnderKey(full=>{
                        refused=Moved(full,prey);
                        if(refused!=null)throw new InvalidOperationException(refused);
                    });
                    try{clicked=Send(s,"shortcut",new Map{{"command","lock_target"},{"x",at.X},{"y",at.Y},{"modifierLeadMs",50}},at,ref refused);}
                    finally{channel.UnderKey(null);}
                    // Left there, the mouse would hide the table from the next look.
                    if(!clicked)Aside(ref refused);
                },at);
                if(sent)Gestures++;
                if(clicked)ambush.Clicked(prey,now.Length,lastAt);
                else ambush.Missed(prey,refused,lastAt);
                files.Line(new {type="strike",n=Keep(s),utc=ChaseWriter.Stamp(s.Utc),x=at.X,y=at.Y,cards=now.Length,clicked,refused,ms=clock.ElapsedMilliseconds-s.At});
            }
        }
        // Under the key, right before the button. The table may be sorted anew
        // since the frame. Only a sign against it stops the click: the mouse is
        // over the row by now, and what that changes is no news.
        static string Moved(Bitmap full,PilotTracks.Pilot prey){
            using(var panel=full.Clone(ChaseSight.PanelArea,full.PixelFormat)){
                var rows=Table(panel);
                if(rows==null)return null;
                var same=rows.OrderByDescending(r=>HugePanelReader.NameAlike(r.Name,prey.Row.Name)).FirstOrDefault(r=>HugePanelReader.NameAlike(r.Name,prey.Row.Name)>=PilotTracks.SameName);
                if(same!=null)return Math.Abs(same.Contact.Row-prey.Row.Contact.Row)>3?"row_changed":null;
                return rows.Any(r=>Math.Abs(r.Contact.Row-prey.Row.Contact.Row)<=3)?"row_changed":null;
            }
        }
        // True when the button went down. What it did is told by later pictures.
        bool Send(Shot s,string tool,Map args,Point at,ref string refused){
            args["sessionId"]=channel.SessionId;args["sourceFrameId"]=s.Frame;args["waitAfterMs"]=0;
            if(tool!="hover")args["operationId"]="ambush-"+Guid.NewGuid().ToString("N");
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
        void Aside(ref string refused){
            if(Why!=null)return;
            using(var s=new Shot())if(Capture(s,false))Send(s,"hover",new Map{{"x",CardManeuver.Space.X},{"y",CardManeuver.Space.Y},{"durationMs",0}},CardManeuver.Space,ref refused);
        }
        // A full picture: the shield and the crowd were judged, now the cards.
        // The rules see only the card of the one the ambush has locked.
        ChaseRule.Observation Ambushed(Shot shot,BlueprintSight.Look look){
            var seen=shot.Read.Seen;
            lookedAt=shot.At;
            ambush.Observe(Table(shot.Panel),shot.At);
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
            using(var part=full.Clone(HugePanelReader.CardArea,full.PixelFormat))
                if(!ambush.Holds(HugePanelReader.ReadCardArea(part)))throw new InvalidOperationException("other_card_active");
        }
        // Another card is active, so the client would fire at somebody else.
        void Pick(Shot shot){
            var card=ambush.Pick(shot.At);
            if(card==null || order!=null || calm!=null || clock.ElapsedMilliseconds-shot.At>CardManeuver.FreshMs)return;
            var at=card.Portrait;
            bool clicked=false;
            bool sent=Hands(()=>{
                string refused=null;
                clicked=Send(shot,"click",new Map{{"kind","left"},{"moveAway",false},{"x",at.X},{"y",at.Y}},at,ref refused);
                // Under the mouse a card hides its neighbour behind a tooltip.
                Aside(ref refused);
            },at);
            if(sent)Gestures++;
            if(clicked)ambush.Picked(lastAt);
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
                if(Wake!=null && (s.What=="active" || s.What=="lost" || s.What=="no_card"))Wake(text);
            }
            Lurking=ambush.Report(firing);
        }
    }
}
#endif
