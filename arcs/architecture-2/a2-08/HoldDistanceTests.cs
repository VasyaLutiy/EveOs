using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Act=EveOS.HoldDistance.Act;
using Kind=EveOS.HoldDistance.Kind;

namespace EveOS
{
    // Numbers and time only. Enemies share names, so a test names them itself.
    sealed class HoldBench
    {
        internal sealed class Foe {
            internal double At,Closing;
            internal int? Speed;
            internal int Slot=-1;
            internal bool Selected,Still,NoDistance,NoRadial,NoCardDistance;
        }
        internal readonly List<Foe> Foes=new List<Foe>();
        internal readonly ShipPassport Ship;
        internal readonly HoldDistance.Task Task;
        internal readonly HoldDistance Skill;
        internal readonly HoldReport Report;
        internal readonly List<HoldDistance.Answer> Made=new List<HoldDistance.Answer>();
        internal readonly List<HoldDistance.Event> Events=new List<HoldDistance.Event>();
        internal HoldDistance.Answer Seen;
        internal long Now=1000;
        internal int Step=400,Active,N;
        internal string Mode="Q";
        internal HugePanelReader.CaptionState Caption=HugePanelReader.CaptionState.Known;
        internal int? Range,Own;
        internal bool? Module=false;
        internal double? Shield=100;
        internal double[] Ring;
        internal bool NoCards,NoRows,Capsule;
        internal string ShieldIssue="covered";
        internal HoldBench(ShipPassport ship,int minKm,int maxKm,long until=long.MaxValue){
            Ship=ship;Task=new HoldDistance.Task(minKm*1000,maxKm*1000,until);Skill=new HoldDistance(ship,Task);
            Report=new HoldReport(ship,Task,Skill);Own=ship.CruiseMps;
        }
        internal Foe Add(double m,double closing,int? speed,int slot,bool selected=false){
            var f=new Foe{At=m,Closing=closing,Speed=speed,Slot=slot,Selected=selected};
            Foes.Add(f);
            return f;
        }
        static int Print(double d){return d>=10000?(int)Math.Round(d/1000)*1000:(int)d;}
        internal HoldDistance.Answer Frame(){
            Now+=Step;N++;
            foreach(var f in Foes)f.At=Math.Max(500,f.At-f.Closing*Step/1000);
            bool order=Caption==HugePanelReader.CaptionState.Known;
            Seen=Skill.Observe(new HoldDistance.Observation{ModuleOn=Module,ShieldPct=Shield,ShieldDoubt=.5,ShieldIssue=Shield.HasValue?null:ShieldIssue,Ring=Ring,Capsule=Capsule,
                Seen=new ChaseRule.Observation{At=Now,Mode=order?Mode:null,Caption=Caption,RangeKm=order?Range:null,OwnMps=Own,MwdOn=Module,
                    Rows=NoRows?null:Foes.OrderBy(f=>f.At).Select(f=>new OverviewContact{Hostile=true,Selected=f.Selected,Distance=f.NoDistance?(int?)null:Print(f.At),
                        Velocity=f.Still?null:f.Speed,Radial=f.Still||f.NoRadial?(int?)null:-(int)f.Closing,Immobile=f.Still}).ToArray(),
                    Cards=NoCards?null:Foes.Where(f=>f.Slot>=0).OrderBy(f=>f.Slot).Select(f=>new TargetCard{Slot=f.Slot,Distance=f.NoCardDistance?(int?)null:Print(f.At),Active=f.Slot==Active}).ToArray()}});
            Report.Add(new ChaseFrame{N=N,At=Now,Utc=new DateTime(2026,1,1,12,0,0,DateTimeKind.Utc).AddMilliseconds(Now)},Seen);
            if(Seen.Act!=Act.None)Made.Add(Seen);
            Events.AddRange(Seen.Events);
            return Seen;
        }
        internal void Run(int ms){for(int t=0;t<ms;t+=Step)Frame();}
        internal HoldDistance.Answer First(int ms){
            int before=Made.Count;
            for(int t=0;t<ms && Made.Count==before;t+=Step)Frame();
            return Made.Skip(before).FirstOrDefault();
        }
        // The client shows the caption over the row selected at that moment.
        internal void Keep(Foe f,int km){
            foreach(var x in Foes)x.Selected=x==f;
            Mode="E";Range=km;
        }
        internal int Count(Kind k){return Events.Count(e=>e.Kind==k);}
        internal string Told(){return String.Join(" ",Made.Select(a=>a.Act+"/"+a.Reason+"/"+a.Side+"/"+a.DistanceM))+" now "+Seen.Reason+" events "+
            String.Join(" ",Events.Select(e=>e.Kind+":"+e.Part+e.Reason));}
    }

    static class HoldDistanceTests
    {
        static void Verify(bool ok,string what){if(!ok)throw new InvalidOperationException(what);}
        static void Pass(string name){Console.WriteLine("PASS hold distance: "+name);}

