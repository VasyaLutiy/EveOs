using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;

namespace EveOS {
    // The ship glyph and the incoming targeting bracket are independent.
    // Only shapes backed by our recorded NPC panels are eligible.
    internal enum NpcIcon { Unknown, SmallTriangle }
    internal enum IncomingAggression { Unknown, NoneObserved, Locked, Aggressing }

    internal sealed class OverviewContact {
        internal int Row;
        internal NpcIcon Icon;
        internal IncomingAggression Bracket;
        internal int? Distance,Velocity,Radial,Transversal;
        internal bool Selected,PlayerOutline;
        // A red icon, a ship of any size or a structure, or red corners around
        // any other. Icon names a shape, only the one older consumers rely on.
        internal bool Hostile;
        // True when the client prints a dash in place of both speeds, as it does
        // for what cannot move. Null when neither column was read.
        internal bool? Immobile;
        // Its name stands under "Keeping at Range" or "Orbiting". Only read for them.
        internal bool? InCaption;
        // On this tab the row names a pilot and the caption the ship. What does not
        // agree there proves nothing: the pilot may have given the ship any name.
        internal bool ShipName;
        internal byte[] TypeMark;
    }

    internal static class OverviewSensor {
        const int IconX=1398;
        // The intersection of the calibrated Type columns excludes Name and Size.
        // Compare glyph silhouettes, never OCR text or a whitelist. A matching
        // visible prefix is only supporting evidence, not a unique ship ID.
        internal static byte[] ReadType(Bitmap b,int row){
            const int width=58,height=13;
            var ink=new byte[width*height];
            int peak=0;
            for(int i=0;i<height;i++){
                int bg=255;
                int start=i*width;
                for(int j=0;j<width;j++){
                    byte g=b.GetPixel(1565+j,row-6+i).G;
                    ink[start+j]=g;
                    bg=Math.Min(bg,(int)g);
                }
                // Remove row highlight and the local panel background.
                for(int j=start;j<start+width;j++){
                    ink[j]-=(byte)bg;
                    peak=Math.Max(peak,(int)ink[j]);
                }
            }
            if(peak<60)return new byte[0];
            int count=0;
            for(int i=0;i<ink.Length;i++){
                ink[i]=(byte)(ink[i]*2>=peak?1:0);
                count+=ink[i];
            }
            return count>=20?ink:new byte[0];
        }
        internal static bool SameType(byte[] a,byte[] b){
            // Null pairs are pre-extracted numeric observations without pixels.
            // A measured but unreadable Type is an empty mark and cannot match.
            if(a==null || b==null)return a==b;
            if(a.Length==0 || a.Length!=b.Length)return false;
            int total=0,changed=0;
            for(int i=0;i<a.Length;i++){
                total+=a[i]+b[i];
                changed+=a[i]^b[i];
            }
            // The same glyphs on the two differently highlighted fixture rows
            // score 0.846 Dice after antialiasing. Leave a small margin.
            return changed*100<=total*18;
        }
        static bool Red(Color c){
            return c.R>=45 && c.R-c.G>=34 && c.R-c.B>=34;
        }
        // What the row is painted with, between the icon and the distance.
        static Color Fill(Bitmap b,int row){
            var near=Enumerable.Range(-5,11).SelectMany(y=>new[]{11,12,13}.Select(x=>b.GetPixel(IconX+x,row+y))).ToArray();
            Func<Func<Color,int>,int> middle=channel=>near.Select(channel).OrderBy(v=>v).ElementAt(near.Length/2);
            return Color.FromArgb(middle(c=>c.R),middle(c=>c.G),middle(c=>c.B));
        }
        // Red corners cannot be told from such a row.
        internal static bool Flagged(Bitmap b,int row){return Red(Fill(b,row));}
        // Hostile by colour and place, not by shape. The corners drawn around
        // somebody who aims at us start outside this square, and a standing tag
        // covers only its lower right, so both halves have to be red. On eight
        // recordings no other icon had one red pixel here, while a red one that
        // was fading out still had four and three. The client paints the whole
        // row of a flagged player orange, so the icon has to be redder than it.
        internal static bool RedIcon(Bitmap b,int row){
            int left=0,right=0,all=0;
            var fill=Fill(b,row);
            int tint=Math.Max(0,fill.R-fill.G);
            for(int y=-5;y<=5;y++)for(int x=-5;x<=5;x++){
                var c=b.GetPixel(IconX+x,row+y);
                if(!Red(c) || c.R-c.G-tint<34)continue;
                all++;
                if(x<0)left++;
                else if(x>0)right++;
            }
            return left>=3 && right>=3 && all>=8;
        }
        // The filled NPC triangle widens downwards over a few scan lines.
        // Empty player outlines, crosses, solid squares and targeting corners
        // must not satisfy the centre test. Never infer class from a label.
        internal static NpcIcon Shape(Bitmap b,int row){
            int top=0,bottom=0,widest=0,first=0;
            for(int y=-5;y<=5;y++){
                int n=0,gaps=0;
                bool centre=false;
                for(int x=-4;x<=4;x++){
                    if(Math.Abs(y)>=4 && Math.Abs(x)>=3)continue;
                    if(!Red(b.GetPixel(IconX+x,row+y))){
                        if(n>0)gaps++;
                        continue;
                    }
                    if(gaps>0)return NpcIcon.Unknown;
                    if(Math.Abs(x)<=1)centre=true;
                    n++;
                }
                if(n<2)continue;
                if(!centre)return NpcIcon.Unknown;
                if(first==0){top=y;first=n;}
                else if(y!=bottom+1)return NpcIcon.Unknown;
                // One faint antialiased line may remain under the base.
                else if(n<widest-2){
                    if(y<2 || widest<6 || n>4)return NpcIcon.Unknown;
                    continue;
                }
                bottom=y;
                widest=Math.Max(widest,n);
            }
            return first>0 && top<=-1 && bottom>=0 && bottom<=3 && bottom-top>=2 &&
                bottom-top<=5 && widest>=6 && widest-first>=2?NpcIcon.SmallTriangle:NpcIcon.Unknown;
        }

