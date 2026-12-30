using System;
using System.Drawing;
using System.Linq;
using System.Collections.Generic;

namespace EveOS {
    // One locked target above Overview. Distances are printed, not estimated.
    sealed class TargetCard {
        internal int Slot;
        // Portrait centre, the only place a maneuver gesture may click.
        internal Point Portrait;
        // Null means unknown. Covered means something hides the card itself.
        internal bool? Active;
        internal int? Distance;
        // The card itself shows no distance that can be read. This one is from the
        // row of the same ship, or on a quick picture of the cards there is none.
        internal bool Lent {get;set;}
        // Lent while this is the only card and that the only enemy.
        internal bool Sole {get;set;}
        internal bool Covered;
        // The three lines under the portrait, see CardName. The distance may be one of
        // them: the name is above it, NameLines tells how many. 0 without a distance.
        internal double[][] Name;
        internal int NameLines;
    }

    // Cards fill fixed places from the right, so a new one appears on the left.
    // Read only the lower rim and the last text line: the health ring changes
    // with damage and the portrait with the ship. No input capability.
    static partial class HugePanelReader {
        internal static readonly Rectangle PanelArea=new Rectangle(1376,0,544,610);
        internal static readonly Rectangle CardArea=new Rectangle(940,0,580,140);
        const int CardRight=1469,CardY=38,CardPitch=88,CardSlots=6;
        const int CardRim=34;
        // Rim contrast over black is 46 for the active card and 19 for others.
        const int RimActive=36,RimInactive=27,RimSeen=9;

