#if !CAPTURE_ONLY
#error Offline replay only
#endif
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Globalization;

namespace EveOS {
 sealed partial class CombatVision {
    static string Tokens(Bitmap b,int zoom,int bias){
        return String.Join(" ",ScanText.Words(b,zoom,bias).OrderBy(w=>w.x).Select(
            w=>String.Format("{0}@{1:0},{2:0}..{3:0}",w.s,w.x,w.y,w.right)));
    }
    static string Bands(Bitmap b,int x,int y,int w,int h){
        int start=-1;
        string bands="";
        for(int j=y;j<=y+h;j++){
            bool ink=j<y+h && Enumerable.Range(x,w).Count(i=>b.GetPixel(i,j).G>=70)>=2;
            if(ink && start<0)start=j;
            if(!ink && start>=0){bands+=start+".."+(j-1)+" ";start=-1;}
        }
        return bands;
    }
    internal void Diagnose(Bitmap b){
        int left=ItemLeft(b);
        Console.WriteLine("left={0} bands={1}",left,left==0?"?":Bands(b,left+66,23,120,62));
        var read=Read(b);
        if(read==null)Console.WriteLine("Read rejected "+Reason);
        else Console.WriteLine("Read.modeRange="+(read["frame"].AsMap().Get("modeRange")??"null"));
        if(left==0){Console.WriteLine("no panel anchor");return;}
        Console.WriteLine("default name=[{0}] dist=[{1}]",Text(b,left+67,40,125,18),Text(b,left+67,57,60,20,85));
        Console.WriteLine("shift -12 name=[{0}] retry=[{1}] dist={2}",Text(b,left+67,28,125,18),
            Text(b,left+67,28,125,18,45,6),Text(b,left+67,45,60,20,85));
        var scores=Pirates.Select((n,i)=>new {name=n,score=Match(b,left+70,30,PirateLabels.Value[i])})
            .OrderByDescending(v=>v.score).ToArray();
        Console.WriteLine("candidate name={0} score={1:F3} runner-up={2:F3} digits={3}",
            scores.Count(v=>v.score>.88)==1?scores[0].name:"?",scores[0].score,scores[1].score,DigitCheck(b,left+70,54));
        using(var crop=b.Clone(new Rectangle(815,742,290,75),PixelFormat.Format32bppRgb)){
            int range;
            string actual;
            string mode=ReadMovement(crop,null,out range,out actual);
            Console.WriteLine("mode={0} target={1} range={2}",mode,actual,range);
            if(mode!="none")foreach(int bias in new[]{55,70})Console.WriteLine("hud4/{0} {1}",bias,Tokens(crop,4,bias));
            Console.WriteLine("template range="+RangeCheck(crop));
        }
    }
    internal static void VerifyFlight(string[] files){
        string[] ids={"130302Z.jpg","130424Z.jpg","130555Z.jpg","131031Z.jpg"};
        int[] selected={104,105,102,33};
        int[] overview={104,104,107,105,111,118,100,103,104,32,36,36};
        var v=new CombatVision(PveManeuver.Target,"verify",Console.WriteLine);
        int complete=0;
        for(int i=0;i<ids.Length;i++){
            string file=files.Single(f=>Path.GetFileName(f)==ids[i]);
            using(var image=new Bitmap(file))
            using(var b=image.Clone(new Rectangle(Point.Empty,image.Size),PixelFormat.Format32bppRgb)){
                int left=ItemLeft(b),top=ItemNameTop(b,left);
                string name=i<2?"BloodSeeker":"BloodCollector";
                int distance=SelectedDistance(b,left,top);
                if(top!=32 || !v.ItemName(b,left,top,name) || distance!=selected[i]*1000 ||
                    CombatNumbers.Selected(b,left+70,top+22)!=distance)
                    throw new Exception("Selected Item "+ids[i]);
                int[] measured=new int[3];
                for(int j=0;j<3;j++){
                    measured[j]=CombatNumbers.OverviewDistance(b,226+j*19)??0;
                    if(measured[j]!=overview[3*i+j]*1000)throw new Exception("Overview "+ids[i]+" row "+j);
                }
                var data=v.Read(b);
                if(data==null)throw new Exception(v.Reason+" "+ids[i]);
                var group=(PveManeuver)data["group"];
                var frame=data["frame"].AsMap();
                if(group.ItemMatches!=(i!=2) || frame.Str("mode")!=(i<2?"none":"E") ||
                    !Equals(frame.Get("modeRange"),i<2?(int?)null:30000) || (i>=2 && group.MovingOn!=name))
                    throw new Exception("group or HUD "+ids[i]);
                if(group.Complete)complete++;
                Console.WriteLine("PASS {0} item={1}/{2} overview={3} matches={4} gap={5}",ids[i],
                    name,distance,String.Join("/",measured),group.ItemMatches,group.MissingMeasurement??"none");
            }
        }
        Console.WriteLine("PASS item=4/4 overview=12/12 HUD=4/4 complete={0}/4",complete);
    }
    internal static void Benchmark(string[] files){
        WarmAssets();
        long total=0;
        const int repeats=5;
        foreach(string file in files){
            using(var image=new Bitmap(file))
            using(var b=image.Clone(new Rectangle(Point.Empty,image.Size),PixelFormat.Format32bppRgb)){
                var v=new CombatVision(PveManeuver.Target,"cost",s=>{});
                if(v.Read(b)==null)throw new Exception("benchmark rejected "+file);
                var timer=new System.Diagnostics.Stopwatch();
                for(int i=0;i<repeats;i++){
                    // Cold per-mission caches, warm shared assets and OCR.
                    v=new CombatVision(PveManeuver.Target,"cost",s=>{});
                    timer.Start();
                    var result=v.Read(b);
                    timer.Stop();
                    if(result==null)throw new Exception("benchmark rejected "+file);
                }
                Console.WriteLine("{0} Read ms={1:F2}",Path.GetFileName(file),timer.Elapsed.TotalMilliseconds/repeats);
                total+=timer.ElapsedTicks;
            }
        }
        Console.WriteLine("Read mean ms={0:F2} samples={1}",1000.0*total/System.Diagnostics.Stopwatch.Frequency/(files.Length*repeats),files.Length*repeats);
    }
    static string DigitCheck(Bitmap b,int x,int y){
        Func<int,int,int> pix=(dx,dy)=>b.GetPixel(x+dx,y+dy).G;
        var digit=(Func<Func<int,int,int>,int,int>)Delegate.CreateDelegate(typeof(Func<Func<int,int,int>,int,int>),
            typeof(CombatNumbers).GetMethod("Digit",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static));
        // Probe only the observed 2/3-digit layout. This does not certify units or authorize input.
        Func<int,int,bool> ink=(start,width)=>Enumerable.Range(start,width).Any(i=>Enumerable.Range(-5,10).Any(j=>pix(i,j)>75));
        int[] slots;
        if(!ink(13,6) && ink(20,5) && !ink(34,4))slots=new[]{1,7};
        else if(ink(14,5) && !ink(20,5) && ink(26,6))slots=new[]{1,7,14};
        else return "?";
        int[] digits=slots.Select(i=>digit(pix,i)).ToArray();
        return digits.Any(d=>d<0) || digits[0]==0?"?":String.Concat(digits);
    }
    // Original whole-label baseline retained exclusively for historical replay.
    static readonly Lazy<bool[][]> RangeSamples=new Lazy<bool[][]>(()=>{
        using(var orbit=Reference("range-15.jpg"))
        using(var keep=Reference("range-30.jpg"))
            return new[]{Ink(orbit,new Rectangle(118,54,33,13)),Ink(keep,new Rectangle(123,40,33,13))};
    });
    static int RangeCheck(Bitmap crop){
        var pixels=Ink(crop,new Rectangle(Point.Empty,crop.Size));
        int result=0;
        for(int n=0;n<2;n++){
            int best=999,bx=0,by=0;
            var sample=RangeSamples.Value[n];
            for(int x=115;x<210;x++)for(int y=29;y<=61;y++){
                int score=0;
                for(int i=0;i<sample.Length && score<best;i++)
                    if(pixels[(y+i/33)*crop.Width+x+i%33]!=sample[i])score++;
                if(score<best){best=score;bx=x;by=y;}
            }
            Console.WriteLine("template={0} errors={1} xy={2},{3}",n==0?15:30,best,bx,by);
            if(best>2)continue;
            if(result!=0)return 0;
            result=n==0?15000:30000;
        }
        return result;
    }
    internal static void Controls(){
        using(var frame=new Bitmap(1920,1008))
        using(var reference=Reference("upholder-clear.png")){
            using(var g=Graphics.FromImage(frame))g.DrawImage(reference,1920-reference.Width,0,reference.Width,reference.Height);
            int x=ItemLeft(frame);
            int meters=x==0?0:SelectedDistance(frame,x);
            Console.WriteLine("control Upholder left={0} bands={1} baseline={2}",x,Bands(frame,x+66,23,120,62),meters);
            if(meters!=16000)throw new Exception("original Selected Item control failed");
        }
        foreach(string id in new[]{"113953","114034","114332","empty"}){
            using(var crop=new Bitmap(290,75)){
                if(id!="empty"){
                    using(var src=new Bitmap("arcs/architecture-2/a2-07/fixtures/hud-"+id+".jpg"))
                    using(var g=Graphics.FromImage(crop))g.DrawImage(src,50,-2,src.Width,src.Height);
                }
                int range;
                var v=new CombatVision(PveManeuver.Target,"control",Console.WriteLine);
                var mode=v.ReadMovement(crop,null,out range);
                int check=RangeCheck(crop);
                Console.WriteLine("control {0} mode={1} baseline={2} template={3}",id,mode,range,check);
                int expected=id=="empty"?0:id=="114034"?15000:30000;
                if(range!=expected || (check!=0 && check!=expected))throw new Exception("unexpected range "+id);
            }
        }
    }
 }
 static class OcrReplay {
    static void Main(string[] args){
        System.Threading.Thread.CurrentThread.CurrentCulture=CultureInfo.InvariantCulture;
        CombatVision.Controls();
        var files=Directory.GetFiles(args[0],"*Z.jpg").OrderBy(f=>f).ToArray();
        if(files.Length==0)throw new Exception("missing frames");
        if(args.Length>1 && args[1]=="bench"){CombatVision.Benchmark(files);return;}
        if(args.Length>1 && args[1]=="verify"){CombatVision.VerifyFlight(files);return;}
        foreach(string file in files){
            Console.WriteLine(Path.GetFileName(file));
            using(var image=new Bitmap(file))
            using(var b=image.Clone(new Rectangle(Point.Empty,image.Size),PixelFormat.Format32bppRgb)){
                if(b.Width!=1920 || b.Height!=1008)throw new Exception("wrong layout");
                new CombatVision(PveManeuver.Target,"replay",Console.WriteLine).Diagnose(b);
            }
        }
    }
 }
}
