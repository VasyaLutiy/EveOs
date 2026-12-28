using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // Numbers of one ship and fit, told by a file. A field that is missing or
    // null stays missing. A field nobody knows is an error: a typing mistake
    // must not pass for a missing value.
    sealed class ShipPassport
    {
        internal enum Propulsion { None, Mwd, Afterburner }
        // Whose numbers these are. For people, and to tell two files apart.
        internal string Name {get;private set;}
        internal int? ShieldHp {get;private set;}
        internal int? ArmorHp {get;private set;}
        internal int? HullHp {get;private set;}
        internal int? CruiseMps {get;private set;}
        internal Propulsion? Module {get;private set;}
        internal int? ModuleMps {get;private set;}
        // Its place in the middle row, from the left, starting with 1.
        internal int? ModuleSlot {get;private set;}
        // One cycle, and whether the client repeats it by itself.
        internal int? ModuleCycleMs {get;private set;}
        internal bool? ModuleAutoRepeat {get;private set;}
        internal int? AlignMs {get;private set;}
        internal int? LockRangeM {get;private set;}
        // Null when the file does not tell.
        internal Weapon[] Weapons {get;private set;}
        // Modules that hold an enemy. Null when the file does not tell, empty
        // when the ship has none. These fields came later than the others, so
        // only who needs them misses them, see Missing.
        internal Holder[] Tackle {get;private set;}
        ShipPassport(){}

        internal enum Hold { Scrambler, Web }
        internal sealed class Holder {
            internal Hold Kind;
            internal string Name;
            internal int? RangeM;
            // As ModuleSlot.
            internal int? Slot;
            internal object Report(){return new {kind=Kind.ToString(),name=Name,rangeM=RangeM,slot=Slot};}
        }
        internal Holder Held(Hold kind){return (Tackle??new Holder[0]).FirstOrDefault(t=>t.Kind==kind);}

        // Any weapon in the same terms, drones too. How the numbers of the client
        // become these is written in the calibration skill, not here.
        internal sealed class Weapon {
            // Labels for people. Nothing is decided by them.
            internal string Name,Charge;
            // Works fully up to here, is of no use beyond, works badly closer.
            internal int? FullM,LimitM,MinM;
            // A main weapon limits the corridor. The range belongs to the charge,
            // so the same weapon with another one is another entry.
            internal bool? Main,Loaded;
            // Its picture on the HUD, by the name of the bindings, and its place in
            // the upper row. Only the weapon the reflex may start has both.
            internal string Module;
            internal int? Slot;
            internal string Label {get{return Charge==null?Name:Name+", "+Charge;}}
            // What cannot be told about it, null when nothing is missing. A weapon
            // that is out of use or no main weapon needs no numbers.
            internal string Lack {get{return Main==false || Loaded==false?null:!Main.HasValue?"main":
                Charge!=null && !Loaded.HasValue?"loaded":!FullM.HasValue?"fullM":!LimitM.HasValue?"limitM":null;}}
            internal object Report(){return new {name=Name,charge=Charge,loaded=Loaded,main=Main,fullM=FullM,limitM=LimitM,minM=MinM,module=Module,slot=Slot};}
        }
        // The weapons that limit the corridor, also when a number is missing.
        internal Weapon[] MainWeapons {get{return (Weapons??new Weapon[0]).Where(w=>w.Main==true && (w.Loaded??w.Charge==null)).ToArray();}}

        // The one the reflex may start. Null when none has a place, or several do.
        internal Weapon Trigger {get{
            var all=MainWeapons.Where(w=>w.Slot.HasValue).ToArray();
            return all.Length==1?all[0]:null;
        }}

        static readonly Dictionary<string,Propulsion> modules=new Dictionary<string,Propulsion>{
            {"none",Propulsion.None},{"mwd",Propulsion.Mwd},{"afterburner",Propulsion.Afterburner}};

        internal static ShipPassport Parse(string json){
            var m=Json.Parse(json) as Map;
            if(m==null)throw new FormatException("passport_not_an_object");
            string[] known={"shieldHp","armorHp","hullHp","cruiseMps","module","moduleMps","moduleSlot","alignS","lockRangeM","weapons",
                "name","moduleCycleS","moduleAutoRepeat","tackle"};
            Only(m,known,"");
            var p=new ShipPassport{
                ShieldHp=Whole(m,"shieldHp",1,10000000),ArmorHp=Whole(m,"armorHp",1,10000000),HullHp=Whole(m,"hullHp",1,10000000),
                CruiseMps=Rounded(m,"cruiseMps",ChaseSight.MinCruise,ChaseSight.MaxCruise,1),
                ModuleMps=Rounded(m,"moduleMps",ChaseSight.MinCruise,20000,1),ModuleSlot=Whole(m,"moduleSlot",1,4),
                AlignMs=Rounded(m,"alignS",.5,120,1000),LockRangeM=Rounded(m,"lockRangeM",500,MaxRangeM,1),Weapons=Armament(m),
                Name=Text(m,"name"),ModuleCycleMs=Rounded(m,"moduleCycleS",.5,120,1000),ModuleAutoRepeat=Flag(m,"moduleAutoRepeat"),Tackle=Holders(m)};
            object kind=m.Get("module");
            if(kind!=null){
                Propulsion which;
                if(!(kind is string) || !modules.TryGetValue((string)kind,out which))throw new FormatException("passport_invalid module");
                p.Module=which;
            }
            if(p.Module==Propulsion.None && (p.ModuleMps.HasValue || p.ModuleSlot.HasValue || p.ModuleCycleMs.HasValue || p.ModuleAutoRepeat.HasValue))throw new FormatException("passport_contradiction module none");
            if(p.ModuleMps<=p.CruiseMps)throw new FormatException("passport_contradiction moduleMps");
            // One place holds one module.
            var slots=new[]{p.ModuleSlot}.Concat((p.Tackle??new Holder[0]).Select(t=>t.Slot)).Where(v=>v.HasValue).ToArray();
            if(slots.Distinct().Count()!=slots.Length)throw new FormatException("passport_contradiction slots");
            return p;
        }
        const int MaxRangeM=500000;
        static void Only(Map m,string[] known,string where){
            string odd=m.Keys.FirstOrDefault(k=>!known.Contains(k));
            if(odd!=null)throw new FormatException("passport_unknown_field "+where+odd);
        }
        static Holder[] Holders(Map m){
            object v=m.Get("tackle");
            if(v==null)return null;
            var list=v as object[];
            if(list==null || list.Any(x=>!(x is Map)))throw new FormatException("passport_invalid tackle");
            var all=list.Select(x=>{
                var t=(Map)x;
                Only(t,new[]{"kind","name","rangeM","slot"},"tackle.");
                string kind=t.Get("kind") as string;
                if(kind!="scrambler" && kind!="web")throw new FormatException("passport_invalid tackle.kind");
                return new Holder{Kind=kind=="web"?Hold.Web:Hold.Scrambler,Name=Text(t,"name"),RangeM=Rounded(t,"rangeM",1,MaxRangeM,1),Slot=Whole(t,"slot",1,4)};
            }).ToArray();
            if(all.Select(t=>t.Kind).Distinct().Count()!=all.Length)throw new FormatException("passport_contradiction tackle.kind");
            return all;
        }
        static Weapon[] Armament(Map m){
            object v=m.Get("weapons");
            if(v==null)return null;
            var list=v as object[];
            if(list==null || list.Any(x=>!(x is Map)))throw new FormatException("passport_invalid weapons");
            return list.Select(x=>{
                var w=(Map)x;
                Only(w,new[]{"name","charge","loaded","main","fullM","limitM","minM","module","slot"},"weapons.");
                var one=new Weapon{Name=Text(w,"name"),Charge=Text(w,"charge"),Loaded=Flag(w,"loaded"),Main=Flag(w,"main"),
                    FullM=Rounded(w,"fullM",1,MaxRangeM,1),LimitM=Rounded(w,"limitM",1,MaxRangeM,1),MinM=Rounded(w,"minM",0,MaxRangeM,1),Module=Text(w,"module"),Slot=Whole(w,"slot",1,4)};
                if(one.Name==null)throw new FormatException("passport_invalid weapons.name");
                if((one.Module==null)!=(one.Slot==null))throw new FormatException("passport_contradiction "+one.Label+" module, slot");
                if(one.FullM>one.LimitM || one.MinM>=one.LimitM)throw new FormatException("passport_contradiction "+one.Label);
                return one;
            }).ToArray();
        }
        static string Text(Map m,string name){
            object v=m.Get(name);
            if(v==null)return null;
            if(!(v is string) || ((string)v).Trim().Length==0 || ((string)v).Length>96)throw new FormatException("passport_invalid "+name);
            return ((string)v).Trim();
        }
        static bool? Flag(Map m,string name){
            object v=m.Get(name);
            if(v!=null && !(v is bool))throw new FormatException("passport_invalid "+name);
            return (bool?)v;
        }
        static double? Number(Map m,string name,double min,double max){
            object v=m.Get(name);
            if(v==null)return null;
            if(!(v is int || v is decimal || v is double))throw new FormatException("passport_invalid "+name);
            double d=Convert.ToDouble(v,CultureInfo.InvariantCulture);
            if(!(d>=min && d<=max))throw new FormatException("passport_invalid "+name);
            return d;
        }
        static int? Whole(Map m,string name,int min,int max){
            double? d=Number(m,name,min,max);
            if(d.HasValue && d!=Math.Floor(d.Value))throw new FormatException("passport_invalid "+name);
            return (int?)d;
        }
        static int? Rounded(Map m,string name,double min,double max,int scale){
            double? d=Number(m,name,min,max);
            return d.HasValue?(int?)Math.Round(d.Value*scale):null;
        }

        int?[] Hp {get{return new[]{ShieldHp,ArmorHp,HullHp};}}
        // All three layers are needed to compare the arcs of the HUD.
        internal bool Checkable {get{return Hp.All(v=>v.HasValue);}}
        // Why the HUD belongs to another fit, null when nothing contradicts.
        // ring: painted degrees of shield, armour, hull, null when not all were
        // seen. tooltip: maximum HP of the same layers where the client shows it.
        internal string Mismatch(double[] ring,int?[] tooltip){
            string[] names={"shield","armor","hull"};
            for(int i=0;i<3;i++)if(tooltip!=null && tooltip[i].HasValue && Hp[i].HasValue && Math.Abs(tooltip[i].Value-Hp[i].Value)>1)
                return names[i]+"_hp hud "+tooltip[i]+" passport "+Hp[i];
            if(ring==null || !Checkable)return null;
            var hp=Hp.Select(v=>v.Value).ToArray();
            for(int i=0;i<3;i++){
                double expected=HugeFit.Expected(ring,hp,i);
                if(Math.Abs(expected-ring[i])>HugeFit.Off)return names[i]+"_arc hud "+ring[i].ToString("0.0",CultureInfo.InvariantCulture)+
                    " passport "+expected.ToString("0.0",CultureInfo.InvariantCulture);
            }
            return null;
        }
        // What this file does not tell, in the names it uses.
        internal string[] Missing(){
            bool none=Module==Propulsion.None;
            return new Dictionary<string,bool>{{"shieldHp",ShieldHp.HasValue},{"armorHp",ArmorHp.HasValue},{"hullHp",HullHp.HasValue},
                {"cruiseMps",CruiseMps.HasValue},{"module",Module.HasValue},{"moduleMps",none || ModuleMps.HasValue},
                {"moduleSlot",none || ModuleSlot.HasValue},{"alignS",AlignMs.HasValue},{"lockRangeM",LockRangeM.HasValue},
                {"weapons",Weapons!=null}}.Where(x=>!x.Value).Select(x=>x.Key)
                .Concat((Weapons??new Weapon[0]).Where(w=>w.Lack!=null).Select(w=>w.Label+": "+w.Lack)).ToArray();
        }
        internal object Report(){
            return new {name=Name,shieldHp=ShieldHp,armorHp=ArmorHp,hullHp=HullHp,cruiseMps=CruiseMps,module=Module.HasValue?Module.ToString():null,
                moduleMps=ModuleMps,moduleSlot=ModuleSlot,moduleCycleMs=ModuleCycleMs,moduleAutoRepeat=ModuleAutoRepeat,alignMs=AlignMs,lockRangeM=LockRangeM,
                weapons=Weapons==null?null:Weapons.Select(w=>w.Report()).ToArray(),
                tackle=Tackle==null?null:Tackle.Select(t=>t.Report()).ToArray(),missing=Missing()};
        }
    }
}
