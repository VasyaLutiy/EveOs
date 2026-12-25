#if !TRIO_FIELD || !CAPTURE_ONLY || !HUGE_SHADOW || WINDOW_OBSERVATION
#error Combat Shadow must use the foreground-only EveOS capture server.
#endif
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS {
    // This build reuses EveOS's passive field MCP extension. It has no input channel.
    sealed partial class Server {
        bool pilotShadow;
        TargetSelectionPolicy shadowPolicy;
        internal static void ServeShadow(bool pilot){
            var server=new Server("capture",0);
            server.pilotShadow=pilot;
            server.shadowPolicy=PilotProfile.Load().TargetSelection;
            if(pilot)server.session.ScanDevice.PanicChord=true;
            Console.CancelKeyPress+=delegate(object sender,ConsoleCancelEventArgs e){ e.Cancel=true;server.Stop("console_cancel"); };
            server.Run();
        }
        bool shadowUsed;
        readonly CombatRuns shadowJobs=new CombatRuns();
        // Supplied only by the offline self-test. There is no RPC argument for a frame.
        Func<CombatRun,int,object> shadowFixture;
        Server(StreamWriter sink,Func<CombatRun,int,object> fixture)
            :this("capture",new Session("capture",new Demo())){
            output=sink;shadowFixture=fixture;pilotShadow=true;
        }
        internal static void TestShadowJob(string logDir,Func<CombatRun,int,object> fixture){
            using(var wire=new MemoryStream())
            using(var sink=new StreamWriter(wire,new System.Text.UTF8Encoding(false)){AutoFlush=true}){
            var server=new Server(sink,fixture);
            using(var errors=new DebugLog(server.session,logDir,errorsOnly:true)){
            server.log=errors;
            server.shadowJobs.Diagnostics=errors;
            server.Dispatch(Json.Encode(new {jsonrpc="2.0",method="initialize",id=1,
                @params=new {protocolVersion="2025-06-18"}}));
            int rpc=1;
            Func<Map,Map> call=a=>{
                wire.SetLength(0);
                server.Dispatch(Json.Encode(new {jsonrpc="2.0",method="tools/call",id=++rpc,
                    @params=new {name="combat_shadow_async",arguments=a}}));
                var reply=Json.Parse(System.Text.Encoding.UTF8.GetString(wire.ToArray())).AsMap();
                if(!Equals(reply["id"],rpc) || reply.ContainsKey("error"))throw new Exception(Json.Encode(reply));
                var raw=reply["result"].AsMap();
                return Json.Parse((string)raw.Items("content",1)[0].AsMap()["text"]).AsMap();
            };
            var args=new Map{{"op","start"},{"requestId","shadow-test"},{"pid",1},{"durationSec",6}};
            var receipt=call(args);
            var run=receipt.Str("run");
            var exchange=new Map{{"op","exchange"},{"run",run},{"after",0}};
            if(call(args).Str("run")!=run || receipt.Str("state")!="accepted")
                throw new Exception("shadow delivery");
            var next=new Map{{"op","start"},{"requestId","shadow-next"},{"pid",1},{"durationSec",2}};
            try{
                if(call(next).Str("reason")!="combat_busy")throw new Exception("overlapping captures");
                int first=0,reads=0;
                var wait=Stopwatch.StartNew();
                while(wait.ElapsedMilliseconds<4000){
                    var state=call(exchange);
                    if(state.Str("state")=="stopped")throw new Exception("early exit "+Json.Encode(state));
                    if(state.Str("state")=="running"){
                        reads++;
                        int frame=(int)state["frameSeq"];
                        if(first==0)first=frame;
                        if(frame>=first+4 && (int)state["latest"].AsMap()["overviewSamples"]>=2)break;
                        exchange["after"]=state["through"];
                    }
                    Thread.Sleep(50);
                }
                if(reads<2 || wait.ElapsedMilliseconds>=4000)throw new Exception("shadow stalled");
                if(call(new Map(exchange){{"change",new Map()}}).Str("reason")!="observation_only")
                    throw new Exception("shadow permits input");
                call(new Map{{"op","stop"},{"run",run}});
                server.shadowJobs.Current.Join();
#if MOTION_11D
                if(call(next).Str("reason")!="read_previous_result")throw new Exception("unread result replaced");
#endif
                var final=call(exchange);
                var result=final["result"].AsMap();
                if(final.Str("reason")!="requested" || result.Str("run")!=run || (int)result["inputEvents"]!=0 ||
                    !Equals(result["hudSamples"],final["samples"]) || (int)result["missingHud"]!=0 ||
                    (int)result["dialogue"].AsMap()["distinctFramesRead"]<2)
                    throw new Exception("shadow stop "+Json.Encode(final));
                Console.WriteLine("PASS async Shadow: reads={0} HUD={1} Overview={2} maxGapMs={3} input=0",
                    reads,result["hudSamples"],result["overviewSamples"],result["maxHudGapMs"]);
#if MOTION_11D
                next["pid"]=2;
                if(call(next).Str("reason")!="wrong_foreground_client")throw new Exception("changed pid");
                next["pid"]=1;
                var second=call(next).Str("run");
                if(second==run || call(args).Str("run")!=run || call(next).Str("run")!=second ||
                    call(exchange).Str("reason")!="wrong_run" ||
                    call(new Map{{"op","stop"},{"run",run}}).Str("reason")!="wrong_run")
                    throw new Exception("shadow run isolation");
                server.shadowJobs.Current.Join();
                var done=call(new Map{{"op","exchange"},{"run",second},{"after",0}});
                var again=done["result"].AsMap();
                var firstView=((object[])done["events"])[0].AsMap()["data"].AsMap();
                if(!Equals(firstView["motionReaderVersion"],HugePanelReader.MotionReaderVersion) ||
                    !Equals(firstView["lastPanelDecision"].AsMap().Items("contacts",32)[0].AsMap()["distanceM"],30000))
                    throw new Exception("missing live reader or contact while awaiting confirmation");
                if(done.Str("state")!="stopped" || done.Str("reason")!="duration" || again.Str("run")!=second ||
                    Equals(again["dir"],result["dir"]) || !Equals(again["inputEvents"],0) ||
                    !Equals(again["dialogue"].AsMap()["distinctFramesRead"],0) ||
                    !Equals(firstView["overviewSamples"],1) || firstView["motion"].AsMap().Str("block")!="verify_again")
                    throw new Exception("shadow did not start fresh "+Json.Encode(done));
                // A concurrent stop must not hide the failure reported by the capture worker.
                server.shadowFixture=(r,s)=>{
                    r.Stop("requested");
                    return new {status="stopped",run=r.Id,reason="focus_lost",observationOnly=true,inputEvents=0};
                };
                next["requestId"]="shadow-guard";
                var third=call(next).Str("run");
                server.shadowJobs.Current.Join();
                var failure=call(new Map{{"op","exchange"},{"run",third},{"after",0}});
                next["requestId"]="shadow-after-guard";
                if(failure.Str("reason")!="requested" || failure["result"].AsMap().Str("reason")!="focus_lost" ||
                    call(next).Str("reason")!="session_closed")
                    throw new Exception("shadow reopened after guard failure");
                Console.WriteLine("PASS Motion: separate runs after requested/duration, fresh samples, stale calls isolated, guard stays closed.");
#else
                if(call(next).Str("reason")!="session_closed")throw new Exception("single-use Shadow");
#endif
            }finally{server.Stop("eof");}
            }
            var faults=File.ReadAllLines(Path.Combine(logDir,ErrorLog.FileName)).Select(line=>Json.Parse(line).AsMap()).ToArray();
            if(!faults.Any(f=>Equals(f.Get("reason"),"combat_busy")) ||
                !faults.Any(f=>Equals(f.Get("reason"),"session_closed")) ||
                faults.Any(f=>Equals(f.Get("reason"),"duration") || Equals(f.Get("reason"),"requested")))
                throw new Exception("async rejection diagnostics");
#if MOTION_11D
            if(faults.Count(f=>Equals(f.Get("reason"),"focus_lost") && Equals(f.Get("combatRun"),server.shadowJobs.Current.Id))!=1)
                throw new Exception("worker failure diagnostics");
#endif
            Console.WriteLine("PASS error.log: rejected requests, normal stops excluded, no input.");
            }
        }
        CombatRun PrepareShadowJob(Map request){
            request.Only("op requestId pid durationSec");
            int seconds=request.Num("durationSec",1,120),pid=request.Num("pid",1,int.MaxValue);
            if(stopped)throw new ArgumentException("session_closed");
            if(shadowUsed){
#if MOTION_11D
                var previous=shadowJobs.Current;
                if(previous==null)throw new ArgumentException("session_closed"); // synchronous capture
                previous.CheckNextShadow(pid);
#else
                throw new ArgumentException("session_closed");
#endif
            }
            shadowUsed=true;
            return new CombatRun(request,seconds*1000,true,r=>{
                try{
                    object report=shadowFixture!=null?shadowFixture(r,seconds):
                        HugeShadow.Live((EveWindow)session.ScanDevice,seconds,r.Token,pid,shadowPolicy,r);
                    return Json.Parse(Json.Encode(report)).AsMap();
                }catch(Exception e){
                    return new Map{{"status","stopped"},{"reason",e is FocusUnavailable?"focus_lost":e.GetBaseException().Message},
                        {"observationOnly",true},{"inputEvents",0}};
                }
            });
        }
        internal static bool PilotShadowAllowed(RolePolicy rights){
            return MissionStage.CombatRights(rights) && rights.Reflex("group") &&
                rights.Pilot("get_window") && rights.Pilot("screenshot") && rights.Pilot("ship_telemetry");
        }
        void FieldRequest(string method,object id,Map p){
            if(pilotShadow && !PilotShadowAllowed(RolePolicy.Current)){
                if(method=="tools/list")Reply(id,new {tools=new object[0]});
                else Reject(id,-32602,"combat_denied","combat_denied",Stopwatch.GetTimestamp());
                return;
            }
            int limit=pilotShadow?120:300;
            if(method=="tools/list"){
                var fields=new Map{{"seconds",new {type="integer",minimum=1,maximum=limit}}};
                if(pilotShadow)fields["pid"]=new {type="integer",minimum=1};
                object original=new {name="combat_shadow",
                    description=pilotShadow?
                        "One passive Combat Reflex test on Huge. First check eveos_mouse.get_window, focus_game once on request and verify the full frame. Use window.pid. Requires foreground throughout. Records HUD, panel PNGs and decisions, stops and returns counters automatically. No input, no focus change. Do not run other tools concurrently, retry or act on proposals.":
                        "One foreground-only Huge HUD and Overview recording. No input or focus change.",
                    annotations=new {readOnlyHint=true,destructiveHint=false},
                    inputSchema=new {type="object",properties=fields,
                        required=fields.Keys.ToArray(),additionalProperties=false}};
                Reply(id,new {tools=pilotShadow?new[]{original,CombatRuns.Tool("combat_shadow_async",true)}:new[]{original}});
                return;
            }
            if(pilotShadow && p.Str("name")=="combat_shadow_async"){
                var request=p.Get("arguments").AsMap();
                var trace=log==null?null:log.Begin("combat_shadow_async",request,Stopwatch.GetTimestamp());
                var response=shadowJobs.Call(request,PrepareShadowJob);
                Reply(id,response,trace);
                shadowJobs.Delivered();
                return;
            }
            if(p.Str("name")!="combat_shadow")throw new ArgumentException("observation_only");
            var args=p.Get("arguments").AsMap();
            args.Only(pilotShadow?"seconds pid":"seconds");
            int seconds=args.Num("seconds",1,limit);
            int expectedPid=pilotShadow?args.Num("pid",1,int.MaxValue):0;
            lock(gate){
                if(stopped || shadowUsed)throw new ArgumentException("session_closed");
                shadowUsed=true;
                activeId=id;
                cancel=new CancellationTokenSource();
                var token=cancel.Token;
                active=Task.Run(delegate {
                    object result;
                    try{
                        var report=HugeShadow.Live((EveWindow)session.ScanDevice,seconds,token,expectedPid,shadowPolicy);
                        if(log!=null && !Equals(Field(report,"reason"),"duration"))
                            log.CombatFailure("combat_shadow",null,(string)Field(report,"reason"),0);
                        result=Session.Report(report,false);
                    }catch(Exception e){
                        if(log!=null)log.CombatFailure("combat_shadow",null,e.GetBaseException().Message,0);
                        result=Session.Report(new {status="stopped",reason=e.GetBaseException().Message,observationOnly=true,inputEvents=0},true);
                    }
                    lock(gate){
                        cancel.Dispose();cancel=null;activeId=null;
                        if(!stopped)Reply(id,result);
                    }
                });
            }
        }
    }

    sealed class HugeShadow {
        const string Root="arcs/architecture-2/a2-08/ar-00/huge-hud";
#if MOTION_11D
        const int Reader=HugePanelReader.MotionReaderVersion;
#else
        const int Reader=0;
#endif
        static readonly Rectangle Panel=new Rectangle(1376,0,544,610);
        readonly TargetSelector selector;
        HugeShadow(TargetSelectionPolicy policy=null,bool legacy=false,bool tracks=true){selector=new TargetSelector(policy,legacy,tracks);}
        int readings,changes,proposals,missing,invalid,missingRadial,maxOverviewGap,lastPanel=-1;
        string previous;
        int lastProposal=-1000;
        int proposedW,proposedE,cooldowns;
        bool panelRadialGap;
        readonly System.Collections.Generic.Dictionary<string,int> blocks=new System.Collections.Generic.Dictionary<string,int>();
        object lastPanelDecision;
#if MOTION_11D
        TargetSelector.Decision lastSelection;
        readonly HugePanelReader.MotionState motionState=new HugePanelReader.MotionState();
#endif
        // Overview supplies the selected contact's range and radial. The live
        // readout under Selected Item may lag and is logged independently.
        internal static string ContactIssue(TargetSelector.Decision d){
            if(!d.Stable || d.Choice==null)return d.Reason;
            var c=d.Choice.Contact;
            if(!c.Selected)return "would_select";
            if(!c.Radial.HasValue || d.DistanceOnly)return "await_radial";
            return null;
        }

        // Two visual samples can be required even when the numbers did not change.
        // Count every evaluation separately from a change in the proposed decision.
        internal object Evaluate(OverviewContact[] contacts,int? selectedKm,bool validHud,int at,int age){
            readings++;
            if(lastPanel>=0)maxOverviewGap=Math.Max(maxOverviewGap,at-lastPanel);
            lastPanel=at;
            if(contacts==null)invalid++;
            var d=selector.Observe(validHud?contacts:null,at,age);
            if(!validHud)d.Reason="hud_unrecognized";
#if MOTION_11D
            lastSelection=d;
#endif
            panelRadialGap=d.Candidates.Any(c=>!c.Contact.Radial.HasValue);
            if(panelRadialGap)missingRadial++;
            string block=ContactIssue(d);
            var c0=d.Choice==null?null:d.Choice.Contact;
            if(block==null && d.BandSignal!="W" && d.BandSignal!="E")block="mode_dependent";
            string key=block==null?d.BandSignal:null;
            string signature=Json.Encode(new {block,key,d.Reason,d.Stable,d.DistanceOnly,
                row=c0==null?(int?)null:c0.Row,incoming=c0==null?null:d.Choice.State.ToString()});
            if(d.Contacts!=null)signature+="/"+d.ChoiceRef+"/"+d.SelectedRef;
            bool changed=signature!=previous;
            if(changed)changes++;
            previous=signature;
            bool propose=key!=null && at-lastProposal>=1000;
            if(propose){
                proposals++;lastProposal=at;
                if(key=="W")proposedW++;else proposedE++;
            }else if(key!=null)cooldowns++;
            else {
                int n;
                blocks.TryGetValue(block,out n);
                blocks[block]=n+1;
            }
            // The LLM needs the observations even when the selector abstains.
            // References are only valid within this recording.
            var observed=(contacts??new OverviewContact[0]).Where(c=>c.Icon!=NpcIcon.Unknown)
                .Select(c=>new {row=c.Row,incoming=c.Bracket.ToString(),selected=c.Selected,
                    distanceM=c.Distance,radialMps=c.Radial,velocityMps=c.Velocity}).ToArray();
            lastPanelDecision=new {atMs=at,block,proposed=propose?key:null,decision=d.Summary(),contacts=d.Contacts??observed};
            return new {selectedKm,ageMs=age,changed,block,proposed=propose?key:null,
                cooldown=key!=null && !propose,shadow=d.Report(contacts)};
        }

        static void Prepare(){
            Thread.CurrentThread.CurrentCulture=CultureInfo.InvariantCulture;
            HugePanelReader.PrepareShadow(Root);
#if MOTION_11D
            HugePanelReader.PrepareMotion();
#endif
            int? selected,dx;
            using(var sample=new Bitmap(Path.Combine(Root,"direct","after.png"))){
                var rows=HugePanelReader.ShadowRows(sample,out selected,out dx,Reader);
                if(rows==null || rows.Length!=2 || selected!=116)throw new InvalidDataException("panel_self_test");
                new TargetSelector().Observe(rows,0);
            }
        }
        internal static object Live(EveWindow window,int seconds,CancellationToken token,int expectedPid,TargetSelectionPolicy policy,CombatRun job=null){
            if(expectedPid==0)Prepare();
            window.Enter();
            try{
                // Only wait before the first bind. Never rebind on a guard failure.
                var wait=Stopwatch.StartNew();
                for(;;){
                    token.ThrowIfCancellationRequested();
                    try{window.BeginFrame();break;}
                    catch(FocusUnavailable){
                        if(expectedPid!=0)throw;
                        if(wait.ElapsedMilliseconds>=60000)throw new InvalidOperationException("focus_timeout");
                        token.WaitHandle.WaitOne(250);
                    }
                }
                window.Check();
                if(expectedPid!=0){
                    if(window.SelectedPid!=expectedPid)throw new InvalidOperationException("wrong_foreground_client");
                    Prepare();
                    token.ThrowIfCancellationRequested();
                    window.Check();
                }
                if(window.Width!=1920 || window.Height!=1008 || window.Dpi!=120)
                    throw new InvalidOperationException("unsupported_layout");
                var dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "EveOS","Logs","Shadow",DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+"-"+Guid.NewGuid().ToString("N").Substring(0,8));
                Directory.CreateDirectory(dir);
                return new HugeShadow(policy).Record(dir,seconds,window.FieldFrame,window.Check,token,job);
            }finally{window.Leave();}
        }

        // Use alternate gaps of 400 and 600 ms to sample the Overview twice per second.
        static bool Due(int slot){return slot%5==0 || slot%5==2;}
        object Record(string dir,int seconds,Func<Bitmap> capture,Action check,CancellationToken token,CombatRun job=null){
            int count=0,maxGap=0,last=-1,skipped=0;
            string reason="duration";
            var clock=new Stopwatch();
            long offset;
#if MOTION_11D
            var motionCounts=new MotionCounts();
#endif
            using(var file=new StreamWriter(Path.Combine(dir,"samples.jsonl"))){
                file.AutoFlush=true;
                clock.Start();
                offset=job==null?0:job.Now;
                try{
                    for(int slot=0;slot<seconds*5;slot++){
                        int delay=slot*200-(int)clock.ElapsedMilliseconds;
                        if(job!=null)delay=Math.Min(delay,job.Remaining);
                        if(delay>0)token.WaitHandle.WaitOne(delay);
                        token.ThrowIfCancellationRequested();
                        if(job!=null && job.Remaining==0)break;
                        check();
                        int start=(int)clock.ElapsedMilliseconds;
                        if(start>=(slot+1)*200){skipped++;continue;}
                        int at;
                        HugeHud hud;
                        object panel=null;
                        using(var native=capture()){
                            at=(int)clock.ElapsedMilliseconds;
                            check();
                            using(var image=EveWindow.ScaleRegion(native,1920,1008,HugeHud.Region,false))
                                hud=HugeHud.TryRead(image,HugeHud.Region,120);
                            if(hud==null){missing++;selector.Reset();}
                            if(Due(slot)){
                                using(var crop=EveWindow.ScaleRegion(native,1920,1008,Panel,false)){
                                    int? selected,dx;
                                    var contacts=HugePanelReader.ShadowRows(crop,out selected,out dx,Reader);
                                    check();
                                    panel=Evaluate(contacts,selected,hud!=null,at,(int)clock.ElapsedMilliseconds-at);
#if MOTION_11D
                                    // Use the very same native frame for all three panels.
                                    using(var ship=EveWindow.ScaleRegion(native,1920,1008,HugePanelReader.ShipArea,false)){
                                        var sample=HugePanelReader.MotionSample(ship,lastSelection,selected,hud,()=>(int)clock.ElapsedMilliseconds-at,Reader,dx,
                                            crop,contacts,motionState,at);
                                        check();
                                        ship.Save(Path.Combine(dir,"ship-"+slot.ToString("D4")+".png"),ImageFormat.Png);
                                        motionCounts.Add(sample);
                                    }
#endif
                                    crop.Save(Path.Combine(dir,"panel-"+slot.ToString("D4")+".png"),ImageFormat.Png);
                                }
                            }
                        }
                        if(last>=0)maxGap=Math.Max(maxGap,at-last);
                        last=at;count++;
                        file.WriteLine(Json.Encode(new {slot,atMs=at,captureMs=at-start,
#if MOTION_11D
                            motion=panel==null?null:motionCounts.Last,
#endif
                            processingMs=clock.ElapsedMilliseconds-at,hud=hud==null?null:hud.Report(),panel}));
                        check();
                        if(job!=null){
                            long now=clock.ElapsedMilliseconds;
                            var sample=new {hud=hud==null?null:hud.Report(),overviewSamples=readings,
                                hudCapturedMs=offset+at,hudAgeMs=now-at,panelAgeMs=lastPanel<0?(long?)null:now-lastPanel,
#if MOTION_11D
                                motionReaderVersion=Reader,motion=motionCounts.Last,paired=motionCounts.Paired,consistent=motionCounts.Consistent,
#endif
                                panelCapturedMs=lastPanel<0?(long?)null:offset+lastPanel,lastPanelDecision,
                                proposedW,proposedE,missingHud=missing,inputEvents=0};
                            job.Publish(slot+1,offset+at,sample,previous+"/"+(hud==null?"missing":hud.Arcs[0])+
#if MOTION_11D
                                (motionCounts.Last==null?"":"/"+motionCounts.Last["mode"]+"/"+motionCounts.Last["setpointKm"]+"/"+motionCounts.Last["block"]+"/"+motionState.Target+"/"+motionState.Reason+"/"+(motionState.UnknownMs>=2000))+
#endif
                                "/"+proposals+"/"+panelRadialGap);
                        }
                        if(hud==null && count==1){reason="hud_unrecognized";break;}
                    }
                    int rest=seconds*1000-(int)clock.ElapsedMilliseconds;
                    if(job!=null)rest=Math.Min(rest,job.Remaining);
                    if(reason=="duration" && rest>0)token.WaitHandle.WaitOne(rest);
                    token.ThrowIfCancellationRequested();
                    check();
                }catch(OperationCanceledException e){
                    // An operator cancellation remains a guard failure even if stop races it.
                    reason="cancelled_or_escape";
                    if(job!=null && token.IsCancellationRequested && e.CancellationToken==token)
                        reason=job.StopReason??reason;
                }
                catch(FocusUnavailable){reason="focus_lost";}
                catch(InvalidOperationException e){reason=e.Message;}
            }
            var summary=new {status="stopped",run=job==null?null:job.Id,reason,dir,observationOnly=true,inputEvents=0,elapsedMs=clock.ElapsedMilliseconds,
#if MOTION_11D
                motionReaderVersion=HugePanelReader.MotionReaderVersion,motionCheck=motionCounts.Report(),
#endif
                recordStartedMs=offset,
                hudSamples=count,missingHud=missing,maxHudGapMs=maxGap,missedSlots=skipped,overviewSamples=readings,
                missingLayout=invalid,maxOverviewGapMs=maxOverviewGap,radialGapFrames=missingRadial,
                selectionEvaluations=readings,decisionChanges=changes,proposals,proposedW,proposedE,cooldowns,blocks,
                targetSelection=selector.Policy.Report(),lastPanelDecision,dialogue=job==null?null:job.Dialogue()};
            File.WriteAllText(Path.Combine(dir,"summary.json"),Json.Encode(summary));
            return summary;
        }

        static void Verify(bool ok,string reason){if(!ok)throw new Exception(reason);}
        static bool VerifyDialogue(Map summary,string dir){
            var log=summary.Get("dialogue") as Map;
            if(log==null || !Equals(summary.Get("inputEvents"),0) || !Equals(summary.Get("observationOnly"),true) ||
                !Equals(summary.Get("status"),"stopped") || !Equals(log.Get("omitted"),0) ||
                !Equals(log.Get("run"),summary.Get("run")) || !log.ContainsKey("stopRequestedMs"))return false;
            int end;
            if(Equals(summary.Get("reason"),"requested") && log["stopRequestedMs"] is int)
                end=(int)log["stopRequestedMs"];
            else if(Equals(summary.Get("reason"),"duration") && log["stopRequestedMs"]==null)
                end=(int)summary["recordStartedMs"]+(int)summary["elapsedMs"];
            else return false;
            var times=File.ReadLines(Path.Combine(dir,"samples.jsonl")).Select(x=>Json.Parse(x).AsMap())
                .ToDictionary(x=>(int)x["slot"]+1,x=>(int)summary["recordStartedMs"]+(int)x["atMs"]);
            var views=(object[])log["views"];
            int last=0,distinct=0,through=0,prior=(int)log["acceptedSentMs"];
            foreach(var item in views){
                var view=item.AsMap();
                int frame=(int)view["frameSeq"],seen=(int)view["atMs"],at;
                if(!times.TryGetValue(frame,out at) || !Equals(view["capturedMs"],at) ||
                    seen<at || seen<prior || seen>end || frame<last ||
                    (int)view["through"]<through || (int)view["after"]>(int)view["through"] ||
                    !Equals(view["lost"],0))return false;
                if(frame!=last)distinct++;
                last=frame;prior=seen;through=(int)view["through"];
            }
            return distinct>=2 && distinct==(int)log["distinctFramesRead"] && views.Length==(int)log["exchanges"] &&
                times.Count==(int)summary["hudSamples"] && (int)summary["missingHud"]==0 &&
                (int)summary["maxHudGapMs"]<=500;
        }
        static int Replay(string dir,bool verifyAsync=false,bool analyzePanels=false){
            Prepare();
            var gaps=new System.Collections.Generic.Dictionary<string,int>();
            int differs=0,contacts=0,radials=0;
            var summary=Json.Parse(File.ReadAllText(Path.Combine(dir,"summary.json"))).AsMap();
            // Archives predating policy snapshots used the original fixed settings.
#if MOTION_11D
            var motionCheck=summary.Get("motionCheck") as Map;
            int readerVersion=analyzePanels?Reader:summary.ContainsKey("motionReaderVersion")?
                summary.Num("motionReaderVersion",1,Reader):motionCheck!=null?1:0;
            var motionCounts=new MotionCounts();
#else
            int readerVersion=0;
            if(summary.ContainsKey("motionCheck")){
                Console.Error.WriteLine("Use the Motion11D build to replay paired HUD samples.");
                return 1;
            }
#endif
            var replay=new HugeShadow(RecordedPolicy(summary),readerVersion<6,readerVersion>=8);
            foreach(string line in File.ReadLines(Path.Combine(dir,"samples.jsonl"))){
                var record=Json.Parse(line).AsMap();
                bool hud=record.Get("hud")!=null;
                if(!hud)replay.selector.Reset();
#if MOTION_11D
                if((record.Get("motion")!=null)!=(motionCheck!=null && record.Get("panel")!=null))differs++;
#endif
                if(record.Get("panel")==null)continue;
                int slot=(int)record["slot"];
                var saved=record["panel"].AsMap();
                using(var crop=new Bitmap(Path.Combine(dir,"panel-"+slot.ToString("D4")+".png"))){
                    int? selected,dx;
                    var rows=HugePanelReader.ShadowRows(crop,out selected,out dx,readerVersion);
                    var result=replay.Evaluate(rows,selected,hud,(int)record["atMs"],(int)saved["ageMs"]);
#if MOTION_11D
                    if(analyzePanels){
                        Console.WriteLine(Json.Encode(new {offline=true,frameSeq=slot+1,atMs=record["atMs"],
                            velocityColumnsDx=dx,panel=result}));
                    }else if(motionCheck!=null && record.Get("motion")!=null){
                        var expected=record["motion"].AsMap();
                        using(var ship=new Bitmap(Path.Combine(dir,"ship-"+slot.ToString("D4")+".png"))){
                            var measurement=HugeHud.TryRead(ship,HugePanelReader.ShipArea,120);
                            var actual=HugePanelReader.MotionSample(ship,replay.lastSelection,selected,measurement,()=>(int)expected["ageMs"],readerVersion,dx,
                                crop,rows,replay.motionState,(int)record["atMs"]);
                            motionCounts.Add(actual);
                            if(Json.Encode(actual)!=Json.Encode(expected)){
                                differs++;
                                Console.Error.WriteLine("Different motion reading at slot "+slot);
                            }
                        }
                    }
#endif
                    if(!analyzePanels && Json.Encode(result)!=Json.Encode(saved)){
                        if(++differs<=5)Console.Error.WriteLine("Different observation at slot "+slot);
                    }
                    foreach(var c in rows??new OverviewContact[0]){
                        if(c.Icon==NpcIcon.Unknown || !c.Distance.HasValue || c.Bracket==IncomingAggression.Unknown)continue;
                        contacts++;
                        if(c.Radial.HasValue){radials++;continue;}
                        string gap=HugePanelReader.RadialGap(crop,c.Row,dx.Value);
                        if(!gaps.ContainsKey(gap))gaps[gap]=0;
                        gaps[gap]++;
                    }
                }
            }
#if MOTION_11D
            if(motionCheck!=null && !analyzePanels){
                if(Json.Encode(motionCounts.Report())!=Json.Encode(motionCheck) || !Equals(summary.Get("inputEvents"),0) ||
                    !Equals(summary.Get("observationOnly"),true))differs++;
                Console.WriteLine(Json.Encode(motionCounts.Report()));
            }
#endif
            if(analyzePanels){
                Console.WriteLine(Json.Encode(new {offline=true,readerVersion,recordedAges=true,frames=replay.readings,
                    missingLayout=replay.invalid,contacts,radials,gaps,replay.blocks,inputEvents=0}));
                return replay.readings>0 && replay.readings==(int)summary["overviewSamples"]?0:1;
            }
            Console.WriteLine(Json.Encode(new {targetSelection=replay.selector.Policy.Report(),frames=replay.readings,differs,contacts,radials,gaps,
                changes=replay.changes,proposals=replay.proposals,replay.proposedW,replay.proposedE,replay.cooldowns,replay.blocks}));
            bool matches=replay.readings>0 && replay.readings==(int)summary["overviewSamples"] && differs==0;
            if(verifyAsync){
                bool accepted=matches && VerifyDialogue(summary,dir);
                Console.WriteLine((accepted?"PASS":"FAIL")+" async Shadow dialogue and replay");
                return accepted?0:1;
            }
            return matches?0:1;
        }
#if MOTION_11D
        // Only after exact historical replay. Keep the original clock and policy.
        // This separate report never replaces the events the pilot actually saw.
        static int AnalyzeMotion(string dir){
            var summary=Json.Parse(File.ReadAllText(Path.Combine(dir,"summary.json"))).AsMap();
            if(!summary.ContainsKey("motionCheck"))return 2;
            var analysis=new HugeShadow(RecordedPolicy(summary));
            var counts=new MotionCounts();
            int consecutive=0,longest=0;
            foreach(string line in File.ReadLines(Path.Combine(dir,"samples.jsonl"))){
                var record=Json.Parse(line).AsMap();
                if(record.Get("hud")==null){analysis.selector.Reset();consecutive=0;}
                if(record.Get("panel")==null)continue;
                int slot=(int)record["slot"],at=(int)record["atMs"];
                string suffix=slot.ToString("D4")+".png";
                using(var crop=new Bitmap(Path.Combine(dir,"panel-"+suffix)))
                using(var ship=new Bitmap(Path.Combine(dir,"ship-"+suffix))){
                    int? selected,dx;
                    var rows=HugePanelReader.ShadowRows(crop,out selected,out dx,Reader);
                    var hud=HugeHud.TryRead(ship,HugePanelReader.ShipArea,120);
                    var panel=analysis.Evaluate(rows,selected,hud!=null,at,(int)record["panel"].AsMap()["ageMs"]);
                    var sample=HugePanelReader.MotionSample(ship,analysis.lastSelection,selected,hud,
                        ()=>(int)record["motion"].AsMap()["ageMs"],Reader,dx,crop,rows,analysis.motionState,at);
                    counts.Add(sample);
                    consecutive=sample.Get("block")==null?consecutive+1:0;
                    longest=Math.Max(longest,consecutive);
                    Console.WriteLine(Json.Encode(new {offline=true,frameSeq=slot+1,atMs=at,panel,motion=sample}));
                }
            }
            Console.WriteLine(Json.Encode(new {offline=true,readerVersion=Reader,sourceRun=summary.Get("run"),
                recordedAges=true,analysis.readings,missingLayout=analysis.invalid,longest,
                analysis.proposedW,analysis.proposedE,motionCheck=counts.Report(),inputEvents=0}));
            return counts.Paired>0 && counts.Paired==(int)summary["overviewSamples"]?0:1;
        }
#endif
        static TargetSelectionPolicy RecordedPolicy(Map summary){
            return summary.ContainsKey("targetSelection")?TargetSelectionPolicy.Restore(summary["targetSelection"].AsMap()):
                TargetSelectionPolicy.Default;
        }
        static void Tests(){
            Prepare();
#if MOTION_11D
            HugePanelReader.CheckMotion(null);
            ContactContinuityTests.Check();
#endif
            string rights=Json.Encode(new {version=1,senior=new[]{"dispatch_pilot"},skills=new string[0],
                pilot=new[]{"get_window","screenshot","ship_telemetry","click","shortcut","press_key"},
                reflexes=new[]{"maneuver","group"}});
            Verify(Server.PilotShadowAllowed(RolePolicy.Parse(rights)),"pilot permissions");
            foreach(string name in new[]{"group","ship_telemetry","screenshot","maneuver","dispatch_pilot"}){
                var reduced=Json.Parse(rights).AsMap();
                foreach(string key in new[]{"senior","pilot","reflexes"})
                    reduced[key]=((object[])reduced[key]).Where(x=>!Equals(x,name)).ToArray();
                Verify(!Server.PilotShadowAllowed(RolePolicy.Parse(Json.Encode(reduced))),"missing "+name);
            }
            var shadow=new HugeShadow();
            var contact=new OverviewContact{Icon=NpcIcon.SmallTriangle,Bracket=IncomingAggression.Aggressing,
                Row=229,Selected=true,Distance=18000,Velocity=200,Radial=-100};
            var rows=new[]{contact};
            Func<int,int?,Map> read=(ms,km)=>Json.Parse(Json.Encode(shadow.Evaluate(rows,km,true,ms,10))).AsMap();
            Verify(read(0,18).Str("block")=="verify_again","first");
            Verify(read(400,18).Str("proposed")=="E","approaching");
            Verify((bool)read(1000,18)["cooldown"],"rate limit");
            var lagging=read(1400,30);
            Verify(lagging.Str("proposed")=="E" && Equals(lagging["selectedKm"],30) &&
                lagging.Get("block")==null,"18 km Overview, independent 30 km Selected Item");
            contact.Radial=null;
            read(2000,18);
            Verify(read(2400,18).Str("block")=="await_radial","no radial");
            contact.Distance=30000;contact.Radial=100;
            read(3000,30);
            Verify(read(3400,30).Str("proposed")=="W","receding");
            Verify(shadow.proposedW==1 && shadow.proposedE==2 && shadow.cooldowns==1 &&
                shadow.blocks["await_radial"]>0 &&
                shadow.readings==shadow.proposals+shadow.cooldowns+shadow.blocks.Values.Sum(),"decision totals");
            Verify(read(4400,30).Str("block")=="verify_again","gap");
            Verify(read(5000,null).Str("proposed")=="W","unreadable Selected Item is diagnostic only");
            Verify(Json.Encode(shadow.Evaluate(rows,30,true,5400,501)).Contains("invalid_capture"),"stale");
            Verify(Json.Encode(shadow.Evaluate(rows,30,false,6000,0)).Contains("hud_unrecognized"),"missing hud");
            Verify(Json.Encode(shadow.Evaluate(null,null,true,6400,0)).Contains("layout"),"layout");
            var dir=Path.Combine("bin","huge-hud","shadow-test-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            using(var frame=new Bitmap(1920,1008)){
                using(var panel=new Bitmap(Path.Combine(Root,"direct","after.png")))
                using(var ship=new Bitmap(Path.Combine(Root,"samples","P09-hud.png")))
                using(var g=Graphics.FromImage(frame)){
                    g.DrawImage(panel,new Rectangle(1376,0,544,610),0,0,544,610,GraphicsUnit.Pixel);
                    g.DrawImage(ship,new Rectangle(620,602,640,406),0,0,640,406,GraphicsUnit.Pixel);
                }
                int n=0;
                var tuned=TargetSelectionPolicy.Restore(new Map{{"version",1},{"threatM",17000},
                    {"lookAheadMs",900},{"switchAdvantageM",1250}});
                var summary=new HugeShadow(tuned).Record(dir,2,()=>{n++;return (Bitmap)frame.Clone();},
                    ()=>{if(n==5)throw new FocusUnavailable("focus_lost");},CancellationToken.None);
                var m=Json.Parse(Json.Encode(summary)).AsMap();
                var saved=RecordedPolicy(Json.Parse(File.ReadAllText(Path.Combine(dir,"summary.json"))).AsMap());
                Verify(Json.Encode(saved.Report())==Json.Encode(tuned.Report()) &&
                    RecordedPolicy(new Map())==TargetSelectionPolicy.Default,"recorded selection policy");
                Verify(n==5 && (int)m["hudSamples"]==4 && (int)m["overviewSamples"]==2 &&
                    (int)m["missingLayout"]==0 && (int)m["missingHud"]==0 &&
                    m.Str("reason")=="focus_lost" && (int)m["inputEvents"]==0,"guard "+Json.Encode(m));
                string asyncDir=null;
#if MOTION_11D
                // Same-frame pair from the passive preflight, repeated by the test clock only.
                using(var panel=new Bitmap(Path.Combine(Root,"samples","motion","Keep30Shift-panel.png")))
                using(var ship=new Bitmap(Path.Combine(Root,"samples","motion","Keep30Shift-hud.png")))
                using(var g=Graphics.FromImage(frame)){
                    g.DrawImage(panel,Panel,0,0,panel.Width,panel.Height,GraphicsUnit.Pixel);
                    g.DrawImage(ship,HugePanelReader.ShipArea,0,0,ship.Width,ship.Height,GraphicsUnit.Pixel);
                }
#endif
                Server.TestShadowJob(dir,(run,seconds)=>{
                    var recording=Directory.CreateDirectory(Path.Combine(dir,run.Id)).FullName;
                    if(asyncDir==null)asyncDir=recording;
                    return new HugeShadow(tuned).Record(recording,seconds,
                        ()=>(Bitmap)frame.Clone(),()=>{},run.Token,run);
                });
#if MOTION_11D
                var result=Json.Parse(File.ReadAllText(Path.Combine(asyncDir,"summary.json"))).AsMap();
                var motion=result["motionCheck"].AsMap();
                var latest=motion["lastMotion"].AsMap();
                Verify(Equals(result["overviewSamples"],motion["paired"]) && (int)motion["consistent"]>0 &&
                    latest.Str("mode")=="E" && Equals(latest["setpointKm"],30) &&
                    Equals(latest["velocityColumnsDx"],-3) && latest.Str("bandIfSameTarget")=="maintain" &&
                    Equals(latest["hudTargetConfirmed"],true) && latest.Get("motionTargetRef")!=null &&
                    Equals(latest["motionTargetRef"],latest["selectedRef"]) && Equals(motion["inputEnabled"],false),"paired preview "+Json.Encode(latest));
                Verify(Replay(asyncDir,true)==0,"paired replay");
#endif
            }
            Console.WriteLine("PASS Shadow: pilot permissions, HUD, Overview, W/E, counters, cooldown, gaps, independent ranges, stale, focus loss.");
        }
        static int Main(string[] args){
            bool panels=args.Length==2 && args[0]=="--analyze-panels";
            string replay=args.Length==2 && (args[0]=="--replay" || args[0]=="--verify-async" || panels)?Path.GetFullPath(args[1]):null;
#if MOTION_11D
            bool analyze=args.Length==2 && args[0]=="--analyze-motion";
            string check=args.Length==2 && (args[0]=="--check-archive" || analyze)?Path.GetFullPath(args[1]):null;
            if(replay==null && check==null && args.Length!=1)return 2;
#else
            if(replay==null && args.Length!=1)return 2;
#endif
            Directory.SetCurrentDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,".."));
            AppDomain.CurrentDomain.AssemblyResolve+=(s,e)=>new System.Reflection.AssemblyName(e.Name).Name=="Tesseract"
                ?System.Reflection.Assembly.LoadFrom(Path.GetFullPath("bin/motion-ocr/package/lib/net48/Tesseract.dll")):null;
#if MOTION_11D
            if(check!=null){
                if(Directory.GetFiles(check,"panel-*.png").Length>0){
                    int status=Replay(check);
                    if(analyze)return status==0?AnalyzeMotion(check):status;
                    if(status!=0 || Directory.GetFiles(check,"ship-*.png").Length==0)return status;
                    HugePanelReader.CheckMotion(check);
                    return 0;
                }
                if(analyze)return 2;
                Prepare();HugePanelReader.CheckMotion(check);return 0;
            }
#endif
            if(replay!=null)return Replay(replay,args[0]=="--verify-async",panels);
            if(args[0]=="--test"){
                try{Tests();}
                catch(Exception error){Console.Error.WriteLine(error);return 1;}
            }
            else if(args[0]=="--capture" || args[0]=="--pilot-capture")Server.ServeShadow(args[0]=="--pilot-capture");
            else return 2;
            return 0;
        }
    }
}
