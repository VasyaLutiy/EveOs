using System;
using System.Collections.Generic;
using System.Linq;

namespace EveOS
{
    // "Do not let anyone closer than N km", rule one: being chased. Decision
    // only: no pixels, no clock, no input. It is not wired into any mission.
    // Every Overview row given here counts as an enemy, the caller filters with
    // Enemies. A tab shows only what its filter lists, so an empty table never
    // means that nobody is there.
    //
    // Two questions, answered apart. Is there a threat: any enemy, also a
    // structure and one whose numbers are unread. Is somebody catching up: only
    // ships with numbers, since structures cannot move.
    //
    // Names repeat, so identity is run-local:
    // - An enemy is its distance carried forward by radial speed. The selection
    //   highlight decides between two that pass within 500 m. Otherwise the
    //   identity ends instead of being guessed.
    // - A click on a row or a card gives the order and moves the selection. An
    //   order from the menu of a card leaves another row selected (recorded).
    //   So the selected row is the addressee only if the client asked for a
    //   target before, if the selection moved there with the order, or if the
    //   only locked card is its. A selection that changes later may be a new
    //   order, so the addressee becomes unknown.
    // - Without any click the order "Keeping at Range" still tells: it is on
    //   the only enemy of the list, or on the only row with the name it shows.
    // - A card belongs to an enemy when its late distance fits only that one.
    sealed class ChaseRule
    {
        // The recorded turn plus acceleration took about 4 s and cost 6 km.
        internal const int TurnMs=4000;
        // The server corrects the course once per tick. MWD is decided only on
        // frames after a new Keep and not before this tick is over (operator).
        internal const int TickMs=1000;
        // Activation was confirmed 1,922 ms after the key (#31).
        internal const int MwdStartMs=2000;
        // One cycle. With auto-repeat off it ends by itself, and the icon glowed
        // for 9.9-11.7 s. A longer glow without a gap is auto-repeat, where a
        // second press switches the MWD off. A short glow proves nothing.
        internal const int CycleMs=10000,RepeatMs=12500;
        // Below the 219 m/s of a cruising NPC, above radial noise around zero.
        internal const int MinClosing=150;
        // One capacitor limit for every MWD press, as in CombatExecutor.
        internal const int MinCapacitorPct=40;
        // Unread values may bridge this long, as in CardTracker.
        internal const int GapMs=CardTracker.GapMs;
        // Overview repaints about twice a second. The same picture taken twice
        // is one reading, unless a repaint had time to change it.
        internal const int RefreshMs=600;
        // Radial is late or unread at high speed. Slope of distance instead.
        internal const int SlopeMinMs=1500,SlopeMaxMs=2600;
        // From here on the client prints whole kilometres.
        internal const int WholeKmFrom=10000,Km=1000;
        // Cards repaint once a second or slower and show an older distance.
        internal const int CardLagMs=2500;
        // Advantage before another enemy becomes the threat, as in PveManeuver.
        internal const int SwitchM=2000;
        // Closing faster than the enemy flies is our own speed. Radial and
        // Velocity repaint apart, so it has to last two radial periods.
        internal const int OwnShareMps=100,TowardMs=2000;
        // More than one step of whole kilometres. The highlight outweighs that
        // margin only for two enemies within 500 m of each other.
        const int IdentityMarginM=1500,SelectionM=2000;

        // Any order moves the ship. One slower than this part of its cruise
        // speed long after the last caption follows none.
        internal const int StandPart=10;
        // No caption on a ship under way means that the operator steers by hand.
        // Not proven while the ship may only be coasting: this long after MWD
        // went out, or after "Ship Stopping" was seen (2,600 to 700 m/s took 5 s).
        internal const int CoastMs=2000,StopMs=15000;
        // A speed held this long within one percent, with the MWD dark in every
        // frame, is a cruise speed.
        internal const int SteadyMs=3000;

        internal enum Act { None, Keep, Mwd, TellPilot }
        internal enum Propulsion { Unknown, Mwd, Afterburner }

        // Stations, gates and wrecks are not red. Null rows stay null, an enemy
        // whose icon is covered is missing here.
        internal static OverviewContact[] Enemies(OverviewContact[] rows){
            return rows==null?null:rows.Where(r=>r.Hostile || r.Icon!=NpcIcon.Unknown).ToArray();
        }
        // What is on the list, whoever moves. Null when the list was not read,
        // Seen = 0 when it was read and shows no enemy.
        internal sealed class Presence {
            internal int Seen,Structures,DistanceUnread,Targeting,Aggressing;
            internal int? NearestM;
            internal static Presence Of(OverviewContact[] rows){
                return rows==null?null:new Presence{Seen=rows.Length,Structures=rows.Count(r=>r.Immobile==true),
                    DistanceUnread=rows.Count(r=>!r.Distance.HasValue),NearestM=rows.Min(r=>r.Distance),
                    Targeting=rows.Count(r=>r.Bracket==IncomingAggression.Locked),
                    Aggressing=rows.Count(r=>r.Bracket==IncomingAggression.Aggressing)};
            }
            internal object Report(){
                return new {seen=Seen,structures=Structures,distanceUnread=DistanceUnread,nearestM=NearestM,
                    targeting=Targeting,aggressing=Aggressing};
            }
        }

