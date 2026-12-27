#if !DSCAN || (!CAPTURE_ONLY && !(MANAGED_FLIGHT && MOUSE_ONLY))
#error Requires simulator or explicit managed flight build
#endif
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    sealed class PilotRpc : IDisposable
    {
        internal readonly SkillLibrary TurnSkills=new SkillLibrary(SkillLibrary.Root);
        readonly Process process;
        readonly StreamWriter input;
        readonly BlockingCollection<string> lines=new BlockingCollection<string>();
        int sequence;
#if FLIGHT_CHECKS
        // Isolation check only. A disposable Codex home instead of the operator's.
        internal static string TestHome;
#endif
        internal PilotRpc(string folder)
        {
            var cli=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"Programs\OpenAI\Codex\bin\codex.exe");
            var start=new ProcessStartInfo(cli,
                "app-server --stdio --disable apps --disable plugins --disable shell_tool --disable unified_exec "+
                "--disable multi_agent --disable multi_agent_v2 --disable memories "+
                "-c \"mcp_servers.node_repl={command='disabled',enabled=false}\" -c web_search=disabled") {
                UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=folder,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardOutputEncoding=new UTF8Encoding(false)
            };
            foreach(string key in new[]{"OPENAI_API_KEY","CODEX_API_KEY","OPENAI_BASE_URL","OPENROUTER_API_KEY",
                "WAVESPEED_API_KEY","EVE_BRIDGE_KEY","CODEX_THREAD_ID","CODEX_SESSION_ID","CODEX_HOME"})
                start.EnvironmentVariables.Remove(key);
#if FLIGHT_CHECKS
            if(TestHome!=null) {
                start.EnvironmentVariables["CODEX_HOME"]=TestHome;
                start.EnvironmentVariables["NO_PROXY"]="127.0.0.1";
            }
#endif
            process=new Process { StartInfo=start };
            process.OutputDataReceived+=(s,e)=>{ if(e.Data==null) lines.CompleteAdding(); else lines.Add(e.Data); };
            process.ErrorDataReceived+=(s,e)=>{}; // Never forward account paths, rollout text or tool data.
            if(!process.Start()) throw new IOException("app_server_start");
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            input=new StreamWriter(process.StandardInput.BaseStream,new UTF8Encoding(false)) {AutoFlush=true,NewLine="\n"};
        }
        internal void Send(object value) { input.WriteLine(Json.Encode(value)); }
        internal int Request(string method,object args)
        {
            int id=++sequence;
            Send(new { id,method,@params=args });
            return id;
        }
        internal Map Read(int wait)
        {
            string line;
            if(lines.TryTake(out line,wait)) return Json.Parse(line).AsMap();
            if(lines.IsCompleted) throw new IOException("app_server_closed");
            return null;
        }
        internal static Map Result(Map msg,string method)
        {
            if(msg.Get("error")!=null) {
                var error=msg["error"].AsMap();
                throw new InvalidOperationException(method+" failed "+error.Get("code")+" "+Safe(error.Get("message")));
            }
            return msg["result"].AsMap();
        }
        // A failed Codex turn names its cause in a closed list. Its free message stays out.
        internal static string TurnCode(object codexErrorInfo,string otherwise)
        {
            switch(codexErrorInfo as string) {
                case "usageLimitExceeded": case "sessionBudgetExceeded": case "rateLimitExceeded": return "usage_limit";
                case "serverOverloaded": case "internalServerError": case "policyCapacityUnavailable": return "codex_overloaded";
                case "unauthorized": return "codex_login";
                case "modelNotFound": return "model_unavailable";
                case "contextWindowExceeded": return "context_full";
                default: return otherwise;
            }
        }
        internal static string Safe(object value)
        {
            var text=value as string ?? "";
            if(text.Length>280 || text.Contains("Bearer") || text.Contains("sk-") || text.Contains("wsk_") ||
                text.Contains("base64") || text.Contains("@")) return "details withheld";
            return text.Replace('\n',' ').Replace('\r',' ');
        }
        internal Map Sync(string method,object args)
        {
            int id=Request(method,args);
            var timer=Stopwatch.StartNew();
            while(timer.ElapsedMilliseconds<30000) {
                var msg=Read(200);
                if(msg==null || !msg.ContainsKey("id")) continue;
                if(msg.ContainsKey("method")) throw new InvalidOperationException("unexpected_server_request");
                if(Equals(msg["id"],id)) return Result(msg,method);
                throw new InvalidOperationException("unexpected_response");
            }
            throw new TimeoutException("timeout "+method);
        }
        public void Dispose()
        {
            try { input.Close(); } catch(IOException) {}
            if(!process.WaitForExit(2500)) { process.Kill(); process.WaitForExit(); }
            process.Dispose();
        }
    }
}
