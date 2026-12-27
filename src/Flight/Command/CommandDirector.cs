using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // Only the service event loop calls these methods. No direct access to the device.
    sealed partial class Director
    {
        internal EventBus Events {get;set;}
        void BindEvents(PanelLink worker,string id,EventBus bus)
        {
            if(bus==null || id==null)return;
            var run=worker.EventRun=bus.Begin(id);
            worker.Started=()=>bus.Pilot(run,"mission.started",null);
            worker.ReportHint=()=>bus.Pilot(run,"pilot.hint_accepted",null);
            worker.Reports.Published=(report,help)=>bus.Pilot(run,help?"pilot.needs_help":"pilot.report",
                new {frame=report.Frame,seen=report.Seen,summary=report.Text.Contains(p.Token)?null:report.Text});
            worker.Sensor=(source,data,state,age)=>bus.Observe(run,source,data,state,age);
        }
        sealed class LocalOrder
        {
            internal string Id,State,Fact;
            internal long Start,End;
            internal PanelLink Pilot;
            internal readonly HashSet<string> Hints=new HashSet<string>();
            internal object Snapshot(long now,bool history)
            {
                var worker=Pilot;
                var entries=worker.Reports.History();
                var latest=entries.LastOrDefault();
                string state=State??(worker.Stopping?"stopping":worker.Attached?"running":"starting");
                return new {
                    id=Id,status=state,started=Start,finished=End==0?(long?)null:End,
                    elapsedSeconds=Math.Max(0,(End==0?now:End)-Start),skills=worker.Skills,
                    fact=Fact,hintsAcknowledged=Volatile.Read(ref worker.HintCount),
                    latest=latest==null?null:Report(latest,now),
                    reports=history?entries.Select(x=>Report(x,now)).ToArray():null,
                    toolCalls=Volatile.Read(ref worker.ToolCalls),images=Volatile.Read(ref worker.Images),
                    tokens=worker.Usage
                };
            }
            static object Report(PilotReports.Snapshot entry,long now)
            {
                return new {frame=entry.Frame,seen=entry.Seen,ageSeconds=Math.Max(0,now-entry.Seen),summary=entry.Text};
            }
        }
        string commandEpoch=Guid.NewGuid().ToString("N");
        LocalOrder commandActive;
        readonly Queue<LocalOrder> closedOrders=new Queue<LocalOrder>();
        readonly HashSet<string> dispatched=new HashSet<string>(StringComparer.Ordinal);
        bool CloseCommand(PanelLink previous,long now,bool ok,bool failed)
        {
            commandEpoch=Guid.NewGuid().ToString("N");
            if(commandActive==null || commandActive.Pilot!=previous)return false;
            var entry=commandActive;
            entry.End=now;
            entry.State=locked?"locked":previous.Stopping || permit.Revoked?"interrupted":
                ok?"done":failed?"failed":previous.Outcome=="blocked"?"blocked":"uncertain";
            entry.Fact=Telegram.Safe(previous.Fact) && !previous.Fact.Contains(p.Token)?previous.Fact:null;
            closedOrders.Enqueue(entry);
            if(closedOrders.Count>16)closedOrders.Dequeue();
            commandActive=null;
            if(Events!=null)Events.Close(previous.EventRun,entry.State,previous.FailureCode,entry.Fact);
            return true;
        }
        static object DenyCommand(string reason) { return new {ok=false,error=reason}; }
        static bool CommandId(string value)
        {
            return Regex.IsMatch(value,@"\A[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}\z");
        }
        internal object Command(Map request,bool connected,long now,bool demo)
        {
            string action=request.Str("action");
            if(permit==null)return DenyCommand("no_flight_service");
            var policy=RolePolicy.Current;
            bool online=connected && !offline && !ShutdownRequested;
            if(action=="operator_status" || action=="operator_send")
                return OperatorMessage(request,online,now,demo);
            bool ready=online && !Busy && !locked && !alert && p.Mission==null && !permit.Used &&
                !permit.Revoked && permit.Owner.Mode==ControlMode.Paused && policy.Dispatch;
            if(action=="status"){
                request.Only("action");
                return new {ok=true,mode=demo?"simulation":"live",online,ready,eventBus=Events!=null,
                    epoch=ready?commandEpoch:null,control=permit.Owner.Mode.ToString(),busy=Busy,
                    revoked=permit.Revoked,skills=policy.Skills,canSteer=policy.Senior("steer_pilot"),
                    active=commandActive==null?null:commandActive.Snapshot(now,false),
                    last=closedOrders.Count==0?null:closedOrders.Last().Id};
            }
            string id=request.Str("id");
            if(!CommandId(id))return DenyCommand("invalid_id");
            if(action=="dispatch"){
                request.Only("action id epoch order skills");
                if(dispatched.Contains(id))return DenyCommand("duplicate_order");
                if(!ready)return DenyCommand("not_ready");
                if(!Equals(request.Get("epoch"),commandEpoch))return DenyCommand("stale_epoch");
                var text=request.Get("order") as string;
                var names=request.Get("skills") as object[];
                if(!Telegram.Safe(text) || text.Length>800 || text.Contains(p.Token) ||
                    text.Any(c=>Char.IsControl(c) && c!='\n' && c!='\r' && c!='\t'))return DenyCommand("invalid_order");
                if(names==null || names.Length>policy.Skills.Length || names.Any(v=>!(v is string) || !policy.Skill((string)v)) ||
                    names.Distinct().Count()!=names.Length)return DenyCommand("invalid_skills");
                if(dispatched.Count>=4096)return DenyCommand("session_limit");
                var after=Events==null?null:Events.Position();
                LaunchLive(now,now,text.Trim(),names.Cast<string>().ToArray(),true,id);
                if(link==null || flight==null)return DenyCommand("admission_failed");
                dispatched.Add(id);
                commandActive=new LocalOrder{Id=id,Start=now,Pilot=link};
                return new {ok=true,id,status="accepted",mode=demo?"simulation":"live",after};
            }
            var current=commandActive!=null && commandActive.Id==id?commandActive:null;
            if(action=="reports" || action=="debrief"){
                request.Only("action id");
                var item=current??closedOrders.FirstOrDefault(v=>v.Id==id);
                if(item==null)return DenyCommand("unknown_order");
                if(action=="debrief" && item.End==0)return DenyCommand("still_running");
                return new {ok=true,mission=item.Snapshot(now,true)};
            }
            if(current==null || flight==null || flight.IsCompleted || link!=current.Pilot)
                return DenyCommand("inactive_order");
            if(action=="interrupt"){
                request.Only("action id");
                // Cancel just this worker. Telegram /stop and /takeover retain their full revocation semantics.
                stopCode="operator_stop";
                link.Stop();
                if(!permit.Revoked)permit.Owner.Pause();
                if(Events!=null)Events.Revoke("interrupt",false);
                return new {ok=true,id,status="stopping",control=permit.Owner.Mode.ToString()};
            }
            if(action=="steer"){
                request.Only("action id hintId text");
                string hint=request.Str("hintId");
                string text=request.Get("text") as string;
                if(!online || !policy.Senior("steer_pilot") || permit.Revoked || !link.Attached || link.Stopping)
                    return DenyCommand("cannot_steer");
                if(!CommandId(hint) || !PilotReports.Valid(text) || text.Contains(p.Token))return DenyCommand("invalid_hint");
                if(current.Hints.Contains(hint))return DenyCommand("duplicate_hint");
                if(!link.Hint(text))return DenyCommand("hint_not_queued");
                current.Hints.Add(hint);
                return new {ok=true,id,hintId=hint,status="queued"};
            }
            return DenyCommand("unknown_action");
        }
    }
}
