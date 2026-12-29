using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // Whom an order is on when the caption shows a name that the pilot of that ship
    // has chosen (#164). On the tab of pilots only the type of the ship can agree
    // with it, else our own click tells.
    static partial class AmbushTests
    {
        static string Kind(bool keep,bool trap){
            var m=Json.Parse(Trap()).AsMap();
            if(!trap){m.Remove("ambush");m["max_enemies"]=1;}
            if(keep){
                var o=m["maneuver"].AsMap();
                o["kind"]="keep_at_range";o["client_range_m"]=6500;o["corridor_min_m"]=5000;o["corridor_max_m"]=7500;
                m.Items("preflight",32).Select(x=>x.AsMap()).Single(x=>(string)x.Get("setting")=="keep_at_range")["metres"]=6500;
            }
            return Json.Encode(m);
        }
        // Only the decision, a picture every 300 ms. Of each stage: what the caption
        // shows, how long, and the value of order_active, "-" for unknown.
        static string Placed(){
            var passport=ShipPassport.Parse(File.ReadAllText(ship));
            foreach(bool keep in new[]{false,true})foreach(bool trap in new[]{true,false}){
                string mode=keep?"E":"W",other=keep?"W":"E";
                Func<string,string,bool,string> play=(what,script,names)=>{
                    var sight=new BlueprintSight(Blueprint.Parse(Kind(keep,trap)),passport,long.MaxValue,true){AnySetting=true};
                    long at=0;
                    string got="";
                    foreach(string stage in script.Split(' ')){
                        if(stage=="click"){sight.Given();got+="click ";continue;}
                        var p=stage.Split(':');
                        for(int i=int.Parse(p[1]);i>0;i--,at+=300){
                            bool his=p[0]=="his",no=p[0]=="no",empty=p[0]=="empty";
                            string m=p[0]=="none" || empty?null:p[0]=="other"?other:mode;
                            var rows=empty?new OverviewContact[0]:new[]{new OverviewContact{Row=224,Hostile=true,ShipName=names,Distance=6000,Velocity=300,Radial=0,InCaption=his?true:no?false:(bool?)null}};
                            var v=sight.Observe(new BlueprintSight.Look{Seen=new ChaseRule.Observation{At=at,Rows=rows,
                                Cards=empty?new TargetCard[0]:new[]{new TargetCard{Slot=0,Active=true,Distance=6000}},
                                Mode=m,RangeM=m==null?(int?)null:keep?6500:5000,OwnMps=300,Caption=m==null?HugePanelReader.CaptionState.None:HugePanelReader.CaptionState.Known}});
                            double? on=v[Blueprint.Ordered];
                            got+=on.HasValue?on.ToString():"-";
                        }
                        got+=" ";
                    }
                    got=got.Trim();
                    Console.WriteLine("  "+(keep?"keep":"orbit")+(trap?"":", no ambush")+", "+what+": "+got);
                    return got;
                };
                Func<string,string,bool,string,string> check=(what,script,names,expect)=>{
                    string got=play(what,script,names);
                    return System.Text.RegularExpressions.Regex.IsMatch(got,"^"+expect+"$")?null:(keep?"keep":"orbit")+", "+what+": "+got+", expected "+expect;
                };
                string bad=check("unclear from the start","unclear:3",true,"000")
                    ??check("our click, then unclear for long","unclear:2 click unclear:40",true,"00 click 1{40}")
                    ??check("the order goes","unclear:2 click unclear:5 other:4 unclear:3",true,"00 click 1{5} [-0]{0,2}0{2,4} 0{3}")
                    ??check("no order at all","unclear:2 click unclear:5 none:9",true,"00 click 1{5} -{1,6}[-0]{3,8}")
                    ??check("a new target","unclear:2 click unclear:5 empty:14 unclear:3",true,"00 click 1{5} [-0]{14} 000")
                    // A name once proven is remembered with Keep at Range, not with Orbit.
                    ??check("his type","his:4 unclear:3 his:3",true,keep?"1{4} 1{3} 1{3}":"1{4} -{3} 1{3}")
                    ??check("his type once, then never","his:4 unclear:15",true,keep?"1{4} 1{15}":"1{4} -{8,12}0{3,7}")
                    ??check("another one's after our click","unclear:1 click unclear:3 no:4",true,"0 click 111 -000")
                    ??(keep?check("a tab of NPCs, as before","unclear:4",false,"-?1{3,4}"):null);
                if(bad!=null)return bad;
            }
            return null;
        }

        // The ship waits on an order of the very kind the blueprint gives. The caption
        // cannot tell the two apart. The first order may not wait for that, and there
        // is only one, however long the caption stays unclear.
        static string Around(bool keep,bool trap,bool blind=false){
            try{using(var b=Bench(Kind(keep,trap))){
                b.Client.Around=keep?"E":"W";
                if(blind)BlueprintFlight.Clicking=()=>b.Client.BlindCard=true;
                string bad=Start(b);
                if(bad!=null)return bad;
                var f=b.Client.Stands(ShowClient.Red,14000);
                if(!trap)b.Client.Next.Enqueue(()=>{b.Client.Slots.Add(f);b.Client.Target=b.Client.Selected=f;b.Client.RangeM=f.RangeM;});
                if(!b.Until(()=>b.Client.Slots.Contains(f),9000))return Stop(b,"no lock");
                long at=b.Client.Now;
                string key=keep?"E+card":"W+card";
                if(!b.Until(()=>b.Client.At(key).Length>0,9000))return Stop(b,"no order");
                long took=b.Client.At(key)[0]-at;
                Thread.Sleep(9000);
                var orders=Log(b).Where(x=>(string)x["type"]=="maneuver").Select(x=>x["report"].AsMap()).ToArray();
                Console.WriteLine("  locked → order "+took+" ms, "+b.Client.Sent+", on target: "+b.Status()["orderOnTarget"]+", "+String.Join(", ",orders.Select(o=>o["status"]+" "+o["detail"])));
                if(took>2500)return Stop(b,"the first order waits");
                if(b.Client.At(key).Length!=1)return Stop(b,"ordered again");
                return Stop(b,(string)b.Status()["orderOnTarget"]=="yes"?null:"not told as given");
            }}finally{BlueprintFlight.Clicking=null;}
        }
        // While the click is being proven the caption names his type, a second later
        // a line of the grid runs through it and stays.
        static string Glimpsed(){
            try{using(var b=Bench(Kind(false,true))){
                BlueprintFlight.Judged=seen=>{
                    long[] at=b.Client.At("W+card");
                    if(seen.Rows!=null && seen.Rows.Length==1 && at.Length>0 && b.Client.Now-at[0]<2500)seen.Rows[0].InCaption=true;
                };
                b.Client.Around="W";
                string bad=Start(b);
                if(bad!=null)return bad;
                b.Client.Stands(ShowClient.Red,14000);
                if(!b.Until(()=>b.Client.At("W+card").Length>0,12000))return Stop(b,"no order");
                Thread.Sleep(9000);
                var order=Log(b).First(x=>(string)x["type"]=="maneuver")["report"].AsMap();
                Console.WriteLine("  "+order["status"]+" "+order["detail"]+", "+b.Client.Sent);
                if((string)order["detail"]!="order_seen")return Stop(b,"not the case of this test");
                return Stop(b,b.Client.At("W+card").Length==1?null:"ordered again");
            }}finally{BlueprintFlight.Judged=null;}
        }
        // It was given once and stands. Then the client drops it.
        static string Dropped(){
            using(var b=Bench(Kind(false,true))){
                b.Client.Around="W";
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                var f=b.Client.Stands(ShowClient.Red,14000);
                if(!b.Until(()=>b.Client.At("W+card").Length>0,12000))return Stop(b,"no order");
                Thread.Sleep(6000);
                if(b.Client.At("W+card").Length!=1)return Stop(b,"ordered again");
                long at=b.Client.Now;
                b.Client.Next.Enqueue(()=>b.Client.Ordered=false);
                if(!b.Until(()=>b.Client.At("W+card").Length>1,9000))return Stop(b,"not given anew");
                Console.WriteLine("  lost → given anew "+(b.Client.At("W+card")[1]-at)+" ms");
                Thread.Sleep(6000);
                return Stop(b,b.Client.At("W+card").Length==2?null:"given a third time");
            }
        }
    }
}