        // Three ships through one set. Made up, but of the kind that is flown:
        // missiles know one range, turrets two and a minimum, drones the range
        // of their control. The corridor belongs to the task, not to the ship.
        sealed class Ship {internal string Name,Json;internal int Min,Max;}
        static readonly Ship[] ships={
            new Ship{Name="fast frigate, MWD, missiles",Min=20,Max=30,Json="{'shieldHp':2400,'armorHp':650,'hullHp':440,'cruiseMps':420,'module':'mwd','moduleMps':2600,'moduleSlot':1,"+
                "'alignS':3.1,'lockRangeM':41000,'weapons':[{'name':'launcher','charge':'far','loaded':true,'main':true,'fullM':36000,'limitM':36000},"+
                "{'name':'launcher','charge':'near','loaded':false,'main':true,'fullM':18000,'limitM':18000}]}"},
            new Ship{Name="cruiser, afterburner, turrets",Min=12,Max=20,Json="{'shieldHp':7900,'armorHp':1450,'hullHp':1600,'cruiseMps':290,'module':'afterburner','moduleMps':640,'moduleSlot':1,"+
                "'alignS':7,'lockRangeM':60000,'weapons':[{'name':'turret','charge':'slug','loaded':true,'main':true,'fullM':15000,'limitM':24000,'minM':5000},"+
                "{'name':'drones','main':false,'fullM':10000,'limitM':10000}]}"},
            new Ship{Name="slow ship, afterburner, drones",Min=30,Max=45,Json="{'shieldHp':20000,'armorHp':9000,'hullHp':12000,'cruiseMps':95,'module':'afterburner','moduleMps':210,'moduleSlot':3,"+
                "'alignS':17,'lockRangeM':75000,'weapons':[{'name':'drones','main':true,'fullM':57000,'limitM':57000}]}"}};
        static ShipPassport Parse(string json){return ShipPassport.Parse(json.Replace('\'','"'));}
        static ShipPassport Without(Ship s,string field){
            string json=field=="weapons"?Regex.Replace(s.Json,",'weapons':\\[.*\\]",""):Regex.Replace(s.Json,"'"+field+"':('[^']*'|[^,}]*),?","").Replace(",}","}");
            Verify(json!=s.Json,"no field "+field);
            return Parse(json);
        }
        static HoldBench Bench(Ship s){return new HoldBench(Parse(s.Json),s.Min,s.Max);}

        // Every number below comes from the passport and the task.
        static void Scenarios(Ship s){
            Func<HoldBench> bench=()=>Bench(s);
            var p=Parse(s.Json);
            double min=s.Min*1000,max=s.Max*1000,mid=(min+max)/2;
            int cruise=p.CruiseMps.Value,boost=p.ModuleMps.Value,lead=p.AlignMs.Value+1000;
            int slower=cruise*8/10,between=(cruise+boost)/2,faster=boost*3/2;
            Action<HoldBench,Act,string,string> only=(x,act,side,what)=>Verify(x.Made.Count==1 && x.Made[0].Act==act && x.Made[0].Side==side,s.Name+", "+what+": "+x.Told());

            // Inside the corridor, an orbit that breathes.
            var b=bench();
            var foe=b.Add(mid,0,slower,0,true);
            for(int i=0;i<200;i++){foe.Closing=cruise/8*(i/10%2==0?1:-1);b.Frame();}
            Verify(b.Made.Count==0 && b.Seen.Reason=="inside_corridor","quiet "+b.Told());

            // It comes at a speed the ship can fly itself, with its module, or not
            // at all. Nobody does anything, so nothing may be repeated.
            foreach(var g in new[]{new {speed=slower,act=Act.Keep},new {speed=between,act=Act.KeepAndModule},new {speed=faster,act=Act.CannotHold}}){
                b=bench();
                foe=b.Add(max+g.speed*4,g.speed,g.speed,0,true);
                var first=b.First(600000);
                Verify(first!=null && first.Act==g.act,s.Name+" at "+g.speed+": "+b.Told());
                // In time: when the ship has turned, it is not yet far inside.
                Verify(first.DistanceM>min && foe.At-g.speed*lead/1000.0>min-g.speed*1.5-1000,"in time at "+g.speed+" "+b.Told());
                while(foe.At>min/2)b.Frame();
                foe.Closing=0;b.Run(4*lead);
                // Who was too fast and stops can be left behind after all.
                if(g.act==Act.CannotHold)Verify(b.Made.Count==2 && b.Made[1].Act==Act.Keep,"it stopped "+b.Told());
                else only(b,g.act,"near","ignored at "+g.speed);
            }
            // The same on the other side.
            b=bench();
            foe=b.Add(mid,-slower,slower,0,true);b.First(600000);b.Run(60000);
            only(b,Act.Keep,"far","it leaves");
            Verify(b.Made[0].DistanceM<=max,"before it is out "+b.Told());
            // Out of reach from the start, comes back by itself, stays away.
            b=bench();
            foe=b.Add(max*2,cruise/2,slower,0,true);b.Run(8000);
            Verify(b.Made.Count==0 && b.Seen.Reason=="returning" && b.Seen.Outside,"returning "+b.Told());
            foe.Closing=0;b.Run(8000);
            only(b,Act.Keep,"far","stays outside");

            // The operator takes the advice, then the enemy gets faster.
            b=bench();
            foe=b.Add(max,slower,slower,0,true);
            b.First(600000);
            b.Keep(foe,s.Max);foe.Closing=0;b.Run(2*lead);
            Verify(b.Made.Count==1 && b.Seen.OrderOn=="target","obeyed "+b.Told());
            foe.Speed=between;foe.Closing=between-cruise;foe.At=min+500;
            var next=b.First(4*lead);
            Verify(next!=null && next.Act==Act.Module && next.Reason=="cruise_too_slow",s.Name+" module "+b.Told());
            b.Module=true;b.Own=boost;foe.Closing=between-boost;b.Run(3000);
            Verify(b.Made.Count==2,"module is on "+b.Told());
            // The cycle is over, the enemy is still there.
            b.Module=false;b.Own=cruise;foe.Closing=between-cruise;foe.At=min+500;
            next=b.First(3000);
            Verify(next!=null && next.Act==Act.Module,"the next cycle "+b.Told());
            // One advice, however long the module stays dark.
            foe.At=min/2;foe.Closing=0;b.Run(3*lead);
            Verify(b.Made.Count==3,"the next cycle is said once "+b.Told());
            // It gets faster right after the advice. The ship is still turning,
            // nothing new is said before that is over.
            b=bench();
            foe=b.Add(max,slower,slower,0,true);
            long said=b.First(600000).At;
            foe.Speed=between;foe.Closing=between-cruise;foe.At=min;
            next=b.First(4*lead);
            Verify(next!=null && next.Act==Act.KeepAndModule && next.At-said>=lead,"while it takes effect "+b.Told());
            // One misread frame is no departure.
            b=bench();
            foe=b.Add(mid,0,slower,0,true);b.Run(3000);
            foe.At=min-2000;b.Frame();foe.At=mid;b.Run(3000);
            Verify(b.Made.Count==0,"one frame "+b.Told());
            // Keep still flies towards an enemy beyond its range. The module waits.
            b=bench();
            foe=b.Add(max+between*3,between,between,0,true);
            b.Frame();b.Keep(foe,s.Min+1);b.Own=cruise;b.Run(3000);
            next=b.First(600000);
            Verify(next.Act==Act.Module && next.DistanceM-between*2<(s.Min+1)*1000+1000,"towards it "+b.Told());
            // An order that already holds needs no words.
            b=bench();
            foe=b.Add(max+1000,slower,slower,0,true);
            b.Frame();b.Keep(foe,s.Max);b.Run(1200);foe.At=min+500;b.Run(4000);
            Verify(b.Made.Count==0 && b.Seen.Reason=="order_holds","the order holds "+b.Told());
            // Keep on the right enemy, but at a range outside of the corridor.
            b=bench();
            foe=b.Add(min-1500,0,slower,0,true);
            b.Mode="Q";b.Frame();b.Keep(foe,s.Min/3);b.Run(6000);
            Verify(b.Made.Count==1 && b.Made[0].Act==Act.Keep && b.Made[0].Reason!="cruise_too_slow","range outside "+b.Told());

            // Somebody else comes nearer. Twice, with a pause.
            b=bench();
            foe=b.Add(mid,0,slower,0,true);
            var other=b.Add(max+5000,0,slower,-1);
            b.Run(3000);
            for(int i=0;i<2;i++){
                other.At=min-3000;b.Run(4000);
                b.Shield-=10;b.Run(4000);
                other.At=max+5000;b.Run(4000);
                b.Shield-=5;b.Run(1200);
            }
            Verify(b.Count(Kind.NearerEnemy)==2 && b.Count(Kind.NearerOver)==2 && b.Skill.NearerCount==2,s.Name+" nearer "+b.Told());
            Verify(b.Count(Kind.Assigned)==1 && b.Seen.Assignment==1 && b.Seen.Enemy.HasValue && Math.Abs(b.Seen.DistanceM.Value-mid)<=1000,"the target stays "+b.Told());
            // A structure shoots as well.
            other.Still=true;other.At=min-3000;b.Run(4000);
            Verify(b.Events.Last(e=>e.Kind==Kind.NearerEnemy).Structure && b.Skill.NearerCount==3,"a structure "+b.Told());
            Verify(Math.Abs(b.Skill.NearerLostPct-20)<.01 && b.Events.Where(e=>e.Kind==Kind.NearerOver).All(e=>Math.Abs(e.LostHp.Value-p.ShieldHp.Value/10.0)<=1),"loss "+b.Skill.NearerLostPct);
        }

