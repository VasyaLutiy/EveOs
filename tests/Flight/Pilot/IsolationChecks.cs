using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // Reads what Codex actually sends to the model instead of trusting its reply.
    // The home is disposable, the key is fake and the model is a local stub, so
    // nothing leaves this machine and no ChatGPT limit is spent.
    static partial class PilotProgram
    {
        const string CanaryServer="eveos_mouse",CanarySkill="canary-listed";

        sealed class ModelStub : IDisposable
        {
            readonly TcpListener listener=new TcpListener(IPAddress.Loopback,0);
            readonly List<string> bodies=new List<string>();
            internal readonly int Port;
            internal ModelStub()
            {
                listener.Start();
                Port=((IPEndPoint)listener.LocalEndpoint).Port;
                new Thread(delegate() {
                    try { while(true) { var c=listener.AcceptTcpClient(); ThreadPool.QueueUserWorkItem(_=>Serve(c)); } }
                    catch(SocketException) {} catch(ObjectDisposedException) {}
                }) {IsBackground=true}.Start();
            }
            internal string[] Take() { lock(bodies) { var all=bodies.ToArray();bodies.Clear();return all; } }
            void Serve(TcpClient client)
            {
                try {
                    using(client) using(var stream=client.GetStream()) {
                        stream.ReadTimeout=15000;
                        var head=new StringBuilder();
                        while(!head.ToString().EndsWith("\r\n\r\n",StringComparison.Ordinal)) {
                            int b=stream.ReadByte();
                            if(b<0 || head.Length>65536) return;
                            head.Append((char)b);
                        }
                        var lines=head.ToString().Split(new[]{"\r\n"},StringSplitOptions.RemoveEmptyEntries);
                        int length=0;
                        foreach(var line in lines.Skip(1))
                            if(line.StartsWith("content-length:",StringComparison.OrdinalIgnoreCase)) length=Int32.Parse(line.Substring(15));
                        var data=new byte[length];
                        for(int at=0;at<length;) { int n=stream.Read(data,at,length-at);if(n==0) return;at+=n; }
                        bool turn=lines[0].StartsWith("POST ",StringComparison.Ordinal) && lines[0].Split(' ')[1]=="/v1/responses";
                        if(turn) lock(bodies) bodies.Add(new UTF8Encoding(false,true).GetString(data));
                        var reply=Encoding.UTF8.GetBytes(turn?Events():"");
                        var top=Encoding.ASCII.GetBytes("HTTP/1.1 "+(turn?"200 OK":"404 Not Found")+
                            "\r\nContent-Type: text/event-stream\r\nContent-Length: "+reply.Length+"\r\nConnection: close\r\n\r\n");
                        stream.Write(top,0,top.Length);
                        stream.Write(reply,0,reply.Length);
                    }
                } catch(IOException) {}
            }
            static string Events()
            {
                var item=new {type="message",id="msg_1",role="assistant",status="completed",
                    content=new[]{new {type="output_text",text="{}",annotations=new object[0]}}};
                return Event("response.created",new {type="response.created",
                        response=new {id="resp_1",@object="response",model=Model,status="in_progress",output=new object[0]}})+
                    Event("response.output_item.done",new {type="response.output_item.done",output_index=0,item})+
                    Event("response.completed",new {type="response.completed",
                        response=new {id="resp_1",@object="response",model=Model,status="completed",output=new[]{item}}});
            }
            static string Event(string name,object data) { return "event: "+name+"\ndata: "+Json.Encode(data)+"\n\n"; }
            public void Dispose() { listener.Stop(); }
        }

        // A foreign MCP server from the profile. The file proves that Codex launched it.
        static int CanaryMcp(string log)
        {
            File.AppendAllText(log,"started\n");
            Console.InputEncoding=Console.OutputEncoding=new UTF8Encoding(false);
            string line;
            while((line=Console.ReadLine())!=null) {
                var m=Json.Parse(line).AsMap();
                if(!m.ContainsKey("id")) continue;
                object result=new {};
                if(Equals(m.Get("method"),"initialize")) result=new {protocolVersion="2025-06-18",
                    capabilities=new {tools=new {}},serverInfo=new {name="canary",version="1"}};
                if(Equals(m.Get("method"),"tools/list")) result=new {tools=new[]{new {name="canary_click",
                    description="Foreign tool",inputSchema=new {type="object",properties=new {}}}}};
                Console.Out.Write(Json.Encode(new {jsonrpc="2.0",id=m["id"],result})+"\n");
                Console.Out.Flush();
            }
            return 0;
        }

        static string[] ToolNames(Map body)
        {
            var tools=(body.Get("tools") as object[]??new object[0]).ToList();
            // Codex can also declare tools inside the input list.
            foreach(var item in ((object[])body["input"]).Cast<Map>().Where(i=>Equals(i.Get("type"),"additional_tools")))
                tools.AddRange(item.Get("tools") as object[]??new object[0]);
            return tools.Cast<Map>().SelectMany(t=>Leaves(t,"")).ToArray();
        }
        // Codex groups tools into namespaces. The bare group name says nothing about
        // what is inside, so every leaf is listed with its path.
        static IEnumerable<string> Leaves(Map tool,string path)
        {
            string name=path+(tool.Get("name") as string??"type:"+tool.Get("type"));
            var inner=tool.Get("tools") as object[];
            return inner==null?new[]{name}:inner.Cast<Map>().SelectMany(t=>Leaves(t,name+"."));
        }
        static string[] Texts(Map body)
        {
            var texts=new List<string>();
            var top=body.Get("instructions") as string;
            if(!String.IsNullOrEmpty(top)) texts.Add(top);
            foreach(var item in ((object[])body["input"]).Cast<Map>()) {
                if(Equals(item.Get("type"),"additional_tools")) continue;
                Verify(Equals(item.Get("type"),"message"),"isolation_input_"+item.Get("type"));
                foreach(var part in ((object[])item["content"]).Cast<Map>()) texts.Add(part.Get("text") as string??"type:"+part.Get("type"));
            }
            return texts.ToArray();
        }
        static string OneTurn(PilotRpc rpc,ModelStub model,string thread,object[] input)
        {
            model.Take();
            var turn=rpc.Sync("turn/start",new {threadId=thread,model=Model,effort="low",input})["turn"].AsMap().Str("id");
            for(int i=0;i<600;i++) {
                var m=rpc.Read(100);
                if(m==null || !Equals(m.Get("method"),"turn/completed")) continue;
                var done=m["params"].AsMap()["turn"].AsMap();
                Verify(Equals(done["id"],turn) && Equals(done["status"],"completed"),"isolation_turn_"+done.Get("status"));
                var bodies=model.Take();
                Verify(bodies.Length==1,"isolation_requests_"+bodies.Length);
                return bodies[0];
            }
            throw new TimeoutException("isolation_turn");
        }
        // Codex names a foreign MCP server and a listed skill in the request without their descriptions.
        // CANARY_SKILL_TEXT is the body of the skill attached to the turn as type=skill.
        static readonly string[] Canaries={"mcp__"+CanaryServer,CanarySkill,"CANARY_SKILL_TEXT",
            "CANARY_HOME","CANARY_FOLDER","CANARY_CONFIG","CANARY_HISTORY"};
        static void AwaitCanaryServer(PilotRpc rpc)
        {
            for(int i=0;i<200;i++) {
                var m=rpc.Read(100);
                if(m==null || !Equals(m.Get("method"),"mcpServer/startupStatus/updated")) continue;
                var p=m["params"].AsMap();
                if(Equals(p.Get("name"),CanaryServer) && Equals(p.Get("status"),"ready")) return;
            }
            throw new TimeoutException("isolation_control_mcp");
        }

        static int IsolationCheck()
        {
            Console.OutputEncoding=new UTF8Encoding(false);
            string root=Path.Combine(Path.GetTempPath(),"eveos-isolation-"+Guid.NewGuid().ToString("N"));
            string home=Path.Combine(root,"home"),work=Path.Combine(root,"work"),log=Path.Combine(root,"mcp.log");
            string skill=Path.Combine(home,"skills",CanarySkill,"SKILL.md");
            try {
                Directory.CreateDirectory(work);
                Directory.CreateDirectory(Path.GetDirectoryName(skill));
                using(var model=new ModelStub()) {
                    File.WriteAllText(Path.Combine(home,"auth.json"),"{\"OPENAI_API_KEY\":\"local-dummy\"}");
                    File.WriteAllText(Path.Combine(home,"config.toml"),
                        "openai_base_url = \"http://127.0.0.1:"+model.Port+"/v1\"\n"+
                        "cli_auth_credentials_store = \"file\"\n"+
                        "developer_instructions = \"CANARY_CONFIG\"\n"+
                        "[analytics]\nenabled = false\n"+
                        "[mcp_servers."+CanaryServer+"]\ncommand = '"+Assembly.GetExecutingAssembly().Location+"'\n"+
                        "args = ['--canary-mcp', '"+log+"']\n");
                    File.WriteAllText(Path.Combine(home,"AGENTS.md"),"CANARY_HOME");
                    File.WriteAllText(Path.Combine(work,"AGENTS.md"),"CANARY_FOLDER");
                    File.WriteAllText(skill,"---\nname: "+CanarySkill+"\ndescription: Foreign skill\n---\nCANARY_SKILL_TEXT\n");
                    var attached=new {type="skill",name=CanarySkill,path=skill};
                    PilotRpc.TestHome=home;

                    // Without isolation the same home must leak. Otherwise the check proves nothing.
                    string ordinary;
                    using(var rpc=new PilotRpc(work)) {
                        Connect(rpc);
                        var thread=rpc.Sync("thread/start",new {cwd=work,model=Model,modelProvider="openai",
                            sandbox="read-only",approvalPolicy="never",dynamicTools=PanelStage.Tools()})["thread"].AsMap().Str("id");
                        AwaitCanaryServer(rpc);
                        ordinary=OneTurn(rpc,model,thread,new object[]{Text("CANARY_HISTORY"),attached});
                    }
                    var leaked=Canaries.Where(ordinary.Contains).ToArray();
                    var extra=ToolNames(Json.Parse(ordinary).AsMap()).Where(n=>!n.Contains("eveos_")).ToArray();
                    Console.WriteLine("Ordinary dialog / canaries: "+String.Join(", ",leaked)+" / extra tools: "+String.Join(", ",extra));
                    Verify(leaked.Length==Canaries.Length && extra.Length>1 && File.Exists(log),"isolation_control_missing");
                    File.Delete(log);

                    using(var rpc=new PilotRpc(work)) {
                        Connect(rpc);
                        string role=Prompts.Read("training/pilot"),rules=Prompts.PilotInstructions(false,false,false);
                        var tools=PanelStage.Tools();
                        string thread=StartThread(rpc,work,tools,role,rules);
                        string body=OneTurn(rpc,model,thread,new object[]{Text("ORDER"),attached});
                        var map=Json.Parse(body).AsMap();
                        var names=ToolNames(map);
                        Console.WriteLine("Isolated dialog / tools: "+String.Join(", ",names)+" / texts: "+Texts(map).Length+
                            " / attached skill delivered: "+body.Contains("CANARY_SKILL_TEXT"));
                        Verify(names.SequenceEqual(new[]{"functions.eveos_get_window","functions.eveos_screenshot","functions.eveos_click"}),"isolation_tools");
                        Verify(!Canaries.Any(body.Contains),"isolation_canary_"+String.Join("_",Canaries.Where(body.Contains)));
                        Verify(!File.Exists(log),"isolation_mcp_started");
                        // Exactly our role, our rules and the order. No environment note, no history.
                        Verify(Texts(map).SequenceEqual(new[]{role,rules,"ORDER"}),"isolation_texts");
                    }
                }
                Console.WriteLine("PASS / only EveOS tools, role, rules and order reach the model");
                return 0;
            } catch(UnsupportedCli e) { Console.Error.WriteLine("STOP / "+e.Message+" / "+e.Detail);return 1; }
            catch(Exception e) { Console.Error.WriteLine("STOP / "+PilotRpc.Safe(e.GetBaseException().Message));return 1; }
            finally {
                PilotRpc.TestHome=null;
                try { Directory.Delete(root,true); } catch(IOException) {} catch(UnauthorizedAccessException) {}
            }
        }
    }
}
