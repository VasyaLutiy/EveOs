using System;
using System.IO;
using System.Drawing;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
class Verify {
 static byte[] buf=new byte[644*545*4];
 // Mean-centred image of the two text regions together, independent of OCR.
 static double[] Label(int row){
  double[] a=new double[160*14];double sum=0;
  for(int i=0;i<a.Length;i++){
   int y=102+(row-1)*24+i/160,x=130+i%160;
   a[i]=buf[(644*y+x)*4+1];sum+=a[i];
  }
  double norm=0;
  for(int i=0;i<a.Length;i++){a[i]-=sum/a.Length;norm+=a[i]*a[i];}
  norm=Math.Sqrt(Math.Max(1,norm));for(int i=0;i<a.Length;i++)a[i]/=norm;
  return a;
 }
 static double Corr(double[] a,double[] b){
  double s=0;for(int i=0;i<a.Length;i++)s+=a[i]*b[i];return s;
 }
 static void Main(){
  CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
  var refs=new Dictionary<int,double[]>();
  var all=File.ReadAllLines("motion.csv").Skip(1).Select(l=>l.Split(',')).GroupBy(r=>int.Parse(r[0]));
  using(var f=new StreamWriter("verification.csv")){
   f.WriteLine("slot,track,reference_corr,best_other,other_corr");
   foreach(var g in all){
    using(var b=new Bitmap("ov-"+g.Key.ToString("D3")+".png")){
     var bits=b.LockBits(new Rectangle(0,0,644,545),ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
     try{Marshal.Copy(bits.Scan0,buf,0,buf.Length);}finally{b.UnlockBits(bits);}
    }
    var now=g.ToDictionary(r=>int.Parse(r[2]),r=>Label(int.Parse(r[1])));
    foreach(var pair in now)if(!refs.ContainsKey(pair.Key))refs.Add(pair.Key,pair.Value);
    foreach(var pair in now){
     int id=pair.Key;
     var top=refs.Where(p=>p.Key!=id).Select(p=>new {id=p.Key,r=Corr(pair.Value,p.Value)}).OrderByDescending(p=>p.r).First();
     f.WriteLine("{0},{1},{2:F5},{3},{4:F5}",g.Key,id,Corr(pair.Value,refs[id]),top.id,top.r);
    }
   }
  }
 }
}
