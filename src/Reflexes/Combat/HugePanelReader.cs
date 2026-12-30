using System;
using System.IO;
using System.Drawing;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Header=EveOS.HugeOverview.Header;

namespace EveOS {
    // Pixel readers shared with the capture-only bench. No input capability.
    static partial class HugePanelReader {
        // MCP runs in the pilot workspace. Both the calibration tree and
        // the project-relative image names in rows.csv belong to this EXE.
        static readonly string ProjectDirectory=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,".."));
        static string Root;
        static string FileName(string id,string part){return Path.Combine(Root,"samples",id+"-"+part+".png");}
        sealed class Raster {
            internal int w,h;
            internal int[] p;
            internal Raster(int width,int height){w=width;h=height;p=new int[w*h];}
            // The same picture down to a line. Whoever reads it cannot get below.
            internal Raster Above(int line){return new Raster(w,line,p);}
            Raster(int width,int height,int[] pixels){w=width;h=height;p=pixels;}
            internal Raster(Bitmap b){
                w=b.Width;h=b.Height;p=HugeOverview.Raster.Pixels(b);
            }
            internal int G(int x,int y){return (p[y*w+x]>>8)&255;}
            internal int R(int x,int y){return (p[y*w+x]>>16)&255;}
            internal HugeOverview.Raster View(){return new HugeOverview.Raster(w,h,p);}
        }
        static Header[] refs;
        static Header Locate(Raster p){return HugeOverview.Locate(refs,p.View());}
        static bool AlignedColumns(Raster b,Header hit){return HugeOverview.AlignedColumns(refs,b.View(),hit);}
        static Point Ring(Raster b){return HudLocator.Find(b.p,b.w,b.h);}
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
                using(var im=new Bitmap(Path.Combine(ProjectDirectory,fields[1]))){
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
            refs=HugeOverview.Load(Root);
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
        // Native narrow spacing can join the low thousands separator to
        // the hundreds digit. Require the original sign and all four digits.
        // Only this single component may split, with a low comma at its left.
        static int? JoinedThousands(Raster b,int dx,int row,bool radial){
            int x=dx+(radial?370:319),width=radial?52:48;
            var old=Split(b,x,row-7,width,15);
            int sign=old.Count-4;
            if(sign<0 || sign>1 || (sign==1 && (!radial || old[0].h>2)) ||
                old[sign+1].w<8 || old[sign+1].w>10 ||
                Math.Abs(old.Last().x+old.Last().w-dx-(radial?418:363))>2)return null;
            string agreed=null;
            int votes=0;
            foreach(int threshold in new[]{82,84,86,88,90}){
                var parts=Split(b,x,row-7,width,15,0,threshold);
                if(parts.Count!=old.Count+1)continue;
                var comma=parts[sign+1];
                if(comma.w>3 || comma.h>4 || comma.y<row+1)continue;
                string value=Number(parts,radial);
                if(value.Length!=sign+4 || value.StartsWith("-")!=(sign==1))continue;
                if(agreed!=null && agreed!=value)return null;
                bool aligned=true;
                for(int i=0;i<old.Count;i++){
                    var left=parts[i>sign+1?i+1:i];
                    var right=parts[i>=sign+1?i+1:i];
                    if(Math.Abs(left.x-old[i].x)>1 ||
                        Math.Abs(right.x+right.w-old[i].x-old[i].w)>1)aligned=false;
                }
                if(aligned){agreed=value;votes++;}
            }
            return votes>=3?ReadInteger(agreed):null;
        }
        static string Velocity(Raster b,int x,int row,bool radial){
            return radial?Cell(b,x+370,row,52,true,x+418):Cell(b,x+319,row,48,false,x+363);
        }
        static string Setpoint(Raster b,Point c,int line){
            var run=Split(b,c.X,c.Y+line-7,128,15,85,42);
            if(run.Count<3 || !Km(run.Last(),hudKm))return "";
            int dash=run.FindLastIndex(g=>g.h<=2 && g.w>=3 && g.w<=7 && Math.Abs(g.y-c.Y-line)<=2);
            if(dash<0 || dash>=run.Count-2)return "";
            return Number(run.Skip(dash+1).Take(run.Count-dash-2).ToList());
        }
        static int? ReadInteger(string text){
            int value;
            return int.TryParse(text,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out value)
                ?(int?)value:null;
        }
        // Exclude faint antialiasing before applying the existing silhouette test.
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
        internal static OverviewContact[] ShadowRows(Bitmap panel,out int? selectedKm){
            int? dx;
            return ShadowRows(panel,out selectedKm,out dx,0);
        }
        internal static OverviewContact[] ShadowRows(Bitmap panel,out int? selectedKm,out int? velocityDx,int readerVersion){
            Header layout;
            return Rows(panel,out selectedKm,out velocityDx,readerVersion,out layout);
        }
        // Two windows with a table may stand in the panel, one under the other (#184).
        // The client paints a window in one shade, whatever is behind it, and draws a
        // line around it that is 8 to 11 of 255 lighter. Beside the painted rows both
        // margins are free, so a window goes on as long as one of them shows the shade
        // and the line of that side, and ends at the line that crosses all of it. A
        // tooltip or a menu never hides both margins at one height and has no such line.
        // The tooltip of a tab hides up to 280 of the 544 pixels of an edge.
        const int WindowLine=5,BrightLine=40,EdgeSeen=200;
        static bool Margin(Raster b,int y,int ground,int from,int to,int line,int end){
            int plain=0,lit=0;
            for(int x=from;x<=to;x++)if(Math.Abs(b.G(x,y)-ground)<=2)plain++;
            for(int x=line;x<=end;x++)lit=Math.Max(lit,b.G(x,y));
            // One of them may be a dot that the client strews over the ground.
            return plain>=to-from && lit>=ground+WindowLine;
        }
        static bool LeftMargin(Raster b,int y,int ground){return Margin(b,y,ground,6,10,0,4);}
        static bool Beside(Raster b,int y,int ground){return LeftMargin(b,y,ground) || Margin(b,y,ground,533,536,539,543);}
        // The shade of the window at this line, -1 when neither margin tells it.
        static int WindowShade(Raster b,int y){
            foreach(int x in new[]{8,7,534,535})if(Beside(b,y,b.G(x,y)))return b.G(x,y);
            return -1;
        }
        // first: the middle of the first row. The line where the window of the table
        // ends, the height of the picture when it goes on below it, and 0 when that
        // cannot be seen. Then nobody knows whose the lowest rows are.
        static int WindowEnd(Raster b,int first){
            int top=first-10,shade=WindowShade(b,top);
            if(shade<0)return 0;
            for(int y=top;y<b.h;y++){
                if(Beside(b,y,shade))continue;
                // A tooltip that lets the ground through may hide the line at the margin. The
                // line may touch this one with so little that the next one shows it.
                for(int at=Math.Max(top,y-3);at<=Math.Min(y+1,b.h-1);at++)if(EdgeAt(b,at,shade))return at;
                return 0;
            }
            return b.h;
        }
        // The line across the window: the ground right above it, and no row, which would
        // go on below. Its brightness is split between two lines when it falls between.
        // Below it is darker ground, another window or the sky. A sky as bright as the
        // line leaves only the margins to tell them apart: a row never reaches into them.
        static bool EdgeAt(Raster b,int y,int shade){
            Func<int,int,int> over=(x,line)=>b.G(x,Math.Min(line,b.h-1))-shade;
            Func<int,bool> thin=x=>{
                int v=Math.Max(over(x,y),over(x,y+1));
                return v>=WindowLine-1 && v<=BrightLine && Math.Abs(over(x,y-3))<=2;
            };
            int seen=0,ends=0,sky=0;
            for(int x=2;x<b.w-2;x++){
                if(thin(x)){
                    seen++;
                    int v=Math.Max(over(x,y),over(x,y+1));
                    if(y+6>=b.h || Enumerable.Range(y+2,5).Any(j=>over(x,j)<v))ends++;
                }
                if(Math.Abs(over(x,y-3))<=2 && OnSky(over(x,y),over(x,y+3)))sky++;
            }
            return ends>=EdgeSeen || sky>=EdgeSeen || seen>=EdgeSeen && (Enumerable.Range(6,5).All(thin) || Enumerable.Range(533,4).All(thin));
        }
        // Between the ground and a bright sky stands the line, and it is neither. What
        // lies over the window as a plain bright patch has no such line.
        static bool OnSky(int line,int beyond){return beyond>BrightLine && line>=3 && line*5<=beyond*3;}
        // Another window stands above this one, at the same left side. So this table is
        // the lower one, and the upper one was not recognised. The title, the tabs and
        // the headings of its own window take less than a hundred lines.
        static bool Lower(Raster b,int first){
            int shade=WindowShade(b,first-10);
            for(int y=first-100,run=0;shade>=0 && y>=0;y--)if((run=LeftMargin(b,y,shade)?run+1:0)>=12)return true;
            return false;
        }
        // The first row of every table in the panel, from the top.
        static int[] Tables(Raster b){
            var view=b.View();
            var same=new double[b.h];
            for(int y=178;y<=b.h-9;y++)same[y]=refs.Max(h=>h.MatchArea(view,0,y,distanceWord[0],distanceWord[1]));
            var found=new List<int>();
            for(int y=178;y<=b.h-9;y++)
                if(same[y]>=.75 && Enumerable.Range(y-12,25).All(i=>i==y || i>=b.h || (i<y?same[i]<same[y]:same[i]<=same[y])))found.Add(y);
            return found.ToArray();
        }
        // Left and right end of the word Distance in the reference headings.
        static readonly int[] distanceWord={34,80};
        // Beside a list that is longer than its window stands a bar, two pixels wide.
        static bool ScrollBar(Raster b,int first){
            for(int x=522;x<=531;x++)for(int y=first-9,run=0;y<b.h;y++){
                run=b.G(x,y)-Math.Max(b.G(x-5,y),b.G(x+5,y))>=25?run+1:0;
                if(run>=12)return true;
            }
            return false;
        }
        // b ends with the window. last: the lowest row that was read, 0 without one.
        static void Bounds(Header layout,Raster b,int panel,int last){
            layout.End=b.h;
            layout.More=ScrollBar(b,layout.Row) || b.h==panel && last+RowPitch+9>=b.h;
        }
        // Whether the window that had its first row at top still holds a click at row:
        // no edge of a window runs between them. False too where that cannot be seen.
        internal static bool Holds(Bitmap panel,int top,int row){
            var b=new Raster(panel);
            int shade=WindowShade(b,top-10);
            return shade>=0 && row+8<b.h && Enumerable.Range(top-10,row+19-top).All(y=>Beside(b,y,shade));
        }
        // A dash in place of a speed, at the right edge of its column.
        static bool Dash(Raster b,int dx,int row,bool radial){
            var ink=Split(b,dx+(radial?370:319),row-7,radial?52:48,15);
            return ink.Count==1 && ink[0].h<=2 && ink[0].w>=3 && ink[0].w<=7 && Math.Abs(ink[0].y-row)<=2 &&
                Math.Abs(ink[0].x+ink[0].w-dx-(radial?418:363))<=2;
        }
        static OverviewContact[] Rows(Bitmap panel,out int? selectedKm,out int? velocityDx,int readerVersion,
            out Header layout){
            layout=null;
            selectedKm=null;
            velocityDx=null;
            using(var frame=new Bitmap(1920,1008)){
                Require(panel.Width==544 && panel.Height==610,"Expected Panel (1376,0,544,610)");
                var b=new Raster(panel);
                if(readerVersion>=12){
                    var tables=Tables(b);
                    // The one of pilots goes first, wherever it stands.
                    if(tables.Length==0 || Lower(b,tables[0]) || tables.Length>1 && tables.Any(y=>OfPilots(b,y)))return null;
                    int end=WindowEnd(b,tables[0]);
                    if(end==0)return null;
                    b=b.Above(end);
                }
                var a=Locate(b);
                bool typed=true;
                if(a==null || (readerVersion>=3?!AlignedColumns(b,a):a.Left!=0)){
                    a=readerVersion>=10?HugeOverview.LocateColumns(refs,b.View()):null;
                    typed=a!=null && a.TypeSeen(b.View());
                }
                if(a==null || a.Row<178)return null;
                layout=a;velocityDx=a.Left;
                selectedKm=ReadInteger(Selected(b,0,a.Row));
                // The PNG may carry 120 dpi while the reconstruction uses 96 dpi.
                using(var g=Graphics.FromImage(frame))
                    g.DrawImage(panel,new Rectangle(1376,0,panel.Width,panel.Height),
                        0,0,panel.Width,panel.Height,GraphicsUnit.Pixel);
                var rows=new List<OverviewContact>();
                // Rows are not a whole number of pixels apart. By the fifteenth
                // a step of 19 is more than two pixels short.
                for(int index=0,y=a.Row;y+9<b.h;index++,y=a.Row+(readerVersion>=12?(int)(index*RowPitch):index*19)){
                    var icon=ShadowShape(frame,y);
                    bool selected=CombatVision.Highlight(frame,y);
                    bool player=readerVersion>=8 && icon==NpcIcon.Unknown && OverviewSensor.PlayerTriangle(frame,y);
                    var bracket=OverviewSensor.ReadBracket(frame,y);
                    if(readerVersion>=12 && OverviewSensor.Flagged(frame,y))bracket=IncomingAggression.Unknown;
                    // Red corners mean aggression, whatever the icon inside.
                    bool hostile=icon!=NpcIcon.Unknown || readerVersion>=12 &&
                        (bracket==IncomingAggression.Aggressing || OverviewSensor.RedIcon(frame,y));
                    if(!hostile && !selected && !player && !Red(b,0,y))continue;
                    var c=new OverviewContact{Row=y,Icon=icon,Selected=selected,PlayerOutline=player,Hostile=hostile,Bracket=bracket};
                    if(hostile || player){
                        if(readerVersion>=6)c.TypeMark=typed?OverviewSensor.ReadType(frame,y):new byte[0];
                        int? km=ReadInteger(Distance(b,0,y));
                        if(km>0 && km<=(readerVersion>=12?FarKm:500))c.Distance=km*1000;
                        else if(readerVersion>=5 && !km.HasValue)c.Distance=readerVersion>=6?Metres6(b,y):Metres(b,y);
                        if(readerVersion>=8 && selected && !c.Distance.HasValue)
                            c.Distance=HighlightDistance(b,y);
                        c.Velocity=ReadInteger(Velocity(b,velocityDx.Value,y,false));
                        c.Radial=ReadInteger(Velocity(b,velocityDx.Value,y,true));
                        if(readerVersion>=7){
                            c.Radial=c.Radial??JoinedThousands(b,a.Left,y,true);
                            c.Velocity=c.Velocity??JoinedThousands(b,a.Left,y,false);
                        }
                        if(readerVersion>=11 && (a.Name=="G" || a.Name=="P00"))DrawnRowNumbers(b,a,c);
                        else if(readerVersion>=10){
                            // A whole cell matched pixel by pixel outranks a reading
                            // of its separate silhouettes. Without that match a
                            // silhouette counts only on an uncovered cell.
                            int dx=a.Left;
                            c.Distance=GridDistance(b,a.Row,y)??(Uncovered(b,GridLeft,95,y)?c.Distance:null);
                            c.Velocity=GridSpeed(b,dx,a.Row,y,false)??(Uncovered(b,dx+319,dx+366,y)?c.Velocity:null);
                            c.Radial=GridSpeed(b,dx,a.Row,y,true)??(Uncovered(b,dx+370,dx+422,y)?c.Radial:null);
                            c.Transversal=GridTransversal(b,dx,a.Row,y);
                        }
                        if(c.Velocity.HasValue || c.Radial.HasValue)c.Immobile=false;
                        else if(Dash(b,a.Left,y,false) && Dash(b,a.Left,y,true))c.Immobile=true;
                    }
                    rows.Add(c);
                }
                if(readerVersion>=12)Bounds(a,b,panel.Height,rows.Count==0?0:rows.Last().Row);
                return rows.ToArray();
            }
        }
        // Two known tabs, told apart by their headings. Below the third row the
        // silhouettes, which take 8 for 0, no longer supply a number.
        static void DrawnRowNumbers(Raster b,Header a,OverviewContact c){
            int dx=a.Left,y=c.Row,index=(y-a.Row)/19;
            bool narrow=a.Name=="G",old=index<GridRows;
            Func<bool,int?> speed=radial=>GridSpeed(b,dx,a.Row,y,radial)??
                DrawnNumber(b,radial?narrow?narrowRadial:wideRadial:narrow?narrowSpeed:wideSpeed,dx,a.Row,index,radial);
            c.Distance=GridDistance(b,a.Row,y)??DrawnDistance(b,a.Row,index)??
                (old && Uncovered(b,GridLeft,95,y)?c.Distance:null);
            c.Velocity=speed(false)??(old && Uncovered(b,dx+319,dx+366,y)?c.Velocity:null);
            c.Radial=speed(true)??(old && Uncovered(b,dx+370,dx+422,y)?c.Radial:null);
            c.Transversal=(narrow?null:GridTransversal(b,dx,a.Row,y))??
                DrawnNumber(b,narrow?narrowTransversal:wideTransversal,dx,a.Row,index,false);
        }
        // The name under "Keeping at Range" or "Orbiting" is the name in the row, five quarters
        // of its size and not cut. Compare the pixels, four parts of the name
        // on their own, so that a common beginning does not carry a different
        // end. The same name gave .90 and more, another one .75 at most.
        const int NameWidth=72,NameHeight=14,NameParts=4;
        const double NameScale=1.25,NameSame=.86,NameOther=.80;
        static void NamesInCaption(Raster ship,Raster panel,OverviewContact[] rows){
            int line,left=CaptionName(ship,out line);
            if(left==0)return;
            var hostile=rows.Where(r=>r.Hostile && r.Row+NameHeight/2<panel.h).ToArray();
            var name=new double[hostile.Length][];
            var best=new double[hostile.Length];
            for(int i=0;i<name.Length;i++){
                name[i]=new double[NameWidth*NameHeight];
                for(int j=0;j<name[i].Length;j++)name[i][j]=panel.G(101+j%NameWidth,hostile[i].Row-NameHeight/2+j/NameWidth);
            }
            var seen=new double[NameWidth*NameHeight];
            for(int right=-1;right<=3;right++)for(int down=-3;down<=2;down++){
                for(int j=0;j<seen.Length;j++){
                    double x=left+right*.5+(j%NameWidth-1)*NameScale,y=line+down*.5+(j/NameWidth-(NameHeight-1)/2.0)*NameScale;
                    int px=(int)x,py=(int)y;
                    x-=px;y-=py;
                    seen[j]=(1-y)*((1-x)*ship.G(px,py)+x*ship.G(px+1,py))+y*((1-x)*ship.G(px,py+1)+x*ship.G(px+1,py+1));
                }
                for(int i=0;i<name.Length;i++){
                    double worst=1;
                    for(int part=0;part<NameParts && worst>best[i];part++)worst=Math.Min(worst,Alike(name[i],seen,part));
                    best[i]=Math.Max(best[i],worst);
                }
            }
            for(int i=0;i<name.Length;i++)hostile[i].InCaption=best[i]>=NameSame?true:best[i]<=NameOther && Legible(panel,hostile[i].Row)?false:(bool?)null;
        }
        // Where the name in the caption begins, 0 when there is none.
        static int CaptionName(Raster ship,out int line){
            line=0;
            foreach(int top in new[]{38,58})if(labels.Value.nativeKeep.Near(ship,126,top,1,2,.93) || labels.Value.nativeOrbit.Near(ship,182,top,1,2,.93))line=top+37;
            // The first letter. A line of the tactical grid is thinner.
            for(int x=60;line>0 && x<300;x++){
                int here=0,near=0;
                for(int y=line-7;y<line+9;y++)for(int i=0;i<6;i++)if(ship.G(x+i,y)>=110){if(i==0)here++;else near++;}
                if(here>=2 && near>=8)return x;
            }
            return 0;
        }
        // Under a tooltip the same name would look like another one. Every two
        // letters have to be bright, and the free line above them even. A short
        // name is left unread as well.
        static bool Legible(Raster b,int row){
            const int two=12;
            Func<int,int,int,IEnumerable<int>> line=(y,x,width)=>Enumerable.Range(x,width).Select(i=>b.G(i,y));
            if(line(row-NameHeight/2-1,101,NameWidth).Max()-line(row-NameHeight/2-1,101,NameWidth).Min()>GridDot)return false;
            for(int x=101;x<101+NameWidth;x+=two)
                if(Enumerable.Range(row-NameHeight/2,NameHeight).Max(y=>line(y,x,two).Max())<130)return false;
            return true;
        }
        static double Alike(double[] a,double[] b,int part){
            const int width=NameWidth/NameParts,count=width*NameHeight;
            double sa=0,sb=0,aa=0,bb=0,ab=0;
            for(int y=0;y<NameHeight;y++)for(int x=part*width;x<(part+1)*width;x++){
                double u=a[y*NameWidth+x],v=b[y*NameWidth+x];
                sa+=u;sb+=v;aa+=u*u;bb+=v*v;ab+=u*v;
            }
            double norm=(aa-sa*sa/count)*(bb-sb*sb/count);
            return norm<1?0:(ab-sa*sb/count)/Math.Sqrt(norm);
        }
        static void Require(bool ok,string check){
            if(!ok)throw new InvalidDataException(check);
        }
        internal static readonly Rectangle ShipArea=new Rectangle(620,602,640,406);
        internal const int MotionReaderVersion=12;
        static readonly CombatReflex.Order Band=CombatReflex.Order.Parse(
            CombatReflex.Order.Astero("offline",TargetSelector.Target,"WE",15000,"band"),0);

        // Zero-mean correlation on the motion heading and numeric suffix only.
        sealed class Field {
            readonly double[] reference;
            readonly int width,height;
            internal Field(Raster source,int x,int y,int w,int h){
                width=w;height=h;
                reference=new double[w*h];
                for(int i=0;i<reference.Length;i++)reference[i]=source.G(x+i%w,y+i/w);
                double mean=reference.Average();
                double norm=Math.Sqrt(reference.Sum(v=>(v-mean)*(v-mean)));
                if(norm<100)throw new InvalidDataException("blank_motion_template");
                for(int i=0;i<reference.Length;i++)reference[i]=(reference[i]-mean)/norm;
            }
            internal double Score(Raster image,int x,int y){
                if(x<0 || y<0 || x+width>image.w || y+height>image.h)return 0;
                double dot=0,sum=0,squares=0;
                for(int j=0,i=0;j<height;j++){
                    int at=(j+y)*image.w+x;
                    for(int k=0;k<width;k++,i++){
                        int v=(image.p[at+k]>>8)&255;
                        dot+=reference[i]*v;sum+=v;squares+=v*v;
                    }
                }
                double norm=squares-sum*sum/reference.Length;
                return norm<10000?0:dot/Math.Sqrt(norm);
            }
            internal bool Near(Raster b,int x,int y,int dx,int dy,double threshold){
                for(int j=y-dy;j<=y+dy;j++)for(int i=x-dx;i<=x+dx;i++)
                    if(Score(b,i,j)>=threshold)return true;
                return false;
            }
        }
        sealed class Labels {
            internal readonly Field keep,orbit,nativeKeep,nativeOrbit,dash,three,zero,two,five,unit,kBody,mBody,approach;
            internal readonly Glyph metre,overviewZero;
            internal Labels(){
                using(var q=new Bitmap(FileName("motion/Approach","hud")))
                    approach=new Field(new Raster(q),159,58,134,28);
                metre=Unit("motion/Approach","panel",77,222,0,60);
                // Independent 30 km reference from 11D-2B. Keep the radial bank
                // unchanged for speed cells and all historical readers.
                using(var panel=new Bitmap(FileName("motion/Keep30Shift","panel"))){
                    var km=Split(new Raster(panel),31,222,42,15);
                    Require(Number(km)=="30","Overview zero reference");
                    overviewZero=km.Last();
                }
                using(var e=new Bitmap(FileName("U2","hud")))
                using(var w=new Bitmap(FileName("U3","hud"))){
                    var ship=new Raster(e);
                    keep=new Field(ship,133,44,188,24);
                    orbit=new Field(new Raster(w),188,65,80,24);
                }
                using(var e=new Bitmap(FileName("motion/N120","hud")))
                using(var w=new Bitmap(FileName("motion/N220","hud"))){
                    var native=new Raster(e);
                    dash=new Field(native,259,68,10,15);
                    three=new Field(native,274,68,9,15);
                    zero=new Field(native,283,68,9,15);
                    unit=new Field(native,299,68,20,15);
                    // Range-ring labels can cross the ascender above the baseline text.
                    kBody=new Field(native,299,72,8,10);
                    mBody=new Field(native,307,72,11,10);
                    nativeKeep=new Field(native,126,38,198,28);
                    nativeOrbit=new Field(new Raster(w),182,58,86,26);
                }
                using(var e=new Bitmap(FileName("motion/Keep25","hud"))){
                    var native=new Raster(e);
                    two=new Field(native,265,68,9,15);
                    five=new Field(native,274,68,9,15);
                }
            }
        }
        static readonly Lazy<Labels> labels=new Lazy<Labels>(()=>new Labels());
        // Calibrated Overview format d,ddd m. A fragment of km or a missing
        // thousands digit must never turn a distant object into a close threat.
        static int? Metres(Raster b,int row){
            var run=Split(b,31,row-7,64,15);
            if(run.Count!=6 || Math.Abs(run[0].x-44)>1 || Math.Abs(run[1].x-51)>1 ||
                run[1].w>3 || run[1].h>4 || run[1].y<row+1)return null;
            var unit=run[5];
            if(Math.Abs(unit.x-80)>1 || unit.w<8 || unit.w>10 || unit.h<6 || unit.h>8 ||
                unit.Similarity(labels.Value.metre)<.94)return null;
            int? m=ReadInteger(Cell(b,31,row,46,false,73,labels.Value.overviewZero));
            return m>=1000 && m<10000?m:null;
        }
        // The compact Overview font puts the comma at x=50..51 and the
        // hundreds digit at x=52, sometimes without an empty column. Preserve
        // every digit and the comma. Give the separator its own boundary and
        // centre the narrower m on the calibrated grid before the same checks.
        static int? Metres6(Raster b,int row){
            int? original=Metres(b,row);
            if(original.HasValue)return original;
            var run=Split(b,31,row-7,64,15);
            if((run.Count!=5 && run.Count!=6) || run[1].x!=50)return null;
            var unit=run.Last();
            if(unit.x!=80 || unit.w!=8 || unit.y!=row-3 || unit.h<7 || unit.h>8)return null;
            var cell=new Raster(95,15);
            for(int y=0;y<15;y++){
                int src=(row-7+y)*b.w,dst=y*cell.w;
                Array.Copy(b.p,src+31,cell.p,dst+31,21);
                cell.p[dst+52]=b.p[src+31];
                Array.Copy(b.p,src+52,cell.p,dst+53,26);
                for(int x=79;x<95;x++)
                    cell.p[dst+x]=((b.G(x-1,row-7+y)+b.G(x,row-7+y)+1)/2)<<8;
            }
            return Metres(cell,7);
        }
        // Highlighted rows have a brighter background. In the native font
        // x=73 also contains the leading edge of k. Sample the empty gutter
        // before the unit and require agreement at several contrast levels.
        static int? HighlightDistance(Raster b,int row){
            var glyphs=Split(b,31,row-7,64,15);
            if(glyphs.Count<2)return null;
            var suffix=glyphs.Last();
            bool metres=suffix.x==80 && suffix.w==8 && suffix.h==7 && suffix.y==row-3;
            if(metres){
                if(glyphs.Count!=6 || Math.Abs(glyphs[0].x-44)>1 || glyphs[1].x!=51 ||
                    glyphs[1].w>2 || glyphs[1].h>4 || glyphs[1].y<row+1)return null;
                var unit=new Raster(18,15);
                for(int y=0;y<15;y++)for(int x=0;x<18;x++)
                    unit.p[y*18+x]=((b.G(76+x,row-7+y)+b.G(77+x,row-7+y)+1)/2)<<8;
                var mark=Split(unit,0,0,18,15);
                if(mark.Count!=1 || mark[0].Similarity(labels.Value.metre)<.94)return null;
            }else if(glyphs.Count!=3 || suffix.x!=74 || suffix.w!=14 ||
                !Km(suffix,panelKm) || glyphs[1].x+glyphs[1].w>68)return null;
            int? value=null;
            int votes=0;
            foreach(int threshold in new[]{45,50,55,60,65,70,75}){
                var digits=Split(b,31,row-7,metres?46:42,15,0,threshold);
                if(digits.Count!=(metres?5:2))continue;
                int? n=ReadInteger(Number(digits,finalZero:metres?labels.Value.overviewZero:null));
                if(!n.HasValue)continue;
                if(value.HasValue && n!=value)return null;
                value=n;votes++;
            }
            if(votes<3)return null;
            if(metres)return value>=1000 && value<10000?value:null;
            return value>=10 && value<100?value*1000:null;
        }

        internal static void PrepareMotion(){
            // Load the caption references before starting the capture clock.
            using(var frame=new Bitmap(FileName("motion/N220","hud"))){
                string mode;int? km;
                Require(MotionCaption(frame,out mode,out km)==null && mode=="W" && km==30,"motion_self_test");
            }
        }

        // Scan the caption baseline for the separator, both digits and km.
        // Only report measured suffixes. Version 1 archives knew 30 km alone.
        static int? NativeRange(Raster b,int line,int readerVersion){
            var l=labels.Value;
            int? result=null;
            for(int y=line-9;y<=line-5;y++){
                for(int x=180;x<=470;x++){
                    double dash=l.dash.Score(b,x-15,y);
                    if(dash<.80)continue;
                    double digitThreshold=.90;
                    if(l.unit.Score(b,x+25,y)<.90){
                        // Require both letters independently and stronger digit and
                        // separator evidence. Never infer a unit from previous frames.
                        if(readerVersion<4 || dash<.90 ||
                            l.kBody.Score(b,x+25,y+4)<.95 || l.mBody.Score(b,x+33,y+4)<.95)continue;
                        digitThreshold=.96;
                    }
                    bool thirty=l.three.Score(b,x,y)>=digitThreshold && l.zero.Score(b,x+9,y)>=digitThreshold;
                    if(readerVersion==1){if(thirty)return 30;continue;}
                    bool twentyFive=l.two.Score(b,x,y)>=digitThreshold && l.five.Score(b,x+9,y)>=digitThreshold;
                    if(!thirty && !twentyFive)continue;
                    if(thirty && twentyFive || result.HasValue)return null;
                    result=thirty?30:25;
                }
            }
            return result;
        }
        // Any range under a native heading, in metres: "- 5,000 m", "- 15 km".
        // NativeRange above knows two numbers by their pictures and stays as it
        // is for whoever acts on it. This one reads the digits, by two banks
        // that must agree, and no gap may hide a lost one. The caption itself
        // has shown 0, 2, 3, 5 and 7 so far, the others are known from the
        // speed and from Overview in the same font. The client centres the line, so
        // with every other name it stands at another fraction of a pixel, and there
        // the strokes are smeared over two of ours (#164). Then a picture moved by a
        // part of a pixel can be read. All of them have to tell the same number.
        static readonly double[] captionShifts={0,.25,.5,.75};
        static int? CaptionRange(Raster b){
            var l=labels.Value;
            int line=0;
            foreach(int top in new[]{38,58})
                if(l.nativeKeep.Near(b,126,top,1,2,.93) || l.nativeOrbit.Near(b,182,top,1,2,.93)){if(line>0)return null;line=top+37;}
            if(line==0 || binding.Value==null)return null;
            int? agreed=null;
            int votes=0;
            foreach(double shift in captionShifts){
                int at=line;
                var c=shift==0?b:MovedLine(b,shift,ref at);
                foreach(int threshold in new[]{50,60,70,80}){
                    int? m=CaptionNumber(c,Split(c,60,at-9,460,18,0,threshold),at);
                    if(!m.HasValue)continue;
                    if(agreed.HasValue && agreed!=m)return null;
                    agreed=m;votes++;
                }
            }
            return votes>=2?agreed:null;
        }
        // One line of text moved to the left by a part of a pixel. line: where it
        // stands in the new picture.
        static Raster MovedLine(Raster b,double part,ref int line){
            const int half=20;
            var c=new Raster(b.w,2*half);
            for(int y=0;y<c.h;y++)for(int x=0;x+1<b.w;x++){
                int g=(int)Math.Round((1-part)*b.G(x,y+line-half)+part*b.G(x+1,y+line-half));
                c.p[y*c.w+x]=g<<16|g<<8|g;
            }
            line=half;
            return c;
        }
        // The last dash with a gap on both sides stands between name and range.
        static int Dash(List<Glyph> run,int line){
            Func<int,int> gap=i=>run[i].x-run[i-1].x-run[i-1].w;
            for(int i=run.Count-3;i>0;i--)
                if(run[i].h<=3 && run[i].w>=4 && run[i].w<=7 && Math.Abs(run[i].y-line)<=2 && gap(i)>=5 && gap(i+1)>=6 && gap(i+1)<=12)return i;
            return -1;
        }
        static int? CaptionNumber(Raster b,List<Glyph> run,int line){
            Func<int,int> gap=i=>run[i].x-run[i-1].x-run[i-1].w;
            int dash=Dash(run,line);
            if(dash<0)return null;
            string text="";
            int comma=-1,at=dash+1;
            for(;at<run.Count;at++){
                var g=run[at];
                if(text!="" && gap(at)>5)break;
                if(g.w<=3 && g.h<=4 && g.y>=line+2){
                    if(text=="" || comma>=0)return null;
                    comma=text.Length;continue;
                }
                char digit=CaptionDigit(g);
                if(digit=='?')return null;
                text+=digit;
            }
            // The unit stands one place further than the next digit would.
            if(at>=run.Count || gap(at)<7 || gap(at)>12 || text=="" || text[0]=='0')return null;
            var l=labels.Value;
            var unit=run[at];
            Func<Field,int,bool> letter=(f,x)=>f.Near(b,x,line-2,1,2,.88);
            bool metres=unit.w>=9 && unit.w<=11 && unit.h>=8 && unit.h<=10 && letter(l.mBody,unit.x);
            bool km=unit.h>=11 && unit.h<=13 && letter(l.kBody,unit.x-1) && letter(l.mBody,unit.x+7);
            if(metres==km)return null;
            // From 10 km on the client prints whole kilometres.
            if(km)return comma<0 && text.Length>=2 && text.Length<=3?int.Parse(text)*1000:(int?)null;
            return comma==1 && text.Length==4 || comma<0 && text.Length<=3?int.Parse(text):(int?)null;
        }
        static char CaptionDigit(Glyph g){
            char digit=Digit(g,false);
            var other=binding.Value.speed.GroupBy(k=>k.Key).Select(k=>new {digit=k.Key,score=k.Max(x=>x.Value.Similarity(g))})
                .OrderByDescending(x=>x.score).First();
            // The speed was never seen with a 7.
            return digit=='7'?other.score<.92?digit:'?':other.digit==digit && other.score>=.94?digit:'?';
        }
        static int? ExpectedM(string mode){
            return mode=="E"?Band.Keep:mode=="W"?Band.Orbit:(int?)null;
        }
        // An unknown caption never means idle and an unreadable range is not 30.
        // observer: a dial partly covered by a tooltip, or red from damage, is
        // still in its place. Only for callers that never press a key.
        internal static string MotionCaption(Bitmap ship,out string mode,out int? km,int readerVersion=MotionReaderVersion,bool observer=false){
            mode=null;km=null;
            if(ship.Size!=ShipArea.Size)return "ship_layout";
            var b=new Raster(ship);
            var c=Ring(b);
            if(c.IsEmpty && observer && DialInPlace(b))c=new Point(224,286);
            if(c.IsEmpty || Math.Abs(c.X-225)>3 || Math.Abs(c.Y-286)>3)return "hud_position";
            var l=labels.Value;
            int line=0;
            bool native=false;
            foreach(int shift in new[]{-230,-212}){
                bool keep=l.keep.Near(b,c.X-93,c.Y+shift-11,3,3,.90);
                bool orbit=l.orbit.Near(b,c.X-39,c.Y+shift-11,3,3,.90);
                if(!keep && !orbit)continue;
                if(mode!=null || keep && orbit){mode=null;return "ambiguous_mode";}
                mode=keep?"E":"W";line=shift+24;
            }
            // Native 1920x1008 samples have different glyph widths and baselines
            // from U2/U3. Match only their heading here, never inherit their target.
            if(mode==null){
                foreach(int top in new[]{38,58}){
                    bool keep=l.nativeKeep.Near(b,126,top,1,2,.93);
                    bool orbit=l.nativeOrbit.Near(b,182,top,1,2,.93);
                    if(!keep && !orbit)continue;
                    if(mode!=null || keep && orbit){mode=null;return "ambiguous_mode";}
                    mode=keep?"E":"W";line=top+37-c.Y;native=true;
                }
            }
            if(readerVersion>=5 && l.approach.Near(b,159,58,1,2,.93)){
                if(mode!=null){mode=null;return "ambiguous_mode";}
                mode="Q";
                return null; // Approach has no range suffix.
            }
            if(mode==null)return "mode_unknown";
            km=native?NativeRange(b,c.Y+line,readerVersion):ReadInteger(Setpoint(b,c,line));
            if(!km.HasValue)return "await_range";
            return km.Value*1000==ExpectedM(mode)?null:"hud_wrong_range";
        }

        // More than half of the arcs at the calibrated place. Recorded: 54-76 of
        // 94 points under a tooltip, a dying ship 36-72 before red counts too,
        // and none on a black screen or while the HUD fades in.
        static bool DialInPlace(Raster b){
            for(int y=283;y<=289;y++)for(int x=222;x<=228;x++){
                int ok=0;
                for(int k=0;k<128;k++){
                    double t=(k+.5)*Math.PI/64;
                    if(t<.83 || t>Math.PI*2-.83)continue;
                    double cos=Math.Cos(t),sin=Math.Sin(t);
                    Func<double,int> at=r=>b.p[x+(int)Math.Round(cos*r)+(y+(int)Math.Round(sin*r))*b.w];
                    int q=at(73),red=q>>16&255,green=q>>8&255,blue=q&255;
                    int around=((at(66)>>8&255)+(at(80)>>8&255))/2;
                    if(green>170 && green-around>90 || red>=90 && red-green>42 && red-blue>38)ok++;
                }
                if(ok>=50)return true;
            }
            return false;
        }

        // What stands in the place of the order caption, for callers that must
        // tell another order from an unread one. Mode and Issue do not change.
        internal enum CaptionState {
            Unread,   // Something is there, or the dial was not found.
            None,     // Nothing is written, and no window of the client is in
                      // front. The client hides an old caption, so
                      // this does not prove that no order is active.
            Known,    // Mode names it.
            Other,    // A whole legible heading that is none of the known ones.
            Prompt    // An icon and a heading: the client waits for a target.
        }
        const int CaptionLeft=70,CaptionRight=360,CaptionTop=25,CaptionBottom=130;
        // A heading with its descenders and one free line on both sides.
        const int CaptionLine=24;
        // Every menu and window of the client is filled with this colour.
        const int WindowFill=0x0a0b0c;
        internal static CaptionState Caption(Bitmap ship,string mode,string issue){
            bool stopping;
            return Caption(ship,mode,issue,out stopping);
        }
        // Of the other headings only "Ship Stopping" means that the ship is not
        // held on any course. It is told by its letters, four and eight.
        internal static CaptionState Caption(Bitmap ship,string mode,string issue,out bool stopping){
            stopping=false;
            if(ship.Size!=ShipArea.Size || issue=="hud_position" || issue=="ambiguous_mode")return CaptionState.Unread;
            if(mode!=null)return CaptionState.Known;
            var b=new Raster(ship);
            const int width=CaptionRight-CaptionLeft,height=CaptionBottom-CaptionTop;
            var ink=new bool[width,height];
            int bright=0,faint=0,window=0;
            for(int i=0;i<width;i++){
                bool grey=false;
                for(int j=0;j<height;j++){
                    int p=b.p[(CaptionTop+j)*b.w+CaptionLeft+i],red=p>>16&255,green=p>>8&255,blue=p&255;
                    int low=Math.Min(red,Math.Min(green,blue)),high=Math.Max(red,Math.Max(green,blue));
                    if((p&0xffffff)==WindowFill && Math.Abs(CaptionLeft+i-225)<=40)window++;
                    if(high-low>=40)continue;
                    ink[i,j]=low>=150;
                    // Every heading crosses the middle of the dial.
                    if(Math.Abs(CaptionLeft+i-225)>40)continue;
                    if(low>=130)bright++;
                    if(low>=80)grey=true;
                }
                if(grey)faint++;
            }
            // Lines of the tactical grid cross here, a fading text has more columns.
            if(bright==0 && faint<=12)return window*10>81*height?CaptionState.Unread:CaptionState.None;
            for(int y=0;y+CaptionLine<=height;y++){
                // Component columns of one text line: left, right, top, bottom.
                var parts=new List<int[]>();
                int[] part=null;
                for(int i=0;i<width;i++){
                    int top=-1,bottom=-1;
                    for(int j=0;j<CaptionLine;j++)if(ink[i,y+j]){if(top<0)top=j;bottom=j;}
                    if(top<0){part=null;continue;}
                    if(part==null)parts.Add(part=new[]{i,i,top,bottom});
                    part[1]=i;part[2]=Math.Min(part[2],top);part[3]=Math.Max(part[3],bottom);
                }
                if(parts.Count<4 || Math.Abs(2*CaptionLeft+parts[0][0]+parts.Last()[1]-450)>6 ||
                    parts.Any(q=>q[2]==0 || q[3]==CaptionLine-1))continue;
                // Letters of the heading font are 13, 17 or 18 px high. A
                // prompt starts with an icon of one or two other parts.
                Func<int[],bool> letter=q=>q[1]-q[0]<=10 && q[3]-q[2]>=11 && q[3]-q[2]<=18;
                int icon=parts.TakeWhile(q=>!letter(q)).Count();
                if(icon>2 || parts.Count-icon<4 || !parts.Skip(icon).All(letter) ||
                    Enumerable.Range(1,parts.Count-1).Any(i=>parts[i][0]-parts[i-1][1]>19))continue;
                if(icon>0)return CaptionState.Prompt;
                var l=labels.Value;
                // A known heading behind an overlay is unread, not another order.
                bool known=l.nativeKeep.Near(b,126,56,2,20,.70) || l.nativeOrbit.Near(b,182,56,2,20,.70) ||
                    l.approach.Near(b,159,56,2,20,.70);
                if(known)return CaptionState.Unread;
                var gaps=Enumerable.Range(1,parts.Count-1).Select(i=>parts[i][0]-parts[i-1][1]).ToArray();
                stopping=parts.Count==12 && gaps.Where((g,i)=>i!=3).All(g=>2*g<=gaps[3]);
                return CaptionState.Other;
            }
            return CaptionState.Unread;
        }

        static readonly Lazy<bool> ready=new Lazy<bool>(()=> {
            Root=Path.Combine(ProjectDirectory,"arcs/architecture-2/a2-08/ar-00/huge-hud");
            try{Prepare();PrepareMotion();PrepareGrid();return true;}
            catch(IOException){return false;}
            catch(InvalidDataException){return false;}
            catch(ArgumentException){return false;}
            catch(InvalidOperationException){return false;}
            catch(UnauthorizedAccessException){return false;}
        });
        internal static bool Ready {get{return ready.Value;}}
        // Motion evidence is independent of the tactical ranking. Templates
        // cover one calibrated caption only. Unrecognised names stay unknown.
        sealed class BindingLabels {
            internal Field orbitName,keepName,rowName,itemName,speedUnit;
            internal Glyph itemMetre;
            internal readonly List<KeyValuePair<char,Glyph>> speed=new List<KeyValuePair<char,Glyph>>();
            internal BindingLabels(){
                using(var b=new Bitmap(FileName("motion/Orbit","hud"))){
                    var r=new Raster(b);
                    orbitName=new Field(r,239,88,107,18);
                    speedUnit=new Field(r,100,364,27,14);
                }
                using(var b=new Bitmap(FileName("motion/Keep25","hud")))
                    keepName=new Field(new Raster(b),139,67,107,18);
                using(var b=new Bitmap(FileName("motion/Metres","panel"))){
                    var r=new Raster(b);
                    rowName=new Field(r,101,221,73,16);
                    itemName=new Field(r,220,30,90,15);
                    itemMetre=Split(r,220,51,55,16,13,52).Last();
                }
                Learn("Orbit","422");Learn("Grid30","230");Learn("Keep25","1,551");
                Learn("Keep30Shift","118");Learn("Menu","365");Learn("N320","93.6");
            }
            internal static List<Glyph> Digits(Raster b){
                return Split(b,84,340,44,16,1,48).Where(g=>g.x>84).ToList();
            }
            void Learn(string id,string value){
                using(var b=new Bitmap(FileName("motion/"+id,"hud"))){
                    var run=Digits(new Raster(b));
                    if(run.Count!=value.Length)return;
                    for(int i=0;i<run.Count;i++)if(Char.IsDigit(value[i]) && run[i].h>=8)
                        speed.Add(new KeyValuePair<char,Glyph>(value[i],run[i]));
                }
            }
            internal int? Speed(Raster b){
                if(!speedUnit.Near(b,100,364,1,1,.88))return null;
                var run=Digits(b);
                if(run.Count==0 || run.Count>5 || run.Last().x+run.Last().w!=125)return null;
                // In warp the number is longer than its box: 28,190 is cut to
                // 8,190 and the rest of the 2.
                if(run.Count==5 && Enumerable.Range(340,16).Any(y=>b.G(84,y)>=48))return null;
                // Below 100 the client adds one decimal: "0.0", "93.6". Its dot
                // has one place. A wider gap without a dot means the dot is lost.
                int dot=run.Count-2;
                bool tenths=(run.Count==3 || run.Count==4) && run[dot].x==114 &&
                    run[dot].w<=3 && run[dot].h<=3 && run[dot].y>=350;
                if(run.Count==4 && !tenths)return null;
                for(int i=1;!tenths && i<run.Count;i++)
                    if(run[i].x-run[i-1].x-run[i-1].w>4)return null;
                int value=0;
                for(int i=0;i<run.Count;i++){
                    var g=run[i];
                    if(tenths && i==dot)continue;
                    if(i==1 && run.Count==5){
                        if(g.h>5 || g.w>3 || g.y<350)return null;
                        continue;
                    }
                    char digit=SpeedDigit(g);
                    if(digit=='?')return null;
                    value=value*10+digit-'0';
                }
                return tenths?(value+5)/10:value;
            }
            internal char SpeedDigit(Glyph g){
                if(g.h<9 || g.h>12 || g.w>8)return '?';
                var ranked=speed.GroupBy(k=>k.Key).Select(group=>new {digit=group.Key,
                    score=group.Max(k=>k.Value.Similarity(g))}).OrderByDescending(x=>x.score).ToArray();
                if(ranked.Length<2)return '?';
                char digit=ranked[0].digit;
                // An 8 is always this close to a 0, while a 0 never comes
                // closer than .007 to an 8 (eleven recordings).
                double margin=digit=='8' && ranked[1].digit=='0'?.004:.01;
                if(ranked[0].score>=.95 && ranked[0].score-ranked[1].score>=margin)return digit;
                // There is no 7 in the HUD calibration set. Require a
                // separate strong glyph match before accepting it.
                return ranked[0].score>=.92 || Digit(g,false)!='7'?'?':'7';
            }
        }
        static readonly Lazy<BindingLabels> binding=new Lazy<BindingLabels>(()=>{
            try{return new BindingLabels();}
            catch(IOException){return null;}
            catch(ArgumentException){return null;}
            catch(InvalidOperationException){return null;}
        });
        internal sealed class Evidence {
            internal int? SelectedM,OwnSpeedMps,CaptionRow;
            internal bool ItemMatches;
        }
        internal static Evidence ReadEvidence(Bitmap panel,Bitmap ship,string mode,int? selectedKm,OverviewContact[] rows){
            var e=new Evidence{SelectedM=selectedKm*1000};
            if(ship==null || ship.Size!=ShipArea.Size || panel==null || panel.Width!=544 || panel.Height!=610)return e;
            var p=new Raster(panel);
            var s=new Raster(ship);
            var l=binding.Value;
            if(l==null)return e;
            e.OwnSpeedMps=l.Speed(s);
            if(rows==null || rows.Length==0)return e;
            if(!selectedKm.HasValue){
                int votes=0;
                int? agreed=null;
                foreach(int threshold in new[]{52,60,65,70,75,80}){
                    var run=Split(p,220,48,55,16,13,threshold);
                    if(run.Count!=6 || run[1].h>4 || run[1].y<56 || run.Last().x<258 ||
                        run.Last().w<8 || run.Last().w>9 || run.Last().Similarity(l.itemMetre)<.94)continue;
                    int? metres=ReadInteger(Number(run.Take(5).ToList()));
                    if(!metres.HasValue || metres<1000 || metres>=10000)continue;
                    if(agreed.HasValue && agreed!=metres){votes=0;break;}
                    agreed=metres;votes++;
                }
                if(votes>=3)e.SelectedM=agreed;
            }
            bool caption=mode=="W" && l.orbitName.Near(s,239,88,1,1,.96) ||
                mode=="E" && l.keepName.Near(s,139,67,1,1,.96);
            if(!caption)return e;
            var hits=rows.Where(r=>l.rowName.Near(p,101,r.Row-8,1,1,.95)).ToArray();
            if(hits.Length!=1 || hits[0].Icon==NpcIcon.Unknown ||
                rows.Any(r=>r!=hits[0] && r.Icon==hits[0].Icon &&
                    (r.TypeMark==null || r.TypeMark.Length==0 || OverviewSensor.SameType(r.TypeMark,hits[0].TypeMark))))return e;
            e.CaptionRow=hits[0].Row;
            e.ItemMatches=l.itemName.Near(p,220,30,1,1,.96);
            return e;
        }
        internal sealed class MotionState {
            long? unknownSince;
            internal int? Target;
            internal string Reason;
            internal long? UnknownMs;
            internal void Update(Evidence e,TargetSelector.Decision d,string issue,int? km,long panelAt,long hudAt,long now){
                long panelAge=now-panelAt,hudAge=now-hudAt;
                var candidate=d.Candidates.SingleOrDefault(a=>a.Contact.Row==e.CaptionRow);
                Target=null;
                Reason=panelAge<0 || panelAge>500?"stale_panel":hudAge<0 || hudAge>500?"stale_hud":
                    !km.HasValue?issue??"await_range":candidate==null || candidate.Confidence!="confirmed" ||
                    !candidate.Ref.HasValue?"target_unknown":null;
                if(Reason==null){
                    Target=candidate.Ref;
                    Reason=Target!=d.SelectedRef?"different_selection":!e.ItemMatches || !e.SelectedM.HasValue?"item_unknown":
                        !d.Stable || Target!=d.ChoiceRef?"contact_unconfirmed":issue;
                }
                if(Reason==null)unknownSince=null;
                else if(!unknownSince.HasValue || now<unknownSince.Value)unknownSince=now;
                UnknownMs=now-unknownSince;
            }
            internal object Report(Evidence e,long panelAt,long hudAt,long now){
                return new {panelCapturedMs=panelAt,hudCapturedMs=hudAt,panelAgeMs=now-panelAt,hudAgeMs=now-hudAt,
                    selectedM=e.SelectedM,ownSpeedMps=e.OwnSpeedMps,motionTargetRef=Target,block=Reason,
                    unresolvedMs=UnknownMs,prolonged=UnknownMs>=2000,inputEnabled=false};
            }
        }
        internal sealed class Measurement {
            internal Evidence Evidence=new Evidence();
            internal Header Layout;
            internal OverviewContact[] Contacts;
            internal int? SelectedKm,ColumnShift,RangeKm;
            // The same range in metres, also where RangeKm cannot name it.
            internal int? RangeM;
            internal string Mode,Issue;
            internal CaptionState Caption;
            internal bool Stopping;
        }
        internal static Measurement ReadFull(Bitmap full,bool observer=false){
            var result=new Measurement{Issue="calibration_missing"};
            if(!Ready)return result;
            using(var panel=full.Clone(new Rectangle(1376,0,544,610),full.PixelFormat))
            using(var ship=full.Clone(ShipArea,full.PixelFormat)){
                result.Issue=MotionCaption(ship,out result.Mode,out result.RangeKm,observer:observer);
                result.RangeM=result.RangeKm*1000;
                if(result.Issue=="await_range"){
                    result.RangeM=CaptionRange(new Raster(ship));
                    // Read after all. For whoever acts the range stays unknown.
                    if(observer && result.RangeM.HasValue)result.Issue="hud_wrong_range";
                }
                result.Caption=Caption(ship,result.Mode,result.Issue,out result.Stopping);
                result.Contacts=Rows(panel,out result.SelectedKm,out result.ColumnShift,MotionReaderVersion,out result.Layout);
                // Only for callers that never press by the older rules.
                bool ordered=result.Mode=="E" || result.Mode=="W";
                if(result.Contacts==null && observer){
                    result.Contacts=PilotContacts(panel,ordered?new Raster(ship):null,out result.Layout);
                    if(result.Contacts!=null)result.SelectedKm=ReadInteger(Selected(new Raster(panel),0,result.Layout.Row));
                }
                else if(ordered && result.Contacts!=null)NamesInCaption(new Raster(ship),new Raster(panel),result.Contacts);
                result.Evidence=ReadEvidence(panel,ship,result.Mode,result.SelectedKm,result.Contacts);
                return result;
            }
        }
    }
}
