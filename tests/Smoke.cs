using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

// External client. Starts EveOS in demo mode only. All images stay in memory.
partial class Smoke
{
    // Own hidden test HWND only. No foreground switch, desktop capture or real input.
    sealed class PrintTarget : System.Windows.Forms.Control
    {
        protected override void WndProc(ref System.Windows.Forms.Message m)
        {
            if (m.Msg == 0x0317 || m.Msg == 0x0318)
            {
                using (var g=Graphics.FromHdc(m.WParam))
                {
                    g.FillRectangle(Brushes.Purple,0,0,100,60);
                    g.FillRectangle(Brushes.Lime,25,20,3,5);
                }
                m.Result=new IntPtr(1);
                return;
            }
            base.WndProc(ref m);
        }
    }
    static readonly JavaScriptSerializer json=new JavaScriptSerializer { MaxJsonLength=64000000 };
    static Process p;
    static int seq;
    static string session;
    static int frame;
    static object[] pieces;
    static object[] regions={
        new {name="board", x=640,y=300,width=480,height=320},
        new {name="scanner",x=20,y=780,width=480,height=240}
    };
    static void Verify(bool pass,string test)
    {
        if(!pass) throw new Exception(test);
        Console.WriteLine("PASS  "+test);
    }
    static int Send(string method,object parameters)
    {
        int id=++seq;
        p.StandardInput.WriteLine(json.Serialize(new {jsonrpc="2.0",method=method,id=id,@params=parameters}));
        p.StandardInput.Flush();
        return id;
    }
    static void Notify(string method,object parameters)
    {
        p.StandardInput.WriteLine(json.Serialize(new {jsonrpc="2.0",method=method,@params=parameters}));
        p.StandardInput.Flush();
    }
    static Map Read(int id)
    {
        var line=p.StandardOutput.ReadLineAsync();
        if(!line.Wait(8000) || line.Result==null) throw new Exception("timeout or lost connection");
        var obj=(Map)json.DeserializeObject(line.Result);
        if((int)obj["id"]!=id || obj.ContainsKey("error")) throw new Exception(line.Result.Substring(0,Math.Min(line.Result.Length,200)));
        return (Map)obj["result"];
    }
    static int Start(string name,object args)
    {
        return Send("tools/call", new {name=name,arguments=args});
    }
    static Map Result(int id,bool error)
    {
        var data=Read(id);
        pieces=(object[])data["content"];
        var text=(string)((Map)pieces[0])["text"];
        if((bool)data["isError"]!=error) throw new Exception(text);
        var r=(Map)json.DeserializeObject(text);
        if(r.ContainsKey("frameId")) {frame=(int)r["frameId"];session=(string)r["sessionId"];}
        return r;
    }
    static Map Call(string name,object args,bool error=false) { return Result(Start(name,args),error); }
    static Bitmap Image(int n,string mime)
    {
        var piece=(Map)pieces[n];
        if((string)piece["type"]!="image" || (string)piece["mimeType"]!=mime) throw new Exception("wrong image content type");
        using(var b=new MemoryStream(Convert.FromBase64String((string)piece["data"])))
        using(var raw=new Bitmap(b)) return new Bitmap(raw);
    }
    static Map State()
    {
        return (Map)((Map)Call("get_window",new {})["window"])["simulation"];
    }
    static Map Action(string op,params object[] steps)
    {
        return new Map { {"sessionId",session},{"operationId",op},{"sourceFrameId",frame},{"steps",steps},
            {"regions",regions},{"format","png"} };
    }
    static void Profiles()
    {
        var layout=new EveOS.CaptureProfiles(true);
        var station=layout.Resolve("STATION",new Map(),1920,1111,120);
        Verify(station.Select(r=>r.Bounds).SequenceEqual(new [] {
            new Rectangle(46,463,448,302),new Rectangle(1651,397,269,214),new Rectangle(1289,767,631,344)
        }) && station.Sum(r=>r.Bounds.Width*r.Bounds.Height)==409926,"actual station regions and pixel count");
        foreach(int[] geometry in new[] { new[]{1920,1111,96},new[]{1920,1080,120},new[]{1919,1111,120} })
        {
            bool rejected=false;
            try { layout.Resolve("STATION",new Map(),geometry[0],geometry[1],geometry[2]); }
            catch(ArgumentException e) { rejected=e.Message=="profile_geometry_mismatch"; }
            Verify(rejected,"mismatched profile geometry blocked "+String.Join("/",geometry));
        }
        var all=Call("screenshot",new {profile="FULL"});
        Verify((int)all["pixels"]==1280*1024 && pieces.Length==2,"FULL profile");
        Call("screenshot",new {profile="FULL",regions=regions},true);
        Call("screenshot",new {profile="undefined"},true);
        string[][] expected={
            new[]{"STATION","Locations","Hangars","Local"},
            new[]{"EXPLORATION","Probe Scanner","D-Scan","Local"},
            new[]{"HACKING","Board","D-Scan","Overview"},
            new[]{"COMBAT","Overview","HUD","Selected Item","Local"},
            new[]{"NAVIGATION","Route","Overview","Local"}
        };
        foreach (var names in expected)
        {
            string profile=names[0];
            var miss=Call("screenshot",new {profile=profile},true);
            if(!((string)miss["reason"]).StartsWith("profile_not_calibrated") || pieces.Length!=1)
                throw new Exception("unconfigured profile leaked image");
            var areas=names.Skip(1).Select((key,i)=>new {name=key,x=i*110,y=200,width=100,height=80}).ToArray();
            var configured=Call("screenshot",new {profile=profile,regions=areas});
            Call("screenshot",new {profile=profile,regions=areas.Reverse().ToArray()},true);
            var result=Call("screenshot",new {profile=profile});
            int bytes=pieces.Skip(1).Sum(v=>Convert.FromBase64String((string)((Map)v)["data"]).Length);
            Verify((bool)configured["calibratedThisCall"] && !(bool)result["calibratedThisCall"] &&
                (int)result["pixels"]==8000*areas.Length && (int)result["imageBytes"]==bytes &&
                pieces.Length==names.Length && ((object[])result["regions"]).Select(v=>(string)((Map)v)["name"]).SequenceEqual(names.Skip(1)),
                profile+" calibrate, reject wrong order, recall and count encoded bytes");
        }
    }

