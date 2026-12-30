using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace EveOS {
    // One who was seen to arrive, in warp or out of it (#156). For the duty between
    // two flights. Whoever stood there already is not among them.
    sealed class DutyArrival {
        internal double[] Name {get;set;}
        // In warp, and within the distance of the blueprint, on the last look.
        internal bool Inbound {get;set;} internal bool Inside {get;set;}
        // Was seen farther away since he arrived.
        internal bool Outside {get;set;}
        // The ship was taken for this arrival. Another one needs a new reason.
        internal bool Spent {get;set;}
        internal long SeenAt {get;set;}
    }

    // From a row of the table of pilots to his active card (#141). Decides whom
    // to lock, when a click is due and which card is his. Holds no hands and no
    // clock. The rules of the blueprint fly only on the card this class shows.
    //
    // One attempt needs one reason: he came out of warp, he came within the
    // distance, he is a quarter nearer than last time, or the lock we had is
    // gone. Without a new one nothing is clicked again, and three attempts in a
    // row that brought no card end it for this pilot.
    //
    // A ship that has just left warp cannot be locked for a while (#160). As long
    // as that may last the same attempt is repeated, but only when the client
    // shows that no lock is under way. When it does not show it, one click more
    // after the wait for the card.
    sealed class Ambush {
        internal enum Phase {Watch,Locking,Held}
        internal sealed class Step {
            internal string What,Colour,Detail;
            internal long At;
            internal int Pilot;
            internal int? DistanceM;
        }
        // The client locks a frigate in a few seconds and a slow ship later.
        internal const int LockMs=10000;
        internal const int Tries=3;
        // "a hidden 10 second timer, during which it is invulnerable and cannot be
        // targeted", https://wiki.eveuniversity.org/Timers. He ends it himself when
        // he moves or locks. Late: his end of warp is seen from picture to picture.
        internal const int ShieldMs=10000;
        const int LateMs=3000;
        // The client marks a lock at once. So long after a click, or after the last
        // mark, a picture without one counts, and two of them are needed.
        const int MarkMs=500,Bare=2;
        // Between two clicks of one attempt, and how many it may have.
        const int AgainMs=1500;
        internal const int Repeats=8;
        // A lock on its way is waited for longer. Not for ever: it may be misread.
        const int SlowMs=30000;
        const int Misses=5;
        // A row that is hidden for a moment is no sign that he left.
        const int GoneMs=1500;
        // The table and the card repaint at different moments. Another card must
        // fit worse by NearerM, else nobody can tell them apart.
        const int CardM=2500,NearerM=500;
        // The card and the row of one ship are never so far apart.
        const int ApartM=6000;
        // The card repaints once a second and shows where the row was up to 1.5 s
        // before. A frigate flies 3 km/s, so the card is held against the way of the
        // row and not against one place.
        const int TrailMs=2000;
        const int SeekMs=10000,ClickMs=1500,Clicks=2;
        internal const int Places=6;

        readonly Blueprint.Trap plan;
        readonly int most;
        readonly HashSet<RowColour> prey;
        readonly PilotTracks pilots=new PilotTracks();
        sealed class Tried {
            internal int Count,Missed,Entered;
            internal long FreeAt;
            internal int? M;
            internal bool Lost,Clicked;
            // The last click came while he may still have been protected.
            internal bool Early;
        }
        sealed class Border {internal bool Inside;internal int Entered;}
        readonly Dictionary<int,Tried> tried=new Dictionary<int,Tried>();
        readonly Dictionary<int,Border> borders=new Dictionary<int,Border>();
        readonly HashSet<int> warping=new HashSet<int>(),free=new HashSet<int>();

        internal Phase Now {get;private set;}
        // Why nothing is pressed. Null while the rules may fly.
        internal string Waits {get;private set;}
        internal PilotTracks.Pilot Prey {get;private set;}
        internal readonly Queue<Step> Steps=new Queue<Step>();
        // The last target is gone for good. Whoever comes next is another one.
        internal bool Released {get;private set;}
        int cards,slot,idle,clicks,fewer,more,odd,fits,fitting;
        int? seen;
        long lockedAt,clickedAt,seekAt=-1,cardAt;
        // Since the last click: the last sight of the mark, pictures without it.
        long markAt;
        int bare,repeats;
        int? cardM;
        sealed class Place {internal long At;internal int M;internal int? Mps;}
        // Where his row was lately: TrailMs and one look before that.
        readonly List<Place> trail=new List<Place>();
        // The table as last read, for whoever else may be on a card.
        PilotRow[] table;
        // Only this place is told to the rules, whatever stands in the others.
        TargetCard card;
        bool active,unread,hiddenEdge,longer;
        long lookAt;

        // Only colours the active profile attacks may be named, see Refuse.
        internal static HashSet<RowColour> Wants(Blueprint b,AttackProfile profile){
            return new HashSet<RowColour>(profile.Colours.Where(c=>b.Ambush.Colours==null || b.Ambush.Colours.Contains(c.Name)));
        }
        // arrived: on duty (#156) the names of those who were seen to arrive. Only they
        // and whoever arrives from now on may be locked. Null: everybody.
        internal Ambush(Blueprint b,AttackProfile profile,IEnumerable<double[]> arrived=null){
            plan=b.Ambush;most=b.MaxEnemies;Waits="nobody";
            prey=Wants(b,profile);
            names=arrived==null?null:arrived.ToList();
        }
        readonly List<double[]> names;
        readonly HashSet<int> came=new HashSet<int>();
        void Came(PilotTracks.Pilot p){
            if(names==null || came.Contains(p.Ref))return;
            bool now=p.Flight==PilotTracks.Flight.Inbound || p.Flight==PilotTracks.Flight.Landed;
            if(!now && !names.Any(n=>HugePanelReader.NameAlike(n,p.Row.Name)>=PilotTracks.SameName))return;
            came.Add(p.Ref);
            if(now)names.Add(p.Row.Name);
        }
        // On duty: why nobody can be locked any more, so the ship goes back. Null
        // while somebody still may be, and always without a duty.
        internal string Vacant {get;private set;}
        readonly Dictionary<int,long> hopes=new Dictionary<int,long>();
        long sawAt=-1,tableAt=-1;
        int empty,thick;
        string ended;
        void Weigh(PilotRow[] rows){
            if(names==null || Now==Phase.Held){empty=thick=0;Vacant=null;return;}
            // One picture may be misread, so each of these needs two.
            thick=seen>most?thick+1:rows==null?thick:0;
            string why=thick>=2?"more_enemies":null;
            if(why==null && Now==Phase.Watch){
                why=Hopeless(rows);
                empty=why==null?0:empty+1;
                if(empty<2)why=null;
            }
            Vacant=why;
        }
        string Hopeless(PilotRow[] rows){
            if(sawAt<0)sawAt=tableAt=lookAt;
            if(rows==null)return lookAt-tableAt>=PilotTracks.GoneMs?"table_unread":null;
            tableAt=lookAt;
            string far=null;
            foreach(var p in pilots.All.Where(p=>p.SeenAt==lookAt && Wanted(p))){
                sawAt=lookAt;
                if(p.Flight==PilotTracks.Flight.Leaving){far=far??ended??"he_left";continue;}
                if(p.Flight==PilotTracks.Flight.Inbound || p.Swift>0){hopes.Remove(p.Ref);return null;}
                // He may still land nearer, or be locked. Not for ever.
                long since;
                if(!hopes.TryGetValue(p.Ref,out since))hopes[p.Ref]=since=lookAt;
                int? m=p.Row.Contact.Distance;
                if(p.Free && Reason(p)==null && !Soon(p))far=ended??"tried";
                else if(p.Free && m>plan.WithinM)far=far??ended??"too_far";
                else if(lookAt-since>=LockMs)far=far??ended??"never_free";
                else return null;
            }
            return far??(lookAt-sawAt>=GoneMs?ended??"he_left":null);
        }
        // For the duty afterwards: everybody who has arrived, and whether he was tried.
        internal IEnumerable<KeyValuePair<double[],bool[]>> Arrived(){
            return pilots.All.Where(p=>names!=null && Wanted(p) && p.Flight!=PilotTracks.Flight.Leaving && borders.ContainsKey(p.Ref)).Select(p=>{
                Tried t;
                return new KeyValuePair<double[],bool[]>(p.Row.Name,new[]{borders[p.Ref].Inside,tried.TryGetValue(p.Ref,out t) && t.Clicked});
            }).ToArray();
        }
        // Null when the blueprint only narrows the profile of the operator.
        internal static string Refuse(Blueprint b,AttackProfile profile){
            if(b.Ambush==null)return null;
            if(profile.Colours.Length==0)return "Засада: в pilot.yaml не указан "+AttackProfile.Active+", атаковать некого.";
            var odd=(b.Ambush.Colours??new string[0]).Where(c=>profile.Colours.All(p=>p.Name!=c)).ToArray();
            return odd.Length==0?null:"Засада: чертёж называет "+String.Join(", ",odd)+", а в профиле атаки «"+profile.Name+"» только "+
                String.Join(", ",profile.Colours.Select(c=>c.Name))+". Чертёж может сузить профиль, но не расширить.";
        }
        static string Told(PilotTracks.Pilot p){return p.Row.Colour==null?null:p.Row.Colour.Told;}
        void Tell(string what,PilotTracks.Pilot p,long at,string detail=null){
            Steps.Enqueue(new Step{What=what,At=at,Pilot=p.Ref,Colour=Told(p),DistanceM=p.Row.Contact.Distance??p.LastM,Detail=detail});
        }
        bool Wanted(PilotTracks.Pilot p){return p.Row.Enemy && prey.Contains(p.Row.Colour) && (names==null || came.Contains(p.Ref));}

        // Every look at the table. Null rows: it was not read.
        // lost: why not. more: the list is longer than its window (#184), and that is
        // only told: it is sorted by distance, so whoever is hidden is farther away.
        internal void Observe(PilotRow[] rows,long at,string lost=null,bool more=false){
            pilots.Observe(rows,at);
            hiddenEdge=rows==null && lost==HugePanelReader.NoEdge;longer=more;
            if(Prey!=null && !pilots.All.Contains(Prey)){
                // The table was covered for long. The same name is the same pilot.
                var again=pilots.All.OrderByDescending(p=>HugePanelReader.NameAlike(p.Row.Name,Prey.Row.Name)).FirstOrDefault(p=>HugePanelReader.NameAlike(p.Row.Name,Prey.Row.Name)>=PilotTracks.SameName);
                if(again!=null){
                    Tried t;
                    if(tried.TryGetValue(Prey.Ref,out t))tried[again.Ref]=t;
                    Prey=again;
                }
            }
            seen=rows==null?(int?)null:rows.Count(r=>r.Enemy);
            unread=rows==null;lookAt=at;table=rows??table;
            if(Prey!=null && Prey.SeenAt==at)Trail(Prey.Row,at);
            foreach(var p in pilots.All.Where(p=>p.SeenAt==at)){
                Came(p);
                Border b;
                if(!borders.TryGetValue(p.Ref,out b))borders[p.Ref]=b=new Border();
                int? m=p.Row.Contact.Distance;
                if(b.Inside && m>plan.WithinM*1.1)b.Inside=false;
                else if(!b.Inside && m<=plan.WithinM){b.Inside=true;b.Entered++;}
                if(!Wanted(p))continue;
                if(p.Flight==PilotTracks.Flight.Inbound){free.Remove(p.Ref);if(warping.Add(p.Ref))Tell("in_warp",p,at);}
                else if(p.Free){if((warping.Contains(p.Ref) || m<=plan.WithinM) && free.Add(p.Ref))Tell("out_of_warp",p,at,warping.Contains(p.Ref)?null:"already_here");}
                else if(p.Flight==PilotTracks.Flight.Leaving){if(free.Remove(p.Ref) | warping.Remove(p.Ref))Tell("leaves",p,at);}
            }
            Weigh(rows);
        }
        void Trail(PilotRow row,long at){
            if(row.Contact.Distance.HasValue)trail.Add(new Place{At=at,M=row.Contact.Distance.Value,Mps=row.Contact.Velocity});
            while(trail.Count>1 && at-trail[1].At>TrailMs)trail.RemoveAt(0);
        }
        // How far a card is from his way. row: his row on a picture after the last look.
        int Off(int m,int? row=null){
            var way=trail.Select(p=>p.M).ToList();
            if(row.HasValue)way.Add(row.Value);
            return way.Count==0?int.MaxValue:Math.Max(0,Math.Max(way.Min()-m,m-way.Max()));
        }
        // Is this the card he had. A step longer than usual must be one he can fly at
        // the speed of his row, lead to where that row is, and fit nobody else.
        // read: the table of a picture after the last look, asked for only then.
        bool Follows(TargetCard c,Func<PilotRow[]> read,long at){
            if(!c.Distance.HasValue || !cardM.HasValue)return true;
            int m=c.Distance.Value,step=Math.Abs(m-cardM.Value);
            if(step<=CardTracker.StepM)return true;
            var rows=(read==null?null:read())??table??new PilotRow[0];
            var his=rows.OrderByDescending(r=>HugePanelReader.NameAlike(r.Name,Prey.Row.Name)).FirstOrDefault(r=>HugePanelReader.NameAlike(r.Name,Prey.Row.Name)>=PilotTracks.SameName);
            int? speed=trail.Select(p=>p.Mps).Concat(new[]{his==null?null:his.Contact.Velocity}).Max();
            return speed.HasValue && step<=CardTracker.StepM+(long)speed.Value*(at-cardAt)/1000 && Off(m,his==null?null:his.Contact.Distance)<=CardM &&
                !rows.Any(r=>r!=his && r.Contact.Distance.HasValue && Math.Abs(r.Contact.Distance.Value-m)<=CardM);
        }
        // Why he may be locked now, null when there is no new reason.
        string Reason(PilotTracks.Pilot p){
            Tried t;
            if(!tried.TryGetValue(p.Ref,out t))return p.Flight==PilotTracks.Flight.Landed?"landed":"here";
            return t.Count>=Tries?null:t.Early && p.FreeAt==t.FreeAt && !Shielded(p,lookAt) && !Marked(p)?"protected":t.Missed>0?"not_clicked":t.Lost?"lock_lost":p.FreeAt!=t.FreeAt?"landed":
                borders[p.Ref].Entered!=t.Entered?"came_near":p.Row.Contact.Distance<=t.M*.75?"nearer":null;
        }
        // No reason yet, but his protection ends or the mark on him goes, and that is one.
        bool Soon(PilotTracks.Pilot p){
            Tried t;
            return tried.TryGetValue(p.Ref,out t) && t.Count<Tries && t.Early && p.FreeAt==t.FreeAt && (Shielded(p,lookAt) || Marked(p));
        }
        // Known by his own speed, or he was here before the first look.
        static bool Shielded(PilotTracks.Pilot p,long at){return at-p.FreeAt<ShieldMs;}
        static bool Marked(PilotTracks.Pilot p){return p.Row.Lock==OurLock.Begun || p.Row.Lock==OurLock.Done;}
        // The same attempt once more, after See: nothing shows a lock on its way.
        internal bool Again(long at){
            return Now==Phase.Locking && bare>=Bare && repeats<Repeats && at-lockedAt>=AgainMs && at-Prey.FreeAt<ShieldMs+LateMs &&
                Prey.SeenAt==at && Prey.Free && Prey.Row.Lock==OurLock.None && Prey.Row.Contact.Distance<=plan.WithinM;
        }
        // Whom to click on this very look, else null and Waits tells why.
        internal PilotTracks.Pilot Aim(string blind,long at){
            if(Now==Phase.Locking && Again(at)){
                Waits=blind??(seen>most?"more_enemies":"lock_not_begun");
                return Waits=="lock_not_begun"?Prey:null;
            }
            if(Now!=Phase.Watch)return null;
            var here=pilots.All.Where(p=>p.SeenAt==at && Wanted(p)).ToArray();
            var near=here.Where(p=>p.Row.Contact.Distance<=plan.WithinM).ToArray();
            var ready=near.Where(p=>p.Free && Reason(p)!=null).OrderBy(p=>p.Row.Contact.Distance).ToArray();
            Waits=blind??(unread?hiddenEdge?"edge_unread":"table_unread":seen>most?"more_enemies":here.Length==0?"nobody":ready.Length>0?null:
                near.Any(p=>p.Free)?"tried":
                near.Length>0?near.Any(p=>p.Row.SpeedAtLeast.HasValue)?"in_warp":near.All(p=>!p.Row.Contact.Velocity.HasValue)?"speed_unread":"maybe_in_warp":
                here.Any(p=>p.Flight==PilotTracks.Flight.Inbound)?"in_warp":here.All(p=>!p.Row.Contact.Distance.HasValue)?"distance_unread":"too_far");
            return Waits==null?ready[0]:null;
        }
        // The cards on the frame of the click. before: on the picture before it.
        internal bool Room(TargetCard[] now,int? before){
            Waits=now==null || now.Any(c=>c.Covered)?"cards_unread":now.Length>=Places?"no_free_place":now.Length!=before?"cards_changing":null;
            return Waits==null;
        }
        // The button went down on his row.
        internal void Clicked(PilotTracks.Pilot p,int count,long at){
            bool again=Now==Phase.Locking;
            string why=again?"again":Reason(p);
            Tried t;
            if(!tried.TryGetValue(p.Ref,out t))tried[p.Ref]=t=new Tried();
            repeats=again?repeats+1:0;bare=0;markAt=at;t.Early=Shielded(p,at);
            if(!again)t.Count++;
            t.Missed=0;t.Lost=false;t.Clicked=true;hopes.Remove(p.Ref);ended=null;t.FreeAt=p.FreeAt;t.Entered=borders[p.Ref].Entered;t.M=p.Row.Contact.Distance;
            if(!again){trail.Clear();Trail(p.Row,at);}
            Prey=p;cards=count;fewer=0;lockedAt=at;Now=Phase.Locking;Waits="locking";Released=false;
            Tell("click",p,at,why);
        }
        // Nothing was clicked: his row had moved, or the gesture was cut short.
        internal void Missed(PilotTracks.Pilot p,string why,long at){
            // The attempt before it goes on.
            if(Now==Phase.Locking){bare=0;markAt=at;Waits="locking";Tell("not_clicked",p,at,why);return;}
            Tried t;
            if(!tried.TryGetValue(p.Ref,out t))tried[p.Ref]=t=new Tried{FreeAt=p.FreeAt,Entered=borders[p.Ref].Entered,M=p.Row.Contact.Distance};
            Waits="not_clicked";
            // So often is no chance any more. It counts as an attempt.
            if(++t.Missed>=Misses){t.Missed=0;t.Count++;}
            Tell("not_clicked",p,at,why);
        }
        void Give(string what,long at,string detail=null){
            Tell(what,Prey,at,detail);
            ended=what=="left"?"he_left":what;
            if(Now==Phase.Held){Tried t;if(tried.TryGetValue(Prey.Ref,out t))t.Lost=true;Released=true;}
            Now=Phase.Watch;Prey=null;card=null;Waits="nobody";seekAt=-1;
        }
        // He is not on the table any more, or flies away from it in warp.
        bool Away(long at){return Prey.Flight==PilotTracks.Flight.Leaving || !unread && at-Prey.SeenAt>=GoneMs;}
        int? RowM(long at){return at-Prey.SeenAt<=GoneMs?Prey.Row.Contact.Distance??Prey.LastM:null;}

        // Every full picture after Observe. Null cards: they were not read.
        internal void See(TargetCard[] now,long at){
            if(Now==Phase.Watch)return;
            // A window hides the table and the cards together.
            bool hidden=now==null || now.Length==0 && unread;
            if(Now==Phase.Locking){Await(now,hidden,at);return;}
            Hold(now,hidden,at);
        }
        void Await(TargetCard[] now,bool hidden,long at){
            if(Away(at)){Give("left",at);return;}
            if(Prey.SeenAt==at && Prey.Row.Lock==OurLock.Begun)markAt=at;
            if(at-markAt>=LockMs || at-lockedAt>=SlowMs){Give("no_card",at);return;}
            Waits="locking";
            // Without his row, its mark and the cards nothing is known.
            bool none=!hidden && now.Length==cards && Prey.SeenAt==at && Prey.Row.Lock==OurLock.None && at-markAt>=MarkMs;
            bare=none?bare+1:0;
            if(hidden)return;
            // One of the old ones is gone, the others moved up.
            fewer=now.Length<cards?fewer+1:0;
            if(fewer>=2){cards=now.Length;fewer=0;}
            int? m=RowM(at);
            if(now.Length<=cards || !m.HasValue)return;
            var fresh=now.Skip(cards).ToArray();
            // A card without its distance may be his. The next picture will tell.
            if(fresh.Any(c=>c.Covered || !c.Distance.HasValue))return;
            var his=fresh.Where(c=>Off(c.Distance.Value)<=CardM).ToArray();
            if(his.Length!=1)return;
            tried[Prey.Ref].Count=0;tried[Prey.Ref].Early=false;
            Now=Phase.Held;cards=now.Length;active=false;odd=0;seekAt=-1;
            Take(his[0],at);
            Tell("card",Prey,at);
            Judge(at);
        }
        void Take(TargetCard c,long at){
            slot=c.Slot;card=c;clicks=0;idle=0;clickedAt=0;cardM=c.Distance??cardM;cardAt=at;
        }
        void Hold(TargetCard[] now,bool hidden,long at){
            card=null;
            if(hidden){Waits="cards_unread";return;}
            if(now.Length==0){
                // One picture may be misread.
                Waits="cards_unread";
                if(++odd>=2)Give("lost",at,"card_gone");
                return;
            }
            fewer=now.Length<cards?fewer+1:0;
            more=now.Length>cards?more+1:0;
            if(more>=2){cards=now.Length;more=0;}
            if(seekAt<0){
                if(now.Length<cards){Waits="target_unproven";if(fewer>=2)Seek(at);return;}
                var c=now[slot];
                int? row=RowM(at);
                // Cards keep their places while their number does not change. The
                // distances must not speak against it on two pictures in a row.
                bool jumps=c.Distance.HasValue && cardM.HasValue && at-cardAt<=GoneMs && !Follows(c,null,at),
                    apart=c.Distance.HasValue && row.HasValue && Off(c.Distance.Value)>ApartM,gone=!unread && at-Prey.SeenAt>=GoneMs;
                odd=jumps || apart || gone?odd+1:0;
                if(odd>=2){Seek(at);return;}
                card=c;
                if(odd==0 && c.Distance.HasValue){cardM=c.Distance;cardAt=at;}
                Judge(at);
                return;
            }
            Waits="target_unproven";
            if(Away(at)){Give("lost",at,"he_left");return;}
            if(at-seekAt>=SeekMs){Give("lost",at,"unproven");return;}
            int? m=RowM(at);
            var order=!m.HasValue || now.Any(c=>!c.Distance.HasValue)?new TargetCard[0]:now.OrderBy(c=>Off(c.Distance.Value)).ToArray();
            Func<TargetCard,int> off=c=>Off(c.Distance.Value);
            if(order.Length==0 || off(order[0])>CardM || order.Length>1 && off(order[1])-off(order[0])<NearerM){fits=0;return;}
            fits=order[0].Slot==fitting?fits+1:1;fitting=order[0].Slot;
            if(fits<2)return;
            seekAt=-1;odd=0;cards=now.Length;fewer=more=0;
            Take(order[0],at);
            Tell("same",Prey,at);
            Judge(at);
        }
        void Seek(long at){seekAt=at;fits=0;odd=0;fewer=0;active=false;cardM=null;}
        void Judge(long at){
            if(card.Active==true){
                Waits=null;idle=0;
                if(!active)Tell("active",Prey,at,clicks>0?"by_click":"by_itself");
                active=true;
                return;
            }
            Waits=card.Active==false?"card_not_active":"active_card_unread";
            idle=card.Active==false?idle+1:0;
        }
        // His card, when it is another one that the client has active. The rules
        // may not fly on that one, so one click on his makes it active. Twice at
        // most, and only while the pictures show that it is not.
        internal TargetCard Pick(long at){
            return Now==Phase.Held && card!=null && idle>=2 && !card.Covered && clicks<Clicks && (clicks==0 || at-clickedAt>=ClickMs)?card:null;
        }
        internal void Picked(long at){clicks++;clickedAt=at;idle=0;Tell("pick",Prey,at);}
        // What the rules may see: his card alone, or none.
        internal TargetCard[] Shown(){
            if(Now!=Phase.Held)return new TargetCard[0];
            bool mine=Waits==null && card!=null;
            return new[]{new TargetCard{Slot=0,Portrait=card==null?default(System.Drawing.Point):card.Portrait,Active=mine?true:(bool?)null,Distance=mine?card.Distance:null}};
        }
        // Is his card still the active one, on a picture between two of See. Null
        // when it is, else what speaks against it. rows: the table on that picture.
        internal string Holds(TargetCard[] now,Func<PilotRow[]> rows,long at){
            if(Now!=Phase.Held || Waits!=null || card==null)return "target_unproven";
            if(now==null)return "cards_unread";
            if(now.Length!=cards)return "cards_changed";
            var c=now[slot];
            if(c.Covered)return "card_covered";
            if(c.Active!=true || now.Count(x=>x.Active==true)!=1)return "other_card_active";
            return Follows(c,rows,at)?null:"other_card_distance";
        }
        // The distance alone: under the key the mouse is on the card and may hide the rest.
        internal bool Same(TargetCard c,Func<PilotRow[]> rows,long at){return Now==Phase.Held && Waits==null && c.Slot==slot && Follows(c,rows,at);}
        // His card on the last full picture, already judged there.
        internal bool Owns(TargetCard c){return Now==Phase.Held && seekAt<0 && odd==0 && card!=null && c.Slot==slot;}
        // firing: the weapon works while nobody is locked by the ambush, so on somebody else.
        internal object Report(bool firing=false){
            var p=Prey;
            return new {state=Now==Phase.Watch?"watching":Now==Phase.Locking?"locking":"held",waitingFor=Waits==null?null:AmbushWords.Wait(Waits),code=Waits,
                pilot=p==null?null:(object)new {colour=p.Row.Colour==null?null:p.Row.Colour.Name,distanceM=p.Row.Contact.Distance??p.LastM},enemies=seen,list=longer?AmbushWords.Longer:null,
                weapon=firing && p==null?"уже работает по другой цели. Рефлекс его не тронет, выключи сама, иначе по пилоту он не откроет огонь":null};
        }
    }

    static class AmbushWords {
        internal const string Longer="Список длиннее окна: ниже, за прокруткой, врагов может быть больше.";
        static readonly Dictionary<string,string> waits=new Dictionary<string,string>{
            {"nobody","врага атакуемого цвета на вкладке нет"},{"in_warp","враг ещё в варпе, клиент его не захватит"},{"maybe_in_warp","не видно, вышел ли враг из варпа"},
            {"too_far","враг дальше, чем разрешает засада"},{"distance_unread","дистанция врага не читается"},{"speed_unread","скорость врага не читается, вышел ли он из варпа, неизвестно"},
            {"tried","захват не подтвердился, для новой попытки нужен новый повод"},{"more_enemies","врагов больше, чем разрешает чертёж"},
            {"table_unread","вкладка Targets не читается: открыта другая, закрыт заголовок или поверх стоит окно"},{"edge_unread","не видно нижнего края окна Targets, поверх него другое окно или меню"},{"cursor_over_table","мышь стоит над Overview, убери её на космос"},
            {"cards_unread","карточки целей не читаются"},{"no_free_place","все места для карточек заняты"},{"cards_changing","карточки целей меняются"},{"late_frame","кадр устарел, беру новый"},
            {"capture_failed","кадр не получен"},{"ship_unseen","на HUD не видно ни одного модуля, мой ли это ещё корабль, неизвестно"},{"locking","захват нажат, жду карточку"},{"lock_not_begun","захват не начался, враг может быть ещё под защитой после варпа, повторяю"},{"not_clicked","клик не сделан, беру новый кадр"},{"card_not_active","активна другая карточка"},
            {"active_card_unread","не видно, какая карточка активна"},{"target_unproven","карточки сдвинулись, ищу его карточку"}};
        // Why the ship goes back to the pilot of the duty.
        static readonly Dictionary<string,string> vacant=new Dictionary<string,string>{
            {"he_left","враг улетел или его больше нет на вкладке"},{"too_far","враг дальше, чем разрешает засада"},{"tried","захват не вышел, нового повода нет"},{"no_card","захват не подтвердился"},
            {"lost","захвата больше нет, захватывать больше некого"},{"never_free","за 10 с захватить врага не получилось"},{"table_unread","вкладка Targets не читается"},{"more_enemies","врагов больше, чем разрешает чертёж"}};
        internal static string Vacant(string code){string s;return vacant.TryGetValue(code,out s)?s:code;}
        // What the operator may do while nobody is there. It only pauses the ambush.
        static readonly Dictionary<string,string> hands=new Dictionary<string,string>{
            {"operator_mouse","оператор взял мышь"},{"operator_button","оператор нажал кнопку мыши"},{"operator_key","оператор нажал Esc"},{"focus_lost","впереди не окно EVE"},{"point_obstructed","место клика закрыто другим окном, его нужно убрать"}};
        internal static bool Hand(string end){return end!=null && hands.ContainsKey(end);}
        internal static string Paused(string code){return hands[code];}
        internal const string Needs="окно EVE должно быть впереди, а мышь 5 с стоять на месте внутри него",
            Resting="Рефлекс ничего не нажимает и врагов не видит. Продолжит сам, когда окно EVE будет впереди, а мышь 5 с простоит на месте внутри него. Нужен корабль сейчас, дай op=stop.";
        internal static string Wait(string code){string s;return waits.TryGetValue(code,out s)?s:BlueprintWords.Why(code);}
        static readonly Dictionary<string,string> steps=new Dictionary<string,string>{
            {"in_warp","в варпе, приближается"},{"out_of_warp","вышел из варпа"},{"leaves","уходит в варп"},{"click","Ctrl и клик по его строке"},{"not_clicked","клик по строке не сделан"},
            {"card","карточка появилась, захвачен"},{"pick","клик по его карточке"},{"active","его карточка активна, бой веду по чертежу"},{"no_card","карточки нет, захват не подтверждён, вслепую не повторяю"},
            {"left","ушёл до захвата"},{"lost","захвата больше нет, жду дальше"},{"same","нашёл его карточку на новом месте"}};
        static readonly Dictionary<string,string> details=new Dictionary<string,string>{
            {"already_here","уже был здесь"},{"landed","повод: вышел из варпа"},{"here","повод: он здесь"},{"came_near","повод: подошёл снова"},{"nearer","повод: стал ближе"},{"lock_lost","повод: прежний захват пропал"},
            {"again","захват не начался, повторяю"},{"protected","повод: защита после варпа кончилась"},{"lock_began","захват уже идёт"},
            {"row_changed","строка сменила место"},{"row_covered","не видно, что строка ещё внутри окна Targets"},{"by_itself","сделал клиент"},{"by_click","после клика"},{"card_gone","карточка пропала"},{"he_left","его нет на вкладке"},{"unproven","не видно, какая карточка его"}};
        internal static string Say(Ambush.Step s,bool distance=true){
            string detail;
            return "Засада, пилот "+s.Pilot+(s.Colour==null?"":" ("+s.Colour+")")+(distance && s.DistanceM.HasValue?", "+BlueprintWords.Number(Blueprint.Distance,s.DistanceM.Value):"")+": "+steps[s.What]+
                (s.Detail==null?"":", "+(details.TryGetValue(s.Detail,out detail)?detail:s.Detail))+".";
        }
        internal static string Tell(Blueprint b,AttackProfile profile){
            var only=b.Ambush.Colours;
            return "Засада на вкладке Targets: сам захватываю пилотов ("+AttackProfile.Tell(profile.Colours.Where(c=>only==null || only.Contains(c.Name)))+") не дальше "+
                BlueprintWords.Number(Blueprint.Distance,b.Ambush.WithinM)+", врагов не больше "+b.MaxEnemies.ToString(CultureInfo.InvariantCulture);
        }
    }
}
