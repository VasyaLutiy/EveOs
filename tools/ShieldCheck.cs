using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

// Offline only. Compares the shield read from recorded HUD crops with two
// independent references: the client's tooltip and the game's combat log.
// The log parser lives here and nowhere else. The pilot and the reflexes read
// the screen, and this program is not part of their builds.
namespace EveOS {
    static class ShieldCheck {
        sealed class Frame {
            internal string File,Reason,ArmorReason;
            internal double At;
            internal double? Pct,Armor;
            internal int? Hp,Max,ArmorHp,ArmorMax;
        }
        sealed class Hit {internal double At,Hp;}
        sealed class Fit {internal double Offset,Recharge,Start,Max,Rms;}
        const double Recharge=480;
        static readonly CultureInfo C=CultureInfo.InvariantCulture;
        static readonly DateTime Epoch=new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc);
        static double Utc(string text){
            return (DateTime.Parse(text,C,DateTimeStyles.AdjustToUniversal|DateTimeStyles.AssumeUniversal)-Epoch).TotalSeconds;
        }

        // Three existing recording formats, all with the 640 x 406 Ship crop.
        static List<Frame> Index(string dir){
            var list=new List<Frame>();
            string recorder=Path.Combine(dir,"frames.csv"),watch=Path.Combine(dir,"log.jsonl"),shadow=Path.Combine(dir,"samples.jsonl");
            if(File.Exists(recorder)){
                foreach(string line in File.ReadLines(recorder).Skip(1)){
                    var f=line.Split(',');
                    list.Add(new Frame{File=Path.Combine(dir,f[0]),At=Utc(f[2])});
                }
            }else if(File.Exists(watch)){
                foreach(string line in File.ReadLines(watch)){
                    var m=Regex.Match(line,"sampledUtc\\\\\":\\\\\"([^\\\\]+)\\\\\".*\"n\":(\\d+)");
                    if(m.Success)list.Add(new Frame{At=Utc(m.Groups[1].Value),
                        File=Path.Combine(dir,int.Parse(m.Groups[2].Value,C).ToString("0000")+"-3.png")});
                }
            }else if(File.Exists(shadow)){
                // Local start time in the folder name, offsets in the samples.
                var start=DateTime.ParseExact(Path.GetFileName(dir).Substring(0,19),"yyyyMMdd-HHmmss-fff",C).ToUniversalTime();
                foreach(string line in File.ReadLines(shadow)){
                    var m=Regex.Match(line,"^\\{\"slot\":(\\d+),\"atMs\":(\\d+)");
                    if(m.Success)list.Add(new Frame{At=(start-Epoch).TotalSeconds+int.Parse(m.Groups[2].Value,C)/1000.0,
                        File=Path.Combine(dir,"ship-"+int.Parse(m.Groups[1].Value,C).ToString("0000")+".png")});
                }
            }else throw new InvalidDataException("No frames.csv, log.jsonl or samples.jsonl in the recording");
            return list.Where(f=>File.Exists(f.File)).OrderBy(f=>f.At).ToList();
        }
        static void Read(Frame f){
            using(var image=new Bitmap(f.File)){
                if(image.Width!=640 || image.Height!=406){f.Reason=f.ArmorReason="wrong_crop";return;}
                var hud=HugeHud.TryRead(image,new Rectangle(620,602,640,406),120);
                if(hud==null){f.Reason=f.ArmorReason="hud_not_found";return;}
                // The arc itself, also outside the verified range.
                f.Pct=hud.ShieldGauge.ArcPct;f.Hp=hud.ShieldGauge.Current;f.Max=hud.ShieldGauge.Maximum;
                f.Reason=f.Pct.HasValue?null:hud.ShieldGauge.Reason;
                f.Armor=hud.ArmorGauge.ArcPct;f.ArmorHp=hud.ArmorGauge.Current;f.ArmorMax=hud.ArmorGauge.Maximum;
                f.ArmorReason=f.Armor.HasValue?null:hud.ArmorGauge.Reason;
            }
        }
        // Incoming damage only. Names, ships and weapons are not kept.
        static List<Hit> Log(string dir,double from,double to){
            var hits=new List<Hit>();
            var row=new Regex(@"^\[ (\d{4}\.\d\d\.\d\d \d\d:\d\d:\d\d) \] \(combat\) (.*)$");
            foreach(string path in Directory.GetFiles(dir,"*.txt")){
                if((File.GetLastWriteTimeUtc(path)-Epoch).TotalSeconds<from-60)continue;
                using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
                using(var reader=new StreamReader(stream)){
                    for(string line=reader.ReadLine();line!=null;line=reader.ReadLine()){
                        var m=row.Match(line);
                        if(!m.Success)continue;
                        var damage=Regex.Match(Regex.Replace(m.Groups[2].Value,"<[^>]+>","").Trim(),@"^(\d+) from ");
                        if(!damage.Success)continue;
                        double at=(DateTime.ParseExact(m.Groups[1].Value,"yyyy.MM.dd HH:mm:ss",C)-Epoch).TotalSeconds;
                        if(at>=from && at<=to)hits.Add(new Hit{At=at,Hp=int.Parse(damage.Groups[1].Value,C)});
                    }
                }
            }
            return hits.OrderBy(h=>h.At).ToList();
        }