        static void Orders(){
            // The numbers of a real cruiser, rounded.
            const string cruiser="{'cruiseMps':290,'alignS':7,'lockRangeM':60000,'weapons':[{'name':'launcher','charge':'loaded one','loaded':true,'main':true,'fullM':22000,'limitM':22000},"+
                "{'name':'drones','main':false,'fullM':25000,'limitM':25000}]}";
            Func<string,int,int,string> check=(json,min,max)=>{
                var ship=Parse(json);
                var task=new HoldDistance.Task(min*1000,max*1000,long.MaxValue);
                var no=task.Refusal(ship);
                bool thrown=false;
                try{new HoldDistance(ship,task);}catch(ArgumentException){thrown=true;}
                Verify(thrown==(no!=null),"a refused order cannot start");
                Verify(no==null || HoldWords.Limit(no,task).Length>20,"words");
                return no!=null?no.Reason+" "+no.Weapon+" "+no.M:"ok "+String.Join(" ",task.Notes(ship).Select(n=>n.Reason+" "+n.Weapon+" "+n.M));
            };
            Action<string,string,string> same=(got,want,what)=>Verify(got.Trim()==want,what+": "+got);
            same(check(cruiser,20,30),"corridor_beyond_weapon launcher, loaded one 22000","20-30 km");
            same(check(cruiser,12,20),"ok","12-20 km");
            same(check(cruiser,20,21),"corridor_invalid","narrow");
            same(check(cruiser.Replace("60000","18000"),12,20),"corridor_beyond_lock  18000","lock range");
            string turret=ships[1].Json;
            same(check(turret,12,14),"ok","turret, full");
            same(check(turret,12,20),"ok corridor_beyond_full turret, slug 15000","turret, falloff");
            same(check(turret,3,20),"ok corridor_beyond_full turret, slug 15000 corridor_below_minimum turret, slug 5000","turret, too near");
            same(check(turret,12,25),"corridor_beyond_weapon turret, slug 24000","turret, beyond");
            // Two main weapons: the shorter one decides, whatever the order.
            string two=turret.Replace("'main':false","'main':true");
            same(check(two,5,25),"corridor_beyond_weapon drones 10000","both are too short, the shorter one is named");
            same(check(two,5,14),"corridor_beyond_weapon drones 10000","the shortest of two");
            string first="{'cruiseMps':200,'alignS':7,'lockRangeM':60000,'weapons':[{'name':'short','main':true,'fullM':10000,'limitM':10000},{'name':'long','main':true,'fullM':20000,'limitM':20000}]}";
            same(check(first,5,25),"corridor_beyond_weapon short 10000","the shorter one is listed first");
            // The other charge is only in the hold.
            same(check(ships[0].Json,20,30),"ok","the charge in the hold does not count");
            same(check(ships[0].Json.Replace("'loaded':true","'loaded':x").Replace("'loaded':false","'loaded':true").Replace("'loaded':x","'loaded':false"),20,30),
                "corridor_beyond_weapon launcher, near 18000","the other charge is loaded");
            Verify(HoldWords.Start(Parse(cruiser),new HoldDistance.Task(12000,20000,0)).Any(l=>l.Contains("loaded one")),"the charge is named at the start");
            Pass("corridor against the shortest main weapon and the lock range: refused, accepted with a note, or accepted. The charge counts, supporting weapons do not");

            // A weapon is labels and numbers. Names must not change anything.
            Func<string,string> flight=json=>{
                var b=new HoldBench(Parse(json),12,20);
                b.Add(22000,250,250,0,true);b.Run(60000);
                return b.Told();
            };
            Verify(flight(turret)==flight(turret.Replace("'turret'","'x'").Replace("'slug'","'y'")),"names decide nothing");
            foreach(string bad in new[]{"[]","{'cruise':300}","{'cruiseMps':'fast'}","{'cruiseMps':0}","{'shieldHp':1.5}","{'module':'warp'}","{'module':'none','moduleMps':500}",
                "{'cruiseMps':300,'moduleMps':200}","{'alignS':-1}","{'weapons':{}}","{'weapons':[1]}","{'weapons':[{'main':true}]}","{'weapons':[{'name':'a','range':5}]}",
                "{'weapons':[{'name':'a','fullM':9,'limitM':5}]}","{'weapons':[{'name':'a','main':1}]}"}){
                bool refused=false;
                try{Parse(bad);}catch(FormatException){refused=true;}
                Verify(refused,"accepted "+bad);
            }
            Verify(Parse("{}").Missing().Length==10 && Parse("{'cruiseMps':null}").CruiseMps==null,"missing stays missing");
            // The template in docs is a passport, with nothing filled in.
            var template=ShipPassport.Parse(File.ReadAllText(@"docs\ship-passport.template.json"));
            Verify(template.Weapons.Length>0 && !template.CruiseMps.HasValue && HoldDistance.Lacks(template)!=null,"template");
            Pass("a passport with an unknown field, a wrong type or a contradiction is not accepted, a missing value stays missing");
        }

