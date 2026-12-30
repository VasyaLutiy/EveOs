#if DIRECT_PILOT
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // Tabs of Overview that have shown an enemy, by the picture of their name.
    // An empty list means something only in one of these. Nobody has to tell
    // which tabs they are.
    sealed class WakeTabs
    {
        const int Most=16;
        readonly string file;
        readonly List<string> known=new List<string>();
        internal WakeTabs(string path){
            file=path;
            try{if(File.Exists(file))known.AddRange(((object[])Json.Parse(File.ReadAllText(file))).OfType<string>().Take(Most));}
            catch(Exception){known.Clear();}
        }
        // Tabs whose table was read since the start. When one of them loses its
        // heading, something covers it or the reader fails. For a moment after a
        // click the client shows one tab open and the table of another, so a tab
        // counts only when it was read for a while without a break.
        const int SettledMs=1500;
        readonly List<string> read=new List<string>();
        string open;
        long since;
        internal bool WasRead(string tab){return read.Any(x=>HugePanelReader.SameTab(x,tab));}
        // tab: null when no table was read on this picture.
        internal void Read(string tab,long at){
            if(tab==null || !HugePanelReader.SameTab(open,tab)){open=tab;since=at;return;}
            if(at-since<SettledMs || WasRead(tab))return;
            read.Insert(0,tab);
            if(read.Count>Most)read.RemoveAt(Most);
        }
        internal bool Shows(string tab){return known.Any(x=>HugePanelReader.SameTab(x,tab));}
        internal void Learn(string tab){
            if(tab==null || Shows(tab))return;
            known.Insert(0,tab);
            if(known.Count>Most)known.RemoveAt(Most);
            try{Directory.CreateDirectory(Path.GetDirectoryName(file));File.WriteAllText(file,Json.Encode(known));}
            catch(Exception e){WakeLog.Write("tabs_not_saved",new Map{{"reason",e.GetType().Name}});}
        }
    }

    // Looks at the screen beside the pilot and tells her thread what changed. Its
    // own window handle, its own thread, no gate of the calls and no input.
    sealed class WakeWatch : IDisposable
    {
        internal static readonly Rectangle PanelArea=ChaseSight.PanelArea;
        // Panel and HUD of one picture. Null: there is no picture now.
        internal sealed class Shot : IDisposable {
            internal Bitmap Panel,Ship;
            public void Dispose(){if(Panel!=null)Panel.Dispose();if(Ship!=null)Ship.Dispose();}
        }
        // Text: the words are ready, from the reflex itself.
        sealed class Letter {internal WakeRule.Event Event;internal string Text;internal string Id,Thread;internal long At;internal DateTime Utc;}
        // The end of a warp is worth a closer look than a quiet flight.
        const int QuietMs=1000,CloseMs=350,KeenMs=500;
        // The end of somebody else's warp: he may be gone 4 s later. This is
        // from the start of one look to the next, so a core is not kept busy.
        const int HuntMs=120;
        readonly WakeLink link;
        readonly Func<Shot> eyes;
        readonly Func<bool> busy;
        readonly WakeTabs tabs;
        readonly WakeRule rule=new WakeRule();
        readonly BlockingCollection<Letter> letters=new BlockingCollection<Letter>();
        readonly CancellationTokenSource stop=new CancellationTokenSource();
        readonly Stopwatch clock=Stopwatch.StartNew();
        Thread looking,writing;
        volatile string thread;
        // The standing ambush (#156) sees with these eyes. OnLook: true when the reflex
        // took the ship on this look, then its own message replaces ours. OnShut: there
        // is no picture. Keen: somebody is on duty.
        internal Func<WakeRule.Look,Bitmap,WakeRule,bool> OnLook {get;set;}
        internal Action<string> OnShut {get;set;}
        internal Func<bool> Keen {get;set;}
        internal bool Looks {get{return looking!=null;}}
#if BLUEPRINT_TESTS
        internal Action<string> Heard;
#endif
        // The window shows another session. This one wakes up with its next call.
        volatile bool left;
        string blind;
        const int UnreadMs=10000,UnreadLogMs=60000;
        long unreadAt=-1,unreadLogged=-1;
        bool blank;
        int looks;
        double lookMs;

        // eyes: throws when there is no picture. busy: the reflex has the ship.
        internal WakeWatch(WakeLink l,Func<Shot> look,Func<bool> reflex,string tabFile){link=l;eyes=look;busy=reflex;tabs=new WakeTabs(tabFile);}

        // The thread that called a tool of this very process, from the request of
        // Codex itself. A helper agent of the pilot is not the pilot.
        internal void Bind(Map meta){
            if(meta==null)return;
            string id=meta.Get("threadId") as string;
            var turn=meta.Get("x-codex-turn-metadata") as Map;
            Guid g;
            if(id!=null && id==thread)left=false;
            if(id==null || id==thread || !Guid.TryParse(id,out g))return;
            if(turn==null || !Equals(turn.Get("thread_source"),"user") || !Equals(turn.Get("thread_id"),id)){
                WakeLog.Write("thread_ignored",new Map{{"reason",turn==null?"no_metadata":"not_the_pilot"}});
                return;
            }
            bool first=thread==null;
            thread=id;
            WakeLog.Write("bound",new Map{{"thread",id}});
            if(!first)return;
            looking=new Thread(LookLoop){IsBackground=true,Name="Wake eyes",Priority=ThreadPriority.BelowNormal};
            writing=new Thread(WriteLoop){IsBackground=true,Name="Wake letters"};
            looking.Start();writing.Start();
        }
        void Blind(string why){
            if(why==blind)return;
            blind=why;
            WakeLog.Write(why==null?"eyes_open":"eyes_shut",new Map{{"reason",why}});
        }
        // Without the table no message about a pilot can come, and nobody would
        // notice: log what was not recognised. Another tab looks just like that.
        void Unread(string lost,long at){
            if(lost==null){unreadAt=-1;return;}
            if(unreadAt<0)unreadAt=at;
            if(at-unreadAt<UnreadMs || unreadLogged>=0 && at-unreadLogged<UnreadLogMs)return;
            unreadLogged=at;
            WakeLog.Write("table_unread",new Map{{"heading",lost},{"forS",(at-unreadAt)/1000}});
        }
        void LookLoop(){
            try{
                if(!HugePanelReader.Ready){Blind("no_references");return;}
                bool away=false;
                while(!stop.IsCancellationRequested){
                    long began=clock.ElapsedMilliseconds;
                    bool close=false;
                    if(left || busy()){
                        // The reflex handles its enemies itself. Not one picture is taken from it.
                        if(!away)WakeLog.Write(left?"asleep":"reflex_has_the_ship");
                        away=true;
                        if(left && OnShut!=null)OnShut(WakeLink.Left);
                    }else{
                        if(away){away=false;rule.Forget();WakeLog.Write("awake");}
                        try{close=Look(began);}
                        catch(OperationCanceledException){Blind("stop_key");}
                        catch(FocusUnavailable){Blind("eve_not_in_front");}
                        catch(InvalidOperationException e){Blind(PilotRpc.Safe(e.Message));}
                        // One bad picture must not end the watch.
                        catch(Exception e){Blind(e.GetType().Name);}
                        if(blind!=null && OnShut!=null)OnShut(blind);
                    }
                    if(rule.Close && close)continue;
                    long rest=(close?rule.Hunting?HuntMs:CloseMs:Keen!=null && Keen()?KeenMs:QuietMs)-(clock.ElapsedMilliseconds-began);
                    if(stop.Token.WaitHandle.WaitOne((int)Math.Max(20,rest)))break;
                }
            }catch(Exception e){WakeLog.Write("watch_failed",new Map{{"reason",e.GetType().Name+" "+PilotRpc.Safe(e.Message)}});}
        }
        // True when the next picture should come soon.
        bool Look(long began){
            long at;
            DateTime utc;
            WakeRule.Look o;
            WakeRule.Event e;
            bool taken=false;
            using(var shot=eyes()){
                at=clock.ElapsedMilliseconds;utc=DateTime.UtcNow;
                o=Read(shot,at,tabs);
                o.Utc=utc;
                Blind(null);
                Unread(o.Blank?null:o.Lost,at);
                if(o.Blank!=blank && (blank=o.Blank))WakeLog.Write("tab_without_pilots",new Map{{"heading",o.Lost}});
                // Nobody asked the reader for a frame that the reflex has meanwhile.
                if(busy())return false;
                e=rule.Observe(o);
                if(OnLook!=null)taken=OnLook(o,shot.Ship,rule);
            }
            looks++;lookMs+=clock.ElapsedMilliseconds-began;
            if(looks%600==0)WakeLog.Write("alive",new Map{{"looks",looks},{"meanMs",Math.Round(lookMs/looks)}});
            if(rule.Present && o.Enemies!=null && o.Enemies.Seen>0 && !rule.Close && tabs.WasRead(o.Tab))tabs.Learn(o.Tab);
            foreach(string note in rule.Notes)WakeLog.Write(note,Facts(o));
            if(e!=null && !taken){
                var facts=Facts(o);
                var letter=new Letter{Event=e,Id="eveos-"+Guid.NewGuid().ToString("N"),Thread=thread,At=at,Utc=utc};
                facts["event"]=letter.Id;facts["kind"]=e.Kind.ToString();facts["capturedUtc"]=ChaseWriter.Stamp(utc);facts["exitS"]=e.ExitS;facts["rows"]=e.Rows;facts["eventM"]=e.NearestM;facts["pilotMps"]=e.SpeedMps;facts["list"]=e.Kind==WakeRule.Kind.WarpEnd?e.List.ToString():null;
                WakeLog.Write("detected",facts);
                letters.Add(letter);
            }
            return rule.Close || rule.Hunting || rule.Warping || o.Speed.Unit==WarpSpeed.Scale.Kilometres || o.Speed.Unit==WarpSpeed.Scale.Au;
        }
        internal static WakeRule.Look Read(Shot s,long at,WakeTabs tabs){
            Rectangle? table;
            PilotRow[] pilots;
            string lost;
            bool more;
            var rows=ChaseRule.Enemies(HugePanelReader.WakeRows(s.Panel,out table,out pilots,out lost,out more));
            string tab=HugePanelReader.OpenTab(s.Panel,table);
            var o=new WakeRule.Look{At=at,Lost=lost,More=more,Pilots=pilots,Enemies=ChaseRule.Presence.Of(rows),Tab=tab,TabShows=tabs.Shows(tab),Speed=HugePanelReader.ReadWarpSpeed(s.Ship)};
            bool known=rows!=null || pilots!=null;
            tabs.Read(known?tab:null,at);
            // A tab on which enemies could be told before is unread now, not blank.
            o.Blank=!known && table.HasValue && !o.TabShows && !tabs.WasRead(tab);
            if(pilots!=null)Count(o);
            return o;
        }
        // Of the pilots only the attack colours count. Without one, those of an unknown colour.
        internal static void Count(WakeRule.Look o){
            var rows=o.Pilots.Where(p=>p.Enemy).ToArray();
            if(o.Unsure=rows.Length==0 && o.Pilots.Any(p=>p.Colour==null))rows=o.Pilots.Where(p=>p.Colour==null).ToArray();
            o.Enemies=ChaseRule.Presence.Of(rows.Select(p=>p.Contact).ToArray());
        }
        static Map Facts(WakeRule.Look o){
            // How many of each colour. The picture of a name stays in memory.
            var pilots=o.Pilots==null?null:o.Pilots.GroupBy(p=>p.Colour==null?"unknown":p.Colour.Name).ToDictionary(g=>g.Key,g=>(object)g.Count());
            return new Map{{"pilots",pilots},{"enemies",o.Enemies==null?null:(object)o.Enemies.Seen},{"nearestM",o.Enemies==null?null:(object)o.Enemies.NearestM},{"longer",o.More?(object)true:null},
                {"tabKnown",o.Tab==null?null:(object)o.TabShows},{"unit",o.Speed.Unit.ToString()},{"mps",o.Speed.Mps}};
        }
        // For the reflex, which has the screen now. Nobody to tell without a thread.
        internal void Say(string text){
            if(thread==null || left)return;
            letters.Add(new Letter{Text=WakeWords.Mark+text,Id="eveos-"+Guid.NewGuid().ToString("N"),Thread=thread,At=clock.ElapsedMilliseconds,Utc=DateTime.UtcNow});
        }
        void WriteLoop(){
            try{
                foreach(var x in letters.GetConsumingEnumerable(stop.Token)){
                    long late=clock.ElapsedMilliseconds-x.At;
                    if(late>link.PatienceMs){WakeLog.Write("expired",new Map{{"event",x.Id},{"lateMs",late}});continue;}
                    string text=x.Text??WakeWords.Say(x.Event,late);
#if BLUEPRINT_TESTS
                    if(Heard!=null){Heard(text);continue;}
#endif
                    WakeLog.Write("sending",new Map{{"event",x.Id},{"text",text},{"lateMs",late}});
                    var o=link.Deliver(x.Thread,text,x.Id,stop.Token);
                    if(o.Reason==WakeLink.Left)left=true;
                    WakeLog.Write(o.Delivered?"accepted":"refused",new Map{{"event",x.Id},{"how",o.How},{"attempts",o.Attempts},{"reason",o.Reason},
                        {"afterMs",clock.ElapsedMilliseconds-x.At}});
                }
            }catch(OperationCanceledException){}
            catch(Exception e){WakeLog.Write("letters_failed",new Map{{"reason",e.GetType().Name+" "+PilotRpc.Safe(e.Message)}});}
        }
        public void Dispose(){
            stop.Cancel();
            if(looking!=null)looking.Join(1500);
            if(writing!=null)writing.Join(1500);
        }
    }

    sealed partial class Server
    {
        WakeWatch wake;
#if WAKE_TESTS
        internal static Func<WakeWatch.Shot> WakeEyes;
#endif
        void WakeOpen(){
            var link=WakeLink.FromEnvironment();
            if(link==null)return;
            Func<WakeWatch.Shot> eyes=null;
#if WAKE_TESTS
            eyes=WakeEyes;
#endif
            if(eyes==null && session.MouseSimulation)return;
            // A handle of its own. It only takes pictures, and only while EVE is in front.
            EveWindow view=null;
            int pid=0;
            wake=new WakeWatch(link,eyes??(()=>{
                var window=session.ScanDevice as EveWindow;
                int now=window==null?0:window.SelectedPid;
                if(now<=0)throw new InvalidOperationException("window_unknown");
                if(view==null || pid!=now){view=new EveWindow(now);pid=now;}
                view.Enter();
                try{
                    view.BeginFrame();
                    if(view.Width!=1920 || view.Height!=1008 || view.Dpi!=120)throw new InvalidOperationException("geometry");
                    return view.CaptureWake(OnTheDuty());
                }catch(InvalidOperationException){
                    // Another character has another title. Begin with a clean handle.
                    var old=view;view=null;old.Leave();
                    throw;
                }finally{if(view!=null)view.Leave();}
            }),()=>directJobs.Busy || directFlying || ReflexFlies(),Path.Combine(Path.GetDirectoryName(LogFiles.DirectoryPath),"wake-tabs.json"));
            WakeDuty(wake);
            WakeLog.Write("ready");
        }
        void WakeDuty(WakeWatch w){
#if REFLEX_PILOT
            w.OnLook=(o,hud,seen)=>{var d=duty;return d!=null && d.Look(o,hud,seen);};
            w.OnShut=why=>{var d=duty;if(d!=null)d.Shut(why);};
            w.Keen=()=>OnDuty;
#endif
        }
        bool OnTheDuty(){
#if REFLEX_PILOT
            return OnDuty;
#else
            return false;
#endif
        }
#if BLUEPRINT_TESTS
        // The same watcher with the eyes of the simulator. Its letters go nowhere.
        internal void BenchWatch(Func<Bitmap> eyes,Action<string> letter,Map meta){
            wake=new WakeWatch(new WakeLink(1,"bench"),()=>{using(var b=eyes())return EveWindow.WakeAreas(b,OnTheDuty());},
                ()=>directJobs.Busy || directFlying || ReflexFlies(),Path.Combine(FightRoot,"wake-tabs.json")){Heard=letter};
            WakeDuty(wake);
            wake.Bind(meta);
        }
        internal void BenchWatchOff(){WakeClose();}
#endif
        internal bool ReflexFlies(){
#if REFLEX_PILOT
            return Fighting;
#else
            return false;
#endif
        }
        void WakeBind(Map request){
            var w=wake;
            if(w==null)return;
            try{w.Bind(request.Get("_meta") as Map);}
            catch(Exception e){WakeLog.Write("bind_failed",new Map{{"reason",e.GetType().Name}});}
        }
        void WakeClose(){var w=wake;wake=null;if(w!=null)w.Dispose();}
    }
}
#endif
