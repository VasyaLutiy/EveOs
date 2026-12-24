#if !CAPTURE_ONLY || !AUTHORITY_TESTS
#error Demo only
#endif
using System;
using System.Drawing;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;
using State=EveOS.IncomingAggression;

namespace EveOS {
    static partial class CombatExecutionTests {
        static void TacticalCheck(bool condition,string why){
            if(!condition)throw new Exception("tactical: "+why);
        }
        static void TacticalVision(){
            const string blood="assets/combat/templates/upholder-clear.png";
            // These panels have no incoming bracket, including genuine zero speeds.
            foreach(string id in new[]{"pve-64","pve-65","pve-66","pve-67","belt2-5","belt2-6","belt2-7","belt2-8"}){
                using(var b=new Bitmap(1920,1008))
                using(var panel=new Bitmap("arcs/combat-reflexes/overview-calibration/fixtures/"+id+".png")){
                    using(var g=Graphics.FromImage(b))g.DrawImage(panel,CombatVision.CalibrationArea);
                    var rows=OverviewSensor.Read(b);
                    TacticalCheck(rows.Length==3 && rows.All(c=>c.Icon==NpcIcon.SmallTriangle &&
                        c.Bracket==State.NoneObserved && c.Distance>0 && c.Radial.HasValue),id);
                    var result=new TargetSelector().Observe(rows,100);
                    TacticalCheck(!result.Stable && result.Reason=="watch",id+" passive only");
                    if(id.StartsWith("belt2"))TacticalCheck(rows[0].Velocity==0 && rows[0].Radial==0,"zero speed");
                }
            }
            // Two identical labels, own lock on the first, non-NPC below.
            using(var b=new Bitmap(1920,1008))
            using(var pair=new Bitmap("assets/combat/templates/pair.png")){
                using(var g=Graphics.FromImage(b))g.DrawImage(pair,840,6,pair.Width,pair.Height);
                var rows=OverviewSensor.Read(b);
                TacticalCheck(rows.Length>2 && rows[0].Distance==30000 && rows[1].Distance==36000 &&
                    rows.Take(2).All(c=>c.Bracket==State.Aggressing) &&
                    rows.Skip(2).All(c=>c.Icon==NpcIcon.Unknown),"two contacts and a gate");
                var selector=new TargetSelector();
                selector.Observe(rows,0);
                var result=selector.Observe(OverviewSensor.Read(b),200);
                TacticalCheck(result.Stable && result.Choice.Contact.Row==230,"two identical labels");
                using(var g=Graphics.FromImage(b)){
                    g.FillRectangle(Brushes.Black,1376,239,544,300);
                    g.FillRectangle(Brushes.Black,1474,220,155,18);
                }
                var single=OverviewSensor.Read(b);
                TacticalCheck(single.Length==1 && single[0].Distance==30000,"one nameless contact");
            }
            foreach(string id in new[]{"first","second","locked"}){
                using(var b=new Bitmap(1920,1008))
                using(var panel=new Bitmap("arcs/combat-reflexes/validator/upholder-"+id+".png")){
                    using(var g=Graphics.FromImage(b))g.DrawImage(panel,1220,0,panel.Width,panel.Height);
                    var rows=OverviewSensor.Read(b);
                    TacticalCheck(rows.Take(3).Count(c=>c.Icon==NpcIcon.SmallTriangle &&
                        c.Bracket==State.Aggressing && c.Velocity.HasValue && c.Radial.HasValue)==3,id);
                }
            }
            foreach(string path in new[]{Archive+"sansha-39.png",Archive+"servant-8-panel.png",
                blood,"assets/combat/templates/herald-panel.png"}){
                using(var b=new Bitmap(1920,1008))
                using(var panel=new Bitmap(path)){
                    using(var g=Graphics.FromImage(b))g.DrawImage(panel,1920-panel.Width,0,panel.Width,panel.Height);
                    bool compact=path.StartsWith(Archive);
                    var rows=OverviewSensor.Read(b);
                    TacticalCheck(rows!=null && rows.Count(c=>c.Icon==NpcIcon.SmallTriangle)==3,path+" count");
                    TacticalCheck(rows.Take(3).All(c=>c.Bracket==(compact || c.Row==249?State.Locked:State.Aggressing)),path+" corners");
                    TacticalCheck(rows.Skip(3).All(c=>c.Icon==NpcIcon.Unknown),path+" planet");
                    if(path.EndsWith("sansha-39.png")){
                        TacticalCheck(rows[0].Velocity==1756 && rows[0].Radial==-1756 &&
                            rows[1].Velocity==220 && rows[1].Radial==-219 &&
                            rows[2].Velocity==1426 && rows[2].Radial==-1550,path+" velocity");
                    }
                    if(path==blood)TacticalCheck(rows[0].Distance==5348 && rows[0].Velocity==760 &&
                        rows[0].Radial==615 && rows[2].Selected && rows[2].Radial==-731,"metres and signed speed");
                    // Compare the old range planner on the very same recorded pixels.
                    var legacy=CombatVision.ReadPirates(b);
                    TacticalCheck(legacy!=null,path+" reference");
                    var group=new PveManeuver(legacy,null,true);
                    CombatReflex.Plan plan;bool distanceOnly,clear;
                    var old=group.RangeChoice(false,out plan,out distanceOnly,out clear);
                    var selector=new TargetSelector();
                    selector.Observe(rows,100);
                    var decision=selector.Observe(OverviewSensor.Read(b),300);
                    Console.WriteLine("Replay {0} oldRangeRow={1} shadow={2}",path,
                        old==null || clear?"none":old.Row.ToString(),Json.Encode(decision.Report(rows)));
                    // Hide both strings in every row. Copy a contact below a planet.
                    if(path!=blood)continue;
                    using(var g=Graphics.FromImage(b)){
                        g.DrawImage(panel,new Rectangle(1376,316,544,19),156,221,544,19,GraphicsUnit.Pixel);
                        g.FillRectangle(Brushes.Black,1473,220,162,116);
                    }
                    var mixed=OverviewSensor.Read(b);
                    TacticalCheck(mixed.Length>=6 && mixed[3].Icon==NpcIcon.Unknown &&
                        mixed[5].Distance==5348 && mixed[5].Radial==615 && mixed[5].Velocity==760,
                        "below non-NPC without text");
                    TacticalCheck(CombatVision.ReadPirates(b)==null,"legacy still closed");
                    // Empty frame, square, white ship inside a hostile bracket.
                    foreach(Brush brush in new[]{Brushes.Black,Brushes.Red,Brushes.White}){
                        using(var g=Graphics.FromImage(b))g.FillRectangle(brush,1394,227,9,7);
                        TacticalCheck(OverviewSensor.Shape(b,230)==NpcIcon.Unknown &&
                            OverviewSensor.ReadBracket(b,230)==State.Aggressing,"box not a ship");
                    }
                    using(var g=Graphics.FromImage(b)){
                        g.FillRectangle(Brushes.Black,1394,227,9,7);
                        g.DrawPolygon(Pens.Red,new[]{new Point(1398,227),new Point(1394,232),new Point(1402,232)});
                    }
                    TacticalCheck(OverviewSensor.Shape(b,230)==NpcIcon.Unknown,"hollow outline");
                    // A recorded capsuleer column, with an artificial incoming
                    // red box kept around each glyph. This tests negative shapes,
                    // not an actual recording of these players aggressing.
                    using(var players=new Bitmap("arcs/combat-reflexes/observer/field-20261222-132555-700/ov-000.png")){
                        for(int i=0;i<14;i++){
                            using(var g=Graphics.FromImage(b))
                                g.DrawImage(players,new Rectangle(1393,225,11,11),24,103+24*i,14,14,GraphicsUnit.Pixel);
                            TacticalCheck(OverviewSensor.Shape(b,230)==NpcIcon.Unknown,"player "+i);
                        }
                    }
                    using(var g=Graphics.FromImage(b))g.FillRectangle(Brushes.Yellow,1390,222,6,6);
                    TacticalCheck(OverviewSensor.ReadBracket(b,230)==State.Unknown,"contradictory corners");
                    using(var g=Graphics.FromImage(b))g.FillRectangle(Brushes.Black,1746,201,64,16);
                    TacticalCheck(OverviewSensor.Read(b)==null,"missing radial header");
                }
            }
        }
        static OverviewContact Contact(int y,int distance,State state,int? radial=0,bool selected=false){
            return new OverviewContact{Row=y,Distance=distance,Icon=NpcIcon.SmallTriangle,
                Bracket=state,Radial=radial,Selected=selected};
        }
        static void TacticalChoice(){
            var s=new TargetSelector();
            var first=new[]{Contact(226,5000,State.Locked,0,true),Contact(245,26000,State.Aggressing,-3500),
                Contact(264,1000,State.NoneObserved),Contact(283,800,State.Unknown)};
            TacticalCheck(!s.Observe(first,100).Stable,"require second observation");
            var next=new[]{Contact(226,25300,State.Aggressing,-3500),Contact(245,5000,State.Locked,0,true)};
            var pick=s.Observe(next,300);
            TacticalCheck(pick.Stable && pick.Choice.Contact.Row==226 && pick.Choice.Forecast==18300 &&
                pick.BandSignal=="E" && pick.BandForecast==14800 &&
                pick.Reason=="would_select","reorder and priority");
            var miss=s.Observe(new[]{Contact(226,24600,State.NoneObserved,-3500)},500);
            TacticalCheck(!miss.Stable && miss.Choice.Held && miss.Choice.State==State.Aggressing,"blink");
            Equal(s.Observe(new[]{Contact(226,23900,State.NoneObserved,-3500)},700).Reason,"watch");
            var one=new[]{Contact(226,18000,State.Aggressing)};
            s.Reset();s.Observe(one,100);
            var hold=s.Observe(one,200);
            TacticalCheck(hold.Stable && hold.BandSignal=="mode_dependent","one ship");
            var yellow=s.Observe(new[]{Contact(226,18000,State.Locked)},300);
            TacticalCheck(!yellow.Stable && yellow.Choice.State==State.Locked,"explicit loss of aggression");
            TacticalCheck(!s.Observe(one,1100).Stable,"stale");
            Equal(s.Observe(one,1100).Reason,"invalid_capture");
            Equal(s.Observe(null,1200).Reason,"layout");
            Equal(s.Observe(new OverviewContact[0],1300).Reason,"no_candidate");
            var unknown=Contact(226,7000,State.Aggressing);
            unknown.Icon=NpcIcon.Unknown;
            Equal(s.Observe(new[]{unknown},1400).Reason,"no_candidate");
            var risk=new[]{Contact(226,19000,State.Aggressing,2500),Contact(245,21000,State.Aggressing)};
            TacticalCheck(s.Observe(risk,1500).Choice.Contact==risk[0],"gate before forecast ranking");
            foreach(int advantage in new[]{1999,2000}){
                var pair=new[]{Contact(226,19000,State.Aggressing,0,true),
                    Contact(245,19000-advantage,State.Aggressing,null)};
                s.Reset();s.Observe(pair,100);
                pick=s.Observe(pair,300);
                TacticalCheck(pick.DistanceOnly && pick.Stable && pick.Choice.Contact.Selected==(advantage<2000),
                    "margin "+advantage);
            }
            var tie=new[]{Contact(226,10500,State.Aggressing),Contact(245,10500,State.Aggressing)};
            s.Reset();s.Observe(tie,100);
            Equal(s.Observe(tie,200).Reason,"ambiguous");
            TacticalCheck(!s.Observe(new[]{Contact(245,10500,State.Aggressing)},300).Stable,"ambiguous history");
            var many=Enumerable.Range(0,18).Select(i=>Contact(226+19*i,40000-1500*i,State.Aggressing)).ToArray();
            TacticalCheck(s.Observe(many,400).Choice.Contact==many.Last(),"18 contacts");
            s.Reset();
            var opening=new[]{Contact(226,20000,State.Locked,950)};
            s.Observe(opening,100);
            Equal(s.Observe(opening,300,200).BandSignal,"W");
            Equal(s.Observe(opening,500,501).Reason,"invalid_capture");
            var gap=new[]{Contact(226,15000,State.Aggressing,null)};
            s.Observe(gap,700);
            var blind=s.Observe(gap,900);
            TacticalCheck(blind.Stable && blind.DistanceOnly && blind.BandSignal==null,"never invent radial");
        }
        static void TacticalEntry(){
            var args=new Map{{"frame",1},{"target",TargetSelector.Target},{"allowed","WE"},
                {"objective","band"},{"mwd",false},{"durationSec",1}};
            TacticalCheck(MissionStage.ValidateCombat(args,"direct",1)==1000,"budget");
            foreach(string scope in new[]{"[Combat120] restricted","[PvE120] restricted","[Observe] test"}){
                TacticalCheck(!Json.Encode(MissionStage.Catalog(RolePolicy.Current,scope)).Contains(TargetSelector.Target),
                    "restricted catalog");
                try{MissionStage.ValidateCombat(args,scope,1);}
                catch(InvalidOperationException){continue;}
                throw new Exception("shadow grant escaped "+scope);
            }
            foreach(var bad in new[]{new Map{{"mwd",true}},new Map{{"allowed","E"}},new Map{{"frame",2}},
                new Map{{"target","NPC group"}},new Map{{"objective","keep"}},new Map{{"allowed","QWE"}}}){
                var copy=new Map(args);
                foreach(var kv in bad)copy[kv.Key]=kv.Value;
                try{MissionStage.ValidateCombat(copy,"direct",1);}
                catch(InvalidOperationException){continue;}
                throw new Exception("bad tactical scope "+Json.Encode(bad));
            }
            using(var r=new Rig(false,"WE","tactical demo"))
            using(var panel=new Bitmap(Archive+"sansha-39.png")){
                r.panel.Width=1920;r.panel.Height=1008;r.panel.TestDpi=120;
                r.panel.TestDraw=(g,n)=>g.DrawImage(panel,1376,0,panel.Width,panel.Height);
                var order=CombatReflex.Order.Astero("run",TargetSelector.Target,"WE",1000,"band");
                bool refused=false;
                try{r.stage.BeginCombat(order,()=>r.time,()=>true,false);}
                catch(ArgumentException ex){refused=ex.Message=="shadow_only";}
                TacticalCheck(refused,"no executor path");
                args["frame"]=r.stage.Frame;
                var response=Json.Parse(Json.Encode(r.stage.Invoke("shadow","eveos_combat_reflex",args))).AsMap();
                var report=Json.Parse((string)response.Items("contentItems",1)[0].AsMap()["text"]).AsMap();
                Console.WriteLine("MCP demo "+Json.Encode(report));
                TacticalCheck(report.Str("status")=="shadow" && Equals(report["effects"],0) &&
                    report.Str("reason")=="elapsed" && (int)report["stableSamples"]>0 &&
                    report["lastDecision"].AsMap().Str("reason")=="keep_selection","shadow result");
                r.CheckKeys("");
            }
        }
    }
}