        static void Incomplete(Ship s){
            foreach(var g in new Dictionary<string,string>{{"weapons","passport_main_weapon_missing"},{"limitM","passport_weapon_range_missing"},{"fullM","passport_weapon_range_missing"},
                {"main","passport_weapon_main_missing"},{"lockRangeM","passport_lock_range_missing"},{"cruiseMps","passport_cruise_missing"},{"alignS","passport_align_missing"}}){
                var ship=Without(s,g.Key);
                var b=new HoldBench(ship,s.Min,s.Max);
                b.Add(s.Max*1000,300,300,0,true);
                var near=b.Add(s.Max*1000+9000,0,300,-1);b.Run(8000);
                near.At=2000;
                // Everything that does not need this number still works.
                for(int i=0;i<60;i++){b.Shield-=1.6;b.Frame();}
                Verify(b.Made.Count==0 && b.Seen.Reason==g.Value && HoldWords.Knows(g.Value),s.Name+" without "+g.Key+" "+b.Told());
                Verify(b.Count(Kind.NearerEnemy)==1 && b.Count(Kind.ShieldShort)==1,"warnings without "+g.Key+" "+b.Told());
            }
            // Only the module is unknown: Keep can still be said, and what is
            // not said about the module has its reason.
            var full=Parse(s.Json);
            int between=(full.CruiseMps.Value+full.ModuleMps.Value)/2;
            foreach(var g in new Dictionary<string,string>{{"module","passport_module_missing"},{"moduleMps","passport_module_speed_missing"},{"moduleSlot","passport_module_slot_missing"}}){
                var b=new HoldBench(Without(s,g.Key),s.Min,s.Max){Module=null};
                var foe=b.Add(s.Max*1000,between,between,0,true);
                var a=b.First(600000);
                Verify(a!=null && a.Act==Act.Keep && a.Note==g.Value,s.Name+" without "+g.Key+" "+b.Told());
                b.Keep(foe,s.Max);foe.At=s.Min*1000;b.Run(4000);
                Verify(b.Made.Count==1 && b.Seen.Reason==g.Value,"no word about the module "+b.Told());
            }
            var none=Parse(Regex.Replace(s.Json,"'module':'[a-z]*','moduleMps':\\d+,'moduleSlot':\\d","'module':'none'"));
            var c=new HoldBench(none,s.Min,s.Max){Module=null};
            c.Add(s.Max*1000,between,between,0,true);
            var no=c.First(600000);
            Verify(no!=null && no.Act==Act.CannotHold && no.Reason=="no_module" && !c.Skill.Unread.ContainsKey("module"),"no module "+c.Told());
            // HP missing: percent only, and the arcs prove nothing.
            c=new HoldBench(Without(s,"shieldHp"),s.Min,s.Max){Ring=new[]{100.0,80,84}};
            c.Add(s.Max*1000-1000,0,100,0,true);c.Run(2000);
            Verify(c.Skill.Passport=="unchecked" && c.Skill.Hp(10)==null,"HP missing");
        }

