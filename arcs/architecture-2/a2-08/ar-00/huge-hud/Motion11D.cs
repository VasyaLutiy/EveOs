#if !CAPTURE_ONLY || !HUGE_SHADOW || !TRIO_FIELD
#error Motion 11D measurements require the capture-only Shadow server.
#endif
using System;
using System.Drawing;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS {
    // Recompute the same counters from images when verifying a recording.
    sealed class MotionCounts {
        internal Map Last;
        internal int Paired,Consistent;
        readonly Dictionary<string,int> blockers=new Dictionary<string,int>();
        internal void Add(Map sample){
            Last=sample;
            Paired++;
            string fault=sample.Get("block") as string;
            if(fault==null){Consistent++;return;}
            int n;
            blockers.TryGetValue(fault,out n);
            blockers[fault]=n+1;
        }
        internal object Report(){
            return new {paired=Paired,consistent=Consistent,blockers,lastMotion=Last,inputEnabled=false};
        }
    }

    // This calibration does not issue a grant, create a CombatExecutor, or
    // substitute arc and capacitor samples for the trusted classic HUD fields.
    static partial class HugeBench {
        internal static readonly Rectangle ShipArea=new Rectangle(620,602,640,406);
        internal const int MotionReaderVersion=6;
        static readonly CombatReflex.Order Band=CombatReflex.Order.Parse(
            CombatReflex.Order.Astero("offline",TargetSelector.Target,"WE",15000,"band"),0);

        // Zero-mean correlation on the motion heading and numeric suffix only.
        sealed class Field {
            readonly double[] reference;
            readonly int width,height;
            internal Field(Raster source,int x,int y,int w,int h){
                width=w;height=h;
                reference=new double[w*h];
                for(int i=0;i<reference.Length;i++)reference[i]=source.G(x+i%w,y+i/w);
                double mean=reference.Average();
                double norm=Math.Sqrt(reference.Sum(v=>(v-mean)*(v-mean)));
                if(norm<100)throw new InvalidDataException("blank_motion_template");
                for(int i=0;i<reference.Length;i++)reference[i]=(reference[i]-mean)/norm;
            }
            internal double Score(Raster image,int x,int y){
                if(x<0 || y<0 || x+width>image.w || y+height>image.h)return 0;
                double dot=0,sum=0,squares=0;
                for(int j=0,i=0;j<height;j++){
                    int at=(j+y)*image.w+x;
                    for(int k=0;k<width;k++,i++){
                        int v=(image.p[at+k]>>8)&255;
                        dot+=reference[i]*v;sum+=v;squares+=v*v;
                    }
                }
                double norm=squares-sum*sum/reference.Length;
                return norm<10000?0:dot/Math.Sqrt(norm);
            }
            internal bool Near(Raster b,int x,int y,int dx,int dy,double threshold){
                for(int j=y-dy;j<=y+dy;j++)for(int i=x-dx;i<=x+dx;i++)
                    if(Score(b,i,j)>=threshold)return true;
                return false;
            }
        }
        sealed class Labels {
            internal readonly Field keep,orbit,nativeKeep,nativeOrbit,dash,three,zero,two,five,unit,kBody,mBody,approach;
            internal readonly Glyph metre,overviewZero;
            internal Labels(){
                using(var q=new Bitmap(FileName("motion/Approach","hud")))
                    approach=new Field(new Raster(q),159,58,134,28);
                metre=Unit("motion/Approach","panel",77,222,0,60);
                // Independent 30 km reference from 11D-2B. Keep the radial bank
                // unchanged for speed cells and all historical readers.
                using(var panel=new Bitmap(FileName("motion/Keep30Shift","panel"))){
                    var km=Split(new Raster(panel),31,222,42,15);
                    Require(Number(km)=="30","Overview zero reference");
                    overviewZero=km.Last();
                }
                using(var e=new Bitmap(FileName("U2","hud")))
                using(var w=new Bitmap(FileName("U3","hud"))){
                    var ship=new Raster(e);
                    keep=new Field(ship,133,44,188,24);
                    orbit=new Field(new Raster(w),188,65,80,24);
                }
                using(var e=new Bitmap(FileName("motion/N120","hud")))
                using(var w=new Bitmap(FileName("motion/N220","hud"))){
                    var native=new Raster(e);
                    dash=new Field(native,259,68,10,15);
                    three=new Field(native,274,68,9,15);
                    zero=new Field(native,283,68,9,15);
                    unit=new Field(native,299,68,20,15);
                    // Range-ring labels can cross the ascender above the baseline text.
                    kBody=new Field(native,299,72,8,10);
                    mBody=new Field(native,307,72,11,10);
                    nativeKeep=new Field(native,126,38,198,28);
                    nativeOrbit=new Field(new Raster(w),182,58,86,26);
                }
                using(var e=new Bitmap(FileName("motion/Keep25","hud"))){
                    var native=new Raster(e);
                    two=new Field(native,265,68,9,15);
                    five=new Field(native,274,68,9,15);
                }
            }
        }
        static readonly Lazy<Labels> labels=new Lazy<Labels>(()=>new Labels());
        // Calibrated Overview format d,ddd m. A fragment of km or a missing
        // thousands digit must never turn a distant object into a close threat.
        static int? Metres(Raster b,int row){
            var run=Split(b,31,row-7,64,15);
            if(run.Count!=6 || Math.Abs(run[0].x-44)>1 || Math.Abs(run[1].x-51)>1 ||
                run[1].w>3 || run[1].h>4 || run[1].y<row+1)return null;
            var unit=run[5];
            if(Math.Abs(unit.x-80)>1 || unit.w<8 || unit.w>10 || unit.h<6 || unit.h>8 ||
                unit.Similarity(labels.Value.metre)<.94)return null;
            int? m=ReadInteger(Cell(b,31,row,46,false,73,labels.Value.overviewZero));
            return m>=1000 && m<10000?m:null;
        }
        // The compact Overview font puts the comma at x=50..51 and the
        // hundreds digit at x=52, sometimes without an empty column. Preserve
        // every digit and the comma. Give the separator its own boundary and
        // centre the narrower m on the calibrated grid before the same checks.
        static int? Metres6(Raster b,int row){
            int? original=Metres(b,row);
            if(original.HasValue)return original;
            var run=Split(b,31,row-7,64,15);
            if((run.Count!=5 && run.Count!=6) || run[1].x!=50)return null;
            var unit=run.Last();
            if(unit.x!=80 || unit.w!=8 || unit.y!=row-3 || unit.h<7 || unit.h>8)return null;
            var cell=new Raster(95,15);
            for(int y=0;y<15;y++){
                int src=(row-7+y)*b.w,dst=y*cell.w;
                Array.Copy(b.p,src+31,cell.p,dst+31,21);
                cell.p[dst+52]=b.p[src+31];
                Array.Copy(b.p,src+52,cell.p,dst+53,26);
                for(int x=79;x<95;x++)
                    cell.p[dst+x]=((b.G(x-1,row-7+y)+b.G(x,row-7+y)+1)/2)<<8;
            }
            return Metres(cell,7);
        }
        internal static void PrepareMotion(){
            // Load the caption references before starting the capture clock.
            using(var frame=new Bitmap(FileName("motion/N220","hud"))){
                string mode;int? km;
                Require(MotionCaption(frame,out mode,out km)==null && mode=="W" && km==30,"motion_self_test");
            }
        }

        // Scan the caption baseline for the separator, both digits and km.
        // Only report measured suffixes. Version 1 archives knew 30 km alone.
        static int? NativeRange(Raster b,int line,int readerVersion){
            var l=labels.Value;
            int? result=null;
            for(int y=line-9;y<=line-5;y++){
                for(int x=180;x<=470;x++){
                    double dash=l.dash.Score(b,x-15,y);
                    if(dash<.80)continue;
                    double digitThreshold=.90;
                    if(l.unit.Score(b,x+25,y)<.90){
                        // Require both letters independently and stronger digit and
                        // separator evidence. Never infer a unit from previous frames.
                        if(readerVersion<4 || dash<.90 ||
                            l.kBody.Score(b,x+25,y+4)<.95 || l.mBody.Score(b,x+33,y+4)<.95)continue;
                        digitThreshold=.96;
                    }
                    bool thirty=l.three.Score(b,x,y)>=digitThreshold && l.zero.Score(b,x+9,y)>=digitThreshold;
                    if(readerVersion==1){if(thirty)return 30;continue;}
                    bool twentyFive=l.two.Score(b,x,y)>=digitThreshold && l.five.Score(b,x+9,y)>=digitThreshold;
                    if(!thirty && !twentyFive)continue;
                    if(thirty && twentyFive || result.HasValue)return null;
                    result=thirty?30:25;
                }
            }
            return result;
        }
        static int? ExpectedM(string mode){
            return mode=="E"?Band.Keep:mode=="W"?Band.Orbit:(int?)null;
        }
        // An unknown caption never means idle and an unreadable range is not 30.
        internal static string MotionCaption(Bitmap ship,out string mode,out int? km,int readerVersion=MotionReaderVersion){
            mode=null;km=null;
            if(ship.Size!=ShipArea.Size)return "ship_layout";
            var b=new Raster(ship);
            var c=Ring(b);
            if(c.IsEmpty || Math.Abs(c.X-225)>3 || Math.Abs(c.Y-286)>3)return "hud_position";
            var l=labels.Value;
            int line=0;
            bool native=false;
            foreach(int shift in new[]{-230,-212}){
                bool keep=l.keep.Near(b,c.X-93,c.Y+shift-11,3,3,.90);
                bool orbit=l.orbit.Near(b,c.X-39,c.Y+shift-11,3,3,.90);
                if(!keep && !orbit)continue;
                if(mode!=null || keep && orbit){mode=null;return "ambiguous_mode";}
                mode=keep?"E":"W";line=shift+24;
            }
            // Native 1920x1008 samples have different glyph widths and baselines
            // from U2/U3. Match only their heading here, never inherit their target.
            if(mode==null){
                foreach(int top in new[]{38,58}){
                    bool keep=l.nativeKeep.Near(b,126,top,1,2,.93);
                    bool orbit=l.nativeOrbit.Near(b,182,top,1,2,.93);
                    if(!keep && !orbit)continue;
                    if(mode!=null || keep && orbit){mode=null;return "ambiguous_mode";}
                    mode=keep?"E":"W";line=top+37-c.Y;native=true;
                }
            }
            if(readerVersion>=5 && l.approach.Near(b,159,58,1,2,.93)){
                if(mode!=null){mode=null;return "ambiguous_mode";}
                mode="Q";
                return null; // Approach has no range suffix.
            }
            if(mode==null)return "mode_unknown";
            km=native?NativeRange(b,c.Y+line,readerVersion):ReadInteger(Setpoint(b,c,line));
            if(!km.HasValue)return "await_range";
            return km.Value*1000==ExpectedM(mode)?null:"hud_wrong_range";
        }
        internal static Map MotionSample(Bitmap ship,TargetSelector.Decision decision,int? selectedKm,
            HugeHud hud,Func<int> getAge,int readerVersion=MotionReaderVersion,int? velocityDx=null){
            string mode;
            int? km;
            string contact=HugeShadow.ContactIssue(decision);
            string motion=MotionCaption(ship,out mode,out km,readerVersion);
            int age=getAge();
            string block=hud==null?"huge_unrecognized":age<0 || age>500?"stale":contact??motion;
            CombatReflex.Plan plan=null;
            if(block==null){
                var c=decision.Choice.Contact;
                plan=Band.Decide(c.Distance.Value,c.Radial.Value,age,mode);
            }
            // A ship may still be orbiting a different contact. A legible caption
            // and a stable selection alone cannot establish that association.
            var report=new Map{{"observationOnly",true},{"inputEnabled",false},{"hudTargetConfirmed",false},
                {"contact",decision.Choice==null?null:decision.Choice.Report()},{"stable",decision.Stable},
                {"contactIssue",contact},{"motionIssue",motion},{"block",block},{"mode",mode},
                {"setpointKm",km},{"selectedKm",selectedKm},{"ageMs",age},
                {"forecastM",plan==null?(int?)null:plan.ForecastM},
                {"bandIfSameTarget",plan==null?null:plan.Key==mode?"maintain":plan.Key}};
            if(readerVersion>=2)report["expectedSetpointKm"]=ExpectedM(mode)/1000;
            if(readerVersion>=3)report["velocityColumnsDx"]=velocityDx;
            if(readerVersion>=5){
                report["bandMinKm"]=Band.Min/1000;
                report["bandMaxKm"]=Band.Max/1000;
                report["recommendedSetpointKm"]=plan==null?null:ExpectedM(plan.Key)/1000;
            }
            return report;
        }

        static OverviewContact Npc(int row,IncomingAggression state,int distance,bool selected=false,int? radial=0){
            return new OverviewContact{Row=row,Icon=NpcIcon.SmallTriangle,Selected=selected,
                Distance=distance,Radial=radial,Bracket=state};
        }
        static TargetSelector.Decision Pair(params OverviewContact[] contacts){
            var selector=new TargetSelector();
            selector.Observe(contacts,0);
            return selector.Observe(contacts,400);
        }
        static void CheckContacts(){
            const IncomingAggression red=IncomingAggression.Aggressing,yellow=IncomingAggression.Locked;
            var quiet=Npc(200,IncomingAggression.NoneObserved,10000);
            var locked=Npc(219,yellow,18000,true);
            var attacker=Npc(238,red,31000);
            var unknown=Npc(257,red,5000);
            unknown.Icon=NpcIcon.Unknown;
            var d=Pair(quiet,locked,attacker,unknown);
            Require(d.Choice.Contact==attacker && HugeShadow.ContactIssue(d)=="would_select","aggression, icon, selection");
            Require(Pair(quiet,locked).Choice.Contact==locked,"lock before distance");
            Require(Pair(quiet).Reason=="watch","unmarked");
            Require(Pair(attacker,Npc(200,red,22000)).Choice.Contact.Distance==22000,"range");
            Require(Pair(Npc(200,red,30000,false,1000),Npc(219,red,32000,false,-1500))
                .Choice.Contact.Distance==32000,"forecast");
            Require(Pair(locked,Npc(238,yellow,18000)).Reason=="verify_again","ambiguous track");
            Require(Pair(locked,Npc(238,yellow,22000,true)).Reason=="ambiguous_selection","two selected");
            Require(HugeShadow.ContactIssue(Pair(locked,Npc(238,yellow,22000,false,null)))=="await_radial","radial");
            var track=new TargetSelector();
            Require(track.Observe(new[]{quiet,locked},0).Reason=="verify_again","first frame");
            var moved=Npc(200,yellow,18000,true);
            Require(track.Observe(new[]{moved,Npc(219,quiet.Bracket,10000)},400).Stable,"row reorder");
            Require(!track.Observe(new[]{Npc(200,red,18000,true)},1000).Stable,"bracket changed");
            Require(track.Observe(new OverviewContact[0],1400).Reason=="no_candidate","lost");
            Require(!track.Observe(new[]{locked},2000).Stable,"reacquired");
        }
        static void CheckColumns(){
            int? selected,dx;
            using(var panel=new Bitmap(FileName("motion/Keep30Shift","panel"))){
                Require(ShadowRows(panel,out selected)==null,"legacy 2B layout");
                var rows=ShadowRows(panel,out selected,out dx,MotionReaderVersion);
                Require(rows!=null && rows.Length==1 && selected==30 && dx==-3 &&
                    rows[0].Selected && rows[0].Row==229 && rows[0].Distance==30000 &&
                    rows[0].Velocity==262 && rows[0].Radial==-683 &&
                    rows[0].Bracket==IncomingAggression.Aggressing,"2B independent column anchors");
                using(var changed=(Bitmap)panel.Clone()){
                    using(var g=Graphics.FromImage(changed))g.FillRectangle(Brushes.Black,100,220,145,16);
                    var masked=ShadowRows(changed,out selected,out dx,MotionReaderVersion);
                    Require(masked!=null && dx==-3 && masked[0].Radial==-683 && masked[0].Distance==30000,
                        "alignment is independent of row text");
                }
                foreach(int x in new[]{34,324,371}){
                    using(var changed=(Bitmap)panel.Clone()){
                        using(var g=Graphics.FromImage(changed))g.FillRectangle(Brushes.Black,x,204,44,12);
                        Require(ShadowRows(changed,out selected,out dx,MotionReaderVersion)==null && !dx.HasValue,
                            "unreadable column "+x);
                    }
                }
            }
            using(var panel=new Bitmap(FileName("motion/Orbit","panel"))){
                var rows=ShadowRows(panel,out selected,out dx,MotionReaderVersion);
                Require(rows!=null && dx==0 && rows[0].Distance==32000 && rows[0].Radial==-952,
                    "original columns");
                using(var moved=new Bitmap(panel.Width,panel.Height)){
                    using(var g=Graphics.FromImage(moved))
                        g.DrawImage(panel,new Rectangle(-3,0,panel.Width,panel.Height),
                            0,0,panel.Width,panel.Height,GraphicsUnit.Pixel);
                    Require(ShadowRows(moved,out selected,out dx,MotionReaderVersion)==null,"whole panel displaced");
                }
            }
            Console.WriteLine("PASS 2B: aligned 0/-3 px, masked names, missing headings and whole-panel displacement.");
        }
        static void CheckCompactMetres(Bitmap eight){
            // Render the compact spacing using the existing 8,298 m fixture.
            var b=new Raster(eight);
            for(int y=222;y<237;y++){
                int i=y*b.w;
                b.p[i+50]=b.p[i+51];
                Array.Copy(b.p,i+53,b.p,i+52,7);
                for(int x=79;x<90;x++)b.p[i+x]=((b.G(x,y)+b.G(x+1,y)+1)/2)<<8;
            }
            Require(Split(b,31,222,64,15).Count==5 && Metres(b,229)==null &&
                Metres6(b,229)==8298,"compact metres and historical v5 gap");
            foreach(var gap in new[]{new Rectangle(43,222,6,15),new Rectangle(50,222,2,15),
                new Rectangle(52,222,7,15),new Rectangle(80,222,8,15)}){
                var masked=new Raster(b.w,b.h);
                Array.Copy(b.p,masked.p,b.p.Length);
                for(int y=gap.Top;y<gap.Bottom;y++)Array.Clear(masked.p,y*b.w+gap.Left,gap.Width);
                Require(Metres6(masked,229)==null,"incomplete compact metres "+gap.Left);
            }
        }
        static void CheckApproach(){
            using(var q=new Bitmap(FileName("motion/Approach","hud")))
            using(var first=new Bitmap(FileName("motion/Approach","panel")))
            using(var last=new Bitmap(FileName("motion/Metres","panel"))){
                string mode;
                int? km,dx;
                Require(MotionCaption(q,out mode,out km,4)=="mode_unknown" &&
                    ShadowRows(first,out km,out dx,4)[0].Distance==null,"historical 11E-1 replay");
                Require(ShadowRows(first,out km,out dx,MotionReaderVersion)[0].Distance==8416,"first Overview metres");
                using(var zero=new Bitmap(FileName("motion/MetresZero","panel")))
                using(var eight=new Bitmap(FileName("motion/MetresEight","panel"))){
                    CheckCompactMetres(eight);
                    Require(ShadowRows(zero,out km,out dx,MotionReaderVersion)[0].Distance==9280 &&
                        ShadowRows(eight,out km,out dx,MotionReaderVersion)[0].Distance==8298,"metre units 0 vs 8");
                }
                var contacts=ShadowRows(last,out km,out dx,MotionReaderVersion);
                Require(contacts.Length==1 && contacts[0].Distance==9184 && contacts[0].Radial==-400 &&
                    contacts[0].Selected && dx==-3 && !km.HasValue,"last Overview metres");
                var hud=HugeHud.TryRead(q,ShipArea,120);
                var sample=MotionSample(q,Pair(contacts),km,hud,()=>0);
                Require(Equals(sample["mode"],"Q") && sample["setpointKm"]==null && sample["expectedSetpointKm"]==null &&
                    Equals(sample["bandMinKm"],20) && Equals(sample["recommendedSetpointKm"],30) &&
                    Equals(sample["bandIfSameTarget"],"E") && Equals(sample["forecastM"],7984) &&
                    Equals(sample["hudTargetConfirmed"],false) && Equals(sample["inputEnabled"],false),"Approach to Keep");
                using(var masked=(Bitmap)q.Clone()){
                    using(var g=Graphics.FromImage(masked))g.FillRectangle(Brushes.Black,255,87,150,18);
                    Require(MotionCaption(masked,out mode,out km)==null && mode=="Q" && !km.HasValue,"Approach without name");
                    using(var g=Graphics.FromImage(masked))g.FillRectangle(Brushes.Black,155,56,150,30);
                    Require(MotionCaption(masked,out mode,out km)=="mode_unknown","missing Approach");
                }
                foreach(var patch in new[]{new Rectangle(79,222,13,14),new Rectangle(49,222,4,14),new Rectangle(42,222,7,14)}){
                    using(var masked=(Bitmap)last.Clone()){
                        using(var g=Graphics.FromImage(masked))g.FillRectangle(Brushes.Black,patch);
                        Require(ShadowRows(masked,out km,out dx,MotionReaderVersion)[0].Distance==null,"partial metres "+patch.X);
                    }
                }
            }
            Console.WriteLine("PASS 11E-1: Approach, metres, incomplete fields, conditional E with correct setpoint.");
        }
        internal static void CheckMotion(string archive){
            CheckColumns();
            CheckContacts();
            CheckApproach();
            using(var panel=new Bitmap(FileName("motion/Selected","panel")))
            using(var idle=new Bitmap(FileName("G","hud")))
            using(var e=new Bitmap(FileName("U2","hud"))){
                int? selected;
                var rows=ShadowRows(panel,out selected);
                var d=Pair(rows);
                Require(HugeShadow.ContactIssue(d)==null && d.Choice.Contact.Distance==51000 && selected==52,
                    "independent readings from the same panel");
                using(var changed=(Bitmap)panel.Clone()){
                    using(var g=Graphics.FromImage(changed)){
                        g.FillRectangle(Brushes.Black,218,30,205,16);
                        g.FillRectangle(Brushes.Black,98,220,156,16);
                    }
                    int? masked;
                    var withoutNames=Pair(ShadowRows(changed,out masked));
                    Require(masked==selected && Json.Encode(d.Summary())==Json.Encode(withoutNames.Summary()),
                        "no dependence on Overview or Selected Item names");
                }
                string mode;int? km;
                foreach(string name in new[]{"U2","U3","motion/N120","motion/N220"})
                    using(var ship=new Bitmap(FileName(name,"hud"))){
                        string issue=MotionCaption(ship,out mode,out km);
                        Require(issue==null && mode==(name=="U2" || name=="motion/N120"?"E":"W") && km==30,
                            name+" caption "+issue+" mode="+mode+" range="+km);
                    }
                Require(MotionCaption(idle,out mode,out km)=="mode_unknown","empty mode");
                using(var grid=new Bitmap(FileName("motion/Grid30","hud"))){
                    Require(MotionCaption(grid,out mode,out km,3)=="await_range" && mode=="E" && !km.HasValue,
                        "v3 historical range-ring overlap");
                    Require(MotionCaption(grid,out mode,out km)==null && mode=="E" && km==30,
                        "v4 Keep 30 under range-ring label");
                    foreach(var rect in new[]{new Rectangle(250,68,10,15),new Rectangle(265,68,9,15),
                        new Rectangle(274,68,9,15),new Rectangle(290,68,8,15),new Rectangle(298,68,11,15)}){
                        using(var changed=(Bitmap)grid.Clone()){
                            using(var g=Graphics.FromImage(changed))g.FillRectangle(Brushes.Black,rect);
                            Require(MotionCaption(changed,out mode,out km)=="await_range" && !km.HasValue,
                                "missing range component at "+rect.X);
                        }
                    }
                }
                using(var meters=new Bitmap(FileName("motion/N320","hud")))
                    Require(MotionCaption(meters,out mode,out km)!=null && mode=="W" && km!=30,"7,500 m is not 30 km");
                using(var menu=new Bitmap(FileName("motion/Menu","hud")))
                    Require(MotionCaption(menu,out mode,out km)=="await_range" && mode=="W" && !km.HasValue,
                        "menu obscures the range");
                using(var blocked=new Bitmap(FileName("motion/Menu","panel"))){
                    int? distance;
                    var obscured=Pair(ShadowRows(blocked,out distance));
                    Require(distance==29 && HugeShadow.ContactIssue(obscured)=="await_radial",
                        "joined radial digits do not mean zero");
                }
                using(var changed=(Bitmap)e.Clone()){
                    using(var g=Graphics.FromImage(changed))g.FillRectangle(Brushes.Black,144,72,103,14);
                    Require(MotionCaption(changed,out mode,out km)==null && mode=="E" && km==30,"HUD name masked");
                    using(var g=Graphics.FromImage(changed))g.FillRectangle(Brushes.Black,287,71,25,16);
                    Require(MotionCaption(changed,out mode,out km)=="await_range","missing km");
                }
                var hud=HugeHud.TryRead(idle,ShipArea,120);
                // 11E-1 pilot report, synthetic contact. A single frame cannot establish stability.
                var approach=new[]{new OverviewContact{Icon=NpcIcon.SmallTriangle,Bracket=IncomingAggression.Aggressing,
                    Row=229,Selected=true,Distance=23000,Radial=-1154}};
                var selector=new TargetSelector();
                var first=selector.Observe(approach,0);
                Require(!first.Stable && first.Choice.Forecast==20692 && first.BandSignal==null,"11E-1 snapshot");
                var confirmed=selector.Observe(approach,400);
                var preview=MotionSample(e,confirmed,null,hud,()=>0);
                Require(confirmed.BandSignal=="E" && Equals(preview["forecastM"],19538) &&
                    Equals(preview["bandIfSameTarget"],"maintain") && Equals(preview["hudTargetConfirmed"],false),
                    "11E-1 conditional Keep");
                using(var keep25=new Bitmap(FileName("motion/Keep25","hud"))){
                    Require(MotionCaption(keep25,out mode,out km,1)=="await_range" && !km.HasValue,"v1 replay");
                    var wrong=MotionSample(keep25,d,30,hud,()=>25);
                    Require(wrong.Str("mode")=="E" && Equals(wrong["setpointKm"],25) &&
                        Equals(wrong["expectedSetpointKm"],30) && wrong.Str("block")=="hud_wrong_range" &&
                        wrong.Get("bandIfSameTarget")==null,"observed Keep 25 vs expected 30");
                    using(var g=Graphics.FromImage(keep25))g.FillRectangle(Brushes.Black,140,68,105,15);
                    Require(MotionCaption(keep25,out mode,out km)=="hud_wrong_range" && km==25,"no name required");
                    using(var g=Graphics.FromImage(keep25))g.FillRectangle(Brushes.Black,274,68,9,15);
                    Require(MotionCaption(keep25,out mode,out km)=="await_range" && !km.HasValue,"partial distance");
                }
                var stale=MotionSample(e,d,selected,hud,()=>501);
                Require(stale.Str("block")=="stale" && stale.Get("bandIfSameTarget")==null,"stale");
                var sample=MotionSample(e,d,selected,hud,()=>25);
                Require(Equals(sample.Get("bandIfSameTarget"),"maintain") && Equals(sample["inputEnabled"],false) &&
                    Equals(sample["hudTargetConfirmed"],false),"preview only");
                foreach(int? item in new int?[]{10,120,null}){
                    var independent=MotionSample(e,d,item,hud,()=>25);
                    Require(Equals(independent["selectedKm"],item) && Equals(independent["setpointKm"],30) &&
                        independent["block"]==null && Equals(independent["forecastM"],sample["forecastM"]) &&
                        Equals(independent["bandIfSameTarget"],sample["bandIfSameTarget"]),"Selected Item is telemetry only");
                }
                using(var menu=new Bitmap(FileName("motion/Menu","hud"))){
                    var hidden=MotionSample(menu,d,30,hud,()=>25);
                    Require(hidden.Str("block")=="await_range" && hidden.Get("setpointKm")==null &&
                        hidden.Get("bandIfSameTarget")==null,"Selected Item must never fill a missing HUD setpoint");
                }
                Console.WriteLine("PASS 11D-2 contacts, masked names, W/E 30, Keep 25, grid overlap, missing digits or units, metres, stale. No input.");
            }
            if(archive==null)return;
            var issues=new Dictionary<string,int>();
            int count=0;
            foreach(var path in Directory.GetFiles(archive,"*-hud.png").Concat(Directory.GetFiles(archive,"ship-*.png")).OrderBy(p=>p)){
                using(var b=new Bitmap(path)){
                    string mode;int? km;
                    string reason=(MotionCaption(b,out mode,out km)??"match")+(mode==null?"":"_"+mode)+
                        (km.HasValue?"_"+km.Value+"km":"");
                    if(!issues.ContainsKey(reason))issues[reason]=0;
                    issues[reason]++;count++;
                }
            }
            Require(count>0,"no HUD samples");
            Console.WriteLine(Json.Encode(new {archive,readerVersion=MotionReaderVersion,count,issues,observationOnly=true}));
        }
    }
}
