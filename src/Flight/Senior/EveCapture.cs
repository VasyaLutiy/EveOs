using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // A short lived client of the local, capture-only MCP. No generic tool forwarding.
    sealed class EveCapture : IDisposable
    {
        readonly Process child;
        readonly StreamWriter input;
        int sequence;
        EveCapture()
        {
            var start=new ProcessStartInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "EveOS.Observe.exe"),"--observe-window") {
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
                RedirectStandardOutput=true,StandardOutputEncoding=new UTF8Encoding(false)
            };
            child=Process.Start(start);
            input=new StreamWriter(child.StandardInput.BaseStream,new UTF8Encoding(false)) {AutoFlush=true,NewLine="\n"};
        }
        Map Request(string method,object args,CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            input.WriteLine(Json.Encode(new {jsonrpc="2.0",id=++sequence,method,@params=args}));
            var task=child.StandardOutput.ReadLineAsync();
            if(!task.Wait(8000,stop)) throw new TimeoutException("capture_timeout");
            var reply=Json.Parse(task.Result).AsMap();
            PilotProgram.Verify(Equals(reply.Get("jsonrpc"),"2.0") && Equals(reply.Get("id"),sequence) &&
                !reply.ContainsKey("error"),"invalid_mcp_response");
            return reply.Get("result").AsMap();
        }
        internal static void CheckTools(object[] tools)
        {
            var names=tools.Select(x=>x.AsMap().Str("name")).OrderBy(x=>x,StringComparer.Ordinal);
            PilotProgram.Verify(names.SequenceEqual(new[]{"get_cursor","get_window","screenshot"}),"capture_tools_mismatch");
        }
        Map Call(bool shot,CancellationToken stop,out object[] blocks)
        {
            var result=Request("tools/call",new {name=shot?"screenshot":"get_window",
                arguments=shot?new Map{{"format","jpeg"}}:new Map()},stop);
            PilotProgram.Verify(Equals(result.Get("isError"),false),"capture_refused");
            blocks=result.Items("content",2);
            PilotProgram.Verify(blocks.Length==(shot?2:1) && Equals(blocks[0].AsMap().Get("type"),"text"),"capture_blocks");
            var meta=Json.Parse((string)blocks[0].AsMap()["text"]).AsMap();
            PilotProgram.Verify(Equals(meta.Get("mode"),"capture"),"wrong_capture_mode");
            return meta;
        }
        internal static string Describe(Map w)
        {
            if(!Equals(w.Get("found"),true)) return "Окно EVE не найдено.";
            if(Equals(w.Get("ambiguous"),true)) return "Несколько окон EVE. Выбери нужный клиент.";
            if(!Equals(w.Get("minimized"),false)) return "EVE свёрнута.";
            string size=w.Num("width",1,65535)+"×"+w.Num("height",1,65535);
            return "Окно EVE "+size+(Equals(w.Get("active"),true)?" активно.":" в фоне.");
        }
        internal static bool Identified(Map w)
        {
            return Equals(w.Get("found"),true) && w.Get("pid") is int && (int)w["pid"]>0 &&
                w.Get("active") is bool && w.Get("minimized") is bool && !Equals(w.Get("ambiguous"),true);
        }
        internal static bool Observable(Map w) { return Identified(w) && Equals(w["minimized"],false); }
        internal static string Read(bool observe,CancellationToken stop,out string jpeg,bool wait=false)
        {
            int pid;
            return Read(observe,stop,out jpeg,out pid,wait);
        }
        internal static string Read(bool observe,CancellationToken stop,out string jpeg,out int pid,bool wait=false)
        {
            jpeg=null;pid=0;
            using(var client=new EveCapture()) {
                var hello=client.Request("initialize",new {protocolVersion="2025-06-18",capabilities=new {},
                    clientInfo=new {name="eveos_senior",version="0.6.0"}},stop);
                var info=hello["serverInfo"].AsMap();
                PilotProgram.Verify(info.Str("name")=="EveOS" && info.Str("version")=="0.1.1","capture_server_mismatch");
                client.input.WriteLine(Json.Encode(new {jsonrpc="2.0",method="notifications/initialized"}));
                CheckTools(client.Request("tools/list",new {},stop).Items("tools",4));
                object[] blocks;
                var meta=client.Call(false,stop,out blocks);
                var w=meta["window"].AsMap();
                if(observe && wait && Identified(w) && !Observable(w)) {
                    Console.WriteLine("Ожидаю развёрнутое окно EVE до 30 секунд. Фокус не меняю.");
                    var time=Stopwatch.StartNew();
                    while(!Observable(w) && time.ElapsedMilliseconds<30000) {
                        if(stop.WaitHandle.WaitOne(500)) stop.ThrowIfCancellationRequested();
                        var current=client.Call(false,stop,out blocks);
                        var next=current["window"].AsMap();
                        PilotProgram.Verify(Equals(next.Get("pid"),w["pid"]) && Equals(current.Get("sessionId"),meta["sessionId"]),"client_changed");
                        w=next;
                    }
                }
                string report="MCP EveOS · только чтение. "+Describe(w);
                // Identity permits a later guarded focus_game request, never a click.
                if(Identified(w)) pid=w.Num("pid",1,int.MaxValue);
                if(!observe || !Observable(w)) return report;
                var frame=client.Call(true,stop,out blocks);
                var image=blocks[1].AsMap();
                PilotProgram.Verify(frame.Str("sessionId")==meta.Str("sessionId") && frame.Num("frameId",1,int.MaxValue)>0 &&
                    Equals(frame.Get("inputEvents"),0) && Equals(frame.Get("status"),"observed") &&
                    Equals(frame.Get("clientWidth"),w["width"]) && Equals(frame.Get("clientHeight"),w["height"]) &&
                    Equals(image.Get("type"),"image") && Equals(image.Get("mimeType"),"image/jpeg"),"untrusted_frame");
                var after=client.Call(false,stop,out blocks)["window"].AsMap();
                PilotProgram.Verify(Observable(after) && new[]{"pid","x","y","width","height","dpi"}.All(k=>Equals(w[k],after[k])),
                    "window_changed");
                jpeg=(string)image["data"];
                PilotProgram.Verify(!String.IsNullOrEmpty(jpeg) && jpeg.StartsWith("/9j/",StringComparison.Ordinal),"bad_jpeg");
                return report;
            }
        }
        public void Dispose()
        {
            try { input.Close(); } catch(IOException) {}
            if(!child.WaitForExit(1200)) {child.Kill();child.WaitForExit();}
            child.Dispose();
        }
    }
}
