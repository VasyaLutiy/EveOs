#if DSCAN
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    sealed class HudProfile
    {
        internal sealed class Icon
        {
            internal readonly int X,Y;
            internal readonly byte[] Rgb;
            internal Icon(Icon icon,int x){X=x;Y=icon.Y;Rgb=icon.Rgb;}
            internal Icon(Map m)
            {
                m.Only("x y rgb");
                X=m.Num("x",-360,360); Y=m.Num("y",-160,64);
                Rgb=Convert.FromBase64String((string)m.Get("rgb"));
                if(Rgb.Length!=243) throw new ArgumentException("invalid_icon");
            }
        }
        internal readonly Icon Cloak,Mwd,AlternateMwd,Launcher;
        internal readonly string MwdSlot,CloakSlot;
        internal readonly ModuleIcon[] Icons;
        internal readonly int Offset,Bottom,CapLow,CapClear,ArmorLow,ArmorClear;
        internal readonly string Name;
        internal HudProfile(Map m)
        {
            Name=m.Str("profile");
            Offset=m.Num("offsetX",-4000,4000); Bottom=m.Num("bottom",40,4000);
            CapLow=m.Num("capLow",0,99); CapClear=m.Num("capClear",CapLow+1,100);
            ArmorLow=m.Num("armorLow",0,99); ArmorClear=m.Num("armorClear",ArmorLow+1,100);
            Cloak=new Icon(m.Get("cloak").AsMap()); Mwd=new Icon(m.Get("mwd").AsMap());
            AlternateMwd=new Icon(Mwd,m.Num("alternateMwdX",-360,360,Mwd.X));
            Launcher=new Icon(m.Get("launcher").AsMap());
            // Huge looks for these as well. A new module needs an entry in the
            // profile, no code. One module may have several looks: a capacitor
            // booster shows its charge while loaded and itself while working.
            var icons=new System.Collections.Generic.List<ModuleIcon>{
                new ModuleIcon("mwd",Mwd.Rgb),new ModuleIcon("cloak",Cloak.Rgb)};
            if(m.ContainsKey("hugeIcons"))foreach(var item in m.Items("hugeIcons",32)){
                var look=item.AsMap();
                look.Only("module idle glow charges");
                if(!System.Text.RegularExpressions.Regex.IsMatch(look.Str("module"),@"\A[a-z][a-z0-9_]{1,23}\z"))
                    throw new ArgumentException("invalid_icon");
                icons.Add(new ModuleIcon(look.Str("module"),Signature(look,"idle"),
                    look.ContainsKey("glow")?Signature(look,"glow"):null,Equals(look.Get("charges"),true)));
            }
            Icons=icons.ToArray();
            // Classic icon positions are calibrated independently of the keyboard fit.
            // An older HUD profile can still supply telemetry without authorizing a key.
            if(m.ContainsKey("classicSlots")){
                var positions=m["classicSlots"].AsMap();
                positions.Only("mwd cloak");
                MwdSlot=positions.Str("mwd");
                CloakSlot=positions.Str("cloak");
                if(!ClassicSlot(MwdSlot,"middle") || !ClassicSlot(CloakSlot,"upper"))
                    throw new ArgumentException("invalid_classic_slots");
            }
        }
        static byte[] Signature(Map look,string field){
            var rgb=Convert.FromBase64String((string)look.Get(field));
            if(rgb.Length!=243)throw new ArgumentException("invalid_icon");
            return rgb;
        }
        static bool ClassicSlot(string value,string row){
            return System.Text.RegularExpressions.Regex.IsMatch(value,@"\A"+row+@"-[1-4]\z");
        }
        internal static HudProfile Load()
        {
            var dir=new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            if(dir.Name.StartsWith("mouse-",StringComparison.OrdinalIgnoreCase)) dir=dir.Parent;
            return new HudProfile(Json.Parse(File.ReadAllText(Path.Combine(dir.Parent.FullName,"telemetry","Astero-317.json"))).AsMap());
        }
    }

    // Fit in profile coordinates, sampling only local HUD pixels.
    sealed class ShipHud
    {
        internal int? Shield,Armor,Hull,Cap;
        internal string Cloak="unknown",Mwd="unknown";
        internal HudProfile.Icon Propulsion;
        internal string ClassicMwdSlot,ClassicCloakSlot;
        internal bool Visible,Matched;
        internal HugeHud Huge;
        internal const string HugeReason="huge_hud_observation_only";
        internal int CenterX,CenterY;
        internal double Scale=1;
        internal string Reason="hud_unrecognized";
        internal string Confidence { get { return !Visible?"unknown":Matched && Cap.HasValue && Cloak!="unknown" && Mwd!="unknown"?"medium":"partial"; } }

        sealed class Pixels
        {
            readonly int[] rgb;
            readonly int width,height;
            int x,y;
            double scale=1;
            readonly int originX,originY;
            internal Pixels(Bitmap frame,int cx,int cy,HudProfile p)
            {
                int left=Math.Min(-76,Math.Min(p.Cloak.X,Math.Min(p.Mwd.X,p.Launcher.X))-28);
                int right=Math.Max(77,Math.Max(p.Cloak.X,Math.Max(p.Mwd.X,p.Launcher.X))+29);
                left=Math.Min(left,p.AlternateMwd.X-28);
                right=Math.Max(right,p.AlternateMwd.X+29);
                var box=Rectangle.Intersect(new Rectangle(0,0,frame.Width,frame.Height),
                    new Rectangle(cx+left-3,cy-190,right-left+6,305));
                originX=box.X;originY=box.Y;
                x=cx-box.X; y=cy-box.Y; width=box.Width; height=box.Height;
                rgb=new int[width*height];
                var data=frame.LockBits(box,ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
                try {
                    for(int row=0;row<height;row++)
                        Marshal.Copy(IntPtr.Add(data.Scan0,row*data.Stride),rgb,row*width,width);
                } finally { frame.UnlockBits(data); }
            }
            internal bool Contains(int i,int j,int r)
            {
                return x+Pixel(i-r)>=0 && y+Pixel(j-r)>=0 && x+Pixel(i+r)<width && y+Pixel(j+r)<height;
            }
            int Pixel(int offset){return scale==1?offset:(int)Math.Round(offset*scale);}
            Color At(int i,int j) { return Color.FromArgb(rgb[(y+Pixel(j))*width+x+Pixel(i)]); }
            internal bool Place(int cx,int cy,double ratio)
            {
                x=cx-originX;y=cy-originY;scale=ratio;
                return x+Pixel(-73)>=0 && x+Pixel(73)<width && y+Pixel(-73)>=0 && y+Pixel(30)<height;
            }
            // DPI gives a hypothesis, not proof of HUD scale. Locate the three
            // dark separators independently of capacitor level and module fit.
            internal int Contrast()
            {
                int score=0;
                for(int a=0;a<64;a++){
                    double t=(a+.5)*Math.PI/64,dx=Math.Cos(t),dy=-Math.Sin(t);
                    for(int r=50;r<=68;r+=9){
                        var line=At((int)Math.Floor(1+r*dx),(int)Math.Floor(r*dy));
                        var gap=At((int)Math.Floor(1+(r-5)*dx),(int)Math.Floor((r-5)*dy));
                        score+=line.R+line.G-gap.R-gap.G;
                    }
                }
                return score;
            }

            // Tick separators are dark even with a full tank. Classify angular
            // sectors from positive white/red evidence, never count black as damage.
            internal int? Ring(int radius)
            {
                int white=0,red=0,missing=0,run=0,edges=0,gaps=0;
                int last=0;
                for(int k=0;k<60;k++){
                    int w=0,r=0;
                    for(int a=0;a<5;a++){
                        double angle=(5*k+a+.5)*Math.PI/300;
                        double dx=Math.Cos(angle),dy=-Math.Sin(angle);
                        for(int t=-5;t<=2;t++){
                            if(t==-4 || t==-3) continue;
                            int q=radius+t;
                            var c=At((int)Math.Floor(1+q*dx),(int)Math.Floor(q*dy));
                            if(t==-5){if(c.G<95 && c.R<110) gaps++;continue;}
                            if(c.G>=138 && Math.Abs(c.R-c.G)<40 && Math.Abs(c.B-c.G)<45) w++;
                            if(c.R>=90 && c.R-c.G>52 && c.R-c.B>42) r++;
                        }
                    }
                    int state=w>=5 && w>r?1:r>=5 && r>w?-1:0;
                    if(state==0){missing++;if(++run>=3) return null;continue;}
                    run=0;
                    if(last!=0 && last!=state) edges++;
                    last=state;
                    if(state==1) white++;else red++;
                }
                if(gaps<152 || missing>4 || edges>2) return null;
                return (int)Math.Round(100.0*white/(white+red));
            }

            internal int? Capacitor()
            {
                // The reference has 8 spokes, each filled from the inside out.
                int lit=0,invalid=0,transitions=0,prev=-1;
                for(int i=0;i<8;i++){
                    double a=i*Math.PI/4;
                    int count=0;
                    for(int cell=0;cell<4;cell++){
                        int radius=10+5*cell,orange=0;
                        int px=(int)Math.Floor(1+radius*Math.Cos(a)),py=(int)Math.Floor(radius*Math.Sin(a));
                        for(int u=-1;u<=1;u++) for(int v=-1;v<=1;v++){
                            var c=At(px+u,py+v);
                            if(c.R>130 && c.G>68 && c.R-c.B>32 && c.R>=c.G && c.G>=c.B-5) orange++;
                        }
                        if(orange>=2){if(cell!=count) invalid++; count++;}
                    }
                    if(prev!=-1 && prev!=count) transitions++;
                    prev=count;lit+=count;
                }
                // An empty or obscured centre has no reliable zero reference.
                return lit==0 || invalid>1 || transitions>4 ? (int?)null:(int)Math.Round(lit*100.0/32);
            }

            // Mean absolute RGB error over a 9x9 grid of 3x3 averages.
            internal int Difference(HudProfile.Icon icon)
            {
                int cx=icon.X,cy=icon.Y;
                if(!Contains(cx,cy,13)) return 255;
                int n=0,error=0;
                for(int j=-12;j<=12;j+=3) for(int i=-12;i<=12;i+=3){
                    int r=0,g=0,b=0;
                    for(int u=-1;u<=1;u++) for(int v=-1;v<=1;v++){
                        var c=At(cx+i+u,cy+j+v);r+=c.R;g+=c.G;b+=c.B;
                    }
                    error+=Math.Abs(r/9-icon.Rgb[n++])+Math.Abs(g/9-icon.Rgb[n++])+Math.Abs(b/9-icon.Rgb[n++]);
                }
                return error/n;
            }
            internal string Activity(HudProfile.Icon icon,bool propulsion=false)
            {
                if(!Contains(icon.X,icon.Y,26)) return "unknown";
                int green=0,red=0,faint=0,left=0,right=0,lower=0;
                // Exclude the overload button at twelve o'clock.
                for(int j=-15;j<=25;j++) for(int i=-26;i<=26;i++){
                    int rr=i*i+j*j;
                    if(rr<19*19 || rr>26*26) continue;
                    var c=At(icon.X+i,icon.Y+j);
                    int tint=c.G-Math.Max(c.R,c.B);
                    if(tint>14) green++;
                    if(tint>=5) faint++;
                    if(c.R-Math.Max(c.G,c.B)>32){
                        red++;
                        if(i<-14)left++;
                        if(i>14)right++;
                        if(j>14)lower++;
                    }
                }
                // Require red on both sides and below the icon. A nearby red
                // button, a damage mark or a mixed halo is not a shutdown.
                if(propulsion && red>=200 && left>=35 && right>=35 && lower>=35 && green<40)
                    return "deactivating";
                if(red>55) return "unknown";
                return green>=85 || (propulsion && green>=55 && faint>=380)?"active":
                    green<=12 && faint<130?"inactive":"unknown";
            }
        }
        internal static ShipHud Read(Bitmap frame,HudProfile profile,int x,int y,int dpi=96)
        {
            return ReadArea(frame,profile,x,y,dpi,new Rectangle(Point.Empty,frame.Size),frame.Size);
        }
        internal static ShipHud ReadArea(Bitmap frame,HudProfile profile,int x,int y,int dpi,Rectangle area,Size client)
        {
            var h=ReadClassic(frame,profile,x,y,dpi);
            if(h.Matched || client.Width!=1920 || client.Height!=1008 || dpi!=120)return h;
            var huge=HugeHud.TryRead(frame,area,dpi,profile.Icons);
            if(huge==null)return h;
            // Geometry alone cannot establish a fit. A guarded module command
            // verifies its own slot separately. Keep classic motion gates closed.
            return new ShipHud{Huge=huge,Reason=HugeReason,CenterX=huge.Center.X-area.X,CenterY=huge.Center.Y-area.Y};
        }
        static ShipHud ReadClassic(Bitmap frame,HudProfile profile,int x,int y,int dpi)
        {
            var h=new ShipHud{CenterX=x,CenterY=y};
            if(x<0 || x>=frame.Width || y<0 || y>=frame.Height) return h;
            var p=new Pixels(frame,x,y,profile);
            if(p.Place(x,y,1)){
                Measure(p,profile,h);
                if(h.Visible)return h;
            }
            if(dpi<=96 || dpi>192)return h;
            double scale=96.0/dpi;
            int bottomShift=(int)Math.Round(profile.Bottom*(1-scale));
            int best=0,bx=x,by=y+bottomShift;
            for(int i=-2;i<=2;i++)for(int j=-2;j<=2;j++){
                if(!p.Place(x+i,y+bottomShift+j,scale))continue;
                int score=p.Contrast();
                if(score>best){best=score;bx=x+i;by=y+bottomShift+j;}
            }
            if(best>0 && p.Place(bx,by,scale)){
                Measure(p,profile,h);
                if(h.Visible){h.Scale=scale;h.CenterX=bx;h.CenterY=by;}
            }
            return h;
        }
        static void Measure(Pixels p,HudProfile profile,ShipHud h)
        {
            var shield=p.Ring(68);var armor=p.Ring(59);var hull=p.Ring(50);
            if(!shield.HasValue || !armor.HasValue || !hull.HasValue) return;
            h.Visible=true;h.Shield=shield;h.Armor=armor;h.Hull=hull;
            h.Reason="profile_mismatch";
            if(p.Difference(profile.Launcher)>28 || p.Difference(profile.Cloak)>22) return;
            bool first=p.Difference(profile.Mwd)<=26;
            bool alternate=profile.Mwd.X!=profile.AlternateMwd.X && p.Difference(profile.AlternateMwd)<=26;
            if(first==alternate)return;
            h.Propulsion=first?profile.Mwd:profile.AlternateMwd;
            // The alternate icon has only a telemetry anchor, no verified slot.
            h.ClassicMwdSlot=first?profile.MwdSlot:null;
            h.ClassicCloakSlot=profile.CloakSlot;
            h.Matched=true;
            h.Cap=p.Capacitor();
            // The blue badge above the HUD can outlast decloaking.
            // Only count positive evidence at the fitted module itself.
            h.Cloak=p.Activity(profile.Cloak);
            h.Mwd=p.Activity(h.Propulsion,true);
            h.Reason=h.Confidence=="partial"?"uncertain_indicator":null;
        }
    }
}
#endif
