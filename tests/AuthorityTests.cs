#if !CAPTURE_ONLY || !DSCAN || !AUTHORITY_TESTS
#error This suite must never contain native desktop input.
#endif
using System;
using System.Diagnostics;
using System.IO;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using EveOS;
using Map=System.Collections.Generic.Dictionary<string,object>;

static class AuthorityTests
{
    static void Check(bool ok,string name)
    {
        if(!ok) throw new Exception("FAIL "+name);
    }
    static void Pass(string name) { Console.WriteLine("PASS "+name); }
    static void Reject(Action attempt,string reason)
    {
        try { attempt(); }
        catch(Exception e) { if(e.Message==reason) return; throw; }
        throw new Exception("expected "+reason);
    }
    static Map Call(PilotChannel pilot,string tool,Map args,string error=null)
    {
        var result=Json.Parse(Json.Encode(pilot.Call(tool,args))).AsMap();
        var text=(string)((object[])result["content"])[0].AsMap()["text"];
        var data=Json.Parse(text).AsMap();
        if(!Equals(result["isError"],error!=null) || (error!=null && !Equals(data.Get("reason"),error)))
            throw new Exception(tool+" expected "+(error??"success")+" got "+text.Substring(0,Math.Min(240,text.Length)));
        return data;
    }
    static Map Click(PilotChannel pilot)
    {
        var frame=Call(pilot,"screenshot",new Map());
        return new Map {{"sessionId",pilot.SessionId},{"sourceFrameId",frame["frameId"]},
            {"x",55},{"y",65},{"operationId","click-1"},{"kind","left"},{"waitAfterMs",0}};
    }
    static PilotChannel Grant(InputAuthority c,Demo panel,int n=4)
    {
        return c.Grant("roundtrip",n,"run-"+n,"turn-"+n,panel);
    }
    static void PerOrderOwnership()
    {
        using(var owner=new InputAuthority(5000,()=>0,perOrder:true)) {
            using(new InputHost(true,false)) {
                Reject(()=>Grant(owner,new Demo()),"input_host_busy");
                Check(owner.Mode==ControlMode.Paused && owner.Effects==0,"busy did not grant input");
                owner.Pause();
            }
            var first=Grant(owner,new Demo());
            Reject(()=>{using(new InputHost(true,false)){}}, "input_host_busy");
            owner.Pause();
            using(new InputHost(true,false)) {
                Call(first,"get_window",new Map(),"order_revoked");
                Reject(()=>Grant(owner,new Demo()),"input_host_busy");
            }
            Grant(owner,new Demo());
            owner.TakeOver();
            using(new InputHost(true,false)){}
            using(var other=new InputHost(true,true)) other.Mark(true);
            Reject(()=>Grant(owner,new Demo()),"input_host_locked");
            owner.Pause();
        }
        Reject(()=>{using(new InputHost(true,false)){}}, "input_host_locked");
        Restore();
        Pass("standalone MCP while paused, exclusive flight, release after stop, crash marker preserved");
    }
    static void Ownership()
    {
        long now=0;
        using(var c=new InputAuthority(10000,()=>now)) {
            Check(c.Mode==ControlMode.Paused,"paused by default");
            Reject(()=>{using(new InputHost(true,false)){}}, "input_host_busy");
            Reject(()=>{using(new InputAuthority(1000)){}}, "input_host_busy");
            var d=new Demo();
            var old=Grant(c,d);
            var click=Click(old);
            Reject(()=>Grant(c,new Demo()),"grant_denied");
            c.TakeOver();
            Check(c.Mode==ControlMode.Manual && !c.Heartbeat(old),"manual");
            var fresh=Grant(c,new Demo(),5);
            now+=8000;
            Check(fresh.Generation>old.Generation && fresh.SessionId!=old.SessionId,"fresh generation");
            Call(old,"click",click,"order_revoked");
            Call(old,"focus_game",new Map(),"order_revoked");
            Call(fresh,"click",click,"wrong_session");
            Reject(()=>d.Move(1,2),"order_revoked");
            Reject(()=>d.Wheel(1),"order_revoked");
            Reject(()=>d.Button(1,true),"order_revoked");
            Reject(()=>d.Key(86,true),"order_revoked");
            Reject(()=>d.Key(17,false),"unowned_release");
            Reject(()=>d.Activate(0,CancellationToken.None,delegate {}),"order_revoked");
            Check(c.Effects==0,"zero late effects");
            var valid=Click(fresh);
            Call(fresh,"click",valid);
            Check(c.Effects>0,"fresh click accepted");
            c.Pause();
            var repeat=Grant(c,new Demo(),5);
            Check(!c.Heartbeat(fresh) && c.Heartbeat(repeat),"same order fresh capability");
            Pass("T05 manual takeover, 8 s virtual delay, stale channel and direct clients denied");
        }
    }
    static void Expiry()
    {
        long now=0;
        using(var c=new InputAuthority(100,()=>now)) {
            var d=new Demo();
            var pilot=Grant(c,d);
            now=90;
            Check(c.Heartbeat(pilot),"renew before expiry");
            now=190;
            Reject(()=>d.Move(1,2),"order_revoked");
            Check(!c.Heartbeat(pilot),"no resurrection");
            c.Poll();
            Check(c.Mode==ControlMode.Paused && c.Reason=="link_expired","local expiry");
        }
        using(var c=new InputAuthority(100)) {
            Grant(c,new Demo());
            Check(SpinWait.SpinUntil(()=>c.Mode==ControlMode.Paused,2000),"watchdog timer");
        }
        Pass("T14 heartbeat expiry, final admission and independent watchdog");
    }
    static void StartScan(PilotChannel p)
    {
        var preview=Call(p,"dscan",new Map{{"action","preview"},{"x",20},{"y",780},{"width",480},{"height",240}});
        Call(p,"dscan",new Map{{"action","start"},{"previewId",preview["previewId"]},{"intervalSeconds",5}});
        Check(p.Monitoring,"background timer armed");
    }
    static void Background()
    {
        using(var c=new InputAuthority(30000))
        using(var down=new ManualResetEventSlim()) {
            var panel=new Demo();
            var p=Grant(c,panel);
            int presses=0;
            panel.AfterEffect=(kind,code)=>{
                if(kind=="key.down" && code==86) {
                    Interlocked.Increment(ref presses);
                    down.Set();
                    SpinWait.SpinUntil(()=>c.Mode==ControlMode.Revoking,1500);
                }
            };
            StartScan(p);
            Check(down.Wait(12000),"timer sent V");
            c.TakeOver();
            Check(!panel.Held(86) && c.Interrupted && presses==1 && !p.Monitoring &&
                c.Mode==ControlMode.Manual && c.Effects==1,"scan interrupted during V");
            Pass("T06 real D-Scan timer on synthetic panel, intercepted while V down");
        }
    }
    static void SilentFailure()
    {
        using(var c=new InputAuthority(5000)) {
            var panel=new Demo{StuckButton=true};
            var p=Grant(c,panel);
            var args=Click(p);
            Call(p,"click",args,"input_still_held");
            Check(c.Mode==ControlMode.Locked && panel.Held(1),"silent release failure latched");
        }
        Restore();
        Pass("T06 simulated up returned success but button still down");
    }
    static double Ms(long start,long end) { return (end-start)*1000.0/Stopwatch.Frequency; }
    static readonly List<double> blocked=new List<double>(),released=new List<double>(),finished=new List<double>();
    static void Interrupt(bool fail,bool scan,bool key)
    {
        using(var c=new InputAuthority(30000))
        using(var down=new ManualResetEventSlim())
        using(var start=new ManualResetEventSlim()) {
            var d=new Demo { FailRelease=fail };
            var pilot=Grant(c,d);
            if(scan) StartScan(pilot);
            var args=Click(pilot);
            if(key) {
                args.Remove("kind"); args.Remove("x"); args.Remove("y");
                args["key"]="Shift+F"; args["holdMs"]=2000;
            } else args["modifier"]="Ctrl";
            int sends=0,ups=0;
            d.AfterEffect=(kind,code)=>{
                if(kind.EndsWith(".up")) { Interlocked.Increment(ref ups); return; }
                Interlocked.Increment(ref sends);
                if(kind=="button.down" || code==70) {
                    down.Set();
                    if(!start.Wait(2000)) throw new Exception("barrier timeout");
                }
            };
            var running=Task.Run(()=>pilot.Call(key?"press_key":"click",args));
            if(!down.Wait(4000)) throw new Exception("down missing "+(running.IsCompleted?Json.Encode(running.Result).Substring(0,180):"pending"));
            long before=0,after=0;
            var stop=Task.Run(()=>{before=Stopwatch.GetTimestamp();c.TakeOver();after=Stopwatch.GetTimestamp();});
            Check(SpinWait.SpinUntil(()=>c.Mode==ControlMode.Revoking,1000),"revoking visible before up");
            if(fail) Reject(()=>Grant(c,new Demo(),6),"grant_denied");
            long count=c.Effects;
            start.Set();
            Check(Task.WaitAll(new Task[]{stop,running},4000),"local drain bounded");
            Check(c.Interrupted && c.Effects==count && sends==2,"only releases after revoke");
            Check(!pilot.Monitoring && !d.Held(17) && !d.Held(16) && !d.Held(70),"timers and modifiers released");
            Check(Json.Encode(running.Result).Contains("unconfirmed"),"uncertain action");
            Check(c.LastInputAt<=c.LastBlockedAt && c.LastBlockedAt<=c.LastReleaseAt &&
                c.LastReleaseAt<=c.LastStoppedAt,"ordered timestamps");
            if(fail) {
                Check(d.Held(1) && c.Mode==ControlMode.Locked && ups==1,"release failed, no retry");
                Reject(()=>Grant(c,new Demo()),"grant_denied");
                Reject(()=>c.RecoverAfterInspection(),"restart_and_inspect");
                Pass("T06 release failure leaves locked, modifier up still sent");
            } else {
                Check(!d.Held(1) && c.Mode==ControlMode.Manual && ups==2,"verified manual");
                blocked.Add(Ms(before,c.LastBlockedAt));
                released.Add(Ms(before,c.LastReleaseAt));
                finished.Add(Ms(before,after));
                if(scan) Pass("T06 Ctrl+click intercepted with D-Scan armed, verified releases");
            }
        }
    }
    static void Restore()
    {
        Reject(()=>{using(new InputHost(true,false)){}}, "input_host_locked");
        using(var c=new InputAuthority(5000)) {
            Check(c.Mode==ControlMode.Locked,"persistent latch");
            Reject(()=>Grant(c,new Demo()),"grant_denied");
            c.RecoverAfterInspection();
            Check(c.Mode==ControlMode.Paused,"recovery does not grant");
        }
    }
    static void Guards()
    {
        using(var c=new InputAuthority(5000)) {
            var d=new Demo();
            var p=Grant(c,d);
            var command=Click(p);
            d.LoseFocus=true;
            Call(p,"click",command,"focus_or_geometry_changed");
            Check(c.Mode==ControlMode.Paused && c.Effects==0,"focus lost before send");
            Call(p,"click",command,"order_revoked");
            p=Grant(c,new Demo(),5);
            command=Click(p);
            Call(p,"screenshot",new Map());
            Call(p,"click",command,"stale_frame");
            Check(c.Effects==0,"stale frame no click");
            var keyboard=new Demo { PanicChord=true };
            keyboard.Key(17,true);keyboard.Key(16,true);
            Check(!keyboard.EmergencyHeld(),"modifiers alone");
            keyboard.Key(123,true);
            Check(keyboard.EmergencyHeld(),"Ctrl+Shift+F12");
            if(keyboard.EmergencyHeld()) c.Panic();
            keyboard.Key(123,false);keyboard.Key(16,false);keyboard.Key(17,false);
            c.TakeOver();
            Check(c.Mode==ControlMode.Locked,"panic latched");
        }
        Restore();
        Pass("T07/T08/T13 loss of focus, stale frame, panic and restart");
    }
    static void Local()
    {
        using(var c=new InputAuthority(5000)) {
            var free=new HashSet<int>{117,118};
            var bindings=new Dictionary<int,int>();
            Action<int> remove=id=>bindings.Remove(id);
            Func<int,int,int,bool> add=(id,k,m)=>{bindings.Add(id,k*10+m);return true;};
            Reject(()=>new LocalControls(c,117,123,free,_=>{},add,remove),"key_not_verified");
            Reject(()=>new LocalControls(c,120,117,free,_=>{},add,remove),"F9_in_use");
            Reject(()=>new LocalControls(c,117,120,free,_=>{},add,remove),"F9_in_use");
            Check(bindings.Count==0,"F9 never registered");
            Reject(()=>new LocalControls(c,117,118,free,_=>{},(id,k,m)=>m!=4 && add(id,k,m),remove),"key_conflict");
            Check(bindings.Count==0,"registration rollback");
            int signals=0;
            using(var local=new LocalControls(c,117,118,free,mode=>{
                Check(mode==c.Mode && (mode==ControlMode.Manual || mode==ControlMode.Paused),"ack after drain");
                signals++;
            },add,remove)) {
                foreach(var pair in bindings) {
                    var d=new Demo();
                    Grant(c,d);
                    Check(local.Receive(pair.Key),"local consumed");
                    Check(c.Mode==(pair.Value/10==117?ControlMode.Paused:ControlMode.Manual),"key routing");
                    Check(c.Effects==0 && (int)d.ReadCursor()["x"]==50,"no injection");
                }
                Check(signals==16 && !local.Receive(0),"signals");
            }
            Check(bindings.Count==0,"unregistered");
        }
        Pass("T18/T19 two simulated local keys, eight modifier combinations each, no cursor or focus change");
    }
    static void Stats(string label,List<double> values)
    {
        values.Sort();
        Console.WriteLine("{0} n={1} median={2:F3} p95={3:F3} max={4:F3} ms",label,values.Count,
            (values[(values.Count-1)/2]+values[values.Count/2])/2,values[(int)Math.Ceiling(values.Count*.95)-1],values[values.Count-1]);
    }
    static int FunctionKey(string value)
    {
        int n;
        if(!value.StartsWith("F") || !Int32.TryParse(value.Substring(1),out n) || n<6 || n>24 || n==12)
            throw new ArgumentException("expected F6-F11 or F13-F24");
        return n+111;
    }
    static int Demonstrate(string[] args)
    {
        bool native=args.Length==3 && args[0]=="--verified-keys";
        if(!native && (args.Length!=1 || args[0]!="--demo")) return 2;
        int pause=native?FunctionKey(args[1]):117, take=native?FunctionKey(args[2]):118;
        using(var c=new InputAuthority(30000))
        using(var stop=new CancellationTokenSource())
        using(var ready=new ManualResetEventSlim())
        using(var down=new ManualResetEventSlim()) {
            Console.WriteLine("EveOS / SIMULATION ONLY / no desktop input");
            var panel=new Demo();
            PilotChannel pilot=null;
            int takeoverId=0;
            Func<int,int,int,bool> register=null;
            Action<int> remove=null;
            if(!native) {
                register=(id,key,mods)=>{if(key==take && mods==0) takeoverId=id;return true;};
                remove=id=>{};
            }
            var listener=Task.Factory.StartNew(()=>{
                using(var local=new LocalControls(c,pause,take,new HashSet<int>{pause,take},mode=>{
                    Console.WriteLine("CONTROL / "+mode+" / active inputs released: "+(mode!=ControlMode.Locked));
                    stop.Cancel();
                    if(native) {
                        if(mode==ControlMode.Locked) System.Media.SystemSounds.Hand.Play();
                        else if(mode==ControlMode.Manual) System.Media.SystemSounds.Asterisk.Play();
                        else System.Media.SystemSounds.Exclamation.Play();
                    }
                },register,remove)) {
                    pilot=Grant(c,panel);
                    ready.Set();
                    if(native) local.Run(stop.Token);
                    else if(down.Wait(5000)) local.Receive(takeoverId);
                }
            },TaskCreationOptions.LongRunning);
            try {
                if(!ready.Wait(3000)) { if(listener.IsFaulted) listener.Wait(); return 1; }
                Console.WriteLine(native?"Press "+args[1]+" to pause or "+args[2]+" for manual control.":
                    "Scripted takeover during Shift+F. No physical hotkeys registered.");
                if(!c.Accepts(pilot)) return 1;
                var command=Click(pilot);
                panel.AfterEffect=(kind,code)=>{
                    Console.WriteLine("PANEL / "+kind+" / "+code);
                    if(kind=="key.down" && code==70) down.Set();
                };
                command.Remove("kind"); command.Remove("x"); command.Remove("y");
                command["key"]="Shift+F"; command["holdMs"]=3000;
                Console.WriteLine("PILOT / holding Shift+F on the virtual device for up to 3 s");
                pilot.Call("press_key",command);
                if(!stop.Token.WaitHandle.WaitOne(5000)) {
                    c.Pause();
                    Console.WriteLine("Timeout / paused locally. No takeover confirmed.");
                    return 1;
                }
                Check(c.Mode==ControlMode.Paused || c.Mode==ControlMode.Manual,"handoff");
                Call(pilot,"focus_game",new Map(),"order_revoked");
                Console.WriteLine("OLD PILOT / late focus_game rejected / order_revoked");
                return 0;
            } finally { stop.Cancel(); listener.Wait(); }
        }
    }

    static int Main(string[] args)
    {
        DScanFixture.LoseFocusAfterTwo=false;
        try {
            if(args.Length==1 && args[0]=="--recover-simulator") {
                using(var c=new InputAuthority(1000)) c.RecoverAfterInspection();
                Console.WriteLine("Simulator recovered to paused. No pilot started.");
                return 0;
            }
            if(args.Length!=0) return Demonstrate(args);
            // Isolate the synthetic crash marker from interactive demos and other test runs.
            string temp=Path.Combine(Path.GetTempPath(),"eveos-control-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            Environment.SetEnvironmentVariable("TEMP",temp);
            PerOrderOwnership(); Ownership(); Expiry(); Guards(); Local(); SilentFailure(); Background();
            for(int i=0;i<20;i++) Interrupt(false,i==0,i%2==1);
            Interrupt(true,false,false);
            Restore();
            Pass("20 interrupted button/key gestures, zero late input");
            Stats("admission closed",blocked);Stats("last release",released);Stats("takeover confirmed",finished);
            return 0;
        } catch(Exception ex) { Console.Error.WriteLine(ex);return 1; }
    }
}
