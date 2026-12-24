using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Tesseract;

namespace EveOS {
    // Offline only. Compile the production digit reader, without any capture or input code.
    static class RadialBench {
        const string Cache="bin/motion-ocr/";
        const int X=1746, Width=50, Height=17;
        static readonly string[] Methods={"current","raw","gray","binary","split","tight","guarded","fallback"};
        static readonly int[] Slots={43,36,30,21};
        static readonly Regex Number=new Regex(@"^-?(?:0|[1-9][0-9]{0,3}|[1-9],[0-9]{3})$",RegexOptions.CultureInvariant);
        sealed class Result {
            internal string Set, Source, Method, Text;
            internal int Row, Truth;
            internal int? Value;
            internal float? Confidence;
            internal List<double> Ms=new List<double>();
            internal bool Wrong { get {return Value.HasValue && Value!=Truth;} }
            internal bool Reversed { get {return Wrong && Truth!=0 && Value!=0 && Math.Sign(Value.Value)!=Math.Sign(Truth);} }
            internal string Line(){
                return String.Join(",",Set,Source,Row,Truth,Method,"\""+Text.Replace("\"","\"\"")+"\"",Value,
                    Confidence,Ms.Average().ToString("F4"),Value==Truth?"correct":Reversed?"sign":Wrong?"wrong":"missing");
            }
        }
        // Validate the prefix independently of Tesseract. Count tall strokes in the
        // right-aligned compact layout. A faint/partial sign means an abstention.
        static bool Prefix(Bitmap b,int y,out int start,out int digits,out int sign){
            start=Width; digits=0; sign=1;
            Func<int,int,int> ink=(x,j)=>b.GetPixel(X+x,y+j).G-b.GetPixel(X,y+j).G;
            foreach(int slot in Slots){
                int lines=0;
                for(int j=-5;j<=5;j++){
                    for(int i=slot;i<slot+5;i++)if(ink(i,j)>42){lines++;break;}
                }
                if(lines<5)break;
                start=slot;
                digits++;
            }
            if(digits==0)return false;
            int height=0,width=0,peak=0;
            for(int j=-5;j<=5;j++){
                int row=0;
                for(int i=0;i<start-1;i++){
                    int v=ink(i,j);
                    if(i<start-6 && v>42)return false;
                    if(i<start-5)continue;
                    peak=Math.Max(peak,v);
                    if(v>48)row++;
                }
                if(row>0)height++;
                width=Math.Max(width,row);
            }
            if(peak<22)return true;
            if(width<3 || height>3)return false;
            sign=-1;
            return true;
        }
        static Bitmap Prepare(Bitmap b,int y,string method,int start){
            if(method=="raw")return b.Clone(new Rectangle(X,y-8,Width,Height),System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            using(var ink=new Bitmap(Width,Height)){
                for(int j=0;j<Height;j++){
                    int bg=b.GetPixel(X,y+j-8).G;
                    for(int i=0;i<Width;i++){
                        int v=i<start?0:Math.Max(0,b.GetPixel(X+i,y+j-8).G-bg);
                        int gray=255-(method=="binary"?(v>=70?255:0):Math.Min(255,2*v));
                        ink.SetPixel(i,j,Color.FromArgb(gray,gray,gray));
                    }
                }
                bool tight=method=="tight";
                int w=tight?(Width-start+1)*6:Width*4;
                var scaled=new Bitmap(w+32,Height*4+32);
                using(var g=Graphics.FromImage(scaled)){
                    g.Clear(Color.White);
                    g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode=PixelOffsetMode.Half;
                    int left=tight?start-1:0;
                    g.DrawImage(ink,new Rectangle(16,16,w,Height*4),left,0,Width-left,Height,GraphicsUnit.Pixel);
                }
                return scaled;
            }
        }
        static void Read(TesseractEngine engine, Bitmap frame, Result r){
            r.Confidence=null;
            if(r.Method=="current" || r.Method=="fallback"){
                r.Value=CombatNumbers.Radial(frame,r.Row);
                r.Text=r.Value.ToString();
                if(r.Method=="current" || r.Value.HasValue)return;
            }
            int start=0,digits=0,sign=1;
            bool separate=r.Method=="split" || r.Method=="tight";
            bool guard=r.Method=="guarded" || r.Method=="fallback";
            if((separate || guard) && !Prefix(frame,r.Row,out start,out digits,out sign)){
                r.Text="";r.Value=null;return;
            }
            using(var image=Prepare(frame,r.Row,r.Method,separate?start:0))
            using(var pix=PixConverter.ToPix(image))
            using(var page=engine.Process(pix,r.Method=="tight"?PageSegMode.RawLine:PageSegMode.SingleLine)){
                r.Text=page.GetText().Trim().Replace("\n"," ").Replace("\r"," ");
                r.Confidence=page.GetMeanConfidence();
                r.Value=Number.IsMatch(r.Text)?int.Parse(r.Text.Replace(",",""),CultureInfo.InvariantCulture):(int?)null;
                if(separate){
                    if(r.Text.Contains("-") || r.Text.Replace(",","").Length!=digits || (r.Value==0 && sign<0))r.Value=null;
                    else r.Value*=sign;
                }
                // Keep the minus in the OCR image and require agreement with the pixels.
                // An untrusted reading is discarded, never repaired or replaced with zero.
                if(guard && r.Value.HasValue && (r.Confidence<=0 || (r.Value<0?-1:1)!=sign ||
                    Math.Abs(r.Value.Value).ToString().Length!=digits))r.Value=null;
            }
        }
        static void Measure(TesseractEngine engine,Bitmap frame,Result r,int repeats){
            for(int i=0;i<repeats;i++){
                var previous=r.Value;
                var clock=Stopwatch.StartNew();
                Read(engine,frame,r);
                clock.Stop();
                r.Ms.Add(clock.Elapsed.TotalMilliseconds);
                if(i>0 && r.Value!=previous)throw new Exception("Inconsistent repeated reading "+r.Source+" "+r.Row);
            }
        }
        static void Report(IEnumerable<Result> data,string name){
            foreach(string method in Methods){
                var rows=data.Where(r=>r.Method==method).ToArray();
                if(rows.Length==0)continue;
                var ms=rows.SelectMany(r=>r.Ms).OrderBy(v=>v).ToArray();
                Console.WriteLine("{0,-8} {1,-8} n={2} correct={3} missing={4} wrong={5} reversed={6} median={7:F3}ms p95={8:F3}ms",
                    name,method,rows.Length,rows.Count(r=>r.Truth==r.Value),rows.Count(r=>!r.Value.HasValue),
                    rows.Count(r=>r.Wrong),rows.Count(r=>r.Reversed),ms[(ms.Length-1)/2],ms[(int)Math.Ceiling(ms.Length*.95)-1]);
            }
        }
        static Bitmap Load(string[] item){
            var frame=new Bitmap(1920,1008);
            using(var crop=new Bitmap(item[1])){
                // Preserve exact glyph pixels even when the saved crop is 120 DPI and the canvas 96.
                int left=int.Parse(item[2]), top=int.Parse(item[3]);
                for(int y=218;y<=272;y++)for(int x=X;x<X+Width;x++)
                    frame.SetPixel(x,y,crop.GetPixel(x-left,y-top));
            }
            return frame;
        }
        static void Benchmark(string[] args){
            int repeats=int.Parse(args[1]);
            var source=File.ReadAllLines(args[0]).Skip(1).Select(line=>line.Split(',')).ToArray();
            if(source.Select(r=>r[1]).Distinct().Count()!=source.Length)throw new Exception("Duplicate source");
            var results=new List<Result>();
            TesseractEnviornment.CustomSearchPath=Path.GetFullPath(Cache+"package");
            CombatNumbers.Warm();
            var timer=Stopwatch.StartNew();
            string model=args[2];
            using(var engine=new TesseractEngine(Path.GetFullPath(Cache+(model=="best"?"best":"tessdata")),"eng",EngineMode.LstmOnly)){
                if(!engine.SetVariable("tessedit_char_whitelist","-0123456789,"))throw new Exception("Whitelist unavailable");
                engine.SetVariable("debug_file","NUL");
                Console.WriteLine("Tesseract {0}, {1}, init {2}ms, repeats {3}",engine.Version,model,timer.ElapsedMilliseconds,repeats);
                bool warm=false;
                foreach(var item in source){
                    using(var frame=Load(item)){
                        if(!warm){
                            foreach(var method in Methods)Read(engine,frame,new Result{Row=226,Method=method});
                            warm=true;
                        }
                        for(int i=0;i<3;i++)foreach(var method in Methods){
                            var r=new Result{Set=item[0],Source=item[1],Row=226+19*i,Truth=int.Parse(item[4+i]),Method=method};
                            Measure(engine,frame,r,repeats);
                            results.Add(r);
                        }
                    }
                }
            }
            foreach(var group in results.GroupBy(r=>r.Set))Report(group,group.Key);
            Report(results,"all");
            var gaps=results.Where(r=>r.Method=="current" && !r.Value.HasValue)
                .Select(r=>Tuple.Create(r.Source,r.Row)).ToList();
            Report(results.Where(r=>gaps.Contains(Tuple.Create(r.Source,r.Row))),"gaps");
            foreach(var cell in results.GroupBy(r=>Tuple.Create(r.Source,r.Row))){
                int? want=cell.Single(r=>r.Method=="current").Value??cell.Single(r=>r.Method=="guarded").Value;
                if(cell.Single(r=>r.Method=="fallback").Value!=want)throw new Exception("Unexpected fallback");
            }
            File.WriteAllLines(Cache+model+".csv",new[]{"set,image,y,truth,method,raw,value,confidence,mean_ms,result"}
               .Concat(results.Select(r=>r.Line())),Encoding.UTF8);
        }
        static void Main(string[] args){
            System.Threading.Thread.CurrentThread.CurrentCulture=CultureInfo.InvariantCulture;
            var package=Assembly.LoadFrom(Path.GetFullPath(Cache+"package/lib/net48/Tesseract.dll"));
            AppDomain.CurrentDomain.AssemblyResolve+=(sender,e)=>e.Name==package.FullName?package:null;
            Benchmark(args);
        }
    }
}