        // Still inside, but an order given now would come too late to stay there.
        static double Leaving(Ship s,ShipPassport p){return s.Min*1000+p.CruiseMps.Value*.8*(p.AlignMs.Value+1000)/1000;}
        static void Stale(Ship s){
            var p=Parse(s.Json);
            double sum=263.86,hp=p.ShieldHp.Value+p.ArmorHp.Value+p.HullHp.Value;
            var right=new[]{sum*p.ShieldHp.Value/hp,sum*p.ArmorHp.Value/hp,sum*p.HullHp.Value/hp};
            Func<double,double[]> moved=d=>new[]{right[0]+d,right[1]-d,right[2]};
            Func<HoldBench> chased=()=>{
                var b=Bench(s);
                b.Add(Leaving(s,p),p.CruiseMps.Value,p.CruiseMps.Value,0,true);
                return b;
            };
            // The reading error is about a third of a degree.
            var c=chased();c.Ring=moved(.35);c.Run(20000);
            Verify(c.Skill.Passport=="current" && c.Made.Count==1 && c.Count(Kind.PassportCurrent)==1,"reading error "+c.Told());
            c=chased();c.Ring=right;c.Frame();c.Ring=moved(5);c.Frame();c.Ring=right;c.Run(20000);
            Verify(c.Skill.Passport=="current" && c.Made.Count==1,"one misread ring "+c.Told());
            c=chased();c.Ring=moved(1.5);c.Run(20000);
            Verify(c.Skill.Passport=="stale" && c.Made.Count==0 && c.Seen.Reason=="passport_stale" && c.Skill.PassportReason.StartsWith("shield_arc hud") && c.Skill.Hp(10)==null,"stale "+c.Told());
            c.Ring=right;c.Run(5000);
            Verify(c.Skill.Passport=="stale" && c.Count(Kind.PassportStale)==1,"stale stays");
            c=chased();c.Capsule=true;c.Run(2000);
            Verify(c.Skill.PassportReason=="capsule","capsule");
            // Same proportion, other numbers: only a tooltip can tell.
            Verify(p.Mismatch(right,new int?[]{p.ShieldHp,null,null})==null && p.Mismatch(right,new int?[]{p.ShieldHp+50,null,null})!=null,"tooltip");
        }

        static void Targets(Ship s){
            double mid=(s.Min+s.Max)*500;
            // Another card by a click: a new assignment, not a loss.
            var b=Bench(s);
            var a=b.Add(mid,0,100,0,true);var c=b.Add(mid+4000,0,100,1);
            b.Run(3000);b.Active=1;a.Selected=false;c.Selected=true;b.Run(3000);
            Func<string> by=()=>String.Join(",",b.Events.Where(e=>e.Kind==Kind.Assigned).Select(e=>e.Reason));
            Verify(by()=="start,operator" && b.Seen.Assignment==2 && Math.Abs(b.Seen.DistanceM.Value-mid-4000)<=1000 && b.Count(Kind.TargetLost)==0,"a click "+b.Told());
            // The other one dies. The cards move up, the target is the same.
            b.Foes.Remove(a);c.Slot=0;b.Active=0;b.Run(3000);
            Verify(by()=="start,operator" && b.Seen.Enemy.HasValue && b.Count(Kind.TargetLost)==0,"the other one is gone "+b.Told());
            // The target dies, the client makes the next card active.
            var d=b.Add(mid-4000,0,100,1);b.Run(3000);
            b.Foes.Remove(c);d.Slot=0;d.Selected=true;b.Run(3000);
            Verify(by()=="start,operator,after_loss" && b.Count(Kind.TargetLost)==1,"the target is gone "+b.Told());
            b.Foes.Clear();b.Run(4000);
            Verify(b.Seen.Reason=="no_target" && b.Seen.Assignment==null && b.Count(Kind.TargetLost)==2 && !b.Skill.Unread.ContainsKey("target"),"nothing locked is not unread "+b.Told());
            b.Add(mid,0,100,0,true);b.Run(1200);
            Verify(by()=="start,operator,after_loss,operator","locked again "+b.Told());

            // Two at the same distance, no name can tell them apart.
            b=Bench(s);
            a=b.Add(mid,0,100,0);c=b.Add(mid+100,0,100,-1);
            c.Closing=a.Closing=Parse(s.Json).CruiseMps.Value;
            b.Run(20000);
            Verify(b.Made.Count==0 && b.Seen.Enemy==null && b.Seen.Reason=="target_ambiguous" && b.Count(Kind.Unread)>=1,"ambiguous "+b.Told());
            // A click moves the highlight and the active card together.
            b=Bench(s);
            a=b.Add(mid,0,100,0,true);c=b.Add(mid+5000,0,100,1);var e2=b.Add(mid+5100,0,100,-1);
            b.Run(3000);b.Active=1;a.Selected=false;c.Selected=true;b.Run(6000);
            Verify(b.Seen.Enemy.HasValue && b.Seen.Assignment==2,"a click tells "+b.Told());
            // The highlight alone moves later and proves nothing about the card:
            // still the same enemy, or unknown among its neighbours.
            int? enemy=b.Seen.Enemy;
            c.Selected=false;e2.Selected=true;b.Run(3000);
            Verify((b.Seen.Enemy==enemy || b.Seen.Enemy==null && b.Seen.Reason=="target_ambiguous") && b.Seen.Assignment==2,"a row is no card "+b.Told());
            // Something hides the distance on the card. The card is still the
            // active one and its row is still there. Another one is not.
            b=Bench(s);
            a=b.Add(mid,0,100,0,true);c=b.Add(mid+9000,0,100,1);b.Run(2000);enemy=b.Seen.Enemy;
            a.NoCardDistance=c.NoCardDistance=true;b.Run(6000);
            Verify(b.Seen.Enemy==enemy && b.Seen.Assignment==1 && !b.Skill.Unread.ContainsKey("target"),"hidden distance "+b.Told());
            b.Active=1;b.Run(2000);
            Verify(b.Seen.Enemy==null && b.Seen.Reason=="card_distance_unread","another card, no distance "+b.Told());
            c.NoCardDistance=false;b.Run(2000);
            Verify(b.Seen.Enemy.HasValue && b.Seen.Enemy!=enemy && b.Seen.Assignment==2,"and its distance "+b.Told());
            // The tab of Overview does not show it.
            b=Bench(s);
            a=b.Add(mid,0,100,0,true);b.Run(2000);b.Foes.Clear();
            b.Add(mid+20000,0,100,-1);b.Add(mid,0,100,0).NoDistance=true;b.Run(4000);
            Verify(b.Made.Count==0 && b.Seen.Act==Act.None,"not in the tab "+b.Told());
        }

