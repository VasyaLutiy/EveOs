#if DSCAN
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Text.RegularExpressions;
using Windows.Media.Ocr;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace EveOS
{
    // A reference is learned only from an OCR-verified preview in this session.
    // Compare local horizontal contrast in both halves, not the panel background.
    sealed class ScanHeader
    {
        readonly Rectangle area;
        readonly int[] reference;
        internal ScanHeader(Bitmap panel,Rectangle title)
        {
            area=title;
            reference=Edges(panel);
        }
        int[] Edges(Bitmap panel)
        {
            var values=new int[area.Width*area.Height];
            for(int y=0;y<area.Height;y++) {
                int last=0;
                for(int x=0;x<area.Width;x++) {
                    var c=panel.GetPixel(area.X+x,area.Y+y);
                    int light=(c.R+2*c.G+c.B)/4;
                    if(x>0) values[y*area.Width+x]=light-last;
                    last=light;
                }
            }
            return values;
        }
        internal bool Matches(Bitmap panel)
        {
            if(!new Rectangle(Point.Empty,panel.Size).Contains(area)) return false;
            var sample=Edges(panel);
            for(int half=0;half<2;half++) {
                double xx=0,yy=0,xy=0;
                for(int i=0;i<sample.Length;i++) {
                    if((i%area.Width)*2/area.Width!=half) continue;
                    xx+=reference[i]*reference[i];
                    yy+=sample[i]*sample[i];
                    xy+=reference[i]*sample[i];
                }
                if(Math.Min(xx,yy)<sample.Length*16 || xy<0.94*Math.Sqrt(xx*yy)) return false;
            }
            return true;
        }
    }

    sealed class ScanText
    {
        internal string HeaderMethod;
        internal ScanHeader Reference;
        internal string[] Rows;
        internal bool Empty;
        internal bool Angle360;
        internal string AngleMethod;
        internal string[] Hits;
        internal string Signature;
        internal string RawSignature;
        internal string[] Types,TypeOcr;
        internal bool HeaderExcluded;
        internal string[] Keys { get { return Types??Rows; } }
        internal string Basis { get { return Empty?"empty":Types!=null?"type":"text"; } }
        internal sealed class Word { public double x,y,right; public string s; }
        static string Clean(string text) { return Regex.Replace(text.ToLowerInvariant(),@"[^a-z0-9]",""); }
        static string Key(string[] rows) { return String.Join("|",rows.Select(Clean).OrderBy(s=>s,StringComparer.Ordinal)); }
        // Only label a close, unambiguous match. Do not fuzzy-match short threat names.
        static readonly string[] references={"Wetu Mobile Depot","Packrat Mobile Trac","Blinding Damavik","Blinding Kikimora","Astero"};
        static int Distance(string a,string b)
        {
            int[] row=Enumerable.Range(0,b.Length+1).ToArray();
            for(int i=1;i<=a.Length;i++) {
                int diagonal=row[0]; row[0]=i;
                for(int j=1;j<=b.Length;j++) {
                    int above=row[j];
                    row[j]=Math.Min(Math.Min(above,row[j-1])+1,diagonal+(a[i-1]==b[j-1]?0:1));
                    diagonal=above;
                }
            }
            return row[b.Length];
        }
        internal static string Match(string text)
        {
            string s=Clean(text);
            // Common glyph substitutions only inside this known two-word pattern.
            if(Regex.IsMatch(s,@"^[b8][bli1]{1,2}nd[it]ng[do]a(m|rn)av[il]k$")) return "Blinding Damavik";
            if(s.Length<6 || s.Length>32) return text;
            string match=null;
            foreach(string name in references) {
                string key=Clean(name);
                int limit=key.Length<10?0:3;
                if(Math.Abs(s.Length-key.Length)>limit || Distance(s,key)>limit) continue;
                if(match!=null) return text;
                match=name;
            }
            return match??text;
        }
        internal string[] AddedSince(ScanText prior)
        {
            var remaining=(prior==null?new string[0]:prior.Keys).Select(Clean).ToList();
            return Keys.Where(t=>!remaining.Remove(Clean(t))).Take(12)
                .Select(t=>t.Substring(0,Math.Min(t.Length,120))).ToArray();
        }
        internal static ScanText Parse(string[] rows)
        {
            var clean=rows.Select(r=>Regex.Replace(r.ToLowerInvariant(),@"[^a-z0-9]","")).Where(r=>r.Length>0).ToArray();
            bool empty=clean.Length==1 && clean[0]=="noscanresults";
            string signature=String.Join("|",clean.OrderBy(s=>s,StringComparer.Ordinal));
            return new ScanText {Rows=empty?new string[0]:rows,Empty=empty,Signature=signature,RawSignature=signature,
                Hits=new[]{"Sabre","Combat Scanner Probe"}.Where(h=>signature.Contains(h.Replace(" ","").ToLowerInvariant())).ToArray()};
        }
        internal static Word[] Words(Bitmap panel,int zoom,int bias)
        {
            var engine=OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("en-US"));
            if(engine==null) throw new InvalidOperationException("english_ocr_missing");
            using(var enlarged=new Bitmap(panel.Width*zoom,panel.Height*zoom,PixelFormat.Format32bppArgb))
            using(var data=new SoftwareBitmap(BitmapPixelFormat.Bgra8,enlarged.Width,enlarged.Height,BitmapAlphaMode.Ignore))
            using(var writer=new DataWriter())
            {
                using(var g=Graphics.FromImage(enlarged))
                    g.DrawImage(panel,0,0,enlarged.Width,enlarged.Height);
                var pixels=new byte[enlarged.Width*enlarged.Height*4];
                var bits=enlarged.LockBits(new Rectangle(Point.Empty,enlarged.Size),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
                try { Marshal.Copy(bits.Scan0,pixels,0,pixels.Length); }
                finally { enlarged.UnlockBits(bits); }
                for(int i=0;i<pixels.Length;i+=4)
                {
                    int light=(pixels[i]+2*pixels[i+1]+pixels[i+2])/4;
                    pixels[i]=pixels[i+1]=pixels[i+2]=(byte)(255-Math.Min(255,Math.Max(0,(light-bias)*3)));
                }
                writer.WriteBytes(pixels);
                data.CopyFromBuffer(writer.DetachBuffer());
                var op=engine.RecognizeAsync(data);
                var sw=Stopwatch.StartNew();
                while(op.Status==Windows.Foundation.AsyncStatus.Started)
                {
                    if(sw.ElapsedMilliseconds>2500) { op.Cancel(); throw new InvalidOperationException("ocr_timeout"); }
                    Thread.Sleep(5);
                }
                return op.GetResults().Lines.SelectMany(line=>line.Words)
                    .Select(w=>new Word{x=w.BoundingRect.X/zoom,y=w.BoundingRect.Y/zoom,
                        right=(w.BoundingRect.X+w.BoundingRect.Width)/zoom,s=w.Text}).OrderBy(w=>w.y).ToArray();
            }
        }
        static Rectangle LocateTitle(Word[] words)
        {
            var top=words.Where(w=>w.y<23).OrderBy(w=>w.x).ToArray();
            for(int start=0;start<top.Length;start++) {
                string text="";
                for(int end=start;end<top.Length && text.Length<18;end++) {
                    text+=Clean(top[end].s);
                    if(text=="directionalscanner")
                        return Rectangle.FromLTRB((int)top[start].x,0,(int)Math.Ceiling(top[end].right),23);
                }
            }
            return Rectangle.Empty;
        }
        // Small, dim UI lettering loses strokes when the client is downscaled.
        // Restore local contrast before OCR, but keep the full title requirement.
        static Rectangle SmallTitle(Bitmap panel)
        {
            int width=Math.Min(150,panel.Width),height=Math.Min(24,panel.Height);
            using(var edge=new Bitmap(width,height,PixelFormat.Format32bppArgb)){
                for(int y=0;y<height;y++)for(int x=0;x<width;x++){
                    int v=panel.GetPixel(x,y).G;
                    int mean=(panel.GetPixel(Math.Max(0,x-1),y).G+panel.GetPixel(Math.Min(x+1,panel.Width-1),y).G+
                        panel.GetPixel(x,Math.Max(0,y-1)).G+panel.GetPixel(x,Math.Min(y+1,panel.Height-1)).G)/4;
                    int level=Math.Min(255,Math.Max(0,2*v-mean));
                    edge.SetPixel(x,y,Color.FromArgb(level,level,level));
                }
                var title=LocateTitle(Words(edge,3,25));
                return title.IsEmpty?LocateTitle(Words(edge,4,15)):title;
            }
        }
        static bool FullAngle(string line)
        {
            // Windows OCR can read the zero as Ø and the degree sign as a trailing zero.
            return Regex.IsMatch(line,@"angle:?36[0oø]0?(?![0-9])",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        }
        static bool ReadAngle(Bitmap panel,Word[] words,out string method)
        {
            string footer=String.Concat(words.Where(w=>w.y>=panel.Height-52).OrderBy(w=>w.x).Select(w=>w.s));
            method="ocr";
            if(FullAngle(footer))return true;
            method="unconfirmed";
            if(Regex.IsMatch(footer,@"angle:?(?:180|90|60|30|15|5)0?(?![0-9])",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
                return false;
            // Independently re-read the controls in the same frame. Do not
            // assume that a preview's angle continues to apply after a change.
            using(var controls=panel.Clone(new Rectangle(0,panel.Height-52,panel.Width,32),PixelFormat.Format32bppArgb)){
                string line=String.Concat(Words(controls,3,25).OrderBy(w=>w.x).Select(w=>w.s));
                if(!FullAngle(line))return false;
                method="controls_ocr";return true;
            }
        }
        internal static ScanText Read(Bitmap panel,bool extractTypes=true,ScanHeader reference=null,bool learn=false)
        {
                var words=Words(panel,3,35);
                string method="ocr";
                var title=LocateTitle(words);
                if(title.IsEmpty && !learn && reference!=null && reference.Matches(panel)){
                    method="preview_match";
                } else if(title.IsEmpty) {
                    method="strip_ocr";
                    using(var strip=panel.Clone(new Rectangle(0,0,Math.Min(150,panel.Width),25),PixelFormat.Format32bppArgb))
                        title=LocateTitle(Words(strip,4,0));
                    if(title.IsEmpty){
                        method="contrast_ocr";
                        title=SmallTitle(panel);
                    }
                    if(title.IsEmpty)throw new InvalidOperationException("dscan_header_missing");
                }
                var body=words.Where(w=>w.y>=49 && w.y<panel.Height-52).ToList();
                var rows=new System.Collections.Generic.List<string>();
                var levels=new System.Collections.Generic.List<double>();
                Rectangle column=Rectangle.Empty;
                bool excluded=false;
                while(body.Count>0)
                {
                    double edge=body[0].y+8;
                    var line=body.TakeWhile(w=>w.y<edge).OrderBy(w=>w.x).ToArray();
                    body.RemoveAll(w=>w.y<edge);
                    if(rows.Count==0 && !excluded && edge<80) {
                        var name=line.FirstOrDefault(w=>Clean(w.s)=="name");
                        var type=line.FirstOrDefault(w=>Regex.IsMatch(Clean(w.s),"^t[yu]pe$"));
                        var dist=line.FirstOrDefault(w=>Clean(w.s)=="distance");
                        if((name!=null?1:0)+(type!=null?1:0)+(dist!=null?1:0)>=2) {
                            excluded=true;
                            if(type!=null && dist!=null && dist.x-type.x>=36 && (name==null || name.x<type.x)) {
                                int top=(int)edge+4;
                                column=Rectangle.FromLTRB(Math.Max(0,(int)type.x-3),top,(int)dist.x-3,panel.Height-56);
                            }
                            continue;
                        }
                    }
                    levels.Add(edge-8);
                    rows.Add(String.Join(" ",line.Select(w=>w.s)));
                }
                var result=Parse(rows.ToArray());
                result.HeaderMethod=method;
                if(learn && title.Width>=48 && title.Width<=220 && new Rectangle(Point.Empty,panel.Size).Contains(title))
                    result.Reference=new ScanHeader(panel,title);
                result.HeaderExcluded=excluded;
                if(extractTypes && !result.Empty && rows.Count>0 && column.Height>0 && column.Width<=1000) {
                    using(var crop=panel.Clone(column,PixelFormat.Format32bppArgb)) {
                        var cells=Words(crop,4,55);
                        var types=levels.Select(y=>{
                            var isolated=String.Join(" ",cells.Where(w=>Math.Abs(w.y+column.Y-y)<7.5)
                                .OrderBy(w=>w.x).Select(w=>w.s));
                            // A tight crop can lose glyphs on sparse panels. Keep the same
                            // column boundaries when falling back to full-panel OCR.
                            string original=String.Join(" ",words.Where(w=>w.x>=column.Left && w.x<column.Right &&
                                Math.Abs(w.y-y)<7.5).OrderBy(w=>w.x).Select(w=>w.s));
                            if(Clean(isolated).Length==0 || Clean(original)=="sabre" ||
                                Clean(original).Contains("combatscannerprobe")) return original;
                            return isolated;
                        }).ToArray();
                        if(types.All(t=>Clean(t).Length>0)) {
                            result.TypeOcr=types;
                            result.Types=types.Select(Match).ToArray();
                            result.Signature=Key(result.Types);
                            result.Hits=Parse(types).Hits;
                        }
                    }
                }
                result.Angle360=ReadAngle(panel,words,out result.AngleMethod);
                return result;
        }
    }
}
#endif
