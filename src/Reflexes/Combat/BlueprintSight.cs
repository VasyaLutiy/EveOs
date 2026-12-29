using System;
using System.Collections.Generic;
using System.Linq;
using Module=EveOS.Blueprint.Module;

namespace EveOS
{
    // From the numbers of one picture to the signals a blueprint may ask for.
    // Knows who the designated enemy is and what the client shows, decides
    // nothing. Who is who among the rows comes from ChaseRule, whose own
    // proposals are not used.
    sealed class BlueprintSight
    {
        // One picture. Null means unread, never zero and never "no".
        internal sealed class Look {
            internal ChaseRule.Observation Seen;
            // By module, only those whose place the passport tells.
            internal readonly Dictionary<Module,bool?> On=new Dictionary<Module,bool?>();
            internal double? ShieldPct,CapacitorPct;
            internal double ShieldDoubt;
            internal string ShieldIssue,CapacitorIssue;
            // Shield, armour, hull: painted degrees and maximum HP of a tooltip.
            internal double[] Ring;
            internal int?[] MaximumHp;
            internal bool Capsule;
            // The ambush knows that the last target is gone, whoever comes next.
            internal bool Released {get;set;}
        }
        // The signals and what a person wants to know beside them.
        internal sealed class View {
            internal RuleTable.Readings Readings;
            internal double? this[Blueprint.Signal s]{get{return Readings.Read(s.Name);}}
            // Of the target: overview, or the late distance of the card.
            internal string DistanceFrom,Issue;
            internal string Order,OrderOn;
            internal int? OrderRangeM;
            // Signals that are known only as "not more than this".
            internal readonly HashSet<string> AtMost=new HashSet<string>();
            // A new assignment and who made it, or the end of the last one.
            internal string Assigned,Lost;
            // order_active is 0 only because of NoOrderYet, nothing was read.
            internal bool OrderAssumed;
            // The caption shows names that pilots choose, see OverviewContact.ShipName.
            internal bool ShipNames;
            internal object Report(){
                return new {target=Readings.Subject,issue=Issue,noHands=Readings.NoHands,stop=Readings.Stop,signals=Readings.Values,atMost=AtMost.ToArray(),
                    distanceFrom=DistanceFrom,order=Order,orderOn=OrderOn,orderRangeM=OrderRangeM,orderAssumed=OrderAssumed,assigned=Assigned,lost=Lost};
            }
        }

        // A window over the cards and Overview may stay open this long, and the
        // operator may be in another window. Then the enemy is told by its place
        // and distance, later on it is a new one.
        internal const int PauseMs=30000;
        const int GapMs=ChaseRule.GapMs;

        readonly Blueprint plan;
        readonly ShipPassport ship;
        readonly ChaseRule who;
        readonly ShieldTime shield=new ShieldTime();
        // current, stale, or unchecked while the arcs were not compared.
        internal string Passport {get;private set;}
        internal string PassportReason {get;private set;}
        internal int Assignments {get;private set;}
        // The range the client was last seen to use for this maneuver.
        internal int? SettingM {get;private set;}
        readonly long until;
        string mismatch;

        int? target,enemy;
        int count,slot;
        // Last time the target was where it is, and its last distance.
        long placeAt;
        int? lastM;
        long? emptyAt,orderedAt;
        bool fewer;
        // The last legible Overview had one enemy.
        bool alone;
        // Another enemy in the caption, on two pictures in a row.
        bool otherBefore;

        // A group. When a target dies its card and its row go apart, up to 1.3 s
        // in either order, and the card may leave a gap for a moment (recorded).
        // Whoever is active by then, the hands wait this long for the proof.
        const int LossMs=3000;
        // Longer than a caption was seen to outlive its target.
        const int LagMs=1500;
        // The row of the target and those of all others, when it was last known.
        int? kin;
        long kinAt;
        readonly HashSet<int> others=new HashSet<int>();
        // The order was seen on the target, and when it was seen to end.
        bool placed;
        long placedAt;
        long? endedAt;
        // Since when the cards say that the target is not where it was.
        // looked is the picture before that one: while a module is being pressed
        // there are none for up to four seconds, and that time proves nothing.
        long? oddAt;
        long looked;
        // Rows on the last legible pictures, and a card more, seen once.
        readonly List<KeyValuePair<long,int>> had=new List<KeyValuePair<long,int>>();
        int more;
        // What the last target may have left on the screen: the caption and the
        // modules on it. They say nothing about this target until they were seen
        // to end. By module: looks in a row that saw it at rest.
        bool leftOrder;
        readonly Dictionary<Module,int> leftOn=new Dictionary<Module,int>();
        int offs;
        // Modules last seen at rest.
        readonly HashSet<Module> resting=new HashSet<Module>();
        // The target our own gesture gave the order for. Names repeat, so the
        // caption alone cannot tell which of them it means.
        int? given;
        bool givenSeen;
        long? unsureAt;
        // The caller gave the order on the card of this target, and nobody else
        // gives orders meanwhile.
        internal void Given(){given=target;givenSeen=leftOrder=false;offs=0;unsureAt=null;}
        // Whether only our own click can prove whom the caption means.
        internal bool ByClick(View v){return plan.Many || v.ShipNames;}

