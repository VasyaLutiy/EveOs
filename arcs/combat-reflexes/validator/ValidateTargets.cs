using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Text.RegularExpressions;
using System.Diagnostics;
namespace EveOS {
class ValidateTargets {
 // Offline, fixed-scale calibration. No input handle, no live screen.
 const string Folder="arcs/combat-reflexes/validator/";
 static int? Km(Bitmap b,int x,int y,int bias){
  Bitmap crop;lock(b)crop=b.Clone(new Rectangle(x,y,48,19),PixelFormat.Format32bppRgb);using(var p=crop){
   var reads=new[]{bias,30}.Distinct().Select(level=>string.Concat(ScanText.Words(p,5,level).OrderBy(w=>w.x).Select(w=>w.s))
      .ToLowerInvariant().Replace('\u00f8','0').Replace("krn","km")).ToArray();
   var valid=reads.Where(s=>Regex.IsMatch(s,@"^[1-9][0-9]km$")).Distinct().ToArray();
   if(valid.Length!=1)return null;
   string digits=valid[0].Substring(0,2);
   if(reads.Any(s=>Regex.IsMatch(s,@"^[1-9][0-9]$")&&s!=digits))return null;
   return int.Parse(digits);
  }
 }
 static double[] Label(Bitmap b,int x,int y){
  var a=new double[62*12];double sum=0;
  for(int i=0;i<a.Length;i++){a[i]=b.GetPixel(x+i%62,y+i/62).G;sum+=a[i];}
  double ss=0;
  for(int i=0;i<a.Length;i++){a[i]-=sum/a.Length;ss+=a[i]*a[i];}
  double norm=Math.Sqrt(Math.Max(1,ss));
  for(int i=0;i<a.Length;i++)a[i]/=norm;
  return a;
 }
 static double Match(Bitmap b,int x,int y,double[] label){
  double best=0;
  for(int dx=-2;dx<=2;dx++)for(int dy=-2;dy<=2;dy++){
   var a=Label(b,x+dx,y+dy);double s=0;
   for(int i=0;i<a.Length;i++)s+=a[i]*label[i];
   best=Math.Max(best,s);
  }
  return best;
 }
 // Search four quarter-turn sectors for bright arrow clusters outside the ring.
 static int Markers(Bitmap b,int x,int y){
  var bins=new int[360];
  for(int dx=-42;dx<=42;dx++)for(int dy=-42;dy<=42;dy++){
   int r=dx*dx+dy*dy;
   if(r<36*36||r>42*42||y+dy<0||b.GetPixel(x+dx,y+dy).G<43)continue;
   bins[(360+(int)Math.Round(Math.Atan2(dy,dx)*180/Math.PI))%360]++;
  }
  int best=0;
  for(int a=0;a<90;a++){
   int min=999;
   for(int q=0;q<4;q++){
    int total=0;
    for(int j=-8;j<=8;j++)total+=bins[(a+90*q+j+360)%360];
    min=Math.Min(min,total);
   }
   best=Math.Max(best,min);
  }
  return best;
 }
 static bool Highlight(Bitmap b,int y){
  int votes=0;
  foreach(int x in new[]{578,630,716,792,865,915,976,1030}){
   var c=b.GetPixel(x,y);
   if(c.B-c.R>12 && c.G-c.R>8)votes++;
  }
  return votes>=6;
 }
 sealed class Evidence {
  internal int? Locked,Selected,First,Second;
  internal int Mark;
  internal bool Names,Top,Bottom;
  internal Evidence Copy(){return (Evidence)MemberwiseClone();}
  public override string ToString(){
   return string.Format("locked={0} selected={1} rows={2}/{3} highlight={4}/{5} nameMatch={6} markers={7}",
    Locked,Selected,First,Second,Top,Bottom,Names,Mark);
  }
 }
 static Evidence Scan(Bitmap b,double[] template){
  var e=new Evidence();
  bool pair=b.Width==1078 && b.Height==543;
  if(!pair && !(b.Width==753 && b.Height==563))return e;
  if(!pair)e.Locked=Km(b,661,92,40);
  e.Mark=pair?Markers(b,505,44):Markers(b,685,41);
  e.Names=Match(b,pair?475:654,pair?87:84,template)>=.72;
  if(!pair)return e;
  System.Threading.Tasks.Parallel.Invoke(
   ()=>e.Locked=Km(b,481,95,40),()=>e.Selected=Km(b,629,51,70),
   ()=>e.First=Km(b,585,215,40),()=>e.Second=Km(b,585,234,40));
  e.Top=Highlight(b,224);
  e.Bottom=Highlight(b,243);
  e.Names=e.Names && Match(b,634,37,template)>=.72 &&
   Match(b,638,218,template)>=.72 && Match(b,638,237,template)>=.72;
  return e;
 }
 // No positive verdict grants input. The track and selection epoch come from outside.
 static string Check(Evidence e,int? trackedKm,long version,long current,int ageMs,bool mouseBusy){
  if(version!=current || mouseBusy)return "selection_changed";
  if(ageMs<0 || ageMs>500)return "stale";
  if(!e.Names || !e.Locked.HasValue || e.Mark<14)return "active_unconfirmed";
  if(!e.Selected.HasValue || !e.First.HasValue || !e.Second.HasValue)return "incomplete";
  if(e.Top==e.Bottom)return "highlight_unclear";
  if(Math.Abs(e.First.Value-e.Second.Value)<=1)return "ambiguous";
  if(e.Selected!=e.Locked || e.Selected!=(e.Top?e.First:e.Second))return "mismatch";
  if(!trackedKm.HasValue)return "await_track";
  return trackedKm==e.Selected?"shadow_match":"wrong_track";
 }
 // Exercise the actual OCR-to-controller boundary. The external lease and HUD
 // are fixture values. A single still image is never counted as two frames.
 static string Probe(Evidence e,int trackedKm){
  var engine=new CombatReflex();
  var m=new System.Collections.Generic.Dictionary<string,object>{
   {"op","start"},{"ms",0},{"ship","317"},{"run","validator"},{"revision",1},{"selection",42},
   {"target","fixture-A"},{"allowed","WE"},{"min",18000},{"max",30000},
   {"orbit",20000},{"keep",50000},{"margin",1500},{"horizonMs",1500},{"ttlMs",30000}};
  engine.Handle(m);
  var frame=new System.Collections.Generic.Dictionary<string,object>{
   {"op","frame"},{"ms",200},{"captured",100},{"ship","317"},{"run","validator"},
   {"revision",1},{"selection",42},{"target","fixture-A"},{"focusSafe",true},{"mouseBusy",false},
   {"authority",true},{"mode","none"},{"distance",trackedKm*1000},{"radial",0},
   {"validation",Check(e,trackedKm,42,42,100,false)}};
  var verdict=Json.Parse(Json.Encode(engine.Handle(frame))).AsMap();
  if(verdict["key"]!=null)throw new Exception("single frame proposal");
  return verdict.Str("reason");
 }
 static int tests;
 static void Expect(string actual,string wanted){
  if(actual!=wanted)throw new Exception("Expected "+wanted+" got "+actual);
  tests++;
 }
 static void Main(){
  using(var a=new Bitmap(Folder+"lock.png"))
  using(var b=new Bitmap(Folder+"pair.png")){
   var template=Label(a,654,84);
   var first=Scan(a,template);
   var pair=Scan(b,template);
   Console.WriteLine(first);Console.WriteLine(pair);
   if(first.Locked!=32 || pair.First!=30 || pair.Second!=36)throw new Exception("distance");
   Func<Evidence,string> test=e=>Check(e,30,42,42,100,false);
   Expect(Probe(first,32),"target_unconfirmed");
   Expect(Probe(pair,30),"verify_again");
   Expect(Probe(pair,36),"target_unconfirmed");
   Expect(test(first),"incomplete");
   Expect(test(pair),"shadow_match");
   Expect(Check(pair,null,42,42,100,false),"await_track");
   Expect(Check(pair,36,42,42,100,false),"wrong_track");
   Expect(Check(pair,30,42,43,100,false),"selection_changed");
   Expect(Check(pair,30,42,42,100,true),"selection_changed");
   Expect(Check(pair,30,42,42,501,false),"stale");
   // Reconstruct the 18/17 km discrepancy reported in belt-shadow-01.
   var belt=pair.Copy();belt.Selected=18;belt.Locked=18;belt.First=17;
   Expect(test(belt),"mismatch");
   Expect(Probe(belt,17),"target_unconfirmed");
   var change=pair.Copy();change.Top=false;change.Bottom=true;
   Expect(test(change),"mismatch");
   change.Selected=36;Expect(test(change),"mismatch");
   change.Locked=36;Expect(test(change),"wrong_track");
   change=pair.Copy();change.Second=30;Expect(test(change),"ambiguous");
   change.Second=31;Expect(test(change),"ambiguous");
   change=pair.Copy();change.Top=false;Expect(test(change),"highlight_unclear");
   change=pair.Copy();change.Bottom=true;Expect(test(change),"highlight_unclear");
   change=pair.Copy();change.Names=false;Expect(test(change),"active_unconfirmed");
   change=pair.Copy();change.Selected=null;Expect(test(change),"incomplete");
   change=pair.Copy();change.Mark=0;Expect(test(change),"active_unconfirmed");
   change=pair.Copy();change.First=36;change.Second=30;change.Top=false;change.Bottom=true;
   Expect(test(change),"shadow_match");
   using(var blank=new Bitmap(b.Width,b.Height))Expect(test(Scan(blank,template)),"active_unconfirmed");
   var sw=Stopwatch.StartNew();
   var times=new double[30];for(int j=0;j<times.Length;j++){sw.Restart();Expect(test(Scan(b,template)),"shadow_match");times[j]=sw.Elapsed.TotalMilliseconds;}Array.Sort(times);Console.WriteLine("p50={0:F1} p95={1:F1} max={2:F1} over100={3}",times[14],times[28],times[29],times.Count(v=>v>100));
   Console.WriteLine("PASS checks={0} mean_ms={1:F1} input=none",tests,times.Average());
  }
 }
}}
