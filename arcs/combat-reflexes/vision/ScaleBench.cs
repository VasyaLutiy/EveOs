using System;
using System.Drawing;
using System.Diagnostics;
using System.IO;
namespace EveOS {
class ScaleBench {
    static Rectangle box=new Rectangle(1400,440,515,105);
    static void Main(){
        System.Threading.Thread.CurrentThread.CurrentCulture=System.Globalization.CultureInfo.InvariantCulture;
        using(var b=new Bitmap(2400,1261,System.Drawing.Imaging.PixelFormat.Format32bppRgb))
        using(var scene=new Bitmap("bin/dscan-field/18-full.jpg"))
        using(var panel=new Bitmap("arcs/combat-reflexes/exam/524.jpg"))
        using(var log=new StreamWriter("arcs/combat-reflexes/vision/scale.csv")){
            using(var g=Graphics.FromImage(b)){
                g.ScaleTransform(2400f/1920,1261f/1008);
                g.DrawImage(scene,new Rectangle(0,0,1920,1008),0,0,1920,1008,GraphicsUnit.Pixel);
                g.DrawImage(panel,box,0,0,515,105,GraphicsUnit.Pixel);
            }
            log.WriteLine("trial,full_ms,region_ms,different_pixels,max_channel_delta");
            for(int i=-2;i<30;i++){
                var frames=new Bitmap[2];var ms=new double[2];
                for(int j=0;j<2;j++){
                    int k=(i+j)&1;
                    var clock=Stopwatch.StartNew();
                    frames[k]=k==0?EveWindow.ScaleClient(b,1920,1008):EveWindow.ScaleRegion(b,1920,1008,box,false);
                    ms[k]=clock.Elapsed.TotalMilliseconds;
                }
                using(var full=frames[0])using(var part=frames[1]){
                    int diff=0,max=0;
                    for(int y=0;y<box.Height;y++)for(int x=0;x<box.Width;x++){
                        Color a=full.GetPixel(x+box.X,y+box.Y),c=part.GetPixel(x,y);
                        if(a!=c)diff++;
                        max=Math.Max(max,Math.Max(Math.Abs(a.R-c.R),Math.Max(Math.Abs(a.G-c.G),Math.Abs(a.B-c.B))));
                    }
                    if(i==0)using(var cut=full.Clone(box,System.Drawing.Imaging.PixelFormat.Format32bppRgb)){
                        Directory.SetCurrentDirectory("arcs/combat-reflexes");
                        Console.WriteLine("original "+Overview.ReadPanel(panel)+" full "+Overview.ReadPanel(cut)+" region "+Overview.ReadPanel(part));
                    }
                    if(i>=0)log.WriteLine("{0},{1:F3},{2:F3},{3},{4}",i,ms[0],ms[1],diff,max);
                }
            }
        }
    }
}
}