    static void MixedDpiChecks()
    {
        var sample=new EveOS.Demo().CursorSample(681,-574,4,-1057,1920,1008,120);
        Verify((int)sample["x"]==677 && (int)sample["y"]==483 && (bool)sample["insideClient"],
            "secondary display above desktop uses physical pixels");
        foreach(var dims in new []{new[]{2400,1261,1920,1008},new[]{2058,1240,1646,992},new[]{800,600,1200,900}})
        using(var raw=new Bitmap(dims[0],dims[1]))
        {
            using(var g=Graphics.FromImage(raw))
            {
                g.Clear(Color.Black);
                g.FillRectangle(Brushes.Red,0,0,12,12);
                g.FillRectangle(Brushes.Blue,raw.Width-12,raw.Height-12,12,12);
                g.FillRectangle(Brushes.Lime,raw.Width/2-6,raw.Height/2-6,12,12);
            }
            using(var mapped=EveOS.EveWindow.ScaleClient(raw,dims[2],dims[3]))
                Verify(mapped.Width==dims[2] && mapped.Height==dims[3] && mapped.GetPixel(0,0).R>240 &&
                    mapped.GetPixel(mapped.Width/2,mapped.Height/2).G>240 &&
                    mapped.GetPixel(mapped.Width-1,mapped.Height-1).B>240,
                    "mixed DPI keeps corners and center "+String.Join("/",dims));
        }
        bool refused=false;
        using(var blank=new Bitmap(40,40))
            try { using (EveOS.EveWindow.ScaleClient(blank,32,32)) {} }
            catch(InvalidOperationException e) {refused=e.Message=="empty_or_failed_capture";}
        Verify(refused,"reject black frame after DPI conversion");
    }

