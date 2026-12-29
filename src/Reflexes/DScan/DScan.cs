#if DSCAN
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    sealed partial class Server
    {
        // Serializes the existing session and background samples. The reader remains
        // available for cancellation while a key is down.
        readonly object deviceGate=new object();
        readonly CancellationTokenSource scanStop=new CancellationTokenSource();
        volatile CancellationTokenSource currentScan;
        void RequestScanStop()
        {
            var request=currentScan;
            if(request!=null) request.Cancel();
        }
        readonly Stopwatch scanClock=Stopwatch.StartNew();
        Timer scanTimer;
        readonly object scheduleGate=new object();
        readonly Random cadence=new Random();
        string profile="fixed";
        const int FieldLimit=5;
        bool FieldTest { get { return profile=="field_test"; } }
        bool Requires360 { get { return profile=="site" || FieldTest; } }
        readonly System.Collections.Generic.List<object> fieldSamples=new System.Collections.Generic.List<object>(FieldLimit);
        bool preview360;
        ScanHeader header;
        string headerBefore,failedStage;
        int fixedSeconds=10;
        long dueAt;
        void Schedule()
        {
            interval=Requires360?cadence.Next(7,16):fixedSeconds;
            dueAt=scanClock.ElapsedMilliseconds+interval*1000L;
            scanTimer.Change(interval*1000,Timeout.Infinite);
        }
        void CancelSchedule()
        {
            lock(scheduleGate) {
                if(scanTimer!=null) scanTimer.Dispose();
                scanTimer=null;
            }
        }
        Rectangle bounds;
        string preview,reason,utc,image;
        ScanText previous;
        long previewAt,sampledAt;
        int? previousCount,delta;
        string[] added=new string[0];
        int width,height,dpi,interval=10,scanId,missed,changes,hudWaits;
        ScanText latest;
        bool pending,changed,rawChanged,baseline;
        bool interruptOnThreat;
        string guardDetail;
        bool Alert { get { return reason=="dscan_alert"; } }
        string[] alerts=new string[0];

        void Disarm(string why)
        {
            CancelSchedule();
            Sensor("scan");
            if(why==null) fieldSamples.Clear();
            guardDetail=null;
            header=null; headerBefore=null; failedStage=null;
            interruptOnThreat=false;
            preview=null; reason=why;
            image=null; latest=null; pending=why!=null;
            previous=null; alerts=new string[0]; changes=0;
            previousCount=delta=null; added=new string[0];
        }

        object ScanAwareCall(string name,Map args,CancellationToken token,CallTrace trace,Func<Bitmap,string> verifyImage=null)
        {
            if(session.Halted || stopped) return Session.Report(new {status="stopped"},true);
            // The timer and game input share deviceGate. No command can slip between
            // detection and this interlock, even if it was queued during capture.
            if(Alert && name!="screenshot" && name!="get_window" && name!="get_keyboard" && name!="get_cursor" &&
                !(name=="dscan" && (Object.Equals(args.Get("action"),"status") || Object.Equals(args.Get("action"),"stop"))))
            {
                if(trace!=null) { trace.Status="rejected"; trace.Reason="dscan_alert"; trace.Stage="guard"; }
                var message=new {type="text",text=Json.Encode(new {status="rejected",reason="dscan_alert",
                    inputCompleted=false,releaseSucceeded=true,visualConfirmed=false,visualStatus="no_frame",
                    inputEvents=0,recovery="Interrupt the current task. Inspect D-Scan and a fresh screenshot. Do not retry. Use dscan stop to clear the alert, then observe again before any new action."})};
                return new {content=new object[]{message}.Concat(ScanBlocks()).ToArray(),isError=true};
            }
            if(name=="dscan")
            {
                try {
                    token.ThrowIfCancellationRequested();
                    return ControlScan(args,token);
                }
                catch(Exception ex) {
                    session.NoteGuardFailure(ex.Message,ex is FocusUnavailable,source:"dscan");
                    if(trace!=null) trace.Fail(ex.Message,ex,session.Halted,session.ReleaseFailed);
                    return Session.Report(new {status="rejected",reason=ex.Message,running=scanTimer!=null},true);
                }
            }
            if((name=="type_bookmark" || name=="press_key" && Equals(args.Get("key"),"Ctrl+B")) && scanTimer!=null){
                if(trace!=null){trace.Status="rejected";trace.Reason="stop_dscan_first";trace.Stage="guard";}
                return Session.Report(new {status="rejected",reason="stop_dscan_first",inputEvents=0,inputCompleted=false,releaseSucceeded=true,visualConfirmed=false,visualStatus="no_frame"},true);
            }
            var result=session.Call(name,args,token,trace,verifyImage);
            if((!pending && !Alert) || stopped || session.Halted) return result;
            var reply=Json.Parse(Json.Encode(result)).AsMap();
            if(!Object.Equals(reply["isError"],false)) return result;
            var parts=((object[])reply["content"]).ToList();
            parts.AddRange(ScanBlocks());
            return new {content=parts,isError=false};
        }

        object[] ScanBlocks(object[] saved=null)
        {
            long age=scanClock.ElapsedMilliseconds-sampledAt;
            int planned; long? next;
            lock(scheduleGate) {
                planned=interval;
                next=scanTimer==null?(long?)null:Math.Max(0,dueAt-scanClock.ElapsedMilliseconds);
            }
            bool fresh=latest!=null && age<(Requires360?15:fixedSeconds)*1000L;
            var note=new {type="text",text=Json.Encode(new {dscan=new {
                status=reason!=null?"paused":scanTimer==null?"off":latest==null?"waiting":fresh?"sample":"stale",
                reason,guardDetail,profile=scanTimer==null?"off":profile,intervalSeconds=planned,nextInMs=next,
                failedStage,headerBefore=fresh?headerBefore:null,headerAfter=fresh?latest.HeaderMethod:null,
                interruptOnThreat,inputBlocked=Alert,triggerHints=Alert?latest.Hits:null,
                fieldTestComplete=fieldSamples.Count==FieldLimit,
                fieldSamples=saved??(FieldTest && (scanTimer!=null || fieldSamples.Count>0 || reason!=null)?fieldSamples.ToArray():null),
                angle360Detected=fresh?(bool?)latest.Angle360:null,angleMethod=fresh?latest.AngleMethod:null,scanId,missed,changes,hudWaits,
                capturedUtc=latest==null?null:utc,ageMs=latest==null?(long?)null:age,
                changed=fresh?(bool?)changed:null,observationOnly=true,refreshConfirmed=false,
                baseline=fresh && baseline,rawTextChanged=fresh?(bool?)rawChanged:null,
                comparisonBasis=fresh?latest.Basis:null,headerExcluded=fresh && latest.HeaderExcluded,
                typeEstimates=fresh?latest.Types:null,typeOcr=fresh?latest.TypeOcr:null,
                emptyLabelDetected=fresh && latest.Empty,
                visibleRowEstimate=fresh && (latest.Empty || latest.Rows.Length>0)?(int?)latest.Rows.Length:null,
                rowDelta=fresh?delta:null,newVisibleText=fresh?added:null,
                currentHints=fresh?latest.Hits:null,hintsSinceDelivery=alerts,
                imageFollows=fresh,simulation=session.MouseSimulation
            }})};
            pending=false; changes=0; alerts=new string[0];
            if(!fresh) return new object[]{note};
            return new object[]{note,new {type="image",mimeType="image/jpeg",data=image}};
        }

        object ControlScan(Map args,CancellationToken token)
        {
            string action=args.Str("action");
            if(action=="stop" || action=="status")
            {
                args.Only("action");
                if(action=="stop") {
                    var saved=FieldTest && reason!=null && fieldSamples.Count<FieldLimit?fieldSamples.ToArray():null;
                    if(Alert) session.InvalidateScanSource();
                    Disarm(null);
                    return new {content=ScanBlocks(saved),isError=false};
                }
                return new {content=ScanBlocks(),isError=false};
            }
            bool configure=action=="configure";
            if(configure && scanTimer==null) throw new InvalidOperationException("fresh_preview_required");
            if(!configure && scanTimer!=null) throw new InvalidOperationException("stop_dscan_first");
            var d=session.ScanDevice;
            if(session.Bindings.Combat.Key("directional_scan")!="V") throw new InvalidOperationException("verify_v_binding");
            if(action=="start" || configure)
            {
                args.Only(configure?"action profile intervalSeconds interruptOnThreat":"action previewId profile intervalSeconds interruptOnThreat");
                if(args.ContainsKey("interruptOnThreat") && !(args.Get("interruptOnThreat") is bool))
                    throw new ArgumentException("invalid_interruptOnThreat");
                bool interrupt=args.ContainsKey("interruptOnThreat")?(bool)args["interruptOnThreat"]:configure && interruptOnThreat;
                if(!configure && (preview==null || preview!=args.Str("previewId") || scanClock.ElapsedMilliseconds-previewAt>60000))
                    throw new InvalidOperationException("fresh_preview_required");
                string selected=configure?args.Str("profile"):args.Str("profile","fixed");
                if(selected!="fixed" && selected!="site" && selected!="field_test") throw new ArgumentException("invalid_profile");
                if(configure && (FieldTest || selected=="field_test")) throw new ArgumentException("stop_dscan_first");
                if(selected!="fixed" && args.ContainsKey("intervalSeconds")) throw new ArgumentException("invalid_intervalSeconds");
                int seconds=args.Num("intervalSeconds",5,120,10);
#if DIRECT_PILOT
                // Its first V is a gesture of the pilot like any other.
                session.AwaitRest(token);
#endif
                CheckPanelGeometry(d);
                var win=d as EveWindow;
                if(win!=null) win.Enter();
                try {
                    d.Check();
                    if(selected!="fixed") {
                        bool full=preview360;
                        if(configure) using(var part=Panel(d)) full=ScanText.Read(part,false,header).Angle360;
                        if(!full) throw new InvalidOperationException("dscan_verify_360");
                    }
                } finally { if(win!=null) win.Leave(); }
                token.ThrowIfCancellationRequested();
                CancelSchedule();
                preview=null; reason=null; interruptOnThreat=interrupt;
                if(!configure) missed=scanId=hudWaits=0;
                lock(scheduleGate) {
                    profile=selected; fixedSeconds=seconds;
                    currentScan=new CancellationTokenSource();
                    scanTimer=new Timer(Tick,currentScan,Timeout.Infinite,Timeout.Infinite);
                    Schedule();
                }
                return new {content=ScanBlocks(),isError=false};
            }
            if(action!="preview") throw new ArgumentException("invalid_action");
            args.Only("action x y width height");
            Disarm(null);
            var window=d as EveWindow;
            if(window!=null) window.Enter();
            try {
                d.Check();
                width=d.Width; height=d.Height; dpi=d.Dpi;
                bounds=new Rectangle(args.Num("x",0,width-1),args.Num("y",0,height-1),
                    args.Num("width",260,1200),args.Num("height",160,1200));
                if(bounds.Right>width || bounds.Bottom>height) throw new ArgumentException("outside_client");
                using(var part=Panel(d)) {
                    var calibration=ScanText.Read(part,false,null,true);
                    preview360=calibration.Angle360;
                    header=calibration.Reference;
                    token.ThrowIfCancellationRequested();
                    d.Check();
                    preview=Guid.NewGuid().ToString("N");
                    previewAt=scanClock.ElapsedMilliseconds;
                    return new {content=new object[]{new {type="text",text=Json.Encode(new {previewId=preview,
                        expiresMs=60000,headerVerified=true,headerMethod=calibration.HeaderMethod,headerReference=header!=null,
                        angle360Detected=preview360,angleMethod=calibration.AngleMethod,simulation=session.MouseSimulation,inputEvents=0})},
                        new {type="image",mimeType="image/jpeg",data=EncodePanel(part)}},isError=false};
                }
            } finally { if(window!=null) window.Leave(); }
        }

        static string EncodePanel(Bitmap part)
        {
            using(var buffer=new MemoryStream()) {
                part.Save(buffer,ImageFormat.Jpeg);
                return Convert.ToBase64String(buffer.ToArray());
            }
        }
        void CheckPanelGeometry(Device d)
        {
            if(d.Width!=width || d.Height!=height || d.Dpi!=dpi)
                throw new InvalidOperationException("geometry_changed");
        }
        Bitmap Panel(Device d)
        {
            CheckPanelGeometry(d);
            d.Check();
            using(var full=d.Capture()) {
                d.Check();
                if(hudTimer!=null)ObserveHud(full);
                return full.Clone(bounds,PixelFormat.Format32bppRgb);
            }
        }

        void Tick(object unused)
        {
            lock(scheduleGate) {
                if(stopped || scanTimer==null || currentScan!=unused || currentScan.IsCancellationRequested) return;
                Schedule();
            }
            // A fixed 5 s interval can repeatedly coincide with the same phase
            // of the 100 ms HUD timer. Only wait behind a passive HUD read.
            bool waited=false;
            if(!Monitor.TryEnter(deviceGate)){
                if(Volatile.Read(ref hudBusy)==0 || !Monitor.TryEnter(deviceGate,100)){
                    Interlocked.Increment(ref missed);return;
                }
                waited=true;
            }
            try {
                if(stopped || scanTimer==null || session.Halted || currentScan!=unused || currentScan.IsCancellationRequested) return;
#if DIRECT_PILOT
                if(session.LostControl){Disarm("control_lost");return;}
#endif
                if(waited){
                    hudWaits++;
                    if(hudTimer==null || hudPause!=null){missed++;return;}
                }
                using(var linked=CancellationTokenSource.CreateLinkedTokenSource(scanStop.Token,currentScan.Token))
                {
                var d=session.ScanDevice;
                var win=d as EveWindow;
                var token=linked.Token;
                var trace=log==null?null:log.Begin("dscan_tick",null,Stopwatch.GetTimestamp());
                KeyPress press=null;
                string stage="before_v";
                try {
                    d.GuardDetail=null;
                    d.Trace=trace;
                    if(trace!=null) { trace.Enter(); trace.Stage=stage; trace.Delivery="local"; }
                    if(win!=null) win.Enter();
                    token.ThrowIfCancellationRequested();
#if CAPTURE_ONLY
                    DScanFixture.BeforeTick(d,scanId);
#endif
                    using(var before=Panel(d)) {
                        var check=ScanText.Read(before,false,header);
                        headerBefore=check.HeaderMethod;
                        if(trace!=null) trace.Fields["headerBefore"]=headerBefore;
                        if(Requires360 && !check.Angle360) throw new InvalidOperationException("dscan_verify_360");
                    }
                    var pos=d.ReadCursor();
                    if(!(bool)pos["insideClient"]) throw new InvalidOperationException("cursor_outside_client");
                    int x=(int)pos["x"],y=(int)pos["y"];
                    press=new KeyPress(new Map{{"key","V"}},session.Bindings);
                    stage="press_v";
                    if(trace!=null) trace.Stage=stage;
                    press.Run(d,session.ScanPointer,x,y,token);
                    stage="after_v";
                    if(trace!=null) trace.Stage=stage;
                    session.ScanPointer.WaitAt(x,y,650,token);
                    press.VerifyReleased(d);
                    using(var after=Panel(d)) {
                        sampledAt=scanClock.ElapsedMilliseconds;
                        utc=DateTime.UtcNow.ToString("O");
                        latest=ScanText.Read(after,true,header);
                        if(trace!=null) trace.Fields["headerAfter"]=latest.HeaderMethod;
                        if(Requires360 && !latest.Angle360) throw new InvalidOperationException("dscan_verify_360");
                        token.ThrowIfCancellationRequested();
                        d.Check();
                        image=EncodePanel(after);
                        int? count=latest.Empty || latest.Rows.Length>0 ? (int?)latest.Rows.Length:null;
                        delta=count-previousCount;
                        previousCount=count;
                        baseline=previous==null;
                        added=baseline?new string[0]:latest.AddedSince(previous);
                        rawChanged=!baseline && previous.RawSignature!=latest.RawSignature;
                        changed=!baseline && (previous.Basis!=latest.Basis || previous.Signature!=latest.Signature);
                        if(changed) changes++;
                        previous=latest;
                        alerts=alerts.Union(latest.Hits).ToArray();
                        scanId++; pending=true;
                        if(FieldTest) {
                            fieldSamples.Add(new {scanId,capturedUtc=utc,visibleRowEstimate=count,changed,baseline,
                                rawTextChanged=rawChanged,comparisonBasis=latest.Basis,headerExcluded=latest.HeaderExcluded,
                                angle360Detected=latest.Angle360,hints=latest.Hits});
                            // Keep the last observation and report until stop/new preview.
                            if(scanId>=FieldLimit) CancelSchedule();
                        }
                        if(interruptOnThreat && latest.Hits.Length>0) {
                            CancelSchedule();
                            reason="dscan_alert";
                            session.InvalidateScanSource();
                        }
                        if(SensorSink!=null)Sensor("scan",new {scanId,hits=latest.Hits.Length,inputBlocked=Alert},
                            latest.Hits.Length>0?"threat":"clear",scanClock.ElapsedMilliseconds-sampledAt);
                        if(trace!=null) {
                            trace.Fields["inputBlocked"]=Alert;
                            trace.Status="captured"; trace.Fields["scanId"]=scanId;
                            trace.Fields["scanProfile"]=profile; trace.Fields["nextIntervalSeconds"]=interval;
                            trace.Fields["changed"]=changed; trace.Fields["missed"]=missed;
                            trace.Fields["comparisonBasis"]=latest.Basis; trace.Fields["baseline"]=baseline;
                            trace.Fields["visibleRowEstimate"]=count; trace.Fields["rawTextChanged"]=rawChanged;
                            trace.Fields["headerExcluded"]=latest.HeaderExcluded;
                        }
                    }
                } catch(Exception ex) {
                    // Before V or after its release nothing is half done. Same rule as Session.
                    bool pressed=press!=null && press.Attempted;
                    bool whole=!pressed || (press.InputCompleted && !press.ReleaseFailed);
                    session.NoteGuardFailure(ex.Message,whole && (ex is FocusUnavailable ||
                        ex is PointerFault || ex.Message=="cursor_outside_client"),source:"dscan_tick");
                    bool release=press!=null && press.ReleaseFailed;
#if DIRECT_PILOT
                    var fault=ex as PointerFault;
                    if(fault!=null)GuardLog.Record(session.Id,new {tool="dscan_tick",reason=ex.Message,
                        pointerGuard=fault.Describe(),keyEvents=press==null?0:press.Events,releaseSucceeded=!release});
#endif
                    if(release || (ex is OperationCanceledException && ex.Message=="escape" && !token.IsCancellationRequested)) session.StopScanFault(release);
                    Disarm(release?"release_failed":ex.Message);
                    failedStage=stage;
                    guardDetail=d.GuardDetail;
                    session.InvalidateScanSource();
                    if(trace!=null) trace.Fail(reason,ex,session.Halted,release);
                } finally {
                    if(win!=null) win.Leave();
                    d.Trace=null;
                    if(trace!=null) { trace.Leave(); trace.Finish(); }
                }
                }
            } finally { Monitor.Exit(deviceGate); }
        }
    }
}
#endif
