#if DSCAN
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace EveOS {
    // Compact font calibrated by arcs/preflight-calibration/.../calibrate.py.
    // Match the same mean-subtracted normalized correlation as OpenCV, in-process.
    sealed class DroneFont {
        const int Height=13;
        sealed class Glyph {
            internal readonly int Width;
            readonly byte[] pixels;
            readonly int low,high;
            readonly double mean,energy;
            internal Glyph(string encoded) {
                pixels=Convert.FromBase64String(encoded);
                Width=pixels.Length/Height;
                if(Width<1 || Width>128 || pixels.Length!=Width*Height) throw new FormatException();
                mean=pixels.Average(v=>(double)v);
                energy=pixels.Sum(v=>(v-mean)*(v-mean));
                if(energy==0) throw new FormatException();
                low=Array.IndexOf(pixels,pixels.Min());
                high=Array.IndexOf(pixels,pixels.Max());
            }
            internal double Score(byte[] frame,int stride,int x,int y) {
                if(x<0 || x+Width>stride || y<0 || y+Height>frame.Length/stride) return 0;
                int p=y*stride+x;
                if(frame[p+high/Width*stride+high%Width]-frame[p+low/Width*stride+low%Width]<24) return 0;
                int sum=0,square=0,product=0,k=0;
                for(int j=0;j<Height;j++,p+=stride)
                    for(int i=0;i<Width;i++){
                        int v=frame[p+i];sum+=v;square+=v*v;product+=v*pixels[k++];
                    }
                double variance=square-(double)sum*sum/pixels.Length;
                if(variance<100*pixels.Length) return 0;
                return (product-mean*sum)/Math.Sqrt(energy*variance);
            }
        }
        static readonly Lazy<Dictionary<string,Glyph>> Font=new Lazy<Dictionary<string,Glyph>>(Load);
        static Dictionary<string,Glyph> Load(){
            var dir=new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            if(dir.Name.StartsWith("mouse-",StringComparison.OrdinalIgnoreCase)) dir=dir.Parent;
            if(dir.Parent==null) return null;
            var path=Path.Combine(dir.Parent.FullName,"telemetry","drone-font-13.json");
            if(!File.Exists(path)) return null; // legacy installations use Windows OCR
            var glyphs=Json.Parse(File.ReadAllText(path)).AsMap().ToDictionary(k=>k.Key,k=>new Glyph((string)k.Value));
#if ROW_TEST || TRIO_FIELD
            // Field bench only: field-20261222-114427-508/drones.png, (174,268), 6x13.
            if(!glyphs.ContainsKey("5a"))glyphs.Add("5a",new Glyph("EBAQEBAQISUlJR4Sn6qTk2QanXsaHBYPjHodHRYRga+Sik4XTWpTlIIdMTYkd4MeWoVakoEcRJaool0WFSAkIBUPEBAPDw8QEBAQEBAQ"));
#endif
            return glyphs;
        }
        readonly byte[] gray;
        readonly int w,h;
        readonly Dictionary<string,Glyph> font;
        DroneFont(Bitmap b,Dictionary<string,Glyph> glyphs) {
            font=glyphs;w=b.Width;h=b.Height;
            gray=new byte[w*h];
            var bits=b.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try {
                var row=new byte[4*w];
                for(int y=0;y<h;y++){
                    Marshal.Copy(IntPtr.Add(bits.Scan0,y*bits.Stride),row,0,row.Length);
                    for(int x=0,i=0;x<w;x++,i+=4)
                        gray[y*w+x]=(byte)((29*row[i]+150*row[i+1]+77*row[i+2]+128)>>8);
                }
            } finally { b.UnlockBits(bits); }
        }
        Point? Locate(string key) {
            var g=font[key];
            Point? found=null;
#if ROW_TEST || TRIO_FIELD
            int firstY=-1;
#endif
            for(int y=0;y<=h-Height;y++) for(int x=0;x<=w-g.Width;x++){
                if(g.Score(gray,w,x,y)<.90) continue;
#if ROW_TEST || TRIO_FIELD
                if(!found.HasValue) firstY=y;
                else if(found.Value.X==x && y==firstY+1){
                    double delta=g.Score(gray,w,x,y)-g.Score(gray,w,x,firstY);
                    if(Math.Abs(delta)<0.015)throw new InvalidOperationException("drone_count_uncertain");
                    if(delta>0)found=new Point(x,y);
                    continue;
                }
#endif
                if(found.HasValue) throw new InvalidOperationException("drone_count_uncertain");
                found=new Point(x,y);
            }
            return found;
        }
        bool Match(string key,int x,int y) {return font[key].Score(gray,w,x,y)>=.90;}
        int Digit(int x,int y){
            int digit=-1;
            foreach(var item in font) {
                if(!char.IsDigit(item.Key[0]) || item.Value.Score(gray,w,x,y)<.955) continue;
                int value=item.Key[0]-'0';
                if(digit>=0 && digit!=value) throw new InvalidOperationException("drone_count_uncertain");
                digit=value;
            }
#if ROW_TEST
            if(digit<0)Console.WriteLine("Rejected {0},{1}: {2}",x,y,string.Join(" ",font.Where(k=>char.IsDigit(k.Key[0])).Select(k=>new {k.Key,S=k.Value.Score(gray,w,x,y)}).OrderByDescending(k=>k.S).Take(3)));
#endif
            if(digit<0) throw new InvalidOperationException("drone_count_uncertain");
            return digit;
        }
        static void Require(bool ok){if(!ok) throw new InvalidOperationException("drone_count_uncertain");}
#if ROW_TEST || TRIO_FIELD
        [ThreadStatic] static Point? lastBay,lastSpace;
        [ThreadStatic] static Size lastSize;
#endif
        internal static DroneReading Read(Bitmap panel) {
            if(Font.Value==null) return null;
            var f=new DroneFont(panel,Font.Value);
#if ROW_TEST || TRIO_FIELD
            // Cache only positions. Revalidate both headers and reread all counts on each frame.
            var a=lastBay;var b=lastSpace;
            lastBay=lastSpace=null;
            if(a.HasValue && b.HasValue && lastSize==panel.Size &&
               f.Match("bay",a.Value.X,a.Value.Y) && f.Match("space",b.Value.X,b.Value.Y)){
                var current=f.ReadRows(panel,a.Value,b.Value);
                lastBay=a;lastSpace=b;
                return current;
            }
#endif
            var bay=f.Locate("bay");var space=f.Locate("space");
            if(!bay.HasValue && !space.HasValue) return null;
            Require(bay.HasValue && space.HasValue);
            var reading=f.ReadRows(panel,bay.Value,space.Value);
#if ROW_TEST || TRIO_FIELD
            lastBay=bay;lastSpace=space;lastSize=panel.Size;
#endif
            return reading;
        }
        DroneReading ReadRows(Bitmap panel,Point bay,Point space){
            Require(bay.X==space.X && space.Y>=bay.Y+Height);
            int x=bay.X+font["bay"].Width,y=bay.Y;
            int n=Digit(x,y);
            bool one=Match("end1",x+6,y),two=Match("end2",x+13,y);
            Require(one!=two);
            if(two) n=n*10+Digit(x+7,y);
            x=space.X+font["space"].Width;y=space.Y;
            Require(Match("slash",x+5,y) && Match("endSpace",x+17,y));
            int count=Digit(x,y),limit=Digit(x+11,y);
            Require(limit>0 && count<=limit);
            bool empty=Match("empty",space.X-30,y+20);
            Require(!empty || count==0);
            var d=new DroneReading{Bay=n,Space=count,Limit=limit,Empty=empty,Compact=true,
                Lines=new string[0],RedPixels=new int?[0],States=new string[0]};
            if(count==0) return d;
            // Read only the rows below Space. A hover legend is not a drone.
            int top=y+Height,height=Math.Min(h-top,32*count+8);
            if(height<Height) return d;
            using(var rows=panel.Clone(new Rectangle(0,top,w,height),PixelFormat.Format32bppRgb)){
                ScanText.Word[] words=null;
                var lines=new List<string>();var damage=new List<int?>();var states=new List<string>();
                for(int j=0;j<count;j++){
                    int row=y+26+32*j;
                    if(row+Height>h) break;
                    // The suffix directly after the name distinguishes Warrior I from II.
                    bool icon=Match("idleIcon",space.X-31,row);
                    string state=DroneReading.State(panel,space.X-31,row,space.X+12);
                    string label;
                    if(icon && Match("Warrior I",space.X+12,row) && Match("idle",space.X+59,row)){
                        label="Warrior I Idle";
                    }else{
                        if(words==null) words=ScanText.Words(rows,3,55);
                        label=string.Join(" ",words.Where(a=>Math.Abs(top+a.y-row)<=7 && a.x>=space.X+8)
                            .OrderBy(a=>a.x).Select(a=>a.s));
                    }
                    states.Add(state);
                    lines.Add(label);
                    damage.Add(DroneReading.Red(panel,row));
                }
                d.Lines=lines.ToArray();d.RedPixels=damage.ToArray();d.States=states.ToArray();
                d.Idle=states.Contains("idle");
                d.Outside=DroneReading.OutsideRange(d.Lines);
            }
            return d;
        }
    }
}
#endif
