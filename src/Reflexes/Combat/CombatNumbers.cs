using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;

namespace EveOS {
    // Runtime data is located relative to bin, independently of the caller's working directory.
    static class CombatAssets {
        static readonly string Root=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","assets","combat"));
        static string Required(string folder,string name){
            string path=Path.Combine(Root,folder,name);
            if(!File.Exists(path))throw new InvalidDataException("combat_asset_missing: "+folder+"/"+name);
            return path;
        }
        internal static string[] NpcRows(){
            return File.ReadAllLines(Required("templates","npcs.csv"));
        }
        internal static string[][] Labels(){
            var lines=File.ReadAllLines(Required("digits","labels.csv"));
            if(lines.Length!=15)throw new InvalidDataException("combat_labels_count");
            var rows=lines.Select(line=>line.Split(',')).ToArray();
            var names=new HashSet<string>();
            foreach(var row in rows){
                int number;
                if(row.Length!=5 || !System.Text.RegularExpressions.Regex.IsMatch(row[0],@"^[0-9]+\.jpg$") ||
                   !names.Add(row[0]) || row.Skip(1).Any(v=>!int.TryParse(v,out number)))
                    throw new InvalidDataException("combat_labels_invalid");
            }
            return rows;
        }
        internal static Bitmap Image(string folder,string name){
            string path=Required(folder,name);
            try{return new Bitmap(path);}
            catch(ArgumentException e){throw new InvalidDataException("combat_asset_invalid: "+folder+"/"+name,e);}
        }
    }

