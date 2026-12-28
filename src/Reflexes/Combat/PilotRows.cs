using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Header=EveOS.HugeOverview.Header;

namespace EveOS {
    // Whose side a pilot is on, by what the client paints the row with. The
    // colours are the client's own. Any other colour, or none, is Unknown.
    internal enum PilotSide {Unknown,Enemy,Ally,Neutral}
    internal sealed class PilotRow {
        internal PilotSide Side;
        // Hostile only for Enemy. Velocity and Radial only when whole.
        internal OverviewContact Contact;
        // A number longer than its column loses its end. What is left of it still
        // tells that the speed is not below this.
        internal int? SpeedAtLeast;
        // By the sign of Radial, null when nothing was read there.
        internal bool? Closer;
        // The picture of the name. It is never read, only compared.
        internal double[] Name;
    }
    // The table of pilots, #135: the one with the heading Militia. Rows takes the
    // columns of the known tabs as one piece and refuses it. Here every heading
    // is found on its own, and a column ends where the next one begins, so their
    // order and their widths may change. No input capability.
    static partial class HugePanelReader {
        // Left and right end of a word in the reference headings.
        static readonly int[] distanceWord={34,80},nameWord={102,132},speedWord={329,365},radialWord={376,404},transversalWord={433,468};
        // "Militia" is not among the references: its ink, summed up by columns.
        static readonly double[] militiaWord={308,521,265,211,253,518,404,218,444,210,528,352,327,403,16,222,514,288,113,225,439,113,189,343,309,355,494,205};
        const double WordSame=.90;
        // From the last digit of a column to the heading of the next one.
        const int ColumnGap=14;
        sealed class Span {internal int Left,Right;}

