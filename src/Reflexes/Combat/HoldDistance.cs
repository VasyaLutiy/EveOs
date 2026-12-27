using System;
using System.Collections.Generic;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // "Hold the distance": keep one designated enemy between min and max. First
    // version, advice only: numbers in, words out, nothing here can act and no
    // mission uses it. What belongs to one ship comes from ShipPassport, what
    // belongs to one fight from Task. A value that was not read is never
    // replaced: the advice that needs it is not given and the reason is.
    //
    // The operator flies. The designated enemy is the active locked card, so
    // another active card is another assignment by the operator. When a card
    // disappears the client activates the next one itself, which is recorded
    // apart. The skill never chooses.
    //
    // Who is who and whom the order addresses comes from ChaseRule, whose own
    // proposals are not used here.
    sealed class HoldDistance
    {
        const int GapMs=ChaseRule.GapMs,TickMs=ChaseRule.TickMs,PictureMs=ChaseRule.RefreshMs;
        // Unread for this long is worth a message.
        internal const int SilentMs=3000;
        // More than one step of whole kilometres.
        const int NearerM=1000;
        const int Km=1000;

        internal enum Act { None, Keep, KeepAndModule, Module, CannotHold }

        // The corridor belongs to whoever gives the order. Nothing changes it.
        internal sealed class Task {
            internal readonly int MinM,MaxM;
            // On the clock of the captures.
            internal readonly long Until;
            internal Task(int minM,int maxM,long until){MinM=minM;MaxM=maxM;Until=until;}
            // Why this ship cannot take the order, null when it can. Of several
            // limits the shortest one decides and is named.
            internal Limit Refusal(ShipPassport ship){
                // The client prints whole kilometres from 10 km on.
                if(MinM<=0 || MaxM-MinM<2*Km)return new Limit("corridor_invalid",null,null);
                var all=ship.MainWeapons.Select(w=>new Limit("corridor_beyond_weapon",w.LimitM,w.Label))
                    .Concat(new[]{new Limit("corridor_beyond_lock",ship.LockRangeM,null)});
                return all.Where(x=>MaxM>x.M).OrderBy(x=>x.M).FirstOrDefault();
            }
            // Accepted, but the weapon will not work as well as it could.
            internal Limit[] Notes(ShipPassport ship){
                var far=ship.MainWeapons.Where(w=>MaxM>w.FullM).OrderBy(w=>w.FullM).Select(w=>new Limit("corridor_beyond_full",w.FullM,w.Label));
                var close=ship.MainWeapons.Where(w=>MinM<w.MinM).OrderByDescending(w=>w.MinM).Select(w=>new Limit("corridor_below_minimum",w.MinM,w.Label));
                return far.Take(1).Concat(close.Take(1)).ToArray();
            }
        }
        internal sealed class Limit {
            internal readonly string Reason,Weapon;
            internal readonly int? M;
            internal Limit(string reason,int? m,string weapon){Reason=reason;M=m;Weapon=weapon;}
            internal object Report(){return new {reason=Reason,weapon=Weapon,limitM=M};}
        }
        // What the corridor needs from the passport and does not find there.
        internal static string Lacks(ShipPassport ship){
            var unclear=(ship.Weapons??new ShipPassport.Weapon[0]).FirstOrDefault(w=>w.Lack!=null);
            string no=unclear!=null?unclear.Lack=="main" || unclear.Lack=="loaded"?"weapon_"+unclear.Lack:"weapon_range":
                ship.MainWeapons.Length==0?"main_weapon":!ship.LockRangeM.HasValue?"lock_range":
                !ship.CruiseMps.HasValue?"cruise":!ship.AlignMs.HasValue?"align":null;
            return no==null?null:"passport_"+no+"_missing";
        }
        // One capture. Null means unread, never zero and never "no".
        internal sealed class Observation {
            internal ChaseRule.Observation Seen;
            // Module of the passport, whatever its icon is.
            internal bool? ModuleOn;
            internal double? ShieldPct;
            internal double ShieldDoubt;
            internal string ShieldIssue;
            // Shield, armour, hull: painted degrees and maximum HP of a tooltip.
            internal double[] Ring;
            internal int?[] MaximumHp;
            internal bool Capsule;
        }
        internal enum Kind { Assigned, TargetLost, NearerEnemy, NearerOver, ShieldShort, Unread, ReadAgain, PassportCurrent, PassportStale }
        internal sealed class Event {
            internal Kind Kind;
            internal long At;
            // Reason of a passport or a reading, or who made the assignment.
            internal string Part,Reason;
            internal int? DistanceM,TargetM,Count,LostHp,LeftS;
            internal double? ShieldPct,LostPct;
            internal long? ForMs;
            internal bool Structure;
            internal object Report(){
                return new {kind=Kind.ToString(),atMs=At,part=Part,reason=Reason,distanceM=DistanceM,targetM=TargetM,count=Count,
                    structure=Structure,shieldPct=ShieldPct,lostPct=LostPct,lostHp=LostHp,leftS=LeftS,forMs=ForMs};
            }
        }
        // One frame as the skill understood it. Reason is why there is an
        // advice, or why there is none.
        internal sealed class Answer {
            internal long At;
            internal Act Act;
            internal string Reason,Note,Side;
            internal int? Assignment,Enemy,DistanceM,ClosingMps,ForecastM,EnemyMps,NeedMps,OwnMps,RangeM;
            internal string Order,OrderOn;
            internal bool? ModuleOn;
            internal double? ShieldPct;
            internal bool Outside;
            internal Event[] Events=new Event[0];
            internal object Report(){
                return new {act=Act.ToString(),reason=Reason,note=Note,atMs=At,side=Side,outside=Outside,assignment=Assignment,enemyRef=Enemy,
                    distanceM=DistanceM,closingMps=ClosingMps,forecastM=ForecastM,enemyMps=EnemyMps,needMps=NeedMps,ownMps=OwnMps,
                    order=Order,orderOn=OrderOn,rangeM=RangeM,moduleOn=ModuleOn,shieldPct=ShieldPct};
            }
        }
        // How long something was not read, over the whole run and this time.
        internal sealed class Silence {
            internal string Reason;
            internal long TotalMs,LongestMs,NowMs;
            internal bool Told;
        }
        sealed class Target {
            internal int Number,Card;
            internal int? Enemy;
        }

        readonly ShipPassport ship;
        readonly Task task;
        readonly ChaseRule rule;
        readonly ShieldTime shield=new ShieldTime();
        internal readonly SortedDictionary<string,Silence> Unread=new SortedDictionary<string,Silence>(StringComparer.Ordinal);
        // current, stale, or unchecked while the arcs were not compared.
        internal string Passport {get;private set;}
        internal string PassportReason {get;private set;}
        internal int NearerCount {get;private set;}
        internal double NearerLostPct {get;private set;}
        // Episodes whose shield was not read at both ends.
        internal int NearerLossUnread {get;private set;}
        internal int Assignments {get;private set;}

        readonly List<Event> events=new List<Event>();
        long? last;
        string mismatch;

        Target target;
        string issue;
        int cardCount,activeSlot;
        long activeAt;
        long? emptyAt,switchedAt;
        int? active,pinnedCard,pinnedEnemy;
        // Distance of the highlighted row, now and before the last switch.
        int? highlightM,leftM;

        // The advice of this situation: one side of the corridor, one target.
        readonly HashSet<Act> said=new HashSet<Act>();
        string side,wanted,picture;
        long wantedAt,wantedSeen;
        long? calmAt,busyAt,keepsAt;
        bool keeps;
        bool? moduleOn;

        long? nearerAt,nearerGone;
        string nearerPicture;
        bool nearerTold;
        double? shieldFrom,shieldTo;

        internal HoldDistance(ShipPassport passport,Task order){
            var no=order.Refusal(passport);
            if(no!=null)throw new ArgumentException(no.Reason);
            ship=passport;task=order;Passport="unchecked";
            // Without a cruise speed ChaseRule measures one. Only its view of a
            // standing ship depends on that, and no advice is given then.
            rule=new ChaseRule(new ChaseRule.Intent{LimitM=order.MinM,CruiseMps=passport.CruiseMps??ChaseSight.CruiseMps,
                CruiseKnown=passport.CruiseMps.HasValue,Until=order.Until});
        }
        // What the ship needs until an order given now has turned it, and the
        // server tick before that.
        int EffectMs {get{return ship.AlignMs.Value+TickMs;}}
        // Slower than this is an orbit that breathes, not a departure.
        int DriftMps {get{return ship.CruiseMps.Value/4;}}

        internal Answer Observe(Observation o){
            var seen=o.Seen;
            long at=seen.At;
            if(last.HasValue && at<=last)return new Answer{At=at,Reason="stale_frame"};
            bool gap=at-last>GapMs;
            int step=(int)Math.Min(GapMs,at-(last??at));
            last=at;
            events.Clear();
            rule.Observe(seen);
            CheckPassport(o);
            FollowTarget(seen,at);
            FollowModule(o.ModuleOn);
            var enemy=target==null || issue!=null?null:rule.Known.FirstOrDefault(t=>t.Ref==target.Enemy);

            var a=new Answer{At=at,Assignment=target==null?(int?)null:target.Number,OwnMps=seen.OwnMps,ModuleOn=o.ModuleOn,ShieldPct=o.ShieldPct,
                Order=rule.Order,RangeM=rule.Order==null?null:rule.OrderRangeM};
            bool ordered=a.Order=="E" || a.Order=="W";
            if(ordered)a.OrderOn=!rule.OrderOn.HasValue?"unknown":enemy!=null && rule.OrderOn==enemy.Ref?"target":enemy==null?"enemy":"other";
            if(enemy!=null){a.Enemy=enemy.Ref;a.DistanceM=enemy.Distance;a.ClosingMps=enemy.Closing;a.EnemyMps=enemy.Row.Velocity;}
            FollowShield(o,at);
            FollowNearer(enemy,at,o.ShieldPct);

            // Which parts of the picture are missing, and for how long.
            Missing("overview",seen.Rows==null,"unread",step,at);
            Missing("target",issue!=null && issue!="no_target",issue,step,at);
            Missing("distance",enemy!=null && enemy.ReadAt!=at,"unread",step,at);
            Missing("closing",enemy!=null && !enemy.Closing.HasValue,"unread",step,at);
            Missing("order",a.Order==null,"unread",step,at);
            Missing("order_target",ordered && a.OrderOn=="unknown","unknown",step,at);
            Missing("order_range",ordered && !a.RangeM.HasValue,"unread",step,at);
            Missing("own_speed",!seen.OwnMps.HasValue,"unread",step,at);
            Missing("module",ship.Module!=ShipPassport.Propulsion.None && !o.ModuleOn.HasValue,ship.ModuleSlot.HasValue?"unread":"passport_module_slot_missing",step,at);
            Missing("shield",!o.ShieldPct.HasValue,o.ShieldIssue??"unread",step,at);

            Evaluate(a,enemy);
            if(a.Act!=Act.None)Confirm(a,enemy,gap);
            a.Events=events.ToArray();
            return a;
        }
        void Say(Event e){e.At=last.Value;events.Add(e);}
        static void No(Answer a,string reason){a.Act=Act.None;a.Reason=reason;}

        // Two pictures in a row, one may be misread. Another fit does not turn
        // back into this one, so stale stays stale.
        void CheckPassport(Observation o){
            if(Passport=="stale")return;
            string no=o.Capsule?"capsule":ship.Mismatch(o.Ring,o.MaximumHp);
            if(no==null){
                if(o.Ring==null)return;
                mismatch=null;
                if(Passport=="unchecked" && ship.Checkable){Passport="current";Say(new Event{Kind=Kind.PassportCurrent});}
                return;
            }
            if(mismatch!=null){Passport="stale";PassportReason=no;Say(new Event{Kind=Kind.PassportStale,Reason=no});}
            mismatch=no;
        }

        void Assign(int card,int? enemy,string by){
            target=new Target{Number=++Assignments,Card=card,Enemy=enemy};
            said.Clear();wanted=null;side=null;busyAt=calmAt=null;keeps=false;
            EndNearer();
            Say(new Event{Kind=Kind.Assigned,Reason=by,Count=target.Number});
        }
        void FollowTarget(ChaseRule.Observation o,long at){
            issue=null;
            if(o.Cards==null){issue="cards_unread";return;}
            if(o.Cards.Length==0){
                issue="no_target";emptyAt=emptyAt??at;
                // A window over the cards looks the same for a moment.
                if(target!=null && at-emptyAt>=GapMs){Say(new Event{Kind=Kind.TargetLost,Count=target.Number});target=null;EndNearer();}
                return;
            }
            emptyAt=null;
            bool fewer=o.Cards.Length<cardCount;
            var card=o.Cards.FirstOrDefault(c=>c.Active==true);
            if(card==null){issue="active_card_unread";return;}
            var named=rule.Locked.FirstOrDefault(t=>t.Card.Slot==card.Slot);
            // The same card of as many, and the row of its enemy never lost: no
            // distance on the card is needed to see that nothing has changed.
            bool still=target!=null && card.Slot==activeSlot && o.Cards.Length==cardCount && at-activeAt<=GapMs &&
                rule.Known.Any(t=>t.Ref==target.Enemy);
            activeAt=at;
            if(named==null){if(!still){issue="card_distance_unread";activeSlot=-1;}return;}
            activeSlot=card.Slot;
            cardCount=o.Cards.Length;
            if(active.HasValue && active!=named.Ref){switchedAt=at;leftM=highlightM;}
            active=named.Ref;
            int? enemy=Enemy(named,o);
            var row=o.Rows==null?null:o.Rows.FirstOrDefault(r=>r.Selected);
            if(row!=null && row.Distance.HasValue)highlightM=row.Distance;
            if(target==null)Assign(named.Ref,enemy,Assignments==0?"start":"operator");
            else if(target.Card!=named.Ref){
                if(rule.Locked.Any(t=>t.Ref==target.Card))Assign(named.Ref,enemy,"operator");
                // The cards have moved up and lost their identities. The row of
                // Overview tells whether this is still the same enemy.
                else if(enemy.HasValue && enemy==target.Enemy)target.Card=named.Ref;
                else if(!enemy.HasValue && still){target.Card=named.Ref;issue=null;}
                else if(!enemy.HasValue)return;
                else{
                    if(fewer)Say(new Event{Kind=Kind.TargetLost,Count=target.Number});
                    Assign(named.Ref,enemy,fewer?"after_loss":"unclear");
                }
            }
            else if(enemy.HasValue)target.Enemy=enemy;
            else if(still)issue=null;
        }
        // The row of a card, or null and the reason in issue. Names repeat, so
        // only the distance counts, and a click on a card: it moves the highlight
        // as well, away from a row that cannot be this enemy.
        int? Enemy(CardTracker.Track card,ChaseRule.Observation o){
            int? linked=rule.EnemyOf(card.Ref);
            if(linked.HasValue)return linked;
            if(o.Rows==null){issue="overview_unread";return null;}
            var fits=rule.Fitting(card.Distance);
            if(last-switchedAt<=GapMs && leftM.HasValue && Math.Abs(leftM.Value-card.Distance)>2*Km && rule.Selection.HasValue && fits.Contains(rule.Selection.Value)){
                pinnedCard=card.Ref;pinnedEnemy=rule.Selection;
            }
            if(pinnedCard==card.Ref && fits.Contains(pinnedEnemy.Value))return pinnedEnemy;
            issue=fits.Length>0?"target_ambiguous":o.Rows.Any(r=>!r.Distance.HasValue)?"target_row_unread":"target_not_in_overview";
            return null;
        }

        void FollowModule(bool? now){
            if(!now.HasValue)return;
            if(moduleOn==false && now.Value)Obeyed();
            if(moduleOn==true && !now.Value){
                // One cycle is over. Whether to go on is a new question.
                said.Remove(Act.Module);said.Remove(Act.KeepAndModule);busyAt=null;
            }
            moduleOn=now;
        }
        // The advice takes effect from here, not from when it was given.
        void Obeyed(){if(busyAt.HasValue)busyAt=last;}

        void Evaluate(Answer a,ChaseRule.Track t){
            long at=a.At;
            if(at>=task.Until){No(a,"order_expired");return;}
            if(Passport=="stale"){No(a,"passport_stale");return;}
            string lacks=Lacks(ship);
            if(lacks!=null){No(a,lacks);return;}
            if(issue!=null){No(a,issue);return;}
            if(t==null || t.ReadAt!=at){No(a,"distance_unread");return;}
            a.Outside=t.Distance<task.MinM || t.Distance>task.MaxM;
            if(!t.Closing.HasValue){No(a,"closing_unread");return;}

            // Where it will be when an order given now has turned the ship.
            int closing=t.Closing.Value,forecast=t.Forecast(EffectMs);
            a.ForecastM=forecast;
            bool near=t.Distance<task.MinM?closing>-DriftMps:forecast<task.MinM && closing>=DriftMps;
            bool far=t.Distance>task.MaxM?closing<DriftMps:forecast>task.MaxM && closing<=-DriftMps;
            if(!near && !far){
                calmAt=calmAt??at;
                if(at-calmAt>=EffectMs){said.Clear();busyAt=null;side=null;}
                No(a,a.Outside?"returning":"inside_corridor");
                return;
            }
            calmAt=null;
            a.Side=near?"near":"far";
            if(side!=a.Side){said.Clear();wanted=null;busyAt=null;side=a.Side;}

            // Does an order already hold this enemy inside the corridor?
            if(a.Order==null){No(a,"order_unread");return;}
            bool ordered=a.Order=="E" || a.Order=="W";
            if(ordered && a.OrderOn=="unknown"){No(a,"order_target_unknown");return;}
            if(ordered && a.OrderOn=="target" && !a.RangeM.HasValue){No(a,"order_range_unread");return;}
            bool on=ordered && a.OrderOn=="target",now=on && a.RangeM>=task.MinM && a.RangeM<=task.MaxM;
            if(now && !keeps){keepsAt=at;Obeyed();}
            if(!now && keeps){said.Remove(Act.Keep);said.Remove(Act.KeepAndModule);}
            keeps=now;

            // The most this enemy can take from us: its own speed, and what the
            // gap changes by if we fly the wrong way with all we have.
            int leaving=near?closing:-closing;
            int? need=a.EnemyMps;
            if(a.OwnMps.HasValue)need=Math.Min(need??int.MaxValue,Math.Max(0,leaving+a.OwnMps.Value));
            a.NeedMps=need;
            string why=now?"cruise_too_slow":on?"order_range_outside":ordered?"order_on_other":"no_order_on_target";
            if(!need.HasValue || need<=ship.CruiseMps){
                if(now){No(a,need.HasValue?"order_holds":"speed_unread");return;}
                a.Act=Act.Keep;
                if(!need.HasValue)a.Note="speed_unread";
            }else{
                string unknown=!ship.Module.HasValue?"passport_module_missing":ship.Module==ShipPassport.Propulsion.None?null:
                    !ship.ModuleMps.HasValue?"passport_module_speed_missing":ship.ModuleMps<need?null:
                    !a.ModuleOn.HasValue?ship.ModuleSlot.HasValue?"module_unread":"passport_module_slot_missing":a.ModuleOn.Value?"module_running":"";
                if(unknown==null){a.Act=Act.CannotHold;why=ship.Module==ShipPassport.Propulsion.None?"no_module":"enemy_faster";}
                else if(unknown!=""){
                    if(now){No(a,unknown);return;}
                    a.Act=Act.Keep;a.Note=unknown;
                }
                else if(!now)a.Act=Act.KeepAndModule;
                else{
                    // Keep at Range flies towards an enemy beyond its range, and
                    // the module would only make that faster. The server turns
                    // the ship once per tick.
                    int soon=t.Forecast(ChaseRule.MwdStartMs);
                    if(near?a.RangeM<=soon:a.RangeM>=soon){No(a,"order_still_turns");return;}
                    if(at-keepsAt<TickMs){No(a,"taking_effect");return;}
                    a.Act=Act.Module;
                }
            }
            a.Reason=why;
        }

        // Two different pictures must ask for the same. One situation gets each
        // advice once, and none while the last one may still be taking effect.
        void Confirm(Answer a,ChaseRule.Track t,bool gap){
            long at=a.At;
            if(said.Contains(a.Act)){No(a,"told");return;}
            if(at-busyAt<EffectMs){No(a,"taking_effect");return;}
            string key=a.Act+"/"+a.Side,now=t.Distance+","+t.Closing+","+a.EnemyMps;
            bool again=!gap && key==wanted && at-wantedSeen<=GapMs;
            wantedSeen=at;
            if(!again){wanted=key;picture=now;wantedAt=at;}
            if(!again || now==picture && at-wantedAt<PictureMs){No(a,"confirm_again");return;}
            said.Add(a.Act);
            if(a.Act==Act.KeepAndModule){said.Add(Act.Keep);said.Add(Act.Module);}
            busyAt=at;wanted=null;
        }

        void FollowShield(Observation o,long at){
            if(o.ShieldPct.HasValue && shield.Observe(at,o.ShieldPct.Value,o.ShieldDoubt))
                Say(new Event{Kind=Kind.ShieldShort,ShieldPct=Math.Round(o.ShieldPct.Value,1),LeftS=(int)Math.Ceiling(shield.LeftS.Value)});
        }
        // HP only from a passport that nothing contradicts.
        internal int? Hp(double? pct){return Passport=="stale" || !ship.ShieldHp.HasValue || !pct.HasValue?(int?)null:(int)Math.Round(pct.Value*ship.ShieldHp.Value/100);}

        // Another enemy nearer than the designated one, structures included.
        // Rows without a distance tell nothing and neither start nor end it.
        void FollowNearer(ChaseRule.Track t,long at,double? pct){
            if(t==null || t.ReadAt!=at)return;
            var other=rule.Known.Where(x=>x!=t && x.ReadAt==at).OrderBy(x=>x.Distance).FirstOrDefault();
            bool nearer=other!=null && other.Distance<t.Distance-(nearerTold?0:NearerM);
            if(!nearer){
                if(!nearerTold){nearerAt=null;return;}
                nearerGone=nearerGone??at;
                if(at-nearerGone>=SilentMs)EndNearer();
                return;
            }
            nearerGone=null;
            string now=other.Distance+","+t.Distance+","+other.Closing;
            if(!nearerAt.HasValue){nearerAt=at;nearerPicture=now;shieldFrom=shieldTo=null;}
            if(pct.HasValue){shieldFrom=shieldFrom??pct;shieldTo=pct;}
            if(nearerTold || now==nearerPicture && at-nearerAt<PictureMs || at==nearerAt)return;
            nearerTold=true;NearerCount++;
            Say(new Event{Kind=Kind.NearerEnemy,Count=NearerCount,DistanceM=other.Distance,TargetM=t.Distance,Structure=other.Still});
        }
        // Net loss: what was recharged meanwhile is already in the readings.
        void EndNearer(){
            if(nearerTold){
                double? lost=shieldFrom.HasValue && shieldTo.HasValue?(double?)Math.Round(shieldFrom.Value-shieldTo.Value,1):null;
                if(lost.HasValue)NearerLostPct+=lost.Value;else NearerLossUnread++;
                Say(new Event{Kind=Kind.NearerOver,Count=NearerCount,ForMs=(nearerGone??last)-nearerAt,LostPct=lost,LostHp=Hp(lost)});
            }
            nearerTold=false;nearerAt=nearerGone=null;
        }

        // The run is over, an open episode is closed.
        internal Event[] Finish(){
            events.Clear();EndNearer();
            return events.ToArray();
        }

        void Missing(string part,bool unread,string reason,int step,long at){
            Silence s;
            if(!Unread.TryGetValue(part,out s)){
                if(!unread)return;
                Unread[part]=s=new Silence();
            }
            if(!unread){
                if(s.Told)Say(new Event{Kind=Kind.ReadAgain,Part=part,Reason=s.Reason,ForMs=s.NowMs});
                s.NowMs=0;s.Told=false;
                return;
            }
            s.TotalMs+=step;s.NowMs+=step;s.LongestMs=Math.Max(s.LongestMs,s.NowMs);
            // The scale of the arc is proven down to a level only. From there on
            // no time can be told, just when it matters most.
            bool low=reason=="shield_scale_unverified" && s.Reason!=reason;
            s.Reason=reason;
            if(s.Told && !low || s.NowMs<SilentMs && !low)return;
            s.Told=true;
            Say(new Event{Kind=Kind.Unread,Part=part,Reason=reason,ForMs=s.NowMs});
        }
    }
}
