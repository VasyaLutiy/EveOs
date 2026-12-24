using System;
using System.Drawing;
using System.IO;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
namespace EveOS {
class Motion {
 const string Root="observer/field-20261222-131951-282/";
 static byte[] px=new byte[644*545*4];
 static Dictionary<char,List<double[]>> bank=new Dictionary<char,List<double[]>>();
 static int Y;
 static void Load(Bitmap b){
  if(b.Width!=644||b.Height!=545)throw new Exception("geometry");
  var a=b.LockBits(new Rectangle(0,0,644,545),ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
  try{Marshal.Copy(a.Scan0,px,0,px.Length);}finally{b.UnlockBits(a);}
 }
 static int G(int x,int y){return px[4*((Y+y)*644+x)+1];}
 static double[] Sig(int x,int w,int bg){
  var a=new double[w*14];double ss=0;
  for(int k=0;k<a.Length;k++){double v=Math.Max(0,G(x+k%w,k/w-7)-G(bg,k/w-7)-12);ss+=v*v;a[k]=v;}
  if(ss<20000)return null;
  ss=Math.Sqrt(ss);for(int k=0;k<a.Length;k++)a[k]/=ss;
  return a;
 }
 static double Dot(double[] a,double[] b){double r=0;for(int i=0;i<a.Length;i++)r+=a[i]*b[i];return r;}
 static List<int[]> Seg(int left,int end){
  var result=new List<int[]>();int begin=-1;
  for(int x=left;x<=end;x++){
   bool ink=false;
   for(int y=-6;y<=6;y++)if(G(x,y)>G(left-2,y)+44){ink=true;break;}
   if(ink && x!=end){if(begin<0)begin=x;}
   else if(begin>=0){result.Add(new[]{begin,x-begin});begin=-1;}
  }
  return result;
 }
 static string Number(int l,int end,string label=null){
  var parts=Seg(l,end);string value="";
  if(label!=null && parts.Count!=label.Length)return "";
  for(int i=0;i<parts.Count;i++){
   var seg=parts[i];int x=seg[0],w=seg[1];
   if(w<3){value+=".";continue;}
   if(w>7)return "";
   int high=0;
   for(int j=-6;j<=6;j++)if(Enumerable.Range(x,w).Any(z=>G(z,j)>G(l-2,j)+44))high++;
   if(high<=3 && i==0){value+="-";continue;}
   var a=Sig(x-1,8,l-2);if(a==null)return "";
   if(label!=null){
    char c=label[i];if(!char.IsDigit(c))continue;
    if(!bank.ContainsKey(c))bank[c]=new List<double[]>();
    foreach(var pp in bank)if(pp.Key!=c && pp.Value.Any(v=>Dot(a,v)>.98)) Console.WriteLine("conflict "+Y+" "+x+" "+label+" "+c+" "+pp.Key);bank[c].Add(a);continue;
   }
   double best=0,second=0;char digit='?';
   foreach(var pair in bank){
    double score=pair.Value.Max(t=>Dot(a,t));
    if(score>best){second=best;best=score;digit=pair.Key;}else second=Math.Max(second,score);
   }
   if(best<.78 || best-second<.018)return "";
   value+=digit;
  }
  if(value.Contains("-") && l!=432)return "";if(value=="-"||value.StartsWith(".")||value.EndsWith("."))return "";
  return value;
 }
 static void Train(){
  using(var b=new Bitmap(Root+"ov-000.png"))Load(b);
  string[] rows={"14 58 71 124 62 0.25","18 404 193 8 201 0.63","20 82 0 0 0 0.00","31 286 29 -6 18 0.03","31 900 173 31 167 0.31","31 200 89 31 60 0.11","32 220 346 65 332 0.60","32 70 325 -324 82 0.15","32 82 660 133 638 1.15","32 286 269 26 231 0.42","32 220 210 -7 212 0.38","34 78 306 -322 62 0.11"};
  for(int i=0;i<rows.Length;i++){
   Y=109+i*24;var a=rows[i].Split(' ');
   Number(46,94,a[0]);Number(298,345,a[1]);Number(373,423,a[2]);Number(432,482,a[3]);Number(490,540,a[4]);Number(548,604,a[5]);
  }
  if(bank.Count!=10)throw new Exception("digits");
 }
 class Track {internal double[] n,t;internal string name,type;internal int last;}
 static List<Track> tracks=new List<Track>();
 static string Text(Bitmap b,int left,int width){
  using(var p=b.Clone(new Rectangle(left,Y-10,width,21),PixelFormat.Format32bppRgb))
   return string.Join(" ",ScanText.Words(p,4,90).OrderBy(w=>w.x).Select(w=>w.s)).Replace(","," ").Replace("\n"," ");
 }
 static string Integer(int l,int r){
  string s=Number(l,r);
  if(s.Contains(".")){
   var p=s.Split('.');
   if(p.Length!=2||p[1].Length!=3 || p[0].TrimStart('-').Length!=1)return "";
   s=s.Replace(".","");
  }
  return s;
 }
 static void Main(string[] args){
  CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
  Directory.SetCurrentDirectory("arcs/combat-reflexes");
  Train();
  var dir="observer/"+Path.GetFileName(args[0]);
  using(var log=new StreamWriter(dir+"/motion.csv")){
   log.WriteLine("slot,row,track,distance_m,name_ocr,type_ocr,size_m,velocity,radial,transversal,angular");
   foreach(var file in Directory.GetFiles(dir,"ov-*.png").OrderBy(x=>x)){
    int slot=int.Parse(Path.GetFileNameWithoutExtension(file).Substring(3));
    using(var b=new Bitmap(file)){
     using(var crop=b.Clone(new Rectangle(0,70,644,475),PixelFormat.Format32bppRgb))
     using(var panel=EveWindow.ScaleRegion(crop,515,380,new Rectangle(0,0,515,380),false)){
      if(!Overview.SameLayout(panel)){Console.WriteLine("layout_unknown "+slot);tracks.ForEach(t=>t.last=-100);continue;}
     }
     Load(b);
     for(int row=0;row<18;row++){
      Y=109+row*24;
      var n=Sig(129,100,126);var t=Sig(241,50,238);
      if(n==null||t==null)continue;
      var options=tracks.Where(q=>q.last!=slot && slot-q.last<=5).Select(q=>new{q,score=Math.Min(Dot(q.n,n),Dot(q.t,t))}).OrderByDescending(q=>q.score).Take(2).ToArray();
      Track m;
      if(options.Length>0 && options[0].score>.84 && (options.Length==1||options[0].score-options[1].score>.08))m=options[0].q;
      else{m=new Track{n=n,t=t,name=Text(b,128,104),type=Text(b,239,54)};tracks.Add(m);}
      m.last=slot;
      bool km=Seg(97,102).Count>0;
      string dist=Integer(46,km?94:102);
      int d;if(int.TryParse(dist,out d)&&km)dist=(d*1000).ToString();
      log.WriteLine("{0},{1},{2},{3},{4},{5},{6},{7},{8},{9},{10}",slot,row+1,tracks.IndexOf(m)+1,dist,m.name,m.type,Integer(298,345),Integer(373,423),Integer(432,482),Integer(490,540),Number(548,604));
     }
    }
   }
  }
 }
}
}
