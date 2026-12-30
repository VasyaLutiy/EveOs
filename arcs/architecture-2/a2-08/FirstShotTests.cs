using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // From his card to the first shot (#161).
    static partial class AmbushTests
    {
        static string Report(PilotBench b){return File.ReadAllText(Path.Combine(Directory.GetDirectories(Path.Combine(b.Root,"chase")).Single(),"report.txt"));}

        // Only the table of rules, a picture every 100 ms. made: whether the attempt
        // at that moment became a gesture. The rule has a pause of 4 s.
        static string Pause(){
            var rule=new RuleTable.Rule{Id="r",Action="press",When=new[]{new RuleTable.Condition{Signal="near",Op=RuleTable.Op.Equal,Value=1}},CooldownS=4};
            Func<string,string,Func<long,bool>,Func<long,int>,string> check=(what,expect,made,subject)=>{
                var table=new RuleTable(new[]{"near","on"},new[]{new RuleTable.Action("press","on",1)},new[]{rule},300,2000,1000);
                var s=new RuleTable.State();
                var tries=new List<long>();
                for(long at=0;at<=14000;at+=100){
                    var d=table.Step(new RuleTable.Readings{At=at,Subject=subject(at),Values=new Dictionary<string,double?>{{"near",1},{"on",0}}},s);
                    s=d.Next;
                    if(d.Rule==null)continue;
                    tries.Add(at);
                    if(!made(at))s=table.Unmade(s,rule,at);
                }
                string got=String.Join(" ",tries);
                Console.WriteLine("  "+what+": "+got);
                return got==expect?null:what+", expected "+expect;
            };
            return check("every one is made","0 4000 8000 12000",t=>true,t=>1)
                ??check("none is made","0 100 600 1600 3600 7600 11600",t=>false,t=>1)
                ??check("the first one is not","0 100 4100 8100 12100",t=>t>0,t=>1)
                ??check("two are not, one is, then none","0 100 600 4600 4700 5200 6200 8200 12200",t=>t==600,t=>1)
                ??check("another target","0 100 600 1600 2000 2100 2600 3600 5600 9600 13600",t=>false,t=>t<2000?1:2)
                ??Between();
        }
        // The first attempt fails while the key of the second rule is just down: the
        // third one still waits until the hands are free, 300 ms after that key.
        static string Between(){
            var all=new[]{"a","b","c"}.Select(x=>new RuleTable.Rule{Id=x,Action=x,When=new[]{new RuleTable.Condition{Signal="near",Op=RuleTable.Op.Equal,Value=1}},CooldownS=9}).ToArray();
            var table=new RuleTable(new[]{"near","on"},all.Select(x=>new RuleTable.Action(x.Id,"on",1)),all,300,2000,1000);
            var s=new RuleTable.State();
            string got="";
            for(long at=0;at<=1500;at+=100){
                var d=table.Step(new RuleTable.Readings{At=at,Subject=1,Values=new Dictionary<string,double?>{{"near",1},{"on",0}}},s);
                s=d.Next;
                if(d.Rule!=null)got+=d.Rule.Id+at+" ";
                if(at==400)s=table.Unmade(s,all[0],at);
            }
            Console.WriteLine("  between two keys: "+got);
            // Its next attempt after that waits for the same hands.
            return got=="a0 b300 a600 c900 "?null:"between two keys";
        }

        // Only the decision. The numbers of the first fight: the row of the table, the
        // speed and the card on every picture, and the moment of the refused press.
        static string Whose(){
            var red=AttackProfile.Current.Colours[0];
            Func<int,double[]> name=n=>Enumerable.Range(0,72*13).Select(i=>(double)(i*(n==0?37:61)%101)).ToArray();
            Func<int,int?,int?,PilotRow> row=(who,m,mps)=>new PilotRow{Colour=red,Enemy=true,Name=name(who),Lock=OurLock.Done,
                Contact=new OverviewContact{Row=224+19*who,Hostile=true,Distance=m,Velocity=mps}};
            Func<int?,TargetCard[]> card=m=>new[]{new TargetCard{Slot=0,Active=true,Distance=m}};
            Func<int?,Ambush> held=speed=>{
                var a=new Ambush(Blueprint.Parse(Trap()),AttackProfile.Current);
                a.Observe(new[]{row(0,15000,0)},0);
                a.Clicked(a.Aim(null,0),0,0);
                foreach(var x in new[]{new[]{1000,14000,14000},new[]{1600,13000,14000},new[]{2200,11000,14000}}){
                    a.Observe(new[]{row(0,x[1],x[0]==1000?0:speed)},x[0]);
                    a.See(card(x[2]),x[0]);
                }
                return a;
            };
            Func<string,string,int?,int?,PilotRow[],string> press=(what,expect,speed,m,rows)=>{
                string got=held(speed).Holds(card(m),()=>rows,3400);
                Console.WriteLine("  "+what+": "+(got??"his"));
                return got==expect?null:what+", expected "+(expect??"his");
            };
            string bad=press("as recorded",null,2745,9066,new[]{row(0,8157,2923)})
                ??press("the row is there already, the card is not",null,2745,12000,new[]{row(0,6525,2989)})
                ??press("he is slow","other_card_distance",300,9066,new[]{row(0,8157,300)})
                ??press("nobody knows his speed","other_card_distance",null,9066,new[]{row(0,8157,null)})
                ??press("not where he flies","other_card_distance",2745,20000,new[]{row(0,8157,2923)})
                ??press("farther than he can be","other_card_distance",2745,3000,new[]{row(0,8157,2923)})
                ??press("his row did not come along","other_card_distance",2745,8000,new[]{row(0,11000,2923)})
                ??press("another pilot is there","other_card_distance",2745,9066,new[]{row(0,8157,2923),row(1,9500,0)})
                ??press("another pilot is elsewhere",null,2745,9066,new[]{row(0,8157,2923),row(1,20000,0)})
                ??press("the table is hidden","other_card_distance",2745,8000,null);
            if(bad!=null)return bad;
            var h=held(2745);
            if(h.Holds(new[]{card(9066)[0],card(9066)[0]},()=>null,3400)!="cards_changed")return "two cards";
            if(h.Holds(new[]{new TargetCard{Slot=0,Active=false,Distance=14000}},()=>null,3400)!="other_card_active")return "not active";
            // All of the fight: at, row, speed (-1: not read), card.
            var a2=new Ambush(Blueprint.Parse(Trap()),AttackProfile.Current);
            var cards=new CardTracker();
            a2.Observe(new[]{row(0,18000,0)},0);
            a2.Clicked(a2.Aim(null,0),0,0);
            string steps="";
            int name1=0;
            foreach(var x in new[]{new[]{1000,18000,845,18000},new[]{2200,18000,1258,18000},new[]{2800,17000,1527,17000},new[]{3500,16000,2097,17000},new[]{4000,15000,2307,16000},
                new[]{4500,14000,2482,16000},new[]{5100,13000,2626,14000},new[]{5650,11000,2745,14000},new[]{6950,7500,2960,9066},new[]{7450,6525,2989,9066},new[]{8300,3170,3087,5885},
                new[]{8800,1583,-1,2589},new[]{10950,3011,1377,2430},new[]{11300,3697,998,2430},new[]{13600,5513,-1,5339}}){
                a2.Observe(new[]{row(0,x[1],x[2]<0?(int?)null:x[2])},x[0]);
                a2.See(card(x[3]),x[0]);
                cards.Observe(card(x[3]),x[0],a2.Owns);
                while(a2.Steps.Count>0)steps+=a2.Steps.Dequeue().What+" ";
                if(a2.Waits!=null)return "lets go at "+x[0]+": "+a2.Waits;
                if(name1==0)name1=cards.Tracks.Single().Ref;
                // A longer gap than this ends every name, whoever it is.
                else if(x[0]<10000 && cards.Tracks.Single().Ref!=name1)return "another name at "+x[0];
            }
            Console.WriteLine("  "+steps);
            return steps.Contains("same") || steps.Contains("lost")?steps:null;
        }

        static long[] Ages(PilotBench b){return Log(b).Where(x=>(string)x["type"]=="frame").Select(x=>Convert.ToInt64(x["ageMs"])).OrderBy(x=>x).ToArray();}
        // Reading takes as long as in the first fight. The click may not be older than
        // before, and the order is not lost because the pictures are.
        static string Aged(){
            BlueprintFlight.ReadingMs=360;
            try{using(var b=Bench()){
                b.Client.CaptureMs=120;
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                var f=b.Client.Stands(ShowClient.Red,14000);
                if(!b.Until(()=>b.Client.Slots.Contains(f),9000))return Stop(b,"no lock");
                long at=b.Client.Now;
                if(!b.Until(()=>b.Client.At("W+card").Length>0,20000))return Stop(b,"no order");
                long took=b.Client.At("W+card")[0]-at;
                if(!b.Until(()=>b.Client.At("Alt+F2").Length>0 && b.Client.At("Alt+F4").Length>0,30000))return Stop(b,"no tackle");
                Thread.Sleep(3000);
                var ages=Ages(b);
                var orders=Log(b).Where(x=>(string)x["type"]=="maneuver").Select(x=>x["report"].AsMap()).ToArray();
                Console.WriteLine("  pictures "+ages[ages.Length/2]+" ms old, from "+ages[0]+", locked → order "+took+" ms, "+Json.Encode(orders));
                if(ages[ages.Length/2]<550)return Stop(b,"the pictures are too fresh for this test");
                if(took>3000)return Stop(b,"late");
                if(b.Client.At("W+card").Length!=1 || orders.Any(o=>Convert.ToInt32(o["gestures"])>0 && Convert.ToInt32(o["captureToGestureMs"])>CardManeuver.FreshMs))return Stop(b,"not one fresh click");
                // The caption is seen, by the gesture itself or by the flight before it.
                return Stop(b,(string)orders[0]["status"]=="confirmed" || (string)orders[0]["detail"]=="order_seen"?null:"not confirmed");
            }}finally{BlueprintFlight.ReadingMs=0;}
        }
        // The speed of the first fight on the row, a card that repaints once a second.
        static void Fast(PilotBench b){
            b.Client.CardEveryMs=1070;
            BlueprintFlight.Rows=rows=>{if(b.Client.Rush>0)foreach(var r in rows)r.Contact.Velocity=b.Client.Rush;};
        }
        static string[] Refusals(PilotBench b){
            return Log(b).Where(x=>(string)x["type"]=="press").Select(x=>x["reply"].AsMap().Get("reason") as string).Where(x=>x!=null).ToArray();
        }
        static string Rushes(){
            BlueprintFlight.ReadingMs=300;
            try{using(var b=Gun()){
                b.Client.CaptureMs=120;
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                Fast(b);
                var f=b.Client.Stands(ShowClient.Red,19000);
                if(!b.Until(()=>b.Client.Slots.Contains(f),9000))return Stop(b,"no lock");
                long at=b.Client.Now;
                b.Client.Rush=3000;
                if(!b.Until(()=>Shots(b).Length>0 && b.Client.At("Alt+F2").Length>0 && b.Client.At("Alt+F4").Length>0,30000))return Stop(b,"no fight");
                foreach(string k in new[]{"W+card","F1 pilot 0","Alt+F2","Alt+F4"})Console.WriteLine("  "+k+" "+(b.Client.At(k)[0]-at)+" ms after the lock");
                Console.WriteLine("  refused: "+String.Join(" ",Refusals(b)));
                var steps=Steps(b);
                if(steps.Contains("same") || steps.Contains("lost"))return Stop(b,"lost him");
                if(Refusals(b).Any(r=>r.StartsWith("other_card")))return Stop(b,"his own card was refused");
                return Stop(b,b.Client.At("F1 pilot 0")[0]-at<9000 && b.Client.At("W+card").Length==1?null:"late, or ordered twice");
            }}finally{BlueprintFlight.ReadingMs=0;BlueprintFlight.Rows=null;}
        }
        // He comes just as fast, and in that very moment another one has his place: as
        // many cards, active, only not where he can be.
        static string Swapped(bool shot,bool blind=false){
            try{using(var b=shot?Gun(true):Bench()){
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                Fast(b);
                var npc=new ShowClient.Foe{RangeM=26000,Renamed=true};
                var f=b.Client.Stands(ShowClient.Red,15000);
                int times=0;
                if(!shot)BlueprintFlight.Clicking=()=>{
                    if(blind)b.Client.BlindCard=true;
                    if(times++==(blind?1:0)){b.Client.Rush=3000;b.Client.Swap(f,npc);}
                };
                if(!b.Until(()=>b.Client.Slots.Contains(f),9000))return Stop(b,"no lock");
                if(shot){
                    b.Client.Rush=3000;
                    // His card is seen by now, and the series before the key runs.
                    Thread.Sleep(800);
                    b.Client.Swap(f,npc);
                }
                Thread.Sleep(6000);
                // Without a distance nobody says that his card is gone, only his name does
                // not come back. The attempt ends by its own time.
                if(blind && !b.Until(()=>Log(b).Any(x=>(string)x["type"]=="maneuver"),9000))return Stop(b,"the attempt never ends");
                string sent=b.Client.Sent;
                Console.WriteLine("  "+sent+"; refused: "+String.Join(" ",Refusals(b)));
                bad=Stop(b,shot && !Refusals(b).Contains("other_card_distance")?"the last look did not stop it":!shot && times<(blind?2:1)?"no order was tried":
                    sent!="Ctrl+pilot 0"?"used on another one":null);
                string line=Report(b).Split('\n').FirstOrDefault(l=>l.Contains(shot?"не нажато: ":"не отдан: "));
                Console.WriteLine("  "+(line??"").Trim());
                return bad??(line==null || line.Substring(0,line.IndexOf(" Правило ")).Contains("_")?"the report does not say why":null);
            }}finally{BlueprintFlight.Clicking=null;BlueprintFlight.Rows=null;}
        }
        // His card never shows a distance, so nothing tells whose name stands on it.
        static string Nameless(){
            using(var b=Bench()){
                b.Client.BlindCard=true;
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                var f=b.Client.Stands(ShowClient.Red,14000);
                if(!b.Until(()=>b.Client.Slots.Contains(f),9000))return Stop(b,"no lock");
                Thread.Sleep(12000);
                Console.WriteLine("  "+b.Client.Sent+" "+Json.Encode(State(b)));
                return Stop(b,b.Client.At("W+card").Length==0?null:"ordered on a card nobody has proven");
            }
        }
        // From the first click on his card shows no distance, his row does (#176).
        static string Blank(){
            try{using(var b=Gun()){
                BlueprintFlight.Clicking=()=>b.Client.BlindCard=true;
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                var f=b.Client.Stands(ShowClient.Red,14000);
                if(!b.Until(()=>b.Client.Slots.Contains(f),9000))return Stop(b,"no lock");
                long at=b.Client.Now;
                if(!b.Until(()=>b.Client.At("W+card").Length>0,9000))return Stop(b,"no order");
                if(!b.Until(()=>tackle.All(k=>b.Client.At(k).Length>0),20000))return Stop(b,"no fire or no tackle");
                Thread.Sleep(5000);
                Console.WriteLine("  locked → order "+(b.Client.At("W+card")[0]-at)+" ms, fire "+(b.Client.At(tackle[0])[0]-at)+" ms, "+b.Client.Sent);
                return Stop(b,b.Client.At("W+card")[0]-at>2500?"the order waits":b.Client.At("W+card").Length!=1?"ordered again":null);
            }}finally{BlueprintFlight.Clicking=null;}
        }
        // The cards are hidden on every picture of the click and on no other one, or
        // from then on his card shows neither a distance nor a name. The order cannot
        // be given, the modules do not wait for it. Then it goes out.
        static string Vainly(bool nameless){
            try{using(var b=Gun(false,nameless?(int?)null:1)){
                int times=0;
                bool hide=true;
                BlueprintFlight.Clicking=()=>{if(hide){times++;if(nameless)b.Client.BlindCard=b.Client.NamelessCard=true;else b.Client.Spoil="cards";}};
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                var f=b.Client.Stands(ShowClient.Red,7000);
                if(!b.Until(()=>b.Client.Slots.Contains(f),9000))return Stop(b,"no lock");
                long at=b.Client.Now;
                b.Until(()=>tackle.All(k=>b.Client.At(k).Length>0),20000);
                string sent=b.Client.Sent;
                if(!tackle.All(k=>b.Client.At(k).Length>0))return Stop(b,"the modules wait for the order");
                long last=tackle.Max(k=>b.Client.At(k)[0])-at;
                Console.WriteLine("  locked → the last of three modules "+last+" ms, "+times+" attempts, "+sent);
                if(times<2 || b.Client.At("W+card").Length>0)return Stop(b,"not the case of this test");
                if(last>8000)return Stop(b,"the modules wait for the order");
                // In 164 its rule may fire again after a second, while the order still looks.
                string id=(string)Ordering(Json.Parse(Fire()).AsMap())["id"];
                int begun=Log(b).Count(x=>x.ContainsKey("decision") && x["decision"]!=null && (string)x["decision"].AsMap().Get("rule")==id),over=Log(b).Count(x=>(string)x["type"]=="maneuver");
                Console.WriteLine("  orders begun "+begun+", over "+over);
                if(begun-over>1)return Stop(b,"two orders at a time");
                hide=b.Client.NamelessCard=false;
                long free=b.Client.Now;
                if(!b.Until(()=>b.Client.At("W+card").Length>0,20000))return Stop(b,"the order never comes");
                Console.WriteLine("  the cards are back → order "+(b.Client.At("W+card")[0]-free)+" ms");
                Thread.Sleep(3000);
                return Stop(b,b.Client.At("W+card").Length==1 && tackle.All(k=>b.Client.At(k).Length==1)?null:"something twice");
            }}finally{BlueprintFlight.Clicking=null;}
        }
    }
}