    static void CursorChecks()
    {
        var before=State();
        var result=Call("get_cursor",new {});
        Verify(pieces.Length==1 && !result.ContainsKey("frameId") && (int)result["inputEvents"]==0 &&
            (int)result["x"]==50 && (int)result["y"]==60 && (bool)result["insideClient"] &&
            (int)result["clientWidth"]==1280 && (int)result["clientHeight"]==1024 &&
            !(bool)result["leftPressed"] && !(bool)result["rightPressed"] && !(bool)result["middlePressed"],
            "cursor without screenshot, no events, no prior frame");
        Call("get_cursor",new {x=50,y=30},true);
        Verify(json.Serialize(before)==json.Serialize(State()),"cursor rejects write arguments, state unchanged");
        var demo=new EveOS.Demo();
        var point=demo.CursorSample(-1070,500,-1920,80,1920,1111,120);
        Verify((int)point["x"]==850 && (int)point["y"]==420 && (int)point["dpi"]==120 &&
            (bool)point["insideClient"],"negative desktop origin, 125% DPI, no double scaling");
        foreach(var pt in new[]{new Point(0,0),new Point(1919,1110),new Point(-1,0),new Point(0,-1),
            new Point(1920,0),new Point(0,1111)})
        {
            var obs=demo.CursorSample(pt.X+83,pt.Y+101,83,101,1920,1111,120);
            if((bool)obs["insideClient"]!=new Rectangle(0,0,1920,1111).Contains(pt) ||
               (int)obs["x"]!=pt.X || (int)obs["y"]!=pt.Y) throw new Exception("incorrect client coordinates");
        }
        Verify(true,"six boundary cases, outside positions not clipped");
        for(int bits=0;bits<8;bits++)
        {
            foreach(int key in new[]{1,2,4}) demo.Button(key,(bits & key)!=0);
            var sample=demo.ReadCursor();
            if((bool)sample["leftPressed"]!=((bits&1)!=0) || (bool)sample["rightPressed"]!=((bits&2)!=0) ||
               (bool)sample["middlePressed"]!=((bits&4)!=0)) throw new Exception("wrong button map");
        }
        Verify(true,"all eight simulated button combinations");
    }

