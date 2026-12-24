#if DSCAN
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace EveOS {
    // A passive observation, deliberately separate from ShipHud's calibrated HP,
    // capacitor and module fields. The position is in client pixels, not desktop pixels.
    internal sealed class HugeHud {
        const int W=184,H=184,Cx=W/2,Cy=H/2;
        internal static readonly Rectangle Region=new Rectangle(845-Cx,888-Cy,W,H);
        internal readonly Point Center;
        internal readonly double? ShieldArc;
        internal readonly int? Lit;
        internal readonly string[] Arcs;
        internal readonly Slot MwdSlot, CloakSlot;
        internal readonly bool CompleteBank;

        HugeHud(Point center,int[] pixels,Slot mwd,Slot cloak,bool complete){
            Center=center;
            MwdSlot=mwd;CloakSlot=cloak;CompleteBank=complete;
            Lit=Read(pixels,out Arcs);
            ShieldArc=Shield(pixels,Arcs);
            Arcs[0]=!ShieldArc.HasValue?"unknown":ShieldArc.Value<100?"red_visible":"white";
        }

        internal object Report(){
            return new {observationOnly=true,centerX=Center.X,centerY=Center.Y,
                shieldArcWhitePct=ShieldArc.HasValue?(int?)Math.Round(ShieldArc.Value):null,
                capacitorLit=Lit,capacitorProbes=64,topArc=Arcs[0],leftArc=Arcs[1],bottomArc=Arcs[2],
                modules=new {completeBank=CompleteBank,mwd=MwdSlot.Report(),cloak=CloakSlot.Report()}};
        }

        // The bank moves relative to the classic gauges. Its icons retain the
        // original 9 x 9 RGB signatures. No shortcut or activity is inferred.
        internal sealed class Slot {
            internal readonly string Name,Reason;
            internal readonly Point? Center;
            internal Slot(string reason){Reason=reason;}
            internal Slot(string name,Point center){Name=name;Center=center;}
            internal object Report(){
                return new {status=Center.HasValue?"identified":"unknown",slot=Name,
                    x=Center.HasValue?(int?)Center.Value.X:null,y=Center.HasValue?(int?)Center.Value.Y:null,
                    reason=Reason};
            }
        }
        // Fixed client coordinates for Astero-317. The middle row is staggered.
        // Never pad a clipped icon with guessed pixels. Only claim what was visible.
        const int FirstX=981,Pitch=54,Columns=4,Radius=13;
        static readonly int[] RowY={836,889,941};
        static readonly string[] RowNames={"upper","middle","lower"};
        internal static readonly Rectangle Bank=Rectangle.FromLTRB(FirstX-Radius,RowY[0]-Radius,
            FirstX+Pitch*(Columns-1)+Pitch/2+Radius+1,RowY[2]+Radius+1);
        static Slot FindSlot(int[] pixels,Rectangle area,byte[] icon){
            Slot found=null;
            for(int row=0;row<RowY.Length;row++)for(int col=0;col<Columns;col++){
                int x=FirstX+Pitch*col+(row==1?Pitch/2:0),y=RowY[row];
                if(!area.Contains(x-Radius,y-Radius) || !area.Contains(x+Radius,y+Radius))continue;
                if(!Matches(pixels,area.Width,x-area.X,y-area.Y,icon))continue;
                if(found!=null)return new Slot("ambiguous_icon");
                found=new Slot(RowNames[row]+"-"+(col+1),new Point(x,y));
            }
            return found??new Slot(area==Bank?"icon_unverified":"bank_incomplete");
        }
        // Check both colour error and spatial correlation. A dim, almost
        // uniform patch can otherwise resemble the darker cloak template.
        static bool Matches(int[] pixels,int stride,int x,int y,byte[] icon){
            int n=0,error=0,unreliable=0;
            double a=0,b=0,aa=0,bb=0,ab=0;
            for(int j=-12;j<=12;j+=3)for(int i=-12;i<=12;i+=3){
                int r=0,g=0,blue=0;
                for(int dy=-1;dy<=1;dy++)for(int dx=-1;dx<=1;dx++){
                    int c=pixels[(y+j+dy)*stride+x+i+dx];
                    r+=(c>>16)&255;g+=(c>>8)&255;blue+=c&255;
                }
                int block=0;
                for(int k=0;k<3;k++){
                    int actual=(k==0?r:k==1?g:blue)/9,expected=icon[n++];
                    block+=Math.Abs(actual-expected);
                    a+=actual;b+=expected;aa+=actual*actual;bb+=expected*expected;ab+=actual*expected;
                }
                if(block>3*75 && ++unreliable>4)return false;
                error+=block;
                if(error>26*icon.Length)return false;
            }
            double norm=(n*aa-a*a)*(n*bb-b*b);
            return norm>0 && n*ab-a*b>=.90*Math.Sqrt(norm);
        }
        static int[] CopyPixels(Bitmap image,Rectangle clientArea,Rectangle box){
            box.Offset(-clientArea.X,-clientArea.Y);
            int[] pixels=new int[box.Width*box.Height];
            var data=image.LockBits(box,ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
            try{
                for(int y=0;y<box.Height;y++)
                    Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),pixels,y*box.Width,box.Width);
            }finally{image.UnlockBits(data);}
            return pixels;
        }
        internal static HugeHud TryRead(Bitmap image,Rectangle clientArea,int dpi,byte[] mwd=null,byte[] cloak=null){
            if(dpi!=120 || !clientArea.Contains(Region) || image.Size!=clientArea.Size)return null;
            var pixels=CopyPixels(image,clientArea,Region);
            var c=HudLocator.Find(pixels,W,H);
            // Keep masks pinned. Do not follow a tooltip or a moved panel.
            if(Math.Abs(c.X-Cx)>1 || Math.Abs(c.Y-Cy)>1)return null;
            c.Offset(Region.Location);
            var visible=Rectangle.Intersect(clientArea,Bank);
            if(visible.Width<=0 || visible.Height<=0 || mwd==null || cloak==null){
                var missing=new Slot(mwd==null || cloak==null?"icons_not_requested":"bank_incomplete");
                return new HugeHud(c,pixels,missing,missing,false);
            }
            var bank=CopyPixels(image,clientArea,visible);
            var propulsion=FindSlot(bank,visible,mwd);
            var masking=FindSlot(bank,visible,cloak);
            if(propulsion.Center.HasValue && propulsion.Center==masking.Center)
                propulsion=masking=new Slot("conflicting_icons");
            return new HugeHud(c,pixels,propulsion,masking,visible==Bank);
        }
        static int Index(int deg,int radius){
            double a=deg*Math.PI/180;
            int x=(int)Math.Floor(Cx+radius*Math.Cos(a)+1e-6);
            int y=(int)Math.Floor(Cy+1+radius*Math.Sin(a)+1e-6);
            return y*W+x;
        }
        // Require a bright line with darker material on BOTH sides.
        // Red is evidence of colour only. An obscured sector is never damage.
        static string Arc(int[] p,int middle){
            int white=0,red=0;
            for(int deg=middle-41;deg<=middle+41;deg++){
                int w=0,r=0;
                for(int radius=72;radius<=74;radius++){
                    var c=Color.FromArgb(p[Index(deg,radius)]);
                    if(c.G>175 && Math.Abs(c.R-c.G)<35 && Math.Abs(c.B-c.G)<35)w++;
                    if(c.R>115 && c.R-c.G>50 && c.R-c.B>40)r++;
                }
                if(r>=2)red++;
                if(w>=2 && Color.FromArgb(p[Index(deg,66)]).G<110 &&
                   Color.FromArgb(p[Index(deg,80)]).G<120)white++;
            }
            return red>=2?"red_visible":white>=81?"white":"unknown";
        }
        // Eight rays, eight samples per ray. The value is a visible count, not an HP/GJ reading.
        static int? Capacitor(int[] p){
            int lit=0;
            for(int ray=0;ray<8;ray++){
                bool ended=false;
                for(int radius=9;radius<=30;radius+=3){
                    var c=Color.FromArgb(p[Index(45*ray,radius)]);
                    if(c.R>=110 && c.G>=60 && c.R>=c.G && c.G>=c.B &&
                       (radius<=12 || c.R-c.B>=25)){
                        if(ended)return null;
                        lit++;
                    }else if(c.R>=20 && c.R<=80 && Math.Abs(c.R-c.G)<12 && Math.Abs(c.R-c.B)<12){
                        ended=true;
                    }else return null;
                }
            }
            return lit==0?(int?)null:lit;
        }
        static int? Read(int[] p,out string[] arcs){
            arcs=new[]{Arc(p,-90),Arc(p,180),Arc(p,90)};
            if(arcs.Count(a=>a=="white")<2)return null;
            return Capacitor(p);
        }
        // Native full-white reference only defines the arc geometry. No percentages
        // or frames from a damage run are used to set the endpoints.
        sealed class Sample {
            internal int index;
            internal double angle,radius;
        }
        static readonly Sample[] mask=Mask();
        static readonly Sample[] innerMask=mask.Where(s=>s.radius<73).ToArray();
        static readonly Sample[] outerMask=mask.Where(s=>s.radius>=73).ToArray();
        static Sample[] Mask(){
            var samples=new List<Sample>();
            for(int y=Cy-78;y<Cy;y++)for(int x=Cx-78;x<Cx+78;x++){
                double dx=x+.5-Cx,up=Cy+.5-y;
                double radius=Math.Sqrt(dx*dx+up*up);
                if(radius<70.5 || radius>75.5 || Math.Abs(dx)>=up)continue;
                int index=y*W+x;
                // Angular limits of the bright strip on the full-white calibration
                // frame G, measured from vertical. Exclude both edge dividers.
                double angle=Math.Atan2(dx,up);
                if(angle>=-41.15*Math.PI/180 && angle<=43.91*Math.PI/180)
                    samples.Add(new Sample{index=index,radius=radius,angle=angle});
            }
            return samples.OrderBy(s=>s.angle).ToArray();
        }
        // Fit one boundary, white on the left and red on the right. Missing pixels
        // are not evidence of damage. Reject dark overlays and disconnected patches.
        static double? Boundary(int[] p,Sample[] points){
            int white=0,red=0,unknown=0;
            var votes=new int[points.Length];
            for(int i=0;i<points.Length;i++){
                var c=Color.FromArgb(p[points[i].index]);
                if(c.G>=180 && Math.Abs(c.R-c.G)<36 && Math.Abs(c.B-c.G)<36){white++;votes[i]=1;}
                else if(c.R>=90 && c.R-c.G>42 && c.R-c.B>38){red++;votes[i]=-1;}
                else unknown++;
            }
            if(unknown>points.Length*.02 || white==0)return null;
            if(red==0)return unknown<=points.Length*.005?(double?)100:null;
            if(red<2)return null;
            int errors=white,best=errors,split=0;
            for(int i=0;i<votes.Length;i++){
                errors-=votes[i];
                if(errors<best){best=errors;split=i+1;}
            }
            if(best>points.Length*.01 || split==0 || split==votes.Length)return null;
            double start=points[0].angle,end=points[points.Length-1].angle;
            double edge=(points[split-1].angle+points[split].angle)/2;
            return 100*(edge-start)/(end-start);
        }
        static double? Shield(int[] p,string[] arcs){
            if(arcs[0]=="unknown" || arcs[1]!="white" || arcs[2]!="white")return null;
            double? inner=Boundary(p,innerMask);
            double? outer=Boundary(p,outerMask);
            if(!inner.HasValue || !outer.HasValue || Math.Abs(inner.Value-outer.Value)>3)return null;
            return Boundary(p,mask);
        }
    }
}
#endif