        internal sealed class Intent {
            internal Intent(){LimitM=30000;AllowKeep=AllowMwd=true;}
            internal int LimitM {get;set;}
            internal bool AllowKeep {get;set;}
            internal bool AllowMwd {get;set;}
            // What this ship does without MWD, until the screen tells better.
            internal int CruiseMps {get;set;}
            // Told by the caller for this ship and fit. Nothing is learned then.
            internal bool CruiseKnown {get;set;}
            // The module is meant to stay on, so a long burn is no news.
            internal bool StaysOn {get;set;}
            // A scrambler switches an MWD off, not an afterburner.
            internal Propulsion Propulsion {get;set;}
            // A setting of the module in the client, null when nobody told. The
            // operator keeps it off: each further cycle is decided here.
            internal bool? MwdAutoRepeat {get;set;}
            // On the clock of the captures.
            internal long Until {get;set;}
        }
        // One capture. Null always means unread, never zero and never "no".
        internal sealed class Observation {
            internal long At {get;set;}
            internal OverviewContact[] Rows {get;set;}
            internal TargetCard[] Cards {get;set;}
            internal string Mode {get;set;}
            // Tells another order, which addresses no enemy, from an unread one.
            internal HugePanelReader.CaptionState Caption {get;set;}
            // The other order is to stop.
            internal bool Stopping {get;set;}
            internal int? RangeM {get;set;}
            internal int? RangeKm {get{return RangeM/Km;} set{RangeM=value*Km;}}
            internal int? OwnMps {get;set;}
            internal bool? MwdOn {get;set;}
            // No sensor yet. Unknown does not forbid MWD, a known value does.
            internal bool? Scrambled {get;set;}
            internal int? CapacitorPct {get;set;}
        }
        internal sealed class Proposal {
            internal Act Act;
            internal string Reason;
            internal long At;
            internal int? Enemy,CardRef,Slot,DistanceM,ClosingMps,ForecastM,EnemyMps,OwnMps,RangeM;
            // False when Enemy is only the nearest or the unread one.
            internal bool IsThreat;
            internal string ClosingFrom,EnemyFrom,OrderOn="unknown";
            // off, cycle, on or unread. When the next press is possible, null
            // when it already is or when nobody can tell: with auto-repeat on
            // or unknown a lit MWD does not end by itself.
            internal string Mwd="unread";
            internal long? MwdReadyAt;
            internal bool? MwdAutoRepeat;
            // What counts as our speed without MWD at this moment.
            internal int CruiseMps;
            // No reading gives a bearing. Only our own share of the closing
            // speed can prove that the ship flies towards another enemy.
            internal string Direction="unknown";
            internal Presence Threats;
            internal object Report(){
                return new {act=Act.ToString(),reason=Reason,atMs=At,enemyRef=Enemy,cardRef=CardRef,slot=Slot,
                    distanceM=DistanceM,closingMps=ClosingMps,closingFrom=ClosingFrom,forecastM=ForecastM,
                    enemyMps=EnemyMps,enemyFrom=EnemyFrom,ownMps=OwnMps,cruiseMps=CruiseMps,
                    mwd=Mwd,mwdReadyAtMs=MwdReadyAt,mwdAutoRepeat=MwdAutoRepeat,rangeM=RangeM,orderOn=OrderOn,direction=Direction,
                    threats=Threats==null?null:Threats.Report()};
            }
        }
        // What the rule thought, for a later summary to the pilot. A Decision is
        // every proposal and every change of the reason for having none, a
        // Threat every other enemy, or nobody, that is now the one to watch.
        internal enum Kind { Decision, Threat }
        internal sealed class Record {
            internal Kind Kind;
            internal long At;
            internal int? Enemy,Before;
            internal Proposal Facts;
        }
        internal sealed class Track {
            internal int Ref,Distance;
            internal OverviewContact Row;
            internal long ReadAt,SpeedAt;
            internal int? Speed,Closing;
            internal string From;
            internal long? TowardSince,ApartSince;
            // A structure. Its speed columns may be covered on a later frame.
            internal bool Still;
            // What was already proposed about this dash.
            internal readonly HashSet<string> Said=new HashSet<string>();
            internal readonly List<KeyValuePair<long,int>> Past=new List<KeyValuePair<long,int>>();
            internal int Forecast(int ms){return Distance-(int)((long)(Closing??0)*ms/1000);}
        }

        readonly Intent intent;
        readonly CardTracker cards=new CardTracker();
        // Card reference to enemy reference.
        readonly Dictionary<int,int> links=new Dictionary<int,int>();
        List<Track> tracks=new List<Track>();
        // Enemies whose identity ended a moment ago.
        readonly List<Track> ended=new List<Track>();
        int nextRef;
        long? last;
        long rowsAt;

        // The order of this frame, null when unread, and the last known one.
        string order,mode;
        // Since when nothing is written, and the last look at two headings.
        long? bareAt,stopAt,steerAt;
        // Since when Keep is written. A held key shows it for one frame.
        long? keepAt;
        long modeAt,ownAt;
        int? rangeM,addressee,settling,own,selection;
        // The highest steady speed seen without MWD, or the one that was given.
        int cruise;
        int steady;
        bool learned;
        long? steadyAt;
        long? fleeingSince,cycleAt,pressedAt,burnAt,litAt,endedAt,askedAt;
        bool lit,askedKeep,saidBurning,saidRepeat,selectionRead,settleLate;
        bool? autoRepeat;

        // The enemy that chases the ship under its Keep, seen on two pictures.
        int? chaser;
        string chasePicture;

