using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Diagnostics;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // Local Navigator has no desktop input capability. No address or executable comes from the model.
    sealed class SeniorTools : IDisposable
    {
        static readonly string[] names={"navigator","atlas","wormhole_chain","celestial"};
        readonly HashSet<string> ids=new HashSet<string>();
        readonly RolePolicy rights;
        readonly SeniorFiles files;
        readonly Process child;
        readonly StreamWriter input;
        int seq;
        internal readonly object[] Catalog;
        internal bool Allows(string name) { return names.Contains(name) && rights.Senior(name) || files.Allows(name); }
        internal SeniorTools(RolePolicy policy,string profile="astra",SeniorFiles workspace=null)
        {
            rights=policy;
            files=workspace??SeniorFiles.Local(policy);
            Catalog=files.Catalog().ToArray();
            if(!names.Any(Allows)) return;
            var info=new ProcessStartInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "navigator-1.3.0","EveOS.Navigator.exe"),profile) {
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
                RedirectStandardOutput=true,StandardOutputEncoding=new UTF8Encoding(false)
            };
            child=Process.Start(info);
            try {
                input=new StreamWriter(child.StandardInput.BaseStream,new UTF8Encoding(false)){AutoFlush=true,NewLine="\n"};
                var server=Request("initialize",new {protocolVersion="2025-06-18",capabilities=new {},
                    clientInfo=new {name="EveOS.Senior",version="1"}})["serverInfo"].AsMap();
                PilotProgram.Verify(Equals(server.Get("name"),"EveOS.Navigator") && Equals(server.Get("version"),"1.3.0"),"wrong_navigator");
                input.WriteLine(Json.Encode(new {jsonrpc="2.0",method="notifications/initialized"}));
                var list=Request("tools/list",new {}).Items("tools",names.Length).Select(x=>x.AsMap()).ToArray();
                PilotProgram.Verify(list.Length==names.Length && names.All(n=>list.Count(x=>Equals(x.Get("name"),n))==1),"navigator_catalog");
                Catalog=list.Where(x=>Allows(x.Str("name"))).Select(x=>RolePolicy.Tool(x,"")).Concat(Catalog).ToArray();
            } catch { Dispose();throw; }
        }
        Map Request(string method,object args)
        {
            input.WriteLine(Json.Encode(new {jsonrpc="2.0",id=++seq,method,@params=args}));
            var task=child.StandardOutput.ReadLineAsync();
            if(!task.Wait(20000)) throw new TimeoutException("navigator_timeout");
            var reply=Json.Parse(task.Result).AsMap();
            PilotProgram.Verify(Equals(reply.Get("jsonrpc"),"2.0") && Equals(reply.Get("id"),seq) &&
                !reply.ContainsKey("error"),"navigator_protocol");
            return reply["result"].AsMap();
        }
        internal object Invoke(Map p)
        {
            string name=p.Str("tool");
            PilotProgram.Verify(p.Get("namespace")==null && Allows(name) && ids.Count<10 && ids.Add(p.Str("callId")),"senior_tool_denied");
            var args=p["arguments"].AsMap();
            if(files.Allows(name)) return files.Invoke(name,args);
            var result=Request("tools/call",new {name,arguments=args});
            Console.WriteLine("Senior MCP / "+name+" / "+(Equals(result.Get("isError"),true)?"refused":"ok"));
            return RolePolicy.Reply(result);
        }
        public void Dispose()
        {
            if(child==null) return;
            try { if(input!=null) input.Close(); } catch(IOException) {}
            if(!child.WaitForExit(1200)){child.Kill();child.WaitForExit();}
            child.Dispose();
        }
    }
}
