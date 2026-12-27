using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Collections.Concurrent;

namespace EveOS {
    // The client draws every Overview number with the same glyph images on a
    // fixed grid: a digit is 22/3 px wide, the thousands comma 2 px. So a cell
    // is not segmented here. It is compared pixel by pixel with what the client
    // draws, including the empty space up to the edge of the column. Anything
    // lying over the cell breaks the match and the cell stays unread here.
    // The samples cover one column layout and the first three rows, metres the
    // first two. Other rows and columns show the same glyphs on another part of
    // a pixel, drawn here from the same samples. No input capability.
    static partial class HugePanelReader {
        const int GridTop=-7,GridLines=12,GridRows=3;
        // Same glyph on other frames: ink differs by 0.11 at most. Two different
        // digits differ by 0.42 or more in at least one pixel.
        const double GridSame=.15,GridOther=.30;
        // Levels of the row background. A dot of the pattern behind the table
        // reaches 7, the edge of a menu 9, the fill of a tooltip 10.
        const int GridFlat=4,GridDot=8;
        enum GridKind {Speed,Km,Metre,Transversal}
        // Right edge of the last digit in thirds of a pixel.
        static int GridEdge(GridKind kind){return kind==GridKind.Km?206:222;}
        // Four digits and a comma start at 42. The corners of a lock in progress
        // reach 34, so the empty space is checked from here.
        const int GridLeft=37,GridUnitEnd=95,StripLeft=31;

