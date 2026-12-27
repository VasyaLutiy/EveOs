using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // The observer without the game: made-up pictures and a made-up client.
    static class ChaseWatchTests
    {
        static void Verify(bool ok,string what){if(!ok)throw new InvalidOperationException(what);}
        static void Pass(string name){Console.WriteLine("PASS chase watch: "+name);}
        static byte[] Blank(Size size){
            using(var b=new Bitmap(size.Width,size.Height,PixelFormat.Format32bppRgb))using(var m=new MemoryStream()){
                b.Save(m,ImageFormat.Png);
                return m.ToArray();
            }
        }
        static readonly byte[][] pictures={Blank(HugePanelReader.CardArea.Size),Blank(ChaseSight.PanelArea.Size),Blank(HugePanelReader.ShipArea.Size)};

        // Answers like EveOS.Capture.exe. States are taken one per get_window.
        sealed class Client : CaptureLink
        {
            internal readonly Queue<object> States=new Queue<object>();
            internal readonly List<string> Asked=new List<string>();
            internal Func<int,string> Refuse=n=>null;
            internal int Shots,Closed;
            internal Client():base("none"){}
            internal override void Open(){}
            internal override void Close(){Closed++;}
            internal static object Window(bool active=true,bool minimized=false,int width=1920){
                return new {window=new {found=true,active,minimized,width,height=1008,dpi=120}};
            }
            internal override object[] Call(string tool,object args){
                lock(Asked)Asked.Add(tool);
                object facts=tool=="get_window"?States.Count>0?States.Dequeue():Window():
                    new {clientWidth=1920,clientHeight=1008,dpi=120,sampledUtc=DateTime.UtcNow.ToString("O"),x=1,y=2};
                var reply=new List<object>{Json.Parse(Json.Encode(facts))};
                if(tool=="screenshot"){
                    string no=Refuse(++Shots);
                    if(no!=null)throw new Refused(no);
                    reply.AddRange(pictures.Select(p=>(object)new Map{{"data",Convert.ToBase64String(p)}}));
                }
                return reply.ToArray();
            }
        }
        sealed class Fast : ChaseFrames
        {
            readonly int count;
            readonly Func<int,byte[][]> make;
            int n;
            internal long DoneMs;
            readonly Stopwatch clock=Stopwatch.StartNew();
            internal Fast(int frames,Func<int,byte[][]> pick=null){count=frames;make=pick??(i=>pictures);}
            internal override ChaseFrame Next(){
                if(n==count){Ended=true;DoneMs=clock.ElapsedMilliseconds;return null;}
                n++;
                return new ChaseFrame{N=n,At=n*250L+7,Utc=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc).AddMilliseconds(n*250),Png=make(n),
                    Cursor="{\"sampledUtc\":\"2026-01-01T00:00:0"+n%10+"Z\"}"};
            }
        }
        static Map[] Lines(string folder){
            return File.ReadLines(Path.Combine(folder,"decisions.jsonl")).Select(l=>Json.Parse(l).AsMap()).ToArray();
        }
        static string[] Events(string folder,string type,string field){
            return Lines(folder).Where(l=>(string)l["type"]==type).Select(l=>Convert.ToString(l[field])).ToArray();
        }

        static int Main(string[] args){
            string root=Path.Combine(Path.GetTempPath(),"ChaseWatch-"+Guid.NewGuid().ToString("N"));
            int runs=0;
            Func<string> place=()=>Path.Combine(root,(++runs).ToString());
            Func<List<string>,ChaseWatch> watch=said=>new ChaseWatch(ChaseSight.Intent(30)){Say=said.Add};
            try{
                Verify(HugePanelReader.Ready,"local references");
                ChaseWatch.Warm();

                // The disk needs 40 ms per job, 300 frames come without a pause.
                var said1=new List<string>();var w=watch(said1);
                var fast=new Fast(300);
                using(var files=new ChaseWriter(place(),true,()=>Thread.Sleep(40))){
                    string end=w.Run(fast,files,1,false);
                    Verify(end=="recording_end" && w.Frames==300,"frames "+end+w.Frames);
                    Verify(files.Dropped>0 && files.Saved+files.Dropped==300 && files.Trouble==null,"dropped "+files.Dropped+" saved "+files.Saved);
                    // One thread for both would have needed 600 jobs by 40 ms.
                    Verify(fast.DoneMs<300*40,"decisions waited for the disk "+fast.DoneMs);
                    w.Summary(end,files);
                    Verify(said1.Any(s=>s.Contains("пропущено "+files.Dropped)),"dropped files are reported");
                    var kept=Directory.GetFiles(files.Folder,"*-3.png").Length;
                    Verify(kept==files.Saved,"kept "+kept);
                    files.Dispose();
                    var lines=Lines(files.Folder);
                    Verify(lines.Count(l=>(string)l["type"]=="frame")==300 && lines.Count(l=>Equals(l.Get("saved"),true))==files.Saved,"every decision is logged");
                    Verify((string)lines.First()["type"]=="start" && (string)lines.Last()["type"]=="end" && Equals(lines.Last()["framesDropped"],files.Dropped),"first and last line");
                    var read=lines.First(l=>(string)l["type"]=="frame")["read"].AsMap();
                    Verify(read["rows"]==null && read["mode"]==null && read["ownMps"]==null && read["capacitorPct"]==null,"unread stays null");
                    Verify(w.Nothing==300 && w.Why.Values.Sum()==300,"nothing readable "+w.Nothing);
                    // What the replay will read is what the decision was based on.
                    var again=ChaseSight.Recording(files.Folder).ToArray();
                    Verify(again.Length==files.Saved && again.All(e=>e.At==e.N*250L+7),"replay clock");
                    Pass("a slow disk drops "+files.Dropped+" of 300 frames and says so, decisions took "+fast.DoneMs+" ms and lost none");
                }

                var broken=pictures.ToArray();broken[1]=new byte[]{1,2,3};
                w=watch(new List<string>());
                using(var files=new ChaseWriter(place(),true)){
                    Verify(w.Run(new Fast(3,n=>n==2?broken:pictures),files,1,false)=="recording_end" && w.Frames==3 && w.Failed==1,"broken "+w.Failed);
                    files.Dispose();
                    Verify(Lines(files.Folder).Count(l=>l.ContainsKey("error"))==1 && files.Saved==3,"broken picture is kept and named");
                    Pass("a broken picture is logged and the next frame is read");
                }

                // The live crash was no broken picture but an error in the rule.
                w=watch(new List<string>());
                w.Before=f=>{if(f.N==2)throw new IndexOutOfRangeException("made up");};
                using(var files=new ChaseWriter(place(),true)){
                    Verify(w.Run(new Fast(4),files,1,false)=="recording_end" && w.Frames==4 && w.Failed==1,"error in a decision "+w.Failed);
                    files.Dispose();
                    var lines=Lines(files.Folder);
                    var bad=lines.Single(l=>l.ContainsKey("error"));
                    Verify(Equals(bad["n"],2) && ((string)bad["stack"]).Contains("Decide") && Equals(bad["saved"],true),"where it broke "+Json.Encode(bad));
                    Verify(files.Saved==4 && File.Exists(Path.Combine(files.Folder,"0002-3.png")) && ChaseSight.Recording(files.Folder).Count()==4,"the frame is kept once");
                    Verify(lines.Count(l=>(string)l["type"]=="frame" && l.ContainsKey("decision"))==3,"the next frames are decided");
                    Pass("an error on one frame is logged with its place, the frame is saved, the recording goes on");
                }
                // The same between frames, from a capture that answers nonsense.
                var odd=new Client{Refuse=n=>{if(n==2)throw new KeyNotFoundException("made up");return null;}};
                w=watch(new List<string>());
                using(var files=new ChaseWriter(place(),true)){
                    Verify(w.Run(new LiveFrames(odd,null),files,2,true)=="time_limit" && w.Frames>=2 && w.Failed==1,"error in a capture "+w.Failed);
                    files.Dispose();
                    Verify(Events(files.Folder,"capture_error","stack").Length==1,"capture error is logged");
                }

                // Somebody writes to a folder that is gone.
                w=watch(new List<string>());
                using(var files=new ChaseWriter(place(),true)){
                    var source=new Fast(5,n=>{if(n==1)Directory.CreateDirectory(Path.Combine(files.Folder,"0002-2.png"));return pictures;});
                    Verify(w.Run(source,files,1,false)=="recording_end" && files.Trouble!=null && files.Dropped==1 && files.Saved==4,"trouble "+files.Dropped);
                    Verify(!File.Exists(Path.Combine(files.Folder,"0002-1.png")),"no half of a frame");
                    Pass("a failed write costs one frame and is reported");
                }

                var client=new Client();
                foreach(var s in new[]{Client.Window(false),Client.Window(false),Client.Window(false),Client.Window(false,true),
                    new {window=new {found=false}},Client.Window(true,false,2560),Client.Window(true,false,2560)})client.States.Enqueue(s);
                // The third picture is refused, the player has switched away.
                client.Refuse=n=>n==3?"focus_or_geometry_changed":n==5?"cancelled":null;
                var said=new List<string>();w=watch(said);
                var live=new LiveFrames(client,null);
                using(var files=new ChaseWriter(place(),true)){
                    client.Refuse=n=>{
                        if(n==3)client.States.Enqueue(Client.Window(false));
                        return n==3?"focus_or_geometry_changed":n==5?"cancelled":null;
                    };
                    string end=w.Run(live,files,2,true);
                    files.Dispose();
                    Verify(end=="time_limit" && w.Frames>=4,"live "+end+w.Frames);
                    var waits=Events(files.Folder,"wait","reason");
                    Verify(String.Join(",",waits)=="not_active,minimized,client_not_found,geometry 2560x1008 dpi 120,not_active","waits "+String.Join(",",waits));
                    Verify(Events(files.Folder,"watch","n").Length==2 && said.Count(s=>s.Contains("жду"))==5,"each reason once");
                    Verify(client.Asked.Take(7).All(t=>t=="get_window") && client.Asked.All(t=>t=="get_window" || t=="get_cursor" || t=="screenshot"),"only looking");
                    Verify(w.Ages.Count==w.Frames && w.Intervals.Count==w.Frames-2,"no interval across a pause");
                    Pass("inactive, minimised, missing, resized: each reason once, no picture meanwhile, Esc costs one frame");
                }

                foreach(string how in new[]{"stop_file","ctrl_c","waited_too_long","error"}){
                    var c=new Client();
                    w=watch(new List<string>());w.StopFile=Path.Combine(root,"stop");w.PatientMs=300;
                    c.Refuse=n=>{
                        if(n==3 && how=="stop_file")File.WriteAllText(w.StopFile,"");
                        if(n==3 && how=="ctrl_c")w.Stop.Set();
                        if(n==3 && how=="error")throw new InvalidDataException("not_capture_only");
                        return null;
                    };
                    if(how=="waited_too_long")for(int i=0;i<99;i++)c.States.Enqueue(Client.Window(false));
                    using(var files=new ChaseWriter(place(),true)){
                        string end=w.Run(new LiveFrames(c,null),files,60,true);
                        w.Summary(end,files);
                        files.Dispose();
                        File.Delete(w.StopFile);
                        var last=Lines(files.Folder).Last();
                        Verify(end.StartsWith(how) && (string)last["type"]=="end" && (string)last["reason"]==end,how+" "+end);
                        Verify(ChaseSight.Recording(files.Folder).Count()==w.Frames && files.Saved==w.Frames,"all written before "+how);
                    }
                }
                Pass("stop file, Ctrl+C, a long wait and an error all end with a complete log");

                var link=new CaptureLink("none");
                foreach(string tool in new[]{"click","press_key","focus_game","move_cursor"}){
                    bool refused=false;
                    try{link.Call(tool,new {});}catch(InvalidOperationException e){refused=e.Message=="unexpected_tool";}
                    Verify(refused,tool);
                }
                var codes=Regex.Matches(File.ReadAllText(args[0]),"Say\\(p,\"([a-z_]+)\"\\)").Cast<Match>().Select(m=>m.Groups[1].Value)
                    .Concat(new[]{"no_keep_order","order_on_other","keep_target_unknown","outrun","next_cycle"}).Distinct().ToArray();
                Verify(codes.Length>=14 && codes.All(ChaseWords.Knows),"words for "+String.Join(",",codes.Where(c=>!ChaseWords.Knows(c))));
                var outrun=new ChaseRule.Proposal{Act=ChaseRule.Act.Mwd,Reason="outrun"};
                Verify(ChaseWords.Proposal(outrun).StartsWith("MWD") && !ChaseWords.Proposal(outrun,true).Contains("MWD"),"afterburner in words");
                Pass("no tool with input can be asked for, "+codes.Length+" reasons have plain words");
                return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
            finally{if(Directory.Exists(root))Directory.Delete(root,true);}
        }
    }
}
