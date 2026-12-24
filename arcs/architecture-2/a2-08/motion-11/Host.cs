#if !LAB_OFFLINE
#error Offline simulator only
#endif
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS.Lab {
    sealed class DemoHost:IDisposable {
        readonly object gate=new object();
        readonly Stopwatch clock=new Stopwatch();
        readonly string folder,launchMode;
        string selectedMode;
        readonly int delay;
        readonly Dictionary<string,Tuple<string,object>> receipts=new Dictionary<string,Tuple<string,object>>();
        readonly List<object> exchanges=new List<object>();
        VirtualFlight flight;
        Timer ticker;
        int nextFrame;
        bool disposed;
        int Now {get{return (int)Math.Min(clock.ElapsedMilliseconds,int.MaxValue);}}
        internal DemoHost(string dir,string scenario,int onset){
            folder=dir;launchMode=scenario;delay=onset;
        }
        void Tick(object unused){
            lock(gate){
                if(disposed || flight.Reason!=null)return;
                int ms=Now;
                try{
                    if(ms>=nextFrame){
                        flight.Tick(ms);
                        nextFrame=(ms/200+1)*200;
                    }else flight.Sensor(ms);
                    if(flight.Reason==null)
                        ticker.Change(Math.Max(1,Math.Min(nextFrame,flight.RecallDue)-Now),Timeout.Infinite);
                }catch(Exception){flight.Stop(Now,"worker_fault");}
            }
        }
        internal object Invoke(Map req){
            var watch=Stopwatch.StartNew();
            lock(gate){
                if(disposed)throw new InvalidOperationException("closed");
                int ms=Now;
                if(flight!=null && ms>=VirtualFlight.Duration)flight.Stop(ms,"elapsed");
                string op=req.Str("op");
                bool mutation=op=="start" || op=="stop" || req.ContainsKey("decision");
                string id=mutation?req.Str("requestId"):null;
                string signature=mutation?Json.Encode(req.OrderBy(k=>k.Key).Select(x=>new {x.Key,x.Value}).ToArray()):null;
                Tuple<string,object> old;
                if(mutation && receipts.TryGetValue(id,out old)){
                    if(signature!=old.Item1)throw new ArgumentException("request_id_conflict");
                    return old.Item2;
                }
                if(op=="start"){
                    req.Only("op requestId scenario");
                    if(flight!=null)throw new ArgumentException("one_run_per_process");
                    string requested=req.ContainsKey("scenario")?req.Str("scenario"):launchMode;
                    if(req.ContainsKey("scenario") && (requested!="conflict" ||
                        (launchMode!="blind" && launchMode!="conflict")))
                        throw new ArgumentException("scenario_mismatch");
                    // Resolve the contract before reserving the run or starting the clock.
                    string variant=requested=="blind"?
                        new[]{"confirmed","false_alarm","none"}[new Random().Next(3)]:requested;
                    flight=new VirtualFlight(variant,delay);
                    selectedMode=requested;
                    ticker=new Timer(Tick,null,Timeout.Infinite,Timeout.Infinite);
                    clock.Start();ticker.Change(1,Timeout.Infinite);
                }else{
                    if(op!="exchange" && op!="stop")throw new ArgumentException("unknown_op");
                    if(flight==null || req.Str("run")!=flight.Run)throw new ArgumentException("wrong_run");
                    req.Only(op=="stop"?"op requestId run":mutation?
                        "op run after requestId ifRevision basedOnFrame targetEpoch decision eventId":"op run after");
                }
                int after=op=="exchange"?req.Num("after",0,flight.Head):0;
                string outcome=null;
                if(op=="stop")flight.Stop(ms,"pilot_stop");
                if(op=="exchange" && mutation)outcome=flight.Submit(req,ms);
                var result=flight.Read(after,ms);
                result["scenario"]=selectedMode;
                if(outcome!=null)result["decisionStatus"]=outcome;
                if(flight.Reason!=null)result["score"]=flight.Score();
                if(mutation)receipts.Add(id,Tuple.Create(signature,(object)result));
                exchanges.Add(new {ms,op,requestId=id,after,through=flight.Head,frame=flight.Frame,
                    revision=flight.Revision,outcome,handlerMs=Math.Round(watch.Elapsed.TotalMilliseconds,3)});
                return result;
            }
        }
        void Save(){
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder,flight.Run+".json"),
                Json.Encode(new {offline=true,launchMode,scenario=selectedMode,summary=flight.Score(),exchanges,log=flight.Log}));
        }
        public void SaveIfEnded(){
            lock(gate){
                if(flight!=null && flight.Reason!=null)Save();
            }
        }
        public void Dispose(){
            lock(gate){
                if(disposed)return;
                disposed=true;
                if(flight==null)return;
                ticker.Dispose();flight.Stop(Now,"transport_closed");
            }
            Save();
        }
    }

    static class DemoServer {
        const string Name="motion11_lab";
        static object Tool(){
            return new {name=Name,description="Offline virtual Astero only. Call op=start once with requestId. For MOTION-11C always add scenario=conflict at start and verify the response scenario. For other trials omit scenario. Repeat op=exchange with run and after=previous through until released. Read events even if the alert is gone. For paired drone.alert and drone.clear with the same eventId, add to one exchange within 10 seconds of alert: new requestId, eventId, decision (confirmed: keep, false_alarm: hold), ifRevision=revision, basedOnFrame=frame and targetEpoch from the observation. For cancellation use op=stop with run and new requestId. Never access EVE.",
                inputSchema=new {type="object",additionalProperties=false,required=new[]{"op"},
                    properties=new {op=new {type="string",@enum=new[]{"start","exchange","stop"}},
                        scenario=new {type="string",@enum=new[]{"conflict"}},
                        requestId=new {type="string"},run=new {type="string"},after=new {type="integer"},
                        ifRevision=new {type="integer"},targetEpoch=new {type="integer"},
                        basedOnFrame=new {type="integer"},eventId=new {type="string"},
                        decision=new {type="string",@enum=new[]{"keep","hold"}}}}};
        }
        static object Call(DemoHost host,Map req){
            switch(req.Str("method")){
                case "initialize":
                    string version=req["params"].AsMap().Str("protocolVersion");
                    if(!new[]{"2024-11-05","2025-03-26","2025-06-18","2025-11-25"}.Contains(version))version="2025-11-25";
                    return new {protocolVersion=version,capabilities=new {tools=new {}},
                        serverInfo=new {name="EveOS.Motion11.Offline",version="0.1"}};
                case "ping":return new {};
                case "tools/list":return new {tools=new[]{Tool()}};
                case "tools/call":
                    var p=req["params"].AsMap();
                    if(p.Str("name")!=Name)throw new ArgumentException("unknown_tool");
                    string result;
                    bool failed=false;
                    try{result=Json.Encode(host.Invoke(p["arguments"].AsMap()));}
                    catch(ArgumentException e){result=Json.Encode(new {reason=e.Message,inputEvents=0});failed=true;}
                    return new {content=new[]{new {type="text",text=result}},isError=failed};
                default: throw new ArgumentException("unknown_method");
            }
        }
        static int Main(string[] args){
            if(args.Length==1 && args[0]=="--tests"){Checks.Run();return 0;}
            if(args.Length>1 || args.Length==1 && !new[]{"confirmed","false_alarm","none","conflict"}.Contains(args[0]))return 2;
            var rng=new Random();
            string scenario=args.Length==1?args[0]:"blind";
            string dir=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"runs");
            using(var host=new DemoHost(dir,scenario,200*rng.Next(75,106))){
                string line;
                while((line=Console.ReadLine())!=null){
                    object id=null;
                    try{
                        var req=Json.Parse(line).AsMap();
                        id=req.Get("id");
                        if(id==null)continue;
                        var result=Call(host,req);
                        host.SaveIfEnded();
                        Console.WriteLine(Json.Encode(new {jsonrpc="2.0",id,result}));
                    }catch(IOException){return 1;}
                    catch(Exception){Console.WriteLine(Json.Encode(new {jsonrpc="2.0",id,
                        error=new {code=-32602,message="invalid offline request"}}));}
                }
            }
            return 0;
        }
    }
}
