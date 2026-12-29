using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // The next key goes out while the last module is still being proven (#165).
    static partial class AmbushTests
    {
        static readonly string[] tackle={"F1 pilot 0","Alt+F2","Alt+F4"};

        // Only the decision. Of each picture: when it was taken and what the slot
        // shows, "+" runs, "-" rests, "?" cannot be read. The key came up at 1000.
        static string Settled(){
            Func<string,bool,string,string,string> check=(what,on,script,expect)=>{
                var w=new PressWatch(on,1000);
                string got="open";
                foreach(string x in script.Split(' ')){
                    string end=w.Observe(x[0]=='?'?(bool?)null:x[0]=='+',long.Parse(x.Substring(1)));
                    if(end!=null){got=end+" "+x.Substring(1);break;}
                }
                Console.WriteLine("  "+what+": "+got);
                return got==expect?null:what+", expected "+expect;
            };
            string bad=check("it runs",true,"-1300 +1600 +1900","confirmed 1900")
                ??check("one picture is not enough",true,"-1300 +1600 -1900 -2200","open")
                ??check("two at once are one",true,"+1600 +1700","open")
                ??check("from before the key",true,"+700 +1000","open")
                ??check("unread between them",true,"+1600 ?1900 +2200","open")
                ??check("unread, then it runs",true,"?1300 ?1900 ?6000 +6300 +6600","confirmed 6600")
                ??check("at rest, but it is early",true,"-1300 -1900 -2500 -3100 -4900","open")
                ??check("at rest past the limit",true,"-1300 -1900 -4300 -5000","no_effect 5000")
                ??check("not read until the limit",true,"?1300 ?5000 -5300 -5600 -5900","no_effect 5900")
                ??check("switched off",false,"+1300 +1600 -1900 -2200 -2500","confirmed 2500")
                ??check("its cycle runs on",false,"+1300 +5000 +9000 -12000 -12600","confirmed 12600")
                ??check("does not go off",false,"+1300 +9000 +12900 +13000","no_effect 13000");
            if(bad!=null)return bad;
            var open=new OpenPresses();
            if(open.Blocks("middle-2"))return "blocks without a key";
            open.Open("middle-2","active");open.Open("middle-1","inactive");open.Open("upper-1","active");
            if(!open.Blocks("middle-2") || open.Blocks("middle-4"))return "not that slot alone";
            open.Settle("upper-1");
            if(open.Blocks("upper-1"))return "blocks a settled one";
            Thread.Sleep(PressWatch.Limit(true)+100);
            return open.Blocks("middle-2")?"blocks past the limit":open.Blocks("middle-1")?null:"a module that ends its cycle is free too early";
        }

        static Map[] Ends(PilotBench b){return Log(b).Where(x=>(string)x["type"]=="press_end").ToArray();}
        static string Told(PilotBench b){return String.Join(", ",Ends(b).Select(x=>x["module"]+" "+x["result"]+" "+x["afterMs"]));}
        // Three modules are due at once. each: what happens at the key of the first.
        static string Three(Action<PilotBench,string> each=null,int lagMs=0,int secondMs=0){
            using(var b=Gun()){
                b.Client.LagMs=lagMs;
                int times=0;
                b.Client.Pressed=what=>{if(each!=null && tackle.Contains(what) && Interlocked.Increment(ref times)==1)each(b,what);};
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                b.Client.Stands(ShowClient.Red,7000);
                if(!b.Until(()=>tackle.All(k=>b.Client.At(k).Length>0),30000))return Stop(b,"not all three");
                if(!b.Until(()=>Ends(b).Length>2,15000))return Stop(b,"not all settled: "+Told(b));
                // Longer than the pause of any rule.
                Thread.Sleep(5000);
                var at=tackle.Select(k=>b.Client.At(k)[0]).OrderBy(x=>x).ToArray();
                Console.WriteLine("  first → second "+(at[1]-at[0])+" ms, → third "+(at[2]-at[0])+" ms; "+Told(b)+"; "+b.Client.Sent);
                if(tackle.Any(k=>b.Client.At(k).Length!=1) || Shots(b).Length!=1)return Stop(b,"not each once");
                if(Ends(b).Length!=3 || Ends(b).Any(x=>(string)x["result"]!="confirmed"))return Stop(b,"not each confirmed once");
                if(Refusals(b).Contains("module_press_open"))return Stop(b,"a rule asks for it again");
                return Stop(b,secondMs>0 && at[1]-at[0]>=secondMs?"waits for the first":null);
            }
        }
        static void Later(int ms,Action what){new Thread(()=>{Thread.Sleep(ms);what();}){IsBackground=true}.Start();}
        // Another card is made active while the first key is still open: the rules begin
        // anew for that target, the module does not.
        static string Turned(){
            var m=Json.Parse(Trap()).AsMap();
            m.Remove("ambush");
            using(var b=new PilotBench(record,Json.Encode(m),ship,true,null,new[]{7000.0,6500})){
                b.Client.CaptureMs=60;b.Client.LagMs=3500;
                int times=0;
                b.Client.Pressed=what=>{if(what=="Alt+F2" && Interlocked.Increment(ref times)==1)b.Client.Choose(b.Client.Slots[1]);};
                var r=b.Fight("start","requestId","one","blueprint","group","durationSec",60);
                if((string)r.Get("state")!="accepted")return Json.Encode(r);
                if(!b.Until(()=>b.Client.At("Alt+F2").Length>0,30000))return Stop(b,"no scrambler");
                if(!b.Until(()=>Ends(b).Any(x=>(string)x["module"]=="scrambler"),30000))return Stop(b,"not settled");
                Thread.Sleep(3000);
                Console.WriteLine("  "+Told(b)+"; "+b.Client.Sent+"; refused: "+String.Join(" ",Refusals(b))+"; target "+b.Status()["target"]);
                if(!Equals(b.Status()["target"],2))return Stop(b,"no other target");
                return Stop(b,b.Client.At("Alt+F2").Length!=1?"pressed twice":Refusals(b).Contains("module_press_open")?"a rule asks for it again":null);
            }
        }
        // He leaves right after the first key, and the next one is locked while it is
        // still open. For him the rules know nothing of that key.
        static string Followed(){
            using(var b=Bench()){
                b.Client.Dead="2";b.Client.LockMs=200;
                ShowClient.Foe f=null;
                int times=0;
                b.Client.Pressed=what=>{if(what=="Alt+F2" && Interlocked.Increment(ref times)==1)b.Client.Leave(f);};
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                f=b.Client.Stands(ShowClient.Red,7000);
                b.Client.Stands(ShowClient.Orange,7500);
                if(!b.Until(()=>b.Client.At("Alt+F2").Length>1,30000))return Stop(b,"not pressed for the next one");
                var at=b.Client.At("Alt+F2");
                Console.WriteLine("  next click "+(b.Client.At("Ctrl+pilot 1").FirstOrDefault()-at[0])+" ms, next key "+(at[1]-at[0])+" ms; "+Told(b)+"; refused: "+String.Join(" ",Refusals(b)));
                if(at[1]-at[0]<PressWatch.Limit(true))return Stop(b,"a blind second press");
                return Stop(b,Refusals(b).Contains("module_press_open")?"a rule asks for it again":null);
            }
        }
        // Switched off, a drive runs to the end of its cycle. The rule that wants it off
        // has a short pause and would ask again and again.
        static string Ends(){
            var m=Json.Parse(Trap()).AsMap();
            Func<string,string,string,Map> rule=(id,when,action)=>Json.Parse("{\"id\":\""+id+"\",\"when\":["+when+"],\"hold_s\":0,\"action\":\""+action+
                "\",\"module\":\"mwd_or_ab\",\"text\":null,\"cooldown_s\":1,\"why\":\"test\"}").AsMap();
            m["rules"]=m.Items("rules",32).Where(r=>(string)r.AsMap().Get("module")!="mwd_or_ab").Concat(new object[]{
                rule("drive_on","{\"signal\":\"mwd_or_ab_active\",\"op\":\"==\",\"value\":0},{\"signal\":\"target_distance_m\",\"op\":\">=\",\"value\":12000}","module_on"),
                rule("drive_off","{\"signal\":\"mwd_or_ab_active\",\"op\":\"==\",\"value\":1},{\"signal\":\"target_distance_m\",\"op\":\"<=\",\"value\":11000}","module_off")}).ToArray();
            using(var b=Bench(Json.Encode(m))){
                string bad=Start(b);
                if(bad!=null)return bad;
                b.Client.Stands(ShowClient.Red,14000);
                if(!b.Until(()=>b.Client.At("Alt+F1").Length>1,30000))return Stop(b,"never on and off");
                if(!b.Until(()=>Ends(b).Count(x=>(string)x["module"]=="mwd_or_ab")>1,20000))return Stop(b,"never settled: "+Told(b));
                Console.WriteLine("  "+Told(b)+"; "+b.Client.Sent+"; refused: "+String.Join(" ",Refusals(b)));
                if(b.Client.At("Alt+F1").Length!=2)return Stop(b,"pressed again");
                return Stop(b,Refusals(b).Contains("module_press_open")?"a rule asks for it again":null);
            }
        }
        // One module does nothing at all.
        static string Useless(){
            using(var b=Gun()){
                b.Client.Dead="2";
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                b.Client.Stands(ShowClient.Red,7000);
                if(!b.Until(()=>b.Client.At("Alt+F2").Length>1,30000))return Stop(b,"never tried again");
                var at=b.Client.At("Alt+F2");
                Console.WriteLine("  again after "+(at[1]-at[0])+" ms; "+Told(b)+"; "+b.Client.Sent);
                if(at[1]-at[0]<PressWatch.Limit(true))return Stop(b,"a blind second press");
                if(!Ends(b).Any(x=>(string)x["module"]=="scrambler" && (string)x["result"]=="no_effect"))return Stop(b,"not noted");
                if(b.Client.At("Alt+F4").Length!=1 || Shots(b).Length!=1)return Stop(b,"the others not once");
                bool told=Json.Encode(b.Status()["events"]).Contains("не сработало");
                bad=Stop(b);
                return bad??(!told?"the pilot is not told":Report(b).Contains("на экране не видно")?null:"the report does not say it");
            }
        }
        // The flight ends right after a key, and the pilot wants the same module.
        static string Handed(bool hand){
            using(var b=Gun()){
                b.Client.Dead="2";
                int times=0;
                if(hand)b.Client.Pressed=what=>{if(what=="Alt+F2" && Interlocked.Increment(ref times)==1)Later(15,()=>b.Client.Panel.Hand(1100,420));};
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                b.Client.Stands(ShowClient.Red,7000);
                if(!b.Until(()=>b.Client.At("Alt+F2").Length>0,30000))return Stop(b,"no scrambler");
                long at=b.Client.At("Alt+F2")[0];
                if(!hand)b.Fight("stop");
                if(!b.Stopped(3000))return Stop(b,"never stops");
                if((string)b.Status()["reason"]!=(hand?"operator_mouse":"pilot_stop"))return "ends otherwise "+Json.Encode(b.Status());
                // The input of the flight that is over still hangs on the only panel of
                // the simulator. In the game the pilot has a window of their own.
                typeof(Device).GetField("dispatch",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(b.Client.Panel,null);
                int calls=0;
                Func<Map> ask=()=>{
                    if(hand)b.Until(()=>!b.Call("focus_game",new Map()).ContainsKey("reason"),2500);
                    var shot=b.Call("screenshot",new Map());
                    return b.Call("press_key",new Map{{"sessionId",shot["sessionId"]},{"sourceFrameId",shot["frameId"]},{"operationId","own-"+ ++calls},{"module","scrambler"},{"desired","active"},{"uiReady",true}});
                };
                var no=ask();
                Console.WriteLine("  "+(b.Client.Now-at)+" ms after the key: "+Json.Encode(no));
                if((string)no.Get("reason")!="module_press_open" || b.Client.At("Alt+F2").Length!=1)return "the pilot may press it";
                while(b.Client.Now-at<PressWatch.Limit(true)+300)Thread.Sleep(50);
                var yes=ask();
                Console.WriteLine("  "+(b.Client.Now-at)+" ms after the key: "+Json.Encode(yes));
                return b.Client.At("Alt+F2").Length==2?null:"the module stays shut";
            }
        }
    }
}