        // Conservative outline evidence for the small white player triangle.
        // The icon remains Unknown to the NPC selector. Never classify by Name.
        internal static bool PlayerTriangle(Bitmap b,int y){
            for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++){
                int x=IconX+dx,top=y-4+dy;
                int background=b.GetPixel(x,top+3).G;
                Func<int,int,bool> white=(i,j)=>{
                    var p=b.GetPixel(x+i,top+j);
                    return p.G>=background+42 && Math.Abs(p.R-p.G)<24 && Math.Abs(p.G-p.B)<24;
                };
                if(!white(0,0) || !white(-2,2) || !white(2,2) || !white(-3,3) ||
                    !white(3,3) || white(0,2) || white(0,-2))continue;
                for(int h=4;h<=5;h++){
                    int ink=0;
                    for(int i=-4;i<=4;i++)if(white(i,h))ink++;
                    if(ink>=7)return true;
                }
            }
            return false;
        }

        // Four L-shaped corners are outside the silhouette. Count colour
        // evidence on BOTH arms; ignore the white overlay of our own lock.
        internal static IncomingAggression ReadBracket(Bitmap b,int row){
            int red=0,yellow=0,ink=0;
            for(int sx=-1;sx<=1;sx+=2)for(int sy=-1;sy<=1;sy+=2){
                int rh=0,rv=0,yh=0,yv=0;
                for(int i=3;i<=8;i++)for(int j=3;j<=8;j++){
                    if(i<6 && j<6)continue;
                    var c=b.GetPixel(IconX+sx*i,row+sy*j);
                    if(c.R<38 || c.R-c.B<22)continue;
                    if(c.G-c.B>=18 && c.G*2>=c.R){
                        if(j>=6)yh++;
                        if(i>=6)yv++;
                    }else if(c.R-c.G>=22){
                        if(j>=6)rh++;
                        if(i>=6)rv++;
                    }else continue;
                    ink++;
                }
                if(rh>=3 && rv>=3)red++;
                if(yh>=3 && yv>=3)yellow++;
            }
            if(red>=3 && yellow==0)return IncomingAggression.Aggressing;
            if(yellow>=3 && red==0)return IncomingAggression.Locked;
            return ink<4?IncomingAggression.NoneObserved:IncomingAggression.Unknown;
        }

