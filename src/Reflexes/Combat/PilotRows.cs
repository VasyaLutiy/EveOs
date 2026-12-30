using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Header=EveOS.HugeOverview.Header;

namespace EveOS {
    // What the client draws around the icon of a row while we lock that ship (#160).
    // Begun: four light corners run in and out. Done: two arrows point at it.
    internal enum OurLock {Unread,None,Begun,Done}
    internal sealed class PilotRow {
        // What the client paints the row with. Null: no entry of the data file fits.
        internal RowColour Colour;
        // His colour is one of the active attack profile.
        internal bool Enemy;
        // Hostile only for Enemy. Velocity and Radial only when whole.
        internal OverviewContact Contact;
        // A number longer than its column loses its end. What is left of it still
        // tells that the speed is not below this.
        internal int? SpeedAtLeast;
        // By the sign of Radial, null when nothing was read there.
        internal bool? Closer;
        // The picture of the name. It is never read, only compared.
        internal double[] Name;
        // The first row of his table.
        internal int Top;
        // The words the caption may show for him: the type of his ship, or the name
        // of the row when that is no pilot. As much of them as the columns show.
        internal WordCell Type,Label;
        internal OurLock Lock;
        // Each colour once, as the pilot is told.
        internal static string Colours(IEnumerable<PilotRow> rows){return AttackProfile.Tell(rows.Where(r=>r.Colour!=null).Select(r=>r.Colour).Distinct());}
    }
    // Ink lines the letters up from the left. Cut: the column had no room for more.
    internal sealed class WordCell {internal double[] Ink;internal int Width;internal bool Cut;}
    // The table of pilots, #135: the one with the heading Militia. Rows takes the
    // columns of the known tabs as one piece and refuses it. Here every heading
    // is found on its own, and a column ends where the next one begins, so their
    // order and their widths may change. No input capability.
    static partial class HugePanelReader {
        // Left and right end of a word in the reference headings.
        static readonly int[] nameWord={102,132},typeWord={193,219},speedWord={329,365},radialWord={376,404},transversalWord={433,468};
        // "Militia" is not among the references: its ink, two hex digits a pixel.
        static readonly string[] militiaWord={
            "00000000000000000010030c050306000000000000060000000000000000",
            "0011201300011f1a0f23143624161c010d1e06000b210900000000000000",
            "0025542c00184f3809101140230f19001e471f00021a000003070a060000",
            "002c5e44253757391b321c46261c2a04315d4b1f1d2f07133440403a0c00",
            "0028484a444d5234243d2242272d3a05243e12001d400d0c1f1c2d472300",
            "0029372c4f3f4335223e1e45252e3b01243910001a3e0c0e262c334f2400",
            "002a3613201e37311e3f2144242a3a021f420a001e411b2f453031542600",
            "002b3b0300073434224221422f313d0616461e051e3c1e363d0f1f482100",
            "0224370600053233223b1a37393937080f39472f373d1828433e41552900",
            "0010140000001516091703121f1f160000122a1e1c18010720322d2e1200",
            "000000000000000000000000000000000000000000000000000000000000",
            "000000000000000000000000000000000000000000000000000001000000"};
        // The client draws in its own pixels and the picture is scaled by .8, so a
        // window moved by one of them stands at another fraction of ours. Measured
        // on the headings of three flights at every quarter of a pixel, across and
        // down: the right word .94 and more, the best wrong one .81.
        internal const double WordSame=.88;
        const int WordLines=12;
        // From the last digit of a column to the heading of the next one.
        const int ColumnGap=14;
        sealed class Span {internal int Left,Right;}

