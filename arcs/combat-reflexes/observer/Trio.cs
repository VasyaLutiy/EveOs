using System;
using System.IO;
using System.Drawing;
using System.Diagnostics;
using System.Threading;
using System.Globalization;
namespace EveOS {
class Trio {
    internal static readonly Rectangle DroneBox=new Rectangle(1500,566,420,434);
    static HudProfile profile;
    static Rectangle hud, drones=new Rectangle(1500,690,420,310), ov=new Rectangle(1400,440,515,105);
    static int[] ids={524,529,536,541};
    internal static Bitmap Make(int id,bool native){
        var b=new Bitmap(native?2400:1920,native?1261:1008,System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using(var scene=new Bitmap("../../bin/dscan-field/18-full.jpg"))
        using(var panel=new Bitmap("exam/"+id+".jpg"))
        using(var drone=new Bitmap("../preflight-calibration/drone-astero-317-20261221/idle.png"))
        using(var g=Graphics.FromImage(b)){
            g.ScaleTransform(b.Width/1920f,b.Height/1008f);
            g.DrawImage(scene,new Rectangle(0,0,1920,1008),0,0,1920,1008,GraphicsUnit.Pixel);
            g.DrawImage(drone,drones,0,0,420,310,GraphicsUnit.Pixel);
            g.DrawImage(panel,ov,0,0,515,105,GraphicsUnit.Pixel);
        }
        return b;
    }
    static Bitmap Part(Bitmap b,Rectangle r){return EveWindow.ScaleRegion(b,1920,1008,r,false);}
    static double Now(Stopwatch t){return t.Elapsed.TotalMilliseconds;}
    internal static string Sample(Bitmap b){
        var t=Stopwatch.StartNew();
        string h,d,v;
        using(var p=Part(b,hud)){
            var r=ShipHud.Read(p,profile,960+profile.Offset-hud.X,1008-profile.Bottom-hud.Y,120);
            h=r.Matched?r.Shield.ToString():"unknown";
        }
        double a=Now(t);
        #if TRIO_FIELD
        using(var p=Part(b,new Rectangle(1400,200,515,380)))
#if TARGETS_RUN
            v=Overview.Targets(p);
#else
            v=Overview.ScanRows(p);
#endif
#else
        using(var p=Part(b,ov))v=Overview.ReadPanel(p);
#endif
        double c=Now(t);
#if PAIR_FIELD
        d="disabled";
#else
        #if TRIO_FIELD
        using(var p=Part(b,DroneBox)){
#else
        using(var p=Part(b,drones)){
#endif
            try{var r=DroneReading.Read(p);d=r.Bay+"/"+r.Space;}
            catch(InvalidOperationException e){d=e.Message.Replace(',',' ');}
        }
#endif
        return string.Format("{0:F3},{1:F3},{2:F3},{3},{4},{5}",a,c-a,d=="disabled"?0:Now(t)-c,h,v,d);
    }
    static void Run(Bitmap[] frames,bool native,int hz,int seconds,StreamWriter log){
        int period=1000/hz;
        var t=Stopwatch.StartNew();
        for(int k=0;k<seconds*hz;k++){
            double due=k*period;
            while(Now(t)<due)Thread.Sleep(1);
            double start=Now(t);
            if(start>=due+period){
                log.WriteLine("{0},{1},{2},skip,{3:F3},,,,,,,,,",native,hz,k,start-due);
                continue;
            }
            int delay=native?new[]{47,50,63}[k%3]:0;
            if(delay>0)Thread.Sleep(delay);
            double ready=Now(t);
            string result=Sample(frames[k%4]);
            double end=Now(t);
            log.WriteLine("{0},{1},{2},{3},{4:F3},{5},{6:F3},{7:F3},{8:F3},{9}",native,hz,k,end>due+period?"late":"ok",start-due,ids[k%4],ready-start,end-ready,end-due,result);
        }
        log.Flush();
    }
    internal static void Setup(){profile=HudProfile.Load();hud=Server.HudRegion(1920,1008,profile);}
    static void Main(string[] args){
        Thread.CurrentThread.CurrentCulture=CultureInfo.InvariantCulture;
        Directory.SetCurrentDirectory("arcs/combat-reflexes");
        profile=HudProfile.Load();hud=Server.HudRegion(1920,1008,profile);
        int seconds=int.Parse(args[0]);
        using(var log=new StreamWriter("observer/ticks.csv")){
            log.WriteLine("native,hz,slot,status,jitter,id,wait,analysis,latency,hud_ms,ov_ms,drone_ms,shield,targets,drone");
            foreach(bool native in new[]{false,true}){
                var frames=Array.ConvertAll(ids,id=>Make(id,native));
                try{
                    foreach(var b in frames)Console.WriteLine(native+" "+Sample(b));
                    foreach(int hz in new[]{5,10})Run(frames,native,hz,seconds,log);
                }finally{foreach(var b in frames)b.Dispose();}
            }
        }
    }
}
}
