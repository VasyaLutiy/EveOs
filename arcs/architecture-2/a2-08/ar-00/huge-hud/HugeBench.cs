using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Diagnostics;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Tesseract;

namespace EveOS {
    static partial class HugeBench {
        const string Cache="bin/motion-ocr/";
        static string Root;
        static void Main(string[] args){
            System.Threading.Thread.CurrentThread.CurrentCulture=CultureInfo.InvariantCulture;
            Root=args[0];
            var lib=Assembly.LoadFrom(Path.GetFullPath(Cache+"package/lib/net48/Tesseract.dll"));
            AppDomain.CurrentDomain.AssemblyResolve+=(s,e)=>e.Name==lib.FullName?lib:null;
            try{
                if(args.Length==4){Prepare();ShadowPanel(args[3]);}
                else Run(int.Parse(args[1]),args[2]=="1");
            }
            catch(InvalidDataException error){Console.Error.WriteLine(error.Message);Environment.ExitCode=1;}
        }
        static string FileName(string id,string part){return Path.Combine(Root,"samples",id+"-"+part+".png");}
        sealed class Raster {
            internal int w,h;
            internal int[] p;
            internal Raster(int width,int height){w=width;h=height;p=new int[w*h];}
            internal Raster(Bitmap b){
                w=b.Width;h=b.Height;p=new int[w*h];
                var pixels=b.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
                try{
                    for(int j=0;j<h;j++)System.Runtime.InteropServices.Marshal.Copy(
                        IntPtr.Add(pixels.Scan0,pixels.Stride*j),p,j*w,w);
                }finally{b.UnlockBits(pixels);}
            }
            internal int G(int x,int y){return (p[y*w+x]>>8)&255;}
            internal int R(int x,int y){return (p[y*w+x]>>16)&255;}

        }
        sealed class Header {
            internal string Name;
            internal int Row,Left;
            internal double Score;
            internal Raster Template;
            readonly List<Point> strokes=new List<Point>();
            internal Header(string sample,int y,int x){
                Name=sample;Row=y;Left=x;
                using(var b=new Bitmap(FileName(sample,"panel")))Template=new Raster(b);
                for(int i=34;i<520;i+=8){
                    int at=-25;
                    for(int j=-24;j<=-14;j++)
                        if(Template.G(x+i,y+j)>Template.G(x+i,y+at))at=j;
                    if(Template.G(x+i,y+at)>65)strokes.Add(new Point(i,at));
                }
            }
            // Match headings, never use the object row, speed or name as the calibration anchor.
            internal double Match(Raster image,int x,int y){
                int hits=0;
                foreach(var p in strokes)if(image.G(x+p.X,y+p.Y)>52)hits++;
                if(hits*2<strokes.Count)return 0;
                return MatchArea(image,x,y,34,520);
            }
            internal double MatchArea(Raster image,int x,int y,int from,int to){
                double sum=0,aa=0,bb=0;
                for(int j=-25;j<=-14;j++)for(int i=from;i<to;i+=2){
                    double a=Math.Max(0,Template.G(Left+i,Row+j)-20);
                    double b=Math.Max(0,image.G(x+i,y+j)-20);
                    sum+=a*b;aa+=a*a;bb+=b*b;
                }
                return sum/Math.Sqrt(Math.Max(aa*bb,1));
            }
            internal Header Find(Raster frame){
                var best=(Header)MemberwiseClone();
                for(int x=frame.w-551;x<=frame.w-534;x++)for(int y=34;y<=frame.h-9;y++){
                    if(x+20<0 || x+523>=frame.w)continue;
                    // A large, flat area is never a heading.
                    if(frame.G(x+40,y-19)<35 && frame.G(x+101,y-19)<35 &&
                       frame.G(x+193,y-19)<35 && frame.G(x+377,y-19)<35)continue;
                    double s=Match(frame,x,y);
                    if(s>best.Score){best.Score=s;best.Row=y;best.Left=x;}
                }
                return best;
            }
        }
        static Header[] refs;
        static Header Locate(Raster p){
            var hit=refs.Select(h=>h.Find(p)).OrderByDescending(h=>h.Score).First();
            return hit.Score>=.85?hit:null;
        }
        // A narrower Name column moves the trailing headings, not the panel.
        // Keep the icon, distance and Selected Item anchored at their original X.
        // Never shift a numeric cell on the strength of the whole heading alone.
        static bool AlignedColumns(Raster b,Header hit){
            int dx=hit.Left,y=hit.Row;
            if(Math.Abs(dx)>4)return false;
            var h=refs.Single(r=>r.Name==hit.Name);
            // Exclude the sort arrow to the right of Distance.
            return h.MatchArea(b,0,y,34,80)>=.90 && h.MatchArea(b,0,y,98,146)>=.90 &&
                h.MatchArea(b,dx,y,184,298)>=.90 && h.MatchArea(b,dx,y,320,368)>=.90 &&
                h.MatchArea(b,dx,y,372,422)>=.90 && h.MatchArea(b,dx,y,426,520)>=.90;
        }
        static Point Ring(Raster b){return HudLocator.Find(b.p,b.w,b.h);}
        static TesseractEngine engine;
        static string OCR(Raster b,int x,int y,int w,int h,string chars,int floor=0,int zoom=4){
            if(x<0 || x+w>b.w || y<0 || y+h>b.h)return "";
            using(var img=new Bitmap(w,h))
            using(var high=new Bitmap(w*zoom+32,h*zoom+32)){
                int hits=0;
                for(int j=0;j<h;j++){
                    int bg=floor>0?floor:b.G(x,y+j);
                    for(int i=0;i<w;i++){
                        int d=Math.Max(0,b.G(x+i,y+j)-bg);
                        if(d>55)hits++;
                        int v=255-Math.Min(255,2*d);
                        img.SetPixel(i,j,Color.FromArgb(v,v,v));
                    }
                }
                if(hits<80)return "";
                using(var g=Graphics.FromImage(high)){
                    g.Clear(Color.White);g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode=PixelOffsetMode.Half;
                    g.DrawImage(img,new Rectangle(16,16,w*zoom,h*zoom),0,0,w,h,GraphicsUnit.Pixel);
                }
                engine.SetVariable("tessedit_char_whitelist",chars);
                using(var pix=PixConverter.ToPix(high))
                using(var page=engine.Process(pix,PageSegMode.SingleLine))return page.GetText().Trim();
            }
        }
        static bool Red(Raster b,int x,int y){
            int hits=0;
            for(int j=-4;j<=3;j++)for(int i=18;i<=26;i++){
                if(b.R(x+i,y+j)>b.G(x+i,y+j)+45)hits++;
            }
            return hits>=5;
        }
        // Segment small right-aligned numeric cells. Absence of ink never means zero.
        sealed class Glyph {
            internal int x,y,w,h;
            internal double[] data;
            internal char label;
            internal string source;
            internal double Similarity(Glyph other){
                double dot=0;
                for(int i=0;i<data.Length;i++)dot+=data[i]*other.data[i];
                return dot;
            }
        }
        static List<Glyph> Split(Raster b,int x,int y,int w,int h,int floor=0,int threshold=60){
            var pieces=new List<Glyph>();
            if(x<0 || y<0 || x+w>b.w || y+h>b.h)return pieces;
            int[,] contrast=new int[w,h];
            int start=-1,lo=h,hi=-1;
            for(int i=0;i<=w;i++){
                bool stroke=false;
                if(i<w)for(int j=0;j<h;j++){
                    int bg=floor==0?b.G(x,y+j):floor;
                    int d=b.G(x+i,y+j)-bg;
                    contrast[i,j]=Math.Max(0,d-18);
                    if(d<threshold)continue;
                    stroke=true;lo=Math.Min(lo,j);hi=Math.Max(hi,j);
                }
                if(stroke){if(start==-1)start=i;continue;}
                if(start<0)continue;
                var g=new Glyph{x=x+start,y=y+lo,w=i-start,h=hi-lo+1,data=new double[8*12]};
                double norm=0;
                for(int a=0;a<8;a++)for(int c=0;c<12;c++){
                    double u=start+(g.w-1)*a/7.0,v=lo+(g.h-1)*c/11.0;
                    int l=(int)u,r=Math.Min(i-1,l+1),t=(int)v,bt=Math.Min(hi,t+1);
                    double f=u-l,z=v-t;
                    double d=(1-z)*((1-f)*contrast[l,t]+f*contrast[r,t])
                            +z*((1-f)*contrast[l,bt]+f*contrast[r,bt]);
                    g.data[a*12+c]=d; norm+=d*d;
                }
                norm=Math.Sqrt(norm);
                for(int k=0;k<g.data.Length;k++)g.data[k]/=norm;
                pieces.Add(g);
                start=-1;lo=h;hi=-1;
            }
            return pieces;
        }
        static List<Glyph> bank=new List<Glyph>();
        static void Train(){
            bank.Clear();
            foreach(string line in File.ReadLines(Path.Combine(Root,"../radial-ocr/rows.csv")).Skip(1)){
                var fields=line.Split(',');
                using(var im=new Bitmap(fields[1])){
                    var b=new Raster(im);
                    for(int i=0;i<3;i++){
                        int left=1746-int.Parse(fields[2]),row=226+19*i-int.Parse(fields[3]);
                        string gold=Math.Abs(int.Parse(fields[4+i])).ToString();
                        var digits=Split(b,left,row-7,50,15).Where(g=>g.h>=6).ToArray();
                        if(digits.Length!=gold.Length || digits.Any(g=>g.w<3 || g.w>7))continue;
                        for(int k=0;k<digits.Length;k++){
                            digits[k].label=gold[k];digits[k].source=fields[1];bank.Add(digits[k]);
                        }
                    }
                }
            }
            Console.Error.WriteLine("archive bank {0} digits",bank.Count);
        }
        // Explicit unit profiles. Only the suffix is used, never the value beside it.
        static Glyph[] panelKm;
        static Glyph hudKm;
        static Glyph Unit(string id,string part,int x,int y,int floor,int threshold){
            using(var im=new Bitmap(FileName(id,part)))
                return Split(new Raster(im),x,y,20,15,floor,threshold).Single();
        }
        static void Prepare(){
            Train();
            refs=new[]{new Header("U6",77,0),new Header("U2",218,0),new Header("G",229,0),new Header("P00",229,0)};
            panelKm=new[]{Unit("G","panel",73,222,0,52),Unit("U6","panel",73,70,0,52),
                          Unit("U2","panel",245,39,13,52)};
            hudKm=Unit("U2","hud",287,72,85,42);
        }
        static bool Km(Glyph g,params Glyph[] units){
            return g.w>=12 && g.w<=17 && g.h>=8 && g.h<=12 && units.Any(u=>u.Similarity(g)>=.92);
        }
        static char Digit(Glyph g,bool candidate,Glyph extraZero=null){
            if(g.w<3 || g.w>7 || g.h<7 || g.h>12)return '?';
            var best=new double[10];
            if(extraZero!=null)best[0]=g.Similarity(extraZero);
            foreach(var t in bank){
                int n=t.label-'0';
                best[n]=Math.Max(best[n],t.Similarity(g));
            }
            int index=Array.IndexOf(best,best.Max());
            double score=best[index];
            best[index]=0;
            return (candidate || score>=.94) && score-best.Max()>=.003 ? (char)('0'+index) : '?';
        }
        static string Number(List<Glyph> glyphs,bool signed=false,bool fractional=false,bool candidate=false,Glyph finalZero=null){
            if(glyphs.Count==0)return "";
            int mid=(glyphs.Max(g=>g.y+g.h)+glyphs.Min(g=>g.y))/2;
            string value="";
            foreach(var g in glyphs){
                if(g.h<=2 && g.w>=3 && g.w<=7 && Math.Abs(g.y-mid)<=2 && signed && value=="")value+="-";
                else if(g.w<=3 && g.h<=4 && g.y>=mid+1)value+=fractional && g.h<=2?".":",";
                else value+=Digit(g,candidate,g==glyphs.Last()?finalZero:null);
            }
            if(!Regex.IsMatch(value,@"^-?(?:[0-9]{1,3}(?:,[0-9]{3})?|[0-9]{1,3}\.[0-9])$"))return "";
            return value.Replace(",","");
        }
        // A blurred minus can touch the first digit. Only accept a split of
        // that first component, preserving both its extent and every later cell.
        static string JoinedMinus(Raster b,int x,int row,int width,List<Glyph> original){
            if(original[0].w<=7)return "";
            string agreed="";
            int votes=0;
            foreach(int threshold in new[]{40,50,70,80}){
                var run=Split(b,x,row-7,width,15,0,threshold);
                string check=Number(run,true);
                if(check=="")continue;
                if(!check.StartsWith("-") || (agreed!="" && check!=agreed) ||
                    run.Count!=original.Count+1 || run[1].h<7)return "";
                for(int i=0;i<original.Count;i++){
                    var old=original[i];
                    var left=run[i==0?0:i+1];
                    var right=run[i+1];
                    if(Math.Abs(left.x-old.x)>1 || Math.Abs(right.x+right.w-old.x-old.w)>1)return "";
                }
                agreed=check;
                votes++;
            }
            return votes>=2?agreed:"";
        }
        // A dim edge can change a glyph's bounding box. A weak result needs
        // two strong confirmations. Reject a conflict unless the original
        // reading wins a majority of legible variants. Never replace a number
        // with a different one, including a change of sign.
        static string Cell(Raster b,int x,int row,int width,bool radial,int right=0,Glyph finalZero=null){
            var original=Split(b,x,row-7,width,15);
            if(original.Count==0)return "";
            var last=original.Last();
            if(right!=0 && Math.Abs(last.x+last.w-right)>2)return "";
            string value=Number(original,radial,finalZero:finalZero);
            string candidate=value!=""?value:Number(original,radial,false,true,finalZero);
            if(candidate=="")return radial?JoinedMinus(b,x,row,width,original):"";
            int agree=value==""?0:1,disagree=0;
            foreach(int threshold in new[]{40,50,70,80}){
                var run=Split(b,x,row-7,width,15,0,threshold);
                string check=Number(run,radial,finalZero:finalZero);
                if(check=="")continue;
                if(check!=candidate){disagree++;continue;}
                if(run.Count!=original.Count)continue;
                bool aligned=true;
                for(int i=0;i<run.Count;i++){
                    int start=run[i].x-original[i].x;
                    int end=start+run[i].w-original[i].w;
                    if(Math.Abs(start)>1 || Math.Abs(end)>1)aligned=false;
                }
                if(aligned)agree++;
            }
            if(value=="" && (agree<2 || disagree>0))return "";
            return agree>disagree?candidate:"";
        }
        // Diagnostic only. This never supplies a value to the selector.
        internal static string RadialGap(Bitmap panel,int row,int dx=0){
            var b=new Raster(panel);
            var run=Split(b,370+dx,row-7,52,15);
            if(run.Count==0)return "no_ink";
            if(Math.Abs(run.Last().x+run.Last().w-418-dx)>2)return "alignment";
            if(run.Any(g=>g.w>7))return "joined_glyphs";
            if(Number(run,true,false,true)=="")return "unclassified_or_format";
            return "no_consensus";
        }
        static string Distance(Raster b,int x,int row){
            // Check the unit before interpreting any distance. JPEG ringing can add one dim edge.
            foreach(int threshold in new[]{60,76}){
                var suffix=Split(b,x+73,row-7,22,15,0,threshold);
                if(suffix.Count==1 && Km(suffix[0],panelKm))return Cell(b,x+31,row,42,false);
            }
            return "";
        }
        static string Selected(Raster b,int x,int row){
            var run=Split(b,x+220,row-178,55,16,13,52);
            if(run.Count<2 || !Km(run.Last(),panelKm))return "";
            return Number(run.Take(run.Count-1).ToList());
        }
        static string Velocity(Raster b,int x,int row,bool radial){
            return radial?Cell(b,x+370,row,52,true,x+418):Cell(b,x+319,row,48,false,x+363);
        }
        static string ShipSpeed(Raster b,Point c){
            // The black speed plate expands to the left when the rendered string gets longer.
            if(c.X<145)return "";
            int left=c.X-101;
            while(left>c.X-145 && b.G(left,c.Y+54)<32)left--;
            if(c.X-left<129 || c.X-left>=145)return "";
            return Number(Split(b,left+2,c.Y+55,c.X-99-left,14,10,49),false,true);
        }
        static string Setpoint(Raster b,Point c,int line){
            var run=Split(b,c.X,c.Y+line-7,128,15,85,42);
            if(run.Count<3 || !Km(run.Last(),hudKm))return "";
            int dash=run.FindLastIndex(g=>g.h<=2 && g.w>=3 && g.w<=7 && Math.Abs(g.y-c.Y-line)<=2);
            if(dash<0 || dash>=run.Count-2)return "";
            return Number(run.Skip(dash+1).Take(run.Count-dash-2).ToList());
        }
        static string Mode(Raster b,Point c){
            // The caption moves vertically when a second status icon appears.
            foreach(int dy in new[]{-230,-212}){
                string caption=OCR(b,c.X-121,c.Y+dy-12,242,24,"",92,3);
                if(caption=="Keeping at Range" || caption=="Orbiting")return caption;
            }
            return "";
        }
        static string[] Ship(Bitmap hud){
            if(hud==null)return new[]{"","","",""};
            var b=new Raster(hud);
            var c=Ring(b);
            if(c.IsEmpty)return new[]{"","","",""};
            string mode=Mode(b,c);
            string[] ranges=mode==""?new string[0]:new[]{-206,-188}.Select(dy=>Setpoint(b,c,dy)).Where(s=>s!="").ToArray();
            return new[]{c.X+"/"+c.Y,ShipSpeed(b,c),mode,ranges.Length==1?ranges[0]:""};
        }
        static string Starts(Raster b,Header a){
            var cols=new[]{34,99,189,257,326,374,429,a.Name=="G"?466:479,520};
            var starts=new List<string>();
            for(int i=1;i<cols.Length;i++){
                int left=a.Left+cols[i-1],right=a.Left+cols[i];
                while(left<right && !Enumerable.Range(a.Row-24,11).Any(y=>b.G(left,y)>65))left++;
                starts.Add(left==right?"?":left.ToString());
            }
            return string.Join("/",starts);
        }
        static List<string> Survey(string id,Bitmap panel,Bitmap hud,bool details){
            var b=new Raster(panel);var a=Locate(b);
            var rows=new List<string>();
            if(a==null)return rows;
            int x=a.Left,y=a.Row;
            string selected=Selected(b,x,y);
            string[] ship=Ship(hud);
            if(details)Console.WriteLine("{0} ref={1} score={2:F3} columns={3}",id,a.Name,a.Score,Starts(b,a));
            for(int row=y;row+8<b.h;row+=19){
                if(!Red(b,x,row))continue;
                string values=string.Join(",",id,x,row,Distance(b,x,row),Velocity(b,x,row,false),Velocity(b,x,row,true),selected,string.Join(",",ship));
                rows.Add(values);
                if(details)Console.WriteLine(values);
            }
            return rows;
        }
        static int? ReadInteger(string text){
            int value;
            return int.TryParse(text,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out value)
                ?(int?)value:null;
        }
        // Lab only. Exclude faint antialiasing before applying the existing silhouette test.
        // Read incoming brackets and selection on the untouched image.
        static NpcIcon ShadowShape(Bitmap frame,int y){
            var raw=OverviewSensor.Shape(frame,y);
            if(raw!=NpcIcon.Unknown)return raw;
            const int x=1398;
            int peak=0;
            for(int i=x-4;i<=x+4;i++)for(int j=y-3;j<=y+3;j++){
                var c=frame.GetPixel(i,j);
                peak=Math.Max(peak,c.R-Math.Max(c.G,c.B));
            }
            if(peak==0)return NpcIcon.Unknown;
            using(var mask=new Bitmap(x+6,11)){
                for(int i=x-4;i<=x+4;i++)for(int j=-5;j<=5;j++){
                    var c=frame.GetPixel(i,y+j);
                    if(2*(c.R-Math.Max(c.G,c.B))>=peak)mask.SetPixel(i,j+5,c);
                }
                return OverviewSensor.Shape(mask,5);
            }
        }
        static void CheckShadowShapes(){
            using(var b=new Bitmap(1920,1008)){
                using(var g=Graphics.FromImage(b)){
                    g.DrawRectangle(Pens.Red,1391,223,14,14);
                    foreach(var brush in new[]{Brushes.Black,Brushes.Red,Brushes.White}){
                        g.FillRectangle(brush,1394,227,9,7);
                        Require(ShadowShape(b,230)==NpcIcon.Unknown,"box");
                    }
                    g.FillRectangle(Brushes.Black,1394,227,9,7);
                    g.DrawPolygon(Pens.Red,new[]{new Point(1398,227),new Point(1394,232),new Point(1402,232)});
                    Require(ShadowShape(b,230)==NpcIcon.Unknown,"outline");
                    using(var players=new Bitmap("arcs/combat-reflexes/observer/field-20261222-132555-700/ov-000.png"))
                        for(int i=0;i<14;i++){
                            g.DrawImage(players,new Rectangle(1393,225,11,11),24,103+24*i,14,14,GraphicsUnit.Pixel);
                            Require(ShadowShape(b,230)==NpcIcon.Unknown,"player "+i);
                        }
                }
            }
        }
        internal static void PrepareShadow(string root){
            Root=root;
            Prepare();
        }
        internal static OverviewContact[] ShadowRows(Bitmap panel,out int? selectedKm){
            int? dx;
            return ShadowRows(panel,out selectedKm,out dx,0);
        }
        internal static OverviewContact[] ShadowRows(Bitmap panel,out int? selectedKm,out int? velocityDx,int readerVersion){
            selectedKm=null;
            velocityDx=null;
            using(var frame=new Bitmap(1920,1008)){
                Require(panel.Width==544 && panel.Height==610,"Expected Panel (1376,0,544,610)");
                var b=new Raster(panel);
                var a=Locate(b);
                if(a==null || a.Row<178 || (readerVersion>=3?!AlignedColumns(b,a):a.Left!=0))return null;
                velocityDx=a.Left;
                selectedKm=ReadInteger(Selected(b,0,a.Row));
                // The PNG may carry 120 dpi while the reconstruction uses 96 dpi.
                using(var g=Graphics.FromImage(frame))
                    g.DrawImage(panel,new Rectangle(1376,0,panel.Width,panel.Height),
                        0,0,panel.Width,panel.Height,GraphicsUnit.Pixel);
                var rows=new List<OverviewContact>();
                for(int y=a.Row;y+9<panel.Height;y+=19){
                    var icon=ShadowShape(frame,y);
                    bool selected=CombatVision.Highlight(frame,y);
                    if(icon==NpcIcon.Unknown && !selected && !Red(b,0,y))continue;
                    var c=new OverviewContact{Row=y,Icon=icon,Selected=selected,
                        Bracket=OverviewSensor.ReadBracket(frame,y)};
                    if(icon!=NpcIcon.Unknown){
                        if(readerVersion>=6)c.TypeMark=OverviewSensor.ReadType(frame,y);
                        int? km=ReadInteger(Distance(b,0,y));
                        if(km>0 && km<=500)c.Distance=km*1000;
#if MOTION_11D
                        else if(readerVersion>=5 && !km.HasValue)c.Distance=readerVersion>=6?Metres6(b,y):Metres(b,y);
#endif
                        c.Velocity=ReadInteger(Velocity(b,velocityDx.Value,y,false));
                        c.Radial=ReadInteger(Velocity(b,velocityDx.Value,y,true));
                    }
                    rows.Add(c);
                }
                return rows.ToArray();
            }
        }
        // Independent observation. Never infer continuous tracking from isolated screenshots.
        static TargetSelector.Decision ShadowPanel(string path){
            using(var panel=new Bitmap(path)){
                int? selectedKm;
                var contacts=ShadowRows(panel,out selectedKm);
                var decision=new TargetSelector().Observe(contacts,0);
                Console.WriteLine(Json.Encode(new {panel=Path.GetFileName(path),selectedKm,
                    shadow=decision.Report(contacts)}));
                return decision;
            }
        }
        static void Production(Bitmap panel,Bitmap hud){
            // Only these two ROIs have pixels. All measurements here are local to these ROIs.
            using(var frame=new Bitmap(1920,1008)){
                using(var g=Graphics.FromImage(frame)){
                    g.DrawImage(panel,1376,0,panel.Width,panel.Height);
                    g.DrawImage(hud,620,602,hud.Width,hud.Height);
                }
                var profile=HudProfile.Load();
                var h=ShipHud.Read(frame,profile,frame.Width/2+profile.Offset,frame.Height-profile.Bottom,120);
                var c=Ring(new Raster(hud));
                Console.WriteLine("Monitor at new center {0}",ShipHud.Read(frame,profile,620+c.X,602+c.Y,120).Reason);
                double confidence;
                Console.WriteLine("Monitor HUD {0}, legacy speed [{1}]",h.Reason,new SpeedReader().Read(frame,out confidence));
                foreach(int y in new[]{226,245,229,248})
                    Console.WriteLine("Legacy y={0} d=[{1}] v=[{2}] r=[{3}]",y,CombatNumbers.OverviewDistance(frame,y,true),
                                      CombatNumbers.OverviewSpeed(frame,y,true,false),CombatNumbers.OverviewSpeed(frame,y,true,true));
            }
        }
        static void Require(bool ok,string check){
            if(!ok)throw new InvalidDataException(check);
        }
        static void CheckArchive(){
            // Remove all digit templates from the image under test, including its other rows.
            var all=bank;
            int exact=0,wrong=0,missing=0,originalExact=0,originalWrong=0;
            foreach(string line in File.ReadLines(Path.Combine(Root,"../radial-ocr/rows.csv")).Skip(1)){
                var fields=line.Split(',');
                bank=all.Where(g=>g.source!=fields[1]).ToList();
                using(var im=new Bitmap(fields[1])){
                    var b=new Raster(im);
                    int left=1746-int.Parse(fields[2]);
                    for(int i=0;i<3;i++){
                        int row=226+19*i-int.Parse(fields[3]);
                        string expected=fields[4+i];
                        string original=Number(Split(b,left,row-7,52,15),true);
                        string result=Cell(b,left,row,52,true);
                        if(result=="")missing++;
                        else if(result==expected)exact++;
                        else {
                            wrong++;
                            Console.WriteLine("Archive mismatch {0} row={1}: {2} vs {3}",Path.GetFileName(fields[1]),i+1,result,expected);
                        }
                        if(original==expected)originalExact++;
                        else if(original!="")originalWrong++;
                    }
                }
            }
            bank=all;
            Console.WriteLine("Archive radial cells, source image excluded: single exact={0} wrong={1}, consensus exact={2} wrong={3} missing={4}",
                              originalExact,originalWrong,exact,wrong,missing);
            Require(wrong==0 && exact>=originalExact && exact>0,"archive regression");
        }
        static void CheckAnonymousRows(string[] expected){
            // Reread the moving series without the new header reference, Name or Type.
            var all=refs;
            refs=all.Where(r=>r.Name!="P00").ToArray();
            try{
                int count=0;
                foreach(var group in expected.Where(line=>line.StartsWith("P")).GroupBy(line=>line.Split(',')[0])){
                    using(var panel=new Bitmap(FileName(group.Key,"panel"))){
                        using(var g=Graphics.FromImage(panel))
                            g.FillRectangle(Brushes.Black,96,panel.Height-71,155,71);
                        var actual=Survey(group.Key,panel,null,false);
                        Func<string,string> numbers=row=>string.Join(",",row.Split(',').Skip(3).Take(3));
                        Require(group.Select(numbers).SequenceEqual(actual.Select(numbers)),"anonymous rows "+group.Key);
                        count+=actual.Count;
                    }
                }
                Console.WriteLine("PvE without Name/Type or new heading reference: {0} rows matched.",count);
            }finally{refs=all;}
        }
        static void Controls(){
            CheckShadowShapes();
            foreach(bool after in new[]{false,true}){
                var decision=ShadowPanel(Path.Combine(Root,"direct",after?"after.png":"before.png"));
                var rows=decision.Candidates.Select(c=>c.Contact).OrderBy(c=>c.Row).ToArray();
                Require(rows.Length==2 && rows.All(c=>c.Velocity==219 &&
                    c.Bracket==IncomingAggression.NoneObserved) && !rows[0].Selected &&
                    rows[1].Selected==after && rows[0].Distance==(after?111000:125000) &&
                    rows[1].Distance==(after?116000:127000) && rows[0].Radial==(after?-641:-83) &&
                    rows[1].Radial==(after?-531:-217),"DirectPilot observations");
                Require(!decision.Stable && decision.Reason=="watch" && decision.BandSignal==null &&
                    decision.Choice!=null && decision.Choice.Contact==rows[0],"isolated observation only");
            }
            using(var empty=new Bitmap(544,286)){
                var b=new Raster(empty);
                Require(Locate(b)==null && Ring(b).IsEmpty,"blank geometry");
                Require(Velocity(b,0,229,true)=="" && Velocity(b,0,229,false)=="" && Distance(b,0,229)=="","blank cells");
            }
            using(var old=new Bitmap(Path.Combine(Root,"../motion-15/before-panel.png"))){
                Require(Distance(new Raster(old),0,226)=="","metres misread as km");
            }
            using(var panel=new Bitmap(FileName("U2","panel"))){
                var b=new Raster(panel);
                Require(!Red(b,0,237),"empty row");
                for(int j=211;j<=225;j++)Array.Clear(b.p,b.w*j+74,18);
                Require(Distance(b,0,218)=="","missing unit");
                for(int j=211;j<=225;j++)Array.Clear(b.p,b.w*j+370,52);
                Require(Velocity(b,0,218,true)=="" && Velocity(b,0,218,false)=="213","missing radial must not use velocity");
            }
            using(var hud=new Bitmap(FileName("U2","hud"))){
                var b=new Raster(hud);
                var c=Ring(b);
                Require(!c.IsEmpty,"HUD anchor");
                // Counterfactual test. Duplicate the tens glyph in the units place, then remove km.
                for(int j=72;j<87;j++)Array.Copy(b.p,j*b.w+266,b.p,j*b.w+274,8);
                Require(Setpoint(b,c,-206)=="33","setpoint change");
                for(int j=72;j<87;j++)Array.Clear(b.p,j*b.w+287,22);
                Require(Setpoint(b,c,-206)=="","missing HUD unit");
                for(int j=335;j<360;j++)Array.Clear(b.p,j*b.w+86,46);
                Require(ShipSpeed(b,c)=="","blank speed");
            }
            Console.WriteLine("Negative and changed-value controls passed.");
        }
        static void Compare(string[] expected,List<string> actual){
            if(expected.SequenceEqual(actual))return;
            foreach(string row in expected.Except(actual))Console.Error.WriteLine("Expected "+row);
            foreach(string row in actual.Except(expected))Console.Error.WriteLine("Observed "+row);
            throw new InvalidDataException("OCR regression");
        }
        static void Replay(string[] expected){
            var gold=expected.Where(s=>s.StartsWith("G,")).ToArray();
            for(int i=1;i<=10;i++){
                string prefix="bin/huge-hud/live-"+i;
                using(var panel=new Bitmap(prefix+".png"))
                using(var hud=new Bitmap(prefix+"-1.png"))
                    Compare(gold,Survey("G",panel,hud,false));
            }
            Console.WriteLine("All 10 archived pairs match the stationary scene.");
        }
        static void Run(int repeat,bool archive){
            Prepare();
            TesseractEnviornment.CustomSearchPath=Path.GetFullPath(Cache+"package");
            string[] expected=File.ReadAllLines(Path.Combine(Root,"expected.csv")).Skip(1).ToArray();
            using(engine=new TesseractEngine(Path.GetFullPath(Cache+"best"),"eng",EngineMode.LstmOnly)){
                engine.SetVariable("debug_file","NUL");
                Controls();
                CheckArchive();
                CheckAnonymousRows(expected);
                var times=new List<double>();
                for(int i=0;i<repeat;i++){
                    var actual=new List<string>();
                    foreach(var f in Directory.GetFiles(Path.Combine(Root,"samples"),"*-panel.png").OrderBy(f=>f)){
                        string id=Path.GetFileName(f).Split('-')[0];
                        string h=FileName(id,"hud");
                        using(var panel=new Bitmap(f))
                        using(var hud=File.Exists(h)?new Bitmap(h):null){
                            var timer=Stopwatch.StartNew();
                            actual.AddRange(Survey(id,panel,hud,i==0));
                            timer.Stop();
                            if(i>0 && hud!=null)times.Add(timer.Elapsed.TotalMilliseconds);
                            if(i==0 && (id=="G" || id=="P09"))Production(panel,hud);
                        }
                    }
                    Compare(expected,actual);
                }
                if(archive)Replay(expected);
                times.Sort();
                if(times.Count>0)Console.WriteLine("Warm panel+HUD pairs n={0} p50={1:F1} ms p95={2:F1} ms",
                     times.Count,times[(times.Count-1)/2],times[(int)Math.Ceiling(.95*times.Count)-1]);
                Console.WriteLine("OK: {0} rows x {1} runs.",expected.Length,repeat);
            }
        }
    }
}