        // Enemies on the list, from the first frame until it stayed without any.
        long? presentAt,emptyAt;
        string presentPicture;
        bool saidPresent;

        string wanted,picture;
        long wantedAt,wantedSeen;
        long? issuedAt,selectedAt,movedAt;

        internal const int RecordLimit=256;
        readonly Queue<Record> records=new Queue<Record>();
        string thought;
        int? threatRef;
        // Records dropped because nobody took them in time.
        internal int Lost {get;private set;}
        internal Record[] TakeRecords(){
            var all=records.ToArray();
            records.Clear();
            return all;
        }
        void Note(Kind kind,Proposal p,int? before){
            if(records.Count==RecordLimit){records.Dequeue();Lost++;}
            records.Enqueue(new Record{Kind=kind,At=p.At,Enemy=p.Enemy,Before=before,Facts=p});
        }

        internal ChaseRule(Intent order){
            if(order==null || order.LimitM<=0 || order.CruiseMps<=0)throw new ArgumentException("invalid_intent");
            intent=order;autoRepeat=order.MwdAutoRepeat;cruise=order.CruiseMps;
        }

        // The caller has seen its own Keep gesture confirmed. From one Keep to
        // another the caption does not change, so frames alone cannot tell.
        // at is the end of the gesture on the clock of the captures.
        internal void KeepConfirmed(int cardRef,long at){
            int enemy;
            if(!links.TryGetValue(cardRef,out enemy))return;
            mode="E";addressee=enemy;settling=null;fleeingSince=null;
            issuedAt=at;wanted=null;
            KeepFailed();
        }
        // One dash asks for Keep once. Only the caller knows that the gesture
        // did not work out and that it is worth another proposal.
        internal void KeepFailed(){
            foreach(var t in tracks.Concat(ended))t.Said.Remove("Keep");
        }

        // For another skill on the same frames, see HoldDistance: who is who and
        // whom the order addresses. Valid after Observe, to be read only.
        internal IEnumerable<Track> Known {get{return tracks;}}
        internal CardTracker.Track[] Locked {get{return cards.Tracks;}}
        internal int? EnemyOf(int cardRef){int enemy;return links.TryGetValue(cardRef,out enemy)?enemy:(int?)null;}
        internal int[] Fitting(int cardM){return tracks.Where(t=>Fits(t,cardM,last.Value)).Select(t=>t.Ref).ToArray();}
        // Null when it was not read on this frame.
        internal string Order {get{return order;}}
        internal int? OrderRangeM {get{return rangeM;}}
        internal int? OrderOn {get{return addressee;}}
        internal int? Selection {get{return selection;}}

        internal Proposal Observe(Observation o){
            if(last.HasValue && o.At<=last)return new Proposal{At=o.At,Reason="stale_frame"};
            bool gap=o.At-last>GapMs;
            last=o.At;
            FollowModule(o);
            if(o.OwnMps.HasValue){own=o.OwnMps;ownAt=o.At;}
            else if(o.At-ownAt>GapMs)own=null;
            LearnCruise(o,gap);
            Track[] seen=null;
            if(o.Rows!=null)seen=FollowRows(o.Rows,o.At);
            else if(o.At-rowsAt>GapMs){ended.AddRange(tracks);tracks.Clear();}
            order=o.Mode;
            bool steered=Steered(o);
            if(order==null && o.Caption==HugePanelReader.CaptionState.Other)order=o.Stopping?"other":"manual";
            // The client hides the caption of a ship that stands still.
            if(order==null && !Asking(o) && !Bridged(o) && own*StandPart<cruise)order="none";
            if(order==null && steered)order="manual";
            FollowOrder(o,seen);
            FollowCards(o);
            var p=Evaluate(o,seen);
            p.At=o.At;p.OwnMps=own;p.CruiseMps=cruise;
            long? ready=pressedAt>cycleAt || !cycleAt.HasValue?pressedAt+CycleMs:cycleAt+CycleMs;
            p.MwdReadyAt=ready>o.At && (!lit || autoRepeat==false)?ready:null;
            p.MwdAutoRepeat=autoRepeat;
            p.Mwd=!o.MwdOn.HasValue?"unread":o.MwdOn.Value?"on":ready>o.At?"cycle":"off";
            bool nobody=p.Reason=="nobody_closing" || p.Reason=="far_enough" || p.Reason=="clear";
            if(nobody?threatRef.HasValue:p.IsThreat && p.Enemy!=threatRef){
                int? before=threatRef;
                threatRef=nobody?null:p.Enemy;
                Note(Kind.Threat,p,before);
                records.Last().Enemy=threatRef;
            }
            // Never instead of a proposal. Nobody but the pilot may switch it off.
            if(!intent.StaysOn && p.Act==Act.None && seen!=null && o.MwdOn==true && autoRepeat==true){
                if(intent.MwdAutoRepeat!=true && !saidRepeat)Say(p,"mwd_auto_repeat");
                else if(!saidBurning && seen.Length>0 && !p.IsThreat && seen.All(t=>t!=null && t.ReadAt==o.At && t.Distance>=intent.LimitM))
                    Say(p,"mwd_keeps_running");
            }
            p=Announce(Confirm(p,o,gap),o);
            p.Threats=Presence.Of(o.Rows);
            string now=p.Act+"/"+p.Reason+"/"+p.Enemy;
            if(p.Act!=Act.None || now!=thought)Note(Kind.Decision,p,null);
            thought=now;
            return p;
        }

