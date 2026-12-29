#if !BLUEPRINT_TESTS || !AUTHORITY_TESTS || !DIRECT_GUARD_TESTS
#error Only for the offline Demo build.
#endif
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // The tool of the pilot (#129), its own dispatcher and the real loop, on the
    // simulator of the show. No model and no game.
    sealed class PilotBench : IDisposable
    {
        internal readonly ShowClient Client;
        internal readonly Server Server;
        internal int Chimes;
        // The order of its blueprint as the client sees it.
        internal readonly string Order;
        internal readonly string Root=Path.Combine(Path.GetTempPath(),"pilot-blueprint-"+Guid.NewGuid().ToString("N"));
        readonly List<InputAuthority> owners=new List<InputAuthority>();

        internal PilotBench(string record,string plan,string ship,bool open,params double[] ranges):this(record,File.ReadAllText(plan),ship,open,null,ranges){}
        // crops: the tab Targets instead of a group, see ShowClient.
        internal PilotBench(string record,string plan,string ship,bool open,string crops,double[] ranges){
            Client=new ShowClient(record,null);
            if(crops!=null)Client.Targets(crops);else Client.Group(ranges);
            // Some tests hand over a blueprint that must be refused.
            try{Order=Blueprint.Parse(plan).Maneuver==Blueprint.Order.Orbit?"W+card":"E+card";}catch(Blueprint.FormatError){}
            Directory.CreateDirectory(Path.Combine(Root,"blueprints"));
            Directory.CreateDirectory(Path.Combine(Root,"ships"));
            File.WriteAllText(Path.Combine(Root,"blueprints","group.json"),plan);
            File.WriteAllText(Path.Combine(Root,"ships","current.json"),ship.StartsWith("{")?ship:File.ReadAllText(ship));
            File.WriteAllText(Path.Combine(Root,"blueprints","broken.json"),"{}");
            int turn=0;
            Server=new Server("mouse",new Session("mouse",Client.Panel,true,RolePolicy.Keys(),true)){FightOpen=open,FightRoot=Root};
            Server.BenchOwner=()=>{
                var o=new InputAuthority(5000);
                if(o.Mode==ControlMode.Locked)o.RecoverAfterInspection();
                owners.Add(o);
                return o;
            };
            Server.BenchWake=t=>{lock(Told)Told.Add(t);};
            Server.BenchChime=()=>Interlocked.Increment(ref Chimes);
            Server.BenchGrant=o=>{
                Freed();
                return o.Grant("demo",1,"pilot","turn-"+ ++turn,Client.Panel);
            };
        }
        // The input of a flight stays on the only panel of the simulator when it is over.
        // In the game the flight has a window of its own, and the pilot another.
        internal void Freed(){typeof(Device).GetField("dispatch",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(Client.Panel,null);}
        internal static Map Text(object raw){
            return Json.Parse((string)Json.Parse(Json.Encode(raw)).AsMap().Items("content",64)[0].AsMap()["text"]).AsMap();
        }
        internal Map Fight(string op,params object[] more){
            var args=new Map{{"op",op}};
            for(int i=0;i<more.Length;i+=2)args[(string)more[i]]=more[i+1];
            var raw=Server.Fight(args);
            Server.FightDelivered(raw);
            return Text(raw);
        }
        internal Map Call(string name,Map args){return Text(Server.DirectDispatch(name,args,CancellationToken.None,null,0));}
        internal Map Status(int after=0){return Fight("status","after",after);}
        internal bool Until(Func<bool> seen,int ms){
            for(var t=Stopwatch.StartNew();t.ElapsedMilliseconds<ms;Thread.Sleep(20))if(seen())return true;
            return seen();
        }
        internal bool Stopped(int ms){return Until(()=>(string)Status()["state"]=="stopped",ms);}
        internal long Sent {get{return owners.Sum(o=>o.Effects);}}
        internal InputAuthority Owner {get{return owners.Last();}}
        // What the pilot is woken with.
        internal readonly List<string> Told=new List<string>();
        // Nothing is held and nothing more is pressed.
        internal string Quiet(){
            long before=Sent;
            Thread.Sleep(700);
            if(Sent!=before)return "input after the end";
            foreach(int code in new[]{1,2,4,16,17,18,69,81,87,112,113,114,115})if(Client.Panel.Held(code))return "still held "+code;
            return null;
        }
        internal bool Holds(long at,int ms){
            return Until(()=>new[]{Order,"Alt+F2","Alt+F4"}.All(k=>Client.At(k).Any(t=>t>at)),ms);
        }
        public void Dispose(){Server.BenchWatchOff();if(Client!=null)Client.Dispose();}
    }

    static class PilotBlueprintTests
    {
        static string record,plan,ship,keepPlan,keepShip;
        static int failed;
        static void Run(string name,Func<string> test){
            var t=Stopwatch.StartNew();
            string wrong;
            try{wrong=test();}catch(Exception e){wrong=e.ToString();}
            if(wrong!=null)failed++;
            Console.WriteLine((wrong==null?"PASS ":"FAIL ")+name+" ("+(t.ElapsedMilliseconds/1000)+" s)"+(wrong==null?"":"\r\n  "+wrong));
        }
        static PilotBench Bench(bool open=true,params double[] ranges){return new PilotBench(record,plan,ship,open,ranges.Length==0?new[]{12000.0,9000}:ranges);}

        // Just over three minutes without a break: two kills, a lull until the
        // pilot locks the third, a stretch that cannot be read, drones meanwhile.
        static string Long(){
            using(var b=Bench(true,12000,9000,14000)){
                b.Client.CaptureMs=330;
                b.Client.Slots.RemoveAt(2);
                var third=b.Client.Rows[2];
                var list=b.Fight("list").Items("blueprints",9).Select(x=>x.AsMap()).ToArray();
                if(list.Length!=2 || Equals(list[0]["ok"],true) || !Equals(list[1]["ok"],true))return "list "+Json.Encode(list);
                Console.WriteLine("  "+Json.Encode(list[1]));
                var receipt=b.Fight("start","requestId","one","blueprint","group","durationSec",190);
                if((string)receipt.Get("state")!="accepted")return Json.Encode(receipt);
                if(!b.Holds(-1,40000))return "first target not held "+b.Client.Sent+" "+Json.Encode(b.Status());
                long began=b.Client.Log[0].Key;
                var again=b.Fight("start","requestId","one","blueprint","group","durationSec",190);
                if(!Equals(again["run"],receipt["run"]))return "started twice";
                if((string)b.Fight("start","requestId","two","blueprint","group")["reason"]!="combat_busy")return "a second run beside the first";

                var launch=b.Call("drone",new Map{{"action","launch"},{"operationId","d1"}});
                if(b.Client.At("Shift+F").Length!=1)return "drones "+Json.Encode(launch);
                if(!b.Call("screenshot",new Map()).ContainsKey("frameId"))return "no screenshot";
                long before=b.Sent;
                var orbit=b.Call("shortcut",new Map{{"command","orbit"},{"x",1469},{"y",38}});
                if((string)orbit["reason"]!="reflex_flying")return "the pilot steers too "+Json.Encode(orbit);
                if(!b.Server.ReflexFlies())return "the screen watcher does not know (#133)";

                long at=b.Client.Now;
                b.Client.Kill(b.Client.Target);
                if(!b.Holds(at,40000))return "second target not held "+b.Client.Sent+" "+Json.Encode(b.Status());
                b.Client.Kill(b.Client.Target);
                if(!b.Until(()=>(string)b.Status()["state"]=="waiting_target",15000))return "no lull "+Json.Encode(b.Status());
                Console.WriteLine("  "+Json.Encode(b.Status(1000000)));
                Thread.Sleep(2000);
                before=b.Sent;
                Thread.Sleep(40000);
                if(b.Sent!=before)return "pressed in the lull "+b.Client.Sent;
                if((string)b.Status()["state"]!="waiting_target")return "the lull ended it "+Json.Encode(b.Status());

                at=b.Client.Now;
                var locked=b.Call("shortcut",new Map{{"command","lock_target"},{"x",1500},{"y",224},{"operationId","l1"}});
                if(!b.Client.Slots.Contains(third) && !b.Until(()=>b.Client.Slots.Contains(third),2000))return "no lock "+Json.Encode(locked);
                if(!b.Holds(at,40000))return "third target not held "+b.Client.Sent+" "+Json.Encode(b.Status());
                b.Client.Covered=true;
                Thread.Sleep(1500);
                before=b.Sent;
                Thread.Sleep(8000);
                if(b.Sent!=before)return "pressed blind "+b.Client.Sent;
                b.Client.Covered=false;
                if(!b.Until(()=>b.Status().Get("waitingFor")==null,5000))return "reading did not return "+Json.Encode(b.Status());

                if(!b.Stopped(200000))return "never ended "+Json.Encode(b.Status());
                if(!b.Until(()=>!b.Server.ReflexFlies(),5000))return "the screen watcher stays silent after it (#133)";
                long lasted=b.Client.Now-began;
                var end=b.Status();
                Console.WriteLine("  "+b.Client.Sent+"\r\n  "+lasted+" ms, "+Json.Encode(end));
                if((string)end["reason"]!="time_over" || lasted<183000)return "ended "+end["reason"]+" after "+lasted;
                string folder=Directory.GetDirectories(Path.Combine(b.Root,"chase")).Single();
                Console.WriteLine(File.ReadAllText(Path.Combine(folder,"report.txt")));
                var log=File.ReadAllLines(Path.Combine(folder,"decisions.jsonl")).Select(x=>Json.Parse(x).AsMap()).ToArray();
                foreach(string type in new[]{"start","target","maneuver","press","pilot_call","end"})if(!log.Any(x=>(string)x.Get("type")==type))return "no "+type+" in the log";
                if(log.Where(x=>(string)x["type"]=="press" || (string)x["type"]=="maneuver").Any(x=>x.Get("rule")==null || x.Get("target")==null))return "a press without rule or target";
                if(log.Count(x=>(string)x["type"]=="start")!=1)return "more than one start";
                return b.Quiet();
            }
        }
        // After the first order something happens, and nothing is pressed after it.
        static string Ends(string want,Action<PilotBench> happens,int within,string next){
            using(var b=Bench()){
                b.Fight("start","requestId","one","blueprint","group","durationSec",60);
                if(!b.Until(()=>b.Client.At("W+card").Length>0,30000))return "never ordered "+Json.Encode(b.Status());
                Thread.Sleep(1500);
                long at=b.Client.Now;
                happens(b);
                long took=b.Client.Now-at;
                if(!b.Stopped(5000))return "still "+Json.Encode(b.Status());
                var end=b.Status();
                Console.WriteLine("  "+took+" ms, "+Json.Encode(end));
                if((string)end["reason"]!=want)return "ended "+end["reason"];
                if(b.Client.Log.Any(x=>x.Key>at+within))return "pressed later "+b.Client.Sent;
                string bad=b.Quiet();
                if(bad!=null)return bad;
                // What the pilot meets after it.
                Thread.Sleep(200);
                if(next==null && !b.Call("screenshot",new Map()).ContainsKey("frameId"))return "no fresh frame after it";
                var press=b.Call("press_key",new Map{{"key","F"}});
                if(next!=null && (string)press["reason"]!=next)return "after it "+Json.Encode(press);
                if(want=="focus_lost"){
                    // Who took the focus: for the pilot, and in the log.
                    var taker=b.Call("get_window",new Map()).Get("foreground").AsMap();
                    if(!Equals(taker["process"],"another"))return "not named "+Json.Encode(taker);
                    var lines=Directory.GetFiles(LogFiles.DirectoryPath,"guard-*.jsonl").SelectMany(File.ReadAllLines).Where(x=>x.Contains("\"another\"")).ToArray();
                    foreach(string line in lines)Console.WriteLine("  "+line);
                    if(!lines.Any(x=>x.Contains("\"pause\"")) || !lines.Any(x=>x.Contains("\"press_key\"") && x.Contains("\"refused\"")))return "not in the log";
                }
                return end.Get("note")==null?"no note":null;
            }
        }
        // A second ship beside the current one: the same blueprint and passport under
        // another name and with an afterburner. Nobody changes current.json. Its drive
        // has one rule, as in the first blueprint for such a ship: on whenever it is off.
        static void SecondShip(PilotBench b){
            Func<string,Action<Map>,string> other=(file,change)=>{var m=Json.Parse(File.ReadAllText(file)).AsMap();change(m);return Json.Encode(m);};
            File.WriteAllText(Path.Combine(b.Root,"ships","Second.json"),other(ship,m=>{m["name"]="Second";m["module"]="afterburner";}));
            foreach(string name in new[]{"Second","Missing","..\\ships\\Second"})
                File.WriteAllText(Path.Combine(b.Root,"blueprints",name=="Second"?"second.json":name=="Missing"?"nopassport.json":"path.json"),other(plan,m=>{
                    m["ship"]=name;
                    var rules=m.Items("rules",64).Select(x=>x.AsMap()).ToList();
                    var drive=rules.First(x=>(string)x["module"]=="mwd_or_ab" && (string)x["action"]=="module_on");
                    rules.RemoveAll(x=>x!=drive && (string)x["module"]=="mwd_or_ab");
                    drive["when"]=new object[]{new Map{{"signal","mwd_or_ab_active"},{"op","=="},{"value",0}}};
                    drive["hold_s"]=0.4;drive["cooldown_s"]=4;
                    m["rules"]=rules.ToArray();
                }));
        }
        static string Afterburner(){
            using(var b=Bench(true,14000)){
                SecondShip(b);
                b.Client.Afterburner=true;
                var list=b.Fight("list").Items("blueprints",9).Select(x=>x.AsMap()).ToDictionary(x=>x.Str("name"));
                Func<string,string> why=name=>String.Join(" ",list[name].Items("why",9));
                if(!Equals(list["group"]["ok"],true) || !Equals(list["second"]["ok"],true) || list["second"].Str("ship")!="Second")return "list "+Json.Encode(list);
                if(!why("nopassport").Contains("Нет паспорта .local\\ships\\Missing.json") || !why("path").Contains("не годится для имени файла"))return why("nopassport")+" / "+why("path");
                Console.WriteLine("  "+why("nopassport"));
                b.Fight("start","requestId","one","blueprint","second","durationSec",45);
                if(!b.Until(()=>b.Client.At("Alt+F1").Length>0,20000))return "drive never on "+b.Client.Sent+" "+Json.Encode(b.Status());
                if(!b.Until(()=>Json.Encode(b.Status()).Contains("\"mwd_or_ab\":\"on\""),6000))return "status "+Json.Encode(b.Status());
                Console.WriteLine("  "+Json.Encode(b.Status()));
                if(!b.Holds(-1,30000))return "not held "+b.Client.Sent;
                if(!b.Stopped(60000))return "never ended";
                var on=b.Client.At("Alt+F1");
                Console.WriteLine("  "+b.Client.Sent+", drive at "+String.Join(" ",on));
                // Its cycle lasts ten seconds here. A press into a running one would stop it.
                if(on.Zip(on.Skip(1),(x,y)=>y-x).Any(d=>d<10000))return "pressed while it ran";
                return b.Quiet();
            }
        }
        // The blueprint and the ship under it differ. The module pictures tell.
        static string OtherShip(bool burner){
            using(var b=Bench(true,14000)){
                SecondShip(b);
                b.Client.Afterburner=burner;
                b.Fight("start","requestId","one","blueprint",burner?"group":"second","durationSec",45);
                if(!b.Stopped(20000))return "still "+Json.Encode(b.Status());
                var end=b.Status();
                Console.WriteLine("  "+Json.Encode(end));
                if((string)end["reason"]!="other_ship" || !Json.Encode(end).Contains("middle-1"))return "ended "+end["reason"];
                return b.Sent==0 && b.Client.Sent==""?b.Quiet():"pressed "+b.Client.Sent;
            }
        }
        // The ship and the blueprint of the fight of 28 December: Keep at Range
        // with an afterburner. Orbit: the first ones.
        static PilotBench One(bool keep){
            var b=new PilotBench(record,keep?keepPlan:plan,keep?keepShip:ship,true,14000);
            b.Client.Afterburner=keep;
            b.Client.Elsewhere();
            return b;
        }
        static string Status(Map m){return Convert.ToString(m["report"].AsMap()["status"])+" "+m["report"].AsMap()["detail"];}
        static readonly Point space=CardManeuver.Space;
        static string Range(Map status){return Convert.ToString(status.Get("orderNote"));}
        static Map[] Lines(PilotBench b,string type){
            b.Until(()=>!b.Server.ReflexFlies(),5000);
            return File.ReadAllLines(Path.Combine(Directory.GetDirectories(Path.Combine(b.Root,"chase")).Single(),"decisions.jsonl")).Select(x=>Json.Parse(x).AsMap()).Where(x=>(string)x["type"]==type).ToArray();
        }
        // The pilot has clicked a launcher and handed the fight over (#144). Its
        // tooltip hides the caption of the order as long as the mouse rests there.
        static string Tooltip(bool keep){
            using(var b=One(keep)){
                b.Client.Tooltip=true;
                b.Client.Panel.Hand(ShowClient.Launcher.X,ShowClient.Launcher.Y);
                b.Fight("start","requestId","one","blueprint","group","durationSec",25);
                if(!b.Until(()=>b.Client.At(b.Order).Length>0,15000))return "no order "+b.Client.Sent+" "+Json.Encode(b.Status());
                if(b.Client.Log.Count>2)return "order after more than one module "+b.Client.Sent;
                if(!b.Until(()=>(string)b.Status()["orderOnTarget"]=="yes" && Range(b.Status())=="",6000))return "not told "+Json.Encode(b.Status());
                if(!b.Stopped(40000))return "never ended";
                var end=b.Status();
                Console.WriteLine("  "+b.Client.Sent+", "+String.Join(", ",Lines(b,"maneuver").Select(Status))+"\r\n  "+Json.Encode(end));
                if((string)end["reason"]!="time_over")return "ended "+end["reason"];
                if(b.Client.At(b.Order).Length!=1)return "ordered again "+b.Client.Sent;
                // Off the launcher, off the card after the click, and no third time.
                var moves=Lines(b,"cursor");
                var from=moves.Select(x=>new Point(Convert.ToInt32(x["fromX"]),Convert.ToInt32(x["fromY"])));
                if(!from.SequenceEqual(new[]{ShowClient.Launcher,ShowClient.Portrait}) || moves.Any(x=>!Equals(x["left"],true)) || b.Client.Panel.Cursor!=space)return "mouse "+Json.Encode(moves)+" at "+b.Client.Panel.Cursor;
                // Not one picture was judged with the mouse on the launcher.
                if(Lines(b,"frame").Any(x=>Equals(x["view"].AsMap()["orderAssumed"],true)))return "a picture without a caption";
                return b.Quiet();
            }
        }
        // Something else hides the caption all the time: one order, no second one.
        static string Hidden(bool keep){
            using(var b=One(keep)){
                b.Client.TooltipStays=true;
                b.Fight("start","requestId","one","blueprint","group","durationSec",40);
                string before=null;
                if(!b.Until(()=>{if(before==null && Range(b.Status()).Contains("ещё не отдавал"))before=Range(b.Status());return b.Client.At(b.Order).Length>0;},15000))return "no order "+b.Client.Sent+" "+Json.Encode(b.Status());
                if(before==null || !before.Contains("не читается"))return "not told before it "+before;
                if(!b.Until(()=>Range(b.Status()).Contains("не подтверждён"),4000))return "not told after it "+Json.Encode(b.Status());
                if((string)b.Status()["orderOnTarget"]!="unread")return "a guess for a fact "+Json.Encode(b.Status());
                if(!b.Holds(-1,20000))return "modules wait "+b.Client.Sent;
                if(!b.Stopped(60000))return "never ended";
                Console.WriteLine("  "+before+"\r\n  "+b.Client.Sent+"\r\n  "+Json.Encode(b.Status(1000000)));
                return b.Client.At(b.Order).Length==1?b.Quiet():"ordered again "+b.Client.Sent;
            }
        }
        // Given blind, then the caption can be read: nothing is given again.
        static string Uncovered(){
            using(var b=One(true)){
                b.Client.TooltipStays=true;
                b.Client.Pressed=what=>{if(what=="key.down 69")b.Client.TooltipStays=false;};
                b.Fight("start","requestId","one","blueprint","group","durationSec",30);
                if(!b.Until(()=>b.Client.At(b.Order).Length>0,20000))return "no order "+b.Client.Sent+" "+Json.Encode(b.Status());
                if(!b.Until(()=>(string)b.Status()["orderOnTarget"]=="yes" && Range(b.Status())=="",8000))return "not told "+Json.Encode(b.Status());
                if(!b.Stopped(50000))return "never ended";
                string order=String.Join(", ",Lines(b,"maneuver").Select(Status));
                Console.WriteLine("  "+b.Client.Sent+", "+order+"\r\n  "+Json.Encode(b.Status(1000000)));
                return b.Client.At(b.Order).Length==1?b.Quiet():"ordered again "+b.Client.Sent;
            }
        }
        // It does not take, and the caption stays hidden while no click arrives:
        // tried again, but only after the cooldown of the rule.
        static string Refused(bool keep){
            using(var b=One(keep)){
                b.Client.TooltipStays=true;
                double pause=Blueprint.Parse(File.ReadAllText(keep?keepPlan:plan)).Rules.First(r=>r.Act==Blueprint.Act.OrderManeuver).CooldownS*1000;
                var keys=new List<long>();
                // Under the key the card is not legible any more.
                b.Client.Pressed=what=>{
                    if(what==(keep?"key.down 69":"key.down 87")){keys.Add(b.Client.Now);b.Client.BlindCard=keys.Count<3;}
                    if(what==(keep?"key.up 69":"key.up 87"))b.Client.BlindCard=false;
                };
                b.Fight("start","requestId","one","blueprint","group","durationSec",90);
                if(!b.Until(()=>b.Client.At(b.Order).Length>0,70000))return "no order after "+keys.Count+" "+Json.Encode(b.Status());
                Console.WriteLine("  "+String.Join(" ",keys)+", "+b.Client.Sent);
                if(keys.Count!=3 || keys.Zip(keys.Skip(1),(x,y)=>y-x).Any(d=>d<Math.Max(pause,5000)-700))return "hammered";
                b.Fight("stop");
                return b.Stopped(5000)?b.Quiet():"never ended";
            }
        }
        // His card never shows a distance, the only row does. Whatever comes to it on the
        // very picture of the click ends that: nothing goes out until he is alone again.
        static string Alone(string spoil){
            try{using(var b=One(false)){
                bool still=false;
                int times=0;
                b.Client.BlindCard=true;
                BlueprintFlight.Clicking=()=>{times++;if(!still)b.Client.Spoil=spoil;};
                b.Fight("start","requestId","one","blueprint","group","durationSec",90);
                if(!b.Until(()=>times>=3,20000))return "no order was tried "+Json.Encode(b.Status());
                if(b.Client.At(b.Order).Length>0)return "ordered with "+spoil+" "+b.Client.Sent;
                still=true;
                long at=b.Client.Now;
                if(!b.Until(()=>b.Client.At(b.Order).Length>0,20000))return "no order when he is alone again "+Json.Encode(b.Status());
                Console.WriteLine("  "+times+" looks, order "+(b.Client.At(b.Order)[0]-at)+" ms after he is alone");
                b.Fight("stop");
                return b.Stopped(5000)?b.Quiet():"never ended";
            }}finally{BlueprintFlight.Clicking=null;}
        }
        // The hand comes after the reflex has moved the mouse, and once at once,
        // while the call that moved it still waits for the tooltip to go.
        static string HandAfterMove(bool inside){
            using(var b=One(false)){
                b.Client.Tooltip=true;
                b.Client.Panel.Hand(ShowClient.Launcher.X,ShowClient.Launcher.Y);
                b.Fight("start","requestId","one","blueprint","group","durationSec",60);
                for(var t=Stopwatch.StartNew();b.Client.Panel.Cursor!=space;Thread.Sleep(1))if(t.ElapsedMilliseconds>10000)return "the mouse stays";
                if(!inside)Thread.Sleep(300);
                long at=b.Client.Now;
                b.Client.Panel.Hand(700,300);
                if(!b.Until(()=>(string)b.Status()["state"]=="waiting_start",1000))return "did not let go "+Json.Encode(b.Status());
                // Nothing was given yet, so it waits for a still mouse and goes on.
                if(!b.Until(()=>b.Client.Log.Count>0,20000))return "never came back "+Json.Encode(b.Status());
                long after=b.Client.Log[0].Key-at;
                Console.WriteLine("  first press "+after+" ms after the hand");
                if(after<BlueprintFlight.StillMs)return "pressed under the hand";
                b.Client.Panel.Hand(700,420);
                if(!b.Stopped(2000) || (string)b.Status()["reason"]!="operator_mouse")return "still "+Json.Encode(b.Status());
                return b.Quiet();
            }
        }
        static int Main(string[] args){
            Console.OutputEncoding=new UTF8Encoding(false);
            // The guard log of the operator is not for the simulator.
            Environment.SetEnvironmentVariable("LOCALAPPDATA",Path.GetTempPath());
            record=args[0];plan=args[1];ship=args[2];
            string only=args.Length>3 && args[3]!="-"?args[3]:"";
            if(args.Length>5 && args[4]!="-"){keepPlan=args[4];keepShip=args[5];}
            if(args.Length>7 && args[6]!="-" && args[7]!="-"){ShowClient.Beacon=args[6];ShowClient.Explained=args[7];}
            Action<string,Func<string>> run=(name,test)=>{if(name.StartsWith(only,StringComparison.Ordinal))Run(name,test);};
            run("1 three minutes with a group, a lull and drones",Long);
            run("2 the pilot stops it",()=>Ends("pilot_stop",b=>{
                var t=Stopwatch.StartNew();
                b.Fight("stop");
                if(t.ElapsedMilliseconds>600)throw new Exception("stop took "+t.ElapsedMilliseconds);
            },100,null));
            run("3 the operator takes the mouse",()=>Ends("operator_mouse",b=>b.Client.Panel.Hand(1100,420),250,"focus_paused"));
            run("4 another window",()=>Ends("focus_lost",b=>{b.Client.Panel.Rival=()=>"another";b.Client.Panel.InBackground=true;},250,"focus_paused"));
            run("5 the gate is closed",()=>{
                using(var b=Bench(false)){
                    var list=b.Fight("list").Items("blueprints",9);
                    Console.WriteLine("  "+Json.Encode(list));
                    if(list.Length!=2)return "no list";
                    var no=b.Fight("start","requestId","one","blueprint","group");
                    Thread.Sleep(3000);
                    return (string)no["reason"]=="input_closed" && b.Sent==0 && b.Client.Sent=="" && (string)b.Status()["reason"]=="no_run"?null:Json.Encode(no);
                }
            });
            run("6 a second ship with an afterburner",Afterburner);
            run("7 a blueprint of the second ship on the first",()=>OtherShip(false));
            run("8 a blueprint of the first ship on the second",()=>OtherShip(true));
            run("9 the mouse rests on a launcher, its tooltip hides the caption",()=>Tooltip(false));
            run("A the caption is never legible, one order",()=>Hidden(false));
            run("B the first order is refused under the key, no hammering",()=>Refused(false));
            run("C the hand after the mouse was moved",()=>HandAfterMove(false));
            run("D the hand while the mouse is moved",()=>HandAfterMove(true));
            run("I no distance on the card, a second enemy at the click",()=>Alone("crowd"));
            run("J the same, a second card",()=>Alone("card"));
            run("K the same, the table cannot be read",()=>Alone("table"));
            if(keepPlan==null)Console.WriteLine("SKIP Keep at Range: give -Keep");
            else{
                run("E Keep at Range: the mouse rests on a launcher",()=>Tooltip(true));
                run("F Keep at Range: the caption is never legible, one order",()=>Hidden(true));
                run("G Keep at Range: refused under the key, no hammering",()=>Refused(true));
                run("H Keep at Range: the caption is legible from the order on",Uncovered);
            }
            Console.WriteLine(failed==0?"PASS pilot blueprint":"FAILED "+failed);
            return failed==0?0:1;
        }
    }
}
