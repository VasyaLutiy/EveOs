#if DSCAN
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS {
    sealed partial class Server {
        Timer droneTimer;
        Rectangle droneBounds;
        Rectangle distanceBounds;
        int controlRange;
        int droneWidth,droneHeight,droneDpi,droneBusy,droneMissed,droneSamples,uncertainTicks;
        long droneAt,droneGeneration;
        string droneImage,dronePause,droneUtc;
        bool droneGuard;
        DroneHistory droneHistory=new DroneHistory();

        void StopDrones(){
            Sensor("drone");
            droneGeneration++;
            if(droneTimer!=null) droneTimer.Dispose();
            droneTimer=null;droneGuard=false;dronePause=null;droneImage=null;uncertainTicks=0;
            droneHistory=new DroneHistory();droneBounds=distanceBounds=Rectangle.Empty;controlRange=0;droneSamples=droneMissed=0;
        }
        Bitmap CaptureDrones(out Bitmap distance){
            distance=null;
            if(droneBounds.IsEmpty) throw new InvalidOperationException("drone_region_required");
            var d=session.ScanDevice;var w=d as EveWindow;
            if(w!=null) w.Enter();
            try{
                if(d.Width!=droneWidth || d.Height!=droneHeight || d.Dpi!=droneDpi)
                    throw new InvalidOperationException("geometry_changed");
                d.Check();
                using(var frame=d.Capture()){
                    d.Check();
                    if(hudTimer!=null)ObserveHud(frame);
                    var panel=frame.Clone(droneBounds,PixelFormat.Format32bppRgb);
                    try{
                        if(!distanceBounds.IsEmpty) distance=frame.Clone(distanceBounds,PixelFormat.Format32bppRgb);
                        return panel;
                    }catch{panel.Dispose();throw;}
                }
            }finally{if(w!=null) w.Leave();}
        }
        void Publish(DroneReading reading,long at,string utc,string jpeg){
            uncertainTicks=0;
            droneHistory.Add(reading);droneSamples++;
            droneAt=at;droneUtc=utc;droneImage=jpeg;dronePause=null;
            if(SensorSink!=null)Sensor("drone",new {bay=reading.Bay,inSpace=reading.Space,idleHint=reading.Idle,
                countPending=droneHistory.Pending,observationOnly=true,outside=reading.Outside},
                reading.Bay+"/"+reading.Space+"/"+reading.Idle+"/"+reading.Outside+"/"+droneHistory.Pending,
                scanClock.ElapsedMilliseconds-at);
        }
        // look: the monitor or the pilot reads the panel, no key waits for it (#179).
        void PauseDrones(string reason,bool passiveFocus=false,bool look=false){
            Sensor("drone");
            // The headers can repaint separately. During a short gap keep sampling,
            // but invalidate the previous reading immediately, including the guard.
            if(reason=="drone_count_uncertain" && droneTimer!=null && ++uncertainTicks<=2){
                dronePause=reason;droneImage=null;droneMissed++;droneGeneration++;
                return;
            }
            SuspendDrones(reason);
            session.NoteGuardFailure(reason,passiveFocus,source:"drone",look:look);
        }
        void SuspendDrones(string reason){
            if(droneTimer!=null) droneTimer.Dispose();
            droneTimer=null;droneGeneration++;
            dronePause=reason;droneImage=null;
            droneHistory.Alerts.Add("drone_monitor_paused");
        }
        void DroneTick(object state){
            if(Interlocked.Exchange(ref droneBusy,1)!=0){Interlocked.Increment(ref droneMissed);return;}
            long generation=-1;
            try{
                Bitmap part,distance;int range;
                if(!Monitor.TryEnter(deviceGate)){Interlocked.Increment(ref droneMissed);return;}
                long at=scanClock.ElapsedMilliseconds;
                string utc=DateTime.UtcNow.ToString("o");
                try{
                    if(stopped || session.Halted || droneTimer==null || state!=droneTimer) return;
#if MANAGED_FLIGHT && COMBAT_REFLEX
                    if(combatCapture)return;
#endif
                    generation=droneGeneration;
                    range=controlRange;
                    part=CaptureDrones(out distance);
                }finally{Monitor.Exit(deviceGate);}
                // OCR and encoding never hold the input/D-Scan lock.
                using(part) using(distance){
                    var reading=DroneReading.Read(part);
                    if(distance!=null) reading.Measure(distance,range);
                    string jpeg=EncodePanel(part);
                    lock(deviceGate){
                        if(generation==droneGeneration && !stopped && !session.Halted) Publish(reading,at,utc,jpeg);
                    }
                }
            }catch(Exception ex){
                lock(deviceGate){if(generation==droneGeneration) PauseDrones(ex.Message,ex is FocusUnavailable,true);}
            }finally{Interlocked.Exchange(ref droneBusy,0);}
        }
        void SampleDrones(){
            droneGeneration++;
            long at=scanClock.ElapsedMilliseconds;string utc=DateTime.UtcNow.ToString("o");
            Bitmap distance;
            using(var part=CaptureDrones(out distance)) using(distance){
                var reading=DroneReading.Read(part);
                if(distance!=null) reading.Measure(distance,controlRange);
                Publish(reading,at,utc,EncodePanel(part));
            }
        }
        bool DroneClear(){
            return dronePause==null && droneHistory.CanWarp &&
                scanClock.ElapsedMilliseconds-droneAt<2000;
        }
        object[] DroneBlocks(bool imageRequested){
            var r=droneHistory.Last;
            long age=scanClock.ElapsedMilliseconds-droneAt;
            bool fresh=r!=null && age<2000 && dronePause==null;
            var note=new {type="text",text=Json.Encode(new {drone=new {
                running=droneTimer!=null,intervalMs=500,guardWarp=droneGuard,reason=dronePause,
                samples=droneSamples,missed=droneMissed,ageMs=r==null?(long?)null:age,capturedUtc=r==null?null:droneUtc,
                fresh,observationOnly=true,alerts=droneHistory.Alerts.ToArray(),
                recognition=fresh?(r.Compact?"compact":"ocr"):null,countPending=fresh && droneHistory.Pending,
                bay=fresh?(int?)r.Bay:null,inSpace=fresh?(int?)r.Space:null,limit=fresh?(int?)r.Limit:null,
                noItem=fresh && r.Empty,visibleRows=fresh?r.Lines:null,rowStates=fresh?r.States:null,damageRedPixels=fresh?r.RedPixels:null,
                healthHints=fresh?Enumerable.Range(0,r.Space).Select(i=>i>=r.RedPixels.Length || !r.RedPixels[i].HasValue?"unknown":r.RedPixels[i]>=3?"red_visible":"no_red_visible").ToArray():null,
                idleHint=fresh && r.Idle,controlRangeM=fresh?r.Range:null,selectedDistanceM=fresh?r.Distance:null,
                selectedOutsideRange=fresh && r.Distance.HasValue?(bool?)(r.Distance>r.Range):null,
                prewarp=DroneClear()?"none_visible":fresh && r.Space>0?"drones_out":"verify_manually",
                imageFollows=imageRequested && fresh
            }})};
            droneHistory.Alerts.Clear();
            if(imageRequested && fresh) return new object[]{note,new {type="image",mimeType="image/jpeg",data=droneImage}};
            return new object[]{note};
        }
        static object DroneFail(string reason,CallTrace trace){
            if(trace!=null){trace.Status="rejected";trace.Reason=reason;trace.Stage="guard";}
            return Session.Report(new {status="rejected",reason,inputEvents=0,inputCompleted=false,releaseSucceeded=true,visualConfirmed=false,visualStatus="no_frame"},true);
        }
        object DroneControl(Map args,CancellationToken token,CallTrace trace){
            string action=args.Str("action");
            if(action=="stop"){args.Only("action");StopDrones();return new {content=DroneBlocks(false),isError=false};}
            if(action=="monitor" || action=="status" || action=="drone_status" || action=="prewarp"){
                args.Only(action=="monitor"?"action x y width height guardWarp distanceRegion controlRangeM":"action x y width height distanceRegion controlRangeM");
                if(action=="monitor" && droneTimer!=null) throw new InvalidOperationException("monitor_already_running");
                bool guard=false;
                if(args.ContainsKey("guardWarp")){
                    if(!(args["guardWarp"] is bool)) throw new ArgumentException("invalid_guardWarp");
                    guard=(bool)args["guardWarp"];
                }
                if(args.Keys.Any(k=>k=="x" || k=="y" || k=="width" || k=="height")){
                    var d=session.ScanDevice;
                    var rect=new Rectangle(args.Num("x",0,20000),args.Num("y",0,20000),args.Num("width",180,1200),args.Num("height",90,1000));
                    if(rect.Right>d.Width || rect.Bottom>d.Height) throw new ArgumentException("outside_client");
                    if(rect!=droneBounds){
                        if(droneTimer!=null || droneGuard) throw new InvalidOperationException("stop_drone_monitor_first");
                        StopDrones();droneBounds=rect;droneWidth=d.Width;droneHeight=d.Height;droneDpi=d.Dpi;
                    }
                }
                if(args.ContainsKey("distanceRegion") || args.ContainsKey("controlRangeM")){
                    if(droneTimer!=null || droneGuard) throw new InvalidOperationException("stop_drone_monitor_first");
                    var region=args.Get("distanceRegion").AsMap();
                    region.Only("x y width height");
                    var dist=new Rectangle(region.Num("x",0,20000),region.Num("y",0,20000),region.Num("width",30,400),region.Num("height",12,100));
                    if(dist.Right>droneWidth || dist.Bottom>droneHeight) throw new ArgumentException("outside_client");
                    controlRange=args.Num("controlRangeM",1,2000000000);
                    distanceBounds=dist;
                }
                token.ThrowIfCancellationRequested();
                try{SampleDrones();}catch(Exception ex){
                    PauseDrones(ex.Message,ex is FocusUnavailable,true);
                    if(droneTimer==null || action=="monitor") throw;
                    // A brief OCR gap is an observation, never permission to warp.
                    if(trace!=null) trace.Status="observed";
                    return new {content=DroneBlocks(false),isError=false};
                }
                token.ThrowIfCancellationRequested();
                if(action=="monitor"){
                    droneGuard=guard;
                    Timer timer=null;
                    timer=new Timer(_=>DroneTick(timer),null,Timeout.Infinite,Timeout.Infinite);
                    droneTimer=timer;timer.Change(500,500);
                }
                if(trace!=null) trace.Status="observed";
                return new {content=DroneBlocks(true),isError=false};
            }
            throw new ArgumentException("invalid_action");
        }
        internal object DroneAwareCall(string name,Map args,CancellationToken token,CallTrace trace){
            if(stopped || session.Halted) return Session.Report(new {status="stopped",inputCompleted=false,releaseSucceeded=!session.ReleaseFailed,visualConfirmed=false,visualStatus="no_frame"},true);
            Func<Bitmap,string> verifyImage=null;
            if(Alert && !(name=="drone" && Equals(args.Get("action"),"stop"))) return ScanAwareCall(name,args,token,trace);
            if(name=="drone"){
                try{
                    string action=args.Str("action");
                    if(action!="engage" && action!="recall" && action!="launch") return DroneControl(args,token,trace);
                    const string common="action sessionId sourceFrameId operationId waitAfterMs regions format";
                    args.Only(action=="engage"?common+" targetConfirmed controlRangeM targetDistanceM":common);
                    if(action=="engage"){
                        if(!Equals(args.Get("targetConfirmed"),true)) return DroneFail("confirm_active_target",trace);
                        if(args.ContainsKey("controlRangeM") || args.ContainsKey("targetDistanceM")){
                            if(args.Num("targetDistanceM",0,2000000000)>args.Num("controlRangeM",1,2000000000))
                                return DroneFail("target_outside_control_range",trace);
                        }
                    }
                    args=new Map(args);
                    foreach(var k in new[]{"action","targetConfirmed","controlRangeM","targetDistanceM"}) args.Remove(k);
                    args["key"]=action=="launch"?"Shift+F":action=="recall"?"Shift+R":"F";
                    bool ready=dronePause==null && droneHistory.Last!=null && scanClock.ElapsedMilliseconds-droneAt<2000;
                    verifyImage=frame=>{
                        if(!ready) return "no_baseline";
                        // Never let a tick captured before the gesture overwrite its result.
                        droneGeneration++;
                        long at=scanClock.ElapsedMilliseconds;
                        string utc=DateTime.UtcNow.ToString("o");
                        dronePause="drone_check_unavailable";
                        if(frame.Width!=droneWidth || frame.Height!=droneHeight || session.ScanDevice.Dpi!=droneDpi)
                            return "geometry_changed";
                        using(var part=frame.Clone(droneBounds,PixelFormat.Format32bppRgb)){
                            var after=DroneReading.Read(part);
                            var status=droneHistory.VerifyChange(action,after);
                            Publish(after,at,utc,EncodePanel(part));
                            return status;
                        }
                    };
                    name="press_key";
                }catch(Exception ex){
                    // EVE not in front of the monitor is noted already, see PauseDrones. A
                    // second note without that would be a loss for good.
                    if(!(ex is FocusUnavailable))session.NoteGuardFailure(ex.Message,source:"drone");
                    return DroneFail(ex.Message,trace);
                }
            }
            if(droneGuard && (name=="shortcut" && Equals(args.Get("command"),"warp") ||
                (name=="press_key" || name=="click") && session.Bindings.Combat.Commands.Contains("warp") &&
                    Equals(args.Get(name=="click"?"modifier":"key"),session.Bindings.Combat.Key("warp")))){
                if(dronePause!=null) return DroneFail("drone_check_unavailable",trace);
                try{SampleDrones();}catch(Exception ex){PauseDrones(ex.Message,ex is FocusUnavailable);return DroneFail("drone_check_unavailable",trace);}
                if(!DroneClear()) return DroneFail("check_drones_before_warp",trace);
            }
            var result=ScanAwareCall(name,args,token,trace,verifyImage);
            if(droneHistory.Alerts.Count==0) return result;
            var reply=Json.Parse(Json.Encode(result)).AsMap();
            reply["content"]=((object[])reply["content"]).Concat(DroneBlocks(false)).ToArray();
            return reply;
        }
    }
}
#endif