        sealed class Mark {
            internal char Symbol;
            // The tail of a comma reaches into the next digit of Transversal.
            internal bool AfterComma;
            internal int Width;
            internal double[] Ink;
            internal int Samples;
        }
        // Text cells by row, column kind, phase of the left edge and symbol.
        sealed class DigitGrid {
            readonly Dictionary<int,List<Mark>> marks=new Dictionary<int,List<Mark>>();
            static readonly Mark[] none=new Mark[0];
            static int Key(int row,GridKind kind,int phase){return row*16+(int)kind*4+phase;}
            internal IList<Mark> At(int row,GridKind kind,int phase){
                List<Mark> found;
                return marks.TryGetValue(Key(row,kind,phase),out found)?(IList<Mark>)found:none;
            }
            void Learn(int row,GridKind kind,int phase,char symbol,Patch p,bool afterComma=false){
                List<Mark> list;
                if(!marks.TryGetValue(Key(row,kind,phase),out list))marks[Key(row,kind,phase)]=list=new List<Mark>();
                var mark=list.SingleOrDefault(m=>m.Symbol==symbol && m.AfterComma==afterComma);
                if(mark==null){list.Add(new Mark{Symbol=symbol,AfterComma=afterComma,Width=p.Width,Ink=p.Ink,Samples=1});return;}
                Require(mark.Width==p.Width && p.Distance(mark.Ink)<=(kind==GridKind.Transversal?.2:GridSame),"digit sample "+symbol);
                for(int i=0;i<mark.Ink.Length;i++)mark.Ink[i]=(mark.Ink[i]*mark.Samples+p.Ink[i])/(mark.Samples+1);
                mark.Samples++;
            }
            // Each strip is one table row: 19 lines, columns 31..471 of the panel.
            internal DigitGrid(Bitmap strips,string[] labels){
                Require(strips.Width==StripWidth && strips.Height==19*labels.Length,"digit strips");
                var b=new Raster(strips);
                for(int i=0;i<labels.Length;i++){
                    var f=labels[i].Split(' ');
                    int row=int.Parse(f[0]),y=19*i+9;
                    if(f[1]!="?"){
                        bool km=f[1].EndsWith("km");
                        var kind=km?GridKind.Km:GridKind.Metre;
                        string digits=f[1].Substring(0,f[1].Length-(km?2:1));
                        int edge=GridEdge(kind),bg=b.G(GridUnitEnd-StripLeft,y+GridTop);
                        Learn(row,kind,3,'u',new Patch(b,edge/3-StripLeft,y,GridUnitEnd-edge/3,bg));
                        Text(b,row,kind,digits,edge-3*StripLeft,y,bg);
                    }
                    for(int c=2;c<=3;c++)if(f[c]!="?"){
                        int edge=(c==2?SpeedEdge:RadialEdge)-4-StripLeft;
                        Text(b,row,GridKind.Speed,f[c],3*edge,y,b.G(edge+3,y+GridTop));
                    }
                    if(f[4]!="?"){
                        int edge=TransversalEdge-3*(4+StripLeft);
                        Text(b,row,GridKind.Transversal,f[4],edge,y,b.G(edge/3+3,y+GridTop));
                    }
                }
            }
            void Text(Raster b,int row,GridKind kind,string text,int edge,int y,int bg){
                for(int i=text.Length-1;i>=0;i--){
                    var cell=new Cell3(edge,text[i]==',');
                    Learn(row,kind,cell.Phase,text[i],new Patch(b,cell.X,y,cell.Width,bg),
                        kind==GridKind.Transversal && i>0 && text[i-1]==',');
                    edge=cell.Left;
                }
            }
        }
        internal const int StripWidth=440;
        // Transversal is the only column whose edge is not a whole pixel, so it
        // is given in thirds and has glyph samples of its own. Neighbours reach
        // into its cells: two samples may differ by 0.17, each is within 0.11 of
        // their mean, different digits are 0.36 apart. Matching is not relaxed.
        const int SpeedEdge=363,RadialEdge=419,TransversalEdge=1408;
        // Whole pixels of one symbol whose right edge is given in thirds.
        struct Cell3 {
            internal readonly int Left,X,Width,Phase;
            internal Cell3(int right,bool comma){
                Left=right-(comma?6:22);
                X=(int)Math.Floor(Left/3.0);
                Width=(int)Math.Floor(right/3.0)-X;
                Phase=Left-3*X;
            }
        }
        // Ink relative to the row background, so a highlighted row is the same.
        sealed class Patch {
            internal readonly int Width;
            internal readonly double[] Ink;
            internal Patch(Raster b,int x,int row,int width,int bg){
                Width=width;Ink=new double[width*GridLines];
                for(int j=0,i=0;j<GridLines;j++)for(int k=0;k<width;k++,i++)
                    Ink[i]=(b.G(x+k,row+GridTop+j)-bg)/(200.0-bg);
            }
            internal double Distance(double[] other){
                double worst=0;
                for(int i=0;i<Ink.Length;i++)worst=Math.Max(worst,Math.Abs(Ink[i]-other[i]));
                return worst;
            }
        }
        static readonly Lazy<DigitGrid> grid=new Lazy<DigitGrid>(()=>{
            try{
                using(var strips=new Bitmap(FileName("motion/Digits","panel")))return new DigitGrid(strips,DigitLabels);
            }
            catch(IOException){return null;}
            catch(InvalidDataException){return null;}
            catch(ArgumentException){return null;}
        });
        // Load before the capture clock. The silhouette readers still work
        // without the strips, so a missing file is reported and nothing else.
        static void PrepareGrid(){
            if(grid.Value==null)Console.Error.WriteLine("overview digit samples unavailable");
        }
        internal static bool GridReady {get{return Ready && grid.Value!=null;}}

