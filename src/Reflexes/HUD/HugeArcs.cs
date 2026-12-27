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
        internal static HugeDial Find(int[] p,int w){return Fit(p,w,false)??Fit(p,w,true);}
        // White, or tinted by the alarm that flashes while the hull is hit. Then
        // the loss of the last second and the older loss.
        static bool Band(double r,double g,double b){
            return r>=250 && g>=236 && b>=236 || r>=250 && g>=60 && g<=82 && b>=66 && b<=90 ||
                r>=116 && r<=142 && g>=34 && g<=52 && b>=36 && b<=56;
        }
        // Little white is left on a dying ship. All three colours of the band are
        // brighter in red than both sides, so the second pass takes the edges
        // there, but asks for nearly the whole ring in exactly these colours.
        static HugeDial Fit(int[] p,int w,bool any){
            int shade=any?16:8;
            double x=NominalX,y=NominalY,residual=0;
            for(int round=0;round<3;round++){
                var points=new List<double[]>();
                int asked=0,seen=0;
                for(int d=-134;d<=225;d++){
                    int side=((d+45)%90+90)%90;
                    if(side<6 || side>84 || (d>45 && d<135))continue;
                    double t=d*Math.PI/180,s=Math.Sin(t),c=-Math.Cos(t);
                    double full=255;
                    if(any){
                        asked++;
                        full=Sample(p,w,x+73*s,y+73*c,16);
                        if(!Band(full,Sample(p,w,x+73*s,y+73*c,8),Sample(p,w,x+73*s,y+73*c,0)))continue;
                        seen++;
                    }else if(Sample(p,w,x+73*s,y+73*c,8)<250 || Sample(p,w,x+66*s,y+66*c,8)>120)continue;
                    foreach(int step in new[]{1,-1}){
                        double far=Sample(p,w,x+(step>0?80:66)*s,y+(step>0?80:66)*c,shade);
                        if(any?far>.6*full:far>120)continue;
                        double level=(full+far)/2,before=full;
                        // The band is 69..77 px wide, its edges need no longer walk.
                        for(int k=8;k<35;k++){
                            double r=73+step*k*.2,g=Sample(p,w,x+r*s,y+r*c,shade);
                            if(g<level){
                                points.Add(new[]{s,c,step>0?1.0:0,step>0?0.0:1,r-step*.2*(level-g)/Math.Max(.001,before-g)});
                                break;
                            }
                            before=g;
                        }
                    }
                }
                if(any && (seen<.9*asked || points.Count<1.6*asked))return null;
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

    // The three layers share one band, from 134.9 to 404.8 degrees clockwise from
    // the top: hull, armour, shield. Two dark dividers of three degrees separate
    // them. The dividers move with the fit, even on the same hull, so they are
    // searched on every frame and nothing is carried over from another one.
    // Each layer takes its share of the maximum HP, within .35 degree on three hulls
    // and five fits: 2415, 648 and 442 HP and 7935, 1440 and 1610 by tooltips, 621,
    // 648 and 552 calculated from the fitting window before the HUD was seen, 607,
    // 379 and 232 on the second hull, 621 and 648 on the first fit.
    internal sealed class HugeRing {
        internal const double First=134.9,Last=404.81;
        const double Step=.1,From=132;
        // Null where the divider was not seen. One covered divider leaves the
        // layer on its far side readable, when that whole layer is in sight.
        internal readonly double? HullEnd,ArmorStart,ArmorEnd,ShieldStart;
        HugeRing(double[] a,double[] b){
            if(a!=null){HullEnd=a[0];if(b!=null)ArmorStart=a[1];}
            if(b!=null){ShieldStart=b[1];if(a!=null)ArmorEnd=b[0];}
        }
        internal double? Hull {get{return HullEnd-First;}}
        internal double? Armor {get{return ArmorEnd-ArmorStart;}}
        internal double? Shield {get{return Last-ShieldStart;}}
        internal bool Whole {get{return Armor.HasValue;}}
        bool Like(double hull,double shield){return Whole && Math.Abs(Hull.Value-hull)<.6 && Math.Abs(Shield.Value-shield)<.6;}
        // The fit the pinned masks of HugeHud and the lower scales belong to.
        internal bool Checked {get{return Like(86.79,86.48);}}
        // One layer is enough to suspect a capsule whose wheel is hidden.
        internal bool Pod {get{return Whole?Like(105.49,44.16):
            Hull.HasValue && Math.Abs(Hull.Value-105.49)<.6 || Shield.HasValue && Math.Abs(Shield.Value-44.16)<.6;}}
        static double Red(int[] p,int w,HugeDial dial,double deg,double from,double to){
            double t=deg*Math.PI/180,sum=0;
            int n=0;
            for(double r=from;r<=to+.01;r++,n++)sum+=HugeDial.Sample(p,w,dial.X+r*Math.Sin(t),dial.Y-r*Math.Cos(t),16);
            return sum/n;
        }
        internal static HugeRing Find(int[] p,int w,HugeDial dial){
            if(dial==null)return null;
            var band=new double[(int)((Last+3-From)/Step)];
            for(int k=0;k<band.Length;k++)band[k]=Red(p,w,dial,From+k*Step,71,75);
            var found=new List<double[]>();
            int first=(int)((First+4-From)/Step),last=(int)((Last-4-From)/Step),low=-1;
            for(int k=first;k<last;k++){
                if(band[k]<45){if(low<0)low=k;continue;}
                if(low<0)continue;
                var gap=Divider(p,w,dial,band,low,k-1);
                if(gap!=null)found.Add(gap);
                low=-1;
            }
            if(found.Count==2)return new HugeRing(found[0],found[1]);
            if(found.Count!=1)return null;
            bool hull=Clean(p,w,dial,First+1,found[0][0]-1),shield=Clean(p,w,dial,found[0][1]+1,Last-1);
            return hull==shield?null:hull?new HugeRing(found[0],null):new HugeRing(null,found[0]);
        }
        // Not one degree covered, or a second divider may be under it.
        static bool Clean(int[] p,int w,HugeDial dial,double from,double to){
            for(double a=from;a<=to;a+=.5){
                double fill=Red(p,w,dial,a,63,66);
                if(Red(p,w,dial,a,71,75)<100 || fill<40 || fill>235 || Red(p,w,dial,a,80,81)>90)return false;
            }
            return true;
        }
        // Red is bright in white, fresh and old loss alike, so each side of the
        // divider is cut at half of its own level. A line of a window has another
        // width or leaves the fill inside the ring untouched.
        static double[] Divider(int[] p,int w,HugeDial dial,double[] band,int low,int high){
            double left=band[low-15],right=band[high+15];
            if(left<100 || right<100 || band.Skip(low).Take(high-low+1).Min()>30)return null;
            int a=low,b=high;
            while(a>low-15 && band[a-1]<left/2)a--;
            while(b<high+15 && band[b+1]<right/2)b++;
            double from=From+Step*(a-1+(band[a-1]-left/2)/Math.Max(1e-6,band[a-1]-band[a])),
                to=From+Step*(b+1-(band[b+1]-right/2)/Math.Max(1e-6,band[b+1]-band[b]));
            // The last sliver of a layer fades out at its start and widens the gap
            // for a moment. The end of the layer before it never moves.
            if(to-from>3.6 && to-from<4.4)to=from+3.1;
            if(to-from<2.1 || to-from>3.6 || Red(p,w,dial,from+1.5,60,66)>30)return null;
            return new[]{from,to};
        }
        static double? Round(double? v){return v.HasValue?(double?)Math.Round(v.Value,1):null;}
        // Painted degrees and the share of each layer in the maximum HP. The HP
        // themselves need one tooltip, see HugeFit.
        internal object Report(HugeFit fit){
            double? sum=Hull+Armor+Shield;
            return new {degrees=new {shield=Round(Shield),armor=Round(Armor),hull=Round(Hull)},
                sharePct=new {shield=Round(100*Shield/sum),armor=Round(100*Armor/sum),hull=Round(100*Hull/sum)},
                maximumHp=fit==null?null:fit.Report()};
        }
    }

    // Maximum HP of the layers, from one tooltip seen earlier in this session and
    // the lengths of the arcs. It ends with a refit: when a divider moves, when a
    // tooltip contradicts it, when the capsule appears, or after ten seconds
    // without the HUD, the shortest way through a station.
    // Numbers of the fitting window may be given before undocking. They wait for
    // the HUD and are used only while the dividers stand where they put them.
    // The dividers prove the proportion, not the amount.
    internal sealed class HugeFit {
        internal const int Absent=10000;
        const double Moved=.4,Edge=.25;
        readonly double[] length=new double[3];
        readonly int?[] exact=new int?[3];
        long seen=-1;
        int[] given;
        // Null until a whole ring was compared with the given numbers.
        bool? agrees;
        // Shield, armour, hull. Give them again after every refit.
        internal void Give(int shield,int armor,int hull){
            if(shield<=0 || armor<=0 || hull<=0)throw new ArgumentOutOfRangeException("shield");
            given=new[]{shield,armor,hull};agrees=null;
        }
        internal bool OutOfDate {get{return agrees==false;}}
        // Degrees a layer should take on this ring by the given HP. All arrays
        // are shield, armour, hull. A ring further off belongs to another fit.
        internal const double Off=.6;
        internal static double Expected(double[] ring,int[] hp,int layer){return ring.Sum()*hp[layer]/hp.Sum(v=>(double)v);}
        void Compare(double[] ring,int?[] tooltip){
            // Once out of date, never again current: another fit is not a return.
            if(given==null || agrees==false)return;
            agrees=Enumerable.Range(0,3).All(i=>Math.Abs(Expected(ring,given,i)-ring[i])<=Off &&
                (!tooltip[i].HasValue || tooltip[i]==given[i]));
        }
        internal void Drop(){Array.Clear(exact,0,3);seen=-1;}
        internal void Add(HugeHud hud,long at){
            if(seen>=0 && (at<seen || at-seen>Absent))Drop();
            if(hud==null)return;
            if(hud.Vessel=="capsule"){Drop();if(given!=null)agrees=false;return;}
            if(hud.Ring==null)return;
            var ring=new[]{hud.Ring.Shield,hud.Ring.Armor,hud.Ring.Hull};
            for(int i=0;i<3;i++)if(seen>=0 && ring[i].HasValue && Math.Abs(ring[i].Value-length[i])>Moved){Drop();break;}
            // A covered divider proves neither the same fit nor another one.
            if(!hud.Ring.Whole)return;
            var gauges=new[]{hud.ShieldGauge,hud.ArmorGauge,hud.HullGauge};
            for(int i=0;i<3;i++)if(exact[i].HasValue && gauges[i].Maximum.HasValue && exact[i]!=gauges[i].Maximum){Drop();break;}
            for(int i=0;i<3;i++){
                length[i]=ring[i].Value;
                if(gauges[i].Maximum.HasValue && gauges[i].Pct.HasValue)exact[i]=gauges[i].Maximum;
            }
            seen=at;
            Compare(length,gauges.Select(v=>v.Maximum).ToArray());
        }
        internal int? Exact(int layer){return exact[layer]??(agrees==true?(int?)given[layer]:null);}
        // The longest layer with a tooltip gives the best HP per degree.
        double? PerDegree {get{
            int best=-1;
            for(int i=0;i<3;i++)if(exact[i].HasValue && (best<0 || length[i]>length[best]))best=i;
            if(best<0)return null;
            double one=exact[best].Value/length[best];
            // A layer that breaks the proportion takes the estimate away.
            for(int i=0;i<3;i++)if(exact[i].HasValue && Math.Abs(exact[i].Value-one*length[i])>one*2*Edge+.01*exact[i].Value)return null;
            return one;
        }}
        internal int? Estimate(int layer){
            double? one=PerDegree;
            return one.HasValue?(int?)Math.Round(one.Value*length[layer]):null;
        }
        object Layer(int i){
            double? one=PerDegree;
            if(exact[i].HasValue)return new {hp=exact[i],plusMinus=(int?)0,source="tooltip"};
            if(agrees==true)return new {hp=(int?)given[i],plusMinus=(int?)0,source="given"};
            return one.HasValue?new {hp=Estimate(i),plusMinus=(int?)Math.Ceiling(one.Value*Edge+.005*one.Value*length[i]),source="arc_length"}:null;
        }
        internal object Report(){
            if(given==null && exact.All(v=>!v.HasValue))return null;
            return new {shield=Layer(0),armor=Layer(1),hull=Layer(2),
                given=given==null?null:!agrees.HasValue?"waiting":agrees.Value?"current":"out_of_date"};
        }
    }

    // One defence arc of the Huge dial, read by the ANGLE of the line between
    // what is left (white) and what is lost (red), not by counting pixels.
    // The game draws this line with antialiasing, so its place is known to a
    // fraction of a pixel. A value never comes from missing or covered pixels.
    internal sealed class HugeArc {
        internal readonly double? Angle,Spread;
        internal readonly string Reason;
        // Red from the first degree to the last: nothing of the layer is left.
        internal readonly bool Empty;
        HugeArc(double? angle,double? spread,string reason,bool empty=false){
            Angle=angle;Spread=spread;Reason=reason;Empty=empty;
        }
        const double Half=140,Turn=.1;
        // start, end: degrees clockwise from the top. The white part begins at
        // start, the red part always reaches the end, where a full arc stops.
        internal static HugeArc Read(int[] p,int w,HugeDial dial,double start,double end){
            var edges=new List<double>();
            int count=(int)Math.Ceiling((end+2.5-start)/Turn);
            var sin=new double[count];
            var cos=new double[count];
            for(int k=0;k<count;k++){
                double t=(start+k*Turn)*Math.PI/180;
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
                        // The alarm of a damaged hull tints the white, its red stays.
                        }else if(g<235 && !(g>=215 && HugeDial.Sample(p,w,x,y,16)>=Math.Max(240,g+8)))strange++;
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
            // Inside the ring the client fills the arc: grey under white, dark
            // red under red, both lighter under the cursor. A patch over the
            // ring does not bring this fill along, so it cannot move the line.
            double line=edges[edges.Count/2];
            int alien=0,light=0;
            for(double a=start+1;a<end-1.5;a++){
                if(Math.Abs(a-line)<2)continue;
                double t=a*Math.PI/180,x=dial.X+66*Math.Sin(t),y=dial.Y-66*Math.Cos(t);
                double r=HugeDial.Sample(p,w,x,y,16),g=HugeDial.Sample(p,w,x,y,8);
                if(a<line){
                    if(r>140)light++;
                    if(r<40 || r>235 || r-g>25)alien++;
                }else if(r<40 || r-g<25 || (light<4 && g>25))alien++;
            }
            if(alien>4)return new HugeArc(null,spread,"covered");
            // A dim patch at the end of the arc is dark, but not red.
            if(line<end-2){
                double t=(line+end)/2*Math.PI/180,x=dial.X+73*Math.Sin(t),y=dial.Y-73*Math.Cos(t);
                if(HugeDial.Sample(p,w,x,y,16)-HugeDial.Sample(p,w,x,y,8)<25)return new HugeArc(null,spread,"covered");
            }
            return new HugeArc(line,spread,null,edges[edges.Count-2]<=start);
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
        // is right-aligned. The client hangs the box over the middle of the
        // layer's sector, so its place follows the dividers: measured on two
        // fits for shield and armour, on one for the hull.
        const double DialX=844.63,DialY=888.5,Outer=80.05,Inner=42.6,Right=99.29,Above=70;
        internal static PointF Place(double start,double end,bool hull){
            double left=999,right=-999,top=999;
            for(double a=start;a<=end;a+=.25)foreach(double r in new[]{Inner,Outer}){
                double t=a*Math.PI/180,x=r*Math.Sin(t);
                left=Math.Min(left,x);right=Math.Max(right,x);top=Math.Min(top,-r*Math.Cos(t));
            }
            return new PointF((float)(DialX+(left+right)/2+Right),(float)(hull?852.6:DialY+top-Above));
        }
        // Every place a fit can put a text at.
        internal static readonly Rectangle Places=Rectangle.FromLTRB(760,730,1010,875);
        const int CellW=7,CellH=11;
        const double Pitch=7.4,Comma=2.3,ToSlash=11.4,ToNumber=23.6;
        // The area for one tooltip with up to five digits on each side.
        internal static Rectangle Area(PointF anchor){
            return Rectangle.FromLTRB((int)anchor.X-112,(int)anchor.Y-4,(int)anchor.X+9,(int)anchor.Y+16);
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
        static Hit Match(int[] p,int w,int h,double x,double y,double slackY,double slackX=1){
            Hit found=null;
            var scores=new double[glyphs.Length];
            double best=0;
            for(double dy=-slackY;dy<=slackY;dy+=.25)for(double dx=-slackX;dx<=slackX;dx+=.25){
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
            for(;count<5;count++){
                // "2,415": the comma takes a little more than a digit's pitch.
                if(count==3)x-=Comma;
                var hit=Match(p,w,h,x,y,count==0?slackY:.25);
                if(hit==null || hit.Glyph==10){
                    if(count==3)x+=Comma;
                    break;
                }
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
            // The box is almost black. Do not search for digits in open space.
            int dark=0,all=0;
            for(int j=(int)y-3;j<(int)y+14;j++)for(int i=(int)x-60;i<(int)x+8;i++,all++)
                if(((p[j*w+i]>>8)&255)<45)dark++;
            if(dark<.5*all)return new HugeTooltip("tooltip_not_shown");
            var last=Match(p,w,h,x,y,1.5,2.5);
            if(last==null || last.Glyph==10)return new HugeTooltip("tooltip_not_shown");
            x=last.X;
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
        // Every layer has its own arc, so its own scale: where the line stands at
        // zero and at a hundred percent, measured from the painted ends.
        // Shield: 218 frames of one recording that show the arc and the tooltip
        // together, 583..617 of 621 HP. Kept apart from the combat log, which
        // confirmed it down to 22.6%. Another fit, 2195..2332 of 2415 HP, stands
        // on the same offsets.
        // Armour: 616 of 648 HP in the tooltip, then 595, 313 and 207 HP by the
        // combat log of a lost ship. Four levels within .2%, and the line meets
        // the painted end of the arc at zero.
        // Hull: 65, 130, 231 and 536 HP lost by the same log, on one line within
        // .15 degree. The client never showed the maximum. 626 HP follow from
        // the painted end of the arc, and the ship died after 629.
        // Full armour and hull were compared with the tooltips of both fits.
        sealed class Scale {
            internal readonly string Layer;
            // Degrees from the painted start to zero, from the painted end to 100%
            // and to the last line that can be told from a full arc.
            internal readonly double Zero,Top,Full,Verified;
            // Painted length of the fit this layer was seen damaged on.
            internal readonly double Length;
            internal Scale(string layer,double zero,double top,double full,double verified,double length){
                Layer=layer;Zero=zero;Top=top;Full=full;Verified=verified;Length=length;
            }
        }
        // A full arc is cut before its true end, so the first .3% is invisible,
        // on the hull the first 1%.
        static readonly Scale shield=new Scale("shield",1.37,.19,-.06,22,86.48),armor=new Scale("armor",.51,.01,-.05,31,90.45),
            hull=new Scale("hull",.6,.75,-.08,14,86.79);
        // The three offsets above differ by up to this much between the layers of
        // one fit. It is the doubt left on a fit whose damaged layer was not seen.
        const double Loose=.9;
        // White share of the painted arc, degrees only.
        internal readonly double? White;
        HugeGauge(HugeArc arc,Scale scale,double start,double end,HugeTooltip text,string missing){
            Reason=arc==null?missing:arc.Reason;
            if(arc!=null && arc.Angle.HasValue){
                double angle=arc.Angle.Value,top=end+scale.Top,degree=(top-start-scale.Zero)/100;
                // The divider and this line are cut at different levels, .2 degree
                // apart where the dial sits between two pixels.
                bool full=angle>=end+scale.Full-.2;
                ArcPct=full?100:Math.Max(0,100-(top-angle)/degree);
                White=full?100:Math.Max(0,Math.Min(100,100*(angle-start)/(end-start)));
                double doubt=Math.Abs(end-start-scale.Length)<.6 || full?0:Loose/degree;
                // Shield is proven on both fits near the top, less the lower it is.
                if(scale==shield)doubt*=(100-ArcPct.Value)/100;
                if(arc.Empty && scale!=hull){
                    // The next layer lost HP at this picture. No hull was seen empty.
                    Pct=ArcPct=0;Source="arc";Precision=1;
                }else if(ArcPct>=scale.Verified){
                    Pct=ArcPct;Source="arc";
                    // Largest error on five recordings against the combat log.
                    // Near 45 degrees the line also stands still for .5%. For the
                    // hull add the unknown maximum, it matters more the less is left.
                    Precision=doubt+(scale==hull?1+.045*(100-ArcPct.Value):.5);
                }else Reason=scale.Layer+"_scale_unverified";
            }
            TooltipReason=text==null?"tooltip_not_searched":text.Reason;
            if(text==null || !text.Current.HasValue)return;
            Current=text.Current;Maximum=text.Maximum;
            if(ArcPct.HasValue && Math.Abs(ArcPct.Value-text.Pct.Value)>2){
                Pct=Precision=null;Source=null;Reason="arc_and_tooltip_disagree";
                return;
            }
            Pct=text.Pct;Precision=50.0/text.Maximum.Value;Source="tooltip";Reason=null;
        }
        // blocked: why no layer may be read at all, or null.
        static HugeGauge Read(int[] p,int w,HugeDial dial,string blocked,Scale scale,double? start,double? end,Func<PointF,HugeTooltip> text){
            if(blocked==null && (!start.HasValue || !end.HasValue))blocked="dividers_unseen";
            if(blocked!=null)return new HugeGauge(null,scale,0,0,null,blocked);
            double a=start.Value,b=end.Value;
            var arc=HugeArc.Read(p,w,dial,a+scale.Zero+(scale==hull?.5:.8),b+scale.Full);
            return new HugeGauge(arc,scale,a,b,text(HugeTooltip.Place(a,b,scale==hull)),null);
        }
        internal static HugeGauge Shield(int[] p,int w,HugeDial dial,HugeRing ring,string blocked,Func<PointF,HugeTooltip> text){
            return Read(p,w,dial,blocked,shield,ring==null?null:ring.ShieldStart,HugeRing.Last,text);
        }
        internal static HugeGauge Armor(int[] p,int w,HugeDial dial,HugeRing ring,string blocked,Func<PointF,HugeTooltip> text){
            return Read(p,w,dial,blocked,armor,ring==null?null:ring.ArmorStart,ring==null?null:ring.ArmorEnd,text);
        }
        // Every layer is lost from its clockwise end.
        internal static HugeGauge Hull(int[] p,int w,HugeDial dial,HugeRing ring,string blocked,Func<PointF,HugeTooltip> text){
            return Read(p,w,dial,blocked,hull,HugeRing.First,ring==null?null:ring.HullEnd,text);
        }
        static double? Round(double? v){return v.HasValue?(double?)Math.Round(v.Value,1):null;}
        internal object Report(){
            return new {pct=Round(Pct),plusMinus=Round(Precision),source=Source,reason=Reason,
                arcPct=Round(ArcPct),currentHp=Current,maximumHp=Maximum,tooltip=TooltipReason??"read"};
        }
    }

    // The capacitor wheel: spokes of seven cells, evenly spaced from the top. Four
    // spokes were seen for 210 GJ and on the capsule, eight for 412 GJ, 24 for
    // 1500 GJ, so they are counted on every frame. A spoke is 15 degrees wide, 24
    // fill the wheel. Cells go out clockwise from the top spoke, in each
    // spoke from the rim to the hub. The cells are found from the measured centre:
    // a third of a pixel, the difference between two sessions, puts a pinned
    // sample into the dark gap between two cells.
    internal sealed class HugeCapacitor {
        internal const int PerSpoke=7;
        // Zero when the spokes were not counted.
        internal readonly int Spokes;
        internal int Total {get{return Spokes*PerSpoke;}}
        // The outermost lit cell blinks, half of every .77 s, unless all are lit.
        // One frame may therefore show one cell less than the charge deserves.
        internal readonly int? Cells;
        internal readonly string Reason;
        HugeCapacitor(int spokes,int? cells,string reason){Spokes=spokes;Cells=cells;Reason=reason;}
        // The lowest share of lit cells with a tooltip beside them: 91 of 168 at 824
        // of 1500 GJ. Below it the count is still a fact, the percent is not proven.
        const double Verified=.54;
        bool Low {get{return Cells<Verified*Total;}}
        // 46 frames with the client's own tooltip, 314..412 of 413 GJ, and 64 with
        // 824..1500 of 1500. A cell on top of the count centres the error, which the
        // blink leaves at 1.5 cells. When a module takes its charge, the wheel follows
        // the number a frame later. No tooltip was seen beside four spokes yet.
        const double Blur=1.5,Whole=.55;
        internal double? CellsPct {get{return !Cells.HasValue?null:
            Cells==Total?(double?)100:Math.Min(100-100*Whole/Total,100*(Cells.Value+1.0)/Total);}}
        internal double? Pct {get{return Cells.HasValue && !Low?CellsPct:null;}}
        internal double? Precision {get{return Pct.HasValue?(double?)(100*(Cells==Total?Whole:Blur)/Total):null;}}
        // Eight probes 9..30 px along each of eight spokes. The two inner ones lie
        // in the long cell at the hub. This is the number the pinned probes gave.
        internal int? Points {get{
            if(!Cells.HasValue || Cells==0 || Spokes!=8)return null;
            return Cells.Value+(Cells.Value+PerSpoke-1)/PerSpoke;
        }}
        const int Sparse=12,Full=24;
        static double Level(int[] p,int w,HugeDial dial,double deg){
            double t=deg*Math.PI/180,sum=0;
            for(double r=14;r<=30;r++)sum+=HugeDial.Sample(p,w,dial.X+r*Math.Sin(t),dial.Y-r*Math.Cos(t),16)/17;
            return sum;
        }
        static int Count(int[] p,int w,HugeDial dial,out string reason){
            int spokes=CountSparse(p,w,dial,out reason);
            for(int n=Full;spokes==0 && n>Sparse;n--)if(IsDense(p,w,dial,n)){spokes=n;reason=null;}
            return spokes;
        }
        // More than twelve spokes leave no dark grid between them, only thin lines.
        // A line has half the light of its spokes, .77 at most with a hovered cell.
        // Where the charge ends, a line is still half of the lit side, but may be
        // brighter than the unlit one: at the top and on both sides of the spoke
        // that is partly lit.
        static bool IsDense(int[] p,int w,HugeDial dial,int spokes){
            double turn=360.0/spokes,first=Level(p,w,dial,0),last=first;
            int ends=0;
            for(int k=1;k<=spokes;k++){
                double next=k==spokes?first:Level(p,w,dial,k*turn),line=Level(p,w,dial,(k-.5)*turn);
                if(next<27 || line<10 || line>.6*Math.Max(last,next))return false;
                if(line>.8*Math.Min(last,next) && ++ends>3)return false;
                last=next;
            }
            return true;
        }
        // Spokes stand at 30 and more, lit or not, the grid between them at 13..21.
        static int CountSparse(int[] p,int w,HugeDial dial,out string reason){
            const int Steps=72;
            const double Turn=360.0/Steps;
            var level=new double[Steps];
            for(int k=0;k<Steps;k++)level[k]=Level(p,w,dial,k*Turn);
            reason="covered";
            if(level.Min()<10)return 0;
            int dark=Array.FindIndex(level,v=>v<27);
            if(dark<0)return 0;
            var middle=new List<double>();
            for(int k=0;k<Steps;k++){
                if(level[(dark+k)%Steps]<27)continue;
                int first=k;
                while(level[(dark+k)%Steps]>=27)k++;
                if(k-first>4)return 0;
                middle.Add(((dark+(first+k-1)/2.0)*Turn)%360);
            }
            reason=middle.Count==0?"no_spokes":"uneven_spokes";
            if(middle.Count<3 || middle.Count>Sparse)return 0;
            foreach(double at in middle){
                double off=at%(360.0/middle.Count);
                if(Math.Min(off,360.0/middle.Count-off)>4)return 0;
            }
            if(middle.Select(at=>(int)Math.Round(at*middle.Count/360)%middle.Count).Distinct().Count()!=middle.Count)return 0;
            reason=null;
            return middle.Count;
        }
        // Red minus blue of a lit cell grows from the hub to the rim.
        static readonly int[] warmFrom={3,14,36,52,80,82,80,95},warmTo={12,30,60,90,115,128,130,145};
        // Red beside the cell, 22.5 degrees off or half way to the next spoke. The
        // wheel is dark there.
        static double Beside(int[] p,int w,double x,double y,double s,double c,double radius,int spokes){
            double side=Math.PI/Math.Max(8,spokes),u=Math.Cos(side),v=Math.Sin(side);
            return Math.Max(HugeDial.Sample(p,w,x+radius*(s*u-c*v),y+radius*(c*u+s*v),16),
                HugeDial.Sample(p,w,x+radius*(s*u+c*v),y+radius*(c*u-s*v),16));
        }
        // Dense spokes leave no dark room beside a cell. The line behind it is 14 or
        // more darker than the cell on 1,390 frames, a plain window has no line. The
        // cells beyond that line went out before this one.
        static double Behind(int[] p,int w,double x,double y,double s,double c,double radius){
            double cell=0,line=255,behind=Math.Max(13.4,radius+1.4);
            for(double z=-.6;z<.61;z+=.3){
                cell=Math.Max(cell,HugeDial.Sample(p,w,x+(radius+z)*s,y+(radius+z)*c,16));
                line=Math.Min(line,HugeDial.Sample(p,w,x+(behind+z)*s,y+(behind+z)*c,16));
            }
            return cell-line;
        }
        static int State(int[] p,int w,double x,double y,double s,double c,int probe,int spokes){
            double r=0,g=0,b=0,radius=9.2+3*probe;
            for(int u=-2;u<=2;u++)for(int v=-2;v<=2;v++){
                double px=x+(radius+u*.5)*s-v*.5*c,py=y+(radius+u*.5)*c+v*.5*s;
                r+=HugeDial.Sample(p,w,px,py,16);g+=HugeDial.Sample(p,w,px,py,8);b+=HugeDial.Sample(p,w,px,py,0);
            }
            r/=25;g/=25;b/=25;
            // An unlit cell is grey, not black. Black is something on top of it.
            if(r>=28 && r<=58 && g>=28 && b>=28 && Math.Abs(r-g)<=6 && Math.Abs(r-b)<=8)
                // A plain grey window has no darker gaps between the spokes.
                return (spokes>Sparse?Behind(p,w,x,y,s,c,radius)>=8:
                    r-Beside(p,w,x,y,s,c,radius,spokes)>=15)?0:-1;
            return r>=110 && r<=190 && r>=g && g>=b && r-b>=warmFrom[probe] && r-b<=warmTo[probe]?1:-1;
        }
        internal static HugeCapacitor Read(int[] p,int w,HugeDial dial){
            if(dial==null)return new HugeCapacitor(0,null,"dial_unresolved");
            string reason;
            int spokes=Count(p,w,dial,out reason);
            if(spokes==0)return new HugeCapacitor(0,null,reason);
            int cells=0;
            bool started=false;
            for(int spoke=0;spoke<spokes;spoke++){
                double t=spoke*2*Math.PI/spokes,s=Math.Sin(t),c=-Math.Cos(t);
                int lit=0;
                bool ended=false;
                for(int probe=0;probe<=PerSpoke;probe++){
                    int state=State(p,w,dial.X,dial.Y,s,c,probe,spokes);
                    if(state<0)return new HugeCapacitor(spokes,null,"covered");
                    if(state==0)ended=true;
                    else if(ended)return new HugeCapacitor(spokes,null,"uneven_cells");
                    else lit++;
                }
                // One probe of the long cell cannot differ from the other.
                if(lit==1 || (started && lit<=PerSpoke))return new HugeCapacitor(spokes,null,"uneven_cells");
                if(lit>0){started=true;cells+=lit-1;}
            }
            return new HugeCapacitor(spokes,cells,cells<Verified*spokes*PerSpoke?"capacitor_scale_unverified":null);
        }
        // The charge of a capsule is not the charge of the ship.
        internal HugeCapacitor Hide(){return new HugeCapacitor(Spokes,null,"capsule");}
        static double? Round(double? v){return v.HasValue?(double?)Math.Round(v.Value,1):null;}
        internal object Report(){
            return new {pct=Round(Pct),plusMinus=Round(Precision),reason=Reason,
                cellsPct=Round(CellsPct),cells=Cells,cellsTotal=Spokes==0?(int?)null:Total,spokes=Spokes==0?(int?)null:Spokes};
        }
    }
}
#endif
