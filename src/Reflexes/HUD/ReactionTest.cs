#if DSCAN && MANAGED_FLIGHT && COMBAT_REFLEX
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // Decisions are data. No command mapping, input capability, or background worker.
    sealed class ReactionTrial
    {
        readonly string id=Guid.NewGuid().ToString("N");
        readonly string path,boundary;
        internal readonly string Mode;
        readonly int count;
        int sequence,usable,completeTelemetry;
        string ticket;
        object response;
        Map sample;
        long requested,captured,ready,delivered;
        readonly List<double> cycles=new List<double>(),ages=new List<double>(),responses=new List<double>();
        internal ReactionTrial(Map args,string folder,string transport)
        {
            args.Only("action mode count");
            Mode=args.Str("mode");
            if(!new[]{"numbers","overview","full"}.Contains(Mode))throw new ArgumentException("invalid_mode");
            count=args.Num("count",1,100,100);
            boundary=transport;
            Directory.CreateDirectory(folder);
            path=Path.Combine(folder,id+".jsonl");
        }
        static double Ms(long ticks){return ticks*1000.0/Stopwatch.Frequency;}
        static object Stats(List<double> values)
        {
            var v=values.OrderBy(x=>x).ToArray();
            int n=v.Length;
            if(n==0)return null;
            return new {mean=v.Average(),median=(v[n/2]+v[(n-1)/2])/2,
                p95=v[(int)Math.Ceiling(.95*n)-1],max=v[n-1],over10s=v.Count(x=>x>=10000)};
        }
        internal object Packet(Map data,string image,long request,long capture)
        {
            if(response!=null || sequence==count || capture<request)throw new InvalidOperationException("pending_answer");
            ticket=Guid.NewGuid().ToString("N");
            sequence++;
            requested=request;
            captured=capture;
            delivered=0;
            sample=data;
            var blocks=new List<object>();
            blocks.Add(new {type="text",text=Json.Encode(new {id,sequence,count,ticket,mode=Mode,
                source="capture",telemetry=data,inputEvents=0})});
            if(image!=null)blocks.Add(new {type="image",mimeType="image/jpeg",data=image});
            response=new {content=blocks.ToArray(),isError=false};
            ready=Stopwatch.GetTimestamp();
            return response;
        }
        internal void Delivered(object reply,long at)
        {
            if(response!=null && ReferenceEquals(reply,response) && delivered==0)delivered=at;
        }
        internal object Answer(Map args,long received)
        {
            args.Only("action ticket sequence decision mwd");
            if(response==null || delivered==0 || args.Str("ticket")!=ticket ||
                args.Num("sequence",1,100)!=sequence || received<delivered)
                throw new ArgumentException("unmatched_answer");
            string decision=args.Str("decision");
            if(!new[]{"Q","W","E","hold","unknown"}.Contains(decision) || !(args.Get("mwd") is bool))
                throw new ArgumentException("invalid_decision");
            var cycle=Ms(received-requested);
            var age=Ms(received-captured);
            var wait=Ms(received-delivered);
            bool complete=sample.Get("shield")!=null && sample.Get("distance")!=null &&
                sample.Get("radial")!=null && sample.Get("speed")!=null &&
                (Equals(sample.Get("mwd"),"active") || Equals(sample.Get("mwd"),"inactive"));
            var row=new {id,sequence,count,mode=Mode,boundary,source="capture",sample,complete,decision,mwd=args["mwd"],
                cycleMs=cycle,ageMs=age,responseMs=wait,prepareMs=Ms(ready-requested),
                deliveryMs=Ms(delivered-ready),inputEvents=0};
            File.AppendAllText(path,Json.Encode(row)+Environment.NewLine);
            cycles.Add(cycle);ages.Add(age);responses.Add(wait);
            if(decision!="unknown")usable++;
            if(complete)completeTelemetry++;
            response=null;
            return sequence==count?Finish("complete"):null;
        }
        internal object Finish(string status)
        {
            double total=cycles.Sum();
            return Session.Report(new {status,id,mode=Mode,boundary,answered=cycles.Count,count,usable,completeTelemetry,
                hz=total>0?1000*cycles.Count/total:0,usableHz=total>0?1000*usable/total:0,
                cycleMs=Stats(cycles),ageMs=Stats(ages),responseMs=Stats(responses),inputEvents=0},false);
        }
    }

    sealed partial class Server
    {
        ReactionTrial reaction;
        SpeedReader reactionSpeed;
        void ReactionDelivered(object result,long stamp)
        {
            if(reaction!=null)reaction.Delivered(result,stamp);
        }
        object ReactionCall(Map args,CancellationToken token,CallTrace trace,long received)
        {
            if(received==0)received=Stopwatch.GetTimestamp();
            try {
                if(trace!=null)trace.Status="ok";
                string action=args.Str("action");
                if(action=="stop"){
                    args.Only("action");
                    if(reaction==null)throw new ArgumentException("no_trial");
                    object summary=reaction.Finish("stopped");
                    reaction=null;
                    return summary;
                }
                if(token.IsCancellationRequested || Alert || session.LostControl || stopped || session.Halted)
                    throw new InvalidOperationException("observation_blocked");
                if(!hudBound)throw new InvalidOperationException("screenshot_required");
                if(action=="start"){
                    if(reaction!=null)throw new ArgumentException("trial_running");
                    reaction=new ReactionTrial(args,Path.Combine(LogFiles.DirectoryPath,"Reaction"),
                        InFlight?"pilot_adapter":"mcp_stdout");
                } else if(action=="answer"){
                    if(reaction==null)throw new ArgumentException("no_trial");
                    var summary=reaction.Answer(args,received);
                    if(summary!=null){reaction=null;return summary;}
                } else throw new ArgumentException("invalid_action");
                try {return ReactionSample(received,token);}
                catch(Exception ex){
                    session.NoteGuardFailure(ex.Message,ex is FocusUnavailable,source:"reaction_test");
                    reaction=null;
                    throw;
                }
            }catch(Exception ex){
                if(!(ex is ArgumentException))reaction=null;
                string reason=ex is ArgumentException || ex is InvalidOperationException?ex.Message:"reaction_failed";
                if(trace!=null){trace.Status="rejected";trace.Reason=reason;}
                return Denied(reason);
            }
        }

        // Same observation guard as CaptureHud. Neither BeginFrame nor a new pointer source.
        object ReactionSample(long received,CancellationToken token)
        {
            var d=session.ScanDevice;
            var w=d as EveWindow;
            if(w!=null)w.Enter();
            try {
                token.ThrowIfCancellationRequested();
                d.CheckOperatorStop();d.Check();
                if(d.Width!=1920 || d.Height!=1008 || (w!=null && d.Dpi!=120))
                    throw new InvalidOperationException("motion_layout");
                long capture=Stopwatch.GetTimestamp();
                using(var b=d.Capture()){
                    d.Check();
                    var h=session.Bindings.Keyboard.Read(b,d.Dpi);
                    if(reactionSpeed==null)reactionSpeed=new SpeedReader();
                    double confidence;
                    double? speed=h.Visible?reactionSpeed.Read(b,out confidence):null;
                    int? row,range,radial,distance=MotionRecorder.Distance(b);
                    MotionRecorder.Overview(b,distance,out row,out range,out radial);
                    var data=new Map{{"shield",h.Visible?h.Shield:null},{"distance",distance},
                        {"radial",radial},{"speed",speed},{"mwd",h.Visible?h.Mwd:"unknown"}};
                    string image=null;
                    if(reaction.Mode=="full")image=EncodePanel(b);
                    if(reaction.Mode=="overview"){
                        using(var part=b.Clone(CombatVision.CalibrationArea,PixelFormat.Format32bppRgb))
                            image=EncodePanel(part);
                    }
                    d.CheckOperatorStop();d.Check();
                    token.ThrowIfCancellationRequested();
                    return reaction.Packet(data,image,received,capture);
                }
            }finally{if(w!=null)w.Leave();}
        }
    }
}
#endif
