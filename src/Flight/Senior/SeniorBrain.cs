using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    sealed class Intent
    {
        internal string Kind,Target,Reply;
        internal string[] Skills=new string[0];
        internal Intent(string kind,string reply="",string target=null) { Kind=kind; Reply=reply; Target=target; }
    }

    static class SeniorBrain
    {
        static readonly string[] Kinds={"chat","status","order","stop","takeover","hint"};
        static readonly string[] FlightKinds={"chat","status","route","stop","takeover","observe","mission","hint"};
        internal static Intent AnswerFlight(string context)
        {
            return AnswerFlight(context,RolePolicy.Current,null,System.Threading.CancellationToken.None);
        }
        internal static Intent AnswerFlight(string context,RolePolicy policy,SeniorFiles workspace,System.Threading.CancellationToken stop)
        {
            var schema=new {type="object",additionalProperties=false,required=new[]{"intent","reply","order","skills"},
                properties=new {intent=new {type="string",@enum=FlightKinds},reply=new {type="string"},order=new {type="string"},
                    skills=new {type="array",items=new {type="string"}}}};
            using(var tools=new SeniorTools(policy,"astra",workspace)) {
                var decision=ParseFlight(ReadOnlyTurn(Prompts.Read("senior")+"\n"+policy.Summary(),schema,
                    new object[]{new {type="text",text=context}},stop,tools));
                return decision;
            }
        }
        internal static Intent ParseFlight(string answer)
        {
            Check(!String.IsNullOrEmpty(answer) && answer.Length<=3000,"invalid_decision");
            var m=Json.Parse(answer).AsMap();
            m.Only("intent reply order skills");
            string order=m.Get("order") as string;
            string kind=m.Str("intent"),reply=m.Get("reply") as string;
            var skills=m.Get("skills") as object[];
            if(kind=="observe") order=PilotReports.Line(order,320);
            Check(FlightKinds.Contains(kind) && reply!=null && order!=null && skills!=null,"invalid_decision");
            Check(kind=="chat"?reply.Length<=1200 && Telegram.Safe(reply):reply.Length==0,"invalid_reply");
            Check(kind=="observe"?PilotReports.Valid(order):kind=="mission"?order.Length<=800 && Telegram.Safe(order):order.Length==0,
                kind=="observe"?"invalid_question":"invalid_order");
            Check(skills.Length<=RolePolicy.Current.Skills.Length && (kind=="mission" || skills.Length==0) &&
                skills.All(n=>RolePolicy.Current.Skill(n as string)) && skills.Distinct().Count()==skills.Length,"invalid_skills");
            return new Intent(kind,reply,order.Length>0?order.Trim():null){Skills=skills.Cast<string>().ToArray()};
        }
        static void Check(bool ok,string code) { if(!ok) throw new InvalidDataException(code); }
        static object Schema()
        {
            return new { type="object",additionalProperties=false,required=new[]{"intent","target","reply"},
                properties=new {
                    intent=new {type="string",@enum=Kinds},
                    target=new {type=new[]{"string","null"},@enum=new object[]{"DOCK","UNDOCK",null}},
                    reply=new {type="string"}
                }};
        }
        internal static string DirectoryForTurn()
        {
            var path=Path.Combine(Path.GetTempPath(),"eveos-astra-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }
        internal static void Release(string path)
        {
            try { Directory.Delete(path,false); } catch(IOException) {} catch(UnauthorizedAccessException) {}
        }
        internal static Intent Answer(string context)
        {
            return Parse(ReadOnlyTurn(Prompts.Read("training/senior"),Schema(),new object[]{new {type="text",text=context}},System.Threading.CancellationToken.None));
        }
        internal static string ReadOnlyTurn(string role,object schema,object[] input,System.Threading.CancellationToken stop,SeniorTools tools=null)
        {
            stop.ThrowIfCancellationRequested();
            var folder=DirectoryForTurn();
            try {
                using(var rpc=new PilotRpc(folder)) {
                    PilotProgram.Initialize(rpc);
                    string thread=PilotProgram.StartThread(rpc,folder,tools==null?new object[0]:tools.Catalog,
                        role,Prompts.Read(tools!=null?"senior-tools":"read-only"));
                    stop.ThrowIfCancellationRequested();
                    string turn=rpc.Sync("turn/start",new {threadId=thread,model=PilotProgram.Model,effort="low",
                        outputSchema=schema,input=input})["turn"].AsMap().Str("id");
                    string answer=null;
                    var time=Stopwatch.StartNew();
                    while(time.ElapsedMilliseconds<60000) {
                        stop.ThrowIfCancellationRequested();
                        var m=rpc.Read(200);
                        if(m==null) continue;
                        var p=m.Get("params") as Map;
                        if(m.ContainsKey("id")) {
                            stop.ThrowIfCancellationRequested();
                            PilotProgram.Verify(tools!=null && Equals(m.Get("method"),"item/tool/call") && p!=null &&
                                Equals(p.Get("threadId"),thread) && Equals(p.Get("turnId"),turn),"senior_tool_blocked");
                            rpc.Send(new {id=m["id"],result=tools.Invoke(p)});
                            continue;
                        }
                        if(p==null || !Equals(p.Get("threadId"),thread)) continue;
                        var method=m.Get("method") as string;
                        if(method=="item/started" || method=="item/completed") {
                            PilotProgram.Verify(Equals(p.Get("turnId"),turn),"foreign_turn");
                            var item=p["item"].AsMap();
                            var kind=item.Str("type");
                            PilotProgram.Verify(kind=="userMessage" || kind=="agentMessage" || kind=="reasoning" ||
                                kind=="dynamicToolCall" && tools!=null && item.Get("namespace")==null && tools.Allows(item.Str("tool")),"senior_tool_blocked");
                            if(kind=="agentMessage" && method=="item/completed" &&
                                (item.Get("phase")==null || Equals(item["phase"],"final_answer")))
                                answer=item.Get("text") as string;
                        } else if(method=="turn/completed") {
                            var result=p["turn"].AsMap();
                            var error=result.Get("error") as Map;
                            PilotProgram.Verify(Equals(result["id"],turn) && Equals(result["status"],"completed"),
                                PilotRpc.TurnCode(error==null?null:error.Get("codexErrorInfo"),"senior_incomplete"));
                            return answer;
                        } else if(method=="model/rerouted") throw new InvalidOperationException("model_changed");
                    }
                    throw new TimeoutException();
                }
            } finally { Release(folder); }
        }
        internal static Intent Parse(string answer)
        {
            Check(!String.IsNullOrEmpty(answer) && answer.Length<=3000,"invalid_decision");
            var m=Json.Parse(answer).AsMap();
            m.Only("intent target reply");
            string kind=m.Str("intent"),target=m.Get("target") as string,reply=m.Get("reply") as string;
            if(m.Count!=3 || !Kinds.Contains(kind) || reply==null || reply.Length>1200 ||
                (kind=="order" ? target!="DOCK" && target!="UNDOCK" : m.Get("target")!=null) ||
                (kind=="chat" && !Telegram.Safe(reply))) throw new InvalidDataException("invalid_decision");
            return new Intent(kind,reply,target);
        }
    }
}
