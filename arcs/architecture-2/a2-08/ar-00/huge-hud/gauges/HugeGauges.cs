using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Globalization;
using System.Collections.Generic;

// Offline only. Probe the native Ship crop, never produce a safety/command signal.
namespace EveOS {
    static class HugeGauges {
        const int W=640,H=406,Cx=225,Cy=286;
        static void Check(bool ok,string name){
            if(!ok)throw new InvalidDataException(name);
        }
        static readonly Rectangle Ship=new Rectangle(620,602,640,406);
        static HugeHud Observe(Bitmap b){return HugeHud.TryRead(b,Ship,120);}
        static void Controls(string reference){
            using(var full=new Bitmap(reference))
            using(var image=new Bitmap(W,H)){
                Check(Observe(image)==null,"blank");
                using(var g=Graphics.FromImage(image)){
                    g.DrawImage(full,0,0,W,H);
                    var h=Observe(image);
                    Check(h!=null && h.ShieldArc==100 && h.Lit==64,h==null?"no reference":"arc "+h.ShieldArc+" cap "+h.Lit+" "+string.Join(",",h.Arcs));
                    g.FillRectangle(Brushes.Black,Cx-35,Cy-35,70,70);
                    h=Observe(image);
                    Check(h!=null && h.Lit==null,"obscured capacitor");
                    g.DrawImage(full,0,0,W,H);
                    g.FillRectangle(Brushes.Black,Cx-40,Cy-86,80,31);
                    h=Observe(image);
                    Check(h==null || !h.ShieldArc.HasValue,"obscured arc");
                }
                // Paint only the white arc, preserving its dark gaps.
                foreach(bool reverse in new[]{false,true}){
                    using(var g=Graphics.FromImage(image))g.DrawImage(full,0,0,W,H);
                    for(int y=Cy-78;y<Cy;y++)for(int x=Cx-78;x<Cx+78;x++){
                        int dx=x-Cx,dy=Cy-y;
                        if(dy>Math.Abs(dx) && (dx<0)==reverse && image.GetPixel(x,y).G>220)
                            image.SetPixel(x,y,Color.FromArgb(125,41,44));
                    }
                    var h=Observe(image);
                    Check(reverse?(h==null || h.ShieldArc==null):
                          (h!=null && h.ShieldArc.HasValue && Math.Abs(h.ShieldArc.Value-50)<3),"arc direction");
                }
            }
        }
        static string State(Bitmap image){
            // Only an empirical description of the module at (388,287) on this fitting.
            int cyan=0,red=0;
            for(int y=-23;y<=23;y++)for(int x=-23;x<=23;x++){
                if(x*x+y*y>=24*24)continue;
                var c=image.GetPixel(388+x,287+y);
                if(c.R-c.G>60 && c.R>110)red++;
                if(c.B>130 && c.B-c.R>20)cyan++;
            }
            return red>100?"red":cyan>500?"bright":cyan>250?"dim":cyan>=150?"baseline":"unknown";
        }
        static int Main(string[] args){
            try{Run(args);return 0;}catch(Exception e){Console.Error.WriteLine(e.Message);return 1;}
        }
        static void Run(string[] args){
            CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
            Controls(args[2]);
            var input=File.ReadAllLines(Path.Combine(args[0],"frames.csv"));
            Check(input.Length>1 && input[0].StartsWith("file,frame_id,utc,received_ms,elapsed_ms,gap_ms,slot,"),"schema");
            Check(Directory.GetFiles(args[0],"*-hud.png").Length==input.Length-1,"png count");
            long bytes=0,first=0,previous=0;
            int missing=0,unknownCap=0,minimum=65,minFrame=0,end=-1;
            var gaps=new List<int>();
            var rows=new List<string>{"frame,elapsed_ms,gap_ms,top_arc,left_arc,bottom_arc,lit_probes_of_64,module_colour,shield_arc_white_pct,hud_x,hud_y"};
            for(int n=1;n<input.Length;n++){
                string[] f=input[n].Split(',');
                string name=n.ToString("D6")+"-hud.png";
                Check(f.Length==15 && f[0]==name && f[14]=="0","invalid row "+n);
                string path=Path.Combine(args[0],name);
                long size=new FileInfo(path).Length;
                Check(size==long.Parse(f[13]),"size "+name);
                bytes+=size;
                long now=long.Parse(f[3]);
                if(n==1)first=now;
                int gap=int.Parse(f[5]);
                Check(now-first==long.Parse(f[4]) && (n==1?gap==0:now>previous && gap==now-previous),"time "+n);
                if(n>1)gaps.Add(gap);
                previous=now;
                using(var image=new Bitmap(path)){
                    Check(image.Size==Ship.Size && image.RawFormat.Guid==System.Drawing.Imaging.ImageFormat.Png.Guid,"wrong crop "+path);
                    var h=Observe(image);
                    if(h==null || h.Arcs.Any(a=>a=="unknown"))missing++;
                    var cap=h==null?null:h.Lit;
                    if(!cap.HasValue)unknownCap++;
                    else if(cap.Value<minimum){minFrame=n;minimum=cap.Value;}
                    end=cap??-1;
                    rows.Add(String.Join(",",n,f[4],gap,h==null?"unknown,unknown,unknown":string.Join(",",h.Arcs),
                        cap,h==null?"unknown":State(image),h!=null && h.ShieldArc.HasValue?h.ShieldArc.Value.ToString("F1"):"",
                        h==null?"":(h.Center.X-Ship.X).ToString(),h==null?"":(h.Center.Y-Ship.Y).ToString()));
                }
            }
            File.WriteAllLines(args[1],rows);
            gaps.Sort();
            Console.WriteLine("frames={0} bytes={1} span_ms={2} incomplete_arcs={3} unknown_cap={4}",
                              input.Length-1,bytes,previous-first,missing,unknownCap);
            if(gaps.Count>0)Console.WriteLine("gap_ms min={0} median={1} p95={2} max={3}",gaps.First(),
                gaps[(gaps.Count-1)/2],gaps[(int)Math.Ceiling(0.95*gaps.Count)-1],gaps.Last());
            if(minFrame!=0)Console.WriteLine("min_probes={0} first_min_frame={1} last={2}",minimum,minFrame,end);
        }
    }
}
