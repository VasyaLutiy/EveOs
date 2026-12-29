#if DSCAN
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    sealed partial class Server
    {
        Timer hudTimer;
        HudProfile hudProfile;
        ShipEvents hud;
        string hudPause;
        int hudBusy,hudMissed,hudFps,hudWidth,hudHeight,hudDpi;
        long hudStarted,hudCaptureMs,hudReadMs,hudRetryAt,hudTimerStarted,hudPausedAt;
        int hudRegions,hudPrinted,hudFallbacks,hudShared,hudOverruns,hudTicks,hudRejected;
        long hudPrintMs,hudScaleMs;
        string hudPath,hudRegionFailure;
        bool hudBound;
        // The gesture owns deviceGate. Its own fresh captures feed ShipEvents
        // while timer ticks cannot enter. Share only a completed snapshot with
        // concurrent status readers, never the device, journal cursor or lease.
        sealed class ModuleSnapshot
        {
            internal object Check;
            internal Map Telemetry;
            internal string Status;
            internal long At;
        }
        volatile ModuleSnapshot moduleSnapshot;
        void PublishModuleCheck(object check)
        {
            if(check==null){moduleSnapshot=null;return;}
            moduleSnapshot=new ModuleSnapshot{Check=check,Telemetry=hudTimer==null?null:HudSummary(true),
                Status=hudTimer!=null?"running":hudPause==null?"off":"paused",
                At=hudTimer==null?scanClock.ElapsedMilliseconds:hud.At};
        }
        object ModuleStatus(string name,Map args,CallTrace trace)
        {
            if(name!="ship_telemetry" || args.Count!=1 || !Equals(args.Get("action"),"status"))return null;
            var snapshot=moduleSnapshot;
            if(snapshot==null)return null;
            long age=scanClock.ElapsedMilliseconds-snapshot.At;
            if(age<0 || age>ShipEvents.FreshMs || !ReferenceEquals(snapshot,moduleSnapshot))return null;
            var data=snapshot.Telemetry==null?null:new Map(snapshot.Telemetry);
            if(data!=null)data["ageMs"]=age;
            if(trace!=null)trace.Status="ok";
            return Session.Report(new {status=snapshot.Status,inputEvents=0,shipTelemetry=data,
                moduleCheck=snapshot.Check},false);
        }
#if COMBAT_REFLEX
        MotionRecorder motion;
        void RecordMotion(Bitmap frame,ShipHud sample,long at,string source)
        {
            if(motion!=null && motion.Active)
                motion.Sample(frame,sample,hud.MwdReading,at,DateTime.UtcNow.AddMilliseconds(at-scanClock.ElapsedMilliseconds),
                    source,source=="timer" || source=="full"?(long?)hudCaptureMs:null);
        }
#endif
        void StopTelemetry()
        {
#if COMBAT_REFLEX
            if(motion!=null)motion.Close("stopped");
            motion=null;
#endif
            Sensor("hud");
            if(hudTimer!=null) hudTimer.Dispose();
            hudTimer=null;hud=null;hudPause=null;
        }
        void PauseTelemetry(string reason)
        {
#if COMBAT_REFLEX
            if(motion!=null)motion.Close("paused");
#endif
            Sensor("hud");
            if(hudTimer!=null)hudPausedAt=scanClock.ElapsedMilliseconds;
            if(hudTimer!=null)hudTimer.Dispose();
            hudTimer=null;hudPause=reason;
        }
        void CheckHudGeometry(Device d)
        {
            if(hudWidth!=d.Width || hudHeight!=d.Height || hudDpi!=d.Dpi)
                throw new InvalidOperationException("geometry_changed");
        }
        // Normal Mouse and panel captures may satisfy a sample without any extra capture.
        void ObserveHud(Bitmap frame)
        {
            hudBound=true;
            if(hudTimer==null)return;
            try {
                CheckHudGeometry(session.ScanDevice);
                ReadHud(frame,scanClock.ElapsedMilliseconds);
                hudShared++;hudPath="shared";
            } catch { PauseTelemetry("hud_observation_failed"); }
        }
        void ReadHud(Bitmap frame,long at,string source="shared")
        {
            int x=frame.Width/2+hudProfile.Offset,y=frame.Height-hudProfile.Bottom;
            AddHudSample(ShipHud.Read(frame,hudProfile,x,y,hudDpi),at);
#if COMBAT_REFLEX
            RecordMotion(frame,hud.Last,at,source);
#endif
            hudReadMs=scanClock.ElapsedMilliseconds-at;
        }
        void AddHudSample(ShipHud h,long at)
        {
            hud.Add(h,at,hudProfile);
            if(SensorSink==null)return;
            var changes=hud.Changes();
            var names=changes.Select(e=>(string)e["event"]).ToArray();
            var state=changes.Length==0?"baseline":
                (changes.Any(e=>Equals(e["alert"],true))?"alert:":"change:")+String.Join(",",names);
            if(h.Huge!=null){
                Sensor("hud",new {profile=hudProfile.Name,confidence=h.Confidence,
                    shieldPct=h.Shield,armorPct=h.Armor,hullPct=h.Hull,capacitorPct=h.Cap,
                    cloak=hud.CloakReading,mwd=hud.MwdReading,changes=names,
                    reason=h.Reason,hugeHud=h.Huge.Report(hud.Fit)},state,scanClock.ElapsedMilliseconds-at);
                return;
            }
            Sensor("hud",new {profile=hudProfile.Name,confidence=h.Confidence,
                shieldPct=h.Shield,armorPct=h.Armor,hullPct=h.Hull,capacitorPct=h.Cap,
                cloak=hud.CloakReading,mwd=hud.MwdReading,changes=names},state,scanClock.ElapsedMilliseconds-at);
        }
        internal static Rectangle HudRegion(int width,int height,HudProfile p,int dpi=120)
        {
            int x=width/2+p.Offset,y=height-p.Bottom;
            int left=-80,right=80,top=-80,bottom=80;
            foreach(var icon in new[]{p.Launcher,p.Cloak,p.Mwd,p.AlternateMwd}){
                left=Math.Min(left,icon.X-30);right=Math.Max(right,icon.X+30);
                top=Math.Min(top,icon.Y-30);bottom=Math.Max(bottom,icon.Y+30);
            }
            var box=Rectangle.FromLTRB(x+left,y+top,x+right+1,y+bottom+1+p.Bottom/2);
            if(width==1920 && height==1008 && dpi==120)
                foreach(var part in new[]{HugeHud.Region,HugeHud.Bank,HugeTooltip.Places})
                    box=Rectangle.Union(box,part);
            return Rectangle.Intersect(new Rectangle(0,0,width,height),box);
        }
        // Called under deviceGate inside the verified Session, never rebind the window.
        ShipHud SampleModule()
        {
            var d=session.ScanDevice;
            d.Check();
            if(hudTimer!=null){
                CheckHudGeometry(d);
                if(ReadRegion(d,scanClock.ElapsedMilliseconds,true))return hud.Last;
            } else {
                var profile=session.Bindings.Keyboard.Hud;
                var box=HudRegion(d.Width,d.Height,profile,d.Dpi);
                long render,scale;
                using(var part=d.PrintHudRegion(box,out render,out scale)){
                    d.Check();
                    if(part!=null)return ReadPart(part,box,d.Width,d.Height,d.Dpi,profile);
                }
            }
            using(var frame=d.Capture()){
                d.Check();
                ObserveHud(frame);
                return session.Bindings.Keyboard.Read(frame,d.Dpi);
            }
        }
        static ShipHud ReadPart(Bitmap part,Rectangle box,int width,int height,int dpi,HudProfile profile)
        {
            int x=width/2+profile.Offset-box.X,y=height-profile.Bottom-box.Y;
            var h=ShipHud.ReadArea(part,profile,x,y,dpi,box,new Size(width,height));
            h.CenterX+=box.X;h.CenterY+=box.Y;
            return h;
        }
        bool ReadRegion(Device d,long before,bool print)
        {
            var box=HudRegion(hudWidth,hudHeight,hudProfile,hudDpi);
            if(box.IsEmpty)return false;
            using(var part=print?d.PrintHudRegion(box,out hudPrintMs,out hudScaleMs):d.TryHudRegion(box)){
                d.Check();
                if(part==null){if(!print)hudRegionFailure="region_unavailable";return false;}
                long at=scanClock.ElapsedMilliseconds;
                var h=ReadPart(part,box,hudWidth,hudHeight,hudDpi,hudProfile);
                if(!print && !h.Matched && h.Huge==null){
                    hudRegionFailure=EveWindow.HasPixels(part)?h.Reason:"empty_region";
                    return false;
                }
                AddHudSample(h,at);
                hudCaptureMs=at-before;hudReadMs=scanClock.ElapsedMilliseconds-at;
                if(print){hudPrinted++;hudPath="printRegion";}
                else {hudRegions++;hudPath="clientRegion";}
                return true;
            }
        }
        string CaptureHud(string inspect,bool background=false)
        {
            var d=session.ScanDevice;
            var w=d as EveWindow;
            if(w!=null) w.Enter();
            try {
                // Never BeginFrame, rebind, activate, move the cursor or mint a source.
                CheckHudGeometry(d);
                d.CheckOperatorStop();d.Check();
                long before=scanClock.ElapsedMilliseconds;
#if COMBAT_REFLEX
                if(background && motion!=null && motion.Active){
                    // One guarded capture for both instruments. No new input source.
                    using(var frame=w==null?d.Capture():w.CaptureCombat()){
                        d.Check();
                        long at=scanClock.ElapsedMilliseconds;
                        hudCaptureMs=at-before;
                        ReadHud(frame,at,"timer");
                        hudPath="motion";
                        return null;
                    }
                }
#endif
                if(background){
                    if(before>=hudRetryAt){
                        if(ReadRegion(d,before,false))return null;
                        hudRejected++;
                        // Avoid a second failed GDI attempt on every sample.
                        hudRetryAt=before+2000;
                    }
                    // PrintWindow renders at native DPI. Only resample the HUD.
                    if(ReadRegion(d,before,true))return null;
                    hudFallbacks++;
                }
                using(var frame=d.Capture()){
                    d.Check();
                    long at=scanClock.ElapsedMilliseconds;
                    hudCaptureMs=at-before;
                    ReadHud(frame,at,"full");
                    hudPath=background?"fullFallback":"full";
                    if(inspect==null)return null;
                    var icon=inspect=="cloak"?hudProfile.Cloak:inspect=="mwd"?hud.Last.Propulsion??hudProfile.Mwd:null;
                    int radius=icon==null?76:28;
                    int x=hud.Last.CenterX+(icon==null?0:(int)Math.Round(icon.X*hud.Last.Scale));
                    int y=hud.Last.CenterY+(icon==null?0:(int)Math.Round(icon.Y*hud.Last.Scale));
                    var area=new Rectangle(x-radius,y-radius,2*radius,2*radius);
                    if(hud.Last.Huge!=null){
                        // Inspect the gauge or the module bank without identifying a fitted module.
                        area=inspect=="gauges"?HugeHud.Region:
                            new Rectangle(hud.Last.CenterX+114,hud.Last.CenterY-84,244,168);
                    }
                    if(!new Rectangle(0,0,frame.Width,frame.Height).Contains(area))
                        throw new ArgumentException("outside_hud");
                    using(var part=frame.Clone(area,PixelFormat.Format32bppRgb))return EncodePanel(part);
                }
            } finally { if(w!=null)w.Leave(); }
        }
        void HudTick(Timer state,int interval,ref long scheduled)
        {
            if(state!=hudTimer)return;
            long start=scanClock.ElapsedMilliseconds;
            if(!Monitor.TryEnter(deviceGate)){
                Interlocked.Increment(ref hudMissed);
                scheduled=start+interval;
                try { state.Change(interval,Timeout.Infinite); } catch(ObjectDisposedException){}
                return;
            }
            Interlocked.Exchange(ref hudBusy,1);
            try {
                if(state!=hudTimer || hudTimer==null || stopped || session.Halted)return;
                hudTicks++;
#if MANAGED_FLIGHT && COMBAT_REFLEX
                if(!combatCapture)
#endif
                if(start-hud.At>=interval/2 || hudPath!="shared")CaptureHud(null,true);
                long now=scanClock.ElapsedMilliseconds;
                if(now-start>interval)hudOverruns++;
                // A 294 ms read at 5 Hz must not sit idle waiting for 400 ms.
                scheduled=Math.Max(scheduled+interval,now+1);
                int delay=(int)(scheduled-now);
                state.Change(delay,Timeout.Infinite);
            } catch(Exception ex){
                PauseTelemetry(ex.Message);
                hudBound=false;
                session.NoteGuardFailure(ex.Message,ex is FocusUnavailable,source:"ship_telemetry",look:true);
            } finally {
                Interlocked.Exchange(ref hudBusy,0);
                Monitor.Exit(deviceGate);
            }
        }
        Map HudSummary(bool detail)
        {
            long now=scanClock.ElapsedMilliseconds;
            var data=hud.Snapshot(hudProfile,now,hudPause,detail);
#if COMBAT_REFLEX
            if(motion!=null)data["motion"]=motion.Summary();
#endif
            if(detail){
                data["samples"]=hud.Samples;data["gaps"]=hud.Gaps;
                long slots=hudFps==0?0:((hudTimer==null?hudPausedAt:now)-hudTimerStarted)/(1000/hudFps);
                data["missedTicks"]=Math.Max(hudMissed,slots-hudTicks);
                data["busyTicks"]=hudMissed;
                data["captureMs"]=hudCaptureMs;data["analysisMs"]=hudReadMs;
                data["dpi"]=hudDpi;data["capturePath"]=hudPath;
                data["regionSamples"]=hudRegions;data["fallbackSamples"]=hudFallbacks;
                data["printRegionSamples"]=hudPrinted;data["regionRejects"]=hudRejected;
                if(hudRejected!=0)data["lastRegionFailure"]=hudRegionFailure;
                if(hudPrinted!=0){data["lastPrintMs"]=hudPrintMs;data["lastHudScaleMs"]=hudScaleMs;}
                data["sharedSamples"]=hudShared;data["overruns"]=hudOverruns;
                if(hud.Last!=null && hud.Last.Visible){
                    data["hudCenterX"]=hud.Last.CenterX;data["hudCenterY"]=hud.Last.CenterY;
                }
                data["elapsedMs"]=now-hudStarted;data["targetFps"]=hudTimer==null?0:hudFps;
                data["expectCloak"]=hud.ExpectCloak;data["expectMwdOff"]=hud.ExpectMwdOff;
            }
            return data;
        }
        static bool Flag(Map args,string key,bool fallback)
        {
            if(!args.ContainsKey(key))return fallback;
            if(!(args[key] is bool))throw new ArgumentException("invalid_"+key);
            return (bool)args[key];
        }
        object HudControl(Map args,CancellationToken token)
        {
            string action=args.Str("action"),image=null;
            bool start=action=="start", watch=action=="watch",stop=action=="stop";
            if(!start && !watch && !stop && action!="status" && action!="sample" && action!="inspect")
                throw new ArgumentException("invalid_action");
            const string startKeys="action fps expectCloak expectMwdOff"
#if COMBAT_REFLEX
                +" recordMotion"
#endif
                ;
            args.Only(start?startKeys:watch?"action expectCloak expectMwdOff":
                action=="inspect"?"action indicator":"action");
            string inspect=action=="inspect"?args.Str("indicator"):null;
            if(inspect!=null && inspect!="cloak" && inspect!="mwd" && inspect!="gauges")
                throw new ArgumentException("invalid_indicator");
            if(stop || action=="status"){
#if COMBAT_REFLEX
                if(stop && motion!=null)motion.Close("stopped");
#endif
                var final=hud==null?null:HudSummary(true);
                if(stop)StopTelemetry();
                var response=Session.Report(new {status=hudTimer!=null?"running":hudPause!=null?"paused":"off",
                    inputEvents=0,shipTelemetry=final},false);
                if(hud!=null)hud.Delivered();
                return response;
            }
            token.ThrowIfCancellationRequested();
            if(watch){
                if(hudTimer==null)throw new ArgumentException("monitor_required");
                hud.Expect(Flag(args,"expectCloak",hud.ExpectCloak),Flag(args,"expectMwdOff",hud.ExpectMwdOff));
            } else {
                if(!hudBound)throw new ArgumentException("screenshot_required");
                if(start && hudTimer!=null)throw new ArgumentException("already_running");
                int fps=args.Num("fps",5,10,5);
                bool cloak=Flag(args,"expectCloak",false),off=Flag(args,"expectMwdOff",false);
                if(hudTimer==null){
                    var profile=HudProfile.Load();
                    var d=session.ScanDevice;
#if COMBAT_REFLEX
                    bool record=start && Flag(args,"recordMotion",false);
                    if(record && fps!=5)throw new ArgumentException("motion_requires_5fps");
                    if(record && (d.Width!=1920 || d.Height!=1008 || d.Dpi!=120))
                        throw new ArgumentException("motion_layout");
                    motion=record?new MotionRecorder(scanClock.ElapsedMilliseconds,
                        log==null || log.Disabled?null:log.RunId):null;
#endif
                    hudProfile=profile;
                    hud=new ShipEvents();hud.Expect(cloak,off);hudPause=null;
                    hudWidth=d.Width;hudHeight=d.Height;hudDpi=d.Dpi;
                    hudStarted=scanClock.ElapsedMilliseconds;hudMissed=0;
                    hudRegions=hudFallbacks=hudShared=hudOverruns=hudTicks=0;
                    hudPrinted=hudRejected=0;hudRegionFailure=null;hudPrintMs=hudScaleMs=0;
                    hudRetryAt=hudCaptureMs=hudReadMs=hudPausedAt=hudTimerStarted=0;hudFps=0;hudPath=null;
                }
                try {
                    image=CaptureHud(inspect);
                    if(start)token.ThrowIfCancellationRequested();
                }
                catch(OperationCanceledException){StopTelemetry();throw;}
                catch(Exception ex){
                    hudBound=false;PauseTelemetry(ex.Message);
                    session.NoteGuardFailure(ex.Message,ex is FocusUnavailable,source:"ship_telemetry",look:true);throw;
                }
                if(start){
                    hudFps=fps;
                    // Timer state identifies this particular run.
                    Timer run=null;
                    int interval=1000/fps;
                    long scheduled=scanClock.ElapsedMilliseconds+interval;
                    run=new Timer(_=>HudTick(run,interval,ref scheduled),null,Timeout.Infinite,Timeout.Infinite);
                    hudTimer=run;
                    hudTimerStarted=scanClock.ElapsedMilliseconds;
                    run.Change(interval,Timeout.Infinite);
                }
            }
            var blocks=new List<object>();
            blocks.Add(new {type="text",text=Json.Encode(new {status=hudTimer!=null?"running":"sample",inputEvents=0,
                shipTelemetry=HudSummary(false)})});
            if(image!=null)blocks.Add(new {type="image",mimeType="image/jpeg",data=image});
            hud.Delivered();
            return new {content=blocks.ToArray(),isError=false};
        }

        // Existing MCP replies use anonymous objects and dictionaries. Preserve all
        // original blocks, including images, without decoding/re-encoding their data.
        static object Field(object obj,string key)
        {
            var map=obj as Map;
            return map!=null?map.Get(key):obj.GetType().GetProperty(key).GetValue(obj,null);
        }
        object TelemetryCall(string name,Map args,CancellationToken token,CallTrace trace)
        {
            if(name=="ship_telemetry"){
                if(Alert && !Equals(args.Get("action"),"stop") && !Equals(args.Get("action"),"status"))
                    return ScanAwareCall(name,args,token,trace);
                try {
                    var response=HudControl(args,token);
                    if(trace!=null)trace.Status="ok";
                    return response;
                }catch(Exception ex){
                    if(trace!=null)trace.Fail(ex.Message,ex,session.Halted,session.ReleaseFailed);
                    return Session.Report(new {status="rejected",reason=ex.Message,inputEvents=0,running=hudTimer!=null},true);
                }
            }
            var reply=DroneAwareCall(name,args,token,trace);
            if(hudTimer==null && hudPause==null)return reply;
            try {
                var content=((IEnumerable<object>)Field(reply,"content")).ToArray();
                string text=(string)Field(content[0],"text");
                if(!text.StartsWith("{") || !text.EndsWith("}"))return reply;
                string extra=Json.Encode(HudSummary(false));
                content[0]=new {type="text",text=text.Substring(0,text.Length-1)+(text.Length==2?"":",")+"\"shipTelemetry\":"+extra+"}"};
                var result=new {content=content,isError=(bool)Field(reply,"isError")};
                hud.Delivered();
                return result;
            } catch { return reply; } // An optional sensor must never mask an input result.
        }
    }
}
#endif
