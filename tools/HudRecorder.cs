using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // No Win32 APIs or input path. Only a private stdio connection to the local capture-only MCP.
    internal sealed class HudRecorder
    {
        const int Period=500, X=620, Y=602, Width=640, Height=406;
        static readonly JavaScriptSerializer Json=new JavaScriptSerializer {MaxJsonLength=4000000};
        static readonly Encoding Utf8=new UTF8Encoding(false);
        readonly ManualResetEvent cancel=new ManualResetEvent(false);
        readonly Stopwatch clock=new Stopwatch();
        readonly string id=DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff")+"-"+Guid.NewGuid().ToString("N").Substring(0,8);
        Process server;
        string session,folder;
        int sequence,frames,lastId,missed,inputEvents;
        long first=-1,previous=-1,maxGap,bytes;
        Map window;

        static void Require(bool ok,string reason){
            if(!ok)throw new InvalidDataException(reason);
        }
        Map Rpc(string method,object args){
            bool notify=method=="notifications/initialized";
            var request=new Map{{"method",method},{"jsonrpc","2.0"},{"params",args}};
            if(!notify)request.Add("id",++sequence);
            server.StandardInput.WriteLine(Json.Serialize(request));
            server.StandardInput.Flush();
            if(notify)return null;
            var pending=server.StandardOutput.ReadLineAsync();
            if(!pending.Wait(10000))throw new TimeoutException("mcp_timeout");
            Require(pending.Result!=null,"mcp_disconnected");
            var reply=(Map)Json.DeserializeObject(pending.Result);
            Require(!reply.ContainsKey("error") && (int)reply["id"]==sequence,"mcp_protocol");
            return (Map)reply["result"];
        }
        void Connect(string exe){
            var start=new ProcessStartInfo(exe,"--capture"){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
                RedirectStandardOutput=true,StandardOutputEncoding=Utf8
            };
            server=Process.Start(start);
            Rpc("initialize",new {protocolVersion="2025-06-18",capabilities=new {},clientInfo=new {name="HudRecorder",version="1"}});
            Rpc("notifications/initialized",new {});
            var tools=(object[])Rpc("tools/list",new {})["tools"];
            var names=new HashSet<string>();
            foreach(Map item in tools)names.Add((string)item["name"]);
            Require(tools.Length==3 && names.SetEquals(new[]{"get_window","get_cursor","screenshot"}),"not_capture_only");
        }
        Map Call(string name,object args,out object[] content){
            Require(name=="get_window" || name=="screenshot","unexpected_request");
            var result=Rpc("tools/call",new {name=name,arguments=args});
            content=(object[])result["content"];
            var meta=(Map)Json.DeserializeObject((string)((Map)content[0])["text"]);
            if((bool)result["isError"])
                throw new InvalidDataException(meta.ContainsKey("reason")?(string)meta["reason"]:"mcp_rejected");
            Require((string)meta["mode"]=="capture","not_capture_only");
            if(session==null)session=(string)meta["sessionId"];
            Require(!String.IsNullOrEmpty(session) && session==(string)meta["sessionId"],"session_changed");
            return meta;
        }
        bool Active(){
            object[] blocks;
            var current=(Map)Call("get_window",new {},out blocks)["window"];
            if(!(bool)current["found"] || !(bool)current["active"] || (bool)current["minimized"])return false;
            Require((int)current["width"]==1920 && (int)current["height"]==1008 && (int)current["dpi"]==120,
                    "expected_1920x1008_dpi120");
            if(window==null)window=current;
            foreach(var key in new[]{"pid","x","y","width","height","dpi"})
                Require(Object.Equals(current[key],window[key]),"window_changed");
            return true;
        }
        static void SavePng(string path,byte[] png){
            using(var data=new MemoryStream(png,false))
            using(var image=Image.FromStream(data,false,true))
                Require(image.RawFormat.Guid==ImageFormat.Png.Guid && image.Width==Width && image.Height==Height,"invalid_png");
            // Write the original lossless payload. Never expose a partial file as a finished PNG.
            using(var f=new FileStream(path+".part",FileMode.CreateNew,FileAccess.Write,FileShare.None))
                f.Write(png,0,png.Length);
            File.Move(path+".part",path);
        }
        void Capture(StreamWriter csv,int slot){
            object[] blocks;
            long requested=clock.ElapsedMilliseconds;
            var meta=Call("screenshot",new {format="png",regions=new[]{new {name="Ship",x=X,y=Y,width=Width,height=Height}}},out blocks);
            inputEvents+=(int)meta["inputEvents"];
            Require((string)meta["status"]=="observed" && inputEvents==0,"unexpected_capture");
            Require((int)meta["clientWidth"]==1920 && (int)meta["clientHeight"]==1008 && (int)meta["dpi"]==120,"geometry_changed");
            int frame=(int)meta["frameId"];
            long at=Convert.ToInt64(meta["receivedMonotonicMs"]);
            Require(frame>lastId && at>previous,"stale_frame");
            var regions=(object[])meta["regions"];
            Require(blocks.Length==2 && regions.Length==1,"unexpected_regions");
            var region=(Map)regions[0];
            Require((string)region["name"]=="Ship" && (int)region["x"]==X && (int)region["y"]==Y &&
                (int)region["width"]==Width && (int)region["height"]==Height,"wrong_region");
            var image=(Map)blocks[1];
            Require((string)image["type"]=="image" && (string)image["mimeType"]=="image/png","image_missing");
            var png=Convert.FromBase64String((string)image["data"]);
            Require(png.Length==(int)region["bytes"],"image_size");
            string file=String.Format("{0:D6}-hud.png",frames+1);
            SavePng(Path.Combine(folder,file),png);
            long gap=previous<0?0:at-previous;
            if(first<0)first=at;
            csv.WriteLine(String.Join(",",file,frame,meta["receivedUtc"],at,at-first,gap,slot,slot*Period,requested,
                meta["captureMs"],meta["encodeAndPackMs"],clock.ElapsedMilliseconds-requested,missed,png.Length,0));
            lastId=frame;previous=at;maxGap=Math.Max(maxGap,gap);
            frames++;bytes+=png.Length;
            if(frames==1 || frames%10==0)
                Console.WriteLine("{0,6:F1} s   PNG {1}   gap {2} ms   missed {3}",clock.Elapsed.TotalSeconds,frames,gap,missed);
        }
        string Record(int seconds,string root){
            Console.WriteLine("Switch to EVE within 60 s. Recording stops on focus loss. No game input.");
            var wait=Stopwatch.StartNew();
            while(!Active()){
                if(wait.Elapsed.TotalSeconds>=60)return "activation_timeout";
                if(cancel.WaitOne(250))return "cancelled";
            }
            folder=Path.Combine(root,id);
            Directory.CreateDirectory(folder);
            Console.WriteLine("HUD {0} s, 2 Hz.  {1}",seconds,folder);
            var disk=new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder)));
            using(var csv=new StreamWriter(Path.Combine(folder,"frames.csv"),false,Utf8)){
                csv.AutoFlush=true;
                csv.WriteLine("file,frame_id,utc,received_ms,elapsed_ms,gap_ms,slot,scheduled_ms,request_ms,capture_ms,pack_ms,roundtrip_and_save_ms,missed_total,bytes,input_events");
                int slot=0,limit=seconds*1000;
                clock.Start();
                while(slot*Period<limit){
                    long delay=slot*Period-clock.ElapsedMilliseconds;
                    if(cancel.WaitOne((int)Math.Max(0,delay)))return "cancelled";
                    if(clock.ElapsedMilliseconds>=limit)break;
                    if(!Active())return "focus_lost";
                    if(disk.AvailableFreeSpace<128L*1024*1024)return "low_disk";
                    if(cancel.WaitOne(0))return "cancelled";
                    if(clock.ElapsedMilliseconds>=limit)break;
                    Capture(csv,slot);
                    slot++;
                    // Never send a burst to catch up after a slow capture.
                    int next=Math.Min(limit/Period,(int)((clock.ElapsedMilliseconds+Period-1)/Period));
                    if(next>slot){missed+=next-slot;slot=next;}
                }
                if(cancel.WaitOne((int)Math.Max(0,limit-clock.ElapsedMilliseconds)))return "cancelled";
                missed=limit/Period-frames;
                return frames==0?"no_frames":"duration";
            }
        }
        void Disconnect(){
            if(server==null)return;
            using(server){
                try{server.StandardInput.Close();}catch(IOException){}
                if(!server.WaitForExit(2000)){
                    try{server.Kill();server.WaitForExit(2000);}catch(InvalidOperationException){}
                }
            }
        }
        internal int Run(string exe,string root,int seconds){
            string reason="error";
            ConsoleCancelEventHandler stop=(sender,e)=>{e.Cancel=true;cancel.Set();};
            Console.CancelKeyPress+=stop;
            try{
                Connect(exe);
                if(seconds==0){
                    Console.WriteLine("OK: capture-only MCP. No window queries, frames or input.");
                    return 0;
                }
                reason=Record(seconds,root);
            }catch(Exception ex){
                reason=ex is InvalidDataException || ex is TimeoutException ? ex.Message : ex.GetType().Name;
                Console.Error.WriteLine(ex.Message);
            }finally{
                clock.Stop();
                Console.CancelKeyPress-=stop;
                Disconnect();
            }
            bool normal=reason=="duration" || reason=="cancelled" || reason=="focus_lost";
            Console.WriteLine("Stopped: {0}. PNG {1}, missed {2}, max gap {3} ms.",reason,frames,missed,maxGap);
            if(folder!=null){
                var report=new {
                    id,reason,frames,bytes,missedSlots=missed,maxGapMs=maxGap,
                    elapsedMs=clock.ElapsedMilliseconds,requestedSeconds=seconds,targetFps=1000/Period,
                    source="EveOS MCP --capture",clientWidth=1920,clientHeight=1008,dpi=120,
                    region=new {name="Ship",x=X,y=Y,width=Width,height=Height},
                firstReceivedMs=first,lastReceivedMs=previous,inputEvents
                };
                File.WriteAllText(Path.Combine(folder,"summary.json"),Json.Serialize(report),Utf8);
                Console.WriteLine(folder);
            }
            return normal && frames>0?0:1;
        }
        static int Main(string[] args){
            int seconds=120;
            if(args.Length==1 && args[0]=="--check")seconds=0;
            else if(args.Length>1 || (args.Length==1 && (!Int32.TryParse(args[0],out seconds) || seconds<1 || seconds>3600))){
                Console.Error.WriteLine(@"Usage: .\cmd_runners\observe\Start-HUD-Recorder.cmd [seconds 1..3600 | --check]");
                return 2;
            }
            string exe=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"capture-0.1.1","EveOS.Capture.exe");
            string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"EveOS","Logs","HUD");
            try{return new HudRecorder().Run(exe,root,seconds);}
            catch(Exception ex){Console.Error.WriteLine(ex.Message);return 1;}
        }
    }
}
