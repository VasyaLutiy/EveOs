using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Drawing.Imaging;
class Match {
 static byte[] px=new byte[644*545*4];
 static void Load(int n){
  using(var b=new Bitmap("ov-"+n.ToString("D3")+".png")){
   var bits=b.LockBits(new Rectangle(0,0,644,545),ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
   try{Marshal.Copy(bits.Scan0,px,0,px.Length);}finally{b.UnlockBits(bits);}
  }
 }
 static double[] Sig(int r,int x,int w){
  int y=109+r*24;
  double[] a=new double[14*w];double ss=0;
  for(int k=0;k<a.Length;k++){
   int j=(y-7+k/w)*644;
   double v=Math.Max(0,px[4*(j+x+k%w)+1]-px[4*(j+x-3)+1]-15);
   a[k]=v;ss+=v*v;
  }
  if(ss<200000)return null;
  ss=Math.Sqrt(ss);
  for(int k=0;k<a.Length;k++)a[k]/=ss;
  return a;
 }
 static double Score(double[] a,double[] b){
  if(a==null||b==null)return 0;
  double s=0;for(int i=0;i<a.Length;i++)s+=a[i]*b[i];return s;
 }
 static void Main(){
  string[] names={"Skylark/Capsule","Antares Graffia/Venture","QTKJoker/Pioneer","Dostaevski/Tengu","Ind-Marcos/Heron","Yin Wen/Ibis","ChelMon Star/Praxis","Rig or arden/Amarr Shuttle","Sophia May/Charon","Law1127/Garmur","Yin Wen/Occator"};
  var a=new double[names.Length][];var b=new double[names.Length][];
  for(int i=0;i<names.Length;i++){
   Load(i<9?0:150);int r=i<9?i:i-7;
   a[i]=Sig(r,129,99);b[i]=Sig(r,241,100);
  }
  using(var log=new StreamWriter("matches.csv")){
   log.WriteLine("slot,track,row,score");
   for(int n=0;n<300;n++){
    Load(n);
    for(int r=0;r<17;r++){
     var u=Sig(r,129,99);var v=Sig(r,241,100);
     if(u==null||v==null)continue;
     var scores=Enumerable.Range(0,names.Length).Select(i=>Math.Min(Score(a[i],u),Score(b[i],v))).ToArray();
     double best=scores.Max();
     if(best>=0.83 && scores.Count(x=>x>best-0.1)==1)log.WriteLine("{0},{1},{2},{3:F3}",n,names[Array.IndexOf(scores,best)],r+1,best);
    }
   }
  }
 }
}