        // Two different pictures must ask for the same thing about one enemy. An
        // unread frame between them neither confirms nor contradicts.
        Proposal Confirm(Proposal p,Observation o,bool gap){
            if(p.Act==Act.None){
                if(!p.Reason.EndsWith("_unread"))wanted=null;
                return p;
            }
            // The chase was confirmed while the last cycle burned. The ship loses
            // half of its speed within two seconds, one fresh frame is enough.
            if(p.Reason=="next_cycle" && chaser==p.Enemy && !(o.At-issuedAt<TickMs)){
                pressedAt=o.At;
                return p;
            }
            string news=p.Act==Act.TellPilot?p.Reason:p.Act.ToString();
            // Identities do not last in a crowd. That somebody comes, does.
            string key=news+(p.Act==Act.TellPilot?"":"/"+p.Enemy+"/"+p.CardRef);
            string now=Picture(o.Rows);
            bool again=!gap && key==wanted && o.At-wantedSeen<=GapMs;
            wantedSeen=o.At;
            if(!again){
                wanted=key;picture=now;wantedAt=o.At;
                return Hold(p,"confirm_again");
            }
            if(now==picture && o.At-wantedAt<RefreshMs)return Hold(p,"confirm_again");
            if(p.Act==Act.Mwd){
                if(o.At-issuedAt<TickMs)return Hold(p,"course_correcting");
                pressedAt=o.At;
                // The pilot knows of it now.
                tracks.First(t=>t.Ref==p.Enemy).Said.Add("manual_course");
                return p;
            }
            if(news=="mwd_auto_repeat"){saidRepeat=true;return p;}
            if(news=="mwd_keeps_running"){saidBurning=true;return p;}
            var enemy=tracks.First(t=>t.Ref==p.Enemy);
            // This one is about the order, not about the enemy. Say it once.
            if(news=="keep_target_unknown"){
                if(askedKeep || enemy.Said.Contains("Keep"))return Hold(p,"told");
                askedKeep=true;
            }
            if(!enemy.Said.Add(news))return Hold(p,p.Act==Act.Keep?"keep_proposed":"told");
            // One message covers everybody who comes at that moment.
            if(news=="not_locked")foreach(var t in tracks.Where(t=>!t.Still && t.Closing>=MinClosing && t.Forecast(TurnMs)<intent.LimitM))t.Said.Add(news);
            return p;
        }
        // Somebody hostile is there. Said once, on the second picture, and not
        // when a proposal about one of them has just been made. A list without
        // enemies ends it only after a while, an unread list never does.
        Proposal Announce(Proposal p,Observation o){
            if(o.Rows==null || o.At>=intent.Until)return p;
            if(o.Rows.Length==0){
                emptyAt=emptyAt??o.At;
                if(o.At-emptyAt>=TurnMs){presentAt=null;saidPresent=false;}
                return p;
            }
            emptyAt=null;
            string now=Picture(o.Rows);
            if(!presentAt.HasValue){presentAt=o.At;presentPicture=now;}
            if(p.Act!=Act.None)saidPresent=true;
            if(saidPresent || now==presentPicture && o.At-presentAt<RefreshMs)return p;
            saidPresent=true;
            var nearest=tracks.OrderBy(t=>t.Distance).FirstOrDefault();
            if(!p.Enemy.HasValue && nearest!=null)Describe(p,nearest,o);
            return Say(p,"threat_present");
        }
        static string Picture(OverviewContact[] rows){
            return String.Join(";",rows.Select(r=>r.Distance+","+r.Velocity+","+r.Radial+","+r.Selected));
        }
        static Proposal Hold(Proposal p,string reason){p.Act=Act.None;p.Reason=reason;return p;}

        // A course the operator gave by hand, also one to a gate. Keep would end
        // it. The client shows "Aligning" for a second and then nothing.
        bool Steered(Observation o){
            bool bare=o.Caption==HugePanelReader.CaptionState.None;
            if(!bare && o.Caption!=HugePanelReader.CaptionState.Unread)bareAt=null;
            if(o.Caption==HugePanelReader.CaptionState.Other){
                // Another course. MWD waits for the turn, as after a new Keep.
                if(o.Stopping)stopAt=o.At;
                else{if(!(o.At-steerAt<=GapMs))issuedAt=o.At;steerAt=o.At;stopAt=null;}
            }
            else if(o.Mode!=null)stopAt=null;
            if(!bare)return false;
            bareAt=bareAt??o.At;
            if(!own.HasValue || own*StandPart<cruise || o.At-stopAt<StopMs)return false;
            return mode=="manual" || !Bridged(o) && o.At-bareAt>=TickMs && !(o.At-endedAt<CoastMs);
        }
        // The client waits for a target, somebody is giving an order right now.
        static bool Asking(Observation o){return o.Caption==HugePanelReader.CaptionState.Prompt;}
        // The caption was read a moment ago.
        bool Bridged(Observation o){return mode!=null && o.At-modeAt<=GapMs;}