        static void Silent(Ship s){
            var p=Parse(s.Json);
            Func<HoldBench> chased=()=>{
                var b=Bench(s);
                b.Add(Leaving(s,p),p.CruiseMps.Value*.9,p.CruiseMps.Value*9/10,0,true);
                return b;
            };
            Verify(chased().First(3000)!=null,s.Name+" would advise when everything is read");
            var cases=new Dictionary<string,Action<HoldBench>>{
                {"order/order_unread",b=>b.Caption=HugePanelReader.CaptionState.Unread},
                {"overview/overview_unread",b=>b.NoRows=true},{"target/cards_unread",b=>b.NoCards=true},
                {"distance/distance_unread",b=>b.Foes[0].NoDistance=true},{"order_range/order_range_unread",b=>{b.Mode="E";b.Range=null;}}};
            foreach(var g in cases){
                var b=chased();
                double closing=b.Foes[0].Closing;
                b.Foes[0].Closing=0;b.Run(1200);
                b.Foes[0].Closing=closing;g.Value(b);b.Run(9000);
                string part=g.Key.Split('/')[0],reason=g.Key.Split('/')[1];
                Verify(b.Made.Count==0 && b.Skill.Unread[part].LongestMs>=5000 && HoldWords.Knows(reason) && b.Events.Count(e=>e.Kind==Kind.Unread && e.Part==part)==1,s.Name+" "+g.Key+" "+b.Told());
            }
            // Without radial speed the distance itself still tells, only later.
            var late=chased();late.Foes[0].NoRadial=true;
            Verify(late.First(400000)!=null && late.Made[0].Act==Act.Keep,s.Name+" by distance alone "+late.Told());
            // Read again, with the time it was missing.
            var c=chased();c.Caption=HugePanelReader.CaptionState.Unread;c.Run(8000);c.Caption=HugePanelReader.CaptionState.Known;
            Verify(c.First(4000)!=null && c.Events.Any(e=>e.Kind==Kind.ReadAgain && e.Part=="order" && e.ForMs>=7000),"read again "+c.Told());
            // The shield below the proven scale is told at once.
            c=chased();c.Run(2000);c.Shield=null;c.ShieldIssue="shield_scale_unverified";c.Frame();
            Verify(c.Events.Any(e=>e.Kind==Kind.Unread && e.Reason=="shield_scale_unverified"),"low shield "+c.Told());
            // An expired task advises nothing, the warnings stay.
            c=new HoldBench(p,s.Min,s.Max,3000);
            c.Add(s.Max*1000,p.CruiseMps.Value,p.CruiseMps.Value,0,true);c.Run(3000);
            for(int i=0;i<40;i++){c.Shield-=2;c.Frame();}
            Verify(c.Made.All(a=>a.At<3000) && c.Seen.Reason=="order_expired" && c.Count(Kind.ShieldShort)==1,"expired "+c.Told());
        }

