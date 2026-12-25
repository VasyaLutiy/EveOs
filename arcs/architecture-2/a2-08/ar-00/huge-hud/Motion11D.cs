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
    static partial class HugePanelReader {
        internal static Map MotionSample(Bitmap ship,TargetSelector.Decision decision,int? selectedKm,
            HugeHud hud,Func<int> getAge,int readerVersion=MotionReaderVersion,int? velocityDx=null,
            Bitmap panel=null,OverviewContact[] rows=null,MotionState state=null,long captured=0){
            string mode;
            int? km;
            string contact=HugeShadow.ContactIssue(decision);
            string motion=MotionCaption(ship,out mode,out km,readerVersion);
            var evidence=readerVersion>=9 && state!=null?ReadEvidence(panel,ship,mode,selectedKm,rows):null;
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
            if(readerVersion>=8){
                report["choiceRef"]=decision.ChoiceRef;
                report["selectedRef"]=decision.SelectedRef;
                report["motionTargetRef"]=null;
            }
            if(evidence!=null){
                state.Update(evidence,decision,hud==null?"huge_unrecognized":motion,hud==null?null:km,
                    captured,captured,captured+age);
                report["motionTargetRef"]=state.Target;
                report["hudTargetConfirmed"]=state.Target.HasValue;
                report["binding"]=state.Report(evidence,captured,captured,captured+age);
                if(block==null && state.Reason!=null)report["block"]=state.Reason;
            }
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
        static void CheckBinding(){
            var state=new MotionState();
            var selector=new TargetSelector();
            // Two independent identities. Inject only the caption evidence
            // here, then exercise the actual image reader below.
            Func<int,bool,TargetSelector.Decision> pair=(at,second)=>{
                var a=Npc(229,IncomingAggression.Locked,30000,!second);
                var b=Npc(248,IncomingAggression.Aggressing,17000,second);
                a.TypeMark=new byte[]{1,0};b.TypeMark=new byte[]{0,1};
                return selector.Observe(new[]{a,b},at);
            };
            pair(0,false);
            var orbit=pair(200,false);
            var aRef=orbit.SelectedRef;
            var proof=new Evidence{CaptionRow=229,ItemMatches=true,SelectedM=31000};
            state.Update(proof,orbit,null,30,200,200,220);
            Require(aRef.HasValue && state.Target==aRef,"Orbit A");
            var changed=pair(400,true);
            var bRef=changed.SelectedRef;
            state.Update(proof,changed,null,30,400,400,420);
            Require(bRef.HasValue && aRef!=bRef && state.Target==aRef &&
                state.Reason=="different_selection","selection B does not transfer Orbit A");
            var keep=pair(600,true);
            proof.CaptionRow=248;proof.SelectedM=18000;
            state.Update(proof,keep,"hud_wrong_range",25,600,600,620);
            Require(state.Target==bRef && state.Reason=="hud_wrong_range","Keep B at 25");
            state.Update(proof,keep,null,30,600,1100,1120);
            Require(state.Target==null && state.Reason=="stale_panel","independent panel age");
            state.Update(proof,keep,null,30,1100,600,1120);
            Require(state.Target==null && state.Reason=="stale_hud","independent HUD age");
            var lost=selector.Observe(null,1200);
            state.Update(proof,lost,null,30,1200,1200,1220);
            Require(state.Target==null && state.Reason=="target_unknown","lost row");
            state.Update(proof,lost,null,30,3400,3400,3420);
            Require(state.UnknownMs>=2000,"prolonged uncertainty");
            var first=pair(3600,true);
            state.Update(proof,first,null,30,3600,3600,3620);
            Require(!state.Target.HasValue,"no reuse after loss");
            var restored=pair(3800,true);
            state.Update(proof,restored,null,30,3800,3800,3820);
            Require(state.Target.HasValue && state.Target==restored.SelectedRef && state.Target!=bRef &&
                state.UnknownMs==null && state.Reason==null,"fresh recovery");

            using(var panel=new Bitmap(FileName("motion/Metres","panel")))
            using(var ship=new Bitmap(FileName("motion/Keep25","hud"))){
                int? selected,dx;
                var rows=ShadowRows(panel,out selected,out dx,MotionReaderVersion);
                var evidence=ReadEvidence(panel,ship,"E",selected,rows);
                Require(evidence.SelectedM==9351 && rows[0].Distance==9184 && evidence.ItemMatches &&
                    evidence.CaptionRow==229 && evidence.OwnSpeedMps==1551 &&
                    rows[0].Velocity==194 && rows[0].Radial==-400,"independent sources");
                using(var orbitHud=new Bitmap(FileName("motion/Orbit","hud"))){
                    var read=ReadEvidence(panel,orbitHud,"W",selected,rows);
                    Require(read.CaptionRow==229 && read.OwnSpeedMps==422,"Orbit caption");
                }
                var twin=Npc(248,IncomingAggression.Locked,18000);
                twin.TypeMark=rows[0].TypeMark;
                Require(ReadEvidence(panel,ship,"E",selected,new[]{rows[0],twin}).CaptionRow==null,"same type");
                using(var copy=(Bitmap)ship.Clone()){
                    using(var g=Graphics.FromImage(copy))g.FillRectangle(Brushes.Black,139,67,107,18);
                    Require(ReadEvidence(panel,copy,"E",selected,rows).CaptionRow==null,"missing caption");
                }
                using(var g=Graphics.FromImage(ship))g.FillRectangle(Brushes.Black,290,66,23,20);
                string mode;int? km;
                var fault=MotionCaption(ship,out mode,out km);
                state.Update(evidence,Pair(rows),fault,km,4000,4000,4010);
                Require(mode=="E" && km==null && state.Target==null && state.Reason=="await_range","missing km");
            }
            Console.WriteLine("PASS #6 Orbit A, selected B, Keep B, independent ages, missing km, recovery.");
        }
        internal static void CheckMotion(string archive){
            CheckColumns();
            CheckBinding();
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