        Proposal Evaluate(Observation o,Track[] seen){
            var p=new Proposal();
            if(o.At>=intent.Until)return Hold(p,"intent_expired");
            if(seen==null)return Hold(p,"overview_unread");
            if(seen.Length==0)return Hold(p,"no_rows_visible");
            // From here on only who can come. An unread ship could be the nearest.
            var ships=seen.Where((t,i)=>t==null?o.Rows[i].Immobile!=true:!t.Still).ToArray();
            if(ships.Length==0)return Hold(p,"structures_only");
            if(ships.Any(t=>t==null || o.At-t.ReadAt>GapMs))return Hold(p,"distance_unread");

            var ordered=mode=="E"?tracks.FirstOrDefault(t=>t.Ref==addressee):null;
            bool fleeing=fleeingSince.HasValue && o.At-fleeingSince>=TurnMs;
            // Whoever comes is a candidate, even if only we are the one coming.
            var coming=ships.Where(t=>t.Closing>=MinClosing)
                .OrderBy(t=>t.Distance<=intent.LimitM?0:(double)(t.Distance-intent.LimitM)/t.Closing.Value)
                .ThenBy(t=>t.Forecast(TurnMs)).ToArray();
            var threat=coming.FirstOrDefault();
            var ahead=fleeing?coming.FirstOrDefault(t=>t!=ordered && t.TowardSince.HasValue &&
                o.At-t.TowardSince>=TowardMs && t.Forecast(TurnMs)<intent.LimitM):null;
            // A cycle has just ended. The distance still grows, but only by the
            // speed that is now being lost. Decide again before it is gone.
            if(ahead==null && ordered!=null && order!=null && (threat==null || threat==ordered) &&
                ordered.Speed>cruise && o.At-endedAt<=TurnMs){
                Describe(p,ordered,o);
                if(ordered.Distance<intent.LimitM+SwitchM || p.ForecastM<intent.LimitM){
                    p.IsThreat=true;
                    return rangeM.HasValue?Press(p,o,ordered,"next_cycle"):Hold(p,"range_unread");
                }
                if(ordered.Closing<=0)return Hold(p,"clear");
            }
            var blind=ships.FirstOrDefault(t=>!t.Closing.HasValue && (threat==null || t.Distance<threat.Distance));
            if(blind!=null){Describe(p,blind,o);return Hold(p,"closing_unread");}
            if(threat==null){
                Describe(p,ships.OrderBy(t=>t.Distance).First(),o);
                return Hold(p,"nobody_closing");
            }
            // Running from one of two neighbours is running from both. Do not
            // swap the order each time they swap places.
            if(ordered!=null && ordered!=threat && fleeingSince.HasValue && coming.Contains(ordered) &&
                ordered.Forecast(TurnMs)<threat.Forecast(TurnMs)+SwitchM)threat=ordered;
            if(ahead!=null){
                Describe(p,ahead,o);p.IsThreat=true;
                p.Direction="toward_other";
                return Say(p,"between_enemies");
            }
            // Somebody slow and near must not hide a fast one behind.
            Proposal first=null;
            foreach(var t in new[]{threat}.Concat(coming.Where(t=>t!=threat))){
                if(ships.Any(b=>!b.Closing.HasValue && b.Distance<t.Distance))break;
                var one=Judge(o,t,ordered,fleeing,t==threat);
                if(first!=null && one.Reason=="far_enough")break;
                if(one.Reason!="slow_enemy" && !(one.Act==Act.TellPilot && one.Reason=="keep_target_unknown"))return one;
                first=first??one;
            }
            return first??Hold(p,"closing_unread");
        }

        Proposal Judge(Observation o,Track threat,Track ordered,bool fleeing,bool nearest){
            var p=new Proposal();
            Describe(p,threat,o);
            if(p.ForecastM>=intent.LimitM)return Hold(p,"far_enough");
            p.IsThreat=true;
            if(order==null && (Asking(o) || !Bridged(o)))return Hold(p,"order_unread");
            // An order was given just now. See whom it addresses first.
            if(settling.HasValue)return Hold(p,"order_settling");

            // The enemy's own speed, or what must be left of the closing speed.
            // Such a remainder is a lower bound: it can prove fast, never slow.
            // It adds our speed only when we fly away and still do not gain.
            int? speed=threat.Speed;
            if(!speed.HasValue && own.HasValue){
                bool gains=fleeing && ordered==threat && threat.Past[0].Value>=threat.Distance;
                int least=threat.Closing.Value+(gains?own.Value:-own.Value);
                if(least>cruise){speed=least;p.EnemyFrom="closing";}
            }
            p.EnemyMps=speed;
            bool fast=speed>cruise;
            if(!fast && !nearest)return Hold(p,"slow_enemy");
            return ordered==threat?Run(p,o,threat,fast,fleeing):mode=="manual"?Steer(p,o,threat,fast):Turn(p,o,threat,ordered,fast);
        }

        // The operator holds the course. Nothing here may take it away, so Keep
        // is out. MWD only makes the same course faster, which helps if it leads
        // away: a chaser flies at us, and what is missing of its speed in the
        // closing speed is our flight. More than our whole speed missing means
        // that it does not fly at us, and nothing follows from that.
        Proposal Steer(Proposal p,Observation o,Track threat,bool fast){
            if(!fast)return Hold(p,p.EnemyMps.HasValue?"slow_enemy":"speed_unread");
            // Both speeds are late while the ship picks up speed.
            if(o.MwdOn==true && o.At-cycleAt<TurnMs)return Hold(p,"mwd_running");
            int? ours=threat.Row.Velocity+threat.Row.Radial;
            bool away=2*own>=cruise && 2*ours>=own && ours<=own+OwnShareMps;
            if(!away)return Say(p,"manual_course");
            p.Direction="away";
            if(tracks.Any(t=>t!=threat && t.Row.Radial.HasValue && t.Row.Velocity.HasValue &&
                t.Closing>=t.Row.Velocity+OwnShareMps && t.Forecast(TurnMs)<intent.LimitM))return Say(p,"between_enemies");
            return Press(p,o,threat,"outrun");
        }