    static void Run()
    {
        var init=Read(Send("initialize",new {protocolVersion="2025-11-25",capabilities=new {},clientInfo=new {name="test",version="1"}}));
        Verify((string)init["protocolVersion"]=="2025-11-25","initialize");
        Notify("notifications/initialized",new {});
        var tools=(object[])Read(Send("tools/list",new {}))["tools"];
        Verify(String.Join(",",tools.Select(t => (string)((Map)t)["name"]))==
            "get_window,get_cursor,screenshot,mouse,keyboard,execute_sequence","six tool names in demo");
        var info=Call("get_window",new {});
        var win=(Map)info["window"];
        Verify((string)info["mode"]=="demo" && (int)win["width"]==1280 && (int)win["height"]==1024 && (bool)win["active"],"window bounds in demo");
        Verify(!(bool)Call("get_window",new {demoA="00000",demoB="00000"})["verified"],"invalid visual check fails");
        CursorChecks();
        PointerTests.Run(Verify);
        DiagnosticTests.Run(Verify);
        Profiles();
        MixedDpiChecks();
        Call("screenshot",new {});
        using(var bmp=Image(1,"image/jpeg")) Verify(pieces.Length==2 && bmp.Width==1280 && bmp.Height==1024,"full JPEG via MCP");
        var stale=Action("old",new {kind="keyPress",key="A"});
        var one=Call("screenshot",new {regions=new [] {regions[1]},format="png"});
        using(var bmp=Image(1,"image/png")) Verify(bmp.Width==480 && bmp.Height==240 && pieces.Length==2,"one PNG crop");
        var cursor=Call("get_cursor",new {});
        Verify((int)cursor["x"]==50 && (int)cursor["y"]==60 && (string)cursor["sessionId"]==session,
            "get_cursor still uses the entire client after a crop");
        Verify((string)Call("keyboard",stale,true)["reason"]=="stale_frame","reject earlier frame");
        var args=Action("demo1",new {kind="keyPress",key="V"},new {kind="click",x=850,y=420},
                        new {kind="move",x=500,y=250});
        args["waitAfterMs"]=500;
        var timer=Stopwatch.StartNew();
        var r=Call("execute_sequence",args);
        timer.Stop();
        Verify((int)r["completedSteps"]==3 && (int)r["stepsAndWaitMs"]>=500 && timer.ElapsedMilliseconds>=500 &&
               (int)r["frameId"]==(int)one["frameId"]+1,"V / click / move / 500 ms then capture, cursor did not consume a frame");
        Console.WriteLine("      demo roundtrip {0} ms, steps+wait {1} ms, drawing {2} ms, packing {3} ms",
            timer.ElapsedMilliseconds,r["stepsAndWaitMs"],r["captureMs"],r["encodeAndPackMs"]);
        using(var a=Image(1,"image/png"))
        using(var b=Image(2,"image/png"))
        {
            Verify(pieces.Length==3 && a.Width==480 && a.Height==320 && b.Width==480 && b.Height==240 &&
                a.GetPixel(210,120).ToArgb()==Color.Gold.ToArgb() && b.GetPixel(1,1).ToArgb()==Color.DarkSlateGray.ToArgb(),
                "two ordered PNG crops with expected pixels after input");
        }
        var s=State();
        var moved=Call("get_cursor",new {});
        Verify((int)moved["x"]==500 && (int)moved["y"]==250 && (int)moved["inputEvents"]==0,
            "cursor tracks simulated position without further input");
        Verify((int)s["keys"]==1 && (int)s["clicks"]==1 && (int)s["cursorX"]==500 && (int)s["cursorY"]==250,
            "simulated input effects");
        var replay=Call("execute_sequence",args,true);
        Verify((string)replay["reason"]=="operation_already_seen" && (int)State()["clicks"]==1,"deduplicate operation");
        Call("screenshot",new {regions=regions});
        Call("execute_sequence",Action("bad",new {kind="click",x=22,y=30},new {kind="move",x=1280,y=0}),true);
        Verify((int)State()["clicks"]==1,"invalid final step blocks entire sequence");
        var bad=Action("bad-crop",new {kind="click",x=1,y=1});
        bad["regions"]=new [] {new {name="edge",x=1279,y=12,width=2,height=30}};
        Call("mouse",bad,true);
        Verify((int)State()["clicks"]==1,"invalid crop checked before mouse input");
        Call("mouse",Action("wrong",new {kind="keyPress",key="V"}),true);
        Call("keyboard",Action("down",new {kind="keyDown",key="Ctrl"}),true);
        Verify((int)State()["keys"]==1,"wrong tool kind and unbalanced keyboard hold rejected");
        Call("keyboard",Action("key",new {kind="keyDown",key="Shift"},new {kind="wait",ms=10},
            new {kind="keyUp",key="Shift"},new {kind="combo",keys=new [] {"Ctrl","B"}}));
        s=State();
        Verify((int)s["keys"]==4 && (int)s["heldCount"]==0,"key hold/release and combo");
        Call("mouse",Action("m",new {kind="doubleClick",button="right",x=12,y=22},
            new {kind="scroll",ticks=-2,x=12,y=22},new {kind="mouseDown",x=21,y=44},
            new {kind="mouseUp",x=21,y=44},new {kind="drag",x=10,y=20,toX=33,toY=55,ms=50}));
        s=State();
        Verify((int)s["clicks"]==5 && (int)s["wheel"]==-2 && (int)s["heldCount"]==0 &&
            (int)s["cursorX"]==33 && (int)s["cursorY"]==55,"double right click, scroll, down/up, drag");
        int pending=Start("execute_sequence",Action("cancel",new {kind="keyDown",key="Ctrl"},
            new {kind="mouseDown",x=32,y=23},new {kind="wait",ms=4500},new {kind="mouseUp",x=32,y=23},
            new {kind="keyUp",key="Ctrl"}));
        Thread.Sleep(180);
        Verify((string)Call("screenshot",new {},true)["reason"]=="busy","no concurrent capture or input");
        Notify("notifications/cancelled",new {requestId=pending});
        var interrupted=Result(pending,true);
        Verify((int)interrupted["completedSteps"]==2 && (string)interrupted["status"]=="unconfirmed" &&
            (bool)interrupted["releaseSucceeded"] && (int)State()["heldCount"]==0,"cancel releases held key and mouse");
        Call("screenshot",new {regions=regions});
        int active=Start("keyboard",Action("stop",new {kind="keyPress",key="V",ms=2500}));
        Thread.Sleep(120);
        int stop=Start("execute_sequence",new {stop=true});
        var cancelled=Result(active,true);
        var final=Result(stop,false);
        Verify((bool)cancelled["releaseSucceeded"] && (int)cancelled["inputEvents"]==2 && (string)final["status"]=="stopped",
            "preemptive emergency stop releases key");
        Verify((string)Call("screenshot",new {},true)["reason"]=="stopped","stop latched");
        using(var target=new PrintTarget {Width=100,Height=60,Visible=false})
        {
            try
            {
                using(var image=EveOS.EveWindow.PrintClient(target.Handle,100,60))
                    Verify(image.GetPixel(25,20).ToArgb()==Color.Lime.ToArgb() &&
                        image.GetPixel(0,0).ToArgb()==Color.Purple.ToArgb(),"hidden HWND returns the requested pixels");
            }
            catch(InvalidOperationException ex)
            {
                Verify(ex.Message=="empty_or_failed_capture","hidden HWND unavailable: no blank image returned");
            }
        }
        using(var image=new Bitmap(100,60,System.Drawing.Imaging.PixelFormat.Format32bppRgb))
        {
            Verify(!EveOS.EveWindow.HasPixels(image),"reject black RGB even with nonzero alpha");
            image.SetPixel(99,59,Color.Lime);
            Verify(EveOS.EveWindow.HasPixels(image),"accept non-black content at bottom right");
        }
    }
    static void MouseDemoChecks()
    {
        var init=Read(Send("initialize",new {protocolVersion="2025-11-25",capabilities=new {},clientInfo=new {name="test",version="1"}}));
        Verify((string)((Map)init["serverInfo"])["name"]=="EveOS.MouseDemo","offline mouse server identity");
        Notify("notifications/initialized",new {});
        var tools=(object[])Read(Send("tools/list",new {}))["tools"];
        var click=tools.Cast<Map>().Single(t=>(string)t["name"]=="click");
        var fields=(Map)((Map)click["inputSchema"])["properties"];
        var modifiers=(object[])((Map)fields["modifier"])["enum"];
        var lead=(Map)fields["modifierLeadMs"];
        var tail=(Map)fields["modifierTailMs"];
        Verify((int)lead["minimum"]==20 && (int)lead["default"]==20 && (int)lead["maximum"]==500 &&
            (int)tail["minimum"]==0 && (int)tail["default"]==0 && (int)tail["maximum"]==500,
            "MCP modified click timing schema");
        var info=Call("get_window",new {});
        Verify(((Map)info["window"]).ContainsKey("simulation") && (int)State()["heldCount"]==0,
            "offline simulator required before input");
        Verify(tools.Length==10 && modifiers.Length==1 && (string)modifiers[0]=="Ctrl" &&
            json.Serialize(modifiers)==json.Serialize(info["allowedClickModifiers"]),"offline mouse MCP advertises only Ctrl for click");
        Call("screenshot",new {regions=regions,format="png"});
        using (var a=Image(1,"image/png"))
            Verify(a.GetPixel(24,84).ToArgb()==Color.MidnightBlue.ToArgb(),"offline initial image has no Ctrl marker");
        var args=new {sessionId=session,sourceFrameId=frame,operationId="virtual-ctrl-click",kind="left",
            modifier="Ctrl",modifierLeadMs=120,modifierTailMs=100,x=850,y=430,regions=regions,format="png",waitAfterMs=0};
        var r=Call("click",args);
        Verify(Convert.ToDouble(r["modifierLeadActualMs"])>=120 && Convert.ToDouble(r["modifierTailActualMs"])>=100,
            "MCP returns both actual modifier intervals");
        Verify((string)r["status"]=="captured" && (int)r["keyEvents"]==2 && (int)r["buttonEvents"]==2 &&
            (int)r["inputEvents"]==5 && (int)r["completedClicks"]==1 && (bool)r["releaseSucceeded"],
            "offline Ctrl click returns movement, two key and two button events");
        using (var a=Image(1,"image/png"))
        using (var b=Image(2,"image/png"))
            Verify(pieces.Length==3 && a.GetPixel(24,84).ToArgb()==Color.SpringGreen.ToArgb() &&
                a.GetPixel(210,130).ToArgb()==Color.Aqua.ToArgb() && b.GetPixel(1,1).ToArgb()==Color.DarkSlateGray.ToArgb(),
                "offline Ctrl click draws a marker in the first of two returned images");
        var state=State();
        Verify((bool)state["ctrlClick"] && (int)state["heldCount"]==0 && (int)state["clicks"]==1 &&
            (int)state["keys"]==1 && !(bool)Call("get_keyboard",new {})["anyModifierPressed"] &&
            !(bool)Call("get_cursor",new {})["leftPressed"],"offline Ctrl click releases both devices");
        Verify((string)Call("click",args,true)["reason"]=="operation_already_seen" && (int)State()["clicks"]==1,
            "offline Ctrl click prevents replay");
        Call("screenshot",new {regions=regions});
        Call("click",new {sessionId=session,sourceFrameId=frame,operationId="plain",kind="left",
            x=850,y=430,regions=regions,format="png",waitAfterMs=0});
        using (var a=Image(1,"image/png"))
            Verify(a.GetPixel(24,84).ToArgb()==Color.MidnightBlue.ToArgb() && !(bool)State()["ctrlClick"],
                "offline plain click clears the modifier marker");
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length==1 && args[0]=="--scale-probe") { ScaleProbe(); return 0; }
        if (args.Length==1 && args[0]=="--burst") { PointerTests.BurstChecks(Verify);return 0; }
        if (args.Length==1 && args[0]=="--diagnostics") { DiagnosticTests.Run(Verify);return 0; }
        if (args.Length==1 && args[0]=="--mouse-benchmark")
        {
            PointerTests.Benchmark();
            return 0;
        }
        if (args.Length==1 && args[0]=="--debug-benchmark") return DebugCheck(true);
        if (args.Length!=0) return 2;
        int normal=RunServer("EveOS.exe","--demo",Run);
        return normal==0?DebugCheck(false):normal;
    }
    static int RunServer(string file,string arguments,System.Action checks,string localData=null)
    {
        var options=new ProcessStartInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,file),arguments){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
            StandardOutputEncoding=new UTF8Encoding(false)};
        if (localData!=null) options.EnvironmentVariables["LOCALAPPDATA"]=localData;
        using(p=Process.Start(options))
        {
            try { checks(); }
            catch(Exception ex) { Console.Error.WriteLine("FAIL "+ex.Message); return 1; }
            finally { p.StandardInput.Close(); if(!p.WaitForExit(5000)) p.Kill(); }
            return p.ExitCode;
        }
    }
}