        static double Word(Raster b,int[] word,int left,int row){
            var view=b.View();
            return left<0 || left+word[1]-word[0]>=b.w?0:refs.Max(h=>h.MatchArea(view,left-word[0],row,word[0],word[1]));
        }
        static bool Militia(Raster b,int left,int row){
            int n=militiaWord.Length;
            if(left+n>b.w)return false;
            var ink=Enumerable.Range(left,n).Select(x=>(double)Enumerable.Range(row-25,12).Sum(y=>Math.Max(0,b.G(x,y)-20))).ToArray();
            double a=ink.Average(),m=militiaWord.Average(),aa=0,mm=0,am=0;
            for(int i=0;i<n;i++){double u=ink[i]-a,v=militiaWord[i]-m;aa+=u*u;mm+=v*v;am+=u*v;}
            return aa*mm>1 && am/Math.Sqrt(aa*mm)>=.95;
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
        // Null when this is no table of pilots, or a heading is hidden.
        internal static PilotRow[] PilotRows(Bitmap panel,out Header layout){
            layout=null;
            if(!Ready || panel.Width!=544 || panel.Height!=610)return null;
            var b=new Raster(panel);
            int first=0;
            double best=WordSame;
            // Distance keeps its place, like the icons beside it.
            for(int y=34;y<=b.h-9;y++){
                double same=Word(b,distanceWord,distanceWord[0],y);
                if(same>=best){best=same;first=y;}
            }
            if(first<178)return null;
            var words=Words(b,first);
            Func<Func<int,bool>,int> find=same=>words.FindIndex(w=>w.Left>90 && Enumerable.Range(-2,5).Any(i=>same(w.Left+i)));
            int militia=find(x=>Militia(b,x,first)),name=find(x=>Word(b,nameWord,x,first)>=WordSame);
            Func<int[],Span> column=word=>{
                int i=find(x=>Word(b,word,x,first)>=WordSame);
                // The last column has nothing to tell its end by.
                return i<0 || i+1>=words.Count?null:new Span{Left=words[i].Left,Right=words[i+1].Left-ColumnGap};
            };
            Span speed=column(speedWord),radial=column(radialWord),transversal=column(transversalWord);
            if(militia<0 || speed==null || radial==null || name<0 || name+1>=words.Count)return null;
            layout=refs[0].At(first,best);
            var rows=new List<PilotRow>();
            for(int index=0,y=first;y+9<b.h;index++,y=first+(int)(index*RowPitch)){
                var fill=RowFill(b,y);
                // Nothing where the distance stands, or a row that is fading out.
                if(!Enumerable.Range(40,50).Any(x=>Enumerable.Range(y-4,9).Any(j=>b.G(x,j)-fill.G>=70)))continue;
                var side=Side(fill);
                int? distance=Even(b,GridLeft,95,y,fill.G)?GridDistance(b,first,y)??DrawnDistance(b,first,index)??PlainDistance(b,y,fill.G):null;
                // Text of a window over the table is no pilot.
                if(side==PilotSide.Unknown && !distance.HasValue)continue;
                var v=ReadSpeed(b,speed,y,fill.G);
                var r=ReadSpeed(b,radial,y,fill.G);
                var t=transversal==null?new CellSpeed():ReadSpeed(b,transversal,y,fill.G);
                rows.Add(new PilotRow{Side=side,SpeedAtLeast=v.AtLeast,Closer=r.Any?r.Minus:(bool?)null,Name=NamePicture(b,words[name].Left,words[name+1].Left-6,y,fill.G),
                    Contact=new OverviewContact{Row=y,Hostile=side==PilotSide.Enemy,PlayerOutline=true,Distance=distance,Velocity=v.Value,Radial=r.Value,Transversal=t.Value,
                        // The highlight of the chosen row makes the red one lighter.
                        Selected=side==PilotSide.Enemy?fill.G>=13:side==PilotSide.Unknown && fill.B-fill.R>12 && fill.G-fill.R>8,
                        Bracket=IncomingAggression.Unknown,TypeMark=new byte[0],Immobile=v.Any || r.Any?false:(bool?)null}});
            }
            return rows.ToArray();
        }
        // For whoever asks for enemies only. A pilot whose side is not told may be
        // one, so without a red row the list is unread and not empty.
        static OverviewContact[] PilotContacts(Bitmap panel,out Header layout){
            var rows=PilotRows(panel,out layout);
            return rows==null || rows.All(r=>r.Side!=PilotSide.Enemy) && rows.Any(r=>r.Side==PilotSide.Unknown)?null:rows.Select(r=>r.Contact).ToArray();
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
        // Seen so far: red 102,6,5 and 109,20,22 when chosen, blue 31,69,132, grey
        // 95,97,96. Orange, which the client uses for others, is none of them.
        internal static PilotSide Side(Color c){
            int most=Math.Max(c.R,Math.Max(c.G,c.B)),least=Math.Min(c.R,Math.Min(c.G,c.B));
            if(c.R>=60 && c.R>=4*Math.Max(c.G,c.B))return PilotSide.Enemy;
            if(c.B>=90 && c.B-c.G>=40 && c.G-c.R>=20)return PilotSide.Ally;
            return least>=70 && most-least<=12?PilotSide.Neutral:PilotSide.Unknown;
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
        static double[] NamePicture(Raster b,int left,int right,int row,int fill){
            int width=Math.Min(NameWidth,Math.Max(NameParts,right-left));
            var ink=new double[width*NameHeight];
            for(int i=0;i<ink.Length;i++)ink[i]=Math.Max(0,b.G(left+i%width,row-NameHeight/2+i/width)-fill);
            return ink;
        }
        // The least alike of four parts, so that a common beginning does not carry
        // a different end. A short name leaves the same parts empty.
        internal static double NameAlike(double[] a,double[] b){
            if(a==null || b==null || a.Length!=b.Length)return 0;
            int width=a.Length/NameHeight;
            double worst=1;
            for(int part=0;part<NameParts;part++){
                double sa=0,sb=0,aa=0,bb=0,ab=0;
                int n=0;
                for(int i=0;i<a.Length;i++){
                    if(i%width*NameParts/width!=part)continue;
                    n++;sa+=a[i];sb+=b[i];aa+=a[i]*a[i];bb+=b[i]*b[i];ab+=a[i]*b[i];
                }
                double u=aa-sa*sa/n,v=bb-sb*sb/n;
                bool noA=u<400*n,noB=v<400*n;
                worst=Math.Min(worst,noA && noB?1:noA || noB?0:(ab-sa*sb/n)/Math.Sqrt(u*v));
            }
            return worst;
        }
    }
}