        // Keep at Range is not on the threat, or nobody can tell that it is.
        Proposal Turn(Proposal p,Observation o,Track threat,Track ordered,bool fast){
            // Keep already flies away from another enemy, which stays nearer
            // than the threat will be. A turn may bring us back to that one.
            bool leaving=ordered!=null && fleeingSince.HasValue && ordered.Distance<threat.Forecast(TurnMs)+SwitchM;
            bool pulled=addressee.HasValue && addressee!=threat.Ref && (mode=="E" || mode=="W") && !leaving;
            if(!fast && !pulled){
                if(mode=="E" && !addressee.HasValue)return Say(p,"keep_target_unknown");
                // Our own flight towards a slow enemy is not a chase.
                return Hold(p,p.EnemyMps.HasValue?"slow_enemy":"speed_unread");
            }
            if(leaving)return Say(p,"between_enemies");
            if(o.Cards==null)return Hold(p,"cards_unread");
            var card=cards.Tracks.FirstOrDefault(c=>links.ContainsKey(c.Ref) && links[c.Ref]==threat.Ref);
            if(card==null){
                // Some card may still be this enemy's. Do not call it unlocked.
                return o.Cards.Length>links.Count?Hold(p,"card_unclear"):Say(p,"not_locked");
            }
            if(card.Card.Covered)return Hold(p,"card_covered");
            if(!intent.AllowKeep)return Say(p,"keep_not_allowed");
            p.CardRef=card.Ref;p.Slot=card.Card.Slot;
            p.Act=Act.Keep;
            p.Reason=pulled?"order_on_other":mode=="E"?"keep_target_unknown":"no_keep_order";
            return p;
        }

        // Keep at Range is on the threat. Is flying away fast enough?
        Proposal Run(Proposal p,Observation o,Track threat,bool fast,bool fleeing){
            if(order==null)return Hold(p,"order_unread");
            if(!rangeM.HasValue)return Hold(p,"range_unread");
            int range=rangeM.Value;
            if(threat.Distance>range && range<intent.LimitM)return Say(p,"range_below_limit");
            if(!fast)return Hold(p,p.EnemyMps.HasValue?"slow_enemy":"speed_unread");
            // Coasting after a cycle. Our speed says nothing before the turn is
            // over: until then it belongs to the old course.
            if(o.MwdOn==false && fleeing && !own.HasValue)return Hold(p,"own_speed_unread");
            if(o.MwdOn==false && fleeing && own>=p.EnemyMps)return Hold(p,"still_faster");
            return Press(p,o,threat,"outrun");
        }
        // Never while it is lit: with auto-repeat that would switch it off.
        Proposal Press(Proposal p,Observation o,Track threat,string reason){
            if(!o.MwdOn.HasValue)return Hold(p,"mwd_unread");
            if(o.MwdOn.Value)return Hold(p,"mwd_running");
            // The edge was seen up to one frame late.
            if(o.At-cycleAt<CycleMs-TickMs || o.At-pressedAt<CycleMs)return Hold(p,"mwd_cycle");
            // Beyond its range Keep flies towards the enemy, and so would MWD.
            if(threat.Forecast(MwdStartMs)>rangeM)return Hold(p,"order_still_approaches");
            if(o.Scrambled==true && intent.Propulsion!=Propulsion.Afterburner)return Say(p,"scrambled");
            if(o.CapacitorPct<MinCapacitorPct)return Say(p,"capacitor_low");
            if(!intent.AllowMwd)return Say(p,"mwd_not_allowed");
            p.Act=Act.Mwd;p.Reason=reason;
            return p;
        }
        static Proposal Say(Proposal p,string reason){p.Act=Act.TellPilot;p.Reason=reason;return p;}
        void Describe(Proposal p,Track t,Observation o){
            p.Enemy=t.Ref;p.DistanceM=t.Distance;p.ClosingMps=t.Closing;p.ClosingFrom=t.From;
            p.ForecastM=t.Forecast(TurnMs);p.EnemyMps=t.Speed;p.EnemyFrom=t.Speed.HasValue?"velocity":null;
            p.RangeM=rangeM;
            p.OrderOn=order==null?"unread":o.Mode==null?"nobody":!addressee.HasValue?"unknown":addressee==t.Ref?"threat":"other";
        }

        // A lower speed may be a web or a lowered throttle, so the highest one
        // counts. Beyond half and twice the given speed it is no cruise speed.
        void LearnCruise(Observation o,bool gap){
            if(intent.CruiseKnown)return;
            if(gap || o.MwdOn!=false){steadyAt=null;return;}
            if(!o.OwnMps.HasValue)return;
            if(!steadyAt.HasValue || Math.Abs(o.OwnMps.Value-steady)*100>steady){steadyAt=o.At;steady=o.OwnMps.Value;return;}
            if(o.At-steadyAt<SteadyMs || 2*steady<intent.CruiseMps || steady>2*intent.CruiseMps)return;
            if(!learned || steady>cruise)cruise=steady;
            learned=true;
        }