        // The hands have not given a single order in this run. Then a caption that
        // cannot be read is not the blueprint's order. Whoever has hands sets it and
        // takes it back with the first order. From then on unread is unknown.
        internal bool NoOrderYet {get;set;}

        // Beside a pilot another range of the client is told and flown, not refused.
        internal bool AnySetting {get;set;}
        bool Fits(int metres){return AnySetting || plan.Inside(metres);}
        // tolerant: another fit is told, but does not take the hands away.
        readonly bool tolerant;
        internal BlueprintSight(Blueprint b,ShipPassport passport,long untilMs=long.MaxValue,bool forgive=false){
            plan=b;ship=passport;until=untilMs;tolerant=forgive;Passport="unchecked";
            who=new ChaseRule(new ChaseRule.Intent{LimitM=b.MinM,CruiseMps=passport.CruiseMps??ChaseSight.CruiseMps,CruiseKnown=passport.CruiseMps.HasValue,Until=long.MaxValue});
        }
        // Its place on the HUD, null when the passport does not tell it.
        internal static string Slot(ShipPassport p,Module m){
            if(m==Module.Weapon)return p.Trigger==null?null:"upper-"+p.Trigger.Slot;
            var held=m==Module.Propulsion?null:p.Held(BlueprintCheck.Kind(m));
            int? place=m==Module.Propulsion?p.ModuleSlot:held==null?null:held.Slot;
            return place.HasValue?"middle-"+place:null;
        }

        internal View Observe(Look o){
            var seen=o.Seen;
            long at=seen.At;
            who.Observe(seen);
            if(plan.Many && seen.Rows!=null){
                had.Add(new KeyValuePair<long,int>(at,seen.Rows.Length));
                had.RemoveAll(x=>x.Key<looked-LossMs);
            }
            CheckPassport(o);
            var v=new View();
            var r=v.Readings=new RuleTable.Readings{At=at,Values=new Dictionary<string,double?>()};
            foreach(var s in Blueprint.Signals)r.Values[s.Name]=null;
            Action<Blueprint.Signal,double?> set=(s,x)=>r.Values[s.Name]=x;

            if(o.Released && target.HasValue)Lose(v);
            var card=FollowTarget(seen,at,v);
            var row=enemy.HasValue && v.Issue==null?who.Known.FirstOrDefault(t=>t.Ref==enemy):null;
            bool now=row!=null && row.ReadAt==at;
            r.Subject=target;
            if(card!=null){
                set(Blueprint.Distance,now?row.Distance:card.Distance);
                v.DistanceFrom=now?"overview":card.Distance.HasValue?"card":null;
            }
            if(v[Blueprint.Distance].HasValue)lastM=(int)v[Blueprint.Distance];
            if(row!=null){
                set(Blueprint.Closing,row.Closing);set(Blueprint.Velocity,row.Row.Velocity);
                if(now){
                    var others=who.Known.Where(t=>t!=row && t.ReadAt==at).ToArray();
                    // "Nobody" needs every distance, "somebody" only one.
                    if(others.Any(t=>t.Distance<row.Distance))set(Blueprint.Nearer,1);
                    else if(seen.Rows.All(x=>x.Distance.HasValue) && others.Length==seen.Rows.Length-1)set(Blueprint.Nearer,0);
                }
            }
            if(seen.Rows!=null)set(Blueprint.Enemies,seen.Rows.Length);
            set(Blueprint.OwnSpeed,seen.OwnMps);
            FollowShield(o,at,v);
            Level(v,Blueprint.Capacitor,o.CapacitorPct,o.CapacitorIssue=="capacitor_scale_unverified");
            foreach(var m in o.On){
                bool? on=m.Value;
                if(on==false)resting.Add(m.Key);else if(on==true)resting.Remove(m.Key);
                if(leftOn.ContainsKey(m.Key)){
                    leftOn[m.Key]=on==false?leftOn[m.Key]+1:on==true?0:leftOn[m.Key];
                    if(leftOn[m.Key]>=2)leftOn.Remove(m.Key);
                    else on=null;
                }
                set(Blueprint.Active(m.Key),on.HasValue?(on.Value?1:0):(double?)null);
            }

            FollowOrder(seen,row,at,v);
            if(!oddAt.HasValue)looked=at;
            r.Stop=at>=until?"time_over":o.Capsule?"capsule":null;
            r.NoHands=Passport=="stale" && !tolerant?"passport_stale":!target.HasValue?"no_target":v.Issue;
            if(SettingM.HasValue && !Fits(SettingM.Value))r.Blocked=new Dictionary<string,string>{{Blueprint.ManeuverAction,"setting_outside_corridor"}};
            return v;
        }

