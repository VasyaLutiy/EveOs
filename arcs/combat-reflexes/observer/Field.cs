#if TRIO_FIELD
using System;
using System.Drawing;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Globalization;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace EveOS {
sealed partial class Server {
#if PAIR_FIELD
    const int Hz=10;
    const string Tool="observe_pair";
#else
    const int Hz=5;
    const string Tool="observe_trio";
#endif
#if CALIBRATE_LAYOUT
    const int FieldSeconds=2;
#elif TARGETS_RUN
    const int FieldSeconds=60;
#else
    const int FieldSeconds=15;
#endif
    bool replay,used;
    static int FieldMain(string[] args){
        if(args.Length!=1 || (args[0]!="--replay" && args[0]!="--field"))return 2;
        Thread.CurrentThread.CurrentCulture=CultureInfo.InvariantCulture;
        Directory.SetCurrentDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"../arcs/combat-reflexes"));
        var s=new Server("capture",0);
        s.replay=args[0]=="--replay";
        s.Run();return 0;
    }
    internal static int StartField(string[] args){return FieldMain(args);}
    void FieldRequest(string method,object id,Map p){
        if(method=="tools/list"){
            Reply(id,new {tools=new[]{new {name=Tool,description="One passive sample series, "+Hz+" Hz. No input.",inputSchema=new {type="object",properties=new {},additionalProperties=false}}}});
            return;
        }
        if(p.Str("name")!=Tool || used || (p.ContainsKey("arguments") && p.Get("arguments").AsMap().Count!=0)){
            Error(id,-32602,"Only one observation call without arguments");return;
        }
        used=true;
        try{
            string summary=MeasureField();
            Reply(id,new {content=new[]{new {type="text",text=summary}}});
        }catch(Exception e){Error(id,-32000,e.GetBaseException().Message);}
    }
    string MeasureField(){
        Trio.Setup();
        using(var warm=Trio.Make(524,true))Trio.Sample(warm);
        var window=(EveWindow)session.ScanDevice;
        string dir="observer/"+(replay?"replay-":"field-")+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
        Directory.CreateDirectory(dir);
        int period=1000/Hz,count=replay?Hz:FieldSeconds*Hz,ok=0,late=0,skip=0;
        using(var fixture=replay?Trio.Make(529,true):null)
        using(var log=new StreamWriter(dir+"/samples.csv")){
            log.WriteLine("slot,utc,start_ms,capture_ms,analysis_ms,latency_ms,hud_ms,ov_ms,drone_ms,shield,targets,drone");
            if(!replay)window.Enter();
            try{
                if(!replay){
                    window.BeginFrame();window.Check();
                    if(window.Width!=1920 || window.Height!=1008 || window.Dpi!=120)throw new InvalidOperationException("unexpected_geometry");
                }
                var clock=Stopwatch.StartNew();
                Bitmap first=null,dronePanel=null;
                try{
                    for(int k=0;k<count;k++){
                        while(clock.Elapsed.TotalMilliseconds<period*k)Thread.Sleep(1);
                        if(stopped)throw new OperationCanceledException();
                        if(!replay)window.Check();
                        double a=clock.Elapsed.TotalMilliseconds;
                        if(a>=period*(k+1)){skip++;continue;}
                        string utc=DateTime.UtcNow.ToString("o");
                        using(var frame=replay?(Bitmap)fixture.Clone():window.FieldFrame()){
                            double b=clock.Elapsed.TotalMilliseconds;
                            if(frame.Width!=2400 || frame.Height!=1261)throw new InvalidOperationException("unexpected_render_size");
                            string data=Trio.Sample(frame);
                            if(!replay)window.Check();
#if TARGETS_RUN
                            using(var overview=frame.Clone(new Rectangle(1750,180,644,545),System.Drawing.Imaging.PixelFormat.Format32bppRgb)){
                                overview.Save(dir+"/ov-"+k.ToString("D3")+".png",System.Drawing.Imaging.ImageFormat.Png);
                            }
                            if(!replay)window.Check();
#endif
                            double c=clock.Elapsed.TotalMilliseconds;
                            log.WriteLine("{0},{1},{2:F3},{3:F3},{4:F3},{5:F3},{6}",k,utc,a,b-a,c-b,c-k*period,data);
                            if(c<=period*(k+1))ok++;else late++;
                            if(first==null){
#if !PAIR_FIELD
                                dronePanel=EveWindow.ScaleRegion(frame,1920,1008,Trio.DroneBox,false);
#endif
                                first=frame.Clone(new Rectangle(1750,250,644,475),System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                            }
                        }
                    }
                    if(dronePanel!=null)dronePanel.Save(dir+"/drones.png",System.Drawing.Imaging.ImageFormat.Png);
                    if(first!=null)first.Save(dir+"/overview.png",System.Drawing.Imaging.ImageFormat.Png);
                }finally{if(dronePanel!=null)dronePanel.Dispose();if(first!=null)first.Dispose();}
            }finally{if(!replay)window.Leave();}
        }
        return Json.Encode(new {dir,replay,hz=Hz,ok,late,skip});
    }
}
class FieldEntry {static int Main(string[] args){return Server.StartField(args);}}
}
#endif