        void FollowModule(Observation o){
            if(!o.MwdOn.HasValue)return;
            if(o.MwdOn.Value && !lit)cycleAt=o.At;
            // Longer without a look, and a new press could hide in between.
            if(o.MwdOn.Value && !(lit && o.At-litAt<=TickMs))burnAt=o.At;
            if(lit && !o.MwdOn.Value)endedAt=o.At;
            lit=o.MwdOn.Value;
            if(!lit){saidBurning=false;return;}
            endedAt=null;
            // A cycle seen since the last press answers for that press.
            if(cycleAt>pressedAt)pressedAt=null;
            litAt=o.At;
            if(o.At-burnAt>=RepeatMs)autoRepeat=true;
        }

        // Returns the track of every row, null for a row that has no identity.
        Track[] FollowRows(OverviewContact[] rows,long at){
            var old=at-rowsAt>GapMs?new List<Track>():tracks;
            long ms=at-rowsAt;
            rowsAt=at;
            bool selection=rows.Count(r=>r.Selected)==1 && old.Count(t=>t.Row.Selected)==1;
            var seen=new Track[rows.Length];
            Func<Track,OverviewContact,int> cost=(t,r)=>{
                // What moves is no structure, and a ship does not become one.
                if(r.Immobile.HasValue && r.Immobile!=t.Still && t.Row.Immobile.HasValue)return int.MaxValue/2;
                int step=Math.Abs(t.Distance-(int)((t.Closing??0)*ms/1000)-r.Distance.Value);
                return step>CardTracker.StepM?int.MaxValue/2:step+(selection && t.Row.Selected!=r.Selected?SelectionM:0);
            };
            // Accept only a pair that is clearly the best for both sides.
            for(bool more=true;more;){
                more=false;
                foreach(var t in old.Where(x=>!seen.Contains(x)).ToArray())for(int i=0;i<rows.Length;i++){
                    if(seen[i]!=null || !rows[i].Distance.HasValue)continue;
                    int c=cost(t,rows[i]);
                    if(c>=int.MaxValue/2 ||
                        Enumerable.Range(0,rows.Length).Any(j=>j!=i && seen[j]==null && rows[j].Distance.HasValue &&
                            cost(t,rows[j])<c+IdentityMarginM) ||
                        old.Any(x=>x!=t && !seen.Contains(x) && cost(x,rows[i])<c+IdentityMarginM))continue;
                    seen[i]=t;more=true;
                    break;
                }
            }
            // One row without a distance is the one enemy left over.
            var rest=old.Where(t=>!seen.Contains(t)).ToArray();
            if(rest.Length==1 && rows.Length==old.Count && seen.Count(t=>t==null)==1){
                int i=Array.IndexOf(seen,null);
                if(!rows[i].Distance.HasValue)seen[i]=rest[0];
            }
            for(int i=0;i<rows.Length;i++){
                if(seen[i]==null && rows[i].Distance.HasValue)seen[i]=new Track{Ref=++nextRef};
                if(seen[i]!=null)Update(seen[i],rows[i],at);
            }
            // An identity that ends does not end the dash. Whoever may be that
            // enemy is not news again.
            ended.AddRange(tracks.Where(t=>!seen.Contains(t)));
            ended.RemoveAll(t=>at-t.ReadAt>TurnMs);
            var passed=new HashSet<Track>();
            foreach(var t in seen.Where(t=>t!=null && !old.Contains(t))){
                var from=ended.Where(e=>Math.Abs(e.Forecast((int)(at-e.ReadAt))-t.Distance)<=CardTracker.StepM).ToArray();
                foreach(var e in from)t.Said.UnionWith(e.Said);
                if(from.Length>0 && from.All(e=>e.ApartSince.HasValue))t.ApartSince=from.Max(e=>e.ApartSince);
                passed.UnionWith(from);
            }
            ended.RemoveAll(passed.Contains);
            tracks=seen.Where(t=>t!=null).ToList();
            foreach(var t in tracks.Where(t=>t.Closing.HasValue)){
                // Whoever comes back after a while starts another dash.
                if(t.Closing<MinClosing)t.ApartSince=t.ApartSince??at;
                else{
                    if(at-t.ApartSince>=TurnMs)t.Said.Clear();
                    t.ApartSince=null;
                }
            }
            return seen;
        }
        static void Update(Track t,OverviewContact row,long at){
            t.Row=row;t.Still=row.Immobile??t.Still;
            if(row.Velocity.HasValue){t.Speed=row.Velocity;t.SpeedAt=at;}
            else if(at-t.SpeedAt>GapMs)t.Speed=null;
            if(row.Distance.HasValue){
                t.Distance=row.Distance.Value;t.ReadAt=at;
                t.Past.Add(new KeyValuePair<long,int>(at,t.Distance));
            }
            t.Past.RemoveAll(x=>at-x.Key>SlopeMaxMs);
            t.Closing=null;t.From=null;
            if(row.Radial.HasValue){t.Closing=-row.Radial;t.From="radial";return;}
            if(t.Past.Count==0 || t.Past[0].Key>at-SlopeMinMs || t.ReadAt!=at)return;
            // Rounding alone can show one kilometre. Count only what exceeds it.
            int drop=t.Past[0].Value-t.Distance;
            int rounding=Math.Max(t.Past[0].Value,t.Distance)>=WholeKmFrom?Km:0;
            drop=Math.Sign(drop)*Math.Max(0,Math.Abs(drop)-rounding);
            t.Closing=(int)(drop*1000L/(at-t.Past[0].Key));t.From="distance";
        }

