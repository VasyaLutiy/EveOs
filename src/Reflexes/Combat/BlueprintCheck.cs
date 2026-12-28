using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Act=EveOS.Blueprint.Act;
using Condition=EveOS.RuleTable.Condition;
using Module=EveOS.Blueprint.Module;
using Op=EveOS.RuleTable.Op;
using Rule=EveOS.Blueprint.Rule;
using Signal=EveOS.Blueprint.Signal;

namespace EveOS
{
    // May this ship load this blueprint? Everything that is wrong is named at
    // once, so that the model can mend it in one go. Ranges come from the
    // passport. What the passport does not tell cannot be checked, and that is
    // a refusal too. Whether the plan is a good one is not judged here.
    static class BlueprintCheck
    {
        internal const double LongestHoldS=60,LongestCooldownS=600;

        internal static Blueprint.Refusal[] Refusals(Blueprint b,ShipPassport ship){
            var no=new List<Blueprint.Refusal>();
            if(ship.Name!=null && !String.Equals(ship.Name,b.Ship,StringComparison.OrdinalIgnoreCase))
                no.Add(new Blueprint.Refusal("other_ship","ship",b.Ship+" / "+ship.Name));
            Corridor(b,ship,no);
            if(b.Ambush!=null && ship.LockRangeM.HasValue && b.Ambush.WithinM>ship.LockRangeM)
                no.Add(new Blueprint.Refusal("target_beyond_lock","ambush.within_m",M(b.Ambush.WithinM)+" / "+M(ship.LockRangeM.Value)));
            foreach(var r in b.Rules)CheckRule(r,ship,no);
            // The operator allowed the reflex to open fire in an ambush, nowhere else.
            if(b.Ambush==null)foreach(var r in b.Rules.Where(r=>r.Module==Module.Weapon))no.Add(new Blueprint.Refusal("fire_needs_ambush","rules."+r.Id));
            // The circle of a rule that is wrong by itself says nothing.
            if(no.Count==0){
                string circle=Circle(b.Rules);
                if(circle!=null)no.Add(new Blueprint.Refusal(circle=="?"?"too_complex":"rules_in_circle","rules",circle=="?"?null:circle));
            }
            return no.ToArray();
        }
        // Accepted, but worth a word to the operator.
        internal static Blueprint.Refusal[] Notes(Blueprint b,ShipPassport ship){
            var all=new List<Blueprint.Refusal>();
            if(ship.Name==null)all.Add(new Blueprint.Refusal("ship_not_compared","ship",b.Ship));
            foreach(var w in ship.MainWeapons.Where(w=>b.MaxM>w.FullM))all.Add(new Blueprint.Refusal("beyond_full_range","maneuver.corridor_max_m",w.Label+", "+M(w.FullM.Value)));
            foreach(var w in ship.MainWeapons.Where(w=>b.MinM<w.MinM))all.Add(new Blueprint.Refusal("below_minimum_range","maneuver.corridor_min_m",w.Label+", "+M(w.MinM.Value)));
            return all.ToArray();
        }

        static Signal Of(Condition c){return Blueprint.Named(c.Signal);}
        static string M(double m){return m.ToString("0.###",CultureInfo.InvariantCulture)+" m";}
        static void Corridor(Blueprint b,ShipPassport ship,List<Blueprint.Refusal> no){
            if(b.MinM>=b.MaxM)no.Add(new Blueprint.Refusal("corridor_empty","maneuver",M(b.MinM)+" / "+M(b.MaxM)));
            else if(!b.Inside(b.ClientRangeM))no.Add(new Blueprint.Refusal("setting_outside_corridor","maneuver.client_range_m",M(b.ClientRangeM)));
            // The step the pilot does in the client must be the one the rules
            // rely on, in numbers.
            var steps=b.Preflight.Where(s=>s.Setting==b.Maneuver).ToArray();
            if(steps.Length==0)no.Add(new Blueprint.Refusal("setting_missing","preflight",Blueprint.Code(b.Maneuver)+" "+M(b.ClientRangeM)));
            foreach(var s in steps.Where(s=>s.Metres!=b.ClientRangeM))no.Add(new Blueprint.Refusal("setting_differs","preflight",M(s.Metres.Value)+" / "+M(b.ClientRangeM)));

            if(ship.Weapons==null || ship.MainWeapons.Length==0)no.Add(new Blueprint.Refusal("passport_lacks","maneuver.corridor_max_m","weapons"));
            else foreach(var w in ship.Weapons.Where(w=>w.Lack!=null))no.Add(new Blueprint.Refusal("passport_lacks","maneuver.corridor_max_m",w.Label+": "+w.Lack));
            foreach(var w in ship.MainWeapons.Where(w=>b.MaxM>w.LimitM))no.Add(new Blueprint.Refusal("beyond_weapon","maneuver.corridor_max_m",w.Label+", "+M(w.LimitM.Value)));
            if(!ship.LockRangeM.HasValue)no.Add(new Blueprint.Refusal("passport_lacks","maneuver.corridor_max_m","lockRangeM"));
            else if(b.MaxM>ship.LockRangeM)no.Add(new Blueprint.Refusal("beyond_lock","maneuver.corridor_max_m",M(ship.LockRangeM.Value)));
        }