        // The game's passive recharge: fastest at a quarter, zero at both ends.
        static double Regenerate(double level,double seconds,double recharge){
            int steps=Math.Max(1,(int)Math.Ceiling(seconds*2));
            for(int i=0;i<steps;i++){
                double s=Math.Max(0,level);
                level=Math.Min(1,s+10/recharge*(Math.Sqrt(s)-s)*seconds/steps);
            }
            return level;
        }
        static double[] Model(List<Frame> frames,List<Hit> hits,Fit f){
            double level=f.Start,at=frames[0].At;
            int next=0;
            while(next<hits.Count && hits[next].At-f.Offset<=at)next++;
            var expected=new double[frames.Count];
            for(int i=0;i<frames.Count;i++){
                for(;next<hits.Count && hits[next].At-f.Offset<=frames[i].At;next++){
                    double when=hits[next].At-f.Offset;
                    level=Regenerate(level,when-at,f.Recharge)-hits[next].Hp/f.Max;at=when;
                }
                level=Regenerate(level,frames[i].At-at,f.Recharge);at=frames[i].At;
                // The reader reports the last .3% as a full arc.
                expected[i]=level>=.997?100:100*level;
            }
            return expected;
        }
        static double Rms(IEnumerable<double> values){
            var v=values.ToArray();
            return v.Length==0?double.NaN:Math.Sqrt(v.Average(x=>x*x));
        }
        static double Score(List<Frame> frames,List<Hit> hits,Fit f){
            if(f.Recharge<150 || f.Recharge>3000 || f.Start>1.01 || f.Max<50)return 99;
            var model=Model(frames,hits,f);
            return Rms(frames.Select((x,i)=>x.Pct.Value-model[i]));
        }
        static Fit Tune(List<Frame> frames,List<Hit> hits,Fit first,bool maximum){
            var best=new Fit{Offset=first.Offset,Recharge=first.Recharge,Start=first.Start,Max=first.Max};
            best.Rms=Score(frames,hits,best);
            double o=.4,r=80,s=.01,m=maximum?40:0;
            for(int round=0;round<60;round++){
                bool better=false;
                foreach(int kind in new[]{0,1,2,3,4,5})foreach(int sign in new[]{-1,1}){
                    if(!maximum && kind>=3)continue;
                    var f=new Fit{Offset=best.Offset,Recharge=best.Recharge,Start=best.Start,Max=best.Max};
                    if(kind==0)f.Offset+=sign*o;
                    if(kind==1 || kind==5)f.Recharge+=sign*r;
                    if(kind==2)f.Start+=sign*s;
                    if(kind>=3)f.Max+=(kind==5?-sign:sign)*m;
                    if(kind==4)f.Start+=sign*s;
                    f.Rms=Score(frames,hits,f);
                    if(f.Rms<best.Rms){best=f;better=true;}
                }
                if(!better){o/=2;r/=2;s/=2;m/=2;}
            }
            return best;
        }
        static string N(double v,string format="0.00"){return double.IsNaN(v)?"-":v.ToString(format,C);}
        static void Spread(string title,IEnumerable<double> errors,string unit){
            var v=errors.Select(Math.Abs).OrderBy(x=>x).ToArray();
            if(v.Length==0){Console.WriteLine(title+": no samples");return;}
            Console.WriteLine("{0}: n={1} rms={2} median={3} p95={4} max={5} {6}",title,v.Length,N(Rms(v)),
                N(v[(v.Length-1)/2]),N(v[(int)Math.Ceiling(.95*v.Length)-1]),N(v.Last()),unit);
        }
        static string Option(string[] args,string name){
            int i=Array.IndexOf(args,name);
            if(i<0)return null;
            if(i+1>=args.Length)throw new ArgumentException(name+" needs a value");
            return args[i+1];
        }
        static int Main(string[] args){
            Console.OutputEncoding=System.Text.Encoding.UTF8;
            try{return Run(args);}
            catch(Exception e){Console.Error.WriteLine("ERROR "+e.Message);return 2;}
        }
        static int Run(string[] args){
            CultureInfo.CurrentCulture=C;
            string dir=args.Length>0 && !args[0].StartsWith("--")?args[0]:null;
            if(dir==null){
                string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"EveOS","Logs","HUD");
                dir=Directory.Exists(root)?Directory.GetDirectories(root).OrderBy(d=>d,StringComparer.Ordinal).LastOrDefault():null;
                if(dir==null)throw new ArgumentException("No recording. Usage: Check-Shield.cmd <recording folder> [--log <Gamelogs>] [--max <shield HP>] [--csv <file>]");
            }
            dir=Path.GetFullPath(dir.TrimEnd('\\','/'));
            string log=Option(args,"--log")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"EVE","logs","Gamelogs");
            string given=Option(args,"--max");
            var all=Index(dir);
            if(all.Count==0)throw new InvalidDataException("No HUD frames");
            Parallel.ForEach(all,new ParallelOptions{MaxDegreeOfParallelism=Math.Max(1,Environment.ProcessorCount/2)},Read);
            var frames=all.Where(f=>f.Pct.HasValue).ToList();
            Console.WriteLine("recording {0}: {1} frames over {2} s",Path.GetFileName(dir),all.Count,N(all.Last().At-all[0].At,"0"));
            Console.WriteLine("shield read on {0}/{1}{2}",frames.Count,all.Count,
                string.Concat(all.Where(f=>f.Reason!=null).GroupBy(f=>f.Reason).Select(g=>", "+g.Key+" "+g.Count())));
            Action<string,Func<Frame,double?>> levels=(name,pick)=>{
                var v=all.Where(f=>pick(f).HasValue).Select(f=>pick(f).Value).ToArray();
                Console.WriteLine(v.Length==0?name+": unread":string.Format("{0}: {1}..{2}%, first {3}, last {4}",name,
                    N(v.Min(),"0.0"),N(v.Max(),"0.0"),N(v[0],"0.0"),N(v.Last(),"0.0")));
            };
            levels("shield arc",f=>f.Pct);levels("armour arc",f=>f.Armor);
            Spread("SHIELD arc against tooltip",frames.Where(f=>f.Hp.HasValue).Select(f=>f.Pct.Value-100.0*f.Hp.Value/f.Max.Value),"p.p.");
            Spread("ARMOUR arc against tooltip",all.Where(f=>f.Armor.HasValue && f.ArmorHp.HasValue).Select(f=>f.Armor.Value-100.0*f.ArmorHp.Value/f.ArmorMax.Value),"p.p.");
            if(frames.Count<5)throw new InvalidDataException("Too few readable frames");

            double from=frames[0].At,to=frames.Last().At;
            var hits=Log(log,from-60,to+60);
            var known=frames.FirstOrDefault(f=>f.Max.HasValue);
            double? top=given!=null?double.Parse(given,C):known!=null?(double?)known.Max.Value:null;
            Fit fit=null;
            var close=new List<Fit>();
            var active=hits.Where(h=>h.At>=from-15 && h.At<=to+15).ToList();
            if(active.Count==0){
                // Without hits the shield may only stay or grow.
                double fall=0,peak=0;
                foreach(var f in frames){peak=Math.Max(peak,f.Pct.Value);fall=Math.Max(fall,peak-f.Pct.Value);}
                Console.WriteLine("LOG: no incoming hits. Largest false drop {0} p.p. over {1} frames",N(fall),frames.Count);
                return fall<=.5?0:1;
            }
            // The log clock differs from the frame clock by up to 12 s on some days.
            for(double o=-15;o<=15;o+=.25){
                var f=new Fit{Offset=o,Recharge=Recharge,Start=Math.Min(1,frames[0].Pct.Value/100),Max=top??621};
                f.Rms=Score(frames,hits,f);close.Add(f);
            }
            foreach(var f in close.OrderBy(x=>x.Rms).Take(8)){
                var t=Tune(frames,hits,f,!top.HasValue);
                if(fit==null || t.Rms<fit.Rms)fit=t;
            }
            var rival=close.Where(x=>Math.Abs(x.Offset-fit.Offset)>1.5).OrderBy(x=>x.Rms).Take(4)
                .Select(x=>Tune(frames,hits,x,!top.HasValue)).Where(x=>Math.Abs(x.Offset-fit.Offset)>1).OrderBy(x=>x.Rms).FirstOrDefault();
            var model=Model(frames,hits,fit);
            var used=hits.Where(h=>h.At-fit.Offset>from && h.At-fit.Offset<=to).ToList();
            Console.WriteLine("LOG: {0} incoming hits, {1} HP. Log minus frame clock {2} s{3}",used.Count,N(used.Sum(h=>h.Hp),"0"),N(fit.Offset),
                rival==null?"":string.Format(" (next best {0} s, rms {1})",N(rival.Offset),N(rival.Rms)));
            Console.WriteLine("maximum shield {0} HP ({1}), fitted recharge {2} s, start {3}%",N(fit.Max,"0"),
                given!=null?"given":top.HasValue?"tooltip":"estimated from this recording",N(fit.Recharge,"0"),N(100*fit.Start,"0.0"));
            Spread("SHIELD level against log",frames.Select((f,i)=>f.Pct.Value-model[i]),"p.p.");
            foreach(int low in new[]{90,70,50,30,0}){
                int high=low==90?101:low==70?90:low==50?70:low==30?50:30;
                var part=frames.Select((f,i)=>new{f,e=f.Pct.Value-model[i]}).Where(x=>x.f.Pct>=low && x.f.Pct<high).Select(x=>x.e).ToArray();
                if(part.Length>0)Spread("  level "+low+"-"+Math.Min(high,100)+"%",part,"p.p.");
            }
            // One interval between two frames, its hits and the drop on screen.
            var drops=new List<double[]>();
            var calm=new List<double>();
            for(int i=1;i<frames.Count;i++){
                double gap=frames[i].At-frames[i-1].At;
                if(gap>1.5)continue;
                double damage=hits.Where(h=>h.At-fit.Offset>frames[i-1].At && h.At-fit.Offset<=frames[i].At).Sum(h=>h.Hp);
                // The client clock moves by a fraction of a second. Look one frame to each side.
                int a=Math.Max(0,i-2),b=Math.Min(frames.Count-1,i+1);
                if(damage>0 && frames[b].At-frames[a].At<=4){
                    double near=hits.Where(h=>h.At-fit.Offset>frames[a].At && h.At-fit.Offset<=frames[b].At).Sum(h=>h.Hp);
                    double grown=Regenerate(frames[a].Pct.Value/100,frames[b].At-frames[a].At,fit.Recharge)*100-frames[a].Pct.Value;
                    if(near==damage)drops.Add(new[]{damage,(frames[a].Pct.Value+grown-frames[b].Pct.Value)*fit.Max/100});
                }else if(damage==0)calm.Add(frames[i-1].Pct.Value-frames[i].Pct.Value);
            }
            Spread("DROP per volley against log",drops.Select(d=>d[1]-d[0]),"HP");
            foreach(var size in new[]{new[]{1,3},new[]{4,8},new[]{9,15},new[]{16,1000}}){
                var part=drops.Where(d=>d[0]>=size[0] && d[0]<=size[1]).ToArray();
                if(part.Length>0)Console.WriteLine("  {0}-{1} HP: n={2}, seen on screen {3}, mean logged {4}, mean read {5}",size[0],size[1],part.Length,
                    part.Count(d=>d[1]>=.5*d[0] && d[1]*100/fit.Max>.2),N(part.Average(d=>d[0]),"0.0"),N(part.Average(d=>d[1]),"0.0"));
            }
            string csv=Option(args,"--csv");
            if(csv!=null)File.WriteAllLines(csv,new[]{"file,utc_s,shield_arc_pct,log_model_pct,tooltip_hp,tooltip_max,armor_arc_pct"}.Concat(
                frames.Select((f,i)=>string.Join(",",Path.GetFileName(f.File),N(f.At,"0.000"),N(f.Pct.Value),N(model[i]),f.Hp,f.Max,f.Armor.HasValue?N(f.Armor.Value):""))));
            return Rms(frames.Select((f,i)=>f.Pct.Value-model[i]))<=1?0:1;
        }
    }
}
