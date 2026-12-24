#if !CAPTURE_ONLY
#error Offline benchmark only
#endif
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Linq;
namespace EveOS {
class RegionBench {
    static readonly Rectangle Exam=new Rectangle(1400,190,515,105);
    static readonly Rectangle[] Zones={CombatRegions.Panels,CombatRegions.Hud};
    static int[] Diff(Bitmap a,Bitmap b,Rectangle zone){
        int diff=0,max=0;
        var x=a.LockBits(zone,ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
        try{
            var y=b.LockBits(zone,ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
            try{
                var first=new byte[zone.Width*4];var second=new byte[first.Length];
                for(int i=0;i<zone.Height;i++){
                    Marshal.Copy(IntPtr.Add(x.Scan0,i*x.Stride),first,0,first.Length);
                    Marshal.Copy(IntPtr.Add(y.Scan0,i*y.Stride),second,0,second.Length);
                    for(int k=0;k<first.Length;k+=4){
                        int d=0;
                        for(int j=k;j<k+3;j++)d=Math.Max(d,Math.Abs(first[j]-second[j]));
                        if(d>0)diff++;
                        max=Math.Max(max,d);
                    }
                }
            }finally{b.UnlockBits(y);}
        }finally{a.UnlockBits(x);}
        return new[]{diff,max};
    }
    static string Read(Bitmap frame,bool exam){
        if(exam)using(var cut=frame.Clone(Exam,PixelFormat.Format32bppRgb))return Overview.ReadPanel(cut);
        return string.Join(" ",new[]{230,249,268}.Select(y=>CombatNumbers.Radial(frame,y).ToString()).ToArray());
    }
    static Bitmap Compose(Bitmap scene,string file,bool exam){
        var native=new Bitmap(2400,1261,PixelFormat.Format32bppRgb);
        using(var image=new Bitmap(file))
        using(var g=Graphics.FromImage(native)){
            g.ScaleTransform(2400f/1920,1261f/1008);
            g.DrawImage(scene,new Rectangle(0,0,1920,1008),0,0,1920,1008,GraphicsUnit.Pixel);
            Rectangle panel=exam?Exam:new Rectangle(1220,0,700,330);
            g.DrawImage(image,panel,0,0,panel.Width,panel.Height,GraphicsUnit.Pixel);
        }
        return native;
    }
    static void Main(string[] args){
        bool compare=args.Length==1 && args[0]=="--previous";
        bool tight=args.Length==1 && args[0]=="--tight";
        if(tight){
            Zones[0]=new Rectangle(1260,0,660,300);
            Zones[1]=new Rectangle(560,730,800,278);
        }
        System.Threading.Thread.CurrentThread.CurrentCulture=System.Globalization.CultureInfo.InvariantCulture;
        using(var scene=new Bitmap("bin/dscan-field/18-full.jpg")){
            Directory.SetCurrentDirectory("arcs/combat-reflexes");
            var files=new[]{"validator/upholder-first.png","validator/upholder-second.png","validator/upholder-locked.png","validator/upholder-clear.png","exam/524.jpg","exam/529.jpg","exam/536.jpg","exam/541.jpg"};
            var truth=new[]{"515 -1097 113","1010 60 276","-73 648 -612","615 1236 -731","8127/250 5350/-44","8630/243 5152/-184","9363/236 4784/-186","9956/231 4244/-173"};
            CombatNumbers.Warm();
            using(var log=new StreamWriter(compare?"movement/regions-previous.csv":tight?"movement/regions-tight.csv":"movement/regions.csv")){
                log.WriteLine("fixture,trial,first,full_ms,regions_ms,panel_changed,panel_max,hud_changed,hud_max,expected,full_read,regions_read");
                for(int n=0;n<files.Length;n++){
                    bool exam=n>=4;
                    using(var native=Compose(scene,files[n],exam)){
                        for(int rep=-2;rep<6;rep++){
                            var frames=new Bitmap[2];var ms=new double[2];
                            try{
                                for(int j=0;j<2;j++){
                                    int k=(rep+j)&1;
                                    var timer=Stopwatch.StartNew();
                                    frames[k]=k==0?(compare?CombatRegions.Scale(native):EveWindow.ScaleClient(native,1920,1008)):compare?CombatRegions.ScaleCombat(native):tight?CombatRegions.ScaleAreas(native,Zones[0],Zones[1]):CombatRegions.Scale(native);
                                    ms[k]=timer.Elapsed.TotalMilliseconds;
                                }
                                if(rep<0)continue;
                                int[] a=Diff(frames[0],frames[1],compare?new Rectangle(0,0,1920,138):Zones[0]);
                                if(compare){
                                    int[] rows=Diff(frames[0],frames[1],new Rectangle(0,214,1920,66));
                                    a[0]+=rows[0];a[1]=Math.Max(a[1],rows[1]);
                                }
                                int[] b=Diff(frames[0],frames[1],Zones[1]);
                                string left=Read(frames[0],exam),right=Read(frames[1],exam);
                                log.WriteLine("{0},{1},{2},{3:F3},{4:F3},{5},{6},{7},{8},{9},{10},{11}",files[n],rep,rep%2==0?"full":"regions",ms[0],ms[1],a[0],a[1],b[0],b[1],truth[n],left,right);
                                if(rep==0)Console.WriteLine("{0}: expected [{1}] full [{2}] regions [{3}]",files[n],truth[n],left,right);
                            }finally{foreach(var b in frames)if(b!=null)b.Dispose();}
                        }
                    }
                }
            }
        }
    }
}
}
