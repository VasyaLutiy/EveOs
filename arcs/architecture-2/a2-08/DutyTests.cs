using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // The standing ambush (#156): the watcher of the screen, the tool of the pilot
    // and the real flight together on the simulator. No model and no game.
    static partial class AmbushTests
    {
        // What the watcher itself has written to the pilot, by bench.
        static readonly List<string> letters=new List<string>();
        static PilotBench Post(string text=null,string passport=null,bool set=true,int seconds=60,bool watch=true){
            var b=new PilotBench(record,text??Trap(),passport??ship,true,crops,null);
            b.Client.CaptureMs=60;
            lock(letters)letters.Clear();
            string id=Guid.NewGuid().ToString();
            if(watch)b.Server.BenchWatch(b.Client.Peek,t=>{lock(letters)letters.Add(t);},new Map{{"threadId",id},{"x-codex-turn-metadata",new Map{{"thread_source","user"},{"thread_id",id}}}});
            if(set){
                var r=b.Fight("duty","requestId","one","blueprint","group","durationSec",seconds);
                if((string)r.Get("state")!="accepted")throw new Exception(Json.Encode(r));
            }
            return b;
        }
        static Map Duty(PilotBench b){return b.Status().Get("duty") as Map??new Map();}
        static bool Duty(PilotBench b,string state,int ms){return b.Until(()=>(string)Duty(b).Get("state")==state,ms);}
        static bool Ready(PilotBench b){return b.Until(()=>{var d=Duty(b);return (string)d.Get("state")=="watching" && (string)d.Get("code")=="nobody";},9000);}
        static string[] Heard(PilotBench b,string part){lock(b.Told)return b.Told.Where(t=>t.Contains(part)).ToArray();}
        const string Took="взял корабль",Gave="вернул корабль";
        static bool Takes(PilotBench b,int n,int ms){return b.Until(()=>Heard(b,Took).Length>=n,ms);}
        static bool Gives(PilotBench b,int n,int ms){return b.Until(()=>Heard(b,Gave).Length>=n,ms);}
        static string Over(PilotBench b,string bad=null){
            if(bad!=null)lock(b.Told)Console.WriteLine("  "+b.Client.Sent+"\r\n  "+Json.Encode(b.Status())+"\r\n  told "+String.Join("\r\n       ",b.Told)+"\r\n  letters "+String.Join("\r\n       ",letters));
            b.Fight("stop");
            if(!b.Until(()=>(string)Duty(b).Get("state")=="off" && !b.Server.ReflexFlies(),5000))return bad??"never off";
            return bad??b.Quiet();
        }
        static Map Click(PilotBench b,int waitMs,string id,int x=700,int y=300){
            var shot=b.Call("screenshot",new Map());
            if(!shot.ContainsKey("frameId"))return shot;
            return b.Call("click",new Map{{"kind","left"},{"sessionId",shot["sessionId"]},{"sourceFrameId",shot["frameId"]},{"operationId",id},{"x",x},{"y",y},{"moveAway",false},{"waitAfterMs",waitMs},
                {"regions",new object[]{new Map{{"name","Spot"},{"x",x-20},{"y",y-20},{"width",40},{"height",40}}}}});
        }

        // Reflex_waiting: the reflex has the ship and has not begun, not even a picture.
        static bool Refused(Map reply){return new[]{"reflex_flying","reflex_waiting","reflex_took_the_ship"}.Contains(reply.Get("reason") as string);}

        // Only the decision, a look every 500 ms. A letter for each pilot on the table:
        // i in warp towards us, l slow and near, f slow and far, blue: any other colour.
        static string Whom(){
            var red=AttackProfile.Current.Colours[0];
            Func<int,double[]> name=n=>Enumerable.Range(0,72*13).Select(i=>(double)(i*(n==0?37:n==1?61:83)%101)).ToArray();
            Func<int,char,PilotRow> row=(who,how)=>new PilotRow{Colour=red,Enemy=true,Name=name(who),SpeedAtLeast=how=='i'?653000:(int?)null,Closer=how=='i'?true:(bool?)null,
                Contact=new OverviewContact{Row=224+19*who,Hostile=true,Distance=how=='i'?(int?)null:how=='f'?26000:9000,Velocity=how=='i'?(int?)null:0}};
            Func<string,string,int,string,string> check=(what,script,most,expect)=>{
                var rule=new DutyRule(Blueprint.Parse(Trap(null,20000,most)),AttackProfile.Current);
                var tracks=new PilotTracks();
                long at=0;
                string got="";
                foreach(string look in script.Split(' ')){
                    if(look=="set"){rule=new DutyRule(Blueprint.Parse(Trap(null,20000,most)),AttackProfile.Current);continue;}
                    if(look=="back"){rule.Back(new DutyArrival[0],false);continue;}
                    bool away=look.EndsWith("!");
                    string all=look.TrimEnd('!');
                    var rows=all=="?"?null:all.Select((c,i)=>new{c,i}).Where(x=>x.c!='.').Select(x=>row(x.i,x.c)).ToArray();
                    tracks.Observe(rows,at+=500);
                    string why=rule.Look(rows,tracks,at,away);
                    if(why!=null)rule.Take();
                    got+=(got==""?"":" ")+(why??rule.Waits);
                }
                Console.WriteLine("  "+what+": "+got);
                return got==expect?null:what+", expected "+expect;
            };
            return check("he stands there","l l l",2,"nobody nobody nobody")
                ??check("he comes, once","i i i l l",2,"nobody inbound nobody nobody nobody")
                ??check("the own ship is in warp","i! i! i! i",2,"own_warp own_warp own_warp inbound")
                ??check("lands far, comes near","i! i! i! f f l",2,"own_warp own_warp own_warp nobody nobody came_near")
                ??check("set when he has just landed","i i l set l l",2,"nobody inbound nobody nobody nobody")
                ??check("the same, far away, then near","i! i! f! set f l i i l",2,"own_warp own_warp own_warp nobody nobody nobody inbound nobody")
                ??check("set when he is on his way","i! i! set i l",2,"own_warp own_warp inbound nobody")
                ??check("one too many","li li l.",1,"more_enemies more_enemies more_enemies")
                ??check("nobody is read","i ? i i",2,"nobody table_unread inbound nobody")
                ??check("the next one after the first","i i l back l li li",2,"nobody inbound nobody nobody nobody inbound")
                ??check("two for a blueprint of two","li li",2,"nobody inbound");
        }
        // Somebody stands nearer, another one arrives. Only that one is locked.
        static string Bystander(){
            using(var b=Post(Trap(null,20000,3))){
                b.Client.Stands(ShowClient.Red,6000);
                if(!Ready(b))return Over(b,"never watches");
                b.Client.Comes(ShowClient.Orange,100,9000);
                if(!Takes(b,1,4000))return Over(b,"not taken");
                if(!b.Until(()=>Clicks(b)>0,6000))return Over(b,"no click");
                Thread.Sleep(3000);
                Console.WriteLine("  "+b.Client.Sent);
                return Over(b,b.Client.At("Ctrl+pilot 0").Length==0?null:"the one who stood there was locked");
            }
        }
        // He comes, is fought, leaves. The ship is the pilot's before and after.
        static string Posted(){
            using(var b=Post()){
                if(!Ready(b))return Over(b,"never watches");
                Console.WriteLine("  "+Json.Encode(b.Status()));
                var own=Click(b,0,"c1");
                if((string)own.Get("status")!="captured")return Over(b,"the pilot has no hands on duty "+Json.Encode(own));
                if(b.Sent!=0)return Over(b,"the duty holds the input");
                Thread.Sleep(6000);
                var f=b.Client.Comes(ShowClient.Red,100);
                if(!Takes(b,1,4000))return Over(b,"not taken");
                long took=b.Client.Now,landed=f.Comes+2000;
                if(!Refused(Click(b,0,"c2")))return Over(b,"the pilot steers too");
                if(!b.Until(()=>b.Client.At("Alt+F2").Length>0 && b.Client.At("Alt+F4").Length>0,30000))return Over(b,"no tackle");
                long click=b.Client.At("Ctrl+pilot 0").FirstOrDefault();
                Console.WriteLine("  appears → taken "+(took-f.Comes)+" ms, out of warp → click "+(click-landed)+" ms");
                if(click<landed || click-landed>1500)return Over(b,"when he is clicked");
                b.Client.Leave(f);
                if(!Gives(b,1,15000))return Over(b,"never given back");
                if(!b.Until(()=>(string)b.Status()["state"]=="on_duty",3000) || !Ready(b))return Over(b,"not on duty again");
                Console.WriteLine("  "+String.Join("\r\n  ",b.Told)+"\r\n  "+Json.Encode(Duty(b)));
                lock(letters)if(letters.Any(t=>!b.Told.Any(t.EndsWith)))return Over(b,"two messages for one event: "+String.Join(" | ",letters));
                if(b.Told.Count!=3)return Over(b,"messages");
                b.Freed();
                own=Click(b,0,"c3");
                if((string)own.Get("status")!="captured")return Over(b,"the pilot has no hands after it "+Json.Encode(own));
                b.Client.Comes(ShowClient.Orange,100);
                return Over(b,Takes(b,2,5000) && b.Until(()=>b.Client.At("Ctrl+pilot 1").Length==1,5000)?null:"the second one");
            }
        }
        // #192. Compare notifications to the simulator's log after the ship is
        // back. Asking for status in the callback itself could delay the loop.
        static string Briefs(){
            using(var b=Post(Dogged(),Armed())){
                b.Client.Rockets=true;
                if(!Ready(b))return Over(b,"never watches");
                var foe=b.Client.Comes(ShowClient.Red,100,8896);
                if(!Takes(b,1,4000) || !b.Until(()=>Shots(b).Length>0,20000))return Over(b,"no fire");
                b.Client.Empty=true;
                if(!b.Until(()=>Faint(b)>0,6000))return Over(b,"no warning");
                if(!b.Until(()=>b.Client.At("Alt+F2").Length>0 && b.Client.At("Alt+F4").Length>0,20000))return Over(b,"no tackle");
                b.Client.Leave(foe);
                if(!Gives(b,1,15000) || !Ready(b))return Over(b,"no return");
                var told=Heard(b,"");
                Console.WriteLine("  "+b.Client.Sent+"\r\n  "+String.Join("\r\n  ",told));
                if(told.Length!=4 || !told[0].Contains(Took) || !told[1].Contains("карточка активна") ||
                    !told[2].Contains("Щит") || !told[3].Contains(Gave) || !told[3].Contains("Последний кадр боя") ||
                    !told[3].Contains("Дежурство продолжается") || !told[2].Contains("op=stop"))return Over(b,"events or ownership");
                if(Clicks(b)!=1 || Shots(b).Length!=1 || b.Client.At("Alt+F2").Length!=1 || b.Client.At("Alt+F4").Length!=1 ||
                    b.Client.At(b.Order).Length!=1)return Over(b,"unexpected input");
                var log=Log(b);
                var frames=log.Where(x=>Equals(x["type"],"frame")).ToArray();
                if(log.Count(x=>Equals(x["type"],"shield"))!=1 || log.Count(x=>Equals(x.Get("step"),"active"))!=1)return Over(b,"event count");
                foreach(string line in told.Skip(1)){
                    var frame=frames.SingleOrDefault(x=>line.Contains("capturedUtc="+x["utc"]+" "));
                    if(frame==null)return Over(b,"no such frame");
                    var view=frame["view"].AsMap();
                    var signals=view["signals"].AsMap();
                    var closing=Equals(view["distanceFrom"],"overview")?signals.Get(Blueprint.Closing.Name):null;
                    if(!line.Contains("blueprint=group target="+(view["target"]??"?")+" distanceM="+(signals.Get(Blueprint.Distance.Name)??"?")+
                        " closingMps="+(closing??"?")+" "))return Over(b,"wrong target, range or closing speed");
                    foreach(Blueprint.Module m in Enum.GetValues(typeof(Blueprint.Module))){
                        var value=signals.Get(Blueprint.Active(m).Name);
                        if(!line.Contains(Blueprint.Code(m)+":"+(value==null?"unread":Convert.ToDouble(value)==1?"on":"off")))return Over(b,"module "+m);
                    }
                    if(line==told[1] && (view["target"]==null || frame!=frames.First(x=>x["view"].AsMap()["target"]!=null)))return Over(b,"wrong active frame");
                    if(line==told[2] && (!line.Contains("shieldMaxPct="+Blueprint.Shield.Floor+" ") ||
                        frame!=frames.Where(x=>((object[])x["view"].AsMap()["atMost"]).Contains(Blueprint.Shield.Name)).ElementAt(1)))return Over(b,"wrong warning frame");
                    if(line==told[3] && frame!=frames.Last())return Over(b,"wrong last frame");
                }
                b.Client.Empty=false;
                b.Client.Comes(ShowClient.Orange,100);
                if(!Takes(b,2,5000))return Over(b,"no second take");
                var takes=Heard(b,Took);
                foreach(string take in takes)
                    if(!take.Contains("Наблюдение capturedUtc=") || take.Contains("capturedUtc=?") || !take.Contains("blueprint=group target=? ") ||
                        !take.Contains("op=stop") || take.Contains("shield") || take.Contains("modules=") || take.Contains("order="))return Over(b,"stale take");
                return Over(b,takes.Length==2 && takes[0].Contains("(красный)") && takes[1].Contains("(оранжевый)")?null:"wrong arrivals");
            }
        }
        static string Nobody(){
            using(var b=Post(Trap(null,20000,5))){
                b.Client.Stands(ShowClient.Red,9000);
                b.Client.Npc(8000);
                if(!Ready(b))return Over(b,"never watches");
                foreach(var c in new[]{ShowClient.Blue,ShowClient.Grey,ShowClient.Violet}){b.Client.Comes(c,100,9000);Thread.Sleep(3500);}
                Thread.Sleep(2000);
                Console.WriteLine("  letters: "+String.Join(" | ",letters));
                return Over(b,Heard(b,Took).Length==0 && b.Client.Sent==""?null:"taken");
            }
        }
        // The ship circles something by the pilot's order. The duty lets it, whoever is
        // not to be fought comes and goes. The fight breaks the orbit, nobody restores it.
        static string Circles(){
            using(var b=Post(null,null,false)){
                b.Client.Around="W";
                b.Client.Npc(8000);
                var r=b.Fight("duty","requestId","one","blueprint","group","durationSec",60);
                if((string)r.Get("state")!="accepted")return Json.Encode(r);
                if(!Ready(b))return Over(b,"never watches");
                var mouse=b.Client.Panel.Cursor;
                b.Client.Comes(ShowClient.Blue,100,9000);
                Thread.Sleep(10000);
                if(b.Client.Around!="W" || b.Sent!=0 || b.Client.Sent!="" || b.Client.Panel.Cursor!=mouse || Heard(b,Took).Length!=0)return Over(b,"the duty has a hand on the ship");
                var f=b.Client.Comes(ShowClient.Red,100);
                if(!b.Until(()=>b.Client.Around==null,20000))return Over(b,"no order in the fight");
                Console.WriteLine("  10 s of orbit without input, then "+b.Client.Sent);
                Thread.Sleep(2000);
                b.Client.Leave(f);
                if(!Gives(b,1,15000))return Over(b,"never given back");
                string sent=b.Client.Sent;
                Thread.Sleep(4000);
                return Over(b,b.Client.Sent==sent && b.Client.Around==null?null:"an order after the fight");
            }
        }
        // One too many, before the ship is taken and after it.
        static string Crowd(bool after){
            using(var b=Post(Trap(null,20000,1))){
                if(!after)b.Client.Stands(ShowClient.Orange,15000);
                if(!Ready(b))return Over(b,"never watches");
                if(!after){
                    b.Client.Comes(ShowClient.Red,100,9000);
                    if(!b.Until(()=>(string)Duty(b).Get("code")=="more_enemies",4000))return Over(b,"the reason");
                    Thread.Sleep(4000);
                    if(Heard(b,Took).Length!=0)return Over(b,"taken in a crowd");
                    b.Client.Leave(b.Client.Pilots[0]);
                    return Over(b,Takes(b,1,6000) && b.Until(()=>b.Client.At("Ctrl+pilot 1").Length==1,5000)?null:"not taken when the other left");
                }
                b.Client.LockMs=60000;
                b.Client.Comes(ShowClient.Red,100,9000);
                if(!b.Until(()=>Clicks(b)==1,9000))return Over(b,"no click");
                long at=b.Client.Now;
                b.Client.Stands(ShowClient.Orange,12000);
                if(!Gives(b,1,3000))return Over(b,"kept in a crowd");
                Console.WriteLine("  given back after "+(b.Client.Now-at)+" ms: "+Heard(b,Gave)[0]);
                Thread.Sleep(3000);
                return Over(b,Clicks(b)==1 && Heard(b,Took).Length==1 && Heard(b,Gave)[0].Contains("врагов в Overview больше") && Heard(b,Gave)[0].Contains("Захват уже нажат")?null:"afterwards");
            }
        }
        // Lands out of reach, then comes near.
        static string Lands(){
            using(var b=Post(Trap(null,10000))){
                if(!Ready(b))return Over(b,"never watches");
                var f=b.Client.Comes(ShowClient.Red,100,16000);
                if(!Takes(b,1,4000))return Over(b,"not taken");
                if(!Gives(b,1,5000))return Over(b,"kept for nobody");
                Console.WriteLine("  landed → given back "+(b.Client.Now-f.Comes-2000)+" ms: "+Heard(b,Gave)[0]);
                if(!Heard(b,Gave)[0].Contains("дальше"))return Over(b,"the reason");
                Thread.Sleep(3000);
                if(Heard(b,Took).Length!=1 || b.Client.Sent!="")return Over(b,"taken again for the same");
                f.RangeM=8000;
                return Over(b,Takes(b,2,4000) && b.Until(()=>Clicks(b)==1,5000)?null:"not taken when he came near");
            }
        }
        static string Passes(){
            using(var b=Post()){
                if(!Ready(b))return Over(b,"never watches");
                var f=b.Client.Comes(ShowClient.Red,100);
                if(!Takes(b,1,4000))return Over(b,"not taken");
                b.Client.Leave(f);
                if(!Gives(b,1,6000))return Over(b,"kept for nobody");
                Console.WriteLine("  gone → given back "+(b.Client.Now-f.Goes)+" ms: "+Heard(b,Gave)[0]);
                return Over(b,b.Client.Sent=="" && Heard(b,Gave)[0].Contains("Все модули из правил чертежа выключены.")?null:"pressed or wrong modules");
            }
        }
        static string Refuses(){
            using(var b=Post()){
                if(!Ready(b))return Over(b,"never watches");
                b.Client.Comes(ShowClient.Red,100).Refuses=true;
                if(!Gives(b,1,45000))return Over(b,"kept for nobody");
                Console.WriteLine("  "+Heard(b,Gave)[0]);
                // Within his protection the click is repeated (#160), afterwards never.
                int clicks=Clicks(b);
                Console.WriteLine("  clicks "+clicks);
                Thread.Sleep(6000);
                return Over(b,Clicks(b)==clicks && clicks<=1+Ambush.Repeats+1 && Heard(b,Took).Length==1 && b.Told.Count==2?null:"again");
            }
        }
        // A click of the pilot is under way, or only its waiting. Another call of hers waits
        // behind it and may not work once the reflex has the ship, nor after the fight.
        static string Running(){
            using(var b=Post()){
                if(!Ready(b))return Over(b,"never watches");
                Thread.Sleep(5000);
                Map reply=null,second=null;
                long done=0,down=0;
                b.Client.Pressed=what=>{if(what=="+nothing")down=b.Client.Now;};
                var f=b.Client.Comes(ShowClient.Red,900);
                var call=Task.Run(()=>{reply=Click(b,3000,"c1");done=b.Client.Now;});
                if(!b.Until(()=>down>0,3000))return Over(b,"no click of the pilot");
                var behind=Task.Run(()=>{second=b.Call("hover",new Map{{"sessionId","late"},{"x",760},{"y",300}});});
                if(!Takes(b,1,6000))return Over(b,"not taken");
                long took=b.Client.Now;
                if(!call.Wait(2500))return Over(b,"the waiting is not cut");
                if(!behind.Wait(2500))return Over(b,"the call behind it still waits");
                Console.WriteLine("  the call behind it: "+second.Get("reason"));
                if((string)second.Get("reason")!="reflex_took_the_ship")return Over(b,"the call behind it "+Json.Encode(second));
                Console.WriteLine("  pressed "+down+", taken "+took+", reply "+done+": "+reply.Get("status")+" "+reply.Get("waitCut"));
                if(down==0 || down>took)return Over(b,"the click was not under way");
                if((string)reply.Get("status")!="captured" || (string)reply.Get("waitCut")!="reflex_took_the_ship")return Over(b,"the reply "+Json.Encode(reply));
                if(!b.Until(()=>Clicks(b)==1,6000))return Over(b,"no click of the reflex");
                Console.WriteLine("  out of warp → click "+(b.Client.At("Ctrl+pilot 0")[0]-f.Comes-2000)+" ms");
                return Over(b,b.Client.At("+nothing").Length==1?null:"the click was repeated");
            }
        }
        // The pilot has pressed the scrambler and its icon answers late. The proof is cut,
        // and the reflex may not press the same key over it: a second key switches a
        // working module off. near: somebody is within reach and the first key works.
        static string Halfway(bool near){
            using(var b=Post()){
                if(near)b.Client.Npc(6000);
                if(!Ready(b))return Over(b,"never watches");
                Thread.Sleep(5000);
                b.Client.LagMs=3700;b.Client.LockMs=200;
                Map reply=null;
                var shot=b.Call("screenshot",new Map());
                b.Client.Comes(ShowClient.Red,700,7000);
                var call=Task.Run(()=>reply=b.Call("press_key",new Map{{"sessionId",shot["sessionId"]},{"sourceFrameId",shot["frameId"]},{"operationId","m1"},{"module","scrambler"},{"desired","active"},{"uiReady",true}}));
                if(!Takes(b,1,6000))return Over(b,"not taken");
                if(!call.Wait(2500))return Over(b,"the proof is not cut");
                Console.WriteLine("  "+Json.Encode(reply));
                if(b.Client.At("Alt+F2").Length!=1 || (string)reply.Get("status")!="unconfirmed")return Over(b,"not the case of this test");
                var session=(Session)typeof(Server).GetField("session",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(b.Server);
                if(!session.Presses.Blocks("middle-2"))return Over(b,"the key is free");
                if(!b.Until(()=>b.Client.At("Alt+F4").Length>0,30000))return Over(b,"no fight");
                Func<string> shown=()=>(string)b.Status()["modules"].AsMap().Get("scrambler");
                bool on=b.Until(()=>shown()=="on",15000);
                Thread.Sleep(4000);
                on&=shown()=="on";
                var keys=b.Client.At("Alt+F2");
                Console.WriteLine("  "+b.Client.Sent+", keys "+String.Join(" ",keys.Select(k=>k-keys[0]+" ms")));
                if(!on)return Over(b,"the scrambler is off at the end");
                if(near)return Over(b,keys.Length==1?null:"a second key over a working module");
                // With nobody within 9 km the first key does nothing, in the game as here.
                // This case used to ask for one key in all. Then the scrambler would stay
                // off for the whole fight. A second one is right after the time of #165,
                // and only when the slot was seen at rest after the first.
                if(keys.Length!=2)return Over(b,"keys "+keys.Length);
                if(keys[1]-keys[0]<ModuleConfirmation.OnMs)return Over(b,"a second key too early");
                var start=DateTime.UtcNow.AddMilliseconds(-b.Client.Now);
                var seen=Log(b).Where(x=>(string)x["type"]=="frame").Select(x=>new{
                        At=(DateTime.Parse((string)x["utc"],null,System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime()-start).TotalMilliseconds,
                        On=x["view"].AsMap()["signals"].AsMap().Get("scrambler_active")})
                    .Where(x=>x.On!=null && x.At>keys[0] && x.At<keys[1]).ToArray();
                Console.WriteLine("  between the keys "+String.Join(" ",seen.Select(x=>(int)(x.At-keys[0])+":"+x.On)));
                return Over(b,seen.Length>0 && seen.All(x=>Convert.ToDouble(x.On)==0)?null:"a second key without a look at the slot");
            }
        }
        // Calls that come while the reflex takes the ship. None may work later.
        static string During(){
            using(var b=Post()){
                if(!Ready(b))return Over(b,"never watches");
                Thread.Sleep(5000);
                var reasons=new List<string>();
                var f=b.Client.Comes(ShowClient.Red,100);
                int n=0;
                long ended=0;
                while(!Takes(b,1,0) && b.Client.Now-f.Comes<5000){reasons.Add("before "+Click(b,0,"a"+ ++n).Get("status"));if(!Takes(b,1,0))ended=b.Client.Now;}
                long took=b.Client.Now;
                for(int i=0;i<6;i++)reasons.Add("after "+Click(b,0,"b"+i).Get("reason"));
                Console.WriteLine("  "+String.Join(", ",reasons));
                if(b.Until(()=>Clicks(b)>0,6000))Console.WriteLine("  out of warp → click "+(b.Client.At("Ctrl+pilot 0")[0]-f.Comes-2000)+" ms, last call of the pilot ended "+(took-ended)+" ms before the take");
                if(b.Client.At("+nothing").Any(t=>t>took))return Over(b,"clicked beside the reflex");
                if(reasons.Any(r=>r.StartsWith("after") && r.Length<8))return Over(b,"the refusal");
                return Over(b,b.Until(()=>b.Client.At("Alt+F4").Length>0,30000) && b.Client.At("+nothing").All(t=>t<took)?null:"no fight");
            }
        }
        // The operator has the mouse when he comes, or takes it right after the take.
        static string Hands(bool after){
            using(var b=Post()){
                if(!Ready(b))return Over(b,"never watches");
                b.Client.LockMs=1500;
                if(!after)b.Client.Panel.Hand(1100,420);
                long hand=b.Client.Now;
                var f=b.Client.Comes(ShowClient.Red,100,9000);
                if(after){
                    if(!Takes(b,1,4000))return Over(b,"not taken");
                    Thread.Sleep(300);
                    hand=b.Client.Now;
                    b.Client.Panel.Hand(1100,420);
                    if(!Gives(b,1,2000))return Over(b,"kept under the hand");
                    Console.WriteLine("  "+Heard(b,Gave)[0]);
                    if(b.Client.Sent!="" || (string)b.Call("screenshot",new Map()).Get("status")!="observed")return Over(b,"the pilot has nothing");
                }
                if(!Duty(b,"paused",1500))return Over(b,"no pause");
                int n=after?2:1;
                if(!Takes(b,n,9000))return Over(b,"never goes on by itself");
                long rest=b.Client.Now-hand;
                Console.WriteLine("  taken "+rest+" ms after the hand");
                if(rest<4900)return Over(b,"under the hand");
                return Over(b,b.Until(()=>Clicks(b)==1,5000)?null:"no click");
            }
        }
        // The operator takes it in the fight: the pilot has to ask for the input again.
        static string Fought(){
            using(var b=Post()){
                if(!Ready(b))return Over(b,"never watches");
                b.Client.Comes(ShowClient.Red,100);
                if(!b.Until(()=>b.Client.At("Alt+F4").Length>0,30000))return Over(b,"no fight");
                b.Client.Panel.Hand(1100,420);
                if(!Gives(b,1,2000))return Over(b,"kept under the hand");
                Thread.Sleep(7000);
                Console.WriteLine("  "+Heard(b,Gave)[0]+"\r\n  "+Json.Encode(Duty(b)));
                if((string)Duty(b)["state"]!="paused" || (string)Duty(b)["code"]!="focus_paused")return Over(b,"goes on without the pilot");
                foreach(string t in new[]{Heard(b,Gave)[0],(string)Duty(b)["detail"]})if(!t.Contains("focus_game") || t.Contains("сам.") || t.Contains("Дежурство продолжается"))return Over(b,"the words of the pause");
                b.Freed();
                Console.WriteLine("  "+Json.Encode(b.Call("focus_game",new Map())));
                return Over(b,b.Until(()=>(string)Duty(b)["state"]=="watching",7000)?null:"never goes on");
            }
        }
        // The pilot herself has moved the mouse right before he comes.
        static string Own(){
            using(var b=Post()){
                if(!Ready(b))return Over(b,"never watches");
                Thread.Sleep(5500);
                var f=b.Client.Comes(ShowClient.Red,700);
                for(int i=0;b.Client.Now<f.Comes;i++)if((string)Click(b,0,"o"+i,700+30*(i%2)).Get("status")!="captured")return Over(b,"her click");
                if(!Takes(b,1,1500))return Over(b,"her own move holds it back");
                Console.WriteLine("  taken "+(b.Client.Now-f.Comes)+" ms after he appears");
                if(!b.Until(()=>Clicks(b)==1,5000))return Over(b,"no click");
                Console.WriteLine("  out of warp → click "+(b.Client.At("Ctrl+pilot 0")[0]-f.Comes-2000)+" ms");
                return Over(b);
            }
        }
        // Another program of EveOS holds the input when the reflex takes the ship: the
        // channel cannot be opened at all, or the order gets no input.
        static string Busy(bool shut){
            using(var b=Post()){
                if(!Ready(b))return Over(b,"never watches");
                Func<InputAuthority> open=b.Server.BenchOwner;
                if(shut)b.Server.BenchOwner=()=>{throw new IOException("input_host_busy");};
                else b.Server.BenchGrant=o=>{throw new InvalidOperationException("input_host_busy");};
                b.Client.Comes(ShowClient.Red,100);
                if(!Takes(b,1,4000) || !Gives(b,1,4000))return Over(b,"never told");
                bool off=Duty(b,"off",1000);
                string told=Heard(b,Gave)[0];
                Console.WriteLine("  "+told+"\r\n  "+Json.Encode(Duty(b)));
                b.Server.BenchOwner=open;
                if(!off)return Over(b,"it says "+Duty(b)["state"]+" and cannot take the ship");
                b.Client.Comes(ShowClient.Orange,100);
                Thread.Sleep(3000);
                return Over(b,told.Contains("ввод занят") && told.Contains("Дежурство снято") && !told.Contains("продолжается") &&
                    Heard(b,Took).Length==1 && b.Told.Count==2 && b.Client.Sent==""?null:"the message");
            }
        }
        // The window changes its size, under the click of the reflex or of the pilot. Her session needs a restart
        // after that, the duty may not say it goes on.
        static string Shaded(bool fight){
            using(var b=Post()){
                if(!Ready(b))return Over(b,"never watches");
                if(fight){
                    b.Client.Panel.OnVerify=()=>{if(b.Server.ReflexFlies())throw new InvalidOperationException("geometry_changed");};
                    b.Client.Comes(ShowClient.Red,100);
                }else{
                    b.Client.Panel.OnVerify=()=>{throw new InvalidOperationException("focus_or_geometry_changed");};
                    Console.WriteLine("  "+Click(b,0,"c1").Get("reason"));
                    if(b.Until(()=>(string)Duty(b)["code"]=="focus_paused",200))return Over(b,"not the case of this test");
                }
                string part=fight?Gave:"снято";
                if(!b.Until(()=>Heard(b,part).Length>0,9000))return Over(b,"never told");
                Thread.Sleep(1500);
                b.Client.Panel.OnVerify=null;
                string told=Heard(b,part)[0];
                Console.WriteLine("  "+told+"\r\n  "+Json.Encode(Duty(b)));
                if((string)Duty(b)["state"]!="off" || (string)Duty(b)["code"]!="control_lost")return Over(b,"it says "+Duty(b)["state"]+" after a loss for good");
                return Over(b,told.Contains("Дежурство снято") && told.Contains("перезапуск") && !told.Contains("продолжается") && Clicks(b)==0 && b.Told.Count==(fight?2:1)?null:"the message");
            }
        }
        // Another window lies over the row when the click of the reflex goes out (#173).
        // Nothing is clicked, the pilot has a pause and no restart, and once the window
        // is gone and she has the input back the duty takes the ship again. A focus_game
        // while it is still there changes nothing and names the window.
        static string Covers(){
            using(var b=Post()){
                if(!Ready(b))return Over(b,"never watches");
                b.Client.Panel.OnVerify=()=>{if(b.Server.ReflexFlies())throw new PointerFault(null,"point_obstructed","destination");};
                b.Client.Comes(ShowClient.Red,100);
                if(!Gives(b,1,9000))return Over(b,"never told");
                Thread.Sleep(1500);
                b.Client.Panel.OnVerify=()=>{throw new PointerFault(null,"point_obstructed","verify");};
                string told=Heard(b,Gave)[0];
                Console.WriteLine("  "+told+"\r\n  "+Json.Encode(Duty(b)));
                if(!told.Contains("другим окном") || !told.Contains("focus_game") || told.Contains("перезапуск") || told.Contains("снято"))return Over(b,"the message");
                if((string)Duty(b)["state"]!="paused" || (string)Duty(b)["code"]!="focus_paused" || Clicks(b)!=0 || b.Told.Count!=2)return Over(b,"no pause");
                b.Freed();
                var no=b.Call("focus_game",new Map());
                Console.WriteLine("  "+Json.Encode(no));
                if((string)no.Get("reason")!="point_obstructed" || !Convert.ToString(no.Get("recovery")).Contains("Another window"))return Over(b,"focus_game does not name the window");
                var w=b.Call("get_window",new Map());
                if(!Equals(w.Get("focusPaused"),true) || !Equals(w.Get("controlLost"),false) || (string)Duty(b)["state"]!="paused")return Over(b,"focus_game under the window: "+Json.Encode(w));
                b.Client.Panel.OnVerify=null;
                Console.WriteLine("  "+Json.Encode(b.Call("focus_game",new Map())));
                if(!b.Until(()=>(string)Duty(b)["state"]=="watching",9000))return Over(b,"never goes on");
                b.Client.Comes(ShowClient.Orange,100);
                return Over(b,!Takes(b,2,6000)?"not taken again":b.Until(()=>Clicks(b)>0,6000)?null:"no click");
            }
        }
        // It comes in the middle of a fight, over his card, when the order goes there.
        static string CoversOrder(){
            try{using(var b=Post()){
                if(!Ready(b))return Over(b,"never watches");
                bool over=false;
                BlueprintFlight.Clicking=()=>over=true;
                b.Client.Panel.OnVerify=()=>{if(over && b.Server.ReflexFlies())throw new PointerFault(null,"point_obstructed","destination");};
                b.Client.Comes(ShowClient.Red,100,9000);
                if(!Gives(b,1,20000))return Over(b,"never told");
                long at=b.Client.Now;
                Thread.Sleep(1500);
                b.Client.Panel.OnVerify=null;BlueprintFlight.Clicking=null;
                string told=Heard(b,Gave)[0];
                Console.WriteLine("  "+b.Client.Sent+"\r\n  "+told+"\r\n  "+Json.Encode(Duty(b)));
                if(!over || Clicks(b)!=1)return Over(b,"not the case of this test");
                if(b.Client.At("W+card").Length!=0 || b.Client.Log.Any(x=>x.Key>at+250))return Over(b,"pressed under the window");
                if(!told.Contains("другим окном") || !told.Contains("focus_game") || told.Contains("перезапуск"))return Over(b,"the message");
                if((string)Duty(b)["code"]!="focus_paused" || !Equals(b.Call("get_window",new Map()).Get("controlLost"),false))return Over(b,"no pause");
                b.Freed();
                b.Call("focus_game",new Map());
                if(!b.Until(()=>(string)Duty(b)["state"]=="watching",9000))return Over(b,"never goes on");
                b.Client.Comes(ShowClient.Orange,100);
                return Over(b,Takes(b,2,6000)?null:"not taken again");
            }}finally{BlueprintFlight.Clicking=null;}
        }
        // The report says that it is over a moment before the pilot has the client back.
        static Map After(PilotBench b){
            Map w=null;
            b.Until(()=>(string)(w=b.Call("get_window",new Map())).Get("reason")!="reflex_ended",2000);
            return w;
        }
        // The client itself is another one while the reflex flies by op=start: no pause.
        static string LostStart(){
            using(var b=Bench()){
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                b.Client.Panel.OnVerify=()=>{if(b.Server.ReflexFlies())throw new InvalidOperationException("geometry_changed");};
                b.Client.Stands(ShowClient.Red,15000);
                if(!b.Stopped(9000))return Stop(b,"goes on");
                b.Client.Panel.OnVerify=null;
                b.Freed();
                var w=After(b);
                var no=b.Call("focus_game",new Map());
                var r=b.Fight("start","requestId","two","blueprint","group","durationSec",60);
                Console.WriteLine("  "+Json.Encode(b.Status())+"\r\n  "+Json.Encode(no)+"\r\n  "+Json.Encode(r)+"\r\n  "+String.Join(" | ",b.Told));
                if(!Equals(w.Get("controlLost"),true) || Equals(w.Get("focusPaused"),true) || Clicks(b)!=0)return "no loss for good";
                return (string)no.Get("reason")=="control_lost" && (string)r.Get("state")!="accepted" && !b.Told.Any(t=>t.Contains("focus_game"))?null:"it goes on";
            }
        }
        static string CoversStart(){
            using(var b=Bench()){
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                b.Client.Panel.OnVerify=()=>{if(b.Server.ReflexFlies())throw new PointerFault(null,"point_obstructed","destination");};
                b.Client.Stands(ShowClient.Red,15000);
                if(!b.Stopped(9000))return Stop(b,"goes on");
                b.Client.Panel.OnVerify=null;
                var w=After(b);
                Console.WriteLine("  "+Json.Encode(b.Status())+"\r\n  "+Json.Encode(w)+"\r\n  "+String.Join(" | ",b.Told));
                if((string)b.Status()["reason"]!="point_obstructed" || Clicks(b)!=0)return "ended "+b.Status()["reason"];
                if(!b.Until(()=>Heard(b,"Засада закончена").Length==1,1000) || !Heard(b,"Засада закончена")[0].Contains("другим окном") || !Heard(b,"Засада закончена")[0].Contains("focus_game"))return "the message";
                if(!Equals(w.Get("focusPaused"),true) || Equals(w.Get("controlLost"),true))return "no pause";
                b.Freed();
                b.Call("focus_game",new Map());
                var r=b.Fight("start","requestId","two","blueprint","group","durationSec",60);
                if((string)r.Get("state")!="accepted")return "not started again "+Json.Encode(r);
                return Stop(b,b.Until(()=>Clicks(b)>0,12000)?null:"no click");
            }
        }
        static string Quit(string when){
            using(var b=Post()){
                if(when!="start" && !Ready(b))return Over(b,"never watches");
                if(when=="take" || when=="fight"){
                    b.Client.Comes(ShowClient.Red,100);
                    if(!Takes(b,1,4000))return Over(b,"not taken");
                    if(when=="fight" && !b.Until(()=>b.Client.At("Alt+F4").Length>0,30000))return Over(b,"no fight");
                }
                var r=b.Fight("stop");
                long at=b.Client.Now;
                Console.WriteLine("  "+when+": "+r["state"]+" "+Json.Encode(r["duty"]));
                if((string)r["duty"].AsMap()["state"]!="off" || !Json.Encode(r["duty"]).Contains("op=duty"))return Over(b,"the reply");
                if(!b.Until(()=>!b.Server.ReflexFlies(),4000))return "flies on";
                b.Client.Comes(ShowClient.Orange,100);
                Thread.Sleep(4000);
                if(Heard(b,Took).Length!=(when=="take" || when=="fight"?1:0) || b.Client.Log.Any(x=>x.Key>at+250))return "taken after the stop "+b.Client.Sent;
                if(b.Told.Count(t=>t.Contains(Gave))!=0)return "the pilot is told of her own stop";
                // Again with a new order.
                var again=b.Fight("duty","requestId","two","blueprint","group");
                return Over(b,(string)again.Get("state")=="accepted" && Ready(b)?null:"not set again "+Json.Encode(again));
            }
        }
        static string Unseen(){
            using(var b=Post()){
                if(!Ready(b))return Over(b,"never watches");
                b.Client.OtherTab=true;
                b.Client.Comes(ShowClient.Red,100);
                if(!Duty(b,"blind",13000))return Over(b,"never blind");
                Thread.Sleep(3000);
                Console.WriteLine("  "+String.Join(" | ",b.Told));
                if(b.Told.Count!=1 || !b.Told[0].Contains("не видит"))return Over(b,"messages");
                b.Client.OtherTab=false;
                if(!Ready(b))return Over(b,"never sees again");
                if(Heard(b,Took).Length!=0)return Over(b,"taken for one who stood there");
                b.Client.Comes(ShowClient.Orange,100);
                return Over(b,Takes(b,1,4000)?null:"not taken afterwards");
            }
        }
        // She jumps with another tab open and comes back to Targets, and there they
        // stand: a camp at the gate, or a single one. Nobody has arrived, so the ship
        // stays hers and she can leave at once.
        static string Camp(int many){
            using(var b=Post(Trap(null,20000,1))){
                if(!Ready(b))return Over(b,"never watches");
                b.Client.Bare=b.Client.OtherTab=b.Client.HudHidden=true;
                if(!Duty(b,"blind",13000))return Over(b,"never blind");
                for(int i=0;i<many;i++)b.Client.Stands(i%2==0?ShowClient.Red:ShowClient.Orange,6000+1500*i);
                Thread.Sleep(500);
                b.Client.HudHidden=false;
                lock(letters)letters.Clear();
                Func<string[]> enemies=()=>{lock(letters)return letters.Where(t=>t.Contains("В Overview враг")).ToArray();};
                long at=b.Client.Now;
                b.Client.OtherTab=false;
                long? told=null;
                var ear=Task.Run(()=>{if(b.Until(()=>enemies().Length>0,9000))told=b.Client.Now-at;});
                Thread.Sleep(100);
                var click=Click(b,0,"away");
                var shot=b.Call("screenshot",new Map());
                var key=b.Call("press_key",new Map{{"sessionId",shot["sessionId"]},{"sourceFrameId",shot["frameId"]},{"operationId","run"},{"module","mwd"},{"desired","active"},{"uiReady",true}});
                Console.WriteLine("  her click "+click.Get("status")+" "+click.Get("reason")+", her key "+key.Get("status")+" "+key.Get("reason")+", pressed "+String.Join(" ",b.Client.At("Alt+F1").Select(x=>x-at))+" ms after they are on the screen");
                if((string)click.Get("status")!="captured" || (string)key.Get("status")!="confirmed")return Over(b,"her hands are tied");
                ear.Wait();
                if(!b.Until(()=>(string)Duty(b).Get("state")=="watching",3000))return Over(b,"never sees again");
                Thread.Sleep(7000);
                string code=(string)Duty(b).Get("code");
                Console.WriteLine("  "+code+", told after "+told+" ms: "+String.Join(" | ",enemies()));
                if(enemies().Length!=1 || !enemies()[0].Contains(": "+many+" "))return Over(b,"the message about them");
                if(code!=(many>1?"more_enemies":"nobody"))return Over(b,"the reason");
                b.Client.Comes(ShowClient.Red,100,9000);
                Thread.Sleep(6000);
                Console.WriteLine("  "+b.Client.Sent+"\r\n  "+String.Join("\r\n  ",letters));
                return Over(b,Heard(b,Took).Length==0 && b.Client.Sent=="+nothing Alt+F1"?null:"taken, or a key of the reflex");
            }
        }
        // The ship is lost on duty, on the take or in the fight. Never a press on the capsule.
        static string Wrecked(int which,string when){
            if(which>=ShowClient.Capsules.Length)return "no picture of a capsule, see -Capsule";
            using(var b=Post(Dauntless())){
                if(!Ready(b))return Over(b,"never watches");
                if(when!="watching"){
                    b.Client.Comes(ShowClient.Red,100);
                    if(when=="take"?!Takes(b,1,4000):!b.Until(()=>b.Client.At("Alt+F4").Length>0,30000))return Over(b,"no "+when);
                }
                b.Client.Lose(ShowClient.Capsules[which]);
                if(!b.Until(()=>b.Client.LostAt>=0,2000))return Over(b,"no loss");
                long at=b.Client.LostAt;
                if(when=="watching")b.Client.Comes(ShowClient.Red,100,6000);
                if(!Duty(b,"off",9000))return Over(b,"on duty in a capsule");
                Console.WriteLine("  "+when+": off after "+(b.Client.Now-at)+" ms, "+String.Join(" | ",b.Told.Skip(when=="watching"?0:1)));
                b.Client.Comes(ShowClient.Orange,100,6000);
                Thread.Sleep(5000);
                if(b.Client.Log.Any(x=>x.Key>at))return "pressed on the capsule "+b.Client.Sent;
                return (string)Duty(b)["code"]=="capsule" && b.Told.Count(t=>t.Contains("Дежурство снято"))==1?b.Quiet():"the end "+Json.Encode(Duty(b));
            }
        }
        // The blueprint without its rule about the shield.
        static string Dauntless(){
            var m=Json.Parse(Trap()).AsMap();
            m["rules"]=m.Items("rules",32).Where(r=>(string)r.AsMap()["action"]!="alert").ToArray();
            return Json.Encode(m);
        }
        static string Denied(){
            using(var b=Post(null,null,false)){
                Func<string> no=()=>(string)b.Fight("duty","requestId",Guid.NewGuid().ToString("N"),"blueprint","group").Get("reason");
                b.Server.FightOpen=false;
                if(no()!="input_closed")return "outside the mode";
                b.Server.FightOpen=true;
                if((string)b.Fight("duty","requestId","x","blueprint","broken").Get("reason")!="blueprint_refused")return "a broken blueprint";
                if((string)b.Fight("status").Get("reason")!="no_run")return "status without a duty";
            }
            using(var b=Post(null,null,false,60,false))
                if((string)b.Fight("duty","requestId","y","blueprint","group").Get("reason")!="no_watch")return "without the watcher";
            var plain=Json.Parse(Trap()).AsMap();plain.Remove("ambush");
            using(var b=new PilotBench(record,Json.Encode(plain),ship,true,crops,null)){
                b.Server.BenchWatch(b.Client.Peek,t=>{},new Map());
                var r=b.Fight("duty","requestId","z","blueprint","group");
                if((string)r.Get("reason")!="no_ambush")return "without an ambush "+Json.Encode(r);
            }
            using(var b=Post()){
                var first=b.Fight("duty","requestId","one","blueprint","group","durationSec",60);
                if((string)first.Get("state")!="accepted")return "the same order "+Json.Encode(first);
                if((string)b.Fight("duty","requestId","one","blueprint","group").Get("reason")!="request_conflict")return "another order with the same id";
                return Over(b,(string)b.Fight("duty","requestId","two","blueprint","group").Get("reason")=="duty_on"?null:"two at once");
            }
        }
        // The limit is that of a fight.
        static string Limit(){
            using(var b=Post(null,null,true,15)){
                if(!Ready(b))return Over(b,"never watches");
                Thread.Sleep(9000);
                b.Client.Comes(ShowClient.Red,100);
                if(!Takes(b,1,4000))return Over(b,"the duty itself has ended");
                var t=Stopwatch.StartNew();
                if(!Gives(b,1,20000))return Over(b,"no limit");
                Console.WriteLine("  "+t.ElapsedMilliseconds+" ms, "+Heard(b,Gave)[0]);
                if(t.ElapsedMilliseconds<12000)return Over(b,"too short");
                Thread.Sleep(3000);
                return Over(b,Heard(b,Took).Length==1 && (string)Duty(b)["state"]=="watching"?null:"again for the same");
            }
        }
        // The blueprint gives the ship back at a low shield: the end of the duty too.
        static string Yields(){
            // The shield of the simulator does not fall fast enough for the 15 s of this rule.
            using(var b=Post(new System.Text.RegularExpressions.Regex("\"value\":\\s*15\\b").Replace(Trap(),"\"value\":25",1))){
                if(!Ready(b))return Over(b,"never watches");
                b.Client.Comes(ShowClient.Red,100);
                if(!b.Until(()=>b.Client.At("Alt+F4").Length>0,30000))return Over(b,"no fight");
                b.Client.Falling=true;
                if(!Duty(b,"off",30000))return Over(b,"goes on");
                Console.WriteLine("  "+Heard(b,Gave).FirstOrDefault());
                return (string)Duty(b)["code"]=="shield_low" && Heard(b,Gave)[0].Contains("Дежурство снято")?b.Quiet():"the end "+Json.Encode(Duty(b));
            }
        }
        // An order of her own beside the duty, for one who stands there.
        static string Ordered(){
            using(var b=Post()){
                b.Client.Stands(ShowClient.Red,9000);
                if(!Ready(b))return Over(b,"never watches");
                var r=b.Fight("start","requestId","fight","blueprint","group","durationSec",15);
                if((string)r.Get("state")!="accepted")return Over(b,"start "+Json.Encode(r));
                if(!b.Until(()=>Clicks(b)==1,9000))return Over(b,"no fight");
                if(!b.Until(()=>(string)b.Status()["state"]=="on_duty",20000))return Over(b,"no duty afterwards");
                return Over(b,Ready(b) && Heard(b,Took).Length==0?null:"the duty");
            }
        }
        static string Shuts(){
            using(var b=Post()){
                if(!Ready(b))return Over(b,"never watches");
                typeof(Server).GetMethod("FightStop",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Invoke(b.Server,new object[]{"eof"});
                b.Client.Comes(ShowClient.Red,100);
                Thread.Sleep(4000);
                return (string)Duty(b)["state"]=="off" && Heard(b,Took).Length==0 && b.Client.Sent==""?null:"goes on "+Json.Encode(Duty(b));
            }
        }
        // The operator writes in the chat, the pilot looks meanwhile (#179).
        static string Chat(PilotBench b){
            b.Client.Panel.Rival=()=>"another";
            b.Client.Panel.InBackground=true;
            Thread.Sleep(500);
            var no=b.Call("screenshot",new Map());
            Thread.Sleep(1000);
            var d=Duty(b);
            Console.WriteLine("  "+no.Get("reason")+" "+Json.Encode(d));
            b.Client.Panel.InBackground=false;
            if((string)no.Get("reason")!="wrong_foreground_client")return "not the case of this test";
            return (string)d["code"]=="focus_paused" || Equals(b.Call("get_window",new Map())["focusPaused"],true)?"the look has paused the session":null;
        }
        // Another window for longer than a table may stay unread. The words name it.
        // And the sound when the duty is set, once and never for a refused one (#179).
        static string Chimed(){
            using(var b=Post(null,null,false)){
                if((string)b.Fight("duty","requestId","no","blueprint","broken").Get("status")!="rejected" || b.Chimes!=0)return Over(b,"a sound for a refused duty");
                for(int i=0;i<2;i++)b.Fight("duty","requestId","one","blueprint","group","durationSec",60);
                if(!Ready(b))return Over(b,"never watches");
                if(b.Chimes!=1)return Over(b,b.Chimes+" sounds");
                b.Client.Panel.Rival=()=>"another";
                b.Client.Panel.InBackground=true;
                if(!Duty(b,"blind",16000) && !b.Until(()=>b.Told.Count>0,3000))return Over(b,"never blind");
                string text=b.Told.FirstOrDefault()??"",wait=Convert.ToString(Duty(b)["waitingFor"]);
                Console.WriteLine("  "+text+" / "+wait);
                b.Client.Panel.InBackground=false;
                if(!text.Contains("не видит пилотов: впереди не окно EVE.") || !wait.Contains("не окно EVE") || b.Told.Count!=1)return Over(b,"the words");
                return Over(b,!Ready(b)?"never sees again":b.Chimes!=1?"a sound again":null);
            }
        }
        // Back in EVE he comes, and nobody has called focus_game.
        static string Chatted(){
            using(var b=Post()){
                if(!Ready(b))return Over(b,"never watches");
                string bad=Chat(b);
                if(bad!=null)return Over(b,bad);
                long front=b.Client.Now;
                b.Client.Comes(ShowClient.Red,100,9000);
                if(!Takes(b,1,9000))return Over(b,"not taken");
                long after=b.Client.Now-front;
                Console.WriteLine("  taken "+after+" ms after EVE is in front again");
                if(after<4900)return Over(b,"too early");
                return Over(b,b.Until(()=>Clicks(b)==1,5000)?null:"no click");
            }
        }
        // Her click finds the mouse of the operator moving. The duty counts the rest
        // from that moment, or he comes under the hand.
        static string Stirs(){
            using(var b=Post()){
                if(!Ready(b))return Over(b,"never watches");
                string bad=Chat(b);
                if(bad!=null)return Over(b,bad);
                Thread.Sleep(6000);
                int polls=0;
                b.Client.Panel.TestIdleMs=0;
                b.Client.Panel.OnQuietPoll=()=>{if(++polls==20)b.Client.Panel.Nudge(-9,0);};
                var no=Click(b,0,"c1");
                long hand=b.Client.Now;
                b.Client.Panel.OnQuietPoll=null;
                Console.WriteLine("  "+Json.Encode(no));
                if((string)no["reason"]!="operator_mouse_active" || b.Client.Sent!="")return Over(b,"clicked under the hand");
                b.Client.Comes(ShowClient.Red,100,9000);
                if(!Takes(b,1,9000))return Over(b,"not taken");
                Console.WriteLine("  taken "+(b.Client.Now-hand)+" ms after the hand");
                return Over(b,b.Client.Now-hand<4900?"under the hand":b.Until(()=>Clicks(b)==1,5000)?null:"no click");
            }
        }
        // He comes while her click waits for the mouse to rest. It must not hold the ship.
        static string Rush(){
            using(var b=Post()){
                if(!Ready(b))return Over(b,"never watches");
                string bad=Chat(b);
                if(bad!=null)return Over(b,bad);
                Thread.Sleep(6000);
                b.Client.Panel.TestIdleMs=0;
                var f=b.Client.Comes(ShowClient.Red,300);
                var no=Click(b,0,"c1");
                long ended=b.Client.Now;
                Console.WriteLine("  her click ended "+(ended-f.Comes)+" ms after he appears: "+no.Get("reason"));
                if((string)no["reason"]!="reflex_took_the_ship")return Over(b,"not the case of this test");
                if(!b.Until(()=>Clicks(b)==1,6000))return Over(b,"no click");
                Console.WriteLine("  out of warp → click "+(b.Client.At("Ctrl+pilot 0")[0]-f.Comes-2000)+" ms");
                return Over(b,b.Client.At("+nothing").Length==0?null:"her click went out");
            }
        }
        // The other tabs stand in a window under Targets, and it shows the same pilot
        // (#184). One is there, so a blueprint for one takes the ship.
        static string Under(int off){
            using(var b=Post(Trap(null,20000,1))){
                b.Client.SecondAt=b.Client.OnGrid(off);
                if(!Ready(b))return Over(b,"never watches");
                b.Client.Comes(ShowClient.Red,100,9000);
                if(!Takes(b,1,4000))return Over(b,"not taken");
                if(!b.Until(()=>b.Client.At("Ctrl+pilot 0").Length==1,8000))return Over(b,"no click");
                var seen=State(b);
                if(!Equals(seen.Get("enemies"),1))return Over(b,"counted "+Json.Encode(seen));
                if(!b.Until(()=>b.Client.At("Alt+F2").Length>0,30000))return Over(b,"no fight");
                return Over(b,Clicks(b)==1?null:"clicks");
            }
        }
        // Something lies over the edge between the two windows, then it is gone.
        static string Edge(){
            using(var b=Post()){
                b.Client.SecondAt=400;
                if(!Ready(b))return Over(b,"never watches");
                b.Client.Loose=true;
                if(!Duty(b,"blind",16000) && !b.Until(()=>b.Told.Count>0,3000))return Over(b,"never blind");
                string text=b.Told.FirstOrDefault()??"";
                Console.WriteLine("  "+text+" / "+Json.Encode(Duty(b)));
                if(!text.Contains("не видно нижнего края окна Targets"))return Over(b,"the words");
                b.Client.Loose=false;
                return Over(b,Ready(b)?null:"never sees again");
            }
        }
        // She changes the tab in her window and gets the picture of it alone. The duty
        // sees the pilots all the time.
        static string OwnTabs(){
            using(var b=Post()){
                b.Client.SecondAt=360;
                if(!Ready(b))return Over(b,"never watches");
                var shot=b.Call("screenshot",new Map{{"profile","TABS"}});
                Console.WriteLine("  "+Json.Encode(shot.Get("regions"))+" "+shot.Get("imageBytes"));
                Func<Map,string> small=m=>{
                    var r=m.Items("regions",8).Single().AsMap();
                    return m.ContainsKey("tabsWindow") || (string)r["name"]!="Tabs" || (int)r["x"]!=1376 || Math.Abs((int)r["y"]-360)>2 || Math.Abs((int)r["height"]-ShowClient.SecondHigh)>4 || (int)r["width"]<540?"the picture "+Json.Encode(m):null;
                };
                string bad=small(shot);
                if(bad!=null)return Over(b,bad);
                var tab=b.Client.SecondTab;
                var r2=b.Call("click",new Map{{"kind","left"},{"sessionId",shot["sessionId"]},{"sourceFrameId",shot["frameId"]},{"operationId","t1"},{"x",tab.X+20},{"y",tab.Y+8},{"waitAfterMs",200},{"profile","TABS"}});
                if((string)r2.Get("status")!="captured" || b.Client.Tabbed!=1)return Over(b,"her click "+Json.Encode(r2));
                if((bad=small(r2))!=null)return Over(b,bad);
                for(int i=0;i<20;i++){
                    if((string)Duty(b)["state"]!="watching")return Over(b,"the duty has lost the table");
                    Thread.Sleep(200);
                }
                // No other profile for a click, and no guess when her window is not there.
                var all=b.Call("screenshot",new Map());
                var no=b.Call("click",new Map{{"kind","left"},{"sessionId",all["sessionId"]},{"sourceFrameId",all["frameId"]},{"operationId","t2"},{"x",700},{"y",300},{"profile","FULL"}});
                if((string)no.Get("reason")!="invalid_profile")return Over(b,"another profile "+Json.Encode(no));
                b.Client.SecondAt=0;
                var none=b.Call("screenshot",new Map{{"profile","TABS"}});
                Console.WriteLine("  without her window "+Json.Encode(none.Get("tabsWindow")));
                if(none.Get("tabsWindow")==null)return Over(b,"a window that is not there");
                return Over(b,b.Told.Count==0?null:"told "+b.Told[0]);
            }
        }
        // More rows than the window shows: told, and the ship is taken all the same.
        static string Longer(){
            using(var b=Post()){
                b.Client.SecondAt=400;b.Client.Bar=true;
                if(!Ready(b))return Over(b,"never watches");
                Console.WriteLine("  "+Json.Encode(Duty(b)));
                if(Duty(b).Get("list")==null)return Over(b,"the status does not tell it");
                b.Client.Comes(ShowClient.Red,100,9000);
                return Over(b,!Takes(b,1,4000)?"not taken":!b.Until(()=>Clicks(b)==1,8000)?"no click":null);
            }
        }
        // Her window slides over his row after the picture and before the button.
        static string Slides(){
            using(var b=Post()){
                b.Client.SecondAt=400;
                if(!Ready(b))return Over(b,"never watches");
                b.Client.Panel.AfterEffect=Slide(b,b.Client.Panel.AfterEffect);
                b.Client.Comes(ShowClient.Red,100,9000);
                if(!Takes(b,1,4000))return Over(b,"not taken");
                // The folder of the fight comes a moment after the ship.
                Func<bool> tried=()=>{try{return Log(b).Any(x=>(string)x["type"]=="strike");}catch(IOException){return false;}catch(InvalidOperationException){return false;}};
                if(!b.Until(tried,12000))return Over(b,"no attempt");
                var strike=Log(b).First(x=>(string)x["type"]=="strike");
                Console.WriteLine("  "+Json.Encode(strike));
                return Over(b,(string)strike.Get("refused")=="row_covered" && Equals(strike["clicked"],false) && b.Client.At("Ctrl+other window").Length==0?null:"clicked into the other window");
            }
        }
        static Action<string,int> Slide(PilotBench b,Action<string,int> then){
            return (kind,code)=>{if(kind=="key.down" && code==17)b.Client.SecondAt=225;then(kind,code);};
        }
        static void DutyRuns(Action<string,Func<string>> run){
            run("70 on duty, one fight, on duty again, the next one",Posted);
            run("71 nobody is taken for",Nobody);
            run("72 one too many before the take",()=>Crowd(false));
            run("73 one too many after the click",()=>Crowd(true));
            run("74 lands too far, comes near later",Lands);
            run("75 flies on",Passes);
            run("76 the client refuses the lock",Refuses);
            run("77 a click of the pilot is under way",Running);
            run("78 calls of the pilot during the take",During);
            run("79 the operator has the mouse",()=>Hands(false));
            run("80 the operator takes the mouse after the take",()=>Hands(true));
            run("81 the operator takes the mouse in the fight",Fought);
            run("82 the pilot has just moved the mouse herself",Own);
            int n=83;
            foreach(string when in new[]{"start","watching","take","fight"}){string w=when;run(n+++" stop at "+w,()=>Quit(w));}
            run("87 another tab is open",Unseen);
            n=88;
            foreach(int which in new[]{0,1})foreach(string when in new[]{"watching","take","fight"}){int c=which;string w=when;run(n+++" the ship is lost at "+w+", capsule "+(c+1),()=>Wrecked(c,w));}
            run("94 who may set it",Denied);
            run("95 the limit of one fight",Limit);
            run("96 the blueprint gives the ship back",Yields);
            run("97 a fight ordered beside it",Ordered);
            run("98 the server of the pilot closes",Shuts);
            run("99 a module key of the pilot is not proven yet",()=>Halfway(false));
            run("107 for whom the ship is taken",Whom);
            run("108 one stands there, another arrives",Bystander);
            run("109 the same, and the key of the pilot works",()=>Halfway(true));
            run("116 an orbit of the pilot runs on under the duty",Circles);
            run("117 a camp of seven behind the gate",()=>Camp(7));
            run("118 a single one behind the gate",()=>Camp(1));
            run("126 another program has the input channel",()=>Busy(true));
            run("127 another program has the input",()=>Busy(false));
            run("128 another size under a click of the reflex",()=>Shaded(true));
            run("129 another size under a click of the pilot",()=>Shaded(false));
            run("170 another window over the click of the reflex",Covers);
            run("171 the same in an ambush the pilot has started",CoversStart);
            run("176 another window over his card when the order goes out",CoversOrder);
            run("177 another size in an ambush the pilot has started",LostStart);
            run("175 the duty is heard once, and another window is named",Chimed);
            run("172 the chat is in front and the pilot looks, then he comes",Chatted);
            run("173 the same, and her click finds the mouse of the operator",Stirs);
            run("174 he comes while her click waits for the mouse",Rush);
            run("200 the window of her tabs under Targets, its rows on the grid of the first",()=>Under(0));
            run("201 the same between two rows",()=>Under(-9));
            run("202 the edge between the windows is covered",Edge);
            run("203 she changes the tab in her window",OwnTabs);
            run("204 the list is longer than its window",Longer);
            run("205 her window slides over his row",Slides);
            run("206 combat messages match their frames and the next take starts fresh",Briefs);
        }
    }
}