        // The noise of the arc: .4 always, up to 2 on single frames.
        static double Noise(Random r){return (r.NextDouble()-.5)*.8+(r.Next(25)==0?(r.NextDouble()-.5)*4:0);}
        static void Shields(){
            int readings=0;
            for(int seed=0;seed<300;seed++){
                var r=new Random(seed);
                var t=new ShieldTime();
                double level=23+77*r.NextDouble();
                // Steady, recharging or losing far too slowly to matter.
                double loss=new[]{0,-.2,level/200}[seed%3];
                for(long at=0;at<180000 && level>22;at+=300+r.Next(600),readings++){
                    level=Math.Min(100,level-loss*.6);
                    Verify(!t.Observe(at,Math.Min(100,Math.Max(0,level+Noise(r))),.5),"noise, seed "+seed+" at "+at+" level "+level);
                }
            }
            Pass("the shield clock stays silent on "+readings+" noisy readings without a real loss");
            // A steady loss from the moment it starts. left: what is really left
            // when the warning comes.
            var lefts=new SortedDictionary<double,double>();
            foreach(double rate in new[]{1.2,2,3,5,10,16})for(int seed=0;seed<40;seed++){
                var r=new Random(seed);
                var t=new ShieldTime();
                double level=90;long at=0;double? left=null;int told=0;
                for(;at<8000;at+=400)Verify(!t.Observe(at,level+Noise(r),.5),"before the loss");
                long began=at;
                while(level>22){
                    int ms=300+r.Next(500);at+=ms;level-=rate*ms/1000;
                    if(t.Observe(at,Math.Max(0,level+Noise(r)),.5)){told++;left=left??level/rate;}
                }
                Verify(told==1,"told "+told+" at "+rate+" seed "+seed);
                // Fast loss is known within five seconds.
                double possible=(90-rate*5)/rate;
                Verify(left<=33 && left>=Math.Min(17,possible),"rate "+rate+" seed "+seed+" left "+left);
                lefts[rate]=Math.Min(left.Value,lefts.ContainsKey(rate)?lefts[rate]:99);
            }
            Pass("shortest time left at the warning, by loss in % per second: "+String.Join(", ",lefts.Select(x=>x.Key+": "+x.Value.ToString("0.0")+" s")));
            // Volleys. One blow is no rate, however hard. Several are.
            foreach(int every in new[]{3000,5000,8000})foreach(double volley in new[]{6.0,12,25}){
                var r=new Random(every);
                var t=new ShieldTime();
                double level=100;double? left=null;
                for(long at=0;at<120000 && level>22;at+=400){
                    if(at>=10000 && (at-10000)%every<400)level-=volley;
                    if(t.Observe(at,Math.Max(0,level+(r.NextDouble()-.5)*.8),.5))left=left??level/volley*every/1000;
                }
                // The weakest ones end the readable part with more than 30 s left.
                bool due=volley*1000/every*30>35;
                // The first blow alone proves nothing, the second one is enough.
                double second=(100-2*volley)/volley*every/1000;
                Verify(due?left>=Math.Min(10,second) && left<=36:!left.HasValue || left<=36,"volleys of "+volley+" every "+every+" left "+left);
            }
            var one=new ShieldTime();
            for(long at=0;at<40000;at+=400)Verify(!one.Observe(at,at<10000?95:55,.5),"a single blow");
            // Unread in between: the ends still count.
            var gap=new ShieldTime();bool seen=false;
            for(long at=0;at<20000;at+=400)if(at<6000 || at>9000)seen|=gap.Observe(at,at<4000?90:90-(at-4000)*.005,.5);
            Verify(seen,"a loss across an unread time");
            // Another fight later is told again.
            var two=new ShieldTime();int count=0;
            for(long at=0;at<100000;at+=400){double x=at%50000;if(two.Observe(at,x<10000?90:x<20000?90-(x-10000)*.005:40,.5))count++;}
            Verify(count==2,"two fights "+count);
            Pass("less than 30 s of shield is told once per fight, for slow and fast loss and for volleys, not for a single blow");
        }

        static void Sight(){
            const string root="arcs/architecture-2/a2-08/ar-00/huge-hud/samples/";
            var cruiser=Parse(ships[1].Json);
            Func<string,ShipPassport,HoldDistance.Observation> read=(name,ship)=>{
                using(var picture=new Bitmap(root+name+".png"))using(var cards=new Bitmap(580,140))using(var panel=new Bitmap(544,610))
                    return HoldSight.Read(ChaseSight.Read(cards,panel,picture,0),picture,ship);
            };
            // The recorded cruiser has the proportions of this passport, the frigates
            // of the other samples do not.
            foreach(var g in new Dictionary<string,bool?>{{"rows/ship-ab-idle",false},{"rows/ship-ab-lit",true},{"rows/ship-ab-hover",null}}){
                var o=read(g.Key,cruiser);
                Verify(o.ModuleOn==g.Value,"module on "+g.Key+" "+o.ModuleOn);
                Verify(o.Ring!=null && cruiser.Mismatch(o.Ring,null)==null && o.ShieldPct.HasValue,"arcs of "+g.Key+" "+cruiser.Mismatch(o.Ring,null));
            }
            // The passport is rounded. Its arcs fit, the tooltip of the client is stricter.
            var idle=read("rows/ship-ab-idle",cruiser);
            Verify(cruiser.Mismatch(idle.Ring,idle.MaximumHp).StartsWith("shield_hp"),"tooltip");
            Verify(Math.Abs(read("rows/ship-ab-idle",cruiser).ShieldPct.Value-72)<1,"shield");
            var other=read("rows/hostile-hud",cruiser);
            Verify(cruiser.Mismatch(other.Ring,other.MaximumHp).StartsWith("shield_arc") && other.ModuleOn==false,"another fit");
            var covered=read("rows/ship-covered",cruiser);
            Verify(!covered.ShieldPct.HasValue && covered.ShieldIssue=="covered","a covered shield");
            Verify(read("dying/0157",cruiser).Capsule && !read("dying/0157",cruiser).ShieldPct.HasValue,"capsule");
            Verify(!read("captions/still",cruiser).ShieldPct.HasValue || read("captions/still",cruiser).Ring!=null,"nothing there");
            // A slot that is not in the passport is not guessed.
            Verify(read("rows/ship-ab-lit",Without(ships[1],"moduleSlot")).ModuleOn==null,"unknown slot");
            Pass("shield, arcs and the module are read from recorded pictures, also an idle afterburner, another fit does not match");
        }

