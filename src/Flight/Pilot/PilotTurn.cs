using System;
using System.Diagnostics;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    static partial class PilotProgram
    {
        // One inbox per turn. Neither hints nor stop requests survive that turn.
        sealed class OperatorInbox
        {
            readonly string turn;
            readonly ConcurrentQueue<string> hints=new ConcurrentQueue<string>();
            readonly Action stop;
            volatile bool closed;
            internal OperatorInbox(string id,Action cancel) { turn=id;stop=cancel; }
            internal bool Submit(string line)
            {
                if(closed) return false;
                if(line=="/stop") { closed=true;stop();return true; }
                if(line.StartsWith("/hint ",StringComparison.Ordinal) && line.Length<=326 &&
                    !String.IsNullOrWhiteSpace(line.Substring(6)) && hints.Count<4){
                    hints.Enqueue(line.Substring(6).Trim());
                    return true;
                }
                Console.WriteLine("Use /hint <text> or /stop");
                return false;
            }
            internal bool Next(string current,out string hint)
            {
                hint=null;
                return Timely(turn,current,closed) && hints.TryDequeue(out hint);
            }
            internal void Close() { closed=true; }
            internal void Listen()
            {
                Console.WriteLine("Operator: /hint <text> or /stop");
                new Thread(delegate() {
                    try {
                        string line;
                        while(!closed && (line=Console.ReadLine())!=null) Submit(line);
                    } catch(IOException) { if(!closed) stop(); }
                }) { IsBackground=true }.Start();
            }
        }
        static object Text(string text) { return new {type="text",text=text}; }
        static Map OutputSchema()
        {
            return Json.Parse(File.ReadAllText(Path.Combine(Root,"pilot","result.schema.json"))).AsMap();
        }
        static void CheckIds(Map p,string thread,string turn)
        {
            Verify(Equals(p.Get("threadId"),thread) && Equals(p.Get("turnId"),turn),"foreign_turn");
        }
        static object Route(PilotStage stage,Map p,string thread,string turn)
        {
            CheckIds(p,thread,turn);
            Verify(p.Get("namespace")==null,"unexpected_namespace");
            var tool=p.Str("tool");
            var response=stage.Invoke(p.Str("callId"),tool,p.Get("arguments").AsMap());
            Console.WriteLine("EveOS / "+tool+" / frame "+stage.Frame);
            return response;
        }
        static bool Timely(string expected,string current,bool stopped)
        {
            return !stopped && current!=null && expected==current;
        }
        static int Hint(PilotRpc rpc,string thread,string turn,string expected,bool stopped,string content)
        {
            Verify(Timely(expected,turn,stopped),"stale_steer");
            return rpc.Request("turn/steer",new {threadId=thread,expectedTurnId=expected,input=new[]{Text(content)}});
        }
        static void InspectItem(Map item,bool complete,ref string final,bool live=false,bool custom=false)
        {
            switch(item.Str("type")) {
                case "userMessage": case "reasoning": return;
                case "agentMessage":
                    if(complete && (item.Get("phase")==null || Equals(item["phase"],"final_answer")))
                        final=item.Get("text") as string;
                    return;
                case "dynamicToolCall":
                    Verify(item.Get("namespace")==null && (custom?MissionStage.Allowed(item.Str("tool"),RolePolicy.Current):live?
                        Array.IndexOf(new[]{"eveos_get_window","eveos_click","eveos_screenshot","eveos_confirm"},item.Str("tool"))>=0:
                        PanelStage.Allowed(item.Str("tool"))),"unexpected_dynamic_tool");
                    return;
                default: throw new InvalidOperationException("unexpected_item_"+item.Str("type"));
            }
        }
        internal static void Fly(PanelLink link,string target,string folder)
        {
            if(link.Stopping) return;
            using(var rpc=new PilotRpc(folder)) {
                string thread=Check(rpc,folder,link.Route!=null,link.Live!=null,link.Skills,link.ResolveSkill,link.EventRun!=null,link.MissionOrder);
                link.ThreadId=thread;
                if(!link.Stopping) RunTurn(rpc,thread,target,false,false,link);
            }
        }
        static void RunTurn(PilotRpc rpc,string thread,string target,bool interrupt,bool steer,PanelLink link=null)
        {
            bool custom=link!=null && link.MissionOrder!=null;
            var route=link==null?null:link.Route;
            var live=link==null?null:link.Live;
            string order=steer?"Сначала проверь окно и осмотри панель. Целевая кнопка будет указана подсказкой в этом ходе. Не угадывай.":
                custom?link.MissionOrder:live!=null?FlightStage.Order:route!=null?"На виртуальном тренажёре выполни текущий этап по карточке. "+route.Briefing:
                "На виртуальном тренажёре нажми "+target+" один раз. Проверь и верни результат.";
#if COMBAT_REFLEX
            if(custom && MissionStage.CombatOrder(order))order+="\n"+(MissionStage.GroupOrder(order)
                ?"PvE Maneuver: target 'Blood NPC'. Verify all three top rows are Blood pirates listed by the combat tool. Duplicates allowed. Start with one selected, no lock. The reflex may switch between them by clicking Type. No attacks."
                :MissionStage.SelectionHint);
#endif
            var inputs=new System.Collections.Generic.List<object>();
            if(live!=null) {
                var selected=new Map();
                foreach(var name in custom?link.Skills:new[]{Skill}) {
                    var file=link.ResolveSkill==null?rpc.TurnSkills.Resolve(name):link.ResolveSkill(name);
                    selected.Add(name,SkillLibrary.ReadSnapshot(name,file));
                }
                inputs.Add(Text(Json.Encode(new {skills=selected,order})));
            } else {
                inputs.Add(Text(order));
                inputs.Add(new {type="skill",name=Skill,path=rpc.TurnSkills.Resolve(Skill)});
            }
            var started=rpc.Sync("turn/start",new {
                threadId=thread,model=Model,effort="low",outputSchema=OutputSchema(),
                input=inputs.ToArray()
            })["turn"].AsMap();
            string turn=started.Str("id");
            Verify(Equals(started["status"],"inProgress"),"turn_not_started");
            Console.WriteLine("TURN / "+target+" / "+(interrupt?"interrupt test":steer?"steer test":"Ctrl+C stops"));
            using(var simulator=live==null?new InputAuthority(15000):null) {
            var owner=simulator??live.Owner;
            using(PilotStage stage=live==null?(PilotStage)new PanelStage(owner,turn,target,route):custom?(PilotStage)live.OpenMission(turn,link):live.Open(turn,link)) {
                int cancel=0,interruptId=0,steerId=0;
                bool interrupted=false,accepted=false,complete=false,stopAck=false;
                string final=null;
                var timer=Stopwatch.StartNew();
#if COMBAT_REFLEX
                if(custom && live!=null)((MissionStage)stage).MissionClock=()=>timer.ElapsedMilliseconds;
#endif
                Action cancelLocal=()=>{
                    Interlocked.Exchange(ref cancel,1);
                    owner.Pause();
                };
                var inbox=new OperatorInbox(turn,cancelLocal);
                ConsoleCancelEventHandler handler=(sender,e)=>{ e.Cancel=true;cancelLocal(); };
                if(link==null) Console.CancelKeyPress+=handler;
                try {
                    if(link!=null) link.Attach(cancelLocal,inbox.Submit);
                    else if(!steer && !interrupt) inbox.Listen();
                    while(!complete || (interrupted && !stopAck)) {
                        if(!interrupted && (interrupt || Volatile.Read(ref cancel)!=0 || !stage.Renew(owner) || timer.ElapsedMilliseconds>(live==null?120000:300000))) {
                            owner.Pause();
                            Verify(owner.Mode==ControlMode.Paused,"stop_unconfirmed");
                            interrupted=true;
                            inbox.Close();
                            Console.WriteLine("LOCAL / paused before turn/interrupt");
                            interruptId=rpc.Request("turn/interrupt",new {threadId=thread,turnId=turn});
                            timer.Restart();
                        }
                        if(interrupted && timer.ElapsedMilliseconds>15000) throw new TimeoutException("interrupt_unconfirmed");
                        string hint;
                        if(!interrupted && steerId==0 && inbox.Next(turn,out hint))
                            steerId=Hint(rpc,thread,turn,turn,false,hint);
                        var m=rpc.Read(100);
                        if(m==null) continue;
                        var method=m.Get("method") as string;
                        if(method==null) {
                            if(steerId!=0 && Equals(m["id"],steerId)) {
                                steerId=0;
                                if(interrupted) continue;
                                Verify(Equals(PilotRpc.Result(m,"turn/steer")["turnId"],turn),"steer_wrong_turn");
                                accepted=true;
                                if(link!=null) link.ConfirmHint();
                                Console.WriteLine("STEER / accepted for this turn");
                            } else if(interruptId!=0 && Equals(m["id"],interruptId)) {
                                PilotRpc.Result(m,"turn/interrupt"); stopAck=true;
                            } else throw new InvalidOperationException("unexpected_response");
                            continue;
                        }
                        var p=m.Get("params") as Map;
                        if(m.ContainsKey("id")) {
                            Verify(method=="item/tool/call","forbidden_server_request");
                            if(interrupted || complete || Volatile.Read(ref cancel)!=0) {
                                rpc.Send(new {id=m["id"],error=new {code=-32000,message="order_revoked"}});
                                continue;
                            }
                            if(steer && Equals(p.Get("tool"),"eveos_click")) Verify(accepted,"missing_steer");
                            var result=Route(stage,p,thread,turn);
                            if(link!=null && live==null) link.Observe(p.Str("tool"),stage.Frame);
                            if(steer && Equals(p["tool"],"eveos_get_window"))
                                inbox.Submit("/hint Цель — кнопка "+target+". Нажми её один раз и проверь результат.");
                            rpc.Send(new {id=m["id"],result});
#if COMBAT_REFLEX
                            if(custom && live!=null)((MissionStage)stage).Jobs.Delivered();
#endif
                            continue;
                        }
                        if(p==null || !Equals(p.Get("threadId"),thread)) continue;
                        if(method=="turn/completed") {
                            var done=p["turn"].AsMap();
                            Verify(Equals(done.Get("id"),turn),"unexpected_completion");
                            complete=true;
                            inbox.Close();
                            owner.Pause();
                            Verify(owner.Mode==ControlMode.Paused,"release_unverified");
                            if(Equals(done["status"],"failed")) {
                                var error=done.Get("error") as Map;
                                throw new InvalidOperationException(PilotRpc.TurnCode(error==null?null:error.Get("codexErrorInfo"),"turn_failed")+" "+PilotRpc.Safe(error==null?null:error.Get("message")));
                            }
                            Verify(Equals(done["status"],interrupted?"interrupted":"completed"),"turn_status_mismatch");
                        } else if(method=="item/started" || method=="item/completed") {
                            CheckIds(p,thread,turn);
                            if(!interrupted) InspectItem(p["item"].AsMap(),method=="item/completed",ref final,live!=null,custom);
                        } else if(method=="thread/tokenUsage/updated") {
                            CheckIds(p,thread,turn);
                            if(link!=null)link.CountUsage(p.Get("tokenUsage"));
                        } else if(method=="model/rerouted") throw new InvalidOperationException("model_changed");
                    }
                    if(interrupted) {
                        Console.WriteLine("TURN / interrupted / "+owner.Effects+" input effects");
                        if(interrupt) Verify(owner.Effects==0,"input_before_interrupt");
                        else {
                            Console.WriteLine(Json.Encode(new {status=owner.Effects>0?"uncertain":"blocked",
                                frame=stage.Frame==0?(int?)null:stage.Frame,fact=(string)null,
                                reason=cancel!=0?"operator_stop":"control_timeout"}));
                            Verify(cancel!=0,"control_timeout");
                        }
                    } else {
                        Verify(live==null || !live.Revoked,"flight_revoked");
                        Verify(!steer || accepted,"steer_not_confirmed");
                        var result=stage.Validate(final);
                        if(link==null) Console.WriteLine(Json.Encode(result));
                        else {link.Outcome=result.Str("status");link.Done=Equals(result["status"],"done");}
                        // A validated stop is a normal terminal report. Director still requires Done for success.
                        if(live!=null && !link.Done) return;
                        Verify(Equals(result["status"],"done") || route!=null && route.Away && route.Identified &&
                            Equals(result["status"],"need_order"),"stage_incomplete");
                    }
                } catch {
                    owner.Pause();
                    if(!complete && !interrupted) {
                        try { rpc.Request("turn/interrupt",new {threadId=thread,turnId=turn}); }
                        catch(IOException) {}
                    }
                    throw;
                } finally {
                    inbox.Close();
                    if(link==null) Console.CancelKeyPress-=handler;
                    else link.Detach(owner.Mode==ControlMode.Locked);
                    owner.Pause();
                }
            }
            }
        }
    }
}
