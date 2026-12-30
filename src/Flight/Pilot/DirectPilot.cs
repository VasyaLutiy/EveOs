#if DIRECT_PILOT
using System;
using System.Linq;
using System.IO;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    sealed partial class MissionStage
    {
        internal Action DirectPulse {get;set;}
    }

    sealed partial class Server
    {
        // The normal Mouse lease must be closed before acquiring exclusive desktop control.
        sealed class DirectHost : IDisposable
        {
#if WAKE_TESTS
            const bool Simulated=true;
#else
            const bool Simulated=false;
#endif
            InputHost shared=new InputHost(Simulated,false);
            internal void Resume(){shared=new InputHost(Simulated,false);}
            public void Dispose(){if(shared!=null)shared.Dispose();shared=null;}
        }
        DirectHost directHost;
        string directOrder;
        Guid directGrant;
        int directUsed;
        // The old reflex is looking at the screen, called or in the background.
        volatile bool directFlying;
        // MCP may restart inside the same Codex conversation. Never renew a consumed order.
        internal static bool Consume(string root,Guid grant)
        {
            if(grant==Guid.Empty)return false;
            try {
                Directory.CreateDirectory(root);
                using(File.Open(Path.Combine(root,grant.ToString("N")+".used"),FileMode.CreateNew,FileAccess.Write,FileShare.None)){}
                return true;
            } catch(IOException){return false;}
            catch(UnauthorizedAccessException){return false;}
        }
        bool DirectAllowed {get{return session.Bindings.AllowReflex && MissionStage.Allowed("eveos_combat_reflex",RolePolicy.Current);}}
        internal static string DirectOrder(string value)
        {
            if(!new[]{"Combat15","Combat120","PvE120","Combat15+MWD","Combat120+MWD","PvE120+MWD"}.Contains(value))
                throw new ArgumentException("invalid_scope");
            return "["+value+"] direct";
        }
        internal object DirectCatalog(object catalog)
        {
            var tools=Json.Parse(Json.Encode(catalog)).AsMap().Items("tools",64)
                .Where(t=>RolePolicy.Current.Pilot(t.AsMap().Str("name")) &&
                    session.Bindings.AllowsPilotTool(t.AsMap().Str("name"))).ToArray();
            if(!DirectAllowed || (MissionStage.GroupOrder(directOrder) && !RolePolicy.Current.Reflex("group")))return new {tools};
            string scope=directOrder==null?"Persistent pilot capability. Follow the operator's current task. ":
                "One restricted trial "+directOrder+". ";
            var permitted=tools.Concat(new[]{MissionStage.CombatTool("combat_reflex",
                scope+"Use frameId from a new full screenshot as frame. D-scan must be idle. ",directOrder)});
            if(!MissionStage.GroupOrder(directOrder))
                permitted=permitted.Concat(new[]{MissionStage.AsyncTool("combat_reflex_async",directOrder)});
#if REFLEX_PILOT
            if(directOrder==null)permitted=permitted.Concat(new[]{FightTool()});
#endif
            return new {tools=permitted.ToArray()};
        }
        readonly CombatRuns directJobs=new CombatRuns();
        // Status and stop must never queue behind the worker's outer capture lock.
        internal object DirectDispatch(string name,Map args,CancellationToken token,CallTrace trace,long received){
#if REFLEX_PILOT
            var fighting=fight;
            if(fighting!=null && !fighting.Done){
                if(stopped || session.Halted || token.IsCancellationRequested)return Denied("stopped");
                return FightBeside(fighting,name,args);
            }
#endif
            if(name=="combat_reflex_async"){
                if(!DirectAllowed || MissionStage.GroupOrder(directOrder))return Denied("combat_denied");
                return directJobs.Call(args,request=>{
                    lock(deviceGate){
                        PilotProgram.Verify(!stopped && !session.Halted && !session.ReleaseFailed &&
                            !session.LostControl && !token.IsCancellationRequested,"control_unavailable");
                        PilotProgram.Verify(directUsed==0 && !CombatScanActive,"combat_denied");
                        PilotProgram.Verify(MissionStage.Watching(request) || session.CurrentFull(session.DirectFrame),"fresh_full_frame_required");
                        int ms;
                        var order=MissionStage.AsyncBand(request,directOrder??"direct",session.DirectFrame,RolePolicy.Current,out ms);
                        var window=session.ScanDevice as EveWindow;
#if ASYNC_COMBAT_TESTS
                        if(session.ScanDevice is Demo)return DemoCombat(request,order,ms);
#endif
                        PilotProgram.Verify(window!=null && window.SelectedPid>0,"order_revoked");
                        return new CombatRun(request,ms,false,r=>{
                            lock(deviceGate){
                                var response=DirectCombat(order,CancellationToken.None,null,r);
                                var block=Json.Parse(Json.Encode(response)).AsMap().Items("content",1)[0].AsMap();
                                return Json.Parse((string)block["text"]).AsMap();
                            }
                        });
                    }
                });
            }
            if(directJobs.Busy){
                if(stopped || session.Halted || session.LostControl || token.IsCancellationRequested ||
                   !RolePolicy.Current.Pilot(name) || !RolePolicy.Keys().AllowsPilotTool(name))return Denied("combat_busy");
                return directJobs.Current.Alongside(name,args);
            }
#if REFLEX_PILOT
            // The reflex on duty may take the ship while this call waits here (#156).
            while(!Monitor.TryEnter(deviceGate,20))if(fight!=fighting)return DutyTook();
            bool hands=!Quiet(name,args);
            try{
                if(fight!=fighting)return DutyTook();
                if(hands)Interlocked.Increment(ref moving);
                return DirectCall(name,args,token,trace,received);
            }finally{
                if(hands && (moving&1)!=0)Interlocked.Increment(ref moving);
                Monitor.Exit(deviceGate);
            }
#else
            lock(deviceGate)return DirectCall(name,args,token,trace,received);
#endif
        }
        object ControlLost(string tool,Map args,CallTrace trace=null)
        {
            string reason=session.FocusPaused?"focus_paused":"control_lost";
            if(trace!=null){trace.Status="rejected";trace.Reason=reason;trace.Stage="guard";}
            var foreground=session.RefusedInFront(tool,args.Get("command") as string,reason);
            return Session.Report(new {status="rejected",reason,cause=session.ControlLossReason,foreground,
                inputEvents=0,inputCompleted=false,recovery=session.StateRecovery},true);
        }
        // Only the pilot can request focus. No timer or ordinary screenshot resumes input.
        object DirectCall(string name,Map args,CancellationToken token,CallTrace trace,long received=0)
        {
            if(stopped || session.Halted || session.ReleaseFailed || token.IsCancellationRequested)
                return Denied("stopped");
            if(name=="combat_reflex")return DirectCombat(args,token,trace);
            if(session.LostControl && name!="get_window" && name!="screenshot" && name!="get_cursor" &&
                !(name=="focus_game" && session.FocusEnabled && session.FocusPaused) &&
                name!="get_keyboard" && name!="hacking_vision" &&
                !((name=="dscan" || name=="ship_telemetry" || name=="drone") &&
                  (Equals(args.Get("action"),"status") || Equals(args.Get("action"),"stop"))))
                return ControlLost(name,args,trace);
            if(name=="reaction_test")return ReactionCall(args,token,trace,received);
            return TelemetryCall(name,args,token,trace);
        }
        object DirectCombat(Map args,CancellationToken token,CallTrace trace=null,CombatRun job=null)
        {
            if(!DirectAllowed)return Denied("combat_denied");
            if(session.LostControl)return ControlLost("combat_reflex",args,trace);
            bool trial=directOrder!=null;
            string scope=directOrder??"direct";
            if(directUsed!=0)return Denied("order_used");
            if(Alert)return Denied("dscan_alert");
            if(scanTimer!=null)return Denied("dscan_running");
            if(stopped || session.Halted)return Denied("stopped");
            // DirectMission takes its own window and FULL before any run.
            bool watching=job!=null && job.Tracking;
            if(!watching && !session.CurrentFull(session.DirectFrame))
                return Denied("fresh_full_frame_required");
            try {MissionStage.ValidateCombat(args,scope,watching?args.Num("frame",1,1):session.DirectFrame);}
            catch(Exception){
                string target=args.Get("target") as string;
                if(trace!=null){trace.Status="rejected";trace.Reason="combat_scope";trace.Stage="guard";}
                if(trial && target!=null && !MissionStage.TrialTarget(scope,target)){
                    return Session.Report(new {status="rejected",reason="combat_scope",scope,
                        detail=MissionStage.GroupOrder(scope)?"group_only":"single_blood_npc_only",
                        inputEvents=0,inputCompleted=false},true);
                }
                return Denied("combat_scope");
            }
            // Whoever only watches sends nothing.
            if(!watching)try {session.AwaitRest(token);}
            catch(OperationCanceledException e){
                if(e.Message=="escape")session.StopScanFault(false);
                return Denied(e.Message=="escape"?"stopped":"cancelled");
            }
            catch(InvalidOperationException e){return Denied(e.Message);}
            var window=session.ScanDevice as EveWindow;
            if(window==null || window.SelectedPid<=0 || token.IsCancellationRequested)return Denied("order_revoked");
            if(trial && Interlocked.Exchange(ref directUsed,1)!=0)return Denied("order_used");
            if(trial && !Consume(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "EveOS","Control","Direct"),directGrant))return Denied("order_used_or_unavailable");

            // deviceGate excludes background calls. Keep passive timers and warp guards armed.
            session.InvalidateScanSource();
            directHost.Dispose();
            directFlying=true;
            try {
                using(var owner=InputAuthority.Desktop(true)){
                    var run="direct-"+Guid.NewGuid().ToString("N");
                    Action<string> audit=line=>Console.Error.WriteLine(run+" "+line);
                    var permit=new FlightPermit(owner,turn=>owner.GrantFlight(run,turn,window.SelectedPid,
                        session.Bindings,RolePolicy.Current.Pilot),audit);
                    try {return DirectMission(permit,scope,args,token,new CombatFeed(this),job);}
                    finally {InheritControlLoss(permit);}
                }
            } catch(Exception ex){
                Console.Error.WriteLine("combat stopped "+ex.GetType().Name+" "+ex.Message);
                if(session.LostControl)return Session.Report(new {status="stopped",reason=session.FocusPaused?"focus_paused":"control_lost",
                    cause=session.ControlLossReason,recovery=session.StateRecovery},true);
                return Session.Report(new {status="stopped",reason="direct_mission_failed",freshFullFrameRequired=true},true);
            } finally {
                directFlying=false;
                try {directHost.Resume();}
                catch(Exception){session.StopScanFault(false);}
            }
        }

        void InheritControlLoss(FlightPermit permit)
        {
            string cause=permit.ControlLossReason;
            if(cause!=null)session.NoteGuardFailure(cause,permit.FocusPaused,permit.PausedAfterInput,front:permit.Front);
        }
        internal static object DirectMission(FlightPermit permit,string order,Map args,CancellationToken token,CombatFeed monitors=null,CombatRun job=null)
        {
            var link=new PanelLink{Live=permit,MissionOrder=order};
            using(token.Register(()=>{link.Stopping=true;permit.Stop(false);})){
                PilotProgram.Verify(permit.Claim(true),"order_revoked");
                try {
                    using(var stage=permit.OpenMission("direct",link)){
                        // Direct CLI has no Telegram heartbeat. Renew only on actual loop progress.
                        stage.DirectPulse=permit.Pulse;
                        stage.DirectMonitors=monitors;
                        stage.Invoke("window","eveos_get_window",new Map());
                        stage.Invoke("frame","eveos_screenshot",new Map{{"format","png"}});
                        var local=new Map(args);
                        local["frame"]=stage.Frame;
                        var result=MissionStage.UnwrapMission(job==null?stage.Invoke("combat","eveos_combat_reflex",local):
                            stage.BackgroundMission(local,job));
                        if(permit.ControlLossReason!=null){
                            result["combatReason"]=result.Get("reason");
                            result["reason"]=permit.FocusPaused?"focus_paused":"control_lost";
                            result["cause"]=permit.ControlLossReason;
                            result["recovery"]=!permit.FocusPaused?Session.ControlRecovery:
                                Session.PauseRecovery(permit.PausedAfterInput,permit.ControlLossReason);
                            result.Remove("freshFullFrameRequired");
                            return Session.Report(result,true);
                        }
                        return Session.Report(result,false);
                    }
                } finally {permit.End();}
            }
        }
    }
}
#endif