        static Dictionary<string,double[][]> wordInk;
        // Every known picture of every word, line by line.
        static Dictionary<string,double[][]> WordInk(){
            var ink=wordInk;
            if(ink!=null)return ink;
            Func<int[],double[][]> cut=w=>refs.Select(h=>{
                int n=w[1]-w[0];
                return Enumerable.Range(0,n*WordLines).Select(i=>(double)Math.Max(0,h.Template.G(h.Left+w[0]+i%n,h.Row-25+i/n)-20)).ToArray();
            }).ToArray();
            ink=new Dictionary<string,double[][]>{{"distance",cut(distanceWord)},{"name",cut(nameWord)},{"type",cut(typeWord)},{"velocity",cut(speedWord)},{"radial",cut(radialWord)},{"transversal",cut(transversalWord)},
                {"militia",new[]{militiaWord.SelectMany(l=>Enumerable.Range(0,l.Length/2).Select(i=>(double)Convert.ToInt32(l.Substring(2*i,2),16))).ToArray()}}};
            return wordInk=ink;
        }
        // How alike the place is to the word, at the best fraction of a pixel. The
        // ground is taken off, so that any other word is not half the same already.
        internal static double Word(HugeOverview.Raster b,string word,int left,int row){PointF at;return Word(b,word,left,row,out at);}
        // at: how far the word stands from the place that was asked for.
        static double Word(HugeOverview.Raster b,string word,int left,int row,out PointF at){
            double best=0;
            at=PointF.Empty;
            foreach(var ink in WordInk()[word]){
                int n=ink.Length/WordLines,atX=0,atY=0;
                double near=0;
                for(int dy=-1;dy<=1;dy++)for(int dx=-2;dx<=2;dx++){
                    double s=Alike(ink,n,b,left+dx,row+dy,0,0);
                    if(s>near){near=s;atX=dx;atY=dy;}
                }
                if(near>best){best=near;at=new PointF(atX,atY);}
                if(near<.6)continue;
                foreach(double y in parts)foreach(double x in parts){
                    if(x==0 && y==0)continue;
                    double s=Alike(ink,n,b,left+atX,row+atY,x,y);
                    if(s>best){best=s;at=new PointF((float)(atX+x),(float)(atY+y));}
                }
            }
            return best;
        }
        static readonly double[] parts={-.75,-.5,-.25,0,.25,.5,.75};
        static double Alike(double[] ink,int n,HugeOverview.Raster b,int left,int row,double partX,double partY){
            int x0=left+(int)Math.Floor(partX),y0=row-25+(int)Math.Floor(partY);
            if(x0<0 || x0+n>=b.w || y0<0 || y0+WordLines>=b.h)return 0;
            double u=partX-Math.Floor(partX),v=partY-Math.Floor(partY),sa=0,sb=0,aa=0,bb=0,ab=0;
            Func<int,int,double> at=(x,y)=>Math.Max(0,b.G(x,y)-20);
            for(int y=0,i=0;y<WordLines;y++){
                double before=at(x0,y0+y)*(1-v)+(v==0?0:at(x0,y0+y+1)*v);
                for(int x=0;x<n;x++,i++){
                    double after=at(x0+x+1,y0+y)*(1-v)+(v==0?0:at(x0+x+1,y0+y+1)*v),q=before*(1-u)+after*u,p=ink[i];
                    before=after;
                    sa+=p;sb+=q;aa+=p*p;bb+=q*q;ab+=p*q;
                }
            }
            aa-=sa*sa/ink.Length;bb-=sb*sb/ink.Length;
            return aa*bb<=1?0:(ab-sa*sb/ink.Length)/Math.Sqrt(aa*bb);
        }
        // The column of distances drawn anew where the samples of the digits were
        // taken: moved by the fraction of a pixel the heading is off.
        static Raster Straight(Raster b,double dx,double dy){
            const int width=110;
            var moved=new Raster(b.w,b.h);
            Func<double,double,double,double,double,double> cubic=(p,q,r,s,t)=>q+.5*t*(r-p+t*(2*p-5*q+4*r-s+t*(3*(q-r)+s-p)));
            int x0=(int)Math.Floor(dx),y0=(int)Math.Floor(dy);
            Func<int,int,int> keep=(v,n)=>Math.Max(0,Math.Min(n-1,v));
            var line=new double[width*b.h];
            for(int y=0;y<b.h;y++)for(int x=0;x<width;x++)
                line[y*width+x]=cubic(b.G(keep(x+x0-1,b.w),y),b.G(keep(x+x0,b.w),y),b.G(keep(x+x0+1,b.w),y),b.G(x+x0+2,y),dx-x0);
            for(int y=0;y<b.h;y++)for(int x=0;x<width;x++){
                Func<int,double> at=i=>line[keep(y+y0+i,b.h)*width+x];
                int v=(int)Math.Round(Math.Max(0,Math.Min(255,cubic(at(-1),at(0),at(1),at(2),dy-y0))));
                moved.p[y*b.w+x]=v<<16|v<<8|v;
            }
            return moved;
        }
        // Where the words of the heading line stand.
        static List<Span> Words(Raster b,int row){
            var words=new List<Span>();
            for(int x=2;x<b.w-2;x++){
                if(!Enumerable.Range(row-25,12).Any(y=>b.G(x,y)>52))continue;
                if(words.Count>0 && x-words.Last().Right<8)words.Last().Right=x;
                else words.Add(new Span{Left=x,Right=x});
            }
            return words;
        }
        // Null when this is no table of pilots, or a heading is hidden. A layout with
        // it: the table is whole, every heading is in sight and none is Militia.
        internal static PilotRow[] PilotRows(Bitmap panel,out Header layout){string lost;return PilotRows(panel,out layout,out lost);}
        // lost: which heading was not found, and how near the best place came.
        internal static PilotRow[] PilotRows(Bitmap panel,out Header layout,out string lost){
            layout=null;lost="picture";
            if(!Ready || panel.Width!=544 || panel.Height!=610)return null;
            var b=new Raster(panel);
            lost=Lost("distance",0);
            // Distance keeps its place, like the icons beside it. A window with other
            // tabs may stand below or above (#184): the table of pilots is the one with
            // the heading Militia, and what is told of an unread one is about the first.
            var tables=Tables(b);
            for(int i=0;i<tables.Length;i++){
                Header seen;
                string why;
                var rows=PilotRows(b,tables[i],out seen,out why);
                if(rows!=null || i==0){layout=seen;lost=why;}
                if(rows!=null)return rows;
            }
            return null;
        }
        static bool OfPilots(Raster b,int first){return Words(b,first).Any(w=>w.Left>90 && Word(b.View(),"militia",w.Left,first)>=WordSame);}
        internal const string NoEdge="edge";
        static PilotRow[] PilotRows(Raster b,int first,out Header layout,out string lost){
            layout=null;
            int height=b.h;
            var view=b.View();
            var off=PointF.Empty;
            double best=Word(view,"distance",distanceWord[0],first,out off);
            lost=Lost("distance",best);
            if(best<WordSame)return null;
            var words=Words(b,first);
            string missing=null;
            Func<string,bool,int> find=(word,ends)=>{
                var same=words.Select(w=>w.Left<=90?0:Word(view,word,w.Left,first)).ToArray();
                int i=Array.IndexOf(same,same.DefaultIfEmpty(0).Max());
                // The last column has nothing to tell its end by.
                if(i>=0 && same[i]>=WordSame && (!ends || i+1<words.Count))return i;
                missing=missing??Lost(word,i<0?0:same[i]);
                return -1;
            };
            Func<string,Span> column=word=>{
                int i=find(word,true);
                return i<0?null:new Span{Left=words[i].Left,Right=words[i+1].Left-ColumnGap};
            };
            int militia=find("militia",false),name=find("name",true);
            Span speed=column("velocity"),radial=column("radial");
            lost=missing;
            int end=0;
            if(missing!=null){
                if(militia>=0 || name<0 || !Uncovered(b,first))return null;
                // Whole, but the table above it, which may be the one of pilots, is not.
                if(Lower(b,first)){lost=Lost("distance",0);return null;}
                if((end=WindowEnd(b,first))==0){lost=NoEdge;return null;}
                layout=refs[0].At(first,best);
                Bounds(layout,b.Above(end),height,0);
                return null;
            }
            if((end=WindowEnd(b,first))==0){lost=NoEdge;return null;}
            b=b.Above(end);
            Span transversal=column("transversal"),type=column("type");
            lost=null;
            layout=refs[0].At(first,best);
            var attack=AttackProfile.Current;
            var rows=new List<PilotRow>();
            Raster straight=null;
            for(int index=0,y=first;y+9<b.h;index++,y=first+(int)(index*RowPitch)){
                var fill=RowFill(b,y);
                // Nothing where the distance stands, or a row that is fading out.
                if(!Enumerable.Range(40,50).Any(x=>Enumerable.Range(y-4,9).Any(j=>b.G(x,j)-fill.G>=70)))continue;
                bool chosen;
                var colour=attack.Known.Find(fill,out chosen);
                bool enemy=attack.Attacks(colour);
                Func<Raster,int?> metres=q=>GridDistance(q,first,y)??DrawnDistance(q,first,index)??PlainDistance(q,y,fill.G);
                int? distance=null;
                if(Even(b,GridLeft,95,y,fill.G)){
                    distance=metres(b);
                    if(!distance.HasValue && (Math.Abs(off.X)>=.25 || Math.Abs(off.Y)>=.25))distance=metres(straight=straight??Straight(b,off.X,off.Y));
                }
                // Text of a window over the table is no pilot.
                if(colour==null && !distance.HasValue)continue;
                var v=ReadSpeed(b,speed,y,fill.G);
                var r=ReadSpeed(b,radial,y,fill.G);
                var t=transversal==null?new CellSpeed():ReadSpeed(b,transversal,y,fill.G);
                rows.Add(new PilotRow{Top=first,Colour=colour,Enemy=enemy,SpeedAtLeast=v.AtLeast,Closer=r.Any?r.Minus:(bool?)null,Name=NamePicture(b,words[name].Left,words[name+1].Left-6,y,fill.G),Type=type==null?null:ReadWord(b,type.Left-4,type.Right+ColumnGap-5,y,fill.G),
                    Label=ReadWord(b,words[name].Left-4,words[name+1].Left-5,y,fill.G),Lock=LockMark(b,y,fill.B),
                    Contact=new OverviewContact{Row=y,Hostile=enemy,PlayerOutline=true,Distance=distance,Velocity=v.Value,Radial=r.Value,Transversal=t.Value,
                        // The highlight of the chosen row makes a painted one lighter.
                        Selected=chosen || colour==null && fill.B-fill.R>12 && fill.G-fill.R>8,
                        Bracket=IncomingAggression.Unknown,TypeMark=new byte[0],Immobile=v.Any || r.Any?false:(bool?)null}});
            }
            Bounds(layout,b,height,rows.Count==0?0:rows.Last().Contact.Row);
            return rows.ToArray();
        }
        // A menu, a tooltip or a window over the headings has an edge, and the edge
        // crosses the even ground just above the words or just below them. On the
        // recordings of 27 and 28 December the ground alone changes by 3 at most, the
        // faintest tooltip by 28. The right end below belongs to the scroll bar.
        const int EdgeStep=6;
        static bool Uncovered(Raster b,int row){return Ground(b,row-29,b.w-10) && Ground(b,row-13,b.w-29);}
        static bool Ground(Raster b,int top,int right){
            // The darkest of three lines: the client strews single dots over it.
            Func<int,int> at=x=>Enumerable.Range(top,3).Min(y=>{int c=b.p[y*b.w+x];return (c>>16&255)+(c>>8&255)+(c&255);});
            for(int x=6;x+3<=right;x++)if(Math.Abs(at(x+3)-at(x))>EdgeStep)return false;
            return true;
        }
        static string Lost(string word,double same){return word+" "+same.ToString("0.00",System.Globalization.CultureInfo.InvariantCulture);}
#if WAKE_TESTS
        // For each word the best place on the line and the best of the others.
        internal static IEnumerable<KeyValuePair<double,double>> Headings(Bitmap panel){
            Header layout;
            if(PilotRows(panel,out layout)==null)yield break;
            var b=new Raster(panel);
            foreach(string word in WordInk().Keys.Where(w=>w!="distance")){
                var same=Words(b,layout.Row).Select(w=>Word(b.View(),word,w.Left,layout.Row)).OrderByDescending(s=>s).ToArray();
                yield return new KeyValuePair<double,double>(same[0],same[1]);
            }
        }
#endif
        // For whoever asks for enemies only. A pilot whose colour is not recognised
        // may be one, so without an attack colour the list is unread and not empty.
        // ship: with the caption of an order, else null.
        static OverviewContact[] PilotContacts(Bitmap panel,Raster ship,out Header layout){
            var rows=PilotRows(panel,out layout);
            if(rows==null || rows.All(r=>!r.Enemy) && rows.Any(r=>r.Colour==null))return null;
            foreach(var r in rows)r.Contact.ShipName=true;
            if(ship!=null)ShipInCaption(ship,rows);
            return rows.Select(r=>r.Contact).ToArray();
        }
        // The caption shows the name of the ship. Until its pilot chooses another one
        // that is its type, and the row shows the type, or the beginning of it (#164).
        // So the caption means a row when it agrees with this one alone, whatever its
        // colour. A name that agrees with none tells nothing about anybody.
        static void ShipInCaption(Raster ship,PilotRow[] rows){
            int line,left=CaptionName(ship,out line),right=0;
            if(left==0)return;
            foreach(int threshold in new[]{60,70,80,50}){
                var run=Split(ship,60,line-9,460,18,0,threshold);
                int dash=Dash(run,line);
                if(dash<1)continue;
                right=run[dash-1].x+run[dash-1].w;
                break;
            }
            // Whoever cannot be read may be the one.
            if(right<=left || rows.Any(r=>r.Type==null || r.Label==null))return;
            var alike=rows.Select(r=>Math.Max(WordInCaption(ship,line,left,right,r.Type),WordInCaption(ship,line,left,right,r.Label))).ToArray();
            int one=Array.FindIndex(alike,s=>s>=WordInSame);
            if(one<0 || alike.Where((s,i)=>i!=one).Any(s=>s>WordInOther))return;
            for(int i=0;i<rows.Length;i++)rows[i].Contact.InCaption=i==one;
        }
        const double WordInSame=.86,WordInOther=.80;
        // The letters are as large as those of the names, see NamesInCaption. At
        // least two thirds of a name have to be in sight: "Caldar" may be the
        // beginning of a ship and of a beacon.
        internal static double WordInCaption(Bitmap ship,WordCell type){
            var b=new Raster(ship);
            int line,left=CaptionName(b,out line);
            var run=left==0?null:Split(b,60,line-9,460,18,0,60);
            int dash=run==null?-1:Dash(run,line);
            return dash<1?-1:WordInCaption(b,line,left,run[dash-1].x+run[dash-1].w,type);
        }
        static double WordInCaption(Raster ship,int line,int left,int right,WordCell type){
            double width=(right-left)/NameScale;
            if(width<type.Width-3 || width>(type.Cut?type.Width*1.5:type.Width+3))return 0;
            int parts=Math.Max(1,type.Width/10);
            double best=0;
            var seen=new double[type.Ink.Length];
            // The arm of a T is thinner than what CaptionName takes for a letter.
            for(int across=-9;across<=4;across++)for(int down=-3;down<=2;down++){
                for(int j=0;j<seen.Length;j++){
                    double x=left+across*.5+(j%type.Width)*NameScale,y=line+down*.5+(j/type.Width-(NameHeight-1)/2.0)*NameScale;
                    int px=(int)x,py=(int)y;
                    x-=px;y-=py;
                    seen[j]=(1-y)*((1-x)*ship.G(px,py)+x*ship.G(px+1,py))+y*((1-x)*ship.G(px,py+1)+x*ship.G(px+1,py+1));
                }
                double worst=1;
                for(int part=0;part<parts && worst>best;part++){
                    double sa=0,sb=0,aa=0,bb=0,ab=0;
                    int n=0;
                    for(int y=0;y<NameHeight;y++)for(int x=part*type.Width/parts;x<(part+1)*type.Width/parts;x++){
                        double u=type.Ink[y*type.Width+x],v=seen[y*type.Width+x];
                        n++;sa+=u;sb+=v;aa+=u*u;bb+=v*v;ab+=u*v;
                    }
                    double norm=(aa-sa*sa/n)*(bb-sb*sb/n);
                    worst=Math.Min(worst,norm<1?0:(ab-sa*sb/n)/Math.Sqrt(norm));
                }
                best=Math.Max(best,worst);
            }
            return best;
        }
        // Null under a tooltip or without a word. The client leaves out the letters
        // that find no room, it does not cut one in two.
        static WordCell ReadWord(Raster b,int left,int right,int row,int fill){
            if(!Even(b,left,right,row,fill))return null;
            Func<int,bool> ink=x=>Enumerable.Range(row-6,12).Any(y=>b.G(x,y)-fill>=40);
            var at=Enumerable.Range(left,right-left).Where(ink).ToArray();
            if(at.Length==0)return null;
            int width=at.Last()-at[0]+1;
            const int letter=11;
            return new WordCell{Width=width,Cut=at.Last()>=right-letter,
                Ink=Enumerable.Range(0,width*NameHeight).Select(i=>(double)Math.Max(0,b.G(at[0]+i%width,row-NameHeight/2+i/width)-fill)).ToArray()};
        }
        // The corners are grey and half transparent, so they are read in blue, where
        // the red and the yellow corners of his own aim at us are dark, and so is
        // the orange tag that may cover one of the four. On the recordings of 27 and
        // 28 December they were there on each of the 69 pictures of eight locks, two
        // of them on pilots, and around no ship that nobody was locking. Five clicks
        // that the client refused showed them too, each on a single picture.
        const int IconX=22,CornerInk=25,ArrowInk=110;
        static OurLock LockMark(Raster b,int row,int fill){
            if(!Even(b,36,95,row,b.G(38,row-7)))return OurLock.Unread;
            Func<int,int,int> ink=(x,y)=>x<0 || y<0 || x>=b.w || y>=b.h?0:(b.p[y*b.w+x]&255)-fill;
            for(int dy=-1;dy<=1;dy++)for(int dx=-1;dx<=1;dx++){
                int cx=IconX+dx,cy=row+dy;
                for(int k=3;k<=8;k++){
                    int seen=0;
                    foreach(int sx in new[]{-1,1})foreach(int sy in new[]{-1,1}){
                        int along=0,down=0;
                        for(int i=k;i<k+4;i++){
                            along+=Math.Max(ink(cx+sx*i,cy+sy*k),ink(cx+sx*i,cy+sy*(k+1)));
                            down+=Math.Max(ink(cx+sx*k,cy+sy*i),ink(cx+sx*(k+1),cy+sy*i));
                        }
                        // The hull of a larger ship runs on where a corner has its gaps.
                        int gap=Math.Max(ink(cx+sx*(k+3),cy+sy*(k+3)),Math.Max(ink(cx,cy+sy*(k+2)),ink(cx,cy+sy*(k+3))));
                        int arm=Math.Min(along,down);
                        if(arm>=4*CornerInk && gap*16<arm)seen++;
                    }
                    if(seen>=3)return OurLock.Begun;
                }
                // The tips of both arrows and the ends of their wings.
                if(new[]{-1,1}.All(s=>new[]{new Point(4,0),new Point(5,-1),new Point(5,1),new Point(6,-2)}.All(p=>ink(cx+s*p.X,cy+p.Y)>=ArrowInk)))return OurLock.Done;
            }
            return OurLock.None;
        }
        // The lines above and below the text, all along the row.
        static Color RowFill(Raster b,int row){
            Func<int,int> middle=shift=>{
                var line=new List<int>();
                foreach(int y in new[]{row-7,row+7})for(int x=14;x<500;x+=3)line.Add(b.p[y*b.w+x]>>shift&255);
                line.Sort();
                return line[line.Count/2];
            };
            return Color.FromArgb(middle(16),middle(8),middle(0));
        }
        // No menu and no tooltip over a cell.
        static bool Even(Raster b,int from,int to,int row,int fill){
            return new[]{row-7,row+7}.All(y=>Enumerable.Range(from,to-from).Count(x=>Math.Abs(b.G(x,y)-fill)>12)<=2);
        }
        // Where the images of the digits do not fit. Whole numbers end at one
        // place before km and at another one before m.
        static int? PlainDistance(Raster b,int row,int fill){
            foreach(int threshold in new[]{60,70,80}){
                var run=Split(b,31,row-7,64,15,0,threshold);
                if(run.Count<2)continue;
                var u=run.Last();
                bool km=Km(u,panelKm),m=Math.Abs(u.x-80)<=1 && u.w>=8 && u.w<=10 && u.h>=6 && u.h<=8 && u.Similarity(labels.Value.metre)>=.9;
                if(!km && !m)continue;
                int? n=ReadSpeed(b,new Span{Left=38,Right=km?68:74},row,fill).Value;
                return n<0 || km && n==0?null:km?n*1000:n;
            }
            return null;
        }
        struct CellSpeed {internal int? Value,AtLeast;internal bool Any,Minus;}
        // A whole number ends at the right edge. A longer one begins at the left
        // edge and is cut: "51,53", "1,297,". It must never pass for a small one.
        static CellSpeed ReadSpeed(Raster b,Span c,int row,int fill){
            var r=new CellSpeed();
            if(!Even(b,c.Left-3,c.Right+1,row,fill))return r;
            int whole=0,cut=0,minus=0,plain=0;
            // The minus and the comma are faint and may touch the next digit. From
            // 100 on the digits themselves lose strokes.
            var eights=new List<int>();
            for(int threshold=60;threshold<=95;threshold+=5){
                var run=Split(b,c.Left-3,row-7,c.Right+5-c.Left,15,0,threshold);
                bool sign=run.Count>1 && run[0].h<=2 && run[0].w>=3 && run[0].w<=7 && Math.Abs(run[0].y-row)<=2;
                if(sign)run.RemoveAt(0);
                if(run.Count==0)continue;
                if(sign)minus++;
                else if(Digit(run[0],false)!='?')plain++;
                var groups=new List<string>{""};
                bool legible=true;
                double before=0;
                foreach(var g in run){
                    if(g.w<=3 && g.h<=4 && g.y>=row+1){groups.Add("");before=0;continue;}
                    // Digits are 7.3 px apart and 9.3 with a comma between them.
                    double middle=g.x+g.w/2.0,step=before==0?7:middle-before;
                    before=middle;
                    if(step>=8.6)groups.Add("");
                    if(g.h<7 || g.w>7 || step>10.8)legible=false;
                    char digit=Digit(g,false);
                    // With their thin strokes gone 0 and 6 look like 8. A real one
                    // looks so from the start.
                    if(digit=='8' && threshold<=65)eights.Add(g.x);
                    if(digit=='8' && !eights.Any(x=>Math.Abs(x-g.x)<=1))digit='?';
                    groups[groups.Count-1]+=digit;
                }
                if(!legible || groups[0]=="" || groups[0].Length>3 || groups.Skip(1).Take(groups.Count-2).Any(x=>x.Length!=3))continue;
                string last=groups.Last();
                if(last.Length<=3 && (groups.Count==1 || last.Length==3) && Math.Abs(run.Last().x+run.Last().w-c.Right)<=2){
                    int? n=ReadInteger(String.Concat(groups));
                    if(!n.HasValue)continue;
                    if(whole>0 && n!=r.Value)return new CellSpeed();
                    r.Value=n;whole++;
                }else if(groups.Count>1 && Math.Abs(run[0].x-c.Left-(sign?7:0))<=3 && (groups.Count>2 || last.Length<3)){
                    // An illegible digit counts as the smallest one.
                    int n=int.Parse(new string(groups[0].Select((x,i)=>x!='?'?x:i==0?'1':'0').ToArray()));
                    for(int i=1;i<groups.Count;i++)n*=1000;
                    r.AtLeast=cut==0?n:Math.Min(n,r.AtLeast.Value);cut++;
                }
            }
            r.Minus=minus>=2;
            r.Any=r.Minus || minus==0 && plain>=2;
            if(whole<2 || cut>0)r.Value=null;
            if(cut<2 || whole>0)r.AtLeast=null;
            r.Value=!r.Any?null:r.Minus?-r.Value:r.Value;
            return r;
        }
        static double[] NamePicture(Raster b,int left,int right,int row,int fill,int most=NameWidth){
            int width=Math.Min(most,Math.Max(NameParts,right-left));
            var ink=new double[width*NameHeight];
            for(int i=0;i<ink.Length;i++)ink[i]=Math.Max(0,b.G(left+i%width,row-NameHeight/2+i/width)-fill);
            return ink;
        }
        // The least alike of four parts, so that a common beginning does not carry
        // a different end. A short name leaves the same parts empty.
        internal static double NameAlike(double[] a,double[] b){return a==null || b==null?0:Alike(a,a.Length/NameHeight,b,b.Length/NameHeight,NameHeight,NameParts);}
        // Two pictures of one line of text. Every row of the table stands at its own
        // fraction of a pixel, and so does a window that was moved, therefore the
        // best shift of up to a pixel counts. The text is where the other one is.
        static double Alike(double[] a,int wa,double[] b,int wb,int height,int parts){
            int width=Math.Min(wa,wb);
            if(width<parts || Math.Abs(wa-wb)>width/4)return 0;
            double best=0;
            foreach(double dy in nudge)foreach(double dx in nudge){
                double u=dx-Math.Floor(dx),v=dy-Math.Floor(dy),worst=1;
                int x0=(int)Math.Floor(dx),y0=(int)Math.Floor(dy);
                Func<int,int,double> at=(x,y)=>x<0 || y<0 || x>=wb || y>=height?0:b[y*wb+x];
                for(int part=0;part<parts && worst>best;part++){
                    double sa=0,sb=0,aa=0,bb=0,ab=0;
                    int n=0;
                    // The outer lines and columns have no neighbour to mix with.
                    for(int y=1;y<height-1;y++)for(int x=Math.Max(1,(part*width+parts-1)/parts);x<Math.Min(width-1,((part+1)*width+parts-1)/parts);x++){
                        double p=a[y*wa+x],q=u==0 && v==0?at(x+x0,y+y0):
                            (at(x+x0,y+y0)*(1-u)+at(x+x0+1,y+y0)*u)*(1-v)+(at(x+x0,y+y0+1)*(1-u)+at(x+x0+1,y+y0+1)*u)*v;
                        n++;sa+=p;sb+=q;aa+=p*p;bb+=q*q;ab+=p*q;
                    }
                    double s=aa-sa*sa/n,t=bb-sb*sb/n;
                    bool noA=s<400*n,noB=t<400*n;
                    worst=Math.Min(worst,noA && noB?1:noA || noB?0:(ab-sa*sb/n)/Math.Sqrt(s*t));
                }
                best=Math.Max(best,worst);
                if(best>=.97)return best;
            }
            return best;
        }
        // The whole place first: that is where it mostly is.
        static readonly double[] nudge={0,-.5,.5,-1,1};
    }
}
