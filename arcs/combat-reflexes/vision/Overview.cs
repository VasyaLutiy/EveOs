using System;
using System.Drawing;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
partial class Overview {
    class Glyph { public int digit; public double[] pixels; }
    static List<Glyph> bank=new List<Glyph>();
    static int[] meters={71,64,58,49},km={66,60},speed={415,409,402,393};
    // Standalone builds read from the bitmap. Rows.cs supplies a buffer only during ScanRows.
    static byte[] buffer=null;
    static int Level(int x,int y){
        return buffer==null?source.GetPixel(x+dx,y+dy).G:buffer[((y+dy)*515+x+dx)*4+1];
    }
    static Bitmap source;static bool debug;static string name;
    static int dx,dy;
    static void Select(Bitmap b,int row){
        source=b; dx=b.Width==740?220:b.Width==510?-5:0;
        dy=(b.Width==740?327:b.Width==515?40:37)+row*19;
    }
    static double[] Patch(int x,int shift){
        double[] a=new double[65]; double sum=0,sq=0;
        for(int k=0;k<a.Length;k++){
            double v=Level(x+k%5,k/5-6+shift);
            a[k]=v;sum+=v;sq+=v*v;
        }
        double norm=Math.Sqrt(Math.Max(1,sq-sum*sum/a.Length));
        for(int k=0;k<a.Length;k++)a[k]=(a[k]-sum/a.Length)/norm;
        return a;
    }
    static int Digit(int x){
        double best=-1;int digit=-1;var scores=new double[10];
        for(int j=-2;j<=2;j++){
            var a=Patch(x,j);
            foreach(var g in bank){
                double score=0;
                for(int k=0;k<a.Length;k++)score+=a[k]*g.pixels[k];
                scores[g.digit]=Math.Max(scores[g.digit],score);if(score>best){best=score;digit=g.digit;}
            }
        }
        Array.Sort(scores);if(scores[9]-scores[8]<0.035 && debug)Console.WriteLine("{0} x{1} {2} score={3:F3} margin={4:F3}",name,x,digit,best,scores[9]-scores[8]);return best<0.72 || scores[9]-scores[8]<0.025?-1:digit;
    }
    static int Peak(int x,int w){
        int m=0;
        for(int i=x;i<x+w;i++)for(int j=-5;j<=5;j++)m=Math.Max(m,Level(i,j));
        return m;
    }
    static void Train(int[] slots,int n){
        int i=0;
        do{bank.Add(new Glyph{digit=n%10,pixels=Patch(slots[i++],0)});n/=10;}while(n>0);
    }
    static int? Read(int[] slots,int count){
        int value=0;
        for(int i=count-1;i>=0;i--){
            int d=Digit(slots[i]);if(d<0)return null;
            value=value*10+d;
        }
        return value;
    }
    static int? Distance(){
        if(Peak(77,4)>100)return Read(km,2)*1000;
        if(Peak(83,7)<100)return null;
        return Read(meters,4);
    }
    static int? Velocity(){
        int count=Peak(393,3)>100?4:Peak(402,2)>100?3:Peak(409,4)>100?2:1;
        int mark=Peak(new[]{0,410,404,397,388}[count],3); if(mark>=62 && mark<=100)return null; int sign=mark>100?-1:1;
        return sign*Read(speed,count);
    }
    static void LoadBank(){
        if(bank.Count==0){
            foreach(var a in File.ReadAllLines("vision/labels.csv").Take(15).Select(l=>l.Split(',')))
            using(var b=new Bitmap(a[0]))for(int i=0;i<2;i++){
                Select(b,i);int d=int.Parse(a[1+i*2]);
                if(d>=10000)Train(km,d/1000);else Train(meters,d);
                Train(speed,Math.Abs(int.Parse(a[2+i*2])));
            }
        }
    }
    internal static string ReadPanel(Bitmap panel){
        LoadBank();
        var rows=new List<string>();
        for(int i=0;i<2;i++){Select(panel,i);rows.Add(Distance()+"/"+Velocity());}
        return string.Join(" ",rows);
    }
    static void Main(){
        var data=File.ReadAllLines("vision/labels.csv").Select(l=>l.Split(',')).ToArray();
        var times=new List<double>();
        using(var o=new StreamWriter("vision/results.csv")){
            o.WriteLine("file,row,distance,expected_m,radial,expected_mps");
            foreach(var test in data){
                bank.Clear();
                foreach(var a in data.Take(15).Where(a=>a!=test))
                using(var b=new Bitmap(a[0]))for(int i=0;i<2;i++){
                    Select(b,i);int d=int.Parse(a[1+i*2]);
                    if(d>=10000)Train(km,d/1000);else Train(meters,d);
                    Train(speed,Math.Abs(int.Parse(a[2+i*2])));
                }
                using(var b=new Bitmap(test[0])){
                    for(int rep=-1;rep<10;rep++){
                        var t=Stopwatch.StartNew();
                        for(int i=0;i<2;i++){
                            debug=rep<0;name=test[0];Select(b,i);var d=Distance();var v=Velocity();
                            if(rep<0)o.WriteLine("{0},{1},{2},{3},{4},{5}",test[0],i,d,test[1+i*2],v,test[2+i*2]);
                        }
                        if(rep>=0)times.Add(t.Elapsed.TotalMilliseconds);
                    }
                }
            }
        }
        times.Sort();Console.WriteLine("ms p50={0:F3} p95={1:F3}",times[95],times[180]);
    }
}
