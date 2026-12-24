using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Diagnostics;
using System.Linq;
using System.Globalization;
using System.IO;
namespace EveOS {
    class ObserverBench {
        const string Dir="arcs/combat-reflexes/bench/";
        static Bitmap Cut(Bitmap b,int x,int y,int w,int h){
            return b.Clone(new Rectangle(x,y,w,h),PixelFormat.Format32bppRgb);
        }
        static double Measure(Action a){
            var sw=Stopwatch.StartNew();a();return sw.Elapsed.TotalMilliseconds;
        }
        static void Main(string[] args){
            CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
            var profile=HudProfile.Load();
            foreach(string mode in args.Skip(1))
            using(var original=new Bitmap("bin/dscan-field/18-full.jpg"))
            using(var frame=Cut(original,0,0,1920,1008))
            using(var drones=new Bitmap(mode=="compact"?"arcs/preflight-calibration/drone-astero-317-20261221/idle.png":mode=="positive"?"DroneReflex-030-Savage-engage.png":Dir+"drones.jpg"))
            using(var overview=new Bitmap(Dir+"../exam/524.jpg")){
                var area=new Rectangle(1920-drones.Width,1008-drones.Height,drones.Width,drones.Height);
                using(var g=Graphics.FromImage(frame)){
                    g.DrawImage(drones, area,0,0,area.Width,area.Height,GraphicsUnit.Pixel);
                    g.DrawImage(overview,new Rectangle(1400,440,515,105),0,0,515,105,GraphicsUnit.Pixel);
                }
                ScanHeader reference;
                using(var panel=Cut(frame,35,744,400,254))
                    reference=ScanText.Read(panel,false,null,true).Reference;
                string hud="",drone="",scan="",ov="";
                using(var log=new StreamWriter(Dir+mode+".csv")){
                    log.WriteLine("iteration,hud,drone,overview,scan,total");
                    for(int i=-2;i<int.Parse(args[0]);i++){
                        var t=Stopwatch.StartNew();
                        double h=Measure(delegate{
                            var r=ShipHud.Read(frame,profile,960+profile.Offset,1008-profile.Bottom,120);
                            hud=r.Matched+" "+r.Shield;
                        });
                        double d=Measure(delegate{
                            using(var p=frame.Clone(area,PixelFormat.Format32bppRgb)){
                                try {var r=DroneReading.Read(p);drone=r.Bay+"/"+r.Space;}
                                catch(InvalidOperationException e){drone=e.Message;}
                            }
                        });
                        double o=Measure(delegate{
                            using(var p=Cut(frame,1400,440,515,105))
                                ov=string.Join(" ",ScanText.Words(p,3,35).Select(w=>w.s));
                        });
                        double s=Measure(delegate{
                            using(var p=Cut(frame,35,744,400,254)){
                                var r=ScanText.Read(p,true,reference);
                                scan=r.Angle360+" "+string.Join(" ",r.Keys);
                            }
                        });
                        double total=t.Elapsed.TotalMilliseconds;
                        if(i==-2)Console.WriteLine(hud+" | "+drone+" | "+scan+" | "+ov);
                        if(!hud.StartsWith("True 100") || scan!="True Omen Navy Issue" || drone!=(mode=="compact"?"6/4":mode=="positive"?"1/4":"drone_count_uncertain"))throw new Exception(hud+" "+scan+" "+drone);
                        if(i>=0)log.WriteLine("{0},{1:F3},{2:F3},{3:F3},{4:F3},{5:F3}",i,h,d,o,s,total);
                    }
                }
            }
        }
    }
}