        static void Level(View v,Blueprint.Signal s,double? pct,bool low){
            v.Readings.Values[s.Name]=pct??(low?s.Floor:(double?)null);
            if(!pct.HasValue && low)v.AtMost.Add(s.Name);
        }
        void FollowShield(Look o,long at,View v){
            Level(v,Blueprint.Shield,o.ShieldPct,o.ShieldIssue=="shield_scale_unverified");
            if(!o.ShieldPct.HasValue)return;
            shield.Observe(at,o.ShieldPct.Value,o.ShieldDoubt);
            v.Readings.Values[Blueprint.ShieldLeft.Name]=shield.LeftS;
        }

        // Two pictures in a row, one may be misread. Another fit does not turn
        // back into this one, so stale stays stale.
        void CheckPassport(Look o){
            if(Passport=="stale" || o.Capsule)return;
            string no=ship.Mismatch(o.Ring,o.MaximumHp);
            if(no==null){
                if(o.Ring==null)return;
                mismatch=null;
                if(ship.Checkable)Passport="current";
                return;
            }
            if(mismatch!=null){Passport="stale";PassportReason=no;}
            mismatch=no;
        }

        void Assign(string by,View v){
            target=++Assignments;enemy=null;lastM=null;orderedAt=null;v.Assigned=by;otherBefore=false;
            given=null;unsureAt=null;kin=null;placed=false;endedAt=null;Settled();
            // After a lull too the screen may still tell of the last one.
            // In an ambush something may still work on an NPC the pilot had fought.
            if(plan.Ambush!=null)foreach(Module m in Enum.GetValues(typeof(Module)))if(m!=Module.Propulsion && !resting.Contains(m))leftOn[m]=0;
            if(!plan.Many || by=="start" && Assignments==1)return;
            leftOrder=true;offs=0;
            // The drive works on the ship itself, the others on a target.
            foreach(Module m in Enum.GetValues(typeof(Module)))if(m!=Module.Propulsion)leftOn[m]=0;
        }
        void Lose(View v){if(target.HasValue)v.Lost="target_lost";target=enemy=null;count=0;oddAt=null;}
        // What is on the list now is no news for the next change.
        void Settled(){
            oddAt=null;more=0;
            if(had.Count>0){var now=had.Last();had.Clear();had.Add(now);had.Add(now);}
        }
        // One picture may lie, so both the many and the few need two of them.
        bool Fewer(){
            if(had.Count<3)return false;
            int most=had.Select(x=>x.Value).OrderByDescending(x=>x).ElementAt(1);
            return had.Skip(had.Count-2).All(x=>x.Value<most);
        }
        // A card of the group went, or another place is active. Did the target
        // go, or another enemy, or did somebody choose? Null while it is open.
        // A card and a row that went together prove that somebody is gone. That
        // it was the target is told by the rows left, which were all followed as
        // others before, or by its order, which ends with it (recorded).
        string Fate(ChaseRule.Observation o,TargetCard card,CardTracker.Track track,long at){
            if(o.Rows==null)return null;
            // A row without a distance may be anybody's.
            bool read=o.Rows.All(r=>r.Distance.HasValue);
            var left=who.Known.ToArray();
            bool followed=kin.HasValue && looked-kinAt<=LossMs,alive=followed && left.Any(t=>t.Ref==kin);
            int gone=count-o.Cards.Length;
            if(gone>0){
                if(read && alive && track!=null && Row(track,o)==kin)return "same";
                if(Fewer()){
                    if(!alive && (read && followed && left.All(t=>others.Contains(t.Ref)) || endedAt>=looked-LossMs))return "after_loss";
                    // The cards behind a gap move up, the active one with them.
                    bool place=card.Slot<=slot && card.Slot>=slot-gone;
                    if(place && alive && card.Distance.HasValue && who.Fitting(card.Distance.Value).Contains(kin.Value))return "same";
                    // The order outlived the loss, so its enemy should live. That
                    // is no proof, and everything is given anew.
                    if(place && placed && placedAt-oddAt>=LagMs)return "again";
                }
            }
            return at-oddAt<(read?LossMs:3*LossMs)?null:gone>0 && !alive?"unclear":"operator";
        }
        // The designated enemy is the active card. Cards keep their places while
        // their number does not change, so a card without a legible distance, or
        // one behind a window, is still the same enemy. Only a sign of a change
        // makes a new assignment: another active place, or fewer cards.
        TargetCard FollowTarget(ChaseRule.Observation o,long at,View v){
            bool hidden=o.Cards==null || o.Cards.Length==0 && o.Rows==null;
            if(hidden){
                // Cards and Overview gone together are covered, not lost.
                v.Issue="cards_unread";
                if(target.HasValue && at-placeAt>PauseMs)Lose(v);
                return null;
            }
            if(o.Cards.Length==0){
                v.Issue="no_target";emptyAt=emptyAt??at;
                if(at-emptyAt>=GapMs)Lose(v);
                return null;
            }
            emptyAt=null;
            bool less=target.HasValue && o.Cards.Length<count;
            if(!plan.Many)fewer|=less;
            else if(less)oddAt=oddAt??at;
            var card=o.Cards.FirstOrDefault(c=>c.Active==true);
            if(card==null){
                // As many cards as before, and nobody has left its place.
                if(o.Cards.Length==count && at-placeAt<=GapMs)placeAt=at;
                v.Issue="active_card_unread";
                return null;
            }
            var track=who.Locked.FirstOrDefault(t=>t.Card.Slot==card.Slot);
            if(!target.HasValue)Assign("start",v);
            else if(plan.Many && (less || card.Slot!=slot)){
                oddAt=oddAt??at;
                string fate=Fate(o,card,track,at);
                if(fate==null){v.Issue="target_unproven";return null;}
                if(fate=="same")Settled();else Assign(fate,v);
            }
            else if(fewer){
                // The cards have moved up. Only the row of Overview can tell
                // that this is still the same enemy.
                if(track==null){v.Issue="card_distance_unread";return null;}
                if(!enemy.HasValue || Row(track,o)!=enemy)Assign("after_loss",v);
            }
            else if(card.Slot!=slot)Assign("operator",v);
            else if(at-placeAt>GapMs){
                // One card and one enemy, before and now, need no distance. Nor does
                // a group with as many cards as before and the same place active:
                // a loss takes a card away.
                bool only=plan.Many?o.Cards.Length==count:o.Cards.Length==1 && count==1 && o.Rows!=null && o.Rows.Length==1 && alone;
                if(!card.Distance.HasValue && !(plan.Many && only)){v.Issue="card_distance_unread";return null;}
                if(at-placeAt>PauseMs || !only && (!lastM.HasValue || Math.Abs(card.Distance.Value-lastM.Value)>CardTracker.StepM))Assign("unclear",v);
            }
            if(o.Rows!=null)alone=o.Rows.Length==1;
            // One card more on a single picture is none.
            more=o.Cards.Length>count?more+1:0;
            if(!plan.Many || v.Assigned!=null || more!=1)count=o.Cards.Length;
            slot=card.Slot;placeAt=at;fewer=false;oddAt=null;
            // A row that was found stays the enemy's while it can be followed.
            var linked=track==null?null:Row(track,o);
            // In a group a row that is not read may be the one.
            if(plan.Many && linked!=enemy && (o.Rows==null || o.Rows.Any(r=>!r.Distance.HasValue)))linked=null;
            var old=who.Known.FirstOrDefault(t=>t.Ref==enemy);
            if(linked.HasValue)enemy=linked;
            else if(old==null || card.Distance.HasValue && at-old.ReadAt<=GapMs && !who.Fitting(card.Distance.Value).Contains(old.Ref))enemy=null;
            if(enemy.HasValue && who.Known.Any(t=>t.Ref==enemy)){
                kin=enemy;kinAt=at;
                others.Clear();others.UnionWith(who.Known.Select(t=>t.Ref).Where(x=>x!=enemy));
            }
            return card;
        }
        // Names repeat, so only the distance tells which row belongs to a card.
        // Of several that fit none is chosen. The card itself still tells the
        // distance then, but nothing tells the speeds.
        int? Row(CardTracker.Track card,ChaseRule.Observation o){
            int? linked=who.EnemyOf(card.Ref);
            if(linked.HasValue)return linked;
            var fits=who.Fitting(card.Distance);
            return fits.Length==1 && o.Rows!=null && o.Rows.All(r=>r.Distance.HasValue)?fits[0]:(int?)null;
        }

