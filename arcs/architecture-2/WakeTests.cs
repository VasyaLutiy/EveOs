#if !WAKE_TESTS || !DIRECT_GUARD_TESTS
#error Only for the offline builds.
#endif
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // Signals to the pilot, #133. Without the game, without a model and without
    // Codex: its side is played by StandIn. tests\wake_window.py runs the same
    // code with the real Codex.
    static class WakeTests
    {
        static int failed;
        static string Temp;
        static void Run(string name,Func<string> test){
            var t=Stopwatch.StartNew();
            string wrong;
            try{wrong=test();}catch(Exception e){wrong=e.ToString();}
            if(wrong!=null)failed++;
            Console.WriteLine((wrong==null?"PASS ":"FAIL ")+name+" ("+t.ElapsedMilliseconds+" ms)"+(wrong==null?"":"\r\n  "+wrong));
        }

        // Pictures by numbers: one look a step.
        sealed class Story {
            internal readonly WakeRule Rule=new WakeRule();
            internal readonly List<string> Said=new List<string>(),Notes=new List<string>();
            internal readonly List<WakeRule.Event> Events=new List<WakeRule.Event>();
            internal long At;
            internal string Tab="A";
            internal bool Shows=true;
            internal double? Mps=150;
            internal WarpSpeed.Scale Unit=WarpSpeed.Scale.Metres;
            internal bool HudGone;
            // enemies: -1 when the list cannot be read.
            internal Story Look(int enemies,int times=1,int stepMs=1000,int nearestM=106000,int unread=0){
                for(int i=0;i<times;i++){
                    At+=stepMs;
                    Step(enemies,nearestM,unread);
                }
                return this;
            }
            void Step(int enemies,int nearestM,int unread){
                var e=Rule.Observe(new WakeRule.Look{At=At,Tab=enemies<0?null:Tab,TabShows=Shows,
                    Enemies=enemies<0?null:new ChaseRule.Presence{Seen=enemies,NearestM=enemies>0 && unread<enemies?nearestM:(int?)null,DistanceUnread=unread},
                    Speed=HudGone?new WarpSpeed():new WarpSpeed{Unit=Unit,Mps=Mps}});
                Notes.AddRange(Rule.Notes);
                if(e!=null){Events.Add(e);Said.Add(WakeWords.Say(e,0));}
            }
            // Falls like a real one: by the same share a second. rate is the ship.
            internal Story Warp(double rate,Func<double,int> enemies,double until=20,int stepMs=350){
                Unit=WarpSpeed.Scale.Au;Mps=null;Look(0,4,stepMs);
                for(double v=5e9;v>until;v*=Math.Exp(-rate*stepMs/1000.0)){
                    Unit=v>=1e10?WarpSpeed.Scale.Au:v>=10000?WarpSpeed.Scale.Kilometres:WarpSpeed.Scale.Metres;Mps=v;
                    Look(enemies(v),1,stepMs);
                }
                return this;
            }
        }
        static string Expect(Story s,params string[] said){
            return s.Said.SequenceEqual(said)?null:"said ["+String.Join(" | ",s.Said)+"] notes "+String.Join(",",s.Notes);
        }
        const string Enemy1="[EveOS] В Overview враг: 1 строка, ближайший 106 км.",Free="[EveOS] Корабль вышел из варпа. В Overview врагов нет.";

        static string Appears(){
            return Expect(new Story().Look(0,5).Look(1,30),Enemy1)??
                // One picture is not enough, and what was there from the start is no news.
                Expect(new Story().Look(0,5).Look(1).Look(0,5))??Expect(new Story().Look(3,30))??
                // More of them, fewer of them: still the same arrival.
                Expect(new Story().Look(0,5).Look(1,5).Look(4,5).Look(2,5),Enemy1);
        }
        static string Hidden(){
            // Short gaps, an unread list and a tab that never shows enemies.
            var s=new Story().Look(0,3).Look(1,5);
            for(int i=0;i<10;i++)s.Look(0,3).Look(-1,4).Look(1,2);
            s.Tab="B";s.Shows=false;s.Look(0,60);
            s.Tab="A";s.Shows=true;s.Look(1,5);
            string wrong=Expect(s,Enemy1);
            if(wrong!=null)return wrong;
            // Really gone, then another one.
            return Expect(s.Look(0,8).Look(1,5),Enemy1,Enemy1);
        }
        static string WarpOut(){
            // Three ships that brake differently. No number of theirs is in the rule.
            foreach(double rate in new[]{.6,1.0,2.0}){
                foreach(double seen in new[]{2e5,4000.0}){
                    var s=new Story().Look(0,4).Warp(rate,v=>v<=seen?3:0);
                    if(s.Events.Count!=1 || s.Events[0].Kind!=WakeRule.Kind.Enemy || !s.Events[0].InWarp)return rate+" "+seen+": "+Expect(s);
                    double v0=5e9;
                    long first=s.At;
                    for(double v=v0;v>20;v*=Math.Exp(-rate*.35))first-=350;
                    double truth=(Math.Log(v0/WakeRule.ExitMps)/rate)-(s.Events[0].At-first-350)/1000.0;
                    if(!s.Events[0].ExitS.HasValue || Math.Abs(s.Events[0].ExitS.Value-truth)>.3)return "exit in "+s.Events[0].ExitS+", truth "+truth+" at rate "+rate;
                    if(s.Look(3,30).Events.Count!=1)return "said twice";
                    // Seen just after the brake began: the cruise is not part of the line.
                    var c=new Story().Look(0,4);
                    c.Unit=WarpSpeed.Scale.Kilometres;c.Mps=5e9;c.Look(0,8,350);
                    for(int i=1;i<=3;i++){c.Mps=5e9*Math.Exp(-rate*.35*i);c.Look(i>1?3:0,1,350);}
                    if(c.Events.Count!=1 || c.Events[0].ExitS.HasValue && Math.Abs(c.Events[0].ExitS.Value-(Math.Log(5e9/WakeRule.ExitMps)/rate-1.05))>2)
                        return "cruise "+rate+": "+(c.Events.Count==1?c.Events[0].ExitS:null);
                }
            }
            return Expect(new Story().Look(0,4).Warp(1,v=>0).Look(0,30),Free);
        }
        static string WarpWords(){
            var unknown=new Story{Shows=false}.Look(0,4).Warp(1,v=>0).Look(0,9);
            var unread=new Story().Look(0,4).Warp(1,v=>-1).Look(-1,9);
            return Expect(unknown,"[EveOS] Корабль вышел из варпа. В открытой вкладке Overview врагов не видно, но она ещё ни разу их не показывала.")??
                Expect(unread,"[EveOS] Корабль вышел из варпа. Открытая вкладка Overview не читается, есть ли враги, неизвестно.");
        }
        static string WarpMisses(){
            // The numbers cannot be read: no time in the message.
            var s=new Story().Look(0,4);
            s.Unit=WarpSpeed.Scale.Au;s.Mps=null;s.Look(0,6);
            string wrong=Expect(s.Look(2,3),"[EveOS] В Overview враг: 2 строки, ближайший 106 км. Корабль ещё в варпе.");
            if(wrong!=null)return wrong;
            // Leaves the warp under its own drive and never shows less than 100 m/s.
            var fast=new Story().Look(0,4).Warp(1,v=>0,900);
            fast.Unit=WarpSpeed.Scale.Metres;fast.Mps=900;fast.Look(0,3);fast.Mps=1400;
            wrong=Expect(fast.Look(0,9),Free);
            if(wrong!=null)return "own drive: "+wrong;
            // EVE was behind another window when it ended.
            var away=new Story().Look(0,4);
            away.Unit=WarpSpeed.Scale.Au;away.Mps=null;away.Look(0,4);
            away.At+=60000;away.Unit=WarpSpeed.Scale.Metres;away.Mps=0;
            wrong=Expect(away.Look(0,9));
            if(wrong!=null)return "unseen end: "+wrong;
            // Plain flight, also with a very fast drive, is no warp.
            var drive=new Story{Unit=WarpSpeed.Scale.Kilometres,Mps=14000};
            wrong=Expect(drive.Look(0,20));
            if(wrong!=null)return "drive: "+wrong;
            // The enemies stay behind, others wait at the end.
            var next=new Story().Look(0,3).Look(1,5).Warp(1,v=>v<4000?1:0).Look(1,9);
            return next.Said.Count==2 && next.Said[0]==Enemy1 && next.Said[1].StartsWith(Enemy1,StringComparison.Ordinal)?null:"second place: "+Expect(next);
        }
        static string Gone(){
            // Docked: neither the list nor the HUD. Not a word, and no old count after it.
            var s=new Story().Look(0,3).Look(2,3);
            s.HudGone=true;s.Look(-1,30);s.HudGone=false;
            if(s.Look(0,3).Look(1,3).Said.Count!=2)return Expect(s);
            // The reflex had the ship. Whoever is there afterwards is no news.
            var r=new Story().Look(0,5);
            r.Rule.Forget();
            return Expect(r.Look(2,20));
        }
        static string Words(){
            Func<int,int?,int,string> say=(n,m,unread)=>WakeWords.Say(new WakeRule.Event{Rows=n,NearestM=m,Unread=unread},0);
            string all=String.Join("\n",say(1,900,0),say(3,9870,1),say(5,12000,0),say(11,null,11),say(21,1234000,0),say(12,40000,0),
                WakeWords.Say(new WakeRule.Event{Rows=3,NearestM=106000,InWarp=true,ExitS=4.4},1300),WakeWords.Say(new WakeRule.Event{Rows=3,NearestM=106000,InWarp=true,ExitS=1},900));
            string good="[EveOS] В Overview враг: 1 строка, ближайший 0,9 км.\n[EveOS] В Overview враг: 3 строки, ближайший из прочитанных 9,9 км.\n"+
                "[EveOS] В Overview враг: 5 строк, ближайший 12 км.\n[EveOS] В Overview враг: 11 строк, дистанция не прочитана.\n[EveOS] В Overview враг: 21 строка, ближайший 1 234 км.\n"+
                "[EveOS] В Overview враг: 12 строк, ближайший 40 км.\n[EveOS] В Overview враг: 3 строки, ближайший 106 км. Корабль ещё в варпе, до выхода около 3 с.\n"+
                "[EveOS] В Overview враг: 3 строки, ближайший 106 км. Корабль выходит из варпа.";
            return all==good?null:all;
        }

        // The other end of the socket: threads and turns as Codex 0.180.0 was seen
        // to answer. What goes wrong is told by Trouble.
        sealed class StandIn : IDisposable {
            readonly HttpListener listener=new HttpListener();
            internal readonly int Port;
            internal readonly string Token=Guid.NewGuid().ToString("N");
            internal readonly List<Map> Taken=new List<Map>();
            internal readonly List<string> Methods=new List<string>();
            internal string Turn="turn-1",Own="t";
            internal bool Active;
            // Other loaded threads: id and when it was last spoken to. Own is at 100.
            internal readonly Dictionary<string,long> Others=new Dictionary<string,long>();
            // Told the method before it is answered. "close": the line breaks, "late": it breaks after the message was taken.
            internal Func<string,string> Trouble=m=>null;
            internal StandIn(){
                var free=new TcpListener(IPAddress.Loopback,0);free.Start();Port=((IPEndPoint)free.LocalEndpoint).Port;free.Stop();
                listener.Prefixes.Add("http://127.0.0.1:"+Port+"/");
                listener.Start();
                new Thread(()=>{try{while(true){var c=listener.GetContext();ThreadPool.QueueUserWorkItem(x=>{try{Serve(c);}catch(Exception){}});}}catch(Exception){}}){IsBackground=true}.Start();
            }
            void Serve(HttpListenerContext c){
                if(c.Request.Headers["Authorization"]!="Bearer "+Token){c.Response.StatusCode=401;c.Response.Close();return;}
                using(var s=c.AcceptWebSocketAsync(null).Result.WebSocket){
                    var buffer=new byte[65536];
                    Action<object> send=o=>s.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(Json.Encode(o))),WebSocketMessageType.Text,true,CancellationToken.None).Wait();
                    while(true){
                        var part=s.ReceiveAsync(new ArraySegment<byte>(buffer),CancellationToken.None).Result;
                        if(part.MessageType==WebSocketMessageType.Close)return;
                        var m=Json.Parse(Encoding.UTF8.GetString(buffer,0,part.Count)).AsMap();
                        if(!m.ContainsKey("id"))continue;
                        // Chatter that belongs to the window.
                        send(new {method="thread/status/changed",@params=new {}});
                        string method=m.Str("method");
                        var p=m.Get("params") as Map;
                        lock(Methods)Methods.Add(method);
                        string trouble=Trouble(method);
                        if(trouble=="close"){s.Abort();return;}
                        object result=new {};
                        string error=null;
                        lock(Taken){
                            if(method=="thread/turns/list"){
                                var turns=new List<object>();
                                if(Turn!=null)turns.Add(new {id=Turn,status=Active?"inProgress":"completed",
                                    items=p.Str("itemsView")=="full"?Taken.Select(x=>(object)new {type="userMessage",clientId=x.Str("clientUserMessageId")}).ToArray():new object[0]});
                                result=new {data=turns.ToArray()};
                            }else if(method=="thread/loaded/list"){
                                result=new {data=new[]{Own}.Concat(Others.Keys).ToArray()};
                            }else if(method=="thread/read"){
                                string id=p.Str("threadId");
                                result=new {thread=new {id,threadSource=id.StartsWith("helper",StringComparison.Ordinal)?"subagent":"user",ephemeral=id.StartsWith("title",StringComparison.Ordinal),recencyAt=Others.ContainsKey(id)?Others[id]:100}};
                            }else if(method=="turn/steer"){
                                if(!Active)error="no active turn to steer";
                                else if(p.Str("expectedTurnId")!=Turn)error="expected active turn id `"+p.Str("expectedTurnId")+"` but found `"+Turn+"`";
                                else Taken.Add(p);
                            }else if(method=="turn/start"){
                                if(!Active){Turn="turn-"+Guid.NewGuid().ToString("N");Active=true;}
                                Taken.Add(p);
                                result=new {turn=new {id=Turn}};
                            }
                        }
                        if(trouble=="late"){s.Abort();return;}
                        if(error!=null)send(new {id=m["id"],error=new {code=-32600,message=error}});
                        else send(new {id=m["id"],result});
                    }
                }
            }
            public void Dispose(){listener.Abort();}
        }
        static string Sending(){
            using(var s=new StandIn()){
                var link=new WakeLink(s.Port,s.Token){PatienceMs=4000};
                Func<string,WakeLink.Outcome> send=id=>link.Deliver("t","text "+id,id,CancellationToken.None);
                var o=send("1");
                if(!o.Delivered || o.How!="start" || o.Attempts!=1)return "idle "+Json.Encode(o.How)+o.Reason;
                o=send("2");
                if(!o.Delivered || o.How!="steer")return "active "+o.How+" "+o.Reason;
                // The turn ends between the question and the message.
                bool once=true;
                s.Trouble=m=>{if(m=="turn/steer" && once){once=false;s.Active=false;}return null;};
                o=send("3");
                if(!o.Delivered || o.How!="start" || o.Attempts!=2)return "ended "+o.How+" "+o.Attempts;
                // Another turn begins there.
                once=true;
                s.Trouble=m=>{if(m=="turn/steer" && once){once=false;s.Turn="other";}return null;};
                o=send("4");
                if(!o.Delivered || o.How!="steer")return "changed "+o.How;
                // The line breaks before the message was taken, then after it.
                once=true;
                s.Trouble=m=>{if(m=="turn/steer" && once){once=false;return "close";}return null;};
                o=send("5");
                if(!o.Delivered)return "before "+o.Reason;
                once=true;
                s.Trouble=m=>{if(m=="turn/steer" && once){once=false;return "late";}return null;};
                o=send("6");
                if(!o.Delivered)return "after "+o.Reason;
                var ids=s.Taken.Select(x=>x.Str("clientUserMessageId")).ToArray();
                if(!ids.SequenceEqual(new[]{"1","2","3","4","5","6"}))return "taken "+String.Join(",",ids);
                if(s.Methods.Any(m=>m!="initialize" && !m.StartsWith("turn/") && m!="thread/turns/list" && m!="thread/loaded/list" && m!="thread/read"))return "asked for more: "+String.Join(",",s.Methods.Distinct());
                // The window has gone on to another session, /new. Not so with an
                // older one, a helper or a title.
                s.Others["old"]=90;s.Others["helper"]=200;s.Others["title"]=200;
                o=send("6a");
                if(!o.Delivered)return "older sessions "+o.Reason;
                s.Taken.RemoveAt(6);
                s.Others["new"]=101;
                o=send("6b");
                if(o.Delivered || o.Reason!="another_session" || o.Attempts!=1)return "wakes a session behind the window "+o.Reason;
                s.Others.Clear();
                // Nothing helps: it gives up in time and says why.
                s.Trouble=m=>m=="initialize"?"close":null;
                var t=Stopwatch.StartNew();
                o=send("7");
                if(o.Delivered || String.IsNullOrEmpty(o.Reason) || t.ElapsedMilliseconds>8500)return "dead "+o.Reason+" "+t.ElapsedMilliseconds;
                s.Trouble=m=>null;
                var stranger=new WakeLink(s.Port,"wrong"){PatienceMs=300}.Deliver("t","x","8",CancellationToken.None);
                if(stranger.Delivered || s.Taken.Count!=6)return "a wrong token went through";
            }
            var none=new WakeLink(1,"x"){PatienceMs=300}.Deliver("t","x","9",CancellationToken.None);
            return none.Delivered || none.Reason!="server_unreachable"?"no server: "+none.Reason:null;
        }

        static string[] Log(){return Directory.GetFiles(WakeLog.Folder,"wake-*.jsonl").OrderBy(x=>x).SelectMany(File.ReadAllLines).ToArray();}
        static int Count(string step){return Log().Count(x=>Json.Parse(x).AsMap().Str("step")==step);}
        static bool Until(Func<bool> seen,int ms){
            for(var t=Stopwatch.StartNew();t.ElapsedMilliseconds<ms;Thread.Sleep(20))if(seen())return true;
            return seen();
        }
        static Map Meta(string id,string source="user",string inner=null){
            return new Map{{"threadId",id},{"x-codex-turn-metadata",new Map{{"thread_id",inner??id},{"thread_source",source}}}};
        }
        // Real pictures, the real loop and the line to the stand-in.
        static string Watching(string record){
            var files=ChaseSight.Recording(record).Where(Whole).ToArray();
            // Quiet space, then the end of the first warp of this recording.
            var quiet=files.First(f=>f.N==20);
            var play=files.Where(f=>f.N>=20 && f.N<=30).ToArray();
            using(var s=new StandIn()){
                long? from=null;
                bool reflex=false;
                int looks=0,next=0;
                var t=Stopwatch.StartNew();
                Func<WakeWatch.Shot> eyes=()=>{
                    Interlocked.Increment(ref looks);
                    if(!from.HasValue)return Shot(quiet);
                    // Each picture once, not before its time.
                    var f=play[Math.Min(next++,play.Length-1)];
                    while(t.ElapsedMilliseconds-from.Value<f.At-play[0].At)Thread.Sleep(5);
                    return Shot(f);
                };
                string tabs=Path.Combine(Temp,"tabs.json");
                using(var w=new WakeWatch(new WakeLink(s.Port,s.Token),eyes,()=>reflex,tabs)){
                    // Not the pilot: no names, a helper of hers, a mismatch.
                    var other=Guid.NewGuid().ToString();
                    w.Bind(null);w.Bind(new Map{{"threadId",other}});w.Bind(Meta(other,"subagent"));w.Bind(Meta(other,"user","x"));
                    Thread.Sleep(300);
                    if(looks!=0)return "looks without a thread";
                    string own=Guid.NewGuid().ToString();
                    s.Own=own;
                    w.Bind(Meta(own));w.Bind(Meta(own));w.Bind(Meta(other,"subagent"));
                    if(!Until(()=>looks>=3,8000))return "does not look";
                    from=t.ElapsedMilliseconds;
                    if(!Until(()=>s.Taken.Count>0,12000))return "no message, log "+String.Join("\n",Log());
                    Thread.Sleep(2500);
                    if(s.Taken.Count!=1 || s.Taken[0].Str("threadId")!=own)return "messages "+s.Taken.Count;
                    var said=s.Taken[0].Items("input",9)[0].AsMap().Str("text");
                    Console.WriteLine("  "+said);
                    if(!said.Contains("до выхода около "))return "no time: "+String.Join("\n",Log());
                    if(!said.StartsWith("[EveOS] В Overview враг: ",StringComparison.Ordinal))return said;
                    if(!File.Exists(tabs))return "the tab was not learnt";
                    // The reflex has the ship: not one picture, and no news after it.
                    reflex=true;
                    Thread.Sleep(1200);
                    int before=looks;
                    from=null;
                    Thread.Sleep(1500);
                    if(looks!=before)return "looks beside the reflex";
                    from=t.ElapsedMilliseconds-60000;reflex=false;
                    if(!Until(()=>looks>=before+4,8000))return "does not look again";
                    if(s.Taken.Count!=1)return "news from the time of the reflex";
                }
                int end=looks;
                Thread.Sleep(1300);
                if(looks!=end)return "still looks";
                string log=String.Join("\n",Log());
                if(log.Contains(s.Token))return "the token is in the log";
                foreach(string step in new[]{"bound","detected","sending","accepted","thread_ignored","reflex_has_the_ship","awake"})
                    if(!log.Contains("\""+step+"\""))return "not in the log: "+step;
                return Count("accepted")==1 && Count("bound")==1?null:"accepted "+Count("accepted")+" bound "+Count("bound");
            }
        }
        static bool Whole(ChaseSight.Entry f){
            using(var p=new Bitmap(f.Files+"-2.png"))using(var s=new Bitmap(f.Files+"-3.png"))
                return p.Width==WakeWatch.PanelArea.Width && s.Width==HugePanelReader.ShipArea.Width;
        }
        static Bitmap Open(string file){using(var b=new Bitmap(file))return new Bitmap(b);}
        internal static WakeWatch.Shot Shot(ChaseSight.Entry f){return new WakeWatch.Shot{Panel=Open(f.Files+"-2.png"),Ship=Open(f.Files+"-3.png")};}

        // What the whole recording would have made it say, after a tab was proven.
        static string Replay(string record,int expected){
            var rule=new WakeRule();
            var tabs=new WakeTabs(Path.Combine(Temp,Guid.NewGuid().ToString("N")+".json"));
            foreach(var f in ChaseSight.Recording(record).Where(Whole))using(var s=Shot(f)){
                var o=WakeWatch.Read(s,f.At,tabs);
                if(o.Enemies!=null && o.Enemies.Seen>0)tabs.Learn(o.Tab);
            }
            int frames=0,said=0;
            var clock=new Stopwatch();
            foreach(var f in ChaseSight.Recording(record).Where(Whole))using(var s=Shot(f)){
                clock.Start();
                var o=WakeWatch.Read(s,f.At,tabs);
                var e=rule.Observe(o);
                clock.Stop();
                frames++;
                if(e==null)continue;
                said++;
                Console.WriteLine("  frame "+f.N+": "+WakeWords.Say(e,0)+(e.ExitS.HasValue?" ("+e.ExitS.Value.ToString("0.00")+" s)":""));
            }
            Console.WriteLine("  "+frames+" frames, reading "+(clock.ElapsedMilliseconds/Math.Max(1,frames))+" ms each");
            return expected<0 || said==expected?null:said+" messages, expected "+expected;
        }

        static int Off(Color a,Color b){return Math.Max(Math.Abs(a.R-b.R),Math.Max(Math.Abs(a.G-b.G),Math.Abs(a.B-b.B)));}
        // Cutting out the two areas gives the pixels of the whole scaled picture.
        static string Areas(){
            var size=new Size(2400,1261);
            using(var native=new Bitmap(size.Width,size.Height,PixelFormat.Format32bppRgb)){
                var random=new Random(7);
                var data=native.LockBits(new Rectangle(Point.Empty,size),ImageLockMode.WriteOnly,PixelFormat.Format32bppRgb);
                var bytes=new byte[data.Stride*size.Height];
                random.NextBytes(bytes);
                Marshal.Copy(bytes,0,data.Scan0,bytes.Length);
                native.UnlockBits(data);
                using(var whole=EveWindow.ScaleClient(native,1920,1008))
                using(var s=EveWindow.WakeAreas(native)){
                    var hud=HugePanelReader.ShipArea;
                    if(s.Panel.Size!=WakeWatch.PanelArea.Size || s.Ship.Size!=hud.Size)return "size";
                    int panel=0,speed=0;
                    for(int i=0;i<4000;i++){
                        int x=random.Next(s.Panel.Width),y=random.Next(s.Panel.Height);
                        panel=Math.Max(panel,Off(s.Panel.GetPixel(x,y),whole.GetPixel(WakeWatch.PanelArea.X+x,WakeWatch.PanelArea.Y+y)));
                        x=random.Next(140);y=330+random.Next(60);
                        speed=Math.Max(speed,Off(s.Ship.GetPixel(x,y),whole.GetPixel(hud.X+x,hud.Y+y)));
                    }
                    // One step of 255 is the rounding of GDI+ away from the edge.
                    if(panel!=0 || speed>1)return size+" panel "+panel+" speed "+speed;
                }
            }
            return null;
        }

        [DllImport("shell32.dll",CharSet=CharSet.Unicode)] static extern IntPtr CommandLineToArgvW(string line,out int count);
        static string Arguments(){
            var odd=new[]{"","a","a b","mcp_servers.x.args=['--a','b c']","C:\\dir\\","C:\\my dir\\","say \"hi\"","\\\"","tail\\\\"};
            int n;
            var p=CommandLineToArgvW("x "+String.Join(" ",odd.Select(CodexHost.Quote)),out n);
            var back=Enumerable.Range(1,n-1).Select(i=>Marshal.PtrToStringUni(Marshal.ReadIntPtr(p,i*IntPtr.Size))).ToArray();
            if(!back.SequenceEqual(odd))return String.Join("|",back);
            string root=Temp;
            var fresh=CodexHost.Deal(new[]{"--model","m","-c","model_reasoning_effort='low'","--disable","memories","--cd",root,"--sandbox","read-only",
                "-c","mcp_servers.eveos_mouse.command='x'","-c","mcp_servers.eveos_mouse.tools.click.approval_mode='approve'"});
            string server=String.Join(" ",fresh.Server),window=String.Join(" ",fresh.Window);
            if(server!="-c model_reasoning_effort='low' --disable memories -c mcp_servers.eveos_mouse.command='x' -c mcp_servers.eveos_mouse.tools.click.approval_mode='approve'")return server;
            if(window!="--model m -c model_reasoning_effort='low' --disable memories --cd "+root+" --sandbox read-only")return window;
            string id=Guid.NewGuid().ToString();
            var resume=CodexHost.Deal(new[]{"resume","--cd",root,"--sandbox","read-only","-c","mcp_servers.a.command='x'",id});
            if(String.Join(" ",resume.Window)!="resume --cd "+root+" "+id || String.Join(" ",resume.Server)!="-c mcp_servers.a.command='x'" || resume.Thread!=id || resume.Sandbox!="read-only")
                return String.Join(" ",resume.Window)+" / "+String.Join(" ",resume.Server);
            return CodexHost.Deal(new[]{"--model","m"})!=null || CodexHost.Deal(new[]{"--cd",root,"-c"})!=null || CodexHost.Deal(new[]{"resume","--cd",root,id})!=null?"accepts what it does not know":null;
        }

        static int Main(string[] args){
            Console.OutputEncoding=new UTF8Encoding(false);
            // The two halves of the bench of tests\wake_window.py.
            if(args.Length>1 && (args[0]==CodexHost.Flag || args[0]==CodexHost.CheckFlag)){
                WakeLog.Folder=Environment.GetEnvironmentVariable("WAKE_BENCH_LOG");
                var rest=args.Skip(1).ToArray();
                return args[0]==CodexHost.Flag?CodexHost.Run(rest):CodexHost.Check(rest);
            }
            if((args.Length==5 || args.Length==6 && args[5]=="--blueprint") && args[0]=="--bench")
                return Bench(args[1],int.Parse(args[2]),int.Parse(args[3]),args[4],args.Length==6);

            Temp=Path.Combine(Path.GetTempPath(),"wake-"+Guid.NewGuid().ToString("N"));
            WakeLog.Folder=Path.Combine(Temp,"Logs");
            Directory.CreateDirectory(WakeLog.Folder);
            Run("an enemy appears",Appears);
            Run("hidden rows, another tab",Hidden);
            Run("end of a warp",WarpOut);
            Run("what the tab can tell",WarpWords);
            Run("no reading, own drive, unseen end",WarpMisses);
            Run("docked, after the reflex",Gone);
            Run("words",Words);
            Run("the line to Codex",Sending);
            Run("two areas of a picture",Areas);
            Run("arguments of the launcher",Arguments);
            foreach(string one in args){
                // folder=messages. The first one also feeds the real loop.
                int at=one.LastIndexOf('=');
                string folder=at<0?one:one.Substring(0,at);
                int expected=at<0?-1:int.Parse(one.Substring(at+1));
                if(!HugePanelReader.Ready){Console.WriteLine("SKIP recordings, no local references");break;}
                if(one==args[0])Run("the watch on real pictures",()=>Watching(folder));
                Run("replay "+Path.GetFileName(folder),()=>Replay(folder,expected));
            }
            try{Directory.Delete(Temp,true);}catch(IOException){}
            Console.WriteLine(failed==0?"ALL PASS":failed+" FAILED");
            return failed==0?0:1;
        }

        // The tools of the pilot on the virtual client, inside the real Codex. The
        // eyes get a recording, it plays once the file "go" exists. No desktop.
        static int Bench(string record,int from,int to,string go,bool fight){
            WakeLog.Folder=Path.GetDirectoryName(go);
            var play=ChaseSight.Recording(record).Where(f=>f.N>=from && f.N<=to).Where(Whole).ToArray();
            Stopwatch t=null;
            Server.WakeEyes=()=>{
                if(t==null && File.Exists(go))t=Stopwatch.StartNew();
                if(t!=null && !File.Exists(go))t=null;
                return Shot(t==null?play[0]:play.Last(f=>f.At-play[0].At<=t.ElapsedMilliseconds));
            };
            var client=new Demo{Width=1920,Height=1008,TestDpi=120};
            client.Hand(1200,300);
            var keys=new PilotRuntime(PilotProfile.Load(null),new[]{"Alt+C","Alt+P","Ctrl+D"},new[]{"Ctrl"},true);
            PilotRuntime.ConfigureDirect(keys);
            var server=new Server("mouse",new Session("mouse",client,true,keys.Keys,true)){FightOpen=fight,FightRoot=WakeLog.Folder};
            client.AfterEffect=(kind,code)=>File.AppendAllText(go+".effects",DateTime.UtcNow.ToString("o")+" "+kind+" "+code+"\n");
            server.Run();
            return 0;
        }
    }
}