        // Null when the ship has it, else why not.
        static string Absent(Module m,ShipPassport ship){
            if(m==Module.Weapon)return ship.Trigger==null?"passport_lacks":null;
            if(m==Module.Propulsion)return !ship.Module.HasValue?"passport_lacks":ship.Module==ShipPassport.Propulsion.None?"no_such_module":null;
            return ship.Tackle==null?"passport_lacks":ship.Held(Kind(m))==null?"no_such_module":null;
        }
        internal static ShipPassport.Hold Kind(Module m){return m==Module.Web?ShipPassport.Hold.Web:ShipPassport.Hold.Scrambler;}

        static void CheckRule(Rule r,ShipPassport ship,List<Blueprint.Refusal> no){
            string at="rules."+r.Id;
            if(r.HoldS<0 || r.HoldS>LongestHoldS)no.Add(new Blueprint.Refusal("bad_time",at+".hold_s","0–"+LongestHoldS));
            // Shorter than a gesture is no pause at all.
            if(r.CooldownS<Blueprint.GestureMs/1000.0 || r.CooldownS>LongestCooldownS)no.Add(new Blueprint.Refusal("bad_time",at+".cooldown_s",Blueprint.GestureMs/1000.0+"–"+LongestCooldownS));
            foreach(var m in r.When.Where(c=>Of(c).Of.HasValue).Select(c=>Of(c).Of.Value).Concat(r.Module.HasValue?new[]{r.Module.Value}:new Module[0]).Distinct()){
                string absent=Absent(m,ship);
                if(absent!=null)no.Add(new Blueprint.Refusal(absent,at,Blueprint.Code(m)+(m==Module.Weapon?": module, slot":"")));
            }
            foreach(var c in r.When){
                var s=Of(c);
                bool up=c.Op==Op.Greater || c.Op==Op.GreaterOrEqual;
                string code=s.Binary?c.Op!=Op.Equal || c.Value!=0 && c.Value!=1?"not_binary":null:
                    c.Op==Op.Equal?"exact_number":c.Value<s.Min || c.Value>s.Max?"out_of_bounds":
                    c.Value<=s.Floor?"below_readable":s.AtLeast && !up?"count_not_complete":null;
                if(code!=null)no.Add(new Blueprint.Refusal(code,at,c+(code=="below_readable"?", > "+s.Floor:"")));
            }
            foreach(var g in r.When.GroupBy(c=>c.Signal).Where(g=>new Span(g).Empty))no.Add(new Blueprint.Refusal("never_true",at,String.Join(" & ",g)));
            var far=new Span(r.When.Where(c=>Of(c)==Blueprint.Distance));
            if(ship.LockRangeM.HasValue && far.Lo>=ship.LockRangeM)no.Add(new Blueprint.Refusal("target_beyond_lock",at,far.Lo+" / "+M(ship.LockRangeM.Value)));
            var state=r.Act==Act.OrderManeuver?Blueprint.Ordered:r.Module.HasValue?Blueprint.Active(r.Module.Value):null;
            if(state!=null && r.When.Any(c=>Of(c)==state && c.Value==(r.Act==Act.ModuleOff?0:1)))no.Add(new Blueprint.Refusal("changes_nothing",at,state.Name));
            if(r.Act==Act.ModuleOn && r.Module!=Module.Propulsion && Absent(r.Module.Value,ship)==null){
                bool weapon=r.Module==Module.Weapon;
                int? reach=weapon?ship.Trigger.LimitM:ship.Held(Kind(r.Module.Value)).RangeM;
                if(!reach.HasValue)no.Add(new Blueprint.Refusal("passport_lacks",at,Blueprint.Code(r.Module.Value)+(weapon?": limitM":": rangeM")));
                else if(far.Hi>reach)no.Add(new Blueprint.Refusal("beyond_module",at,(double.IsInfinity(far.Hi)?"—":M(far.Hi))+" / "+M(reach.Value)));
            }
        }

