using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // The operator flies, this program writes down what a skill would press:
    // ChaseRule here, HoldDistance in HoldWatch.cs.
    // Nothing here can press it: no Win32 calls and none of the classes that own
    // the mouse or the keyboard are compiled in. Pictures come over a private
    // pipe from EveOS.Capture.exe, whose three tools only look.
    sealed class ChaseFrame
    {
        internal int N;
        // Start of the capture. At is on the clock of the rule.
        internal DateTime Utc;
        internal long At;
        // Null for a recording, where nobody was waiting for the answer.
        internal Stopwatch Age;
        // As they came: 1 cards, 2 Selected Item and Overview, 3 ship HUD.
        internal byte[][] Png;
        // A picture of the whole client was being taken at that moment.
        internal bool Beside;
        internal string Cursor;
    }

    abstract class ChaseFrames : IDisposable
    {
        // Why there was no frame. Null after a frame.
        internal string Blocked;
        internal bool Ended;
        internal virtual int PollMs {get{return 500;}}
        internal abstract ChaseFrame Next();
        // A picture of the whole client for a human, null when there is none.
        internal virtual byte[] Whole(){return null;}
        public virtual void Dispose(){}
    }

    // A saved recording through the same loop, with its recorded times.
    sealed class SavedFrames : ChaseFrames
    {
        readonly IEnumerator<ChaseSight.Entry> entries;
        internal SavedFrames(string dir){entries=ChaseSight.Recording(dir).GetEnumerator();}
        internal override ChaseFrame Next(){
            if(!entries.MoveNext()){Ended=true;return null;}
            var e=entries.Current;
            var line=Json.Parse(e.Line).AsMap();
            string cursor=(string)line["cursor"];
            return new ChaseFrame{N=e.N,At=e.At,Cursor=cursor,
                Utc=DateTime.Parse((string)Json.Parse(cursor).AsMap()["sampledUtc"],CultureInfo.InvariantCulture,DateTimeStyles.AdjustToUniversal),
                Png=new[]{1,2,3}.Select(i=>File.ReadAllBytes(e.Files+"-"+i+".png")).ToArray()};
        }
        public override void Dispose(){entries.Dispose();}
    }

    // One EveOS.Capture.exe. Refuses a server that offers anything but looking.
    class CaptureLink : IDisposable
    {
        internal sealed class Refused : Exception {internal Refused(string reason):base(reason){}}
        static readonly string[] tools={"get_cursor","get_window","screenshot"};
        readonly string exe;
        readonly bool quiet;
        Process server;
        int id;
        internal CaptureLink(string path,bool low=false){exe=path;quiet=low;}

        Map Rpc(string method,object args){
            bool notify=method.StartsWith("notifications/",StringComparison.Ordinal);
            var request=new Map{{"jsonrpc","2.0"},{"method",method},{"params",args}};
            if(!notify)request.Add("id",++id);
            server.StandardInput.WriteLine(Json.Encode(request));
            server.StandardInput.Flush();
            if(notify)return null;
            var pending=server.StandardOutput.ReadLineAsync();
            if(!pending.Wait(10000))throw new TimeoutException("capture_timeout");
            if(pending.Result==null)throw new IOException("capture_closed");
            var reply=Json.Parse(pending.Result).AsMap();
            if(reply.ContainsKey("error") || !Equals(reply.Get("id"),id))throw new IOException("capture_protocol");
            return reply["result"].AsMap();
        }
        internal virtual void Open(){
            if(server!=null)return;
            server=Process.Start(new ProcessStartInfo(exe,"--capture"){UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardInput=true,RedirectStandardOutput=true,StandardOutputEncoding=new UTF8Encoding(false)});
            if(quiet)server.PriorityClass=ProcessPriorityClass.BelowNormal;
            Rpc("initialize",new {protocolVersion="2025-06-18",capabilities=new {},clientInfo=new {name="ChaseWatch",version="1"}});
            Rpc("notifications/initialized",new {});
            var names=((object[])Rpc("tools/list",new {})["tools"]).Select(t=>(string)t.AsMap()["name"]).OrderBy(n=>n,StringComparer.Ordinal);
            if(!names.SequenceEqual(tools))throw new InvalidDataException("not_capture_only");
        }
        // The first block is the text with the facts, pictures follow it.
        internal virtual object[] Call(string tool,object args){
            if(!tools.Contains(tool))throw new InvalidOperationException("unexpected_tool");
            Open();
            var result=Rpc("tools/call",new {name=tool,arguments=args});
            var content=(object[])result["content"];
            var facts=Json.Parse((string)content[0].AsMap()["text"]).AsMap();
            if(Equals(result.Get("isError"),true))throw new Refused(facts.Get("reason") as string??"capture_refused");
            content[0]=facts;
            return content;
        }
        internal virtual void Close(){
            var old=server;server=null;
            if(old==null)return;
            using(old){
                try{old.StandardInput.Close();}catch(IOException){}
                // Only ever the process started above.
                if(!old.WaitForExit(2000))try{old.Kill();}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
            }
        }
        public void Dispose(){Close();}
    }

    sealed class LiveFrames : ChaseFrames
    {
        internal const int Width=1920,Height=1008,Dpi=120;
        static readonly KeyValuePair<string,Rectangle>[] areas={
            new KeyValuePair<string,Rectangle>("Cards",HugePanelReader.CardArea),
            new KeyValuePair<string,Rectangle>("Panel",ChaseSight.PanelArea),
            new KeyValuePair<string,Rectangle>("Ship",HugePanelReader.ShipArea)};
        static readonly object request=new {format="png",regions=areas.Select(a=>new {name=a.Key,
            x=a.Value.X,y=a.Value.Y,width=a.Value.Width,height=a.Value.Height}).ToArray()};
        readonly CaptureLink link,second;
        readonly Stopwatch clock=new Stopwatch();
        bool watching;
        int n;
        internal LiveFrames(CaptureLink main,CaptureLink whole){link=main;second=whole;}

        // Null when the client can be read. Only looks, never activates it.
        string Window(){
            var w=((Map)link.Call("get_window",new {})[0]).Get("window") as Map;
            if(w==null || !Equals(w.Get("found"),true)){
                // A capture stays with the client it saw first. Forget it.
                link.Close();
                return "client_not_found";
            }
            if(Equals(w.Get("ambiguous"),true))return "several_clients";
            if(Equals(w.Get("minimized"),true))return "minimized";
            if(!Equals(w.Get("active"),true))return "not_active";
            return Geometry(w.Get("width"),w.Get("height"),w.Get("dpi"));
        }
        static string Geometry(object w,object h,object dpi){
            return Equals(w,Width) && Equals(h,Height) && Equals(dpi,Dpi)?null:"geometry "+w+"x"+h+" dpi "+dpi;
        }
        internal override ChaseFrame Next(){
            try{
                if(!watching && (Blocked=Window())!=null)return null;
                var cursor=(Map)link.Call("get_cursor",new {})[0];
                if(!clock.IsRunning)clock.Start();
                // Taken before the request: the age is never understated.
                var age=Stopwatch.StartNew();
                long at=clock.ElapsedMilliseconds;
                var utc=DateTime.UtcNow;
                var reply=link.Call("screenshot",request);
                var facts=(Map)reply[0];
                Blocked=Geometry(facts.Get("clientWidth"),facts.Get("clientHeight"),facts.Get("dpi"));
                if(Blocked!=null){watching=false;return null;}
                if(reply.Length!=areas.Length+1)throw new IOException("capture_images");
                watching=true;
                return new ChaseFrame{N=++n,Utc=utc,At=at,Age=age,Cursor=Json.Encode(cursor),
                    Png=reply.Skip(1).Select(i=>Convert.FromBase64String((string)i.AsMap()["data"])).ToArray()};
            }catch(CaptureLink.Refused e){
                // The operator holds Esc in the game. The next picture is fine.
                if(e.Message=="cancelled"){Blocked="escape_held";return null;}
                watching=false;Blocked=e.Message;
                try{Blocked=Window()??e.Message;}
                catch(Exception again){if(!Lost(again))throw;}
                link.Close();
                return null;
            }catch(Exception e){
                if(!Lost(e))throw;
                watching=false;Blocked="capture "+e.Message;link.Close();
                return null;
            }
        }
        static bool Lost(Exception e){
            return e is IOException || e is TimeoutException || e is CaptureLink.Refused || e is AggregateException;
        }
        internal override int PollMs {get{return Blocked=="escape_held"?100:700;}}
        // Runs on its own thread with its own process: the old recorder lost
        // about 300 ms on every frame that had a whole picture beside it.
        internal override byte[] Whole(){
            if(second==null)return null;
            try{
                var reply=second.Call("screenshot",new {format="jpeg"});
                return Convert.FromBase64String((string)reply[1].AsMap()["data"]);
            }catch(Exception e){
                if(!Lost(e))throw;
                second.Close();
                return null;
            }
        }
        public override void Dispose(){link.Close();if(second!=null)second.Close();}
    }

    // All disk work. Pictures wait in a short queue and are dropped when it is
    // full, lines of the decision log are never dropped.
    sealed class ChaseWriter : IDisposable
    {
        // About 40 s of frames, 25 MB.
        internal const int Limit=120;
        const long MinFree=700L*1024*1024;
        readonly Queue<KeyValuePair<bool,Action>> queue=new Queue<KeyValuePair<bool,Action>>();
        readonly Thread thread;
        readonly StreamWriter log,decisions;
        readonly bool pictures;
        // The tests make the disk slow with it.
        readonly Action before;
        int waiting;
        bool closed;
        internal readonly string Folder;
        internal int Saved,Dropped,WholeSaved,WholeDropped;
        internal string Trouble;

        internal ChaseWriter(string folder,bool save,Action slow=null){
            Folder=folder;pictures=save;before=slow;
            Directory.CreateDirectory(folder);
            decisions=new StreamWriter(Path.Combine(folder,"decisions.jsonl"),false,new UTF8Encoding(false)){AutoFlush=true};
            if(save)log=new StreamWriter(Path.Combine(folder,"log.jsonl"),false,new UTF8Encoding(false)){AutoFlush=true};
            thread=new Thread(Work){Name="chase files",IsBackground=true,Priority=ThreadPriority.BelowNormal};
            thread.Start();
        }
        bool Add(bool picture,Action job){
            lock(queue){
                if(closed || picture && waiting>=Limit)return false;
                if(picture)waiting++;
                queue.Enqueue(new KeyValuePair<bool,Action>(picture,job));
                Monitor.Pulse(queue);
                return true;
            }
        }
        void Work(){
            while(true){
                KeyValuePair<bool,Action> job;
                lock(queue){
                    while(queue.Count==0){if(closed)return;Monitor.Wait(queue);}
                    job=queue.Dequeue();
                    if(job.Key)waiting--;
                }
                if(before!=null)before();
                job.Value();
            }
        }
        // A full disk must not end the observation.
        bool Try(Action write,bool picture){
            try{
                if(picture && new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Folder))).AvailableFreeSpace<MinFree)
                    throw new IOException("low_disk");
                write();
                return true;
            }catch(Exception e){
                Trouble=Trouble??e.Message;
                return false;
            }
        }
        // False when the files of this frame will not exist.
        internal bool Frame(ChaseFrame f){
            if(!pictures)return false;
            bool taken=Add(true,()=>{
                string file=Path.Combine(Folder,f.N.ToString("0000"));
                // The order of the fields is what the replay looks for.
                string line=Json.Encode(new {cursor=f.Cursor,t=f.Utc.ToLocalTime().ToString("HH:mm:ss.fff",CultureInfo.InvariantCulture),
                    capturedUtc=Stamp(f.Utc),atMs=f.At,n=f.N});
                bool done=Try(()=>{
                    for(int i=0;i<f.Png.Length;i++)File.WriteAllBytes(file+"-"+(i+1)+".png",f.Png[i]);
                    log.WriteLine(line);
                },true);
                if(done)Interlocked.Increment(ref Saved);
                else{
                    Interlocked.Increment(ref Dropped);
                    for(int i=1;i<=f.Png.Length;i++){string half=file+"-"+i+".png";Try(()=>File.Delete(half),false);}
                }
            });
            if(!taken)Interlocked.Increment(ref Dropped);
            return taken;
        }
        internal void Whole(int n,byte[] jpeg){
            if(!pictures)return;
            if(!Add(true,()=>{
                if(Try(()=>File.WriteAllBytes(Path.Combine(Folder,n.ToString("0000")+"-full.jpg"),jpeg),true))WholeSaved++;
                else Interlocked.Increment(ref WholeDropped);
            }))Interlocked.Increment(ref WholeDropped);
        }
        internal void Line(object facts){Add(false,()=>Try(()=>decisions.WriteLine(Json.Encode(facts)),false));}
        internal static string Stamp(DateTime utc){return utc.ToString("O",CultureInfo.InvariantCulture);}
        // Everything accepted is written before the counts are final.
        internal void Finish(){
            lock(queue){closed=true;Monitor.PulseAll(queue);}
            thread.Join();
        }
        // The last line needs the final counts, so it is written after Finish.
        internal void Last(object facts){Try(()=>decisions.WriteLine(Json.Encode(facts)),false);}
        public void Dispose(){
            Finish();
            decisions.Dispose();
            if(log!=null)log.Dispose();
        }
    }

    // The loop around a skill that only watches. The skill gives the decision
    // and its words, everything else is the same for all of them.
    abstract class FrameWatch
    {
        // The pace of the recordings the rule was written on.
        internal const int PeriodMs=240,WholeMs=1200,PatienceMs=600000,LostLimit=90;
        internal readonly ManualResetEvent Stop=new ManualResetEvent(false);
        internal string StopFile;
        internal int PatientMs=PatienceMs;
        internal Action<string> Say=Console.WriteLine;
        // The tests break a decision with it.
        internal Action<ChaseFrame> Before=null;

        internal int Frames,Failed,Nothing;
        internal readonly List<long> Intervals=new List<long>(),Ages=new List<long>();
        internal readonly List<double> Decisions=new List<double>();
        internal readonly SortedDictionary<string,int> Made=new SortedDictionary<string,int>(StringComparer.Ordinal),
            Unread=new SortedDictionary<string,int>(StringComparer.Ordinal),Why=new SortedDictionary<string,int>(StringComparer.Ordinal);
        int latest;
        // Two captures at once may slow each other. The log shows which frames.
        volatile bool wholeNow;

        // What the skill was told, for the first line of the log.
        protected abstract Map Order();
        // The decision, and nothing else: this is what is timed.
        protected abstract void Think(ChaseSight.Reading r,Bitmap ship);
        // Afterwards: the decision into the line of this frame and to the operator.
        protected abstract void Tell(ChaseFrame f,Map line);

        // The last frame was seen, the log is still open.
        protected virtual void Close(ChaseWriter files){}

        // The first reading compiles the readers. Nobody should wait for that.
        internal static void Warm(){
            using(var a=new Bitmap(580,140))using(var b=new Bitmap(544,610))using(var c=new Bitmap(640,406))ChaseSight.Read(a,b,c,0);
        }

        protected static void Count(IDictionary<string,int> to,string key){int old;to.TryGetValue(key,out old);to[key]=old+1;}
        internal static string Clock(DateTime utc){return utc.ToLocalTime().ToString("HH:mm:ss.f",CultureInfo.InvariantCulture);}

        static object Facts(ChaseSight.Reading r){
            var o=r.Seen;
            // A null stays null. All rows, also those without an enemy icon.
            return new {mode=o.Mode,caption=o.Caption.ToString(),stopping=o.Stopping,issue=r.Panel.Issue,rangeKm=o.RangeKm,rangeM=o.RangeM,ownMps=o.OwnMps,
                mwdOn=o.MwdOn,mwdGlow=Math.Round(r.Glow,1),scrambled=o.Scrambled,capacitorPct=o.CapacitorPct,
                rows=r.Panel.Contacts==null?null:r.Panel.Contacts.Select(c=>new {y=c.Row,icon=c.Icon.ToString(),
                    enemy=c.Hostile,immobile=c.Immobile,bracket=c.Bracket.ToString(),selected=c.Selected,inCaption=c.InCaption,distanceM=c.Distance,velocityMps=c.Velocity,radialMps=c.Radial}).ToArray(),
                cards=o.Cards==null?null:o.Cards.Select(c=>new {slot=c.Slot,active=c.Active,distanceM=c.Distance,covered=c.Covered}).ToArray()};
        }
        // What could not be read, and on frames without anything at all why.
        void Missing(ChaseSight.Reading r){
            var o=r.Seen;
            if(o.Rows==null)Count(Unread,"overview");
            if(o.Mode==null && o.Caption==HugePanelReader.CaptionState.Unread)Count(Unread,"order");
            if(!o.OwnMps.HasValue)Count(Unread,"own_speed");
            if(!o.MwdOn.HasValue)Count(Unread,"mwd");
            if(o.Rows!=null || o.Mode!=null || o.OwnMps.HasValue || o.Cards!=null && o.Cards.Length>0)return;
            Nothing++;
            // The HUD reader names its reason, Overview has only this one.
            Count(Why,"overview_columns_not_found + "+(r.Panel.Issue??"hud_unread"));
        }
        static Bitmap Decode(byte[] png,Size size){
            // GDI+ reads from the stream later. The picture keeps it alive.
            var image=new Bitmap(new MemoryStream(png,false));
            if(image.Size==size)return image;
            image.Dispose();
            throw new InvalidDataException("region_size");
        }
        // Whatever breaks on one frame, the recording goes on with the next.
        // Keep the frame and the place of the error, they are the evidence.
        void Decide(ChaseFrame f,ChaseWriter files){
            bool? saved=null;
            try{Decide(f,files,ref saved);}
            catch(Exception e){
                Failed++;
                files.Line(new {type="frame",n=f.N,utc=ChaseWriter.Stamp(f.Utc),atMs=f.At,error=Name(e),stack=e.StackTrace,saved=saved??files.Frame(f)});
                Say(Clock(f.Utc)+"  кадр "+f.N+" не разобран, наблюдаю дальше: "+Name(e));
            }
        }
        static string Name(Exception e){return e.GetType().Name+": "+e.Message;}
        void Decide(ChaseFrame f,ChaseWriter files,ref bool? kept){
            var watch=Stopwatch.StartNew();
            ChaseSight.Reading r;
            if(Before!=null)Before(f);
            using(var cards=Decode(f.Png[0],HugePanelReader.CardArea.Size))
            using(var panel=Decode(f.Png[1],ChaseSight.PanelArea.Size))
            using(var ship=Decode(f.Png[2],HugePanelReader.ShipArea.Size))
            {
                r=ChaseSight.Read(cards,panel,ship,f.At);
                Think(r,ship);
            }
            double spent=watch.Elapsed.TotalMilliseconds;
            long? age=f.Age==null?(long?)null:f.Age.ElapsedMilliseconds;
            // The decision is made. Everything below is bookkeeping.
            Decisions.Add(spent);
            if(age.HasValue)Ages.Add(age.Value);
            bool saved=files.Frame(f);
            kept=saved;
            var line=new Map{{"type","frame"},{"n",f.N},{"utc",ChaseWriter.Stamp(f.Utc)},{"atMs",f.At},{"ageMs",age},{"decisionMs",Math.Round(spent,1)},
                {"wholeBeside",f.Beside},{"saved",saved},{"read",Facts(r)}};
            Tell(f,line);
            files.Line(line);
            Missing(r);
        }

        // Pictures of the whole client, never on the way of a decision.
        void Wholes(ChaseFrames source,ChaseWriter files,WaitHandle end){
            int last=0;
            while(!end.WaitOne(WholeMs)){
                int n=Volatile.Read(ref latest);
                if(n==last)continue;
                last=n;
                wholeNow=true;
                byte[] jpeg;
                try{jpeg=source.Whole();}
                catch(Exception e){
                    files.Line(new {type="whole_error",utc=ChaseWriter.Stamp(DateTime.UtcNow),error=Name(e),stack=e.StackTrace});
                    continue;
                }finally{wholeNow=false;}
                if(jpeg!=null)files.Whole(n,jpeg);
            }
        }

        // Returns why it ended. seconds counts observation, not waiting.
        internal string Run(ChaseFrames source,ChaseWriter files,int seconds,bool live){
            string reason="error";
            var start=new Map{{"type","start"},{"utc",ChaseWriter.Stamp(DateTime.UtcNow)}};
            foreach(var fact in Order())start.Add(fact.Key,fact.Value);
            foreach(var fact in new Map{{"reader",HugePanelReader.MotionReaderVersion},{"periodMs",live?PeriodMs:0},{"live",live},{"input","none"}})start.Add(fact.Key,fact.Value);
            files.Line(start);
            using(var end=new ManualResetEvent(false)){
                Task wholes=live?Task.Factory.StartNew(()=>Wholes(source,files,end),TaskCreationOptions.LongRunning):null;
                try{reason=Loop(source,files,seconds,live);}
                catch(Exception e){
                    reason="error "+Name(e);
                    files.Line(new {type="error",utc=ChaseWriter.Stamp(DateTime.UtcNow),error=Name(e),stack=e.StackTrace});
                }
                finally{
                    end.Set();
                    if(wholes!=null)try{wholes.Wait();}catch(AggregateException e){files.Trouble=files.Trouble??e.GetBaseException().Message;}
                }
            }
            Close(files);
            files.Finish();
            files.Last(new {type="end",utc=ChaseWriter.Stamp(DateTime.UtcNow),reason,frames=Frames,failed=Failed,
                intervalMs=Spread(Intervals.Select(x=>(double)x)),ageMs=Spread(Ages.Select(x=>(double)x)),decisionMs=Spread(Decisions),
                proposals=Made,unread=Unread,nothingRead=Nothing,nothingWhy=Why,
                framesSaved=files.Saved,framesDropped=files.Dropped,wholeSaved=files.WholeSaved,wholeDropped=files.WholeDropped,trouble=files.Trouble});
            return reason;
        }
        string Loop(ChaseFrames source,ChaseWriter files,int seconds,bool live){
            string told=null;
            var watched=new Stopwatch();
            var idle=Stopwatch.StartNew();
            var pace=new Stopwatch();
            long? before=null;
            int lost=0;
            while(true){
                if(Stop.WaitOne(0))return "ctrl_c";
                if(StopFile!=null && File.Exists(StopFile))return "stop_file";
                if(live && watched.ElapsedMilliseconds>=seconds*1000L)return "time_limit";
                pace.Restart();
                bool beside=wholeNow;
                ChaseFrame f;
                try{f=source.Next();lost=0;}
                catch(Exception e){
                    // A server that offers more than looking ends the run, and
                    // so does an error that does not pass for about a minute.
                    if(!live || e is InvalidDataException || ++lost>=LostLimit)throw;
                    Failed++;before=null;
                    files.Line(new {type="capture_error",utc=ChaseWriter.Stamp(DateTime.UtcNow),error=Name(e),stack=e.StackTrace});
                    Stop.WaitOne(source.PollMs);
                    continue;
                }
                if(f!=null)f.Beside=beside || wholeNow;
                if(f==null){
                    if(source.Ended)return "recording_end";
                    // Esc in the game costs one picture and is no reason to wait.
                    if(source.Blocked!="escape_held"){
                        if(watched.IsRunning || told==null)idle.Restart();
                        watched.Stop();before=null;
                        if(told!=source.Blocked){
                            told=source.Blocked;
                            files.Line(new {type="wait",utc=ChaseWriter.Stamp(DateTime.UtcNow),reason=told});
                            Say(Clock(DateTime.UtcNow)+"  жду: "+ChaseWords.Wait(told));
                        }
                        if(idle.ElapsedMilliseconds>=PatientMs)return "waited_too_long";
                    }
                    Stop.WaitOne(source.PollMs);
                    continue;
                }
                watched.Start();
                if(told!=null || Frames==0){
                    told=null;
                    files.Line(new {type="watch",utc=ChaseWriter.Stamp(f.Utc),n=f.N});
                    if(live)Say(Clock(f.Utc)+"  наблюдаю");
                }
                Frames++;
                if(before.HasValue)Intervals.Add(f.At-before.Value);
                before=f.At;
                Volatile.Write(ref latest,f.N);
                Decide(f,files);
                if(live)Stop.WaitOne((int)Math.Max(0,PeriodMs-pace.ElapsedMilliseconds));
            }
        }

        internal static object Spread(IEnumerable<double> values){
            var v=values.OrderBy(x=>x).ToArray();
            if(v.Length==0)return null;
            return new {median=Math.Round(At(v,.5),1),p95=Math.Round(At(v,.95),1),max=Math.Round(v.Last(),1)};
        }
        static double At(double[] sorted,double share){return sorted[Math.Max(0,(int)Math.Ceiling(sorted.Length*share)-1)];}
        static string Two(IEnumerable<double> values){
            var v=values.OrderBy(x=>x).ToArray();
            return v.Length==0?"нет":"медиана "+At(v,.5).ToString("0")+", p95 "+At(v,.95).ToString("0")+" мс";
        }
        static string List(IDictionary<string,int> d){return d.Count==0?"нет":String.Join(", ",d.Select(x=>x.Key+" "+x.Value));}
        internal virtual void Summary(string reason,ChaseWriter files){
            Say("");
            Say("Итог: "+ChaseWords.End(reason)+". Ввода в игру не было.");
            Say("Кадры: "+Frames+(Failed>0?", не разобраны "+Failed:"")+". Интервал: "+Two(Intervals.Select(x=>(double)x))+
                ". Возраст к решению: "+Two(Ages.Select(x=>(double)x))+". Разбор кадра: "+Two(Decisions)+".");
            Say("Предложения: "+Made.Values.Sum()+". "+List(Made));
            Say("Кадры, где не прочитано ничего: "+Nothing+(Nothing>0?". "+List(Why):""));
            Say("Не прочитано по частям: "+List(Unread));
            Say("Файлы: кадров записано "+files.Saved+", пропущено "+files.Dropped+", полных снимков "+files.WholeSaved+", пропущено "+files.WholeDropped+
                (files.Trouble==null?"":". Ошибка записи: "+files.Trouble));
            Say(files.Folder);
        }

        // What every observer does once its own options are read.
        protected static int Observe(bool check,string replay,bool save,bool whole,int seconds,string heading,Func<FrameWatch> make){
            string home=AppDomain.CurrentDomain.BaseDirectory,capture=Path.Combine(home,"capture-0.1.1","EveOS.Capture.exe");
            string root=Path.GetFullPath(Path.Combine(home,"..",".local","chase"));
            // Without its references the reader answers null to everything.
            if(!HugePanelReader.Ready || !HugePanelReader.GridReady){
                Console.Error.WriteLine("Нет локальных эталонов чтения (huge-hud\\samples). Наблюдение не начато.");
                return 1;
            }
            try{
                if(check){
                    using(var link=new CaptureLink(capture))link.Open();
                    Console.WriteLine("Готово: эталоны на месте, сервер захвата умеет только смотреть. Окно игры не запрашивалось.");
                    return 0;
                }
                Directory.CreateDirectory(root);
                Warm();
                var watch=make();
                watch.StopFile=Path.Combine(root,"stop");
                // Left over from the last run.
                File.Delete(watch.StopFile);
                ConsoleCancelEventHandler stop=(sender,e)=>{e.Cancel=true;watch.Stop.Set();};
                Console.CancelKeyPress+=stop;
                using(var source=replay!=null?(ChaseFrames)new SavedFrames(replay):
                    new LiveFrames(new CaptureLink(capture),save && whole?new CaptureLink(capture,true):null))
                using(var files=new ChaseWriter(Path.Combine(root,(replay==null?"watch-":"replay-")+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff",CultureInfo.InvariantCulture)),save)){
                    Console.WriteLine(heading+". Только наблюдение, ввода в игру нет.");
                    if(replay==null)Console.WriteLine("Открой окно EVE. Запись "+seconds+" с полёта. Остановка: Ctrl+C или файл "+watch.StopFile);
                    string reason=watch.Run(source,files,seconds,replay==null);
                    watch.Summary(reason,files);
                    return reason.StartsWith("error",StringComparison.Ordinal) || files.Trouble!=null || watch.Failed>0?1:0;
                }
            }catch(Exception e){
                Console.Error.WriteLine(e.GetBaseException().Message);
                return 1;
            }
        }
    }

    // The rule about being chased, see ChaseRule.
    sealed class ChaseWatch : FrameWatch
    {
        readonly ChaseRule rule;
        readonly ChaseRule.Intent intent;
        ChaseRule.Proposal made;
        internal ChaseWatch(ChaseRule.Intent order){intent=order;rule=new ChaseRule(order);}
        protected override Map Order(){
            return new Map{{"limitKm",intent.LimitM/1000},{"cruiseMps",intent.CruiseMps},{"cruiseGiven",intent.CruiseKnown},{"propulsion",intent.Propulsion.ToString()}};
        }
        protected override void Think(ChaseSight.Reading r,Bitmap ship){made=rule.Observe(r.Seen);}
        protected override void Tell(ChaseFrame f,Map line){
            line.Add("decision",made.Report());
            line.Add("threat",rule.TakeRecords().Where(x=>x.Kind==ChaseRule.Kind.Threat).Select(x=>new {enemyRef=x.Enemy,before=x.Before}).ToArray());
            if(made.Act==ChaseRule.Act.None)return;
            Count(Made,made.Act+" "+made.Reason);
            Say(Clock(f.Utc)+"  "+ChaseWords.Proposal(made,intent.Propulsion==ChaseRule.Propulsion.Afterburner)+"  (кадр "+f.N+")");
        }

        static int Usage(){
            Console.Error.WriteLine(@"Watch-Chase.cmd [--seconds 1..3600] [--km 1..500] [--cruise 20..3000] [--module mwd|ab] [--no-whole] [--no-frames] [--check] [--replay <папка записи>]");
            return 2;
        }
        static int Main(string[] args){
            Console.OutputEncoding=new UTF8Encoding(false);
            int seconds=300,km=30,number;
            bool check=false,save=true,whole=true;
            string replay=null;
            int? cruise=null;
            var propulsion=ChaseRule.Propulsion.Unknown;
            for(int i=0;i<args.Length;i++){
                bool value=i+1<args.Length;
                if(args[i]=="--check")check=true;
                else if(args[i]=="--no-frames")save=false;
                else if(args[i]=="--no-whole")whole=false;
                else if(args[i]=="--seconds" && value && int.TryParse(args[++i],out seconds) && seconds>=1 && seconds<=3600){}
                else if(args[i]=="--km" && value && int.TryParse(args[++i],out km) && km>=1 && km<=500){}
                else if(args[i]=="--cruise" && value && int.TryParse(args[++i],out number) && number>=ChaseSight.MinCruise && number<=ChaseSight.MaxCruise)cruise=number;
                else if(args[i]=="--module" && value && ChaseSight.Propulsion(args[++i]).HasValue)propulsion=ChaseSight.Propulsion(args[i]).Value;
                else if(args[i]=="--replay" && value && Directory.Exists(args[++i]))replay=args[i];
                else return Usage();
            }
            return Observe(check,replay,save,whole,seconds,
                "Правило преследования, предел "+km+" км, корабль без ускорения "+(cruise??ChaseSight.CruiseMps)+" м/с"+
                    (cruise.HasValue?"":", пока не измерено другое")+". Модуль ускорения: "+(propulsion==ChaseRule.Propulsion.Afterburner?"форсаж":propulsion==ChaseRule.Propulsion.Mwd?"MWD":"не указан"),
                ()=>new ChaseWatch(ChaseSight.Intent(km,cruise,propulsion)));
        }
    }

    // Plain words for the console. The log keeps the codes.
    static class ChaseWords
    {
        static readonly CultureInfo ru=CultureInfo.GetCultureInfo("ru-RU");
        static readonly Dictionary<string,string> why=new Dictionary<string,string>{
            {"no_keep_order","он догоняет, а Keep at Range не задан"},
            {"order_on_other","приказ стоит на другом враге"},
            {"keep_target_unknown","неясно, на ком стоит Keep at Range"},
            {"outrun","курс от него, но без MWD не уйти"},
            {"next_cycle","цикл MWD закончился, он всё ещё близко"},
            {"not_locked","он догоняет, но не захвачен"},
            {"between_enemies","уход от одного ведёт к другому"},
            {"range_below_limit","дистанция Keep at Range меньше предела"},
            {"keep_not_allowed","Keep at Range запрещён поручением"},
            {"mwd_not_allowed","MWD запрещён поручением"},
            {"scrambled","MWD заблокирован врагом"},
            {"capacitor_low","мало энергии для MWD"},
            {"mwd_auto_repeat","MWD горит дольше цикла, похоже включён Auto Repeat"},
            {"mwd_keeps_running","все далеко, а MWD продолжает гореть"},
            {"manual_course","он догоняет, а корабль ведут вручную. Keep at Range сбросил бы курс"},
            {"threat_present","в Overview враги"}};
        static string Text(IDictionary<string,string> words,string code){string s;return code!=null && words.TryGetValue(code,out s)?s:code;}
        internal static bool Knows(string reason){return why.ContainsKey(reason);}
        static string Km(int m){return (m/1000.0).ToString(m>=10000?"0":"0.0",ru)+" км";}
        // The rule calls every module MWD. The operator sees the own one.
        internal static string Proposal(ChaseRule.Proposal p,bool afterburner=false){
            string words=Words(p);
            return afterburner?words.Replace("MWD","форсаж"):words;
        }
        static string Words(ChaseRule.Proposal p){
            string act=p.Act==ChaseRule.Act.Keep?"KEEP по карточке "+(p.Slot+1)+" справа":
                p.Act==ChaseRule.Act.Mwd?"MWD":"СКАЗАТЬ ПИЛОТУ";
            var facts=new List<string>();
            var all=p.Reason=="threat_present"?p.Threats:null;
            if(all!=null){
                facts.Add("всего "+all.Seen);
                if(all.Structures>0)facts.Add("сооружений "+all.Structures);
                if(all.NearestM.HasValue)facts.Add("ближний "+Km(all.NearestM.Value));
                if(all.DistanceUnread>0)facts.Add("без дистанции "+all.DistanceUnread);
                if(all.Targeting+all.Aggressing>0)facts.Add("целятся или стреляют "+(all.Targeting+all.Aggressing));
                return act+": "+Text(why,p.Reason)+", "+String.Join(", ",facts);
            }
            if(p.DistanceM.HasValue)facts.Add("враг "+Km(p.DistanceM.Value));
            if(p.ClosingMps>0)facts.Add("сближение "+p.ClosingMps+" м/с");
            else if(p.ClosingMps<0)facts.Add("отходит "+-p.ClosingMps+" м/с");
            if(p.EnemyMps.HasValue)facts.Add("его скорость "+p.EnemyMps+" м/с");
            return act+": "+Text(why,p.Reason)+(facts.Count==0?"":". "+Char.ToUpper(facts[0][0],ru)+String.Join(", ",facts).Substring(1));
        }
        static readonly Dictionary<string,string> wait=new Dictionary<string,string>{
            {"client_not_found","окно EVE не найдено"},{"several_clients","открыто несколько клиентов EVE, выбери один"},
            {"minimized","окно EVE свёрнуто"},{"not_active","окно EVE не активно"}};
        internal static string Wait(string reason){
            if(reason!=null && reason.StartsWith("geometry ",StringComparison.Ordinal))
                return "размер окна "+reason.Substring(9)+", нужен "+LiveFrames.Width+"x"+LiveFrames.Height+" dpi "+LiveFrames.Dpi;
            return Text(wait,reason);
        }
        static readonly Dictionary<string,string> ends=new Dictionary<string,string>{
            {"ctrl_c","остановлено с клавиатуры"},{"stop_file","остановлено файлом stop"},{"time_limit","время вышло"},
            {"recording_end","запись закончилась"},{"waited_too_long","10 минут без окна EVE"}};
        internal static string End(string reason){return Text(ends,reason);}
    }
}
