#if !BLUEPRINT_TESTS || !AUTHORITY_TESTS || !DIRECT_GUARD_TESTS
#error Only for the offline Demo build.
#endif
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // The ambush (#141) from the row of a pilot to the modules, through the tool
    // of the pilot and the real loop, on the simulator. No model and no game.
    static partial class AmbushTests
    {
        static string record,crops,ship,plan;
        static int failed;
        static string Trap(Action<Map> change=null,int within=20000,int most=2){
            var m=Json.Parse(File.ReadAllText(plan)).AsMap();
            m["max_enemies"]=most;
            m["ambush"]=new Map{{"within_m",within},{"why","test"}};
            if(change!=null)change(m["ambush"].AsMap());
            return Json.Encode(m);
        }
        static PilotBench Bench(string text=null){
            var b=new PilotBench(record,text??Trap(),ship,true,crops,null);
            b.Client.CaptureMs=60;
            return b;
        }
        // The same with a rule that opens fire, and only it when alone.
        static string Fire(bool alone=false,bool trap=true){
            var m=Json.Parse(Trap()).AsMap();
            var fire=Json.Parse("{\"id\":\"open_fire\",\"when\":[{\"signal\":\"target_distance_m\",\"op\":\"<=\",\"value\":20000},{\"signal\":\"weapon_active\",\"op\":\"==\",\"value\":0}],"+
                "\"hold_s\":0,\"action\":\"module_on\",\"module\":\"weapon\",\"text\":null,\"cooldown_s\":2,\"why\":\"test\"}");
            var rules=m.Items("rules",32);
            m["rules"]=(alone?rules.Take(1):rules).Concat(new[]{fire}).ToArray();
            if(!trap)m.Remove("ambush");
            return Json.Encode(m);
        }
        static string Armed(Action<Map> change=null){
            var m=Json.Parse(File.ReadAllText(ship)).AsMap();
            var w=m.Items("weapons",9)[0].AsMap();
            w["module"]="rocket_launcher";w["slot"]=1;
            if(change!=null)change(w);
            return Json.Encode(m);
        }
        static Map Ordering(Map m){return m.Items("rules",32).Select(r=>r.AsMap()).Single(r=>(string)r["action"]=="order_maneuver");}
        // again: seconds after which the rule of the order may fire once more.
        static PilotBench Gun(bool alone=false,int? again=null){
            string text=Fire(alone);
            if(again.HasValue){
                var m=Json.Parse(text).AsMap();
                Ordering(m)["cooldown_s"]=again.Value;
                text=Json.Encode(m);
            }
            var b=new PilotBench(record,text,Armed(),true,crops,null);
            b.Client.CaptureMs=60;b.Client.Rockets=true;
            return b;
        }
        static string[] Shots(PilotBench b){lock(b.Client.Log)return b.Client.Log.Select(x=>x.Value).Where(x=>x.StartsWith("F1")).ToArray();}
        static string Start(PilotBench b,int seconds=60){
            var r=b.Fight("start","requestId","one","blueprint","group","durationSec",seconds);
            if((string)r.Get("state")!="accepted")return Json.Encode(r);
            return b.Until(()=>(string)b.Status()["state"]=="waiting_target",9000)?null:"never waits "+Json.Encode(b.Status());
        }
        static Map State(PilotBench b){return b.Status().Get("ambush") as Map??new Map();}
        static bool Waits(PilotBench b,string code,int ms=4000){return b.Until(()=>Equals(State(b).Get("code"),code),ms);}
        static Map[] Log(PilotBench b){
            string folder=Directory.GetDirectories(Path.Combine(b.Root,"chase")).Single();
            using(var f=new StreamReader(new FileStream(Path.Combine(folder,"decisions.jsonl"),FileMode.Open,FileAccess.Read,FileShare.ReadWrite)))
                return f.ReadToEnd().Split('\n').Select(x=>x.Trim()).Where(x=>x.EndsWith("}")).Select(x=>Json.Parse(x).AsMap()).ToArray();
        }
        static string[] Steps(PilotBench b){return Log(b).Where(x=>(string)x["type"]=="ambush").Select(x=>(string)x["step"]).ToArray();}
        static int Clicks(PilotBench b){return b.Client.Log.Count(x=>x.Value.StartsWith("Ctrl+"));}
        static bool Has(PilotBench b,string step,int ms){return b.Until(()=>Steps(b).Contains(step),ms);}
        static string Stop(PilotBench b,string bad=null){
            if(bad!=null)Console.WriteLine("  "+b.Client.Sent+"\r\n  "+Json.Encode(b.Status())+"\r\n  "+String.Join(" ",Steps(b))+"\r\n  "+String.Join(" ",Log(b).Where(x=>(string)x["type"]=="strike").Select(Json.Encode)));
            b.Fight("stop");
            if(!b.Stopped(5000))return bad??"never stops";
            return bad??b.Quiet();
        }

        // An NPC is locked and active. He comes in warp, lands, is locked, his card
        // is made active, the rules fly. He leaves, an orange one comes after him.
        static string Chain(){
            using(var b=Bench()){
                b.Client.Npc(9000);
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                if(!Waits(b,"nobody"))return Stop(b,"does not wait for anybody");
                Console.WriteLine("  "+Json.Encode(State(b)));
                Thread.Sleep(1500);
                if(b.Sent!=0)return Stop(b,"pressed while nobody was there");
                var f=b.Client.Comes(ShowClient.Red,100);
                if(!Waits(b,"in_warp",3000))return Stop(b,"the warp is not seen");
                if(!b.Until(()=>b.Client.At("Alt+F2").Length>0 && b.Client.At("Alt+F4").Length>0,30000))return Stop(b,"no tackle");
                long landed=f.Comes+2000,click=b.Client.At("Ctrl+pilot 0").FirstOrDefault(),order=b.Client.At("W+card").FirstOrDefault();
                Console.WriteLine("  out of warp → click "+(click-landed)+" ms, → his card active "+(b.Client.At("+other 1").FirstOrDefault()-landed)+" ms, → order "+(order-landed)+" ms");
                if(click<landed)return Stop(b,"clicked in warp");
                if(click-landed>1500)return Stop(b,"late "+(click-landed));
                if(Clicks(b)!=1 || b.Client.At("+other 1").Length!=1)return Stop(b,"clicks");
                if(b.Client.Log.Where(x=>x.Key<b.Client.At("+other 1")[0]).Any(x=>x.Value!="Ctrl+pilot 0"))return Stop(b,"used on the NPC");
                if(b.Client.Slots.IndexOf(b.Client.Target)!=1)return Stop(b,"the NPC is the target");
                b.Client.Leave(f);
                if(!Has(b,"lost",9000))return Stop(b,"loss not told");
                long at=b.Client.Now;
                Thread.Sleep(2500);
                // The client made the NPC active. Nobody has told the reflex to attack him.
                if(b.Client.Log.Any(x=>x.Key>at))return Stop(b,"fought the NPC");
                var o=b.Client.Comes(ShowClient.Orange);
                if(!b.Until(()=>b.Client.At("Alt+F2").Any(t=>t>at) && b.Client.At("Alt+F4").Any(t=>t>at),30000))return Stop(b,"the second one");
                var steps=Steps(b);
                Console.WriteLine("  "+b.Client.Sent+"\r\n  "+String.Join(" ",steps));
                if(String.Join(" ",steps).Replace("leaves ","")!="in_warp out_of_warp click card pick active lost in_warp out_of_warp click card pick active")return Stop(b,"steps");
                if(!Json.Encode(b.Status()).Contains("оранжевый"))return Stop(b,"the colour is not told");
                bad=Stop(b);
                Console.WriteLine(File.ReadAllText(Path.Combine(Directory.GetDirectories(Path.Combine(b.Root,"chase")).Single(),"report.txt")));
                return bad;
            }
        }
        // Everybody who is no enemy of the active profile, close and out of warp.
        static string Others(){
            using(var b=Bench()){
                foreach(var c in new[]{ShowClient.Blue,ShowClient.Grey,ShowClient.Violet})b.Client.Stands(c,5000+1000*b.Client.Pilots.Count);
                b.Client.Comes(ShowClient.Grey,2000);b.Client.Comes(ShowClient.Blue,2000);b.Client.Comes(ShowClient.Violet,2000);
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                Thread.Sleep(8000);
                Console.WriteLine("  "+Json.Encode(State(b)));
                if(b.Sent!=0 || b.Client.Sent!="")return Stop(b,"clicked "+b.Client.Sent);
                return Stop(b,Equals(State(b).Get("code"),"nobody")?null:"waits");
            }
        }
        static string Nullsec(){
            var known=AttackProfile.FromFile();
            AttackProfile.Use(AttackProfile.Read(File.ReadAllText(PilotProfile.PathName()).Replace("attackProfile: fw","attackProfile: nullsec"),known));
            try{
                using(var b=Bench()){
                    b.Client.Stands(ShowClient.Blue,5000);
                    b.Client.Stands(ShowClient.Grey,9000);
                    string bad=Start(b);
                    if(bad!=null)return Stop(b,bad);
                    if(!Has(b,"active",9000))return Stop(b,"grey is not taken");
                    var status=b.Status();
                    Console.WriteLine("  "+b.Client.Sent+" "+Json.Encode(status["attack"]));
                    return Stop(b,b.Client.At("Ctrl+pilot 1").Length==1 && Clicks(b)==1 && (string)status["attack"].AsMap()["name"]=="nullsec"?null:"whom");
                }
            }finally{AttackProfile.Use(null);}
        }
        static string Far(){
            using(var b=Bench(Trap(null,10000))){
                var f=b.Client.Stands(ShowClient.Red,15000);
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                if(!Waits(b,"too_far"))return Stop(b,"not too far");
                Thread.Sleep(1500);
                if(b.Sent!=0)return Stop(b,"clicked");
                f.RangeM=9000;
                return Stop(b,Has(b,"active",6000) && Clicks(b)==1?null:"not taken when he came near");
            }
        }
        static string Leaves(){
            using(var b=Bench()){
                b.Client.LockMs=4000;
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                var f=b.Client.Comes(ShowClient.Red);
                if(!Has(b,"click",6000))return Stop(b,"no click");
                b.Client.Leave(f);
                if(!Has(b,"left",5000))return Stop(b,"not told");
                Thread.Sleep(4000);
                return Stop(b,Clicks(b)==1 && b.Client.Log.Count==1?null:"pressed "+b.Client.Sent);
            }
        }
        // Only the decision (#160): the pictures of one pilot every 400 ms and what
        // the client draws around his icon. Null: his table is hidden.
        static string Try(string what,string expect,Func<long,OurLock?> mark,Func<long,int> cards=null,bool lands=true,Func<long,double> range=null,int until=40000){
            var a=new Ambush(Blueprint.Parse(Trap()),AttackProfile.Current);
            var name=Enumerable.Range(0,72*13).Select(i=>(double)(i*37%101)).ToArray();
            var red=AttackProfile.Current.Colours[0];
            var clicks=new List<long>();
            var steps=new List<string>();
            int before=0;
            for(long at=0;at<until;at+=400){
                bool warp=lands && at<1200;
                var m=mark(at);
                int metres=(int)(range==null?9000:range(at));
                var rows=m==null?null:new[]{new PilotRow{Colour=red,Enemy=true,Name=name,Lock=m.Value,SpeedAtLeast=warp?90000:(int?)null,Closer=warp,
                    Contact=new OverviewContact{Row=224,Hostile=true,Distance=warp?900000-(int)at*100:metres,Velocity=warp?(int?)null:0}}};
                var now=Enumerable.Range(0,cards==null?0:cards(at)).Select(i=>new TargetCard{Slot=i,Active=i==0,Distance=metres}).ToArray();
                a.Observe(rows,at);a.See(now,at);
                if(a.Now==Ambush.Phase.Watch || a.Again(at)){
                    var p=a.Aim(null,at);
                    if(p!=null && a.Room(now,before)){a.Clicked(p,now.Length,at);clicks.Add(at);}
                }
                before=now.Length;
                while(a.Steps.Count>0){var s=a.Steps.Dequeue();if(s.What!="in_warp" && s.What!="out_of_warp")steps.Add(s.What+(s.What=="click"?":"+s.Detail:""));}
            }
            string got=String.Join(" ",clicks)+" | "+String.Join(" ",steps.Where(s=>s!="click:again"));
            Console.WriteLine("  "+what+": "+got);
            return System.Text.RegularExpressions.Regex.IsMatch(got,"^"+expect+"$")?null:what+", expected "+expect;
        }
        static string Tried(){
            OurLock? none=OurLock.None,begun=OurLock.Begun,done=OurLock.Done,odd=OurLock.Unread;
            // He is out of warp at 1200. A picture every 400 ms, so a click every 1600.
            return Try("never a mark","1200( \\d+){8} \\| click:landed no_card",t=>none)
                ??Try("the mark of a refused click","1200 2800 4400( \\d+){6} \\| click:landed no_card",t=>t<14600 && (t-1200)%1600==400?begun:none)
                ??Try("a lock on its way","1200 \\| click:landed card active",t=>t<1600?none:t<8000?begun:done,t=>t<8000?0:1)
                ??Try("a lock of 20 s","1200 \\| click:landed card active",t=>t<1600?none:t<21200?begun:done,t=>t<21200?0:1)
                ??Try("refused twice, then locked","1200 2800 4400 \\| click:landed card active",t=>t<4800?none:t<9000?begun:done,t=>t<9000?0:1)
                ??Try("a mark that never goes away","1200 \\| click:landed no_card",t=>t<1600?none:begun,null,true,null,50000)
                ??Try("nothing is known about the mark","1200 11200 \\| click:landed no_card click:protected no_card",t=>odd)
                ??Try("one bare picture now and then","1200 \\| click:landed card active",t=>t<1600?none:t<9000?(t%1200==0?none:begun):done,t=>t<9000?0:1)
                ??Try("the mark is hidden, then a bare picture","1200 \\| click:landed card active",t=>t<1600?none:t<9000?new[]{begun,odd,odd,none}[(t-1600)/400%4]:done,t=>t<9000?0:1)
                ??Try("the table is hidden after the click","1200 .*",t=>t<1600?none:t<2800?null:begun,null,true,null,2700)
                ??Try("he stood here before","0( \\d+){7,8} \\| click:here no_card",t=>none,null,false)
                ??Try("he is out of reach","1200 \\| click:landed no_card.*",t=>none,null,true,t=>t<1600?9000:30000)
                ??Try("he comes near later","20000 \\| click:here no_card",t=>none,null,false,t=>t<20000?30000:9000)
                ??Try("the lock is done, another card went","1200 \\| click:landed no_card.*",t=>t<1600?none:t<4000?begun:done,t=>1);
        }
        // He lands and is protected for shield ms. The client locks in lockMs.
        static string Shielded(int shield,int lockMs){
            using(var b=Bench()){
                b.Client.LockMs=lockMs;
                string bad=Start(b,120);
                if(bad!=null)return Stop(b,bad);
                var f=b.Client.Comes(ShowClient.Red);
                f.ShieldMs=shield;
                if(!Has(b,"active",shield+lockMs+12000))return Stop(b,"never locked");
                long free=f.Comes+2000+shield;
                var clicks=b.Client.At("Ctrl+pilot 0");
                Console.WriteLine("  clicks after the end of the protection, ms: "+String.Join(" ",clicks.Select(t=>t-free))+"; "+String.Join(" ",Steps(b)));
                if(f.Breaks!=0)return Stop(b,"clicked while the client was locking");
                // The client takes a click on its next picture, a moment after it was made.
                if(clicks.Count(t=>t>free)>1 || clicks.Last()-free>3000 || clicks.Last()<free-500)return Stop(b,"late");
                if(clicks.Length>1+Ambush.Repeats || clicks.Zip(clicks.Skip(1),(x,y)=>y-x).Any(x=>x<1400))return Stop(b,"too many clicks");
                return Stop(b,b.Until(()=>b.Client.At("Alt+F4").Length>0,20000)?null:"no fight");
            }
        }
        static string Escapes(){
            using(var b=Bench()){
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                var f=b.Client.Comes(ShowClient.Red);
                f.ShieldMs=60000;
                if(!b.Until(()=>Clicks(b)==2,9000))return Stop(b,"no second click");
                b.Client.Leave(f);
                if(!Has(b,"left",5000))return Stop(b,"not told");
                Thread.Sleep(4000);
                return Stop(b,Clicks(b)<=3 && b.Client.Log.Count==Clicks(b) && Waits(b,"nobody")?null:"pressed "+b.Client.Sent);
            }
        }
        // The client never locks him. The clicks end soon after the protection could.
        static string Never(){
            using(var b=Bench()){
                string bad=Start(b,120);
                if(bad!=null)return Stop(b,bad);
                var f=b.Client.Comes(ShowClient.Red);
                f.Refuses=true;
                if(!Has(b,"no_card",40000))return Stop(b,"never gives up");
                Thread.Sleep(5000);
                var at=b.Client.At("Ctrl+pilot 0").Select(t=>t-f.Comes-2000).ToArray();
                Console.WriteLine("  clicks after his warp, ms: "+String.Join(" ",at));
                return Stop(b,at.Length>=4 && at.Length<=1+Ambush.Repeats && at.Last()<16000 && Steps(b).Count(s=>s=="no_card")==1?null:"clicks");
            }
        }
        // The client locks nobody, and he is out of warp for long. No second click
        // without a reason, three at most.
        static string Refused(){
            using(var b=Bench()){
                string bad=Start(b,120);
                if(bad!=null)return Stop(b,bad);
                var f=b.Client.Stands(ShowClient.Red,25000);
                f.Refuses=true;
                if(!Waits(b,"too_far"))return Stop(b,"not too far");
                Thread.Sleep(Ambush.ShieldMs+4000);
                f.RangeM=15000;
                if(!b.Until(()=>Steps(b).Count(x=>x=="no_card")==1,16000))return Stop(b,"never gives up");
                if(!Waits(b,"tried"))return Stop(b,"the reason");
                Thread.Sleep(3000);
                if(Clicks(b)!=1)return Stop(b,"repeated blindly");
                foreach(double m in new[]{9837.0,6830}){
                    f.RangeM=m;
                    int n=Clicks(b)+1;
                    if(!b.Until(()=>Clicks(b)==n,3000))return Stop(b,"nearer is no reason");
                    if(!b.Until(()=>Steps(b).Count(x=>x=="no_card")==n,16000))return Stop(b,"never gives up "+n);
                }
                f.RangeM=2689;
                Thread.Sleep(3000);
                Console.WriteLine("  "+b.Client.Sent);
                return Stop(b,Clicks(b)==3?null:"clicks "+Clicks(b));
            }
        }
        static string Two(){
            using(var b=Bench()){
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                // The nearer one is still in warp when the other stands there already.
                b.Client.Stands(ShowClient.Orange,14000);
                b.Client.Stands(ShowClient.Red,8896);
                if(!Has(b,"active",9000))return Stop(b,"nobody taken");
                Thread.Sleep(3000);
                return Stop(b,b.Client.At("Ctrl+pilot 1").Length==1 && Clicks(b)==1?null:"whom "+b.Client.Sent);
            }
        }
        static string Many(){
            using(var b=Bench()){
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                foreach(double m in new[]{8896.0,12000})b.Client.Stands(ShowClient.Red,m).Refuses=false;
                var third=b.Client.Stands(ShowClient.Orange,14000);
                // All three at once, before any look can see two.
                if(Clicks(b)>0)return Stop(b,"too early to tell");
                if(!Waits(b,"more_enemies"))return Stop(b,"the reason");
                Thread.Sleep(4000);
                if(b.Sent!=0)return Stop(b,"clicked with three");
                if((string)b.Status()["state"]!="waiting_target")return Stop(b,"ended");
                b.Client.Leave(third);
                return Stop(b,Has(b,"active",9000) && b.Client.At("Ctrl+pilot 0").Length==1?null:"not taken when one has left");
            }
        }
        static string Blind(){
            using(var b=Bench()){
                b.Client.Stands(ShowClient.Red,9000);
                foreach(var x in new Dictionary<string,Action<bool>>{{"another tab",on=>b.Client.OtherTab=on},{"hidden heading",on=>b.Client.NoHeading=on},{"a window",on=>b.Client.Window=on}}){
                    x.Value(true);
                    if(b.Client.Pilots.Count==0 || (string)b.Status().Get("reason")=="no_run" || (string)b.Status().Get("state")=="stopped"){
                        string bad=Start(b,120);
                        if(bad!=null)return Stop(b,x.Key+": "+bad);
                    }
                    Thread.Sleep(3000);
                    Console.WriteLine("  "+x.Key+": "+State(b).Get("waitingFor"));
                    if(b.Sent!=0)return Stop(b,x.Key+": clicked");
                    if(!new[]{"table_unread","nobody","distance_unread"}.Contains(State(b).Get("code")))return Stop(b,x.Key+": "+State(b).Get("code"));
                    // The next one hides the table before this one is gone.
                    if(x.Key=="another tab")b.Client.NoHeading=true;
                    if(x.Key=="hidden heading")b.Client.Window=true;
                    x.Value(false);
                }
                return Stop(b,Has(b,"active",6000)?null:"not taken when the table is back");
            }
        }
        static string Pointer(){
            using(var b=Bench()){
                b.Client.Panel.Hand(1500,400);
                b.Client.Stands(ShowClient.Red,9000);
                bool over=false;
                b.Client.Pressed=what=>{if(what=="Ctrl+pilot 0")over=!Log(b).Any(x=>(string)x["type"]=="cursor" && Equals(x["left"],true));};
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                if(!Has(b,"active",9000))return Stop(b,"not taken");
                return Stop(b,over?"clicked before the mouse was taken away":Clicks(b)==1?null:"clicks");
            }
        }
        // The pilot stops it, or the operator takes the mouse, at every step.
        static string Cut(string step,bool mouse){
            using(var b=Bench()){
                b.Client.Npc(9000);
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                if(step!="")b.Client.Comes(ShowClient.Red);
                if(step!="" && !b.Until(()=>Log(b).Any(x=>(string)x["type"]=="ambush" && (string)x["step"]==step),15000))return Stop(b,"no "+step);
                long at=b.Client.Now;
                if(mouse)b.Client.Panel.Hand(1100,420);else b.Fight("stop");
                // Nobody was clicked yet, so the hand only pauses it.
                if(mouse && (step=="" || step=="in_warp"))return Stop(b,Paused(b,1000) && b.Sent==0?null:"no pause "+b.Client.Sent);
                if(!b.Stopped(5000))return "still "+Json.Encode(b.Status());
                var end=b.Status();
                Console.WriteLine("  "+step+": "+end["reason"]+", "+b.Client.Sent);
                if((string)end["reason"]!=(mouse?"operator_mouse":"pilot_stop"))return "ended "+end["reason"];
                if(b.Client.Log.Any(x=>x.Key>at+250))return "pressed later "+b.Client.Sent;
                return b.Quiet();
            }
        }
        static bool Paused(PilotBench b,int ms){return b.Until(()=>(string)b.Status()["state"]=="paused",ms);}
        static bool Goes(PilotBench b,int ms){return b.Until(()=>(string)b.Status()["state"]=="waiting_target",ms);}
        static int Pauses(PilotBench b){lock(b.Told)return b.Told.Count(t=>t.Contains("на паузе"));}
        // Asked by the pilot while the operator has the mouse.
        static string Shut(PilotBench b){
            foreach(var no in new[]{b.Call("shortcut",new Map{{"command","lock_target"},{"x",1500},{"y",224},{"operationId","l1"}}),
                b.Call("press_key",new Map{{"key","Shift+F"},{"operationId","k1"}}),b.Call("click",new Map{{"kind","left"},{"x",700},{"y",300},{"operationId","c1"}})})
                if(!new[]{"reflex_paused","reflex_locks","reflex_flying"}.Contains((string)no["reason"]))return "the pilot may "+Json.Encode(no);
            return null;
        }
        // Each kind of hand, how long it lasts, and what the owner of the input says.
        static string Rests(string what,int lastMs){
            using(var b=Bench()){
                var p=b.Client.Panel;
                p.Rival=()=>"another";
                string bad=Start(b,120);
                if(bad!=null)return Stop(b,bad);
                long at=b.Client.Now;
                if(what=="operator_mouse")p.Hand(1100,420);
                else if(what=="operator_button")p.Hand(p.Cursor.X,p.Cursor.Y,1);
                else if(what=="operator_key")p.Hand(p.Cursor.X,p.Cursor.Y,27);
                else p.InBackground=true;
                if(!Paused(b,1000))return Stop(b,"no pause");
                Console.WriteLine("  paused after "+(b.Client.Now-at)+" ms: "+Json.Encode(b.Status()));
                var s=b.Status();
                if((string)s["reason"]!=what || (string)State(b)["code"]!=what || !Convert.ToString(State(b)["needs"]).Contains("окно EVE должно быть впереди, а мышь 5 с") || s["enemies"]!=null || State(b).ContainsKey("enemies"))return Stop(b,"the status");
                if(b.Owner.Mode!=ControlMode.Paused || !((string)Log(b).Last(x=>(string)x["type"]=="control")["line"]).StartsWith("control_mark_cleared"))return Stop(b,"the owner still holds the input");
                bad=Shut(b);
                if(bad!=null)return Stop(b,bad);
                for(var t=Stopwatch.StartNew();t.ElapsedMilliseconds<lastMs;Thread.Sleep(100))
                    if((string)b.Status()["state"]!="paused")return Stop(b,"went on under the hand after "+t.ElapsedMilliseconds);
                if(what!="focus_lost")p.Hand(p.Cursor.X,p.Cursor.Y);else p.InBackground=false;
                long free=b.Client.Now;
                if(!Goes(b,9000))return Stop(b,"never goes on");
                long took=b.Client.Now-(lastMs==0?at:free);
                Console.WriteLine("  goes on after "+took+" ms: "+Json.Encode(State(b)));
                if(took<5000 || took>7500)return Stop(b,"goes on after "+took);
                if(b.Owner.Mode!=ControlMode.Pilot || Pauses(b)!=1 || b.Sent!=0)return Stop(b,"messages "+Pauses(b)+", input "+b.Sent);
                b.Client.Stands(ShowClient.Red,9000);
                return Stop(b,Has(b,"active",9000) && Clicks(b)==1?null:"not taken after the pause");
            }
        }
        static string Restless(){
            using(var b=Bench()){
                string bad=Start(b,120);
                if(bad!=null)return Stop(b,bad);
                b.Client.Stands(ShowClient.Grey,9000);
                for(int i=0;i<20;i++){
                    b.Client.Panel.Hand(700+20*(i%2),400);
                    for(var t=Stopwatch.StartNew();t.ElapsedMilliseconds<3000;Thread.Sleep(50))
                        if((i>0 || t.ElapsedMilliseconds>1000) && (string)b.Status()["state"]!="paused")return Stop(b,"went on between two hands "+i);
                }
                if(Pauses(b)!=1 || b.Sent!=0)return Stop(b,"messages "+Pauses(b)+", input "+b.Sent);
                if(b.Status().Items("events",128).Count(e=>Convert.ToString(e.AsMap()["text"]).Contains("паузе"))!=1)return Stop(b,"events");
                return Stop(b,Goes(b,4000) && Pauses(b)==1?null:"never goes on");
            }
        }
        // He was seen in warp before the pause and lands in it. Another one was there
        // and is gone. Nothing of that is remembered.
        static string Arrives(){
            using(var b=Bench()){
                string bad=Start(b,120);
                if(bad!=null)return Stop(b,bad);
                var gone=b.Client.Stands(ShowClient.Orange,31000);
                b.Client.Comes(ShowClient.Red,300);
                if(!Has(b,"in_warp",3000))return Stop(b,"the warp is not seen");
                b.Client.Panel.Hand(1100,420);
                if(!Paused(b,1000))return Stop(b,"no pause");
                b.Client.Leave(gone);
                long at=b.Client.Now;
                Thread.Sleep(4000);
                if(b.Sent!=0 || (string)b.Status()["state"]!="paused" || State(b).ContainsKey("enemies"))return Stop(b,"acts in the pause");
                if(!Has(b,"active",9000))return Stop(b,"not taken after the pause");
                Console.WriteLine("  click "+(b.Client.At("Ctrl+pilot 1")[0]-at)+" ms after the hand, "+String.Join(" ",Steps(b)));
                var steps=Log(b).Where(x=>(string)x["type"]=="ambush").ToArray();
                // The first one ever seen, though two were there before the pause.
                if(!Equals(steps.First(x=>(string)x["step"]=="click")["pilot"],1))return Stop(b,"counts on from before");
                if(!steps.Any(x=>(string)x["step"]=="out_of_warp" && (string)x["detail"]=="already_here") || (string)steps.First(x=>(string)x["step"]=="click")["detail"]!="here")return Stop(b,"remembers him");
                return Stop(b,Clicks(b)==1 && b.Client.At("Ctrl+pilot 1")[0]-at>=4900?null:"clicks "+b.Client.Sent);
            }
        }
        // The hand at every moment from the first sight of him to the click. If only one
        // key went down, the run is over. A pause means that nothing was pressed.
        static string Race(){
            int paused=0,ended=0;
            for(int d=0;d<=700;d+=50)using(var b=Bench()){
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                b.Client.Stands(ShowClient.Red,9000);
                Thread.Sleep(d);
                b.Client.Panel.Hand(1100,420);
                if(!b.Until(()=>{var s=(string)b.Status()["state"];return s=="paused" || s=="stopped";},2000))return Stop(b,d+": goes on");
                Thread.Sleep(500);
                bool rests=(string)b.Status()["state"]=="paused";
                if(rests)paused++;else ended++;
                if(rests && (b.Sent!=0 || Steps(b).Contains("click")))return Stop(b,d+": a pause after input");
                if(!rests && (string)b.Status()["reason"]!="operator_mouse")return Stop(b,d+": ended "+b.Status()["reason"]);
                bad=Stop(b);
                if(bad!=null)return d+": "+bad;
            }
            Console.WriteLine("  paused "+paused+", ended "+ended);
            return paused>0 && ended>0?null:"one side only";
        }
        // Under our own Ctrl, and while the frame for the click is taken.
        static string Under(string when){
            using(var b=Bench()){
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                int times=0;
                Action hand=()=>{if(Interlocked.Increment(ref times)==1)b.Client.Panel.Hand(1100,420);};
                if(when=="key")b.Client.Pressed=what=>{if(what=="key.down 17")hand();};
                else BlueprintFlight.Striking=hand;
                try{
                    b.Client.Stands(ShowClient.Red,9000);
                    if(!b.Stopped(5000))return Stop(b,"goes on");
                }finally{BlueprintFlight.Striking=null;}
                return (string)b.Status()["reason"]=="operator_mouse" && Clicks(b)==0 && Pauses(b)==0?b.Quiet():Json.Encode(b.Status())+" "+b.Client.Sent;
            }
        }
        // Ctrl went down and up, but no button. He is gone, the hand is a pause again.
        // Unless the pilot has pressed a key before.
        static string Unclicked(bool key){
            using(var b=Bench()){
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                if(key)b.Call("press_key",new Map{{"key","Shift+F"},{"operationId","k1"}});
                var other=b.Client.Stands(ShowClient.Grey,14000);
                ShowClient.Foe f=null;
                int times=0;
                b.Client.Pressed=what=>{if(what=="key.down 17" && Interlocked.Increment(ref times)==1){other.RangeM=5000;b.Client.Leave(f);}};
                f=b.Client.Stands(ShowClient.Red,8896);
                if(!Has(b,"not_clicked",6000))return Stop(b,"clicked");
                Thread.Sleep(2500);
                b.Client.Panel.Hand(1100,420);
                if(key)return Clicks(b)==0 && b.Stopped(1000) && (string)b.Status()["reason"]=="operator_mouse"?b.Quiet():Stop(b,"goes on");
                return Stop(b,Clicks(b)==0 && Paused(b,1000)?null:"no pause "+Json.Encode(b.Status()));
            }
        }
        // The operator leaves the mouse on the table. It is taken away after the pause,
        // and the hand under that gesture is final, as under any other.
        static string Left(bool inside){
            using(var b=Bench()){
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                b.Client.Panel.Hand(1500,400);
                if(!Paused(b,1000))return Stop(b,"no pause");
                if(!inside){
                    if(!Goes(b,9000) || Session.OverviewTable.Contains(b.Client.Panel.Cursor.X,b.Client.Panel.Cursor.Y))return Stop(b,"the mouse stays on the table");
                    b.Client.Panel.Hand(1100,420);
                    return Stop(b,Paused(b,1000) && Pauses(b)==2?null:"the second pause, messages "+Pauses(b));
                }
                for(var t=Stopwatch.StartNew();b.Client.Panel.Cursor.X==1500;Thread.Sleep(1))if(t.ElapsedMilliseconds>9000)return Stop(b,"the mouse stays");
                b.Client.Panel.Hand(700,300);
                return b.Stopped(1500) && (string)b.Status()["reason"]=="operator_mouse"?b.Quiet():Stop(b,"goes on");
            }
        }
        // Slow pictures. The hand comes back before the first one after the pause, and
        // a key the pilot asked for right before the pause is not pressed after it.
        static string Slow(){
            using(var b=Bench()){
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                b.Client.CaptureMs=1500;
                Thread.Sleep(1600);
                Map did=null;
                var ask=new Thread(()=>did=b.Call("press_key",new Map{{"key","Shift+F"},{"operationId","k1"}})){IsBackground=true};
                ask.Start();
                Thread.Sleep(30);
                b.Client.Panel.Hand(1100,420);
                if(!Paused(b,3000))return Stop(b,"no pause");
                // The hand may come while the key is served already (#177). Then it spoils the
                // picture before the key, and the answer has to say that nothing went out.
                if(!ask.Join(1000) || !new[]{"reflex_busy","reflex_paused","capture_failed"}.Contains((string)did["reason"]) || !Equals(did.Get("inputEvents"),0) || b.Sent!=0)return Stop(b,"the key "+Json.Encode(did));
                if(!b.Until(()=>b.Owner.Mode==ControlMode.Pilot,9000) || (string)b.Status()["state"]!="paused")return Stop(b,"goes on without a picture");
                b.Client.Panel.Hand(700,300);
                if(!b.Until(()=>b.Owner.Mode==ControlMode.Paused,4000))return Stop(b,"holds the input under the hand");
                Thread.Sleep(500);
                if((string)b.Status()["state"]!="paused" || Pauses(b)!=1)return Stop(b,"messages "+Pauses(b));
                b.Client.CaptureMs=60;
                return Stop(b,Goes(b,9000) && b.Sent==0 && Pauses(b)==1?null:"never goes on");
            }
        }
        // He left before the lock. Watching again, but a click was made.
        static string Later(){
            using(var b=Bench()){
                b.Client.LockMs=4000;
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                var f=b.Client.Comes(ShowClient.Red);
                if(!Has(b,"click",6000))return Stop(b,"no click");
                b.Client.Leave(f);
                if(!Has(b,"left",5000) || !Waits(b,"nobody"))return Stop(b,"not told");
                b.Client.Panel.Hand(1100,420);
                return b.Stopped(1000) && (string)b.Status()["reason"]=="operator_mouse"?b.Quiet():Stop(b,"goes on");
            }
        }
        static string Launches(){
            using(var b=Bench()){
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                var did=b.Call("press_key",new Map{{"key","Shift+F"},{"operationId","k1"}});
                if(b.Sent==0)return Stop(b,"no key "+Json.Encode(did));
                b.Client.Panel.Hand(1100,420);
                return b.Stopped(1000) && (string)b.Status()["reason"]=="operator_mouse"?b.Quiet():Stop(b,"goes on");
            }
        }
        static string Resized(){
            using(var b=Bench()){
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                b.Client.Panel.LoseFocus=true;
                return b.Stopped(1000) && (string)b.Status()["reason"]=="focus_lost"?b.Quiet():Stop(b,"goes on "+Json.Encode(b.Status()));
            }
        }
        // Each way to end it for good while it rests. Nothing goes on after that.
        static string Over(string why,Action<PilotBench> end){
            using(var b=Bench()){
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                b.Client.Panel.Hand(1100,420);
                if(!Paused(b,1000))return Stop(b,"no pause");
                Thread.Sleep(700);
                b.Client.Stands(ShowClient.Red,9000);
                end(b);
                if(!b.Stopped(1000))return Stop(b,"still "+Json.Encode(b.Status()));
                var s=b.Status();
                Console.WriteLine("  "+s["reason"]+", owner "+b.Owner.Mode+" "+b.Owner.Reason);
                if((string)s["reason"]!=why || b.Owner.Mode!=(why=="panic"?ControlMode.Locked:ControlMode.Paused))return "ended "+s["reason"];
                Thread.Sleep(6500);
                return b.Sent==0 && (string)b.Status()["state"]=="stopped"?b.Quiet():"went on";
            }
        }
        // The same without any rule on the shield, so nobody hands the ship back.
        static string Dogged(){
            var m=Json.Parse(Fire()).AsMap();
            m["rules"]=m.Items("rules",32).Where(r=>(string)r.AsMap()["action"]!="alert").ToArray();
            return Json.Encode(m);
        }
        static PilotBench Brave(bool alert){
            var b=new PilotBench(record,alert?Fire():Dogged(),Armed(),true,crops,null);
            b.Client.CaptureMs=60;b.Client.Rockets=true;
            return b;
        }
        static int Faint(PilotBench b){lock(b.Told)return b.Told.Count(t=>t.Contains("Щит"));}
        // The first live fight: the shield falls while he is being locked.
        static string Falls(bool alert){
            using(var b=Brave(alert)){
                b.Client.LockMs=2500;
                b.Client.Pressed=what=>{if(what=="Ctrl+pilot 0")b.Client.Empty=true;};
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                b.Client.Stands(ShowClient.Red,8896);
                if(alert){
                    if(!b.Stopped(9000))return Stop(b,"goes on");
                    var end=b.Status();
                    Console.WriteLine("  "+end["reason"]+" "+end["alert"]+", "+b.Client.Sent);
                    return (string)end["reason"]=="shield_low" && end["alert"]!=null && Faint(b)==0 && b.Client.Sent=="Ctrl+pilot 0"?b.Quiet():"ended "+Json.Encode(end);
                }
                if(!b.Until(()=>Shots(b).Length>0 && b.Client.At("Alt+F2").Length>0 && b.Client.At("Alt+F4").Length>0,30000))return Stop(b,"no fire or no tackle");
                Thread.Sleep(2000);
                Console.WriteLine("  "+b.Client.Sent+", shield "+b.Status()["shieldPct"]+"\r\n  "+String.Join("\r\n  ",b.Told));
                var told=Heard(b,"");
                if(told.Length!=2 || Faint(b)!=1 || !told[0].Contains("Щит") || !told[0].Contains("target=? distanceM=? closingMps=? ") ||
                    !told[0].Contains("shieldPct=? shieldMaxPct="+Blueprint.Shield.Floor+" ") || !told[1].Contains("карточка активна") ||
                    !told[1].Contains("target=1 distanceM=8896 "))return Stop(b,"warning borrowed a later card");
                return Stop(b,(string)b.Status()["state"]!="flying"?"state":null);
            }
        }
        // Nobody can read the shield for the whole fight. Unknown is not a number.
        static string Unread(bool alert){
            using(var b=Brave(alert)){
                b.Client.DialHidden=true;
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                Thread.Sleep(4000);
                b.Client.Stands(ShowClient.Red,8896);
                if(alert){
                    if(!Waits(b,"shield_unread"))return Stop(b,"the reason "+State(b).Get("code"));
                    Thread.Sleep(3000);
                    return Stop(b,b.Sent==0?null:"pressed");
                }
                if(!b.Until(()=>Shots(b).Length>0 && b.Client.At("Alt+F2").Length>0,30000))return Stop(b,"no fight");
                return Stop(b,b.Status()["shieldPct"]!=null || Log(b).Where(x=>(string)x["type"]=="frame").Any(x=>x["view"].AsMap()["signals"].AsMap()["shield_pct"]!=null)?"a number out of nothing":Faint(b)==0?null:"told");
            }
        }
        // The ship is lost in the middle of the fight and he stays near. With a window
        // over the HUD the loss is seen when it is gone, and until then nothing is pressed.
        static string Lost(int which,string when,bool hidden){
            if(which>=ShowClient.Capsules.Length)return "no picture of a capsule, see -Capsule";
            using(var b=Brave(false)){
                b.Client.RangeM=20000;
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                if(when=="nobody there")b.Client.HudHidden=hidden;
                else b.Client.Stands(ShowClient.Red,8896);
                if(when!="nobody there" && !b.Until(()=>b.Client.Log.Any(x=>x.Value==when),30000))return Stop(b,"no "+when);
                b.Client.HudHidden=hidden;
                b.Client.Lose(ShowClient.Capsules[which]);
                if(!b.Until(()=>b.Client.LostAt>=0,2000))return Stop(b,"no loss");
                long at=b.Client.LostAt;
                if(when=="nobody there")b.Client.Stands(ShowClient.Red,6000);
                if(hidden){
                    Thread.Sleep(6000);
                    if(b.Client.Log.Any(x=>x.Key>at))return Stop(b,"pressed on the capsule");
                    if((string)b.Status()["state"]=="stopped")return Stop(b,"ended without a sign");
                    Console.WriteLine("  hidden: "+State(b).Get("waitingFor"));
                    b.Client.HudHidden=false;
                }
                long open=b.Client.Now;
                if(!b.Stopped(5000))return Stop(b,"goes on in the capsule");
                Console.WriteLine("  "+when+": "+b.Status()["reason"]+" after "+(b.Client.Now-(hidden?open:at))+" ms, "+b.Client.Sent);
                Thread.Sleep(1500);
                if(b.Client.Log.Any(x=>x.Key>at))return "pressed on the capsule "+b.Client.Sent;
                return (string)b.Status()["reason"]=="capsule"?b.Quiet():"ended "+b.Status()["reason"];
            }
        }
        // Fifteen seconds stay fifteen, whatever the operator does.
        static string Spent(){
            using(var b=Bench()){
                string bad=Start(b,15);
                if(bad!=null)return Stop(b,bad);
                var t=Stopwatch.StartNew();
                // The pause begins late, so it cannot have a limit of its own.
                Thread.Sleep(6000);
                for(int i=3;t.ElapsedMilliseconds<25000 && (string)b.Status()["state"]!="stopped";Thread.Sleep(50))
                    if(t.ElapsedMilliseconds/2000>=i)b.Client.Panel.Hand(700+20*(i++%2),400);
                Console.WriteLine("  "+t.ElapsedMilliseconds+" ms, "+b.Status()["reason"]);
                return (string)b.Status()["reason"]=="time_over" && t.ElapsedMilliseconds<16000 && Pauses(b)==1 && b.Sent==0?b.Quiet():Json.Encode(b.Status());
            }
        }
        // The table is sorted anew between the frame and the button.
        static string Moves(){
            using(var b=Bench()){
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                var other=b.Client.Stands(ShowClient.Grey,14000);
                int times=0;
                b.Client.Pressed=what=>{if(what=="key.down 17" && Interlocked.Increment(ref times)==1)other.RangeM=5000;};
                b.Client.Stands(ShowClient.Red,8896);
                if(!Has(b,"active",12000))return Stop(b,"never taken");
                return Stop(b,Steps(b).Contains("not_clicked") && Clicks(b)==1 && b.Client.At("Ctrl+pilot 1").Length==1?null:"whom "+b.Client.Sent);
            }
        }
        // His card never becomes the active one. The NPC must not get the rules.
        static string Stuck(){
            using(var b=Bench()){
                b.Client.Npc(5000);
                b.Client.Stuck=true;
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                b.Client.Stands(ShowClient.Red,8896);
                if(!Has(b,"pick",12000))return Stop(b,"no click on his card");
                Thread.Sleep(9000);
                return Stop(b,b.Client.Sent=="Ctrl+pilot 0 +other 1 +other 1" && Waits(b,"card_not_active")?null:"did "+b.Client.Sent);
            }
        }
        // An NPC that was locked before him dies, and every card moves up.
        static string Shifts(){
            using(var b=Bench()){
                var npc=b.Client.Npc(31000);
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                b.Client.Stands(ShowClient.Red,8896);
                if(!Has(b,"active",12000))return Stop(b,"never taken");
                b.Client.Gone(npc);
                if(!Has(b,"same",6000))return Stop(b,"his card is not found again");
                Thread.Sleep(1500);
                return Stop(b,!Steps(b).Contains("lost") && Clicks(b)==1 && (string)State(b)["state"]=="held" && State(b)["code"]==null?null:"lost him");
            }
        }
        // The whole chain with the weapon: one press for him, none for the NPC, none
        // that would stop it, and the next pilot gets his own.
        static string Fires(){
            using(var b=Gun()){
                b.Client.Npc(9000);
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                var f=b.Client.Comes(ShowClient.Red,500);
                if(!b.Until(()=>Shots(b).Length>0 && b.Client.At("Alt+F2").Length>0 && b.Client.At("Alt+F4").Length>0,30000))return Stop(b,"no fire or no tackle");
                long landed=f.Comes+2000;
                foreach(string k in new[]{"Ctrl+pilot 0","+other 1","W+card","Alt+F2","Alt+F4","F1 pilot 0"})Console.WriteLine("  "+k+" "+(b.Client.At(k).FirstOrDefault()-landed)+" ms");
                Thread.Sleep(6000);
                if(String.Join(" ",Shots(b))!="F1 pilot 0")return Stop(b,"shots "+String.Join(", ",Shots(b)));
                if((string)b.Status()["modules"].AsMap().Get("weapon")!="on")return Stop(b,"the state "+Json.Encode(b.Status()["modules"]));
                b.Client.Leave(f);
                if(!Has(b,"lost",9000))return Stop(b,"loss not told");
                Thread.Sleep(2500);
                if(Shots(b).Length!=1)return Stop(b,"fired at the NPC");
                b.Client.Comes(ShowClient.Orange);
                if(!b.Until(()=>Shots(b).Length>1,30000))return Stop(b,"not at the second one");
                Thread.Sleep(3000);
                bad=Stop(b);
                string report=File.ReadAllText(Path.Combine(Directory.GetDirectories(Path.Combine(b.Root,"chase")).Single(),"report.txt"));
                Console.WriteLine(String.Join("\r\n",report.Split('\n').Where(l=>l.Contains("Засада") || l.Contains("ОРУЖИЕ")).Select(l=>"  "+l.Trim())));
                return bad??(String.Join(" ",Shots(b))!="F1 pilot 0 F1 pilot 1"?"shots "+String.Join(", ",Shots(b)):!report.Contains("ОРУЖИЕ")?"the shot is not in the report":null);
            }
        }
        // As the pilot leaves it after a click on the launchers: their tooltip covers
        // the captions. The table is not under it, the modules are.
        static string Rest(){
            using(var b=Gun()){
                b.Client.Tooltip=true;
                b.Client.Panel.Hand(ShowClient.Launcher.X,ShowClient.Launcher.Y);
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                b.Client.Stands(ShowClient.Red,8896);
                if(!b.Until(()=>Shots(b).Length>0 && b.Client.At("Alt+F2").Length>0 && b.Client.At("Alt+F4").Length>0 && b.Client.At("W+card").Length>0,30000))return Stop(b,"no fight");
                var at=b.Client.Panel.Cursor;
                Console.WriteLine("  "+b.Client.Sent+", mouse at "+at.X+","+at.Y);
                return Stop(b,HugePanelReader.ShipArea.Contains(at.X,at.Y)?"the mouse stays over the HUD":Shots(b).Length==1?null:"shots");
            }
        }
        // While the launchers are being proven off, the client makes the NPC active.
        static string Turns(){
            using(var b=Gun(true)){
                var npc=b.Client.Npc(5000);
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                int times=0;
                b.Client.Pressed=what=>{
                    if(what!="+other 1" || Interlocked.Increment(ref times)>1)return;
                    ThreadPool.QueueUserWorkItem(x=>{
                        // His card is seen active by now, and the series before the key runs.
                        Thread.Sleep(950);
                        b.Client.Choose(npc);
                    });
                };
                b.Client.Stands(ShowClient.Red,8896);
                if(!b.Until(()=>Shots(b).Length>0,20000))return Stop(b,"no fire");
                bool refused=Log(b).Any(x=>(string)x["type"]=="press" && Json.Encode(x).Contains("other_card_active"));
                Console.WriteLine("  "+b.Client.Sent);
                return Stop(b,String.Join(" ",Shots(b))!="F1 pilot 0"?"whom "+String.Join(", ",Shots(b)):refused?null:"the last look did not stop it");
            }
        }
        // The pilot was still shooting at an NPC. The reflex neither stops that nor
        // takes it for fire at him, and begins once the launchers are at rest.
        static string Busy(){
            using(var b=Gun(true)){
                b.Client.Npc(5000);
                b.Client.Fire();
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                if(!b.Until(()=>Convert.ToString(State(b).Get("weapon")).Contains("по другой цели"),4000))return Stop(b,"not told "+Json.Encode(State(b)));
                b.Client.Stands(ShowClient.Red,8896);
                if(!Has(b,"active",12000))return Stop(b,"never taken");
                Thread.Sleep(4000);
                if(Shots(b).Length!=0)return Stop(b,"pressed "+String.Join(", ",Shots(b)));
                if((string)b.Status()["modules"].AsMap().Get("weapon")!="unread")return Stop(b,"told to fire at him");
                b.Client.Fire();
                if(!b.Until(()=>Shots(b).Length>0,8000))return Stop(b,"no fire at rest");
                Thread.Sleep(3000);
                return Stop(b,String.Join(" ",Shots(b))=="F1 pilot 0"?null:"shots "+String.Join(", ",Shots(b)));
            }
        }
        // The key does nothing. The honest answer, and a new try only for idle ones.
        static string Dud(){
            using(var b=Gun(true)){
                b.Client.Pressed=what=>{if(what.StartsWith("F1"))b.Client.FiresAt=null;};
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                b.Client.Stands(ShowClient.Red,8896);
                if(!b.Until(()=>Ends(b).Length>0,20000))return Stop(b,"never settled");
                Console.WriteLine("  "+Told(b));
                return Stop(b,(string)Ends(b)[0]["result"]=="no_effect" && Shots(b).All(x=>x=="F1 pilot 0")?null:"said "+Ends(b)[0]["result"]);
            }
        }
        static string Time(){
            using(var b=Bench()){
                string bad=Start(b,15);
                if(bad!=null)return Stop(b,bad);
                if(!b.Stopped(20000))return "never ended";
                return (string)b.Status()["reason"]=="time_over" && b.Sent==0?b.Quiet():Json.Encode(b.Status());
            }
        }
        // What the blueprint may ask, and what the pilot may do beside it.
        static string Words(){
            Func<string,string> why=text=>{
                using(var b=new PilotBench(record,text,ship,true,crops,null)){
                    var g=b.Fight("list").Items("blueprints",9).Select(x=>x.AsMap()).First(x=>(string)x["name"]=="group");
                    if(Equals(g["ok"],true))return "ok "+g["ambush"];
                    var no=b.Fight("start","requestId","one","blueprint","group");
                    return (string)no["reason"]!="blueprint_refused"?"flies "+Json.Encode(no):String.Join(" ",g.Items("why",9));
                }
            };
            foreach(var x in new Dictionary<string,string>{
                {Trap(),"красный, оранжевый"},{Trap(m=>m["colours"]=null),"красный, оранжевый"},{Trap(m=>m["colours"]=new[]{"orange"}),"пилотов (оранжевый)"},
                {Trap(m=>m["colours"]=new[]{"red","grey"}),"чертёж называет grey"},{Trap(m=>m["colours"]=new[]{"pink"}),"чертёж называет pink"},{Trap(m=>m["colours"]=new string[0]),"[empty]"},
                {Trap(null,60000),"[target_beyond_lock]"},{Trap(m=>m["ship"]="x"),"[unknown_field]"},{Trap(m=>m.Remove("why")),"[missing_field]"},{Trap(m=>m["within_m"]="far"),"[wrong_type]"}}){
                string said=why(x.Key);
                Console.WriteLine("  "+said);
                if(!said.Contains(x.Value) || said.StartsWith("flies"))return x.Value;
            }
            Func<string,string,string> armed=(text,passport)=>{
                using(var b=new PilotBench(record,text,passport,true,crops,null)){
                    var g=b.Fight("list").Items("blueprints",9).Select(x=>x.AsMap()).First(x=>(string)x["name"]=="group");
                    return Equals(g["ok"],true)?"ok":String.Join(" ",g.Items("why",9));
                }
            };
            foreach(var x in new[]{new[]{"ok",Fire(),Armed()},new[]{"[fire_needs_ambush]",Fire(false,false),Armed()},new[]{"weapon: module, slot",Fire(),File.ReadAllText(ship)},
                new[]{"в привязках telemetry upper-1",Fire(),Armed(w=>w["slot"]=2)},new[]{"нет клавиши для blaster",Fire(),Armed(w=>w["module"]="blaster")},
                new[]{"[beyond_module]",Fire(),Armed(w=>{w["limitM"]=19000;w["fullM"]=19000;})},new[]{"passport_contradiction",Fire(),Armed(w=>w["slot"]=null)}}){
                string said=armed(x[1],x[2]);
                Console.WriteLine("  "+said);
                if(!said.Contains(x[0]))return x[0];
            }
            using(var b=Bench(Trap(m=>m["colours"]=new[]{"orange"}))){
                b.Client.Stands(ShowClient.Red,8000);
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                var no=b.Call("shortcut",new Map{{"command","lock_target"},{"x",1500},{"y",224},{"operationId","l1"}});
                if((string)no["reason"]!="reflex_locks")return Stop(b,"the pilot locks too "+Json.Encode(no));
                Thread.Sleep(3000);
                if(b.Sent!=0)return Stop(b,"red, but the blueprint said orange");
                b.Client.Stands(ShowClient.Orange,12000);
                return Stop(b,Has(b,"active",8000) && b.Client.At("Ctrl+pilot 1").Length==1?null:"orange is not taken");
            }
        }
        // The decisions over a recording of the observer (cmd_runners\observe), no hands
        // and no simulator: every step, and every click it would have made. What the
        // cards do is what the people in the game did.
        static int Replay(string folder,int most,int within){
            var ambush=new Ambush(Blueprint.Parse(Trap(null,within,most)),AttackProfile.Current);
            int frames=0,unread=0,pilots=0,clicks=0;
            int? before=null;
            foreach(var e in ChaseSight.Recording(folder)){
                var spot=System.Text.RegularExpressions.Regex.Match(e.Line,"x\\\\\":(-?\\d+),\\\\\"y\\\\\":(-?\\d+)");
                bool over=spot.Success && Session.OverviewTable.Contains(int.Parse(spot.Groups[1].Value),int.Parse(spot.Groups[2].Value));
                using(var panel=new Bitmap(e.Files+"-2.png"))using(var strip=new Bitmap(e.Files+"-1.png")){
                    HugeOverview.Header h;
                    var rows=HugePanelReader.PilotRows(panel,out h);
                    var cards=HugePanelReader.ReadCardArea(strip);
                    frames++;
                    if(rows==null)unread++;else if(rows.Length>0)pilots++;
                    ambush.Observe(rows,e.At);ambush.See(cards,e.At);
                    var prey=ambush.Aim(over?"cursor_over_table":null,e.At);
                    if(prey!=null && ambush.Room(cards,before)){
                        clicks++;
                        Console.WriteLine("#"+e.N+" CLICK, his mark "+prey.Row.Lock+", on the row at y "+prey.Row.Contact.Row+", "+prey.Row.Contact.Distance+" m, "+prey.Row.Contact.Velocity+" m/s");
                        ambush.Clicked(prey,cards.Length,e.At);
                    }
                    before=cards==null?(int?)null:cards.Length;
                }
                while(ambush.Steps.Count>0)Console.WriteLine("#"+e.N+" "+AmbushWords.Say(ambush.Steps.Dequeue()));
            }
            Console.WriteLine("frames "+frames+", table not read "+unread+", with pilots "+pilots+", clicks "+clicks);
            return 0;
        }
        static int Main(string[] args){
            Console.OutputEncoding=new UTF8Encoding(false);
            if(args[0]=="--replay"){plan=args[2];return Replay(args[1],int.Parse(args[3]),int.Parse(args[4]));}
            record=args[0];crops=args[1];plan=args[2];ship=args[3];
            string only=args.Length>4 && args[4]!="-"?args[4]:"";
            ShowClient.Capsules=args.Skip(5).ToArray();
            WakeLog.Folder=Path.GetTempPath();
            Action<string,Func<string>> run=(name,test)=>{
                if(only!="" && !only.Split(',').Any(o=>name.StartsWith(o+" ",StringComparison.Ordinal)))return;
                var t=Stopwatch.StartNew();
                string wrong;
                try{wrong=test();}catch(Exception e){wrong=e.ToString();}
                if(wrong!=null)failed++;
                Console.WriteLine((wrong==null?"PASS ":"FAIL ")+name+" ("+(t.ElapsedMilliseconds/1000)+" s)"+(wrong==null?"":"\r\n  "+wrong));
            };
            run("1 warp, row, card, modules, the next one",Chain);
            run("2 blue, grey and not recognised",Others);
            run("3 grey in the profile nullsec",Nullsec);
            run("4 too far",Far);
            run("5 leaves before the lock",Leaves);
            run("6 the client refuses the lock",Refused);
            run("7 two enemies",Two);
            run("8 one enemy too many",Many);
            run("9 the table cannot be read",Blind);
            run("10 the mouse is taken off the table",Pointer);
            run("11 time is over",Time);
            run("12 words of the blueprint",Words);
            run("13 the row moves under the key",Moves);
            run("14 the cards move up",Shifts);
            run("15 the NPC stays active",Stuck);
            int n=16;
            foreach(string step in new[]{"","in_warp","click","card","active"})foreach(bool mouse in new[]{false,true}){
                string s=step;bool m=mouse;
                run(n+++" "+(m?"the mouse":"stop")+" at "+(s==""?"nobody there":s),()=>Cut(s,m));
            }
            run("26 opens fire on him",Fires);
            run("27 another card before the shot",Turns);
            run("28 the launchers work already",Busy);
            run("29 the key does nothing",Dud);
            run("30 the mouse was left on the launchers",Rest);
            run("31 the mouse pauses it",()=>Rests("operator_mouse",0));
            run("32 a button is held",()=>Rests("operator_button",7000));
            run("33 Esc is held",()=>Rests("operator_key",7000));
            run("34 another window for a minute",()=>Rests("focus_lost",60000));
            run("35 a hand every three seconds for a minute",Restless);
            run("36 he arrives in the pause",Arrives);
            run("37 the hand while a strike is prepared",Race);
            run("38 the hand under our own Ctrl",()=>Under("key"));
            run("39 the hand before the frame for the click",()=>Under("frame"));
            run("40 nothing was clicked, so it pauses again",()=>Unclicked(false));
            run("41 after a click the hand is final",Later);
            run("42 after a key of the pilot the hand is final",Launches);
            run("43 another size of the window is final",Resized);
            run("44 stop in the pause",()=>Over("pilot_stop",b=>b.Fight("stop")));
            run("45 Ctrl+Shift+F12 in the pause",()=>Over("panic",b=>{b.Client.Panel.Chord=true;Thread.Sleep(150);b.Client.Panel.Chord=false;}));
            run("46 the owner locks in the pause",()=>Over("panic",b=>b.Owner.Panic()));
            run("47 the server of the pilot closes in the pause",()=>Over("pilot_exit",b=>typeof(Server).GetMethod("FightStop",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Invoke(b.Server,new object[]{"eof"})));
            run("48 the time runs on in the pause",Spent);
            run("49 nothing was clicked, but the pilot has pressed a key",()=>Unclicked(true));
            run("50 the mouse is left on the table",()=>Left(false));
            run("51 the hand while the mouse is taken away",()=>Left(true));
            run("52 the hand before the first picture",Slow);
            run("53 the shield falls under the floor during the lock",()=>Falls(false));
            run("54 the same with a rule that hands the ship back",()=>Falls(true));
            run("55 the shield is never read",()=>Unread(false));
            run("56 the same with a rule that hands the ship back",()=>Unread(true));
            n=57;
            foreach(int w in new[]{0,1})foreach(string x in new[]{"nobody there","Ctrl+pilot 0","W+card","F1 pilot 0"}){
                int which=w;string when=x;
                run(n+++" the ship is lost at "+when+", capsule "+(which+1),()=>Lost(which,when,false));
            }
            run("65 the ship is lost behind a window, nobody there",()=>Lost(1,"nobody there",true));
            run("66 the ship is lost behind a window, in the fight",()=>Lost(1,"F1 pilot 0",true));
            run("100 when a lock is tried again",Tried);
            run("101 he cannot be locked for 10 s after his warp",()=>Shielded(10000,1500));
            run("102 his protection ends early",()=>Shielded(3000,1500));
            run("103 the client locks slowly",()=>Shielded(0,12000));
            run("104 protection, then a slow lock",()=>Shielded(4000,6000));
            run("105 he leaves between two clicks",Escapes);
            run("106 never locked, though in sight",Never);
            run("110 a pause begins with a gesture",Pause);
            run("111 his card and the card of another one",Whose);
            run("112 every picture is 0.6 s old",Aged);
            run("113 he comes at 3 km/s",Rushes);
            run("114 another one on his card before the shot",()=>Swapped(true));
            run("115 another one on his card before the order",()=>Swapped(false));
            run("120 whom an order is on",Placed);
            run("121 an orbit from before the fight",()=>Around(false,true));
            run("122 a distance kept from before the fight",()=>Around(true,true));
            run("123 the order is lost",Dropped);
            run("124 the same orbit, the pilot has locked him",()=>Around(false,false));
            run("125 his type is seen once and never again",Glimpsed);
            run("130 when a press is settled",Settled);
            run("131 three modules at once",()=>Three());
            run("132 their icons answer late",()=>Three(null,3500,3000));
            run("133 the HUD is hidden after the first key",()=>Three((b,k)=>{b.Client.HudHidden=true;Later(2000,()=>b.Client.HudHidden=false);}));
            run("134 the hand after a key, then the pilot presses",()=>Handed(true));
            run("135 a module does nothing",Useless);
            run("136 the pilot takes the ship after a key and presses",()=>Handed(false));
            run("137 another target while a key is open",Turned);
            run("138 the next enemy while a key is open",Followed);
            run("139 a drive that runs to the end of its cycle",Ends);
            DutyRuns(run);
            run("160 his card shows no distance",Blank);
            run("161 the same, his orbit is repeated",()=>Around(false,true,true));
            run("162 the same, his distance is repeated",()=>Around(true,true,true));
            run("163 the same, another one on his card before the order",()=>Swapped(false,true));
            run("164 no picture of the click shows the cards",()=>Vainly(false));
            run("165 his card shows neither a distance nor a name",()=>Vainly(true));
            run("166 his card never shows a distance",Nameless);
            Console.WriteLine(failed==0?"PASS ambush":"FAILED "+failed);
            return failed==0?0:1;
        }
    }
}
