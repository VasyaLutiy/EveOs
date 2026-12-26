#if DSCAN
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace EveOS {
    // The centre of the dial to a hundredth of a pixel. The client places the
    // whole dial at a fraction of a pixel, and the fraction differs between
    // sessions: a third of a pixel was seen, worth half a percent of shield.
    internal sealed class HugeDial {
        internal readonly double X,Y,Residual;
        const double NominalX=91.8,NominalY=92.7;
        HugeDial(double x,double y,double residual){X=x;Y=y;Residual=residual;}
        internal static double Sample(int[] p,int w,double x,double y,int shift){
            x-=.5;y-=.5;
            int i=(int)Math.Floor(x),j=(int)Math.Floor(y),at=j*w+i;
            double u=x-i,v=y-j;
            return (1-v)*((1-u)*((p[at]>>shift)&255)+u*((p[at+1]>>shift)&255))+
                v*((1-u)*((p[at+w]>>shift)&255)+u*((p[at+w+1]>>shift)&255));
        }
        // Least squares over both edges of the white bands. A hovered arc grows
        // slightly, so it is left out. Lost, covered and hovered parts add nothing.
        // The nominal centre is the middle of the two placements seen so far.
        internal static HugeDial Find(int[] p,int w){
            double x=NominalX,y=NominalY,residual=0;
            for(int round=0;round<3;round++){
                var points=new List<double[]>();
                for(int d=-134;d<=225;d++){
                    int side=((d+45)%90+90)%90;
                    if(side<6 || side>84 || (d>45 && d<135))continue;
                    double t=d*Math.PI/180,s=Math.Sin(t),c=-Math.Cos(t);
                    if(Sample(p,w,x+73*s,y+73*c,8)<250 || Sample(p,w,x+66*s,y+66*c,8)>120)continue;
                    foreach(int step in new[]{1,-1}){
                        double far=Sample(p,w,x+(step>0?80:66)*s,y+(step>0?80:66)*c,8);
                        if(far>120)continue;
                        double level=(255+far)/2,before=255;
                        // The band is 69..77 px wide, its edges need no longer walk.
                        for(int k=8;k<35;k++){
                            double r=73+step*k*.2,g=Sample(p,w,x+r*s,y+r*c,8);
                            if(g<level){
                                points.Add(new[]{s,c,step>0?1.0:0,step>0?0.0:1,r-step*.2*(level-g)/Math.Max(.001,before-g)});
                                break;
                            }
                            before=g;
                        }
                    }
                }
                double[] shift=null;
                for(int pass=0;pass<2;pass++){
                    if(points.Count<100)return null;
                    shift=Solve(points);
                    if(shift==null)return null;
                    residual=Math.Sqrt(points.Average(q=>Square(Error(q,shift))));
                    if(pass==0)points=points.Where(q=>Math.Abs(Error(q,shift))<.35).ToList();
                }
                x+=shift[0];y+=shift[1];
                if(Math.Abs(x-NominalX)>1 || Math.Abs(y-NominalY)>1)return null;
            }
            return residual<.12?new HugeDial(x,y,residual):null;
        }
        static double Square(double v){return v*v;}
        static double Error(double[] q,double[] a){return q[4]-q[0]*a[0]-q[1]*a[1]-q[2]*a[2]-q[3]*a[3];}
        static double[] Solve(List<double[]> points){
            var m=new double[4,5];
            foreach(var q in points)for(int i=0;i<4;i++)for(int j=0;j<5;j++)m[i,j]+=q[i]*q[j];
            for(int i=0;i<4;i++){
                double pivot=m[i,i];
                if(Math.Abs(pivot)<1e-6)return null;
                for(int j=0;j<5;j++)m[i,j]/=pivot;
                for(int k=0;k<4;k++)if(k!=i){
                    double z=m[k,i];
                    for(int j=0;j<5;j++)m[k,j]-=z*m[i,j];
                }
            }
            return new[]{m[0,4],m[1,4],m[2,4],m[3,4]};
        }
    }

    // One defence arc of the Huge dial, read by the ANGLE of the line between
    // what is left (white) and what is lost (red), not by counting pixels.
    // The game draws this line with antialiasing, so its place is known to a
    // fraction of a pixel. A value never comes from missing or covered pixels.
    internal sealed class HugeArc {
        internal readonly double? Angle,Spread;
        internal readonly string Reason;
        HugeArc(double? angle,double? spread,string reason){
            Angle=angle;Spread=spread;Reason=reason;
        }
        const double Half=140,Turn=.1;
        // middle: direction of the arc's middle, degrees clockwise from the top.
        // start, end: degrees from it. The white part begins at start, the red
        // part always reaches the end, where a full arc stops.
        internal static HugeArc Read(int[] p,int w,HugeDial dial,double middle,double start,double end){
            var edges=new List<double>();
            int count=(int)Math.Ceiling((end+2.5-start)/Turn);
            var sin=new double[count];
            var cos=new double[count];
            for(int k=0;k<count;k++){
                double t=(middle+start+k*Turn)*Math.PI/180;
                sin[k]=Math.Sin(t);cos[k]=-Math.Cos(t);
            }
            for(double radius=70.5;radius<=75.51;radius+=.5){
                double edge=double.NaN,before=0;
                int strange=0;
                for(int k=0;k<count;k++){
                    double a=start+k*Turn,x=dial.X+radius*sin[k],y=dial.Y+radius*cos[k];
                    double g=HugeDial.Sample(p,w,x,y,8);
                    if(double.IsNaN(edge)){
                        if(g<Half){
                            // Red from the very start: next to nothing is left.
                            edge=a<start+.05?start:a-Turn*(Half-g)/Math.Max(1e-6,before-g);
                        }else if(g<235)strange++;
                    }else if(a>edge+(edge>start?1.5:0) && a<end-1.5){
                        double r=HugeDial.Sample(p,w,x,y,16),b=HugeDial.Sample(p,w,x,y,0);
                        if(r<80 || r-g<45 || r-b<40)strange+=2;
                    }
                    before=g;
                }
                // The antialiased transition itself takes about one degree.
                if(double.IsNaN(edge) || edge>end+.8 || strange>25)return new HugeArc(null,null,"covered");
                edges.Add(edge);
            }
            edges.Sort();
            double spread=edges[edges.Count-2]-edges[1];
            if(spread>.8)return new HugeArc(null,spread,"uneven_edge");
            return new HugeArc(edges[edges.Count/2],spread,null);
        }
    }

    // The tooltip the client shows while the cursor rests on an arc: "611 / 621".
    // These are the game's own numbers. Read them only where the text was seen,
    // never from a neighbouring arc, and never guess a digit.
    internal sealed class HugeTooltip {
        internal readonly int? Current,Maximum;
        internal readonly string Reason;
        HugeTooltip(string reason){Reason=reason;}
        HugeTooltip(int current,int maximum){Current=current;Maximum=maximum;}
        internal double? Pct {get{return Current.HasValue?(double?)(100.0*Current.Value/Maximum.Value):null;}}
        // Centre of the last digit and top of the text, client pixels. The text
        // is right-aligned. No recording shows the tooltip of the lower arc.
        internal static readonly PointF Shield=new PointF(945.5f,738.5f),Armor=new PointF(888.9f,761.25f);
        const int CellW=7,CellH=11;
        const double Pitch=7.4,ToSlash=11.4,ToNumber=23.6;
        // The area for one tooltip with up to four digits on each side.
        internal static Rectangle Area(PointF anchor){
            return Rectangle.FromLTRB((int)anchor.X-90,(int)anchor.Y-4,(int)anchor.X+8,(int)anchor.Y+16);
        }
        // 7 x 11 grey samples each: 0..9, then the slash.
        internal static readonly string[] Shapes={
            "BQ8WFhAGAR1GWFpKIQZIdmtvgUsTZHNDWJFmHWpqRm2VbCBrdWt7imggb419XXdlIG+XakBwYh9cjWlYe1cZNmtwcGw5DQ8nNTYqEQM=",
            "AQcQEAYBAAoqT0gbAwElXYZ0LAUBLVp5dC4GARQsXW8uBgEDFlZuLgYBABRVbi4GAQMYWHAxCAEXOW2ASxgDLl16gmQqBBszOjw0GAI=",
            "BQ8WFhAFABxMW1pKHQI9eGxsekQIM04vO3lYCw4SDjR3TggABB5YdDADBB1PcEsPARhPdlkfBAFAhYBQMBsGUYl8Z1s4DSU8Ojg1IAg=",
            "BxEWFg4EACNOW1lFGAFHdmhrez0GO0gqPIRWCxEZIEaEUAkFIFF9iz4FCCBKcopFByIrIz6FVgtHY0lThE4JPG9vcGsuBBItNzYnDQA=",
            "AAIJEAcAAAEJLkgXAQADGl1pEwEACDZ1TQUAABVWcygCAAAscV4jFAQAQolnXlweAj1/eJGQNQQdPk1+hCoDBQscVmIXAQABCCEmCAA=",
            "ChUYGBcSBy5XW1dVQhlLgGZRTTwZT3xHIhwSDE6EZk1CJg48b21nc1gbGS4uNGVyKxYoHhxWdTEqXVpLbm4nIFhyb29MFAkfMzcvGQU=",
            "BA0VFhEHARhBV1tNJgg/c21mbkQTXHpLNEg2EmSFYlBKKQtmkntvdUcSZIJPQHVjH2B0NCNqaSRRe1pPemAfL2VwcG8/FA0lNDcsFAY=",
            "ERgYGBUJAUpfWVtZKQNkb1lviTwENTElXn4qAwsMInFjEwEBCjuBQQYAARRbeh0BAAQjcmcIAAAINn1UBQAACDZrOQMAAAMWKhQBAAA=",
            "Bg8WFhAHAiFIV1lLIwlNdmdoeksXX3xSUX9ZHU6CdHaHTxdJhXx+ik0UXHZHRXlZG2ZuLStwXR9Vd1NSelMYMWRsbmg0DA0lNDUoEAM=",
            "BA0VFhAHAhtBV1pMJgpBcW5qd1EcWnJCNmxlKV1uNShmaS1QeFxUf3AtL19udo9yLSVCS1d8aio2XFZXeF4hLF5ucGxAEg0kMzYrFQU=",
            "AAAAAwsOBgAAAA80PBcAAAQnYVgbAAENQ3FDDAADH1xnJQMBCzxuSw8BAx5baSgEAAs5blANAQAZU2syAwAALmZYGQEAAEBiOQoAAAA="
        };
        static readonly double[][] glyphs=Shapes.Select(t=>Normal(Convert.FromBase64String(t).Select(b=>(double)b).ToArray())).ToArray();
        static double[] Normal(double[] v){
            double mean=v.Average(),size=Math.Sqrt(v.Sum(x=>(x-mean)*(x-mean)));
            return size<60?null:v.Select(x=>(x-mean)/size).ToArray();
        }
        sealed class Hit {internal int Glyph;internal double X,Y;}
        static Hit Match(int[] p,int w,int h,double x,double y,double slackY){
            Hit found=null;
            var scores=new double[glyphs.Length];
            double best=0;
            for(double dy=-slackY;dy<=slackY;dy+=.25)for(double dx=-1;dx<=1;dx+=.25){
                double left=x+dx-CellW/2,top=y+dy;
                if(left<0 || top<0 || left+CellW>=w || top+CellH>=h)continue;
                var cell=new double[CellW*CellH];
                for(int j=0;j<CellH;j++)for(int i=0;i<CellW;i++)
                    cell[j*CellW+i]=HugeDial.Sample(p,w,left+i+.5,top+j+.5,8);
                var n=Normal(cell);
                if(n==null)continue;
                for(int g=0;g<glyphs.Length;g++){
                    double r=0;
                    for(int i=0;i<n.Length;i++)r+=n[i]*glyphs[g][i];
                    if(r>scores[g])scores[g]=r;
                    if(r>best){best=r;found=new Hit{Glyph=g,X=x+dx,Y=y+dy};}
                }
            }
            if(found==null || best<.95)return null;
            return scores.Where((r,g)=>g!=found.Glyph).Max()>best-.03?null:found;
        }
        static int? Number(int[] p,int w,int h,ref double x,double y,double slackY){
            int value=0,scale=1,count=0;
            for(;count<4;count++){
                var hit=Match(p,w,h,x,y,count==0?slackY:.25);
                if(hit==null || hit.Glyph==10)break;
                value+=scale*hit.Glyph;scale*=10;
                x=hit.X-Pitch;y=hit.Y;
            }
            x+=Pitch;
            return count==0?(int?)null:value;
        }
        // p holds Area(anchor) of the client.
        internal static HugeTooltip Read(int[] p,int w,int h,PointF anchor){
            var area=Area(anchor);
            double x=anchor.X-area.X,y=anchor.Y-area.Y;
            var last=Match(p,w,h,x,y,1.5);
            if(last==null || last.Glyph==10)return new HugeTooltip("tooltip_not_shown");
            var maximum=Number(p,w,h,ref x,last.Y,.25);
            var slash=Match(p,w,h,x-ToSlash,last.Y,.25);
            if(!maximum.HasValue || slash==null || slash.Glyph!=10)return new HugeTooltip("tooltip_unreadable");
            x-=ToNumber;
            var current=Number(p,w,h,ref x,last.Y,.25);
            if(!current.HasValue || maximum.Value<=0 || current.Value>maximum.Value)
                return new HugeTooltip("tooltip_unreadable");
            return new HugeTooltip(current.Value,maximum.Value);
        }
        internal static readonly HugeTooltip Outside=new HugeTooltip("tooltip_outside_capture");
    }

    // Percent of one defence layer with its own null reason. The game's number
    // from a visible tooltip takes precedence over the angle of the arc.
    internal sealed class HugeGauge {
        internal readonly double? Pct,Precision,ArcPct;
        internal readonly string Source,Reason,TooltipReason;
        internal readonly int? Current,Maximum;
        // Scale: 218 frames of one recording that show the arc and the tooltip
        // together, 583..617 of 621 HP. Full is 45 degrees, one percent is .853.
        // Kept apart from the combat log, which confirmed it down to 29%.
        const double Top=45,Degree=.853;
        // A full arc is cut before its true end, so the first .3% is invisible.
        internal const double FullShield=44.75,FullArmor=45.16,FullHull=41.6;
        HugeGauge(HugeArc arc,double full,double verified,HugeTooltip text,string layer){
            Reason=arc==null?"dial_unresolved":arc.Reason;
            if(arc!=null && arc.Angle.HasValue){
                double angle=arc.Angle.Value;
                ArcPct=angle>=full-.08?100:Math.Max(0,100-(Top-angle)/Degree);
                if(ArcPct>=verified){
                    Pct=ArcPct;Source="arc";
                    // Largest error on five recordings against the combat log.
                    // Near 45 degrees the line also stands still for .5%.
                    Precision=.5;
                }else Reason=layer+"_scale_unverified";
            }
            TooltipReason=text==null?"tooltip_uncalibrated":text.Reason;
            if(text==null || !text.Current.HasValue)return;
            Current=text.Current;Maximum=text.Maximum;
            if(ArcPct.HasValue && Math.Abs(ArcPct.Value-text.Pct.Value)>2){
                Pct=Precision=null;Source=null;Reason="arc_and_tooltip_disagree";
                return;
            }
            Pct=text.Pct;Precision=50.0/text.Maximum.Value;Source="tooltip";Reason=null;
        }
        internal static HugeGauge Shield(int[] p,int w,HugeDial dial,HugeTooltip text){
            return new HugeGauge(dial==null?null:HugeArc.Read(p,w,dial,0,-39.5,FullShield),FullShield,29,text,"shield");
        }
        // Two levels were seen, 100 and 95.1%. The same scale fits both.
        internal static HugeGauge Armor(int[] p,int w,HugeDial dial,HugeTooltip text){
            return new HugeGauge(dial==null?null:HugeArc.Read(p,w,dial,-90,-39.5,FullArmor),FullArmor,94,text,"armor");
        }
        // Never seen damaged. Which end is lost first is unknown: only a fully
        // white arc is a reading.
        internal static HugeGauge Hull(int[] p,int w,HugeDial dial){
            return new HugeGauge(dial==null?null:HugeArc.Read(p,w,dial,180,-44,FullHull),FullHull,100,null,"hull");
        }
        static double? Round(double? v){return v.HasValue?(double?)Math.Round(v.Value,1):null;}
        internal object Report(){
            return new {pct=Round(Pct),plusMinus=Round(Precision),source=Source,reason=Reason,
                arcPct=Round(ArcPct),currentHp=Current,maximumHp=Maximum,tooltip=TooltipReason??"read"};
        }
    }

    // The capacitor wheel: eight spokes of seven cells. Cells go out clockwise
    // from the top spoke, in each spoke from the rim to the hub. The cells are
    // found from the measured centre: a third of a pixel, the difference between
    // two sessions, puts a pinned sample into the dark gap between two cells.
    internal sealed class HugeCapacitor {
        internal const int Spokes=8,PerSpoke=7,Total=Spokes*PerSpoke;
        // The outermost lit cell blinks, half of every .77 s, unless all are lit.
        // One frame may therefore show one cell less than the charge deserves.
        internal readonly int? Cells;
        internal readonly string Reason;
        HugeCapacitor(int? cells,string reason){Cells=cells;Reason=reason;}
        // The fewest cells on any recording. Below it the count is still a fact,
        // the percent is not: nobody has seen how the client draws less.
        internal const int Verified=36;
        // One cell for the blink, one and a half for the unknown rounding.
        const double Blur=2.7;
        internal double? CellsPct {get{return Cells.HasValue?(double?)(Cells==Total?100:100*(Cells.Value+.75)/Total):null;}}
        internal double? Pct {get{return Cells>=Verified?CellsPct:null;}}
        internal double? Precision {get{return Pct.HasValue?(double?)(Cells==Total?1:Blur):null;}}
        // Eight probes 9..30 px along each spoke. The two inner ones lie in the
        // long cell at the hub, so this is the number the pinned probes gave.
        internal int? Points {get{
            if(!Cells.HasValue || Cells==0)return null;
            return Cells.Value+(Cells.Value+PerSpoke-1)/PerSpoke;
        }}
        // Red minus blue of a lit cell grows from the hub to the rim.
        static readonly int[] warmFrom={3,14,36,52,80,82,80,95},warmTo={12,30,60,90,115,128,130,145};
        static int State(int[] p,int w,double x,double y,double s,double c,int probe){
            double r=0,g=0,b=0,radius=9.2+3*probe;
            for(int u=-2;u<=2;u++)for(int v=-2;v<=2;v++){
                double px=x+(radius+u*.5)*s-v*.5*c,py=y+(radius+u*.5)*c+v*.5*s;
                r+=HugeDial.Sample(p,w,px,py,16);g+=HugeDial.Sample(p,w,px,py,8);b+=HugeDial.Sample(p,w,px,py,0);
            }
            r/=25;g/=25;b/=25;
            // An unlit cell is grey, not black. Black is something on top of it.
            if(r>=28 && r<=58 && g>=28 && b>=28 && Math.Abs(r-g)<=6 && Math.Abs(r-b)<=8)return 0;
            return r>=110 && r<=190 && r>=g && g>=b && r-b>=warmFrom[probe] && r-b<=warmTo[probe]?1:-1;
        }
        internal static HugeCapacitor Read(int[] p,int w,HugeDial dial){
            if(dial==null)return new HugeCapacitor(null,"dial_unresolved");
            int cells=0;
            bool started=false;
            for(int spoke=0;spoke<Spokes;spoke++){
                double t=spoke*Math.PI/4,s=Math.Sin(t),c=-Math.Cos(t);
                int lit=0;
                bool ended=false;
                for(int probe=0;probe<=PerSpoke;probe++){
                    int state=State(p,w,dial.X,dial.Y,s,c,probe);
                    if(state<0)return new HugeCapacitor(null,"covered");
                    if(state==0)ended=true;
                    else if(ended)return new HugeCapacitor(null,"uneven_cells");
                    else lit++;
                }
                // One probe of the long cell cannot differ from the other.
                if(lit==1 || (started && lit<=PerSpoke))return new HugeCapacitor(null,"uneven_cells");
                if(lit>0){started=true;cells+=lit-1;}
            }
            return new HugeCapacitor(cells,cells<Verified?"capacitor_scale_unverified":null);
        }
        static double? Round(double? v){return v.HasValue?(double?)Math.Round(v.Value,1):null;}
        internal object Report(){
            return new {pct=Round(Pct),plusMinus=Round(Precision),reason=Reason,
                cellsPct=Round(CellsPct),cells=Cells,cellsTotal=Total};
        }
    }
}
#endif