    // Overview.cs: fixed right-aligned slots, normalized digit templates.
    // Motion.cs: background subtraction and separate sign geometry.
    static class CombatNumbers {
        static readonly int[] Slots={42,36,29,20};
        static readonly int[] CompactSlots={43,36,30,21};
        static readonly Lazy<List<double[]>[]> Bank=new Lazy<List<double[]>[]>(Build);
        static readonly Lazy<List<double[]>[]> HalfRowBank=new Lazy<List<double[]>[]>(()=>
            Bank.Value.Select(group=>group.Select(HalfRow).ToList()).ToArray());
        // The same glyph can straddle two pixel rows in the compact Overview.
        // Interpolate vertically, then restore the zero mean and unit norm used by Patch.
        static double[] HalfRow(double[] source){
            var a=new double[source.Length];
            for(int i=0;i<a.Length;i++)a[i]=(source[i]+source[i<5?i:i-5])*.5;
            double mean=a.Average(),sum=0;
            for(int i=0;i<a.Length;i++){a[i]-=mean;sum+=a[i]*a[i];}
            double norm=Math.Sqrt(Math.Max(1e-12,sum));
            for(int i=0;i<a.Length;i++)a[i]/=norm;
            return a;
        }
        internal static void Warm(){
            if(Bank.Value.Any(g=>g.Count==0))throw new InvalidDataException("digit_bank");
            GC.KeepAlive(Units.Value);
            GC.KeepAlive(CompactMetres.Value);
            GC.KeepAlive(HudUnits.Value);
        }
        static double[] Patch(Func<int,int,int> pixel,int x,int y){
            var a=new double[65]; double sum=0,sq=0;
            for(int k=0;k<a.Length;k++){
                double v=pixel(x+k%5,y+k/5-6);
                a[k]=v;sum+=v;sq+=v*v;
            }
            var norm=Math.Sqrt(Math.Max(1,sq-sum*sum/a.Length));
            for(int k=0;k<a.Length;k++)a[k]=(a[k]-sum/a.Length)/norm;
            return a;
        }
        static List<double[]>[] Build(){
            var bank=Enumerable.Range(0,10).Select(i=>new List<double[]>()).ToArray();
            foreach(var parts in CombatAssets.Labels()){
                using(var b=CombatAssets.Image("digits",parts[0])){
                    int dx=b.Width==740?220:b.Width==510?-5:0;
                    int dy=b.Width==740?327:b.Width==515?40:37;
                    for(int row=0;row<2;row++){
                        int d=int.Parse(parts[1+row*2]);
                        int v=Math.Abs(int.Parse(parts[2+row*2]));
                        Func<int,int,int> pix=(x,y)=>b.GetPixel(x+dx,y+dy+row*19).G;
                        Train(bank,pix,d>=10000?new[]{66,60}:new[]{71,64,58,49},d>=10000?d/1000:d);
                        Train(bank,pix,new[]{415,409,402,393},v);
                    }
                }
            }
            return bank;
        }
        static void Train(List<double[]>[] bank,Func<int,int,int> pixel,int[] slots,int value){
            int n=0;
            do {bank[value%10].Add(Patch(pixel,slots[n++],0));value/=10;}while(value!=0);
        }
        static void ScoreDigits(Func<int,int,int> pixel,int x,List<double[]>[] bank,double[] scores){
            for(int shift=-2;shift<=2;shift++){
                var a=Patch(pixel,x,shift);
                for(int i=0;i<10;i++)foreach(var g in bank[i]){
                    double s=0;
                    for(int k=0;k<a.Length;k++)s+=a[k]*g[k];
                    if(s>scores[i])scores[i]=s;
                }
            }
        }
        enum Recheck { None, CompactKm, CompactRadialUnits }
        static int Digit(Func<int,int,int> pixel,int x,Recheck check=Recheck.None){
            var scores=new double[10];
            ScoreDigits(pixel,x,Bank.Value,scores);
            int digit=Array.IndexOf(scores,scores.Max());
            if(scores[digit]<.72)return -1;
            double runner=0;
            for(int i=0;i<10;i++)if(i!=digit)runner=Math.Max(runner,scores[i]);
            if(scores[digit]-runner>=.025)return digit;
            if(check==Recheck.None)return -1;
            // In the units slot of compact radial speeds the top two can swap
            // (6 vs 8). Only resolve an original tie with strong new evidence.
            if(check==Recheck.CompactRadialUnits){
                var refined=(double[])scores.Clone();
                ScoreDigits(pixel,x,HalfRowBank.Value,refined);
                int best=Array.IndexOf(refined,refined.Max());
                if(scores[digit]-scores[best]>=.025 || refined[best]<.97)return -1;
                for(int i=0;i<10;i++)if(i!=best && refined[best]-refined[i]<.04)return -1;
                return best;
            }
            // Compact distance requires confirmation of the original winner.
            ScoreDigits(pixel,x,HalfRowBank.Value,scores);
            if(scores[digit]<.95)return -1;
            for(int i=0;i<10;i++)if(i!=digit && scores[digit]-scores[i]<.025)return -1;
            return digit;
        }
        // Selected Item is left-aligned. Verify the suffix independently of the
        // digit bank. The reference contains both "16 km" and "5,348 m".
        static readonly Lazy<double[][]> Units=new Lazy<double[][]>(()=>{
            using(var b=CombatAssets.Image("templates","upholder-clear.png")){
                Func<int,int,int> p=(x,y)=>b.GetPixel(x-1920+b.Width,y).G;
                return new[]{UnitPatch(p,1615,67,15),UnitPatch(p,1455,230,10)};
            }
        });
        static double[] UnitPatch(Func<int,int,int> p,int x,int y,int width){
            var values=new double[width*11];
            double sum=0,sq=0;
            for(int i=0;i<values.Length;i++){
                double v=p(x+i%width,y+i/width-5);
                values[i]=v;sum+=v;sq+=v*v;
            }
            double norm=Math.Sqrt(Math.Max(1,sq-sum*sum/values.Length));
            for(int i=0;i<values.Length;i++)values[i]=(values[i]-sum/values.Length)/norm;
            return values;
        }
        static readonly Lazy<double[]> CompactMetres=new Lazy<double[]>(()=>{
            using(var b=CombatAssets.Image("templates","compact-metres.png"))
                return UnitPatch((x,y)=>b.GetPixel(x,y).G,0,5,10);
        });
        static bool Unit(Func<int,int,int> p,int x,bool km,bool compactMetres=false){
            var sample=compactMetres?CompactMetres.Value:Units.Value[km?0:1];
            for(int dx=-1;dx<=1;dx++)for(int dy=-1;dy<=1;dy++){
                var a=UnitPatch(p,x+dx,dy,km?15:10);
                double score=0;
                for(int i=0;i<a.Length;i++)score+=a[i]*sample[i];
                if(score>.85)return true;
            }
            return false;
        }
        // Read the numeric field independently of the name OCR, maneuver and
        // requested distance. The references contribute only the "km" glyphs.
        static readonly Lazy<double[][]> HudUnits=new Lazy<double[][]>(()=>{
            using(var a=CombatAssets.Image("templates","range-15.jpg"))
            using(var b=CombatAssets.Image("templates","range-30.jpg"))
                return new[]{Units.Value[0],UnitPatch((x,y)=>a.GetPixel(x,y).G,137,60,15),
                    UnitPatch((x,y)=>b.GetPixel(x,y).G,142,46,15)};
        });
        static int HudDigit(Func<int,int,int> p,int x){
            var scores=new double[10];
            // Right alignment can shift a glyph by a fraction of a pixel.
            // Compare all ten classes across the same possible alignments.
            for(int i=x-1;i<=x+1;i++){
                ScoreDigits(p,i,Bank.Value,scores);
                ScoreDigits(p,i,HalfRowBank.Value,scores);
            }
            int best=Array.IndexOf(scores,scores.Max());
            if(scores[best]<.94)return -1;
            for(int i=0;i<10;i++)if(i!=best && scores[best]-scores[i]<.025)return -1;
            return best;
        }
        static bool FieldSeparated(Func<int,int,int> p,int unit,int row){
            // Reject an extra digit, joined fields or an incomplete token.
            for(int j=row-5;j<=row+5;j++){
                for(int i=unit-23;i<unit-19;i++)if(p(i,j)>=70)return false;
                for(int i=unit-5;i<unit-1;i++)if(p(i,j)>=70)return false;
                for(int i=unit+15;i<unit+19;i++)if(p(i,j)>=70)return false;
            }
            return true;
        }
        // Native 290x75 movement crop. Anchor on a single complete unit on
        // the target line, then read the two right-aligned digits to its left.
        internal static int HudKilometers(int[] pixels,int lineY,int nameEnd,out Point number){
            number=Point.Empty;
            if(pixels==null || pixels.Length!=290*75)return 0;
            Func<int,int,int> green=(i,j)=>(pixels[j*290+i]>>8)&255;
            double best=0;
            int unit=0,row=0;
            int left=Math.Max(134,nameEnd+24),right=nameEnd==0?229:Math.Min(229,nameEnd+47);
            for(int y=Math.Max(35,lineY+2);y<=Math.Min(66,lineY+8);y++)
            for(int x=left;x<=right;x++){
                var patch=UnitPatch(green,x,y,15);
                foreach(var reference in HudUnits.Value){
                    double score=0;
                    for(int i=0;i<patch.Length;i++)score+=patch[i]*reference[i];
                    if(score<.85 || !FieldSeparated(green,x,y))continue;
                    if(unit!=0 && Math.Abs(x-unit)>2)return 0;
                    if(score>best){best=score;unit=x;row=y;}
                }
            }
            if(unit==0)return 0;
            int start=unit-19;
            Func<int,int,int> pixel=(i,j)=>green(i,row+j);
            int tens=HudDigit(pixel,start+1),ones=HudDigit(pixel,start+7);
            if(tens<=0 || ones<0)return 0;
            number=new Point(start,row-6);
            return (10*tens+ones)*1000;
        }
        // A cropped "16 km" may be returned as "16 m" or "6 km" by OCR.
        // Check the original spacing, digit count and the tall stem of k.
        internal static bool FitsDistance(Bitmap b,int x,int row,int meters){
            if(meters<=0)return false;
            bool km=meters>=10000;
            int value=km?meters/1000:meters;
            int count=value.ToString().Length;
            int suffix=count==4?34:count==3?26:count==2?19:13;
            Func<int,int,bool> occupied=(start,width)=>{
                for(int j=-4;j<=4;j++)for(int i=start;i<start+width;i++)
                    if(b.GetPixel(x+i,row+j).G>=70)return true;
                return false;
            };
            int[] digits=count==4?new[]{1,10,16,23}:new[]{1,7,14};
            for(int i=0;i<count;i++)if(!occupied(digits[i],5))return false;
            if(!occupied(suffix,4) || occupied(suffix+(km?17:11),8))return false;
            if(!km)return true;
            for(int j=-4;j<=-3;j++)for(int i=suffix-1;i<suffix+3;i++)
                if(b.GetPixel(x+i,row+j).G>=70)return true;
            return false;
        }
        internal static int Selected(Bitmap b,int x,int row){
            var pixels=new byte[64*17];
            for(int j=-8;j<=8;j++)for(int i=0;i<64;i++)pixels[(j+8)*64+i]=b.GetPixel(x+i,row+j).G;
            Func<int,int,int> pix=(i,j)=>pixels[(j+8)*64+i];
            Func<int,int,bool> ink=(start,end)=>{
                for(int i=start;i<end;i++)for(int j=-5;j<=5;j++)if(pix(i,j)>75)return true;
                return false;
            };
            int[] slots;
            bool km=true;
            if(!ink(13,19) && !ink(34,64) && Unit(pix,19,true))slots=new[]{1,7};
            else if(ink(14,19) && !ink(20,25) && !ink(40,64) && Unit(pix,25,true))slots=new[]{1,7,14};
            else if(ink(7,10) && !ink(29,34) && !ink(44,64) && Unit(pix,34,false)){
                // Require the thousands separator below the digit midline.
                for(int i=7;i<10;i++)for(int j=-5;j<=0;j++)if(pix(i,j)>75)return 0;
                km=false;slots=new[]{1,10,16,23};
            }else return 0;
            int n=0;
            foreach(int slot in slots){
                int d=Digit(pix,slot);
                if(d<0 && slot==7)d=Digit(pix,8);
                if(d<0 || (d==0 && n==0))return 0;
                n=n*10+d;
            }
            return km?n*1000:n;
        }
        internal static int? OverviewDistance(Bitmap b,int row){
            return OverviewDistance(b,row,row==226 || row==245 || row==264);
        }
        internal static int? OverviewDistance(Bitmap b,int row,bool compact){
            Func<int,int,int> pix=(x,y)=>Math.Max(0,b.GetPixel(1373+x,row+y).G-b.GetPixel(1408,row+y).G);
            Func<int,int,bool> ink=(x,w)=>Enumerable.Range(x,w).Any(i=>Enumerable.Range(-5,11).Any(j=>pix(i,j)>75));
            if(!ink(83,7))return null;
            bool km=ink(77,4);
            bool metres=compact && !km;
            if(!Unit(pix,km?77:82,km,metres))return null;
            // The compact metre layout shifts all four digits right by one.
            // Require the low comma before accepting a four-digit value.
            if(metres){
                // The highlighted row has a dim separator after background subtraction.
                for(int i=56;i<=57;i++){
                    if(pix(i,3)+pix(i,4)<70)return null;
                    for(int j=-5;j<=0;j++)if(pix(i,j)>45)return null;
                }
            }
            bool hundreds=km && ink(54,5);
            int[] slots=hundreds?new[]{54,60,compact?67:66}:km?new[]{60,66}:
                metres?new[]{50,59,65,72}:new[]{49,58,64,71};
            if(ink(slots[0]-7,6))return null;
            int n=0;
            foreach(int x in slots){
                int d=Digit(pix,x,hundreds && compact?Recheck.CompactKm:Recheck.None);
                if(d<0 && hundreds && x==60 && compact)d=Digit(pix,59);
                if(d<0 && x==66 && compact)d=Digit(pix,67);
                if(d<0 || (n==0 && d==0))return null;
                n=n*10+d;
            }
            return km?n*1000:n;
        }
        internal static int? Radial(Bitmap b,int row){
            if(b.Width!=1920 || b.Height!=1008 || (row!=230 && row!=249 && row!=268 &&
                row!=226 && row!=245 && row!=264))return null;
            return OverviewSpeed(b,row,row==226 || row==245 || row==264,true);
        }
        // The tactical reader checks the headings once for the whole panel.
        // Velocity is unsigned and must never be used as a missing radial speed.
        internal static int? OverviewSpeed(Bitmap b,int row,bool compact,bool radial){
            if(b.Width!=1920 || b.Height!=1008 || row<8 || row+8>=b.Height)return null;
            int left=radial?1746:1690;
            var a=new int[50*17];
            for(int y=-8;y<=8;y++){
                int bg=b.GetPixel(radial?left:left+6,row+y).G;
                for(int x=radial?0:7;x<50;x++)a[(y+8)*50+x]=Math.Max(0,b.GetPixel(left+x,row+y).G-bg);
            }
            int right=49;
            while(right>=0 && !Enumerable.Range(-5,11).Any(y=>a[(y+8)*50+right]>42))right--;
            if(right<45 || right>(radial?47:48))return null;
            if(!radial){
                int? speed=Read(a,0,CompactSlots);
                if(!speed.HasValue && right==48)speed=Read(a,1,CompactSlots);
                return speed>=0?speed:null;
            }
            if(compact)return Read(a,0,CompactSlots);
            int? normal=Read(a,0,Slots);
            return normal.HasValue || right!=47?normal:Read(a,1,Slots);
        }
        static int? Read(int[] a,int offset,int[] slots){

            Func<int,int,int> p=(x,y)=>a[(y+8)*50+x+offset];
            int count=0;
            foreach(int start in slots){
                int lines=0;
                for(int y=-5;y<=5;y++)
                    for(int x=start;x<start+5;x++)if(p(x,y)>42){lines++;break;}
                if(lines<5)break;
                count++;
            }
            if(count==0)return null;
            int mark=slots[count-1]-5, width=0,height=0,peak=0;
            for(int y=-5;y<=5;y++){
                int ink=0;
                for(int x=0;x<mark+4;x++){
                    int v=p(x,y);
                    if(x<mark-1 && v>42)return null;
                    if(x>=mark){peak=Math.Max(peak,v);if(v>48)ink++;}
                }
                if(ink>0)height++;
                width=Math.Max(width,ink);
            }
            if(peak>=22 && (width<3 || height>3))return null;
            int n=0;
            for(int k=count-1;k>=0;k--){
                int digit=Digit(p,slots[k],slots==CompactSlots && k==0?Recheck.CompactRadialUnits:Recheck.None);
                if(digit<0 && slots==CompactSlots && slots[k]==30)digit=Digit(p,29);
                if(digit<0 || (digit==0 && k==count-1 && count>1))return null;
                n=n*10+digit;
            }
            return peak>48?-n:n;
        }
    }
}