        void FollowOrder(Observation o,Track[] seen){
            Track selected=null;
            if(seen!=null && o.Rows.Count(r=>r.Selected)==1)selected=seen[Array.FindIndex(o.Rows,r=>r.Selected)];
            if(selected!=null && selected.Ref!=selection){
                // A new reference of the same row is not a click.
                if(selectionRead && (!selection.HasValue || tracks.Any(t=>t.Ref==selection)))movedAt=o.At;
                selection=selected.Ref;selectedAt=o.At;
            }
            if(seen!=null && !o.Rows.Any(r=>r.Selected))selection=null;
            selectionRead|=seen!=null;
            // An unread caption changes nothing while the selection stays: an
            // order given meanwhile would address the same enemy.
            if(addressee.HasValue && (tracks.All(t=>t.Ref!=addressee) || selected!=null && selected.Ref!=addressee))addressee=null;
            if(Asking(o))askedAt=o.At;
            if(order!=null){
                bool lost=mode==null || o.At-modeAt>GapMs && !(selectedAt<=modeAt);
                bool issued=!lost && (order!=mode || o.RangeM.HasValue && rangeM.HasValue && o.RangeM!=rangeM);
                if(order!=mode)rangeM=null;
                mode=order;modeAt=o.At;
                if(o.RangeM.HasValue)rangeM=o.RangeM;
                if(lost || o.Mode==null)addressee=settling=null;
                else if(issued){addressee=null;issuedAt=o.At;wanted=null;settling=selected==null?(int?)null:selected.Ref;settleLate=selected==null;}
                else if(settleLate && selected!=null && o.At-issuedAt<=GapMs){settling=selected.Ref;settleLate=false;}
                else if(selected!=null && settling.HasValue){
                    // A held key shows its hint for one frame, an order for two.
                    var only=o.Cards!=null && o.Cards.Length==1 && o.Cards[0].Active==true?cards.Tracks.FirstOrDefault():null;
                    int enemy;
                    bool its=only!=null && links.TryGetValue(only.Ref,out enemy) && enemy==settling;
                    if(settling==selected.Ref && (its || issuedAt-movedAt<=GapMs || issuedAt-askedAt<=GapMs))addressee=settling;
                    settling=null;
                }
            }
            if(order=="E" && o.At>keepAt && !settling.HasValue)Name(o,seen);
            keepAt=order=="E"?keepAt??o.At:order==null?keepAt:null;
            if(addressee.HasValue)askedKeep=false;
            var target=mode=="E"?tracks.FirstOrDefault(t=>t.Ref==addressee):null;
            if(target==null || !rangeM.HasValue || target.Distance>=rangeM)fleeingSince=null;
            else if(!fleeingSince.HasValue)fleeingSince=o.At;
            if(target==null || !(target.Speed>cruise)){chaser=null;chasePicture=null;}
            else if(seen!=null){
                string now=target.Ref+"/"+target.Distance+"/"+target.Speed+"/"+target.Closing;
                if(chasePicture!=null && now!=chasePicture)chaser=target.Ref;
                chasePicture=now;
            }
            foreach(var t in tracks){
                bool ours=fleeingSince.HasValue && t!=target && t.Row.Radial.HasValue && t.Row.Velocity.HasValue &&
                    t.Closing>=t.Row.Velocity+OwnShareMps;
                if(!ours)t.TowardSince=null;
                else if(!t.TowardSince.HasValue)t.TowardSince=o.At;
            }
        }

        // Whom the caption means, whatever is selected. Structures can be kept
        // at range too, so with one of them on the list only the name tells. Nor does
        // a list of pilots show the beacon the ship may be ordered to.
        void Name(Observation o,Track[] seen){
            if(seen==null || seen.Length==0)return;
            var named=seen.Where((t,i)=>o.Rows[i].InCaption==true).ToArray();
            Track one=null;
            if(named.Length==1 && o.Rows.All(r=>r.InCaption.HasValue))one=named[0];
            else if(seen.Length==1 && o.Rows[0].Immobile!=true && !o.Rows[0].ShipName)one=seen[0];
            if(one!=null){addressee=one.Ref;return;}
            // Another name than the caption shows.
            if(named.Length>0 && addressee.HasValue &&
                o.Rows.Where((r,i)=>seen[i]!=null && seen[i].Ref==addressee).Any(r=>r.InCaption==false))addressee=null;
        }

        // The late distance of a card against what the row has shown lately.
        static bool Fits(Track t,int cardM,long at){
            var shown=t.Past.Where(x=>at-x.Key<=CardLagMs).Select(x=>x.Value).DefaultIfEmpty(t.Distance).ToArray();
            return t.Past.Count>0 && cardM>=shown.Min()-Km && cardM<=shown.Max()+Km;
        }
        void FollowCards(Observation o){
            cards.Observe(o.Cards,o.At);
            foreach(int card in links.Keys.ToArray()){
                var c=cards.Tracks.FirstOrDefault(x=>x.Ref==card);
                var t=tracks.FirstOrDefault(x=>x.Ref==links[card]);
                if(c==null || t==null || !Fits(t,c.Distance,o.At))links.Remove(card);
            }
            for(bool more=true;more;){
                more=false;
                foreach(var c in cards.Tracks.Where(x=>!links.ContainsKey(x.Ref))){
                    var fit=tracks.Where(t=>!links.ContainsValue(t.Ref) && Fits(t,c.Distance,o.At)).ToArray();
                    if(fit.Length!=1)continue;
                    links[c.Ref]=fit[0].Ref;more=true;
                }
            }
        }
    }
}
