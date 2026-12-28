#if DIRECT_PILOT
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace EveOS {
    // When the pilot is to be woken, #133. Only what the screen shows: an enemy
    // on a list that was empty, and the end of a warp with nobody on the list.
    // What to do about it is not said here. No capture, no input, no clock.
    sealed class WakeRule {
        internal sealed class Look {
            internal long At;
            // Null when the list was not read, Seen = 0 when it has no enemy.
            internal ChaseRule.Presence Enemies;
            // Which heading was missing then, for the log.
            internal string Lost;
            // The table is whole, but it is not one on which enemies can be told.
            internal bool Blank;
            internal string Tab;
            // This tab has shown an enemy before, so an empty one means something.
            internal bool TabShows;
            internal WarpSpeed Speed;
            // On the table of pilots only, null elsewhere. There Enemies counts
            // the red rows, and when none is red those whose side is not told.
            internal PilotRow[] Pilots;
            internal bool Unsure;
        }
        // Inbound and Landed are about one pilot after another, #135.
        internal enum Kind {Enemy,WarpEnd,Inbound,Landed}
        internal enum List {Empty,Unproven,Unread,Blank}
        internal sealed class Event {
            internal Kind Kind;
            internal long At;
            internal int Rows,Unread;
            internal int? NearestM;
            internal bool InWarp;
            // Blank was explained, and no other tab was read since.
            internal bool Known;
            // The end of a warp: the list was the table of pilots, where players are told
            // by the colour of the row. On any other only the red icons of NPCs are.
            internal bool Players;
            // Seconds from the picture to the end of the warp, null when unknown.
            internal double? ExitS;
            internal List List;
            // No red row among them.
            internal bool Unsure;
            // Of the nearest one, only for Landed.
            internal int? SpeedMps;
        }
        // Rows may be hidden for a moment. A list counts as empty again after this.
        internal const int EmptyMs=5000;
        // Neither the list nor the HUD for so long: another place, or docked.
        internal const int BlindMs=10000;
        // Between two readings of the speed at the end of a warp.
        const int SpeedGapMs=10000;
        // The end of a warp, by the client itself.
        internal const double ExitMps=100;
        // No ship flies like this on its own drive.
        const double WarpMps=100000;
        const int FitMs=3000,ListMs=2000;
        // The same for a pilot in Overview, where a longer number is cut.
        const int SwiftMps=20000;
        // Overview repaints about twice a second.
        const int RepaintMs=600;
        // No warp is watched on the list longer than this.
        const int FlightMs=30000;
        const double SameName=.8;

        internal bool Warping {get;private set;}
        internal bool Present {get;private set;}
        // Another picture at once would settle something.
        internal bool Close {get;private set;}
        // A pilot is in warp on the list. The next picture may show him landed.
        internal bool Hunting {get;private set;}
        // What was decided without a message, for the log.
        internal readonly List<string> Notes=new List<string>();
        bool started,unsure,explained;
        int streak,empties,fast,steady;
        long? emptyAt,blindAt,endedAt;
        long speedAt;
        string enemyTab;
        double? slowest;
        readonly List<KeyValuePair<long,double>> speeds=new List<KeyValuePair<long,double>>();

        // Somebody else looked after the ship. What is on the screen afterwards
        // is no news.
        internal void Forget(){
            pilots.Clear();
            Hunting=unsure=started=Warping=Present=Close=false;
            streak=empties=fast=steady=0;
            emptyAt=blindAt=endedAt=null;slowest=null;enemyTab=null;
            speeds.Clear();
        }
        internal Event Observe(Look o){
            Notes.Clear();
            Close=false;
            if(o.Enemies!=null)explained=false;
            bool ended=FollowWarp(o);
            if(ended)endedAt=o.At;
            Blind(o);
            var pilot=FollowPilots(o);
            var e=FollowEnemies(o);
            if(pilot!=null){Present=true;unsure=pilot.Unsure;e=pilot;}
            if(e!=null){
                // The ship has just stopped with somebody there: one message.
                endedAt=null;
                return e;
            }
            return endedAt.HasValue?Arrived(o):null;
        }
        void Blind(Look o){
            if(o.Enemies!=null || o.Speed.Unit!=WarpSpeed.Scale.Unread){blindAt=null;return;}
            blindAt=blindAt??o.At;
            if(o.At-blindAt<BlindMs || !started)return;
            if(Present || Warping)Notes.Add("screen_gone");
            Present=Warping=false;streak=empties=0;emptyAt=null;endedAt=null;speeds.Clear();
        }
        Event FollowEnemies(Look o){
            var p=o.Enemies;
            if(p==null)return null;
            if(p.Seen==0){
                streak=0;empties++;
                if(!started){started=true;Notes.Add("baseline_empty");return null;}
                if(!Present)return null;
                // Another tab may simply not show them.
                if(!o.TabShows && !HugePanelReader.SameTab(o.Tab,enemyTab)){emptyAt=null;return null;}
                emptyAt=emptyAt??o.At;
                // In warp the place is left behind, two pictures are enough.
                if(o.At-emptyAt<EmptyMs && !(Warping && empties>=2))return null;
                Present=false;emptyAt=null;
                Notes.Add("list_empty");
                return null;
            }
            // Somebody of an unknown side was there, now there is an enemy.
            if(unsure && !o.Unsure){Present=false;streak=0;}
            unsure=o.Unsure && (!Present || unsure);
            empties=0;emptyAt=null;streak++;
            if(streak>=2 && o.Tab!=null)enemyTab=o.Tab;
            if(!started){started=Present=true;Notes.Add("baseline_enemies");return null;}
            if(Present)return null;
            // One picture may be misread.
            if(streak<2){Close=true;return null;}
            Present=true;
            return new Event{Kind=Kind.Enemy,At=o.At,Rows=p.Seen,Unread=p.DistanceUnread,NearestM=p.NearestM,Unsure=o.Unsure,
                InWarp=Warping,ExitS=Warping?ExitIn(o.At):null};
        }
        // One pilot, known by the picture of the name while the watch lasts.
        sealed class Pilot {
            internal double[] Name;
            internal bool Unsure,Told;
            internal Flight Flight;
            internal long SeenAt,Since,SlowAt;
            internal int Swift;
            internal int? LastM,Slowest;
            // The row when the speed was at its lowest.
            internal OverviewContact SlowRow;
        }
        enum Flight {None,Inbound,Landed,Leaving}
        readonly List<Pilot> pilots=new List<Pilot>();
        // He comes in warp, he is out of it. Two messages, and none when he goes.
        Event FollowPilots(Look o){
            pilots.RemoveAll(p=>o.At-p.SeenAt>EmptyMs);
            var landed=new List<KeyValuePair<Pilot,PilotRow>>();
            var coming=new List<KeyValuePair<Pilot,PilotRow>>();
            var free=pilots.ToList();
            foreach(var row in (o.Pilots??new PilotRow[0]).Where(r=>r.Side==PilotSide.Enemy || r.Side==PilotSide.Unknown)){
                var p=free.OrderByDescending(x=>HugePanelReader.NameAlike(x.Name,row.Name)).FirstOrDefault(x=>HugePanelReader.NameAlike(x.Name,row.Name)>=SameName);
                if(p==null)pilots.Add(p=new Pilot());
                free.Remove(p);
                p.Name=row.Name;p.Unsure=row.Side==PilotSide.Unknown;p.SeenAt=o.At;
                if(Lands(p,row,o.At))landed.Add(new KeyValuePair<Pilot,PilotRow>(p,row));
                else if(p.Flight==Flight.Inbound && !p.Told)coming.Add(new KeyValuePair<Pilot,PilotRow>(p,row));
                p.LastM=row.Contact.Distance??p.LastM;
            }
            Hunting=pilots.Any(p=>p.Flight==Flight.Inbound || p.Flight!=Flight.Leaving && p.Swift>0);
            // Who is out of warp is the more urgent, the others wait for the next picture.
            var some=landed.Count>0?landed:coming;
            if(some.Count==0)return null;
            if(some.Any(x=>!x.Key.Unsure))some.RemoveAll(x=>x.Key.Unsure);
            foreach(var x in some)x.Key.Told=true;
            var near=some.OrderBy(x=>x.Value.Contact.Distance??int.MaxValue).First().Value.Contact;
            return new Event{Kind=landed.Count>0?Kind.Landed:Kind.Inbound,At=o.At,Rows=some.Count,Unread=some.Count(x=>!x.Value.Contact.Distance.HasValue),
                NearestM=near.Distance,SpeedMps=landed.Count>0?near.Velocity:null,Unsure=some[0].Key.Unsure};
        }
        static bool Repainted(OverviewContact a,OverviewContact b){return a.Distance!=b.Distance || a.Radial!=b.Radial || a.Transversal!=b.Transversal;}
        // True on the picture that shows him out of the warp that brought him.
        bool Lands(Pilot p,PilotRow row,long at){
            if(row.SpeedAtLeast>=SwiftMps){
                int? now=row.Contact.Distance;
                bool? closer=row.Closer??(now.HasValue && p.LastM.HasValue && now!=p.LastM?now<p.LastM:(bool?)null);
                p.Swift++;p.Slowest=null;
                if(closer==false){
                    if(p.Flight!=Flight.Leaving)Notes.Add("pilot_leaves");
                    p.Flight=Flight.Leaving;
                }else if(p.Flight==Flight.Inbound){
                    if(at-p.Since>FlightMs)p.Flight=Flight.Leaving;
                }else if(closer==true && p.Swift>=2){
                    // One picture may be misread.
                    p.Flight=Flight.Inbound;p.Since=at;p.Told=false;
                }
                return false;
            }
            int? speed=row.Contact.Velocity;
            if(!speed.HasValue)return false;
            p.Swift=0;
            if(p.Flight!=Flight.Inbound){
                if(p.Flight==Flight.Leaving)p.Flight=Flight.None;
                return false;
            }
            // In warp the speed only falls. The client ends it at 100 m/s, and one
            // who is no slower a repaint later flies on his own drive already. The
            // same row again proves nothing, it may not have been repainted.
            bool rises=speed>p.Slowest*1.03,holds=speed>=p.Slowest*.97 && at-p.SlowAt>=RepaintMs && Repainted(p.SlowRow,row.Contact);
            if(!p.Slowest.HasValue || speed<p.Slowest*.97){p.SlowAt=at;p.SlowRow=row.Contact;}
            p.Slowest=Math.Min(speed.Value,p.Slowest??int.MaxValue);
            if(speed>ExitMps && !rises && !holds)return false;
            p.Flight=Flight.Landed;p.Slowest=null;
            return true;
        }
        // True on the picture that shows the end of a warp.
        bool FollowWarp(Look o){
            var s=o.Speed;
            if(s.Unit==WarpSpeed.Scale.Unread)return false;
            bool metres=s.Unit==WarpSpeed.Scale.Metres;
            if(Warping && o.At-speedAt>SpeedGapMs){
                // It ended while nobody could look. That is no news any more.
                if(metres){Warping=false;Notes.Add("warp_end_unseen");}
                speeds.Clear();slowest=null;
            }
            speedAt=o.At;
            fast=s.Unit==WarpSpeed.Scale.Au || !metres && s.Mps>=WarpMps?fast+1:0;
            if(fast>=2 && !Warping){Warping=true;slowest=null;Notes.Add("warp");}
            if(!Warping)return false;
            if(s.Mps.HasValue && s.Mps>0){
                if(speeds.Count>0 && s.Mps>speeds.Last().Value)speeds.Clear();
                speeds.Add(new KeyValuePair<long,double>(o.At,s.Mps.Value));
                speeds.RemoveAll(x=>o.At-x.Key>FitMs);
            }
            if(!metres || !s.Mps.HasValue)return false;
            // At the end the speed only falls. When it does not on two pictures in
            // a row, the ship is already under its own drive.
            steady=slowest.HasValue && s.Mps>=slowest*.97?steady+1:0;
            slowest=Math.Min(s.Mps.Value,slowest??double.MaxValue);
            if(s.Mps>ExitMps && steady<2)return false;
            Warping=false;slowest=null;steady=0;speeds.Clear();
            Notes.Add("warp_end");
            return true;
        }
        // The speed falls by the same share every second. How fast depends on the
        // ship, so it is measured on this very warp.
        double? ExitIn(long now){
            // The oldest may still be from before the brake. They are left out one
            // by one until the rest lies on a line.
            for(int from=0;speeds.Count-from>=3;from++){
                var some=speeds.Skip(from).ToArray();
                if(some.Last().Key-some[0].Key<500)return null;
                double t=some.Average(x=>x.Key/1000.0),l=some.Average(x=>Math.Log(x.Value)),tt=0,tl=0;
                foreach(var x in some){double d=x.Key/1000.0-t;tt+=d*d;tl+=d*(Math.Log(x.Value)-l);}
                double rate=-tl/tt;
                // The oldest pair falls slower than the others: still the cruise.
                if(rate<=0 || Fall(some[0],some[1])<.7*Fall(some[1],some.Last()) || some.Any(x=>Math.Abs(Math.Log(x.Value)-(l-rate*(x.Key/1000.0-t)))>.35))continue;
                double left=Math.Log(some.Last().Value/ExitMps)/rate-(now-some.Last().Key)/1000.0;
                return left>0?left:0;
            }
            return null;
        }
        static double Fall(KeyValuePair<long,double> a,KeyValuePair<long,double> b){return Math.Log(a.Value/b.Value)/(b.Key-a.Key);}
        Event Arrived(Look o){
            if(o.Enemies==null){
                if(o.At-endedAt<ListMs){Close=true;return null;}
                // Whoever was on the list before is at the old place.
                Present=false;streak=0;endedAt=null;
                bool known=explained && o.Blank;
                explained|=o.Blank;
                return new Event{Kind=Kind.WarpEnd,At=o.At,List=o.Blank?List.Blank:List.Unread,Known=known};
            }
            if(Present || streak>0){
                // Told before, or the next picture will tell.
                if(Present)endedAt=null;
                return null;
            }
            if(empties<2){Close=true;return null;}
            endedAt=null;
            return new Event{Kind=Kind.WarpEnd,At=o.At,Players=o.Pilots!=null,List=o.TabShows || HugePanelReader.SameTab(o.Tab,enemyTab)?List.Empty:List.Unproven};
        }
    }

    // The words of a message. Facts from the screen and no advice.
    static class WakeWords {
        internal const string Mark="[EveOS] ";
        const string Blank="На открытой вкладке Overview нет колонки Militia, врагов по ней EveOS не распознаёт. Пока открыта такая вкладка, буду сообщать только о выходе из варпа.";
        static readonly CultureInfo ru=new CultureInfo("ru-RU");
        // lateMs: how old the picture is by now.
        internal static string Say(WakeRule.Event e,long lateMs){
            if(e.Kind==WakeRule.Kind.WarpEnd)
                return Mark+"Корабль вышел из варпа."+(e.List==WakeRule.List.Blank?e.Known?"":" "+Blank:" "+(
                    e.List==WakeRule.List.Unread?"Открытая вкладка Overview не читается, есть ли враги, неизвестно.":
                    !e.Players?"На открытой вкладке Overview враждебных NPC не видно"+(e.List==WakeRule.List.Unproven?", но она ещё ни разу их не показывала":"")+". Игроков по ней EveOS не распознаёт, есть ли враги среди них, неизвестно.":
                    e.List==WakeRule.List.Unproven?"В открытой вкладке Overview врагов не видно, но она ещё ни разу их не показывала.":"В Overview врагов нет."));
            if(e.Kind==WakeRule.Kind.Inbound || e.Kind==WakeRule.Kind.Landed)return Mark+Pilots(e);
            string text=Mark+(e.Unsure?"В Overview пилот, сторона не распознана: ":"В Overview враг: ")+e.Rows+" "+Rows(e.Rows)+", "+
                (e.NearestM.HasValue?(e.Unread>0?"ближайший из прочитанных ":"ближайший ")+Distance(e.NearestM.Value):"дистанция не прочитана")+".";
            if(!e.InWarp)return text;
            if(!e.ExitS.HasValue)return text+" Корабль ещё в варпе.";
            double left=e.ExitS.Value-lateMs/1000.0;
            return text+(left<.5?" Корабль выходит из варпа.":" Корабль ещё в варпе, до выхода около "+Math.Round(left)+" с.");
        }
        static string Pilots(WakeRule.Event e){
            bool one=e.Rows==1,landed=e.Kind==WakeRule.Kind.Landed;
            return (e.Unsure?one?"Пилот, сторона не распознана,":"Пилоты, сторона не распознана,":one?"Вражеский пилот":"Вражеские пилоты")+
                (landed?one?" вышел из варпа: ":" вышли из варпа: ":one?" в варпе, приближается: ":" в варпе, приближаются: ")+
                (one?"":e.Rows+", ближайший "+(e.NearestM.HasValue && e.Unread>0?"из прочитанных ":""))+
                (e.NearestM.HasValue?Distance(e.NearestM.Value):"дистанция не прочитана")+
                (!landed?"":", "+(one?"":"его ")+(e.SpeedMps.HasValue?"скорость "+e.SpeedMps.Value.ToString("N0",ru).Replace('\u00a0',' ')+" м/с":"скорость не прочитана"))+".";
        }
        static string Rows(int n){
            int d=n%10,h=n%100;
            return d==1 && h!=11?"строка":d>=2 && d<=4 && (h<12 || h>14)?"строки":"строк";
        }
        static string Distance(int m){
            return m>=10000?(m/1000).ToString("N0",ru).Replace('\u00a0',' ')+" км":(m/1000.0).ToString("0.0",ru)+" км";
        }
    }
}
#endif