        static bool HasRow(Bitmap b,int row){
            int lines=0;
            for(int y=row-6;y<=row+6;y++){
                int bg=b.GetPixel(1408,y).G;
                for(int x=1412;x<1469;x++)if(b.GetPixel(x,y).G>bg+42){
                    lines++;break;
                }
            }
            if(lines>=5)return true;
            // An unreadable distance does not mean the list ended.
            for(int y=row-4;y<=row+4;y++)
                for(int x=IconX-4;x<=IconX+4;x++){
                    var c=b.GetPixel(x,y);
                    if(c.G>=65 || Red(c))return true;
                }
            return false;
        }
        // null = unsupported layout; an empty list is a measured panel.
        internal static OverviewContact[] Read(Bitmap b){
            int first=CombatVision.TacticalLayout(b);
            if(first==0)return null;
            bool compact=first==226;
            var rows=new List<OverviewContact>();
            int blanks=0;
            for(int y=first;y+9<b.Height;y+=19){
                if(!HasRow(b,y)){
                    if(++blanks==2)break;
                    continue;
                }
                blanks=0;
                var icon=Shape(b,y);
                var c=new OverviewContact{Row=y,Icon=icon,Bracket=ReadBracket(b,y),
                    Selected=CombatVision.Highlight(b,y)};
                c.PlayerOutline=icon==NpcIcon.Unknown && PlayerTriangle(b,y);
                c.TypeMark=ReadType(b,y);
                if(icon!=NpcIcon.Unknown || c.PlayerOutline){
                    c.Distance=CombatNumbers.OverviewDistance(b,y,compact);
                    c.Velocity=CombatNumbers.OverviewSpeed(b,y,compact,false);
                    c.Radial=CombatNumbers.OverviewSpeed(b,y,compact,true);
                }
                rows.Add(c);
            }
            return rows.ToArray();
        }
    }

    // Geometry is evidence only. It never identifies the recipient of a command.
    internal static class HugeOverview {
        internal sealed class Raster {
            internal int w,h;
            internal int[] p;
            internal Raster(int width,int height,int[] pixels){w=width;h=height;p=pixels;}
            internal Raster(Bitmap b):this(b.Width,b.Height,Pixels(b)){}
            internal static int[] Pixels(Bitmap b){
                int w=b.Width,h=b.Height;
                var p=new int[w*h];
                var pixels=b.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
                try{
                    for(int j=0;j<h;j++)System.Runtime.InteropServices.Marshal.Copy(
                        IntPtr.Add(pixels.Scan0,pixels.Stride*j),p,j*w,w);
                }finally{b.UnlockBits(pixels);}
                return p;
            }
            internal int G(int x,int y){return (p[y*w+x]>>8)&255;}

        }
        internal sealed class Header {
            internal string Name;
            internal int Row,Left;
            // Where the window of this table ends, and whether it has more rows than
            // it shows (#184). Only a table that was read has them.
            internal int End;
            internal bool More;
            internal double Score;
            internal Raster Template;
            readonly List<Point> strokes=new List<Point>();
            internal Header(string root,string sample,int y,int x){
                Name=sample;Row=y;Left=x;
                using(var b=new Bitmap(Path.Combine(root,"samples",sample+"-panel.png")))Template=new Raster(b);
                if(Template.w<x+520 || Template.h<y || y<25)throw new InvalidDataException("Huge header size");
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
            // The place of a table that was found by other means.
            internal Header At(int row,double score){var h=(Header)MemberwiseClone();h.Row=row;h.Left=0;h.Score=score;return h;}
            const double Heading=.90;
            // Find the table by its separate headings. Under the cursor the
            // client draws a padlock instead of the sort arrow, lights a hovered
            // heading and hides others behind a tooltip. None of that moves a
            // column. Name, Type and Size may be hidden: no number hangs on them.
            internal Header FindColumns(Raster image){
                Header best=null;
                if(520+4>=image.w)return null;
                for(int y=34;y<=image.h-9;y++){
                    double distance=MatchArea(image,0,y,34,80);
                    if(distance<Heading)continue;
                    for(int x=-4;x<=4;x++){
                        double worst=distance;
                        foreach(int[] area in columns){
                            worst=Math.Min(worst,MatchArea(image,x,y,area[0],area[1]));
                            if(worst<Heading)break;
                        }
                        if(worst<Heading || best!=null && worst<=best.Score)continue;
                        best=(Header)MemberwiseClone();
                        best.Score=worst;best.Row=y;best.Left=x;
                    }
                }
                return best;
            }
            // Velocity, Radial, Transversal and Angular.
            static readonly int[][] columns={new[]{320,368},new[]{372,422},new[]{426,520}};
            internal bool TypeSeen(Raster image){return MatchArea(image,Left,Row,184,298)>=Heading;}
        }
        // The fallback for a table that Locate or AlignedColumns refuses.
        internal static Header LocateColumns(Header[] refs,Raster p){
            return refs.Select(h=>h.FindColumns(p)).Where(h=>h!=null).OrderByDescending(h=>h.Score).FirstOrDefault();
        }
        internal static Header[] Load(string root){
            return new[]{new Header(root,"U6",77,0),new Header(root,"U2",218,0),
                new Header(root,"G",229,0),new Header(root,"P00",229,0)};
        }
        internal static Header Locate(Header[] refs,Raster p){
            var hit=refs.Select(h=>h.Find(p)).OrderByDescending(h=>h.Score).First();
            return hit.Score>=.85?hit:null;
        }
        // A narrower Name column moves the trailing headings, not the panel.
        // Keep the icon, distance and Selected Item anchored at their original X.
        // Never shift a numeric cell on the strength of the whole heading alone.
        internal static bool AlignedColumns(Header[] refs,Raster b,Header hit){
            int dx=hit.Left,y=hit.Row;
            if(Math.Abs(dx)>4)return false;
            var h=refs.Single(r=>r.Name==hit.Name);
            // Exclude the sort arrow to the right of Distance.
            return h.MatchArea(b,0,y,34,80)>=.90 && h.MatchArea(b,0,y,98,146)>=.90 &&
                h.MatchArea(b,dx,y,184,298)>=.90 && h.MatchArea(b,dx,y,320,368)>=.90 &&
                h.MatchArea(b,dx,y,372,422)>=.90 && h.MatchArea(b,dx,y,426,520)>=.90;
        }
    }
}
