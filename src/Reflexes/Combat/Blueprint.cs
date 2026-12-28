using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // The rules of one fight for one ship. A model writes them before undocking,
    // a file brings them here, BlueprintCheck compares them with the passport
    // and RuleTable executes them. Here stands what a rule may ask and do in
    // this game. No rule, range or name of a ship belongs into this code, see
    // docs/BLUEPRINT.md. The set of signals and actions is closed: whatever is
    // not in it is refused, never guessed.
    sealed class Blueprint
    {
        internal const int Version=1;
        internal enum Act { OrderManeuver, ModuleOn, ModuleOff, Alert }
        internal enum Module { Propulsion, Scrambler, Web, Weapon }
        internal enum Order { Orbit, KeepAtRange }

        // What the eyes offer. The limits here are those of the reading, the
        // same for every ship.
        internal sealed class Signal {
            internal readonly string Name;
            internal readonly double Min,Max;
            // 1 or 0 and nothing between.
            internal bool Binary;
            // Below this level only "not more than this" is known.
            internal double Floor=double.NegativeInfinity;
            // Something of it may stay unseen, so it is a lower bound.
            internal bool AtLeast;
            // The state of this module.
            internal Module? Of;
            // A module changes it by itself, so it keeps no two rules apart.
            internal bool Driven;
            internal Signal(string name,double min,double max){Name=name;Min=min;Max=max;}
        }
        internal static readonly Signal
            Distance=new Signal("target_distance_m",0,500000),
            Closing=new Signal("target_closing_mps",-20000,20000){Driven=true},
            Velocity=new Signal("target_velocity_mps",0,20000){Driven=true},
            OwnSpeed=new Signal("own_speed_mps",0,20000){Driven=true},
            Shield=new Signal("shield_pct",0,100){Floor=22},
            ShieldLeft=new Signal("shield_time_left_s",0,3600),
            Capacitor=new Signal("capacitor_pct",0,100){Floor=54,Driven=true},
            SinceOrder=new Signal("seconds_since_order",0,3600),
            Ordered=new Signal("order_active",0,1){Binary=true},
            PropulsionOn=new Signal("mwd_or_ab_active",0,1){Binary=true,Of=Module.Propulsion},
            ScramblerOn=new Signal("scrambler_active",0,1){Binary=true,Of=Module.Scrambler},
            WebOn=new Signal("web_active",0,1){Binary=true,Of=Module.Web},
            WeaponOn=new Signal("weapon_active",0,1){Binary=true,Of=Module.Weapon},
            Nearer=new Signal("nearer_enemy",0,1){Binary=true},
            Enemies=new Signal("enemies_in_overview",0,100){AtLeast=true};
        internal static readonly Signal[] Signals={Distance,Closing,Velocity,OwnSpeed,Shield,ShieldLeft,Capacitor,SinceOrder,Ordered,
            PropulsionOn,ScramblerOn,WebOn,WeaponOn,Nearer,Enemies};
        internal static Signal Active(Module m){return Signals.First(s=>s.Of==m);}
        internal static Signal Named(string name){return Signals.FirstOrDefault(s=>s.Name==name);}

        static readonly Dictionary<string,Act> acts=new Dictionary<string,Act>{
            {"order_maneuver",Act.OrderManeuver},{"module_on",Act.ModuleOn},{"module_off",Act.ModuleOff},{"alert",Act.Alert}};
        static readonly Dictionary<string,Module> modules=new Dictionary<string,Module>{
            {"mwd_or_ab",Module.Propulsion},{"scrambler",Module.Scrambler},{"web",Module.Web},{"weapon",Module.Weapon}};
        static readonly Dictionary<string,Order> orders=new Dictionary<string,Order>{{"orbit",Order.Orbit},{"keep_at_range",Order.KeepAtRange}};
        internal static string Code<T>(T value){
            object v=value;
            return v is Act?acts.First(x=>x.Value.Equals(v)).Key:
                v is Module?modules.First(x=>x.Value.Equals(v)).Key:orders.First(x=>x.Value.Equals(v)).Key;
        }

        // A held key, a click and the way back of the mouse.
        internal const int GestureMs=1000;
        // MWD was confirmed 1,922 to 3,162 ms after the key (#31).
        const int UnconfirmedMs=5000;
        internal static readonly string ManeuverAction=Name(Act.OrderManeuver,null);
        static string Name(Act act,Module? module){return Code(act)+(module.HasValue?" "+Code(module.Value):"");}
        static IEnumerable<RuleTable.Action> Actions(){
            yield return new RuleTable.Action(Name(Act.Alert,null));
            yield return new RuleTable.Action(ManeuverAction,Ordered.Name,1);
            foreach(var m in modules.Values){
                yield return new RuleTable.Action(Name(Act.ModuleOn,m),Active(m).Name,1);
                yield return new RuleTable.Action(Name(Act.ModuleOff,m),Active(m).Name,0);
            }
        }
        internal RuleTable Table(){return new RuleTable(Signals.Select(s=>s.Name),Actions(),Rules,GestureMs,ChaseRule.GapMs,UnconfirmedMs);}

        internal sealed class Rule : RuleTable.Rule {
            internal string Text,Why;
            internal Act Act;
            internal Module? Module;
            // Uses the hands of the reflex. An alert is only words.
            internal bool Gesture {get{return Act!=Act.Alert;}}
        }
        // Setting names a default range of the client, which the HUD can prove.
        // Every other step is text for the pilot.
        internal sealed class Step {
            internal string What,Value,Why;
            internal Order? Setting;
            internal int? Metres;
        }

        internal string Ship,Why;
        internal Step[] Preflight;
        internal Order Maneuver;
        internal int ClientRangeM,MinM,MaxM;
        // So many enemies in Overview the reflex may fight, one after another.
        // The bound is not about any ship: a whole group of five was recorded,
        // rows and cards, and the cards have six places. One place stays free,
        // so that a card that is gone is never one that did not fit.
        internal const int MostEnemies=5;
        internal int MaxEnemies=1;
        internal bool Group {get{return MaxEnemies>1;}}
        // With this section the reflex takes its targets from the table of pilots
        // by itself (#141). Whom it may attack is the profile of the operator, the
        // blueprint only narrows it. Null: every target is locked by somebody else.
        internal sealed class Trap {internal int WithinM;internal string[] Colours;internal string Why;}
        internal Trap Ambush;
        // One target after another, so what the last one left on the screen may lie.
        internal bool Many {get{return Group || Ambush!=null;}}
        internal Rule[] Rules;
        internal string[] Missing,WeakPoints;
        internal bool Inside(int m){return m>=MinM && m<=MaxM;}

        // Why a blueprint does not load. Where is the place in the file.
        internal sealed class Refusal {
            internal readonly string Code,Where,Detail;
            internal Refusal(string code,string where,string detail=null){Code=code;Where=where;Detail=detail;}
            public override string ToString(){return Code+" "+Where+(Detail==null?"":" "+Detail);}
        }
        internal sealed class FormatError : Exception {
            internal readonly Refusal Refusal;
            internal FormatError(string code,string where,string detail=null):base(code+" "+where){Refusal=new Refusal(code,where,detail);}
        }

        // Every field is required, one that is not known is an error: a typing
        // mistake must not pass for a rule that never fires. The number of enemies
        // may be missing, then it is one, as before that field existed. So may the
        // ambush, and the colours in it: then they are those of the profile.
        internal static Blueprint Parse(string json){
            object data;
            try{data=Json.Parse(json);}
            catch(Exception e){throw new FormatError("not_json","file",e.Message);}
            var m=data as Map;
            if(m==null)throw new FormatError("wrong_type","file","object");
            // Before anything else: another version may have other fields.
            if(!m.ContainsKey("version"))throw new FormatError("missing_field","version");
            if(!(m["version"] is int) || (int)m["version"]!=Version)throw new FormatError("unknown_version","version",Convert.ToString(m["version"],CultureInfo.InvariantCulture));
            const string crowd="max_enemies",trap="ambush",colours="colours";
            var fields=new List<string>{"version","ship","preflight","maneuver","rules","missing","weak_points"};
            if(m.ContainsKey(crowd))fields.Add(crowd);
            if(m.ContainsKey(trap))fields.Add(trap);
            Exactly(m,"",fields.ToArray());
            var move=Object(m,"maneuver","maneuver");
            Exactly(move,"maneuver.","kind","client_range_m","corridor_min_m","corridor_max_m","why");
            var b=new Blueprint{Ship=Text(m,"ship","",96),
                Preflight=Objects(m,"preflight","",32).Select((s,i)=>{
                    string at="preflight["+i+"].";
                    Exactly(s,at,"what","value","why","setting","metres");
                    var step=new Step{What=Text(s,"what",at,2000),Value=Text(s,"value",at,2000),Why=Text(s,"why",at,2000),Metres=Metres(s,"metres",at,true)};
                    if(s["setting"]!=null)step.Setting=Known(orders,s,"setting",at);
                    if(step.Setting.HasValue!=step.Metres.HasValue)throw new FormatError("setting_incomplete",at+(step.Setting.HasValue?"metres":"setting"));
                    return step;
                }).ToArray(),
                Maneuver=Known(orders,move,"kind","maneuver."),ClientRangeM=Metres(move,"client_range_m","maneuver.").Value,
                MinM=Metres(move,"corridor_min_m","maneuver.").Value,MaxM=Metres(move,"corridor_max_m","maneuver.").Value,Why=Text(move,"why","maneuver.",2000),
                Rules=Objects(m,"rules","",MaxRules).Select((r,i)=>ReadRule(r,"rules["+i+"].")).ToArray(),
                Missing=Texts(m,"missing"),WeakPoints=Texts(m,"weak_points")};
            if(m.ContainsKey(crowd)){
                double most=Number(m,crowd,"");
                if(most!=Math.Floor(most) || most<1 || most>MostEnemies)throw new FormatError("bad_enemies",crowd,"1–"+MostEnemies);
                b.MaxEnemies=(int)most;
            }
            if(m.ContainsKey(trap)){
                var a=Object(m,trap,trap);
                bool narrow=a.ContainsKey(colours);
                Exactly(a,"ambush.",narrow?new[]{"within_m","why",colours}:new[]{"within_m","why"});
                b.Ambush=new Trap{WithinM=Metres(a,"within_m","ambush.").Value,Why=Text(a,"why","ambush.",2000)};
                if(narrow && a[colours]!=null){
                    b.Ambush.Colours=Texts(a,colours,"ambush.");
                    if(b.Ambush.Colours.Length==0)throw new FormatError("empty","ambush.colours");
                }
            }
            if(b.Rules.Length==0)throw new FormatError("empty","rules");
            var twice=b.Rules.GroupBy(r=>r.Id).FirstOrDefault(g=>g.Count()>1);
            if(twice!=null)throw new FormatError("duplicate_rule","rules",twice.Key);
            return b;
        }
        const int MaxRules=32,MaxConditions=16;
        static Rule ReadRule(Map r,string at){
            Exactly(r,at,"id","when","hold_s","action","module","text","cooldown_s","why");
            string id=Text(r,"id",at,64);
            if(!Regex.IsMatch(id,@"\A[A-Za-z0-9_\-]+\z"))throw new FormatError("bad_id",at+"id",id);
            // From here on people find the rule by its name.
            at="rules."+id+".";
            var when=Objects(r,"when",at,MaxConditions).Select((c,i)=>{
                string to=at+"when["+i+"].";
                Exactly(c,to,"signal","op","value");
                string name=Text(c,"signal",to,64);
                if(Named(name)==null)throw new FormatError("unknown_signal",to+"signal",name);
                var op=RuleTable.Sign(c["op"] as string);
                if(!op.HasValue)throw new FormatError("unknown_value",to+"op",c["op"] as string??"—");
                return new RuleTable.Condition{Signal=name,Op=op.Value,Value=Number(c,"value",to)};
            }).ToArray();
            if(when.Length==0)throw new FormatError("empty",at+"when");
            var rule=new Rule{Id=id,When=when,HoldS=Number(r,"hold_s",at),CooldownS=Number(r,"cooldown_s",at),Act=Known(acts,r,"action",at),Why=Text(r,"why",at,2000)};
            if(r["module"]!=null)rule.Module=Known(modules,r,"module",at);
            if(r["text"]!=null)rule.Text=Text(r,"text",at,400);
            rule.Action=Name(rule.Act,rule.Module);
            bool switches=rule.Act==Act.ModuleOn || rule.Act==Act.ModuleOff;
            if(switches!=rule.Module.HasValue)throw new FormatError("action_fields",at+"module",Code(rule.Act));
            if((rule.Act==Act.Alert)!=(rule.Text!=null))throw new FormatError("action_fields",at+"text",Code(rule.Act));
            return rule;
        }
        static void Exactly(Map m,string at,params string[] fields){
            string odd=m.Keys.FirstOrDefault(k=>!fields.Contains(k));
            if(odd!=null)throw new FormatError("unknown_field",at+odd);
            string no=fields.FirstOrDefault(f=>!m.ContainsKey(f));
            if(no!=null)throw new FormatError("missing_field",at+no);
        }
        static Map Object(Map m,string field,string where){
            var v=m[field] as Map;
            if(v==null)throw new FormatError("wrong_type",where,"object");
            return v;
        }
        static Map[] Objects(Map m,string field,string at,int most){
            var v=m[field] as object[];
            if(v==null || v.Any(x=>!(x is Map)))throw new FormatError("wrong_type",at+field,"list of objects");
            if(v.Length>most)throw new FormatError("too_many",at+field,most.ToString(CultureInfo.InvariantCulture));
            return v.Cast<Map>().ToArray();
        }
        static string[] Texts(Map m,string field,string at=""){
            var v=m[field] as object[];
            if(v==null || v.Any(x=>!(x is string)))throw new FormatError("wrong_type",at+field,"list of texts");
            return v.Cast<string>().ToArray();
        }
        static string Text(Map m,string field,string at,int most){
            string v=m[field] as string;
            if(v==null || v.Trim()=="")throw new FormatError("wrong_type",at+field,"text");
            if(v.Length>most)throw new FormatError("too_long",at+field,most.ToString(CultureInfo.InvariantCulture));
            return v.Trim();
        }
        static T Known<T>(Dictionary<string,T> set,Map m,string field,string at){
            string v=m[field] as string;
            T found;
            if(v==null || !set.TryGetValue(v,out found))throw new FormatError("unknown_value",at+field,v??"—");
            return found;
        }
        static double Number(Map m,string field,string at){
            object v=m[field];
            if(!(v is int || v is long || v is decimal || v is double))throw new FormatError("wrong_type",at+field,"number");
            double d=Convert.ToDouble(v,CultureInfo.InvariantCulture);
            if(double.IsNaN(d) || double.IsInfinity(d))throw new FormatError("wrong_type",at+field,"number");
            return d;
        }
        static int? Metres(Map m,string field,string at,bool optional=false){
            if(optional && m[field]==null)return null;
            double d=Number(m,field,at);
            if(d!=Math.Floor(d) || d<1 || d>Distance.Max)throw new FormatError("bad_metres",at+field,d.ToString("0.###",CultureInfo.InvariantCulture));
            return (int)d;
        }
    }
}