        // Is the maneuver of the blueprint in force on this enemy? The caption
        // names the order, its range and the enemy. Another range inside the
        // corridor does the same work.
        void FollowOrder(ChaseRule.Observation o,ChaseRule.Track row,long at,View v){
            v.Order=who.Order;
            if(o.Rows!=null && o.Rows.Length>0)shipNames=o.Rows[0].ShipName;
            v.ShipNames=shipNames;
            // ChaseRule says "none" once and then waits for the next caption. A
            // ship that still stands without one still follows no order.
            if(v.Order==null && orderBefore=="none" && o.Caption==HugePanelReader.CaptionState.None &&
                o.OwnMps*ChaseRule.StandPart<(ship.CruiseMps??ChaseSight.CruiseMps))v.Order="none";
            orderBefore=v.Order;
            v.OrderRangeM=v.Order=="E" || v.Order=="W"?who.OrderRangeM:null;
            bool ours=v.Order==(plan.Maneuver==Blueprint.Order.Orbit?"W":"E"),other=false;
            if(ours && v.OrderRangeM.HasValue)SettingM=v.OrderRangeM;
            // An order that was seen to end is nobody's, two pictures in a row.
            if(ours){offs=0;givenSeen=true;}
            else if((v.Order!=null || o.Caption==HugePanelReader.CaptionState.None) && ++offs>=2){
                leftOrder=false;unsureAt=null;
                if(givenSeen)given=null;
                if(placed){placed=false;endedAt=at;}
            }
            double? active=null;
            if(ours && target.HasValue && (row!=null || plan.Many)){
                bool read=o.Rows!=null && row!=null,named=read && row.Row.InCaption==true && o.Rows.Count(r=>r.InCaption!=false)==1;
                bool off=read && row.Row.InCaption==false;
                v.OrderOn=leftOrder?"unknown":given.HasValue?off?"other":"target":row==null?"unknown":
                    named || who.OrderOn==row.Ref?"target":off || who.OrderOn.HasValue?"other":"unknown";
                if(v.OrderOn=="target"){placed=true;placedAt=at;endedAt=null;}
                // One line of the tactical grid through a name spoils it once.
                other=v.OrderOn=="other";
                if(other && !otherBefore)v.OrderOn="unknown";
                active=v.OrderOn=="other"?0:v.OrderOn!="target" || !v.OrderRangeM.HasValue?(double?)null:Fits(v.OrderRangeM.Value)?1:0;
                // Not proven to be on him, and we never gave one: the ship may still
                // circle whatever it waited at. The first order does not wait.
                if(v.ShipNames && v.OrderOn=="unknown" && !given.HasValue && !placed && !other)active=0;
                // In a group an order that nobody can place is given anew.
                if(!plan.Many && !v.ShipNames || v.OrderOn!="unknown" || other)unsureAt=null;
                else if(at-(unsureAt=unsureAt??at)>=LossMs)active=0;
            }
            else if(!ours && target.HasValue && v.Order!=null)active=0;
            // While the client waits for a target somebody else gives an order.
            if(NoOrderYet && target.HasValue && v.Order==null && o.Caption!=HugePanelReader.CaptionState.Prompt){active=0;v.OrderAssumed=true;}
            otherBefore=other;
            if(active==1 && !(orderedAt.HasValue && inForce))orderedAt=at;
            if(active.HasValue)inForce=active==1;
            v.Readings.Values[Blueprint.Ordered.Name]=active;
            if(target.HasValue)v.Readings.Values[Blueprint.SinceOrder.Name]=(at-orderedAt)/1000.0;
        }
        // As last read.
        bool inForce,shipNames;
        string orderBefore;
    }
}
