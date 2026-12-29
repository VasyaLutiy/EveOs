#if DSCAN
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    internal enum ControlMode { Paused, Pilot, Revoking, Manual, Locked }

    // Capability held by the local adapter. No tool argument can select a channel.
    sealed class PilotChannel
    {
        readonly InputAuthority owner;
        readonly Server executor;
        readonly Session session;
        readonly Func<string,bool> allowed;
        int flightFocusUsed;
        internal readonly long Generation;
        internal readonly string Mission,Run,Turn;
        internal readonly int Revision;
        internal string SessionId { get { return session.Id; } }
        // The device type decides this, never an order, a flag or a build define.
        internal bool Simulation { get { return session.MouseSimulation; } }
#if REFLEX_SHOW || REFLEX_PILOT
        // The operator allowed the show (#119) and the fight beside the pilot
        // (#129, 2026-12-27). The show sets this after the typed word, DirectPilot
        // only for a blueprint and only when started with --blueprint. Everywhere
        // else the reflex stays shut.
        internal bool ShowOpen {get;set;}
#else
        internal bool ShowOpen {get{return false;}}
#endif
#if REFLEX_PILOT
        internal void Drones(Server from){executor.SameDrones(from);}
#endif
        internal void HidePressKeys(){session.ShowPressKeys=false;}
        // For the caller of the next modified click. Null switches it off.
        internal void UnderKey(Action<System.Drawing.Bitmap> look){session.UnderKey=look;}
        // The caller settles each press itself, see OpenPresses.
        internal void Swift(bool on){session.Swift=on;}
        internal OpenPresses Presses {get{return session.Presses;} set{session.Presses=value;}}
        internal bool Failed { get { return session.Halted || session.ReleaseFailed; } }
        internal bool LostControl { get { return session.LostControl; } }
#if DIRECT_PILOT
        internal string ControlLossReason { get { return session.ControlLossReason; } }
        internal bool FocusPaused { get { return session.FocusPaused && !Failed; } }
        internal bool PausedAfterInput { get { return session.PausedAfterInput && !Failed; } }
        internal void NoteFocusLoss(){session.NoteGuardFailure("focus_lost",true,source:"combat_reflex",front:session.LookInFront());}
        internal Foreground Front { get { return session.Front; } }
#endif
        internal bool Monitoring { get { return executor.Monitoring; } }
        internal bool InFlight { get { return executor.InFlight; } }
        internal bool Current { get { return owner.Accepts(this); } }
        internal long Effects { get { return owner.Effects; } }
        internal void ObserveSensors(Action<string,object,string,long> sink){executor.SensorSink=sink;}
#if COMBAT_REFLEX
        internal Server.CombatFeed CombatMonitors(){return new Server.CombatFeed(executor);}
        volatile CombatRun background;
        long sourceAt=-1;
        // The key and the click under it are one gesture. Its first press needs
        // a fresh frame, the click then only has to follow its own key closely.
        long keyAt=-1;
        // So does the retreat of the cursor after our own click. It presses
        // nothing, but a revoked or finished run still stops it in Admit.
        long upAt=-1;
        internal bool ScanActive {get{return executor.CombatScanActive;}}
        internal void Background(CombatRun run){
            executor.SetCombatCapture(run!=null);
            sourceAt=-1;
            background=run;
        }
        internal void CombatSource(int captured,Func<long> clock){
            var r=background;
            session.ReflexInput=clock!=null;
            keyAt=upAt=-1;
            if(r!=null)sourceAt=clock==null?-1:r.Now-(clock()-captured);
        }
#endif
        void SendEffect(string kind,int code,Action effect){
#if COMBAT_REFLEX
            var r=background;
            if(r!=null && !kind.EndsWith(".up",StringComparison.Ordinal)){
                r.Admit(kind=="button.down" && keyAt>=0?keyAt:kind=="move" && upAt>=0?upAt:sourceAt,()=>owner.Send(this,kind,code,effect));
                if(kind=="key.down" && sourceAt>=0)keyAt=r.Now;
                return;
            }
#endif
            owner.Send(this,kind,code,effect);
#if COMBAT_REFLEX
            if(r!=null && kind=="button.up" && sourceAt>=0)upAt=r.Now;
#endif
        }
        internal static KeyBindings ProfileKeys(PilotProfile profile){return new PilotRuntime(profile).Keys;}
        internal static KeyBindings AstraKeys(){return PilotRuntime.Current.Keys;}

        internal PilotChannel(InputAuthority controller,long generation,string mission,
            int revision,string run,string turn,Device panel,KeyBindings realKeys=null,Func<string,bool> allow=null)
        {
            owner=controller; Generation=generation; Mission=mission; Revision=revision; Run=run; Turn=turn;
            allowed=allow;
            var keys=panel is Demo?AstraKeys():realKeys;
            session=new Session("mouse",panel,true,keys,true);
            session.AutoMoveAway=true;
            session.UsePanicChord();
#if DIRECT_PILOT
            session.EveryLookPauses=true;
#endif
            executor=new Server("mouse",session);
            panel.BindInput(SendEffect);
        }
        internal object Call(string name,Map args)
        {
            if(!session.MouseSimulation && name=="focus_game")
                throw new InvalidOperationException("flight_tool_denied");
            return Dispatch(name,args);
        }
        // Only the host can make this transition, never an arbitrary model tool call.
        internal object InitialFlightFrame()
        {
            if(Interlocked.Exchange(ref flightFocusUsed,1)!=0)
                throw new InvalidOperationException("initial_focus_used");
            return Dispatch("focus_game",new Map{{"waitForActiveMs",15000}});
        }
        object Dispatch(string name,Map args)
        {
            if(!session.MouseSimulation && (allowed==null || !allowed(name)))
                throw new InvalidOperationException("flight_tool_denied");
            try { return executor.PilotCall(name,args,()=>owner.Accepts(this)); }
            finally {
                if(Failed) owner.Fault(this);
                else if(session.LostControl) owner.PauseIfCurrent(this);
            }
        }
        internal bool Drain() { return executor.Retire(); }
    }

    sealed partial class Server
    {
        internal Action<string,object,string,long> SensorSink {get;set;}
        // Optional observer has no access to the device or its input lease.
        void Sensor(string name,object data=null,string key=null,long age=0)
        {
            var sink=SensorSink;
            if(sink==null)return;
            try{sink(name,data,key,age);}
            catch(Exception){SensorSink=null;}
        }
        internal volatile bool InFlight;
        internal bool Monitoring { get { lock(deviceGate) return scanTimer!=null || droneTimer!=null || hudTimer!=null; } }
        internal object PilotCall(string name,Map args,Func<bool> authorized)
        {
#if MANAGED_FLIGHT && COMBAT_REFLEX
            long received=Stopwatch.GetTimestamp();
#endif
            if(!authorized()) return Denied("order_revoked");
            if(!stopped && !session.Halted && !session.LostControl){
                var progress=ModuleStatus(name,args,null);
                if(progress!=null)return authorized()?progress:Denied("order_revoked");
            }
            if(!Monitor.TryEnter(deviceGate,Volatile.Read(ref hudBusy)!=0?150:0)) return Denied("busy");
            try {
                if(!authorized() || stopped || session.Halted || session.LostControl) return Denied("order_revoked");
                if(!Tools.Allows(mode,name,session.PressEnabled,session.CombatEnabled,session.FocusEnabled) ||
                    (session.Bindings!=null && !session.Bindings.AllowsPilotTool(name)))
                    return Denied("unknown_tool");
                InFlight=true;
#if MANAGED_FLIGHT && COMBAT_REFLEX
                if(name=="reaction_test"){
                    var result=ReactionCall(args,scanStop.Token,null,received);
                    if(!authorized()){reaction=null;return Denied("order_revoked");}
                    ReactionDelivered(result,Stopwatch.GetTimestamp());
                    return result;
                }
#endif
                return TelemetryCall(name,args,scanStop.Token,null);
            } finally { InFlight=false; Monitor.Exit(deviceGate); }
        }
        static object Denied(string why)
        {
            return Session.Report(new {status="rejected",reason=why,inputEvents=0,inputCompleted=false},true);
        }
        internal bool Retire()
        {
            stopped=true;
            scanStop.Cancel();
            // Never wait for model output, stdout or a new MCP call. Only the local
            // gesture/scan can hold this lock. Its finally blocks own all releases.
            if(!Monitor.TryEnter(deviceGate,2000)) return false;
            try {
                RequestScanStop();
                Disarm(null);
                StopDrones();
                StopTelemetry();
                session.InvalidateScanSource();
                return !session.ReleaseFailed && !session.Halted;
            } finally { Monitor.Exit(deviceGate); }
        }
    }

    sealed class InputAuthority : IDisposable
    {
        readonly object admission=new object(), transitions=new object();
        readonly InputHost host;
        readonly bool desktop;
        readonly Device panicMonitor;
        readonly Func<long> now;
        readonly int timeout;
        readonly Timer watchdog;
        readonly HashSet<int> held=new HashSet<int>();
        readonly Stopwatch clock=Stopwatch.StartNew();
        PilotChannel active;
        long generation,deadline;
        bool failed,disposed;
        ControlMode mode;
        string reason;
        long effects;
        internal long LastBlockedAt { get; private set; }
        internal long LastStoppedAt { get; private set; }
        internal long LastInputAt { get; private set; }
        internal long LastReleaseAt { get; private set; }
        internal bool Interrupted { get; private set; }
        internal long Effects { get { lock(admission) return effects; } }
        internal ControlMode Mode { get { lock(admission) return mode; } }
        internal string Reason { get { lock(admission) return reason; } }

        internal const int FlightTimeoutMs=5000;
        internal long ClockMs { get { return now(); } }
        internal InputAuthority(int timeoutMs,Func<long> simulatedClock=null,bool perOrder=false) : this(timeoutMs,simulatedClock,false,perOrder) {}
#if MANAGED_FLIGHT && MOUSE_ONLY && !CAPTURE_ONLY
        internal static InputAuthority Desktop(bool perOrder=false) { return new InputAuthority(FlightTimeoutMs,null,true,perOrder); }
        internal PilotChannel GrantFlight(string mission,string turn,int pid,KeyBindings keys,Func<string,bool> allowed)
        {
            if(!desktop || pid<=0) throw new InvalidOperationException("desktop_not_armed");
            return Issue(mission,1,mission,turn,new EveWindow(pid,keys),keys,allowed);
        }
#endif
        InputAuthority(int timeoutMs,Func<long> simulatedClock,bool real,bool perOrder)
        {
            if(timeoutMs<50) throw new ArgumentOutOfRangeException("timeoutMs");
            now=simulatedClock ?? (()=>clock.ElapsedMilliseconds);
            timeout=timeoutMs;
            desktop=real;
            if(desktop) panicMonitor=new EveWindow(0){PanicChord=true};
            host=new InputHost(!desktop,true,perOrder);
            mode=host.RecoveryRequired?ControlMode.Locked:ControlMode.Paused;
            reason=host.RecoveryRequired?"recovery_required":"startup";
            if(simulatedClock==null) watchdog=new Timer(_=>Poll(),null,10,10);
        }

        internal PilotChannel Grant(string mission,int revision,string run,string turn,Demo panel)
        {
            if(desktop) throw new InvalidOperationException("wrong_input_domain");
            return Issue(mission,revision,run,turn,panel);
        }
        PilotChannel Issue(string mission,int revision,string run,string turn,Device panel,KeyBindings keys=null,Func<string,bool> allowed=null)
        {
            if(String.IsNullOrWhiteSpace(mission) || revision<=0 || String.IsNullOrWhiteSpace(run) ||
                String.IsNullOrWhiteSpace(turn) || panel==null) throw new ArgumentException("invalid_order");
            // Never queue a grant behind a revoke. A fresh explicit order is required.
            if(!Monitor.TryEnter(transitions)) throw new InvalidOperationException("grant_denied");
            try { lock(admission) {
                if(disposed || (mode!=ControlMode.Paused && mode!=ControlMode.Manual))
                    throw new InvalidOperationException("grant_denied");
                var channel=new PilotChannel(this,++generation,mission,revision,run,turn,panel,keys,allowed);
                host.Mark(true);
                Note("control_mark_set reason=order");
                active=channel;
                deadline=now()+timeout;
                mode=ControlMode.Pilot;
                Interrupted=false;
                LastReleaseAt=LastInputAt=0;
                reason=null;
                return channel;
            } } finally { Monitor.Exit(transitions); }
        }

        internal bool Accepts(PilotChannel source)
        {
            lock(admission)
                return !disposed && mode==ControlMode.Pilot && source==active && !failed &&
                    !source.Failed && !source.LostControl && now()<deadline;
        }
        internal bool Heartbeat(PilotChannel source)
        {
            return Heartbeat(source,long.MaxValue);
        }
        internal bool Heartbeat(PilotChannel source,long validUntil)
        {
            lock(admission) {
                if(!Accepts(source)) return false;
                long stamp=now();
                if(stamp>=deadline) return false;
                deadline=Math.Min(stamp+timeout,validUntil);
                return stamp<deadline;
            }
        }

        internal void Send(PilotChannel source,string kind,int code,Action effect)
        {
            bool up=kind.EndsWith(".up",StringComparison.Ordinal);
            bool down=kind.EndsWith(".down",StringComparison.Ordinal);
            lock(admission) {
                if(up) {
                    if(source!=active || !held.Contains(code)) throw new OperationCanceledException("unowned_release");
                } else {
                    if(!Accepts(source)) throw new OperationCanceledException("order_revoked");
                    if(down && held.Contains(code)) throw new InvalidOperationException("already_held");
                }
                try { effect(); }
                catch { failed=true; throw; }
                if(up) {
                    held.Remove(code);
                    LastReleaseAt=Stopwatch.GetTimestamp();
                } else {
                    if(down) held.Add(code);
                    LastInputAt=Stopwatch.GetTimestamp();
                    effects++;
                }
            }
        }

        internal void Pause() { Stop(null,ControlMode.Paused,"pause"); }
        internal void TakeOver() { Stop(null,ControlMode.Manual,"takeover"); }
        internal void Panic() { Stop(null,ControlMode.Locked,"panic"); }
        internal void Fault(PilotChannel source) { Stop(source,ControlMode.Locked,"executor_fault"); }
        internal void PauseIfCurrent(PilotChannel source) { Stop(source,ControlMode.Paused,"control_lost"); }
        internal void Poll()
        {
            PilotChannel current;
            bool panic;
            lock(admission) {
                if(disposed || mode==ControlMode.Locked) return;
                panic=desktop && panicMonitor.EmergencyHeld();
                if(!panic && mode!=ControlMode.Pilot) return;
                current=active;
                if(!panic && !failed && !current.Failed && !current.LostControl && now()<deadline) return;
            }
            if(panic) {
                Panic();return;
            }
            Stop(current,ControlMode.Paused,current.LostControl?"control_lost":"link_expired");
        }

        // Every change of the marker leaves a line with its cause, also when no order was given.
        internal Action<string> Marker {get;set;}
        void Note(string label)
        {
            var sink=Marker;
            if(sink!=null) try { sink(label); } catch(Exception) {}
        }
        // The end of the process: window cross, sign-out or a normal exit. Unlike an
        // ordinary pause, a gesture cut short here keeps the lock, because nobody is left
        // to look at the result. The panic chord pressed while no grant was open has
        // nothing to inspect, so it does not outlive the service.
        internal void Shutdown()
        {
            lock(transitions) {
                Stop(null,ControlMode.Paused,Closing);
                lock(admission) {
                    if(disposed || mode!=ControlMode.Locked || !idlePanic) return;
                    try { host.Mark(false); } catch { return; }
                    mode=ControlMode.Paused;reason=Closing;
                    Note("control_mark_cleared reason=idle_panic_closed");
                }
            }
        }
        const string Closing="service_closed";
        bool idlePanic;
        void Stop(PilotChannel expected,ControlMode target,string why)
        {
            lock(transitions) {
                PilotChannel retiring;
                lock(admission) {
                    if(disposed || mode==ControlMode.Locked || (expected!=null && active!=expected)) return;
                    retiring=active;
                    mode=ControlMode.Revoking;
                    LastBlockedAt=Stopwatch.GetTimestamp();
                    Interrupted=held.Count!=0 || (retiring!=null && retiring.InFlight && LastInputAt!=0);
                    reason=why;
                }
                bool clean=false;
                try {
                    clean=retiring==null || retiring.Drain();
                } catch { clean=false; }
                lock(admission) {
                    if(failed || held.Count!=0 || !clean) {
                        target=ControlMode.Locked;
                        reason="input_uncertain";
                    } else if(Interrupted && why==Closing) {
                        target=ControlMode.Locked;
                        reason="input_interrupted";
                    }
                    try { host.Mark(target==ControlMode.Locked); }
                    catch { target=ControlMode.Locked; reason="state_write_failed"; }
                    idlePanic=retiring==null && reason=="panic";
                    if(target==ControlMode.Locked) Note("control_mark_set reason="+reason+" order="+(retiring==null?"none":"open"));
                    else if(retiring!=null) Note("control_mark_cleared reason="+why);
                    if(target!=ControlMode.Locked) active=null;
                    LastStoppedAt=Stopwatch.GetTimestamp();
                    mode=target;
                }
            }
        }

        // Recovery is a local operator decision after restart, never a pilot tool.
        internal void RecoverAfterInspection()
        {
            lock(transitions) lock(admission) {
                if(disposed || mode!=ControlMode.Locked || reason!="recovery_required")
                    throw new InvalidOperationException("restart_and_inspect");
                host.Mark(false);
                mode=ControlMode.Paused;
                reason="inspected";
                Note("control_mark_cleared reason=inspected");
            }
        }
        public void Dispose()
        {
            lock(transitions) {
                if(disposed) return;
                if(watchdog!=null) watchdog.Dispose();
                Stop(null,ControlMode.Paused,"shutdown");
                lock(admission) disposed=true;
                host.Dispose();
            }
        }
    }
}
#endif
