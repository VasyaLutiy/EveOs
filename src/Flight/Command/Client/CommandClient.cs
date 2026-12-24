using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    static class CommandClient
    {
        static object Tool(string name,string description,Map fields,bool read=false)
        {
            return new {name,description,annotations=new {readOnlyHint=read,destructiveHint=!read},
                inputSchema=new {type="object",additionalProperties=false,properties=fields,required=fields.Keys.ToArray()}};
        }
        static object[] Catalog()
        {
            var id=new {type="string",pattern="^[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}$"};
            var byId=new Map{{"id",id}};
            return new[]{
                Tool("status","Service mode, active pilot, latest text report, available skills and fresh dispatch epoch.",new Map(),true),
                Tool("dispatch","Start ONE isolated pilot. Live mode permits real EVE input. Unique order id and current ready epoch required. Never replay.",
                    new Map{{"id",id},{"epoch",new {type="string",pattern="^[0-9a-f]{32}$"}},
                        {"order",new {type="string",minLength=1,maxLength=800}},
                        {"skills",new {type="array",items=new {type="string"},uniqueItems=true}}}),
                Tool("reports","Recent pilot text reports with ages. Observations only.",byId,true),
                Tool("steer","Queue one correction for this active order only. Use a unique hintId.",
                    new Map{{"id",id},{"hintId",id},{"text",new {type="string",minLength=1,maxLength=320}}}),
                Tool("interrupt","Stop the named pilot and revoke its input. Check status for completion.",byId),
                Tool("debrief","Closed order result and reported usage. Missing metrics are null.",byId,true)
            };
        }
        static object[] EventCatalog()
        {
            var cursor=new {type="object",additionalProperties=false,required=new[]{"busId","seq"},
                properties=new {busId=new {type="string"},seq=new {type="integer",minimum=0}}};
            return new object[]{
                Tool("snapshot","Current local Command mission, sensors, recent outcomes and atomic cursor.",new Map(),true),
                new {name="wait_events",description="Wait after a snapshot cursor for help, alarms, revocation or completion. On gap/bus_changed reconcile the supplied snapshot. Timeout is not completion.",
                    annotations=new {readOnlyHint=true,destructiveHint=false},inputSchema=new {type="object",
                    additionalProperties=false,required=new[]{"after"},properties=new {
                    after=cursor,missionId=new {type="string",maxLength=64},timeoutMs=new {type="integer",minimum=0,maximum=900000},
                    types=new {type="array",items=new {type="string"},minItems=1,uniqueItems=true}}}}
            };
        }
        static Map Send(bool demo,Map args,CancellationToken cancel=default(CancellationToken))
        {
            try{return CommandPipe.Send(demo,args,cancel);}
            catch(ArgumentException){return new Map{{"ok",false},{"error","invalid_arguments"}};}
            catch(Exception e){
                return new Map{{"ok",false},{"error",cancel.IsCancellationRequested?"cancelled":e is TimeoutException?"command_offline_or_busy":
                    e is UnauthorizedAccessException?"command_access_denied":"transport_failed_check_status"}};
            }
        }
        static object[] OperatorCatalog()
        {
            var id=new {type="string",pattern="^[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}$"};
            return new[]{
                Tool("tell_senior","Pass the operator's original text once to the Telegram Senior and wait for her reply. May start live flight or change local files. Never resend after timeout.",
                    new Map{{"id",id},{"text",new {type="string",minLength=1,maxLength=2400}}}),
                Tool("read_reply","Wait for an existing reply. Does not send another message or query telemetry.",
                    new Map{{"id",id},{"after",new {type="integer",minimum=0}},{"timeoutMs",new {type="integer",minimum=0,maximum=900000}}},true)
            };
        }
        static Map Operator(bool demo,Map args,CancellationToken cancel)
        {
            string id=args.Str("id");
            bool sending=args.Str("action")=="tell_senior";
            if(sending){
                args.Only("action id text");
                var status=Send(demo,new Map{{"action","operator_status"}},cancel);
                if(!Equals(status.Get("ok"),true))return status;
                if(cancel.IsCancellationRequested)return new Map{{"ok",false},{"error","cancelled"}};
                var sent=Send(demo,new Map{{"action","operator_send"},{"id",id},{"epoch",status["epoch"]},{"text",args.Get("text")}},cancel);
                if(!Equals(sent.Get("ok"),true)){sent["id"]=id;return sent;}
                args=new Map{{"id",id},{"after",0}};
            }else args.Only("action id after timeoutMs");
            args["action"]="operator_wait";
            var reply=Send(demo,args,cancel);
            reply["id"]=id;
            if(sending)reply["accepted"]=true;
            return reply;
        }
        static void Reply(object id,object result){Console.WriteLine(Json.Encode(new {jsonrpc="2.0",id,result}));}
        static void ToolReply(object id,Map r)
        {
            Reply(id,new {isError=!Equals(r.Get("ok"),true),content=new[]{new {type="text",text=Json.Encode(r)}}});
        }
        static int Mcp(bool demo,bool events,bool human)
        {
            string line;
            bool ready=false;
            var waits=new System.Collections.Concurrent.ConcurrentDictionary<object,CancellationTokenSource>();
            while((line=Console.ReadLine())!=null){
                object id=null;
                try{
                    var m=Json.Parse(line.TrimStart('\uFEFF')).AsMap();
                    if((events || human) && Equals(m.Get("method"),"notifications/cancelled")){
                        CancellationTokenSource source;
                        if(waits.TryGetValue(m.Get("params").AsMap().Get("requestId"),out source))source.Cancel();
                        continue;
                    }
                    if(!m.ContainsKey("id"))continue;
                    id=m["id"];
                    string method=m.Str("method");
                    var p=m.Get("params") as Map??new Map();
                    if(method=="initialize"){
                        string version=p.Str("protocolVersion");
                        if(!new[]{"2024-11-05","2025-03-26","2025-06-18"}.Contains(version))version="2025-11-25";
                        ready=true;
                        Reply(id,new {protocolVersion=version,capabilities=new {tools=new {listChanged=false}},
                            serverInfo=new {name=(human?"eveos_operator":events?"eveos_events":"eveos_command")+(demo?"_demo":""),version="1.0.0"}});
                    }else if(method=="ping")Reply(id,new {});
                    else if(ready && method=="tools/list")Reply(id,new {tools=human?OperatorCatalog():events?EventCatalog():Catalog()});
                    else if(ready && method=="tools/call"){
                        var args=p.Get("arguments") as Map??new Map();
                        var name=p.Str("name");
                        if(!(human?new[]{"tell_senior","read_reply"}:events?new[]{"snapshot","wait_events"}:
                            new[]{"status","dispatch","reports","steer","interrupt","debrief"}).Contains(name))
                            throw new ArgumentException();
                        args.Add("action",name);
                        if(name=="wait_events" || human){
                            var key=id;
                            var source=new CancellationTokenSource();
                            if(waits.Count>=3 || !waits.TryAdd(key,source))throw new ArgumentException();
                            Task.Run(()=>{
                                try{ToolReply(key,human?Operator(demo,args,source.Token):Send(demo,args,source.Token));}
                                catch(ArgumentException){ToolReply(key,new Map{{"ok",false},{"error","invalid_arguments"}});}
                                finally{CancellationTokenSource removed;waits.TryRemove(key,out removed);}
                            });
                        }else ToolReply(id,Send(demo,args));
                    }else Console.WriteLine(Json.Encode(new {jsonrpc="2.0",id,error=new {code=-32601,message="Method not found"}}));
                }catch(Exception){
                    Console.WriteLine(Json.Encode(new {jsonrpc="2.0",id,error=new {code=-32602,message="Invalid arguments"}}));
                }
            }
            foreach(var pending in waits.Values)pending.Cancel();
            return 0;
        }
        static int Main(string[] args)
        {
            // Reading a redirected pipe must not change the console input code page
            // inherited by another MCP process started from the same shell.
            Console.SetIn(new StreamReader(Console.OpenStandardInput(),new UTF8Encoding(false)));
            Console.OutputEncoding=new UTF8Encoding(false);
            bool demo=args.Length>=1 && args[0]=="--demo";
            var flags=demo?args.Skip(1).ToArray():args;
            if(flags.Length==1 && new[]{"--mcp","--events-mcp","--operator-mcp"}.Contains(flags[0]))
                return Mcp(demo,flags[0]=="--events-mcp",flags[0]=="--operator-mcp");
            try{
                Map request;
                if(flags.Length==2 && flags[0]=="--operator"){
                    if(!Console.IsInputRedirected)throw new ArgumentException();
                    var msg=Console.In.ReadToEnd().TrimStart('\uFEFF').Trim();
                    var reply=Operator(demo,new Map{{"action","tell_senior"},{"id",flags[1]},{"text",msg}},CancellationToken.None);
                    Console.WriteLine(Json.Encode(reply));
                    return Equals(reply.Get("ok"),true)?0:1;
                }
                if(flags.Length==0 || flags.Length==1 && flags[0]=="status")request=new Map{{"action","status"}};
                else if(flags.Length==1 && flags[0]=="operator_status")request=new Map{{"action","operator_status"}};
                else if(flags.Length==3 && flags[0]=="read_reply")request=new Map{{"action","operator_wait"},{"id",flags[1]},{"after",Int32.Parse(flags[2])}};
                else if(flags.Length==1 && (flags[0]=="snapshot" || flags[0]=="event_log"))request=new Map{{"action",flags[0]}};
                else if(flags.Length==1 && flags[0]=="--json")request=Json.Parse(Console.ReadLine().TrimStart('\uFEFF')).AsMap();
                else if(flags.Length==2 && new[]{"reports","interrupt","debrief"}.Contains(flags[0]))
                    request=new Map{{"action",flags[0]},{"id",flags[1]}};
                else throw new ArgumentException();
                var result=Send(demo,request);
                Console.WriteLine(Json.Encode(result));
                return Equals(result.Get("ok"),true)?0:1;
            }catch(Exception){Console.WriteLine("{\"ok\":false,\"error\":\"invalid_request\"}");return 2;}
        }
    }
}
