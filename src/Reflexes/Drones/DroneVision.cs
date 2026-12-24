#if DSCAN
using System;
using System.Drawing;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace EveOS {
    sealed class DroneReading {
        internal int Bay,Space,Limit;
        internal bool Empty,Idle,Outside,Compact;
        internal string[] Lines,States;
        internal int?[] RedPixels;
        internal int? Distance,Range;
        internal static int? ReadMeters(string text){
            var match=Regex.Match(text.Trim(),@"^([0-9]{1,7}(?:[.,][0-9]{1,3})?)\s*(km|m)$",RegexOptions.IgnoreCase);
            if(!match.Success) return null;
            bool km=match.Groups[2].Value.Length==2;
            string value=match.Groups[1].Value;
            if(!km && value.Contains(",")){
                if(!Regex.IsMatch(value,@"^[0-9]{1,3},[0-9]{3}$")) return null;
                value=value.Replace(",","");
            }
            double meters=double.Parse(value.Replace(',','.'),System.Globalization.CultureInfo.InvariantCulture)*(km?1000:1);
            return meters>int.MaxValue?(int?)null:(int)Math.Round(meters);
        }
        internal void Measure(Bitmap part,int range){
            Range=range;
            var words=ScanText.Words(part,3,80);
            Distance=ReadMeters(string.Join(" ",words.OrderBy(w=>w.x).Select(w=>w.s)));
            if(Distance>Range) Outside=true;
        }
        internal bool Clear { get {return Space==0 && Empty;} }
        static int Count(string text){
            string s=text.ToUpperInvariant().Replace('Ø','0').Replace('O','0').Replace('S','5').Replace('I','1').Replace('L','1');
            int n;
            if(!int.TryParse(s,out n) || n<0 || n>999) throw new InvalidOperationException("drone_count_uncertain");
            return n;
        }
        // Estimate red damage segments only on thin, long, horizontal health bars.
        // No percentage is inferred from an uncalibrated or collapsed row.
        internal static int? Red(Bitmap panel,int y){
            int? best=null;
            for(int j=Math.Max(0,y-3);j<Math.Min(panel.Height,y+17);j++){
                int red=0,gray=0,run=0,longest=0;
                for(int x=panel.Width*2/3;x<panel.Width-6;x++){
                    var c=panel.GetPixel(x,j);
                    bool damage=c.R>90 && c.R>c.G*1.6 && c.R>c.B*1.6;
                    bool neutral=c.R>75 && Math.Abs(c.R-c.G)<18 && Math.Abs(c.B-c.G)<18;
                    if(damage) red++;
                    if(neutral) gray++;
                    run=damage||neutral?run+1:0;
                    longest=Math.Max(longest,run);
                }
                if(red+gray>=54 && longest>=17) best=Math.Max(best??0,red);
            }
            return best;
        }
        // Use the icon and the status text, never the portrait or health bars.
        static string ColorState(Bitmap panel,int left,int top,int width,int height){
            var area=Rectangle.Intersect(new Rectangle(left,top,width,height),new Rectangle(Point.Empty,panel.Size));
            int green=0,orange=0,red=0;
            for(int y=area.Top;y<area.Bottom;y++) for(int x=area.Left;x<area.Right;x++){
                var c=panel.GetPixel(x,y);
                if(c.G>80 && c.G>c.R*1.18 && c.G>c.B*1.35) green++;
                if(c.R>110 && c.G>80 && c.R>c.G*1.1 && c.G>c.B*1.7) orange++;
                if(c.R>100 && c.R>c.G*2.5 && c.R>c.B*2.5) red++;
            }
            if(green>=6 && green>2*(orange+red)) return "idle";
            if(orange>=6 && orange>2*(green+red)) return "returning";
            if(red>=6 && red>2*(green+orange)) return "fighting";
            return "unknown";
        }
        internal static string State(Bitmap panel,int iconX,int y,int textX){
            var icon=ColorState(panel,iconX,y,15,15);
            if(icon=="unknown") return icon;
            var text=ColorState(panel,textX,y,Math.Min(150,panel.Width*2/3-textX),15);
            return text==icon?icon:"unknown";
        }
        internal static DroneReading Read(Bitmap panel){
            var compact=DroneFont.Read(panel);
            if(compact!=null) return compact;
            var words=ScanText.Words(panel,3,35);
            var lines=new List<string>();var ys=new List<int>();
            int iconX=0;
            for(int i=0;i<words.Length;){
                int start=i;
                while(i<words.Length && words[i].y-words[start].y<=7) i++;
                var row=words.Skip(start).Take(i-start).OrderBy(w=>w.x).ToArray();
                if(row[0].x>=panel.Width*2/3) continue; // notification badge at right edge
                var text=string.Join(" ",row.Select(w=>w.s));
                if(Regex.IsMatch(text,@"\bDrones\s+in\s+Space\b",RegexOptions.IgnoreCase))
                    iconX=(int)row.First(w=>w.s.IndexOf("Drones",StringComparison.OrdinalIgnoreCase)>=0).x-19;
                lines.Add(text);
                ys.Add((int)words[start].y);
            }
            if(!lines.Take(2).Any(s=>Regex.IsMatch(s,@"\bDrones\b",RegexOptions.IgnoreCase))) throw new InvalidOperationException("drone_panel_missing");
            var result=Parse(lines.ToArray());
            int space=lines.FindIndex(s=>Regex.IsMatch(s,@"\bSpace\b",RegexOptions.IgnoreCase));
            var rows=ys.Skip(space+1).Take(result.Lines.Length).ToArray();
            result.RedPixels=rows.Select(y=>Red(panel,y)).ToArray();
            result.States=rows.Select(y=>State(panel,iconX,y,iconX+54)).ToArray();
            result.Idle=result.States.Contains("idle");
            return result;
        }
        internal static DroneReading Parse(string[] lines){
            string digits=@"([0-9oøsil]{1,3})";
            var flags=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
            var bay=new Regex(@"\bDrones\s+in\s+Bay\s*\(\s*"+digits+@"\s*\)",flags);
            var space=new Regex(@"\bDrones\s+in\s+Space\s*\(\s*"+digits+@"\s*/\s*"+digits+@"\s*\)",flags);
            int b=Array.FindIndex(lines,l=>bay.IsMatch(l)),p=Array.FindIndex(lines,l=>space.IsMatch(l));
            if(b<0 || p<=b || lines.Count(l=>bay.IsMatch(l))!=1 || lines.Count(l=>space.IsMatch(l))!=1)
                throw new InvalidOperationException("drone_panel_missing");
            var m=space.Match(lines[p]);
            var d=new DroneReading{Bay=Count(bay.Match(lines[b]).Groups[1].Value),Space=Count(m.Groups[1].Value),Limit=Count(m.Groups[2].Value)};
            if(d.Limit<1 || d.Limit>25 || d.Space>d.Limit) throw new InvalidOperationException("drone_count_uncertain");
            var below=lines.Skip(p+1).ToArray();
            d.Empty=below.Any(s=>Regex.IsMatch(s,@"\bNo\s+Items?\b",flags));
            if(d.Empty && d.Space!=0) throw new InvalidOperationException("drone_count_uncertain");
            d.Lines=below.Take(d.Space).ToArray();
            d.States=d.Lines.Select(s=>Regex.Match(s,@"\b(idle|returning|fighting)\b",flags))
                .Select(match=>match.Success?match.Value.ToLowerInvariant():"unknown").ToArray();
            d.Idle=d.States.Contains("idle");
            d.Outside=OutsideRange(lines);
            d.RedPixels=new int?[d.Lines.Length];
            return d;
        }
        internal static bool OutsideRange(IEnumerable<string> lines){
            return lines.Any(s=>Regex.IsMatch(s,@"(outside|out of).{0,30}range",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant));
        }
    }

    sealed class DroneHistory {
        internal DroneReading Last;
        internal readonly HashSet<string> Alerts=new HashSet<string>();
        int? expected;
        bool seenOut;
        int mismatches;
        internal bool Pending {get{return mismatches>0;}}
        internal bool CanWarp {get{return Last!=null && Last.Clear && !Pending;}}
        internal string VerifyChange(string action,DroneReading after){
            var before=Last;
            if(before==null) return "no_baseline";
            int total=before.Space+before.Bay;
            if(total!=after.Space+after.Bay || Pending) return mismatches>=2?"count_mismatch":"counts_pending";
            if(action=="launch" && after.Space>before.Space && after.Bay<before.Bay) return "confirmed";
            if(action=="recall" && before.Space>0 && after.Clear && (!expected.HasValue || expected==after.Bay)) return "confirmed";
            if(action=="engage" && before.Space>0 && before.Space==after.Space &&
                before.Lines.Length==before.Space && after.Lines.Length==after.Space &&
                before.States.All(s=>s=="idle") && after.States.Contains("fighting")) return "confirmed";
            return "no_transition";
        }
        internal bool Missing {get{return Pending && Last.Space==0 && Last.Bay<expected.Value;}}
        internal void Add(DroneReading reading){
            int total=reading.Bay+reading.Space;
            // Preserve a larger observed fleet, including a monitor started mid-launch.
            if(!expected.HasValue || (reading.Space>0 && total>expected.Value)) expected=total;
            // The two counters can repaint on different ticks. Never grant clearance
            // while they disagree with the baseline, even when No Item is visible.
            mismatches=total==expected.Value?0:
                Last!=null && reading.Bay==Last.Bay && reading.Space==Last.Space?mismatches+1:1;
            if(mismatches==2) Alerts.Add("verify_drone_count");
            if(reading.Space>0){
                seenOut=true;
                if(reading.Idle && (Last==null || !Last.Idle)) Alerts.Add("drones_idle");
                if(reading.RedPixels.Any(v=>v>=3)){
                    Alerts.Add("damage_visible");
                    if(Last!=null && Last.Space==reading.Space && Last.RedPixels.Length==reading.RedPixels.Length &&
                        Last.Lines.SequenceEqual(reading.Lines) && reading.RedPixels.Where((v,i)=>v>Last.RedPixels[i]+2).Any())
                        Alerts.Add("drone_taking_damage");
                }
            }
            if(reading.Outside && (Last==null || !Last.Outside)) Alerts.Add("target_outside_control_range");
            Last=reading;
            if(seenOut && CanWarp){Alerts.Add("all_drones_returned");seenOut=false;}
        }
    }
}
#endif
