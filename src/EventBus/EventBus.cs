using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // There is no command consumer on this bus. Publishers are internal to Flight.
    sealed class EventBus
    {
        internal static readonly string[] Topics={"mission.accepted","mission.started","mission.closed",
            "pilot.report","pilot.needs_help","pilot.hint_accepted","control.revoked",
            "hud.alert","hud.changed","drone.changed","scan.threat","sensor.stopped"};
        readonly object gate=new object();
        readonly string busId=Guid.NewGuid().ToString("N");
        readonly Func<long> clock;
        readonly Map config;
        internal readonly bool TelegramReview;
        internal readonly OperatorInbox Inbox;
        internal EventBus PrivateChannel(){return new EventBus(config,clock);}
        readonly int capacity;
        readonly long retentionMs;
        readonly HashSet<string> defaults;
        readonly Dictionary<string,int> ttl=new Dictionary<string,int>();
        readonly Queue<Entry> journal=new Queue<Entry>();
        readonly Queue<object> results=new Queue<object>();
        readonly Dictionary<string,Sample> sensors=new Dictionary<string,Sample>();
        readonly Dictionary<string,object> alarms=new Dictionary<string,object>();
        readonly Dictionary<string,object> review=new Dictionary<string,object>();
        internal bool ReviewEnabled {get;set;}
        string mission,run;
        long seq;
        bool started,revoked,stopping,stopped;
        object lastReport;
        sealed class Entry
        {
            internal long Number,At;
            internal object Metadata;
            internal string Topic,Id;
            internal object Envelope;
        }
        sealed class Sample
        {
            internal long At;
            internal object Data;
            internal string Key,ObservedUtc;
        }
        internal static EventBus Load()
        {
            var path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","pilot-control","event-bus.json");
            var m=Json.Parse(File.ReadAllText(path)).AsMap();
            var time=Stopwatch.StartNew();
            return new EventBus(m,()=>time.ElapsedMilliseconds);
        }
        internal EventBus(Map config,Func<long> milliseconds)
        {
            this.config=config;
            config.Only("version enabled capacity defaultTopics sensors freshMs telegramReview journalSeconds operatorInbox");
            if(Equals(config.Get("operatorInbox"),true))Inbox=new OperatorInbox();
            TelegramReview=Equals(config.Get("telegramReview"),true);
            if(!Equals(config.Get("version"),1) || !Equals(config.Get("enabled"),true))
                throw new InvalidDataException("event_bus_disabled");
            clock=milliseconds;
            capacity=config.Num("capacity",16,2048);
            retentionMs=1000L*config.Num("journalSeconds",60,86400,3600);
            defaults=Filters(config,"defaultTopics");
            var limits=config.Get("freshMs").AsMap();
            limits.Only("hud drone scan");
            foreach(var item in config.Items("sensors",3)){
                string name=item as string;
                if(name!="hud" && name!="drone" && name!="scan")throw new ArgumentException();
                ttl.Add(name,limits.Num(name,1,name=="hud"?800:name=="drone"?2000:120000));
            }
        }
        static HashSet<string> Filters(Map m,string field)
        {
            var names=new HashSet<string>();
            foreach(var item in m.Items(field,Topics.Length)){
                string name=item as string;
                if(!Topics.Contains(name) || !names.Add(name))throw new ArgumentException();
            }
            return names;
        }
        object Cursor(long n){return new {busId,seq=n};}
        internal object Position(){lock(gate)return Cursor(seq);}
        void Trim()
        {
            long cutoff=clock()-retentionMs;
            while(journal.Count>0 && journal.Peek().At<cutoff)journal.Dequeue();
        }
        void Publish(string topic,string source,object data,string priority)
        {
            Trim();
            long n=++seq;
            string stamp=DateTime.UtcNow.ToString("o");
            var entry=new Entry{Number=n,At=clock(),Topic=topic,Id=mission,
                Metadata=new {seq=n,type=topic,source,priority,pilotRun=run,publishedUtc=stamp},
                Envelope=new {
                version=1,busId,seq=n,type=topic,source,priority,missionId=mission,pilotRun=run,
                publishedUtc=stamp,data}};
            if(journal.Count==capacity)journal.Dequeue();
            journal.Enqueue(entry);
            if(ReviewEnabled && (topic=="pilot.needs_help" || topic=="scan.threat" || topic=="hud.alert"))
                review[topic]=entry.Envelope;
            Monitor.PulseAll(gate);
        }
        internal string Begin(string id)
        {
            lock(gate){
                mission=id;run=Guid.NewGuid().ToString("N");
                started=false;stopping=false;lastReport=null;sensors.Clear();alarms.Clear();review.Clear();
                Publish("mission.accepted","director",null,"normal");
                return run;
            }
        }
        internal void Pilot(string generation,string topic,object data)
        {
            lock(gate){
                if(run==null || generation!=run || stopped)return;
                if(topic=="mission.started")started=true;
                if(topic=="pilot.report" || topic=="pilot.needs_help")lastReport=data;
                Publish(topic,"pilot",data,topic=="pilot.needs_help"?"high":"normal");
            }
        }
        internal void Close(string generation,string status,string reason,string fact=null)
        {
            lock(gate){
                if(run==null || generation!=run)return;
                var result=new {missionId=mission,pilotRun=run,status,reason,debrief=mission,
                    summary=PilotReports.Valid(fact)?fact:null};
                if(results.Count==16)results.Dequeue();
                results.Enqueue(result);
                Publish("mission.closed","director",result,"normal");
                run=mission=null;lastReport=null;sensors.Clear();alarms.Clear();review.Clear();
            }
        }
        internal void Revoke(string reason,bool global)
        {
            lock(gate){
                if(global && revoked)return;
                if(global)revoked=true;
                if(run!=null)stopping=true;
                Publish("control.revoked","supervisor",new {reason,global},"critical");
            }
        }

        // Latest samples do not consume journal slots or wake subscribers.
        // Only bounded scalar data from the three local producers can enter here.
        internal void Observe(string generation,string source,object data,string state,long ageMs)
        {
            lock(gate){
                if(run==null || generation!=run || stopped || !ttl.ContainsKey(source))return;
                Sample prior;
                sensors.TryGetValue(source,out prior);
                if(data==null){
                    alarms.Remove(source);
                    if(prior!=null && prior.Data!=null){
                        sensors[source]=new Sample();
                        Publish("sensor.stopped",source,null,"normal");
                    }
                    return;
                }
                long age=Math.Max(0,Math.Min(86400000,ageMs));
                long at=clock()-age;
                if(prior!=null && prior.Data!=null && prior.At>at)return;
                var sample=new Sample{At=at,ObservedUtc=DateTime.UtcNow.AddMilliseconds(-age).ToString("o"),Data=data,Key=state};
                sensors[source]=sample;
                if(age>ttl[source] || state==null || (prior!=null && prior.Key==state))return;
                var change=new {observedUtc=sample.ObservedUtc,value=data};
                if(source=="scan" && state=="clear")alarms.Remove(source);
                if((source=="scan" && state=="threat") || (source=="hud" && state.StartsWith("alert:",StringComparison.Ordinal)))
                    alarms[source]=change;
                if(source=="scan" && state=="threat")Publish("scan.threat",source,change,"high");
                if(source=="drone" && prior!=null && prior.Data!=null)Publish("drone.changed",source,change,"normal");
                if(source=="hud"){
                    if(state.StartsWith("alert:",StringComparison.Ordinal))Publish("hud.alert",source,change,"high");
                    else if(state!="baseline")Publish("hud.changed",source,change,"normal");
                }
            }
        }
        object Snapshot()
        {
            var state=new Map();
            long now=clock();
            foreach(var pair in ttl){
                Sample sample;
                sensors.TryGetValue(pair.Key,out sample);
                bool valid=sample!=null && sample.Data!=null;
                long? age=valid?(long?)Math.Max(0,now-sample.At):null;
                string status=run==null || (sample!=null && !valid)?"stopped":!valid?"unknown":
                    age>pair.Value || (pair.Key=="drone" && age==2000)?"stale":"fresh";
                state[pair.Key]=new {status,ageMs=age,observedUtc=valid?sample.ObservedUtc:null,
                    value=status=="fresh"?sample.Data:null};
            }
            return new {cursor=Cursor(seq),revoked,missionId=mission,pilotRun=run,
                phase=run==null?"idle":stopping?"stopping":started?"running":"starting",lastReport,
                sensors=state,lastAlarms=alarms.Values.ToArray(),closed=results.ToArray()};
        }
        internal object TakeReview()
        {
            lock(gate){
                if(!ReviewEnabled || review.Count==0 || revoked || run==null || stopped)return null;
                var batch=new {events=review.Values.ToArray(),snapshot=Snapshot()};
                review.Clear();
                return batch;
            }
        }
        internal object Request(Map args,Func<bool> disconnected)
        {
            string action=args.Str("action");
            if(action=="operator_wait"){
                if(Inbox==null)return new {ok=false,error="operator_disabled"};
                return Inbox.Wait(args,disconnected);
            }
            if(action=="event_log"){
                args.Only("action");
                lock(gate){
                    Trim();
                    // Metadata only. Never serialize a pilot label, mission id, report, image or command.
                    var rows=journal.Skip(Math.Max(0,journal.Count-256)).Select(x=>x.Metadata).ToArray();
                    return new {ok=true,version=1,busId,through=seq,truncated=rows.Length<seq,rows};
                }
            }
            if(action=="snapshot"){
                args.Only("action");
                lock(gate){Trim();return new {ok=true,snapshot=Snapshot()};}
            }
            if(action!="wait_events")throw new ArgumentException();
            args.Only("action after missionId types timeoutMs");
            var after=args.Get("after").AsMap();
            after.Only("busId seq");
            string bus=after.Str("busId");
            object number=after.Get("seq");
            if(!(number is int || number is long) || Convert.ToInt64(number)<0)throw new ArgumentException();
            long n=Convert.ToInt64(number);
            string id=args.ContainsKey("missionId")?args.Str("missionId"):null;
            var topics=args.ContainsKey("types")?Filters(args,"types"):defaults;
            int timeout=args.Num("timeoutMs",0,900000,60000);
            var elapsed=Stopwatch.StartNew();
            lock(gate){
                for(;;){
                    if(stopped || disconnected())return new {ok=false,error="cancelled"};
                    Trim();
                    if(bus!=busId || n>seq || n<seq-journal.Count)
                        return new {ok=false,error=bus!=busId?"bus_changed":n>seq?"future_cursor":"gap",snapshot=Snapshot()};
                    var events=new List<object>();
                    foreach(var e in journal){
                        if(e.Number<=n)continue;
                        n=e.Number;
                        if(e.Topic=="control.revoked" || ((id==null || id==e.Id) && topics.Contains(e.Topic)))
                            events.Add(e.Envelope);
                        if(events.Count==16)break;
                    }
                    long left=timeout-elapsed.ElapsedMilliseconds;
                    if(events.Count>0 || left<=0)
                        return new {ok=true,cursor=Cursor(n),timedOut=events.Count==0,events=events.ToArray()};
                    Monitor.Wait(gate,(int)Math.Min(left,250));
                }
            }
        }
        internal void Stop()
        {
            if(Inbox!=null)Inbox.Stop();
            lock(gate){stopped=true;Monitor.PulseAll(gate);}
        }
    }
}