        static char GridSymbol(DigitGrid g,Raster b,GridKind kind,int index,Cell3 cell,int row,int bg){
            var p=new Patch(b,cell.X,row,cell.Width,bg);
            char symbol='?';
            double best=9,second=9;
            foreach(var m in g.At(index,kind,cell.Phase)){
                if(m.Width!=p.Width)continue;
                double d=p.Distance(m.Ink);
                if(m.Symbol==symbol)best=Math.Min(best,d);
                else if(d<best){second=best;best=d;symbol=m.Symbol;}
                else if(d<second)second=d;
            }
            return best<=GridSame && second>=GridOther?symbol:'?';
        }
        // Empty up to the column edge. The client may draw a sparse pattern of
        // dots behind the table. The edge of a menu is hardly brighter than a
        // dot, but it runs along the whole cell.
        static bool GridEmpty(Raster b,int from,int to,int row,int bg){
            var line=new int[GridLines];
            for(int x=from;x<to;x++){
                // The pixel beside a glyph may carry its soft edge.
                bool beside=x==to-1;
                int marked=0;
                for(int j=0;j<GridLines;j++){
                    int d=Math.Abs(b.G(x,row+GridTop+j)-bg);
                    if(d>(beside?(int)(GridSame*(200-bg)):GridDot))return false;
                    if(d<=GridFlat)continue;
                    marked++;
                    if(!beside && ++line[j]>6)return false;
                }
                if(marked>(beside?10:3))return false;
            }
            return true;
        }
        // The free lines above and below the text of one cell. A menu or a
        // tooltip over a part of it can hide the leading digits of a number.
        static bool Uncovered(Raster b,int from,int to,int row){
            int bg=b.G(to-1,row+GridTop);
            foreach(int y in new[]{row+GridTop,row+7}){
                int marked=0;
                for(int x=from;x<to;x++){
                    int d=Math.Abs(b.G(x,y)-bg);
                    if(d>GridDot || d>GridFlat && ++marked>6)return false;
                }
            }
            return true;
        }
        static int? GridNumber(DigitGrid g,Raster b,GridKind kind,int index,int edge,int left,int row,int bg,bool signed){
            string digits="";
            if(bg>100)return null;
            int right=edge;
            bool minus=false;
            while(true){
                if(digits!="" && GridEmpty(b,left,(int)Math.Floor(right/3.0),row,bg))break;
                if(minus)return null;
                var cell=new Cell3(right,false);
                if(digits.Length==3){
                    var comma=new Cell3(right,true);
                    if(GridSymbol(g,b,kind,index,comma,row,bg)==','){
                        cell=new Cell3(comma.Left,false);
                        if(cell.X<left)return null;
                        char first=GridSymbol(g,b,kind,index,cell,row,bg);
                        if(!Char.IsDigit(first))return null;
                        digits=first+digits;right=cell.Left;
                        continue;
                    }
                }
                if(cell.X<left)return null;
                char symbol=GridSymbol(g,b,kind,index,cell,row,bg);
                if(symbol=='-' && signed && digits!="")minus=true;
                else if(Char.IsDigit(symbol) && digits.Length<3)digits=symbol+digits;
                else return null;
                right=cell.Left;
            }
            if(digits.Length>1 && digits[0]=='0')return null;
            int value=int.Parse(digits);
            return minus?-value:value;
        }
        static int? GridSpeed(Raster b,int dx,int first,int row,bool radial){
            int index=(row-first)/19,edge=(radial?RadialEdge:SpeedEdge)+dx;
            if(grid.Value==null || index>=GridRows)return null;
            return GridNumber(grid.Value,b,GridKind.Speed,index,3*edge,dx+(radial?370:319),row,b.G(edge+3,row+GridTop),radial);
        }
        // Always positive on the screen. No other reader backs this column.
        static int? GridTransversal(Raster b,int dx,int first,int row){
            int index=(row-first)/19,edge=TransversalEdge+3*dx;
            if(grid.Value==null || index>=GridRows)return null;
            return GridNumber(grid.Value,b,GridKind.Transversal,index,edge,dx+430,row,b.G(edge/3+3,row+GridTop),false);
        }
        static int? GridDistance(Raster b,int first,int row){
            int index=(row-first)/19;
            if(grid.Value==null || index>=GridRows)return null;
            int bg=b.G(GridUnitEnd,row+GridTop);
            foreach(var kind in new[]{GridKind.Km,GridKind.Metre}){
                int edge=GridEdge(kind);
                var unit=grid.Value.At(index,kind,3).SingleOrDefault();
                if(unit==null || new Patch(b,edge/3,row,unit.Width,bg).Distance(unit.Ink)>GridSame)continue;
                int? value=GridNumber(grid.Value,b,kind,index,edge,GridLeft,row,bg,false);
                if(!value.HasValue || value<1)return null;
                return kind==GridKind.Km?value<=FarKm?value*1000:null:value<10000?value:null;
            }
            return null;
        }
        // The table rows are 19.185 px apart, so the text of every row sits at its
        // own fraction of a pixel. Measured on rows 0..12 of two recordings, each
        // row is within .04 px of this. Three sampled rows and the first one a
        // whole pixel lower enclose every fraction.
        const double RowPitch=19.185;
        // Enemies are listed from the far end of a warp, 1,091 km was recorded.
        const int FarKm=9999;
        static readonly double[] knots={0,RowPitch-19,2*RowPitch-38,1};
        static int TextRow(int first,int index,out double phase){
            double at=index*RowPitch;
            int whole=(int)Math.Floor(at+1e-6);
            phase=Math.Max(0,at-whole);
            return first+whole;
        }
        // Right edge in thirds of a pixel for a table shifted by dx = 0. Shift is
        // where the units, tens, hundreds and thousands really are, against the
        // samples of Velocity. Measured on rows that other readers confirm.
        sealed class Column {
            internal readonly int Edge,Left;
            internal readonly double[] Shift;
            // The same for a minus before one, two, three and four digits.
            internal double[] Minus=new double[4];
            internal Column(int edge,int left,params double[] shift){Edge=edge;Left=left;Shift=shift;}
        }
        static readonly Column
            kmColumn=new Column(206,GridLeft,-.6,-.2,.6,.6),metreColumn=new Column(222,GridLeft,.4,1.1,.9,.6),
            wideSpeed=new Column(3*SpeedEdge,319,0,0,0,0),wideRadial=new Column(3*RadialEdge,370,0,0,0,0),
            wideTransversal=new Column(TransversalEdge,430,-.3,.4,.9,-.2),
            // The General tab: Velocity is one pixel to the right of the other
            // headings, Transversal is 13 px narrower and cuts "1,052" to "1,05".
            narrowSpeed=new Column(3*SpeedEdge+3,320,0,0,0,0),narrowRadial=new Column(3*RadialEdge,370,.4,1.1,.8,.5){Minus=new[]{.4,1,1.5,.4}},
            narrowTransversal=new Column(1370,430,.2,.25,.75,.4);
        // A sampled glyph moved by a fraction of a pixel, on a wider canvas.
        const int Canvas=10;
        static double[] Lower(DigitGrid g,GridKind kind,int phase,char symbol,double y){
            var seen=new double[4][];
            for(int i=0;i<4;i++){
                var m=g.At(i%3,kind,phase).FirstOrDefault(q=>q.Symbol==symbol && !q.AfterComma);
                if(m==null)continue;
                var ink=seen[i]=new double[Canvas*GridLines];
                for(int j=0;j<GridLines-i/3;j++)for(int k=0;k<Math.Min(Canvas,m.Width);k++)
                    ink[(j+i/3)*Canvas+k]=m.Ink[j*m.Width+k];
            }
            int lo=3,hi=3;
            for(int i=0;i<4;i++)if(seen[i]!=null && knots[i]<=y+1e-6)lo=i;
            for(int i=3;i>=0;i--)if(seen[i]!=null && knots[i]>=y-1e-6)hi=i;
            if(seen[lo]==null || seen[hi]==null)return null;
            return lo==hi?seen[lo]:Mix(seen[lo],seen[hi],(y-knots[lo])/(knots[hi]-knots[lo]));
        }
        static double[] Mix(double[] a,double[] b,double t){
            var mixed=new double[a.Length];
            for(int i=0;i<a.Length;i++)mixed[i]=(1-t)*a[i]+t*b[i];
            return mixed;
        }
        static double[] PixelRight(double[] ink){
            var moved=new double[ink.Length];
            for(int i=0;i<ink.Length;i++)moved[i]=i%Canvas==0?0:ink[i-1];
            return moved;
        }
        // x and y are fractions: thirds of a pixel to the right, pixels down.
        static double[] Drawn(DigitGrid g,char symbol,double x,double y){
            if(symbol==','){
                // Sampled at one phase only and a soft dot, so shift the image.
                var dot=Lower(g,GridKind.Speed,0,',',y);
                return dot==null?null:Mix(dot,PixelRight(dot),x/3);
            }
            int phase=(int)Math.Floor(x);
            var left=Lower(g,GridKind.Speed,phase,symbol,y);
            var right=Lower(g,GridKind.Speed,(phase+1)%3,symbol,y);
            if(left==null || right==null)return null;
            return Mix(left,phase==2?PixelRight(right):right,x-phase);
        }
        static readonly ConcurrentDictionary<string,double[][]> drawn=new ConcurrentDictionary<string,double[][]>();
        const string DrawnSymbols="0123456789-";
        // The symbol whose image fits, with the same limits as the sampled cells.
        // A sample is the mean of two places in a number, so each glyph may sit a
        // tenth of a pixel aside. Every symbol gets that freedom, also the rival.
        static char DrawnSymbol(DigitGrid g,Raster b,bool comma,double left,double y,int row,int bg,int skip=0){
            string symbols=comma?",":DrawnSymbols;
            var fit=new double[symbols.Length];
            for(int i=0;i<fit.Length;i++)fit[i]=9;
            for(int step=comma?0:-2;step<=(comma?0:2);step++){
                double at=Math.Round(left+.2*step,1);
                int px=(int)Math.Floor(at/3+1e-6);
                double x=Math.Max(0,at-3*px);
                int width=comma?2:x>=2?8:7;
                var images=drawn.GetOrAdd(x.ToString("F1")+"/"+y.ToString("F3")+comma,
                    _=>symbols.Select(q=>Drawn(g,q,x,y)).ToArray());
                var p=new Patch(b,px,row,width,bg);
                for(int i=0;i<images.Length;i++){
                    if(images[i]==null)return '?';
                    double d=0;
                    for(int j=0;j<GridLines;j++)for(int k=skip;k<width;k++)
                        d=Math.Max(d,Math.Abs(p.Ink[j*width+k]-images[i][j*Canvas+k]));
                    fit[i]=Math.Min(fit[i],d);
                }
            }
            int best=Array.IndexOf(fit,fit.Min());
            return fit[best]<=GridSame && fit.Where((d,i)=>i!=best).All(d=>d>=GridOther)?symbols[best]:'?';
        }
        static int? DrawnNumber(Raster b,Column column,int dx,int first,int index,bool signed,int? background=null){
            var g=grid.Value;
            if(g==null)return null;
            double y;
            int row=TextRow(first,index,out y),right=column.Edge+3*dx,left=column.Left+dx;
            int bg=background??b.G(right/3+3,row+GridTop);
            if(bg>100 || row+GridTop+GridLines>b.h)return null;
            string digits="";
            bool minus=false,grouped=false,needMark=false;
            // The end of a minus or of a comma reaches into the first pixel of the
            // digit after it. Such a digit is read without that pixel, and only
            // that mark may then stand before it.
            Func<double,char> digit=at=>{
                char seen=DrawnSymbol(g,b,false,at,y,row,bg);
                if(seen!='?' || !signed && digits.Length!=2)return seen;
                seen=DrawnSymbol(g,b,false,at,y,row,bg,1);
                if(!Char.IsDigit(seen))return '?';
                needMark=true;
                return seen;
            };
            while(true){
                int place=Math.Min(3,digits.Length);
                double shift=column.Shift[place];
                if(digits!="" && !needMark && GridEmpty(b,left,(int)Math.Floor((right+column.Shift[place-1])/3),row,bg))break;
                if(minus)return null;
                if(digits.Length==3 && !grouped &&
                    DrawnSymbol(g,b,true,right-6+(column.Shift[2]+shift)/2,y,row,bg)==','){
                    right-=6;grouped=true;needMark=false;
                    if((right-22)/3<left)return null;
                    char lead=digit(right-22+shift);
                    if(!Char.IsDigit(lead))return null;
                    digits=lead+digits;right-=22;
                    continue;
                }
                if(needMark){
                    if(!signed || (right-22)/3<left ||
                        DrawnSymbol(g,b,false,right-22+column.Minus[digits.Length-1],y,row,bg)!='-')return null;
                    minus=true;needMark=false;right-=22;
                    continue;
                }
                if((right-22)/3<left)return null;
                char symbol=digits.Length<3?digit(right-22+shift):'?';
                if(Char.IsDigit(symbol))digits=symbol+digits;
                else if(signed && digits!="" &&
                    DrawnSymbol(g,b,false,right-22+column.Minus[digits.Length-1],y,row,bg)=='-')minus=true;
                else return null;
                right-=22;
            }
            if(digits.Length>1 && digits[0]=='0')return null;
            int value=int.Parse(digits);
            return minus?-value:value;
        }
        static int? DrawnDistance(Raster b,int first,int index){
            var g=grid.Value;
            if(g==null)return null;
            double y;
            int row=TextRow(first,index,out y);
            if(row+GridTop+GridLines>b.h)return null;
            int bg=b.G(GridUnitEnd,row+GridTop);
            foreach(var kind in new[]{GridKind.Km,GridKind.Metre}){
                int edge=GridEdge(kind),from=edge/3,width=GridUnitEnd-from;
                var unit=DrawnUnit(g,kind,y);
                if(unit==null || new Patch(b,from,row,width,bg).Distance(unit)>GridSame)continue;
                int? value=DrawnNumber(b,kind==GridKind.Km?kmColumn:metreColumn,0,first,index,false,bg);
                if(!value.HasValue || value<1)return null;
                return kind==GridKind.Km?value<=FarKm?value*1000:null:value<10000?value:null;
            }
            return null;
        }
        static double[] DrawnUnit(DigitGrid g,GridKind kind,double y){
            var rows=Enumerable.Range(0,3).Select(r=>g.At(r,kind,3).SingleOrDefault()).ToArray();
            if(rows[0]==null)return null;
            int width=rows[0].Width;
            var below=new double[rows[0].Ink.Length];
            Array.Copy(rows[0].Ink,0,below,width,below.Length-width);
            var seen=rows.Select(m=>m==null?null:m.Ink).Concat(new[]{below}).ToArray();
            int lo=0,hi=3;
            for(int i=0;i<4;i++)if(seen[i]!=null && knots[i]<=y+1e-6)lo=i;
            for(int i=3;i>=0;i--)if(seen[i]!=null && knots[i]>=y-1e-6)hi=i;
            return lo==hi?seen[lo]:Mix(seen[lo],seen[hi],(y-knots[lo])/(knots[hi]-knots[lo]));
        }
        // Row in the table, Distance, Velocity, Radial, Transversal. A question mark is a
        // cell that supplies no sample. Read by eye, see the strips.
        static readonly string[] DigitLabels={
            "0 35km ? -61 139","0 41km 1,488 2,326 373","0 2,762m 206 -105 207",
            "0 3,201m 215 332 344","0 3,689m 208 357 325","0 7,593m 232 270 140",
            "0 8,139m 217 246 113","0 4,456m 207 -64 606","0 28km 955 -895 553",
            "0 13km 76 -74 14","0 5,820m 386 -32 314","0 5,077m 389 -167 284",
            "0 80km 1,407 -1,406 169","0 76km ? -1,669 214","0 67km 1,752 -1,735 252",
            "0 54km 1,378 -1,404 252","0 119km 143 -510 212","0 7,318m 1,759 -1,076 809",
            "0 22km 214 1,291 552","0 9,942m 1,757 -1,684 560","1 23km ? ? 432",
            "1 28km 1,494 -1,523 246","1 15km 1,752 ? 600","1 20km 206 -1,028 178",
            "1 34km 1,474 535 215","1 32km ? 2,311 452","1 4,559m 210 59 295",
            "1 5,810m 680 491 534","1 6,276m 456 373 261","1 8,047m 216 248 114",
            "1 8,400m 217 240 105","1 27km ? -27 31","1 6,784m 1,302 -852 768",
            "1 5,993m 868 -521 577","1 5,661m 237 ? 207","1 121km 142 -579 94",
            "1 119km 203 -619 95","1 7,322m 1,416 ? 374","1 9,132m 920 2,167 188",
            "1 26km 223 229 225","2 124km 0 -408 97","2 123km 0 -411 98",
            "2 27km 877 -449 427","2 22km ? -1,241 206","2 21km ? -1,267 239",
            "2 15km 1,753 -1,282 374","2 14km 616 -387 225","2 14km 220 583 982",
            "2 16km 219 1,124 1,958","2 26km 217 2,057 1,605","2 28km 217 1,125 865",
            "2 30km 218 60 408","2 29km 993 -1,336 266","0 ? ? ? 1,298",
            "2 ? ? ? 673","1 ? ? ? 1,633","2 ? ? ? 2,015",
            "2 ? ? ? 1,800","2 ? ? ? 134","1 ? ? ? 1,479",
            "2 ? ? ? 1,493","2 ? ? ? 48","2 ? ? ? 793",
            "2 ? ? ? 1,720","1 ? ? ? 1,005","0 ? ? ? 1,634",
            "0 ? ? ? 1,577","0 ? ? ? 935","1 ? ? ? 1,145",
            "0 ? ? ? 1,789","0 ? ? ? 1,064","0 ? ? ? 797",
            "0 ? ? ? 1,142","0 ? ? ? 409","1 ? ? ? 1,298",
            "2 ? ? ? 553","0 ? ? ? 1,943","1 ? ? ? 956",
            "1 ? ? ? 832","2 ? ? ? 304","0 ? ? ? 1,382",
            "0 ? ? ? 1,403",
        };
    }
}