        static void Reports(){
            var s=ships[1];
            var b=Bench(s);
            var foe=b.Add(22000,250,250,0,true);var other=b.Add(40000,0,100,-1);
            b.First(600000);b.Run(1600);
            b.Keep(foe,16);foe.Closing=0;b.Run(4000);b.Shield=90;b.Run(4000);
            // Later the operator switches the module on without any advice.
            b.Run(30000);b.Module=true;b.Run(2000);
            other.At=3000;b.Run(4000);b.Shield=80;b.Run(2000);
            b.Skill.Finish();
            string text=b.Report.Text();
            Verify(Regex.Matches(text,"приказ: ").Count==1,"one order is one action\n"+text);
            foreach(string part in new[]{"СОВЕТЫ · 1","KEEP на назначенном","приказ: Keep at Range 16 км на назначенном (был: Approach)","10,0 п.п. (790 HP)","Оценка: ______",
                "ДЕЙСТВИЯ ОПЕРАТОРА БЕЗ СОВЕТА · 1","ускоритель включён","случаев 1","turret, заряд: slug","Оценку ставит человек"})
                Verify(text.Contains(part),"report without "+part+"\n"+text);
            Verify(Regex.IsMatch(text,@"\+0 с: \d+ км, \+5 с: \d+ км, \+10 с"),"course\n"+text);
            Verify(!Regex.IsMatch(text,@"Оценка: *[^_\s]"),"the tool grades itself\n"+text);
            // Silence while the enemy leaves is listed with its reason.
            b=Bench(s);b.Caption=HugePanelReader.CaptionState.Unread;
            b.Add(20000,250,250,0,true);b.Run(40000);
            text=b.Report.Text();
            Verify(text.Contains("СОВЕТЫ · 0") && text.Contains("Пропущен? ______") && Regex.IsMatch(text,"Кадры без совета: приказ не прочитан") && text.Contains("приказ: всего"),"silence\n"+text);
            Pass("the report puts each advice beside the orders, the module, the course and the shield, lists silence with its reason and grades nothing");
        }

        static void AnyFrames(){
            for(int seed=0;seed<300;seed++){
                var r=new Random(seed);
                var s=ships[seed%3];
                var b=new HoldDistance(Parse(s.Json),new HoldDistance.Task(s.Min*1000,s.Max*1000,long.MaxValue));
                long at=0;
                try{
                    for(int n=0;n<150;n++){
                        at+=r.Next(12)==0?r.Next(6000):250+r.Next(500);
                        var o=new HoldDistance.Observation{ModuleOn=new bool?[]{null,true,false}[r.Next(3)],ShieldPct=r.Next(4)==0?(double?)null:r.NextDouble()*100,ShieldDoubt=r.NextDouble(),
                            Seen=new ChaseRule.Observation{At=at,Mode=new[]{null,"E","W","Q"}[r.Next(4)],Caption=(HugePanelReader.CaptionState)r.Next(5),RangeKm=r.Next(3)==0?(int?)null:s.Min+r.Next(9),
                                OwnMps=r.Next(4)==0?(int?)null:r.Next(3000),
                                Rows=r.Next(8)==0?null:Enumerable.Range(0,r.Next(5)).Select(i=>new OverviewContact{Hostile=true,Selected=r.Next(3)==0,Distance=r.Next(5)==0?(int?)null:r.Next(5)*4000+s.Min*800,
                                    Velocity=r.Next(5)==0?(int?)null:r.Next(2500),Radial=r.Next(5)==0?(int?)null:r.Next(-900,900),Immobile=new bool?[]{null,true,false,false}[r.Next(4)]}).ToArray(),
                                Cards=r.Next(8)==0?null:Enumerable.Range(0,r.Next(4)).Select(i=>new TargetCard{Slot=i,Active=r.Next(2)==0,Distance=r.Next(4)==0?(int?)null:r.Next(5)*4000+s.Min*800}).ToArray()}};
                        var a=b.Observe(o);
                        Verify(HoldWords.Knows(a.Reason) && a.Events.All(e=>HoldWords.Event(e).Length>5),"no words for "+a.Reason);
                        Verify(a.Act==Act.None || HoldWords.Advice(a,Parse(s.Json)).Length>10 && a.Order!=null && a.DistanceM.HasValue && a.Enemy.HasValue,"advice on unread values");
                    }
                    b.Finish();
                }catch(Exception e){throw new InvalidOperationException("frames of seed "+seed+" at "+at,e);}
            }
            Pass("45000 random frames, every reason has plain words, no advice without order, enemy and distance");
        }

        static int Main(){
            Console.OutputEncoding=new System.Text.UTF8Encoding(false);
            try{
                Verify(HugePanelReader.Ready,"local references");
                foreach(var s in ships){Scenarios(s);Incomplete(s);Stale(s);Targets(s);Silent(s);Pass("one scenario set, "+s.Name);}
                Orders();
                Shields();
                Sight();
                Reports();
                AnyFrames();
                // Codes in the source that a person would see untranslated.
                string source=File.ReadAllText(@"src\Reflexes\Combat\HoldDistance.cs");
                var codes=Regex.Matches(source,"No\\(a,\"([a-z_]+)\"\\)|issue=\"([a-z_]+)\"").Cast<Match>().Select(m=>m.Groups[1].Value+m.Groups[2].Value).Distinct().ToArray();
                Verify(codes.Length>=15 && codes.All(HoldWords.Knows),"words for "+String.Join(",",codes.Where(c=>!HoldWords.Knows(c))));
                Verify(typeof(HoldDistance).GetFields(System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).All(f=>!typeof(Delegate).IsAssignableFrom(f.FieldType)),
                    "the skill holds nothing it could act with");
                return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
