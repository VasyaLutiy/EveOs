#if DSCAN
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace EveOS {
    // One look of a module in the bank, 9 x 9 blocks of RGB. A working module
    // keeps its picture while the disc behind it pulses from grey to blue. With
    // the bright phase given too, every moment between them is the same module.
    internal sealed class ModuleIcon {
        internal readonly string Module;
        internal readonly byte[] Idle,Glow;
        // The plate with the number of charges changes and is left out.
        readonly bool charges;
        // Signatures of the classic HUD differ in scale and need more room.
        readonly bool classic;
        internal ModuleIcon(string module,byte[] idle){Module=module;Idle=idle;classic=true;}
        internal ModuleIcon(string module,byte[] idle,byte[] glow,bool counted){
            Module=module;Idle=idle;Glow=glow;charges=counted;
        }
        bool Skip(int block){return charges && block/9>=6 && Math.Abs(block%9-4)<=2;}
        // Check both colour error and spatial correlation. A dim, almost
        // uniform patch can otherwise resemble the darker cloak template.
        internal bool Fits(int[] seen){
            double bright=0;
            if(Glow!=null){
                double along=0,length=0;
                for(int i=0;i<seen.Length;i++){
                    if(Skip(i/3))continue;
                    double step=Glow[i]-Idle[i];
                    along+=(seen[i]-Idle[i])*step;length+=step*step;
                }
                bright=length==0?0:Math.Max(-.25,Math.Min(1.25,along/length));
            }
            int n=0,unreliable=0;
            double error=0,a=0,b=0,aa=0,bb=0,ab=0;
            for(int block=0;block<81;block++){
                if(Skip(block))continue;
                double off=0;
                for(int i=3*block;i<3*block+3;i++){
                    double actual=seen[i],expected=Glow==null?Idle[i]:Idle[i]+bright*(Glow[i]-Idle[i]);
                    n++;off+=Math.Abs(actual-expected);
                    a+=actual;b+=expected;aa+=actual*actual;bb+=expected*expected;ab+=actual*expected;
                }
                if(off>3*75 && ++unreliable>4)return false;
                error+=off;
            }
            double norm=(n*aa-a*a)*(n*bb-b*b);
            return error<=(classic?26:16)*n && norm>0 && n*ab-a*b>=(classic?.90:.94)*Math.Sqrt(norm);
        }
    }

    // A passive observation, deliberately separate from ShipHud's calibrated HP,
    // capacitor and module fields. The position is in client pixels, not desktop pixels.
    internal sealed class HugeHud {
        const int W=184,H=184,Cx=W/2,Cy=H/2;
        internal static readonly Rectangle Region=new Rectangle(845-Cx,888-Cy,W,H);
        internal readonly Point Center;
        // The speed display sits to the lower left of the Huge dial. Only use
        // this as a crop hint. Occlusion and the speed itself require observation.
        internal Rectangle SpeedDisplay {get{return new Rectangle(Center.X-144,Center.Y+42,64,52);}}
        internal readonly double? ShieldArc;
        internal readonly int? Lit;
        internal readonly string[] Arcs;
        internal readonly Slot MwdSlot, CloakSlot;
        internal readonly bool CompleteBank;
        internal readonly HugeGauge ShieldGauge,ArmorGauge,HullGauge;
        internal readonly HugeCapacitor Charge;
        // "ship", "capsule", or null when nothing on this frame tells them apart.
        internal readonly string Vessel;
        internal readonly HugeRing Ring;
        readonly Rectangle visibleBank;
        readonly Dictionary<string,Slot> modules;

        HugeHud(Point center,int[] pixels,HugeDial dial,Func<PointF,HugeTooltip> text,bool slots,Dictionary<string,Slot> found,Slot missing,Rectangle visible){
            Center=center;
            modules=found;unseen=missing;
            MwdSlot=Module("mwd");CloakSlot=Module("cloak");visibleBank=visible;CompleteBank=visible==Bank;
            Ring=HugeRing.Find(pixels,W,dial);
            Charge=HugeCapacitor.Read(pixels,W,dial);
            // The capsule has four spokes, and so has a small ship. But it has no
            // module slots, and its layers are always in the same proportion.
            // Slots alone would not do: a ship loses them a second before its HUD.
            Vessel=slots || Charge.Spokes>4 || Ring!=null && Ring.Checked?"ship":
                Ring!=null && Ring.Pod && (Charge.Spokes==4 || Ring.Whole && Charge.Spokes==0)?"capsule":null;
            bool capsule=Vessel=="capsule";
            if(capsule)Charge=Charge.Hide();
            string blocked=capsule?"capsule":dial==null?"dial_unresolved":Ring==null?"dividers_unseen":
                Vessel==null && Ring.Pod?"vessel_unknown":null;
            ShieldGauge=HugeGauge.Shield(pixels,W,dial,Ring,blocked,text);
            ArmorGauge=HugeGauge.Armor(pixels,W,dial,Ring,blocked,text);
            HullGauge=HugeGauge.Hull(pixels,W,dial,Ring,blocked,text);
            // The pinned probes read only the sessions with the dial at one
            // place. Where both see the wheel they give the same number.
            // They take the empty place of a missing spoke for an unlit one.
            Lit=Read(pixels,out Arcs)??Charge.Points;
            if(dial!=null && Charge.Spokes!=8)Lit=null;
            if(capsule){
                Arcs=new[]{"unknown","unknown","unknown"};Lit=null;
                return;
            }
            if(blocked!=null || !Ring.Checked){
                // The pinned masks below know one fit. On another one they take
                // shield for armour.
                Arcs=new[]{Name(ShieldGauge),Name(ArmorGauge),Name(HullGauge)};
                ShieldArc=ShieldGauge.White;
                return;
            }
            // The pixel count fails while the lost part is a sliver or armour is
            // damaged. The measured line then gives the same white share.
            ShieldArc=Shield(pixels,Arcs)??WhiteShare(ShieldGauge.ArcPct);
            Arcs[0]=!ShieldArc.HasValue?"unknown":ShieldArc.Value<100?"red_visible":"white";
        }
        static string Name(HugeGauge layer){return !layer.White.HasValue?"unknown":layer.White<100?"red_visible":"white";}

        internal object Report(HugeFit fit=null){
            return new {observationOnly=true,vessel=Vessel,centerX=Center.X,centerY=Center.Y,
                shieldArcWhitePct=ShieldArc.HasValue?(int?)Math.Round(ShieldArc.Value):null,
                capacitorLit=Lit,capacitorProbes=64,topArc=Arcs[0],leftArc=Arcs[1],bottomArc=Arcs[2],
                defence=new {shield=ShieldGauge.Report(),armor=ArmorGauge.Report(),hull=HullGauge.Report()},
                ring=Ring==null?null:Ring.Report(fit),
                capacitor=Charge.Report(),
                modules=new {completeBank=CompleteBank,mwd=MwdSlot.Report(),cloak=CloakSlot.Report()}};
        }

        readonly Slot unseen;
        internal Slot Module(string name){
            Slot slot;
            return modules.TryGetValue(name,out slot)?slot:unseen;
        }
        // The module identified in this slot. Null is no evidence of an empty one.
        internal string At(string slot){
            return modules.Where(m=>m.Value.Name==slot).Select(m=>m.Key).SingleOrDefault();
        }
        // Every module that was identified, and its slot.
        internal Dictionary<string,string> Identified {get{
            return modules.Where(m=>m.Value.Center.HasValue).ToDictionary(m=>m.Key,m=>m.Value.Name);
        }}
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
        // Fixed client coordinates, the same on every ship so far. The middle row is staggered.
        // Never pad a clipped icon with guessed pixels. Only claim what was visible.
        const int FirstX=981,Pitch=54,Columns=4,Radius=13,Outer=24;
        static readonly int[] RowY={836,889,941};
        static readonly string[] RowNames={"upper","middle","lower"};
        internal static readonly Rectangle Bank=Rectangle.FromLTRB(FirstX-Outer,RowY[0]-Outer,
            FirstX+Pitch*(Columns-1)+Pitch/2+Outer+1,RowY[2]+Outer+1);
        static Point Position(int row,int col){
            return new Point(FirstX+Pitch*col+(row==1?Pitch/2:0),RowY[row]);
        }
        internal static Point? SlotCenter(string name){
            for(int row=0;row<RowY.Length;row++)for(int col=0;col<Columns;col++)
                if(name==RowNames[row]+"-"+(col+1))return Position(row,col);
            return null;
        }
        // Coverage refers to the entire indicator, including the outer ring.
        // A covered area can still contain an overlay or an unrecognised icon.
        internal string MiddleVisibility(int number){
            if(number<1 || number>Columns)return "unsupported";
            var p=Position(1,number-1);
            var box=new Rectangle(p.X-Outer,p.Y-Outer,2*Outer+1,2*Outer+1);
            return visibleBank.Contains(box)?"visible":visibleBank.IntersectsWith(box)?"partial":"unseen";
        }
        // Any module in the first column, whatever its icon: a dark disc with a dark
        // rim and a bright picture in it, 325 and more of 529 pixels. The menu strip
        // of the capsule stands further right. A window with text has under 120.
        static bool AnySlot(int[] bank){
            for(int row=0;row<RowY.Length;row++){
                var at=Position(row,0);
                int edge=0,ink=0;
                for(int j=-Outer;j<=Outer;j++)for(int i=-Outer;i<=Outer;i++){
                    int rr=i*i+j*j;
                    if(rr>Outer*Outer || rr>169 && rr<22*22)continue;
                    int c=bank[(at.Y-Bank.Y+j)*Bank.Width+at.X-Bank.X+i],r=(c>>16)&255,g=(c>>8)&255,b=c&255;
                    if(rr<=169){if(Math.Max(r,Math.Max(g,b))>70)ink++;}
                    else if(Math.Max(r,Math.Max(g,b))<60)edge++;
                }
                if(edge>=240 && ink>=200)return true;
            }
            return false;
        }
        static Dictionary<string,Slot> FindSlots(int[] pixels,Rectangle area,ModuleIcon[] icons){
            var found=new Dictionary<string,Slot>();
            for(int row=0;row<RowY.Length;row++)for(int col=0;col<Columns;col++){
                var point=Position(row,col);
                int x=point.X,y=point.Y;
                if(!area.Contains(x-Radius,y-Radius) || !area.Contains(x+Radius,y+Radius))continue;
                var seen=Blocks(pixels,area.Width,x-area.X,y-area.Y);
                foreach(string module in icons.Where(i=>i.Fits(seen)).Select(i=>i.Module).Distinct())
                    found[module]=found.ContainsKey(module)?new Slot("ambiguous_icon"):
                        new Slot(RowNames[row]+"-"+(col+1),point);
            }
            // One slot never identifies two modules.
            foreach(var name in found.Where(f=>f.Value.Center.HasValue).GroupBy(f=>f.Value.Name)
                .Where(g=>g.Count()>1).SelectMany(g=>g.Select(f=>f.Key)).ToArray())
                found[name]=new Slot("conflicting_icons");
            return found;
        }
        // A countdown masks the very icon we would otherwise use to locate it.
        // Keep only per-position evidence. ShipEvents owns continuity and identity.
        internal enum Marker { Unknown, Idle, Cycle, Countdown, CloakGlow }
        readonly Dictionary<Point,Marker> markers=new Dictionary<Point,Marker>();
        internal Marker MarkerAt(Point position){
            Marker mark;
            return markers.TryGetValue(position,out mark)?mark:Marker.Unknown;
        }
        // Single-frame evidence requires the actual icon. Only ShipEvents may
        // associate a briefly obscured position with an earlier observation.
        internal string IconState(Slot slot){
            if(!CompleteBank || !slot.Center.HasValue)return "unknown";
            var mark=MarkerAt(slot.Center.Value);
            if(mark==Marker.Idle)return "inactive";
            if(mark==Marker.Cycle || (slot==CloakSlot && mark==Marker.CloakGlow))return "active";
            return "unknown";
        }
        // One module by its slot, whatever its icon is.
        internal static Marker Mark(Bitmap image,Rectangle clientArea,string slot){
            var center=SlotCenter(slot);
            if(!center.HasValue || image.Size!=clientArea.Size)return Marker.Unknown;
            var p=center.Value;
            var box=new Rectangle(p.X-Outer,p.Y-Outer,2*Outer+1,2*Outer+1);
            return clientArea.Contains(box)?Measure(CopyPixels(image,clientArea,box),box.Width,Outer*box.Width+Outer):Marker.Unknown;
        }
        // Its picture, for a caller that needs no gauges. Null when no single
        // module fits, and that is no evidence of an empty slot.
        internal static string ModuleIn(Bitmap image,Rectangle clientArea,string slot,ModuleIcon[] icons){
            var center=SlotCenter(slot);
            if(!center.HasValue || image.Size!=clientArea.Size)return null;
            var p=center.Value;
            var box=new Rectangle(p.X-Radius,p.Y-Radius,2*Radius+1,2*Radius+1);
            if(!clientArea.Contains(box))return null;
            var seen=Blocks(CopyPixels(image,clientArea,box),box.Width,Radius,Radius);
            var fits=icons.Where(i=>i.Fits(seen)).Select(i=>i.Module).Distinct().ToArray();
            return fits.Length==1?fits[0]:null;
        }
        static Marker Measure(int[] pixels,int stride,int center){
            int top=0,hover=0,red=0,mask=0,ink=0,dark=0,rim=0,edge=0,lit=0,plate=0;
            for(int j=-Outer;j<=Outer;j++)for(int i=-Outer;i<=Outer;i++){
                int rr=i*i+j*j;
                if(rr>=25*25)continue;
                int c=pixels[center+j*stride+i],r=(c>>16)&255,g=(c>>8)&255,b=c&255;
                if(b>115 && b-r>30 && g-r>20){
                    if(j<=-20 && Math.Abs(i)<=4)top++;
                    if(i<=-20 && Math.Abs(j)<=4)hover++;
                }
                if(rr>=13*13 && rr<=19*19 && r>98 && r-g>45)red++;
                if(Math.Abs(i)<=8 && Math.Abs(j)<=10){
                    if(r<25 && g<25 && b<25)mask++;
                    if(r>125 && g>125 && b>125)ink++;
                }
                if(rr>=17*17 && rr<=20*20){
                    if(g<65)dark++;
                    if(b-r>20 && b>90)lit++;
                }
                if(rr>=22*22){
                    if(g>115 && Math.Abs(g-r)<35 && Math.Abs(b-g)<35){
                        rim++;
                        // Here stands the plate with the number of grouped weapons.
                        // A cycle arc begins at the top and passes the right side first.
                        if(i<=-13 && j>=5)plate++;
                    }
                    if(g<55)edge++;
                }
            }
            // The red sector, dark timer plate and digit must coincide.
            if(red>=220 && mask>=200 && ink>=5)return Marker.Countdown;
            if(red>20 || hover>=6 || mask>=60)return Marker.Unknown;
            if(top>=12 && dark<110 && (rim>=16 || lit>=90))return Marker.Cycle;
            // The steady phase of a cloak has a dark outer rim and no white
            // cycle arc. A small cyan mark alone is insufficient.
            if(top>=12 && dark<80 && edge>=320 && rim<=5)return Marker.CloakGlow;
            if(top<=2 && dark>=260 && edge>=320 && rim-plate<=5)return Marker.Idle;
            return Marker.Unknown;
        }
        static int[] Blocks(int[] pixels,int stride,int x,int y){
            var seen=new int[243];
            int n=0;
            for(int j=-12;j<=12;j+=3)for(int i=-12;i<=12;i+=3){
                int r=0,g=0,blue=0;
                for(int dy=-1;dy<=1;dy++)for(int dx=-1;dx<=1;dx++){
                    int c=pixels[(y+j+dy)*stride+x+i+dx];
                    r+=(c>>16)&255;g+=(c>>8)&255;blue+=c&255;
                }
                seen[n++]=r/9;seen[n++]=g/9;seen[n++]=blue/9;
            }
            return seen;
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
        internal static HugeHud TryRead(Bitmap image,Rectangle clientArea,int dpi,params ModuleIcon[] icons){
            if(dpi!=120 || !clientArea.Contains(Region) || image.Size!=clientArea.Size)return null;
            var pixels=CopyPixels(image,clientArea,Region);
            PointF middle;
            var c=HudLocator.Find(pixels,W,H,out middle);
            // Keep masks pinned. Do not follow a tooltip or a moved panel.
            // On recorded frames the middle sits at -1.5..0.5, -0.25..0.5 from
            // the pinned centre. A black scene gives -1.4, a nebula about -1.
            var dial=HugeDial.Find(pixels,W);
            // The locator needs white armour and hull and trips over a tooltip.
            // The white ring that is left still fixes the dial within a pixel.
            bool placed=!c.IsEmpty && Math.Abs(middle.X-Cx+.5)<=1.3 && Math.Abs(middle.Y-Cy-.25)<=1.05;
            if(!placed && dial==null)return null;
            if(c.IsEmpty)c=new Point(Cx,Cy);
            c=new Point(Math.Max(Cx-1,Math.Min(Cx+1,c.X)),Math.Max(Cy-1,Math.Min(Cy+1,c.Y)));
            c.Offset(Region.Location);
            Func<PointF,HugeTooltip> text=anchor=>{
                var box=HugeTooltip.Area(anchor);
                return clientArea.Contains(box)?HugeTooltip.Read(CopyPixels(image,clientArea,box),box.Width,box.Height,anchor):
                    HugeTooltip.Outside;
            };
            var visible=Rectangle.Intersect(clientArea,Bank);
            bool slots=visible==Bank && AnySlot(CopyPixels(image,clientArea,Bank));
            if(visible.Width<=0 || visible.Height<=0 || icons.Length==0)
                return new HugeHud(c,pixels,dial,text,slots,new Dictionary<string,Slot>(),
                    new Slot(icons.Length==0?"icons_not_requested":"bank_incomplete"),Rectangle.Empty);
            var bank=CopyPixels(image,clientArea,visible);
            var hud=new HugeHud(c,pixels,dial,text,slots,FindSlots(bank,visible,icons),
                new Slot(visible==Bank?"icon_unverified":"bank_incomplete"),visible);
            if(hud.CompleteBank){
                for(int row=0;row<RowY.Length;row++)for(int col=0;col<Columns;col++){
                    var point=Position(row,col);
                    int index=(point.Y-visible.Top)*visible.Width+point.X-visible.Left;
                    hud.markers[point]=Measure(bank,visible.Width,index);
                }
            }
            return hud;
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
            if(arcs.Count(a=>a!="unknown")<2)return null;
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
        static double? WhiteShare(double? pct){
            if(!pct.HasValue)return null;
            // Same limits as the mask above. .853 degrees make one percent.
            double angle=45-.853*(100-pct.Value);
            return pct>=100?100:Math.Max(0,Math.Min(100,100*(angle+41.15)/(43.91+41.15)));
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