        // The arc below the portrait carries no health and avoids both the
        // centre mark and the hostile icon.
        static readonly double[] rimAngles=Enumerable.Range(0,9).Select(i=>62.0+2*i)
            .Concat(Enumerable.Range(0,9).Select(i=>102.0+2*i)).ToArray();
        static int Polar(Raster b,int cx,double r,double degrees){
            double a=degrees*Math.PI/180;
            int x=cx+(int)Math.Round(r*Math.Cos(a)),y=CardY+(int)Math.Round(r*Math.Sin(a));
            return x<0 || y<0 || x>=b.w || y>=b.h?0:b.G(x,y);
        }
        // Median contrast of the rim against both sides, null when it is broken.
        static int? RimContrast(Raster b,int cx){
            var ink=new List<int>();
            foreach(double a in rimAngles){
                int rim=Math.Max(Polar(b,cx,CardRim-1,a),Math.Max(Polar(b,cx,CardRim,a),Polar(b,cx,CardRim+1,a)));
                int inside=Math.Max(Polar(b,cx,26,a),Polar(b,cx,28,a));
                // A rotating corner of the active card may pass just outside.
                ink.Add(rim-inside);
            }
            if(ink.Count(v=>v>=RimSeen)*4<ink.Count*3)return null;
            ink.Sort();
            return ink[ink.Count/2];
        }
        // A tooltip hides the rim first. Ticks of any health ring above the
        // portrait still prove that a card is there.
        static bool RingSeen(Raster b,int cx){
            int seen=0,all=0;
            for(double a=-150;a<=-30;a+=4){
                all++;
                foreach(int ring in new[]{23,27,31}){
                    int ink=Math.Max(Polar(b,cx,ring,a),Polar(b,cx,ring-1,a));
                    if(ink-Math.Min(Polar(b,cx,ring+2,a),Polar(b,cx,ring-2,a))>=30){seen++;break;}
                }
            }
            return seen*4>=all*3;
        }
        static int? CardDistance(Raster b,int cx){int row;return CardDistance(b,cx,out row);}
        static int? CardDistance(Raster b,int cx,out int row){
            row=0;
            // The name takes one to three lines and the distance stands below it.
            // Anything may stand near it, a range of the tactical grid for one.
            // A line that is no distance says nothing about the others. Two
            // lines with different distances are a contradiction.
            int? found=null;
            foreach(int line in new[]{131,116,102}){
                // Neighbouring digits touch at a low threshold. Above 80 the
                // slashed zero erodes into an eight, so stop there. Require
                // agreement and never pick between two numbers.
                int? agreed=null;
                int votes=0;
                foreach(int threshold in new[]{50,55,60,65,70,75,80}){
                    int? value=CardNumber(Split(b,cx-43,line-7,86,15,0,threshold),line);
                    if(!value.HasValue)continue;
                    if(agreed.HasValue && agreed!=value)return null;
                    agreed=value;votes++;
                }
                if(votes<2)continue;
                if(found.HasValue && found!=agreed)return null;
                found=agreed;row=line;
            }
            return found;
        }
        // The font has one digit pitch, so a lost digit leaves a visible gap.
        static int? CardNumber(List<Glyph> ink,int row){
            if(ink.Count<2)return null;
            var unit=ink.Last();
            bool km=Km(unit,panelKm);
            if(!km && !(unit.w>=8 && unit.w<=11 && unit.h>=6 && unit.h<=8 && unit.Similarity(labels.Value.metre)>=.8))return null;
            string text="";
            bool comma=false;
            int right=unit.x;
            for(int i=ink.Count-2;i>=0;i--){
                var g=ink[i];
                if(g.w<=3 && g.h<=4 && g.y>=row+1){
                    if(km || comma || text.Length!=3)return null;
                    comma=true;continue;
                }
                char digit=Digit(g,true,labels.Value.overviewZero);
                int gap=right-g.x-g.w;
                if(digit=='?' || gap<(text==""?4:1) || gap>(text==""?8:text.Length==3?6:4))return null;
                text=digit+text;right=g.x;
            }
            if(text.Length==0 || text[0]=='0' || text.Length>(km?3:5) || (comma && text.Length<4))return null;
            int number=int.Parse(text);
            return km?number*1000:number;
        }
        // Every name begins on the same line, whether it takes one line or three. The
        // corners that turn around the active card end above it.
        static readonly int[] CardLines={87,102,116};
        const int CardLineWidth=86;
        static double[][] CardName(Raster b,int cx){return CardLines.Select(y=>NamePicture(b,cx-CardLineWidth/2,cx+CardLineWidth/2,y,0,CardLineWidth)).ToArray();}
        // Whether two pictures show the card of the same name. Names of one kind begin
        // alike, so each of its lines counts. One without letters is no proof.
        internal static bool SameCard(double[][] a,double[][] b,int lines){
            Func<double[],bool> written=n=>n.Max()>=CardInk;
            return a!=null && b!=null && Enumerable.Range(0,Math.Max(1,lines)).All(i=>written(a[i]) && written(b[i]) && NameAlike(a[i],b[i])>=SameName);
        }
        internal const double SameName=.8;
        const int CardInk=110;
        // Whether the only row that is or might be an enemy is there and selected, else
        // why not. A table that cannot be read is not one row.
        internal static string Alone(Bitmap panel){
            int? km,dx;
            HugeOverview.Header layout;
            var rows=Rows(panel,out km,out dx,MotionReaderVersion,out layout)??PilotContacts(panel,null,out layout);
            return rows==null?"overview_unread":rows.Length==1 && !layout.More && rows[0].Selected && (rows[0].Hostile || rows[0].Icon!=NpcIcon.Unknown)?null:"not_alone";
        }
        // full is the 1920x1008 client. Null means the area cannot be read.
        internal static TargetCard[] ReadCards(Bitmap full){
            if(full.Width!=1920 || full.Height!=1008)return null;
            using(var part=full.Clone(CardArea,System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                return ReadCardArea(part);
        }
        internal static TargetCard[] ReadCardArea(Bitmap part){
            var b=new Raster(part);
            var rims=Enumerable.Range(0,CardSlots).Select(s=>RimContrast(b,CardRight-CardArea.X-s*CardPitch)).ToArray();
            int count=1+Array.FindLastIndex(Enumerable.Range(0,CardSlots).ToArray(),
                // A line of the tactical grid can follow the lower arc. A card
                // also shows its health ring or prints a distance.
                s=>RingSeen(b,CardRight-CardArea.X-s*CardPitch) ||
                    rims[s].HasValue && CardDistance(b,CardRight-CardArea.X-s*CardPitch).HasValue);
            var cards=new TargetCard[count];
            for(int s=0;s<count;s++){
                int cx=CardRight-s*CardPitch;
                var c=cards[s]=new TargetCard{Slot=s,Portrait=new Point(cx,CardY),Covered=!rims[s].HasValue};
                if(c.Covered)continue;
                c.Active=rims[s]>=RimActive?true:rims[s]<=RimInactive?(bool?)false:null;
                int row;
                c.Distance=CardDistance(b,cx-CardArea.X,out row);
                c.NameLines=CardLines.Count(y=>y<row);
                c.Name=CardName(b,cx-CardArea.X);
            }
            // Exactly one card is active in the client. Anything else is unknown.
            if(cards.Count(c=>c.Active==true)!=1)foreach(var c in cards)c.Active=null;
            return cards;
        }
#if ASYNC_COMBAT_TESTS
        internal static string CardGlyphs(Bitmap part,int slot,int row){
            var b=new Raster(part);
            return String.Join(" ",Split(b,CardRight-CardArea.X-slot*CardPitch-43,row-7,86,15,0,60)
                .Select(g=>g.x+","+g.y+" "+g.w+"x"+g.h+Digit(g,true)+(Km(g,panelKm)?"K":"")));
        }
        internal static string CardVotes(Bitmap part,int slot,int row){
            var b=new Raster(part);int cx=CardRight-CardArea.X-slot*CardPitch;
            return String.Join(" ",new[]{50,55,60,65,70,75,80}.Select(t=>{
                var ink=Split(b,cx-43,row-7,86,15,0,t);
                return t+":"+(CardNumber(ink,row)??-1)+" m"+(ink.Count==0?0:ink.Last().Similarity(labels.Value.metre)).ToString("0.00")+"["+String.Join(",",ink.Select(g=>g.x+"w"+g.w+"h"+g.h+Digit(g,true,labels.Value.overviewZero)))+"]";}));
        }
        internal static string CardRims(Bitmap part){
            var b=new Raster(part);
            return String.Join(" ",Enumerable.Range(0,CardSlots).Select(s=>(RimContrast(b,CardRight-CardArea.X-s*CardPitch)??-1).ToString()));
        }
#endif
    }
}
