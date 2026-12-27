using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // Generic pilot tasks use the same local MCP executor and revocable input lease as /flight.
    sealed partial class MissionStage : PilotStage
    {
        partial void ReleaseCombat();
        readonly PilotChannel channel;
        readonly PanelLink link;
        readonly Action<string> audit;
        readonly RolePolicy policy;
        readonly HashSet<string> calls=new HashSet<string>();
        bool identified,observed,failed,verified,awaitingFrame;
        internal MissionStage(PilotChannel p,PanelLink l,Action<string> log,RolePolicy rights)
        {
            channel=p;link=l;audit=log;policy=rights;
            if(ObserveOnly(l.MissionOrder) || !policy.Pilot("press_key"))p.HidePressKeys();
            if(l.Sensor!=null)p.ObserveSensors(l.Sensor);
        }
        internal static bool ObserveOnly(string order)
        {
            return order!=null && (order.StartsWith("[Observe] ",StringComparison.Ordinal) ||
                order.StartsWith("A2-06. Astero 317. Observe only.",StringComparison.Ordinal));
        }
        static bool ObservationTool(string name){return name=="get_window" || name=="screenshot";}
        internal static object[] Catalog(RolePolicy policy,string order=null)
        {
            var keys=RolePolicy.Keys();
            var list=Json.Parse(Json.Encode(Tools.List("mouse","fast",keys,true,true))).AsMap();
            var catalog=list.Items("tools",64).Select(t=>t.AsMap()).Where(t=>policy.Pilot(t.Str("name")))
                .Where(t=>keys.AllowsPilotTool(t.Str("name")))
                .Where(t=>!ObserveOnly(order) || ObservationTool(t.Str("name")))
                .Select(t=>RolePolicy.Tool(t,"eveos_"));
#if COMBAT_REFLEX
            if(CombatAllowed(policy) && !ObserveOnly(order) && (!GroupOrder(order) || policy.Reflex("group")))
            {
                catalog=catalog.Concat(new object[]{CombatTool(task:order,rights:policy)});
                if(!GroupOrder(order))catalog=catalog.Concat(new[]{AsyncTool("eveos_combat_reflex_async",order)});
            }
#endif
            return catalog.ToArray();
        }
        internal static bool Allowed(string tool,RolePolicy policy)
        {
 #if COMBAT_REFLEX
            if(tool=="eveos_combat_reflex" || tool=="eveos_combat_reflex_async")return CombatAllowed(policy);
#endif
            return tool!=null && tool.StartsWith("eveos_",StringComparison.Ordinal) && policy.Pilot(tool.Substring(6))
                && RolePolicy.Keys().AllowsPilotTool(tool.Substring(6));
        }
        internal override bool Renew(InputAuthority owner) { return owner.Accepts(channel) && !link.Stopping; }
        internal override object Invoke(string id,string tool,Map args)
        {
            try {
                PilotProgram.Verify(!failed && !link.Stopping && calls.Add(id) && calls.Count<=160,"mission_closed");
                PilotProgram.Verify(policy.Dispatch && Allowed(tool,policy),"mission_tool_denied");
                if(ObserveOnly(link.MissionOrder))
                    PilotProgram.Verify(ObservationTool(tool.Substring(6)),"observation_only");
                args=link.Reports.Take(args,audit);
#if COMBAT_REFLEX
                if(tool=="eveos_combat_reflex_async")return AsyncCall(args);
                if(Jobs.Busy){
                    var alongside=Jobs.Current.Alongside(tool.Substring(6),args);
                    var payload=Json.Parse(Json.Encode(alongside)).AsMap();
                    int imageCount=payload.Items("content",64).Count(b=>Equals(b.AsMap().Get("type"),"image"));
                    Interlocked.Increment(ref link.ToolCalls);
                    Interlocked.Add(ref link.Images,imageCount);
                    return RolePolicy.Reply(payload,imageCount>0?link.Reports:null);
                }
                ReleaseCombat();
                if(tool=="eveos_combat_reflex")return RunCombat(args);
                if(tool=="eveos_click")KeepTypeCursor(link.MissionOrder,args);
#endif
                string name=tool.Substring(6);
                bool focus=name=="focus_game", shot=name=="screenshot";
#if CAPTURE_ONLY
                if(link.SimulateRequest!=null) link.SimulateRequest(name,args);
#endif
                audit("request "+name+PilotFeedback.Fields(args));
                PilotProgram.Verify(identified || name=="get_window","window_unchecked");
                if(focus) PilotProgram.Verify(!observed,"initial_focus_used");
                if(!observed && !focus && !shot && name!="get_window" && name!="get_keyboard" && name!="get_cursor")
                    throw new InvalidOperationException("initial_frame_required");
                if(awaitingFrame && !shot && name!="get_window") {
                    audit("denied "+name+" reason=fresh_frame_required effects=0");
                    return PilotFeedback.Feedback(name,"fresh_frame_required");
                }
                if((!observed || awaitingFrame) && shot && (args.ContainsKey("regions") ||
                    (args.ContainsKey("profile") && !Equals(args.Get("profile"),"FULL")))) {
                    verified=false;awaitingFrame=true;
                    audit("denied screenshot reason=full_frame_required effects=0");
                    return PilotFeedback.Feedback(name,"full_frame_required");
                }
                long before=channel.Effects;
                object result=focus?channel.InitialFlightFrame():channel.Call(name,args);
                long effects=channel.Effects-before;
                var raw=Json.Parse(Json.Encode(result)).AsMap();
                var blocks=raw.Items("content",64);
                Interlocked.Increment(ref link.ToolCalls);
                Interlocked.Add(ref link.Images,blocks.Count(b=>Equals(b.AsMap().Get("type"),"image")));
                var m=Json.Parse((string)blocks[0].AsMap()["text"]).AsMap();
                if(!Equals(raw.Get("isError"),false)) {
                    string code=PilotFeedback.Reason(m);
                    bool safe=Equals(raw.Get("isError"),true) && channel.Current && !link.Stopping &&
                        PilotFeedback.CanCorrect(name,m,channel.SessionId,effects);
                    audit("refused "+name+" reason="+code+" effects="+effects+" canCorrect="+safe+PilotFeedback.Fields(m));
                    verified=false;
                    if(!safe) {
                        link.Fact="Остановилась на "+name+". Кадр наблюдения "+Frame+".";
                        throw new InvalidOperationException(code);
                    }
                    awaitingFrame=true;
                    link.Fact=name+" отклонён до ввода ("+code+"). Проверяю свежий кадр.";
                    return PilotFeedback.Feedback(name,code,m);
                }
                if(name=="get_window" || focus || shot) {
                    PilotProgram.Verify(Equals(m.Get("sessionId"),channel.SessionId) && Equals(m.Get("mode"),"mouse"),"foreign_frame");
                    if(name=="get_window") {
                        var w=m["window"].AsMap();
                        PilotProgram.Verify(Equals(w.Get("found"),true) && !Equals(w.Get("ambiguous"),true),"client_unavailable");
                        if(observed) PilotProgram.Verify(Equals(w.Get("active"),true),"inactive_client");
                        identified=true;
                    } else {
                        if(focus) PilotProgram.Verify(Equals(m.Get("active"),true) && Equals(m.Get("inputCompleted"),true) &&
                            Equals(m.Get("buttonEvents"),0) && Equals(m.Get("keyEvents"),0),"focus_unverified");
                        PilotProgram.Verify(blocks.Any(b=>Equals(b.AsMap().Get("type"),"image")),"missing_image");
                        Frame=m.Num("frameId",Frame+1,int.MaxValue);
                        observed=verified=true;
#if COMBAT_REFLEX
                        fullCombatFrame=!args.ContainsKey("regions") && (!args.ContainsKey("profile") || Equals(args.Get("profile"),"FULL"));
#endif
                        awaitingFrame=false;
                        link.Observation(Frame);
                    }
                } else {
                    verified=false;
                    // A post-action picture may support a report, never another gesture.
                    if(Equals(m.Get("sessionId"),channel.SessionId) && m.Get("frameId") is int &&
                        blocks.Any(b=>Equals(b.AsMap().Get("type"),"image")))
                        link.Reports.Image((int)m["frameId"],DateTime.UtcNow.Ticks);
                }
                link.Fact="Последний инструмент — "+name+". Кадр наблюдения "+Frame+".";
                audit("ok "+name+" observation="+Frame+" effects="+effects+PilotFeedback.Fields(m)+
                    (name=="ship_telemetry"?PilotFeedback.Telemetry(m):""));
                return RolePolicy.Reply(raw,blocks.Any(b=>Equals(b.AsMap().Get("type"),"image"))?link.Reports:null);
            } catch {
#if COMBAT_REFLEX
                Jobs.Close("mission_failed");
#endif
                ReleaseCombat();failed=true;throw;
            }
        }
        internal override Map Validate(string json)
        {
#if COMBAT_REFLEX
            Jobs.Close("turn_ended");
#endif
            ReleaseCombat();
            PilotProgram.Verify(!failed && !link.Stopping && !String.IsNullOrEmpty(json) && json.Length<=1500,"mission_incomplete");
            var m=Json.Parse(json).AsMap();m.Only("status frame fact reason");
            bool done=Equals(m.Get("status"),"done");
            PilotProgram.Verify(m.Count==4 && (done || Equals(m.Get("status"),"blocked") || Equals(m.Get("status"),"uncertain")) &&
                (m["frame"]==null || Frame>0 && Equals(m["frame"],Frame)),"invalid_mission_report");
            if(done) PilotProgram.Verify(verified && Frame>0 && Equals(m["frame"],Frame) && m["reason"]==null,"unverified_done");
            else PilotProgram.Verify(m["fact"]==null,"invalid_mission_report");
            string raw=m[done?"fact":"reason"] as string,note=PilotReports.Note(raw,240);
            PilotProgram.Verify(note!=null,"invalid_mission_note");
            if(note!=raw) audit("pilot_note_cleaned");
            link.Fact="Отчёт Малой — "+note;
            audit("pilot_result "+m["status"]+" observation="+Frame);
            return m;
        }
        public override void Dispose() {
#if COMBAT_REFLEX
            Jobs.Close("disposed");
#endif
            ReleaseCombat();
        }
    }
}
