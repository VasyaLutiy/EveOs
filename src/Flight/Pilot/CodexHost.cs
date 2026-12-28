#if DIRECT_PILOT
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // The pilot's window through a local Codex server (#133), so that EveOS can
    // write into her thread. It gets the arguments of the plain launch and deals
    // them out: the server holds the tools and their approvals, the window keeps
    // the model, the sandbox and the session. Any trouble before the window opens
    // ends in the plain launch with exactly those arguments.
    sealed class CodexHost : IDisposable
    {
        internal const string Flag="--codex-window",CheckFlag="--codex-window-check";
        // The window reads it, the tools of the pilot get the other one.
        const string WindowToken="EVEOS_WINDOW_TOKEN";
        const int StartMs=20000,Restarts=3;
        // A window that fails sooner never worked.
        const int EarlyMs=8000;

        internal sealed class Plan {
            internal readonly List<string> Server=new List<string>(),Window=new List<string>();
            internal string Root;
            // Only for a resumed session: whose, and with which rights.
            internal string Thread,Sandbox;
        }
        // Null when the arguments are not those of the launcher.
        internal static Plan Deal(string[] args){
            var p=new Plan();
            bool resume=args.Length>0 && args[0]=="resume";
            var window=new List<string>();
            for(int i=resume?1:0;i<args.Length;i++){
                string a=args[i],next=i+1<args.Length?args[i+1]:null;
                if((a=="-c" || a=="--disable" || a=="--enable") && next==null)return null;
                if(a=="-c" && next.StartsWith("mcp_servers.",StringComparison.Ordinal)){p.Server.Add(a);p.Server.Add(next);i++;continue;}
                if(a=="--disable" || a=="--enable" || a=="-c"){
                    p.Server.Add(a);p.Server.Add(next);window.Add(a);window.Add(next);i++;continue;
                }
                // A remote window refuses to resume with words about rights, see Rights.
                if(resume && a=="--sandbox"){
                    if(next==null)return null;
                    p.Sandbox=next;i++;continue;
                }
                if(a=="--cd")p.Root=next;
                window.Add(a);
            }
            if(p.Root==null || !Directory.Exists(p.Root))return null;
            p.Root=Path.GetFullPath(p.Root).TrimEnd('\\');
            if(p.Root.IndexOf('\'')>=0)return null;
            if(resume){
                Guid id;
                if(p.Sandbox==null || !Guid.TryParse(args[args.Length-1],out id))return null;
                p.Thread=args[args.Length-1];
                p.Window.Add("resume");
            }
            p.Window.AddRange(window);
            return p;
        }
        // The rules by which Windows programs split a command line again.
        internal static string Quote(string a){
            if(a.Length>0 && a.IndexOfAny(new[]{' ','\t','"'})<0)return a;
            var t=new StringBuilder("\"");
            int slashes=0;
            foreach(char c in a){
                if(c=='\\'){slashes++;continue;}
                t.Append('\\',c=='"'?2*slashes+1:slashes).Append(c);
                slashes=0;
            }
            return t.Append('\\',2*slashes).Append('"').ToString();
        }
        static string Line(IEnumerable<string> args){return String.Join(" ",args.Select(Quote));}

        readonly string cli;
        readonly Plan plan;
        readonly Job job=new Job();
        readonly string token;
        readonly object gate=new object();
        internal int Port {get;private set;}
        Process server;
        bool closing;
        CodexHost(string codex,Plan p){
            cli=codex;plan=p;
            var key=new byte[32];
            using(var random=RandomNumberGenerator.Create())random.GetBytes(key);
            token=Hex(key);
        }
        static string Hex(byte[] data){return BitConverter.ToString(data).Replace("-","").ToLowerInvariant();}
        static int FreePort(){
            var l=new TcpListener(IPAddress.Loopback,0);
            l.Start();
            try{return ((IPEndPoint)l.LocalEndpoint).Port;}finally{l.Stop();}
        }

        // Null when it listens and knows the token, else why not.
        string Open(int port){
            string hash;
            using(var sha=SHA256.Create())hash=Hex(sha.ComputeHash(Encoding.ASCII.GetBytes(token)));
            var args=new List<string>{"app-server","--listen","ws://127.0.0.1:"+port,"--ws-auth","capability-token","--ws-token-sha256",hash};
            args.AddRange(plan.Server);
            // The plain window takes this folder for granted, a remote one would
            // ask and write the answer into the settings of the operator.
            args.Add("-c");args.Add("projects={'"+plan.Root.ToLowerInvariant()+"'={trust_level='trusted'}}");
            args.Add("-c");args.Add("mcp_servers.eveos_mouse.env_vars=['"+WakeLink.PortName+"','"+WakeLink.TokenName+"']");
            var start=new ProcessStartInfo(cli,Line(args)){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=plan.Root,
                RedirectStandardError=true,RedirectStandardOutput=true,RedirectStandardInput=true};
            start.EnvironmentVariables[WakeLink.PortName]=port.ToString();
            start.EnvironmentVariables[WakeLink.TokenName]=token;
            Process p;
            try{p=Process.Start(start);}
            catch(System.ComponentModel.Win32Exception){return "server_not_started";}
            job.Add(p);
            // Its words may name the account and folders. They are only drained.
            p.ErrorDataReceived+=(s,e)=>{};p.OutputDataReceived+=(s,e)=>{};
            p.BeginErrorReadLine();p.BeginOutputReadLine();
            string why="server_timeout";
            for(var t=Stopwatch.StartNew();t.ElapsedMilliseconds<StartMs;Thread.Sleep(100)){
                if(p.HasExited){why="server_exit_"+p.ExitCode;break;}
                if(!Listens(p.Id,port))continue;
                try{using(new CodexSocket(port,token,3000)){}}
                catch(Exception e){why="server_handshake_"+e.GetType().Name;continue;}
                lock(gate){
                    if(closing){Kill(p);return "closing";}
                    server=p;Port=port;
                }
                return null;
            }
            Kill(p);
            return why;
        }
        // The token goes only to our own server, not to whoever took the port.
        static bool Listens(int pid,int port){
            int size=0;
            GetExtendedTcpTable(IntPtr.Zero,ref size,false,2,3,0);
            var table=Marshal.AllocHGlobal(size+=1024);
            try{
                if(GetExtendedTcpTable(table,ref size,false,2,3,0)!=0)return false;
                int count=Marshal.ReadInt32(table);
                for(int i=0;i<count;i++){
                    int at=4+i*24,p=Marshal.ReadInt32(table,at+8);
                    if(((p&255)<<8|p>>8&255)==port && Marshal.ReadInt32(table,at+20)==pid)return true;
                }
                return false;
            }finally{Marshal.FreeHGlobal(table);}
        }
        [DllImport("iphlpapi.dll")] static extern int GetExtendedTcpTable(IntPtr table,ref int size,bool order,int family,int kind,int reserved);
        static void Kill(Process p){
            try{if(!p.HasExited){p.Kill();p.WaitForExit(3000);}}
            catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
        }
        string OpenAny(){
            string why=null;
            for(int i=0;i<3;i++){why=Open(FreePort());if(why==null)return null;}
            return why;
        }
        // A session resumes with the rights it had. The plain launch narrows them, so
        // this is done before the window opens. Null when the server confirms it.
        string Rights(){
            if(plan.Thread==null)return null;
            try{
                using(var s=new CodexSocket(Port,token,5000)){
                    var now=s.Call("thread/resume",new {threadId=plan.Thread,sandbox=plan.Sandbox,excludeTurns=true},20000);
                    var policy=now.Get("sandbox") as Map;
                    if(policy==null || !Equals(policy.Get("type"),plan.Sandbox=="read-only"?"readOnly":null))return "resume_rights";
                    s.Call("thread/unsubscribe",new {threadId=plan.Thread},5000);
                    return null;
                }
            }catch(CodexSocket.Refused){return "resume_refused";}
        }
        // While the window lives a lost server comes back under its old address,
        // and the window finds it again by itself.
        void Keep(){
            int left=Restarts;
            while(true){
                Process p;
                lock(gate){if(closing)return;p=server;}
                p.WaitForExit();
                lock(gate)if(closing)return;
                WakeLog.Write("server_lost",new Map{{"reason","exit_"+p.ExitCode}});
                if(left--==0){WakeLog.Write("server_given_up");return;}
                string why=Open(Port);
                WakeLog.Write(why==null?"server_back":"server_failed",new Map{{"reason",why}});
                if(why!=null)return;
            }
        }
        int Window(){
            var args=new List<string>();
            int at=plan.Window.Count>0 && plan.Window[0]=="resume"?1:0;
            args.AddRange(plan.Window.Take(at));
            args.AddRange(new[]{"--remote","ws://127.0.0.1:"+Port,"--remote-auth-token-env",WindowToken});
            args.AddRange(plan.Window.Skip(at));
            var start=new ProcessStartInfo(cli,Line(args)){UseShellExecute=false};
            start.EnvironmentVariables[WindowToken]=token;
            return Wait(start);
        }
        static int Wait(ProcessStartInfo start){
            using(var p=Process.Start(start)){p.WaitForExit();return p.ExitCode;}
        }
        public void Dispose(){
            lock(gate){
                if(closing)return;
                closing=true;
                if(server!=null)Kill(server);
            }
            job.Dispose();
        }

        // args: the program of Codex and the arguments of the plain launch.
        internal static int Run(string[] args){
            if(args.Length<1 || !File.Exists(args[0]))return 2;
            var plain=args.Skip(1).ToArray();
            Func<string,int> direct=why=>{
                WakeLog.Write("window_direct",new Map{{"reason",why}});
                Console.WriteLine("Local Codex server unavailable ("+why+"). Plain launch, the pilot works without [EveOS] messages.");
                return Wait(new ProcessStartInfo(args[0],Line(plain)){UseShellExecute=false});
            };
            // Ctrl+C belongs to the window.
            Console.CancelKeyPress+=(s,e)=>e.Cancel=true;
            Plan plan=Deal(plain);
            if(plan==null)return direct("launcher_arguments");
            using(var host=new CodexHost(args[0],plan)){
                // The cross of the console. Windows ends this process right after.
                ConsoleHandler closed=kind=>{if(kind>=2)host.Dispose();return kind<2;};
                SetConsoleCtrlHandler(closed,true);
                try{
                    var clock=Stopwatch.StartNew();
                    string why;
                    try{why=host.OpenAny()??host.Rights();}
                    catch(Exception e){why=e.GetType().Name;}
                    if(why!=null){host.Dispose();return direct(why);}
                    WakeLog.Write("window_open",new Map{{"startMs",clock.ElapsedMilliseconds}});
                    new Thread(host.Keep){IsBackground=true,Name="Codex server"}.Start();
                    clock.Restart();
                    int code=host.Window();
                    WakeLog.Write("window_closed",new Map{{"code",code},{"seconds",clock.ElapsedMilliseconds/1000}});
                    if(code==0 || clock.ElapsedMilliseconds>EarlyMs)return code;
                    host.Dispose();
                    return direct("window_exit_"+code);
                }finally{GC.KeepAlive(closed);}
            }
        }
        // Starts the server, asks what it understood and ends it. No thread, no
        // model and no tool of the pilot.
        internal static int Check(string[] args){
            if(args.Length<1 || !File.Exists(args[0]))return 2;
            var plan=Deal(args.Skip(1).ToArray());
            if(plan==null){Console.Error.WriteLine("Codex window: unexpected launcher arguments.");return 1;}
            using(var host=new CodexHost(args[0],plan)){
                string why=host.OpenAny();
                if(why!=null){Console.Error.WriteLine("Codex window: "+why+". The pilot would start without [EveOS] messages.");return 1;}
                try{using(new CodexSocket(host.Port,"wrong",3000)){}Console.Error.WriteLine("Codex window: the server took a wrong token.");return 1;}
                catch(System.Net.WebSockets.WebSocketException){}
                using(var s=new CodexSocket(host.Port,host.token,5000)){
                    var config=s.Call("config/read",new {cwd=plan.Root,includeLayers=false},10000)["config"].AsMap();
                    var tools=config.Get("mcp_servers") as Map;
                    foreach(string name in plan.Server.Where(x=>x.StartsWith("mcp_servers.",StringComparison.Ordinal)).Select(x=>x.Split('.','=')[1]).Distinct()){
                        var one=tools==null?null:tools.Get(name) as Map;
                        if(one==null || one.Get("command")==null){Console.Error.WriteLine("Codex window: the server does not know "+name+".");return 1;}
                        var allowed=one.Get("tools") as Map;
                        Console.WriteLine("Codex window: "+name+", pre-approved tools "+(allowed==null?0:allowed.Values.OfType<Map>().Count(t=>Equals(t.Get("approval_mode"),"approve"))));
                    }
                }
                Console.WriteLine("Codex window: local server and token OK.");
                return 0;
            }
        }

        delegate bool ConsoleHandler(int kind);
        [DllImport("kernel32.dll")] static extern bool SetConsoleCtrlHandler(ConsoleHandler handler,bool add);

        // Whatever ends this process also ends the server and its tools.
        sealed class Job : IDisposable
        {
            [StructLayout(LayoutKind.Sequential)]
            struct Limits {
                internal long ProcessTime,JobTime;
                internal uint Flags;
                internal UIntPtr MinSet,MaxSet;
                internal uint Active;
                internal UIntPtr Affinity;
                internal uint Priority,Scheduling;
                internal ulong R,W,O,Rb,Wb,Ob;
                internal UIntPtr ProcessMemory,JobMemory,PeakProcess,PeakJob;
            }
            [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr security,string name);
            [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job,int kind,ref Limits limits,int size);
            [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job,IntPtr process);
            [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
            IntPtr handle=CreateJobObject(IntPtr.Zero,null);
            internal Job(){
                var l=new Limits{Flags=0x2000};
                if(handle==IntPtr.Zero || !SetInformationJobObject(handle,9,ref l,Marshal.SizeOf(typeof(Limits))))throw new InvalidOperationException("job_unavailable");
            }
            internal void Add(Process p){
                if(AssignProcessToJobObject(handle,p.Handle))return;
                Kill(p);
                throw new InvalidOperationException("job_unavailable");
            }
            public void Dispose(){if(handle!=IntPtr.Zero)CloseHandle(handle);handle=IntPtr.Zero;}
        }
    }
}
#endif