        // The numbers that satisfy some conditions on one signal together.
        sealed class Span {
            internal readonly double Lo=double.NegativeInfinity,Hi=double.PositiveInfinity;
            readonly bool open;
            internal Span(IEnumerable<Condition> all){
                foreach(var c in all){
                    if(c.Op!=Op.Less && c.Op!=Op.LessOrEqual && (c.Value>Lo || c.Value==Lo && c.Op==Op.Greater))Lo=c.Value;
                    if(c.Op!=Op.Greater && c.Op!=Op.GreaterOrEqual && c.Value<Hi)Hi=c.Value;
                }
                open=all.Any(c=>c.Op==Op.Greater && c.Value==Lo || c.Op==Op.Less && c.Value==Hi);
            }
            internal bool Empty {get{return Lo>Hi || Lo==Hi && open;}}
        }

        // Do some rules switch a module on and off for ever while nothing else
        // changes? Every situation the conditions can tell apart is tried with
        // every state of the modules. What a module changes by itself, such as
        // the own speed, keeps no two rules apart, and neither does a common
        // border: there the reading goes to and fro. Returns the rules of such a
        // circle, "?" when there are too many situations to try.
        const int MostSituations=200000;
        static string Circle(Rule[] rules){
            if(!rules.Any(r=>r.Act==Act.ModuleOff))return null;
            var hands=rules.Where(r=>r.Gesture).ToArray();
            var free=hands.SelectMany(r=>r.When).Select(c=>Of(c)).Distinct().Where(s=>!s.Driven && !s.Of.HasValue && s!=Blueprint.Ordered).ToArray();
            var points=free.Select(s=>{
                if(s.Binary)return new[]{0.0,1.0};
                var t=hands.SelectMany(r=>r.When).Where(c=>Of(c)==s).Select(c=>c.Value).Distinct().OrderBy(v=>v).ToArray();
                return t.Concat(t.Zip(t.Skip(1),(a,b)=>(a+b)/2)).Concat(new[]{t.First()-1,t.Last()+1}).ToArray();
            }).ToArray();
            if(points.Aggregate(1L,(n,p)=>Math.Min(MostSituations+1L,n*p.Length))>MostSituations)return "?";
            var at=new int[free.Length];
            while(true){
                // Rules this situation allows, apart from the state.
                var here=hands.Where(r=>r.When.All(c=>{
                    int i=Array.IndexOf(free,Of(c));
                    return i<0 || Touches(c,points[i][at[i]]);
                })).ToArray();
                if(here.Any(r=>r.Act==Act.ModuleOff))for(int start=0;start<2*OrderBit;start++){
                    var path=new List<KeyValuePair<int,Rule>>();
                    string found=Follow(here,start,path,new HashSet<int>());
                    if(found!=null)return found;
                }
                int k=0;
                while(k<at.Length && ++at[k]==points[k].Length)at[k++]=0;
                if(k==at.Length)return null;
            }
        }
        static bool Touches(Condition c,double v){
            return c.Op==Op.Equal?v==c.Value:c.Op==Op.Less || c.Op==Op.LessOrEqual?v<=c.Value:v>=c.Value;
        }
        static readonly int OrderBit=1<<Enum.GetValues(typeof(Module)).Length;
        static int Bit(Signal s){return s==Blueprint.Ordered?OrderBit:1<<(int)s.Of.Value;}
        static string Follow(Rule[] rules,int state,List<KeyValuePair<int,Rule>> path,HashSet<int> done){
            int back=path.FindIndex(p=>p.Key==state);
            if(back>=0)return String.Join(", ",path.Skip(back).Select(p=>p.Value.Id));
            if(done.Contains(state))return null;
            foreach(var r in rules){
                int bit=Bit(r.Module.HasValue?Blueprint.Active(r.Module.Value):Blueprint.Ordered),next=r.Act==Act.ModuleOff?state&~bit:state|bit;
                if(next==state || !r.When.All(c=>!(Of(c).Of.HasValue || Of(c)==Blueprint.Ordered) || ((state&Bit(Of(c)))!=0)==(c.Value==1)))continue;
                path.Add(new KeyValuePair<int,Rule>(state,r));
                string found=Follow(rules,next,path,done);
                if(found!=null)return found;
                path.RemoveAt(path.Count-1);
            }
            done.Add(state);
            return null;
        }
    }
}
