using System;
using System.Collections.Generic;
using System.Drawing;

namespace EveOS {
    // The ship glyph and the incoming targeting bracket are independent.
    // Only shapes backed by our recorded NPC panels are eligible.
    internal enum NpcIcon { Unknown, SmallTriangle }
    internal enum IncomingAggression { Unknown, NoneObserved, Locked, Aggressing }

    internal sealed class OverviewContact {
        internal int Row;
        internal NpcIcon Icon;
        internal IncomingAggression Bracket;
        internal int? Distance,Velocity,Radial;
        internal bool Selected;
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
                if(icon!=NpcIcon.Unknown){
                    c.TypeMark=ReadType(b,y);
                    c.Distance=CombatNumbers.OverviewDistance(b,y,compact);
                    c.Velocity=CombatNumbers.OverviewSpeed(b,y,compact,false);
                    c.Radial=CombatNumbers.OverviewSpeed(b,y,compact,true);
                }
                rows.Add(c);
            }
            return rows.ToArray();
        }
    }
}
