#if !COMBAT_READINESS || !ASYNC_COMBAT_TESTS || !AUTHORITY_TESTS
#error Offline Demo diagnostics only
#endif
using System;
using System.IO;
using System.Drawing;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS {
    sealed partial class AsyncCombatTests {
        // Vary one text column without changing distance, status or ship glyph.
        static void Label(Bitmap frame,int x,string text){
            using(var g=Graphics.FromImage(frame)){
                g.FillRectangle(Brushes.Black,x,222,85,16);
                g.DrawString(text,SystemFonts.DefaultFont,Brushes.White,x,222);
            }
        }
        static TargetSelector.Decision Observe(TargetSelector selector,Bitmap frame,int ms){
            var rows=OverviewSensor.Read(frame);
            Verify(rows!=null && rows.Length>=2,"two-row fixture at "+ms+" ms, "+(rows==null?"layout":"rows="+rows.Length));
            var d=selector.Observe(rows,ms);
            Console.WriteLine("panel t={0} row={1} reason={2} stable={3}",ms,
                d.Choice==null?"-":d.Choice.Contact.Row.ToString(),d.Reason,d.Stable);
            return d;
        }
        static bool ContactChecks(){
            var selector=new TargetSelector();
            using(var frame=new Bitmap(1920,1008))
            using(var pair=new Bitmap("assets/combat/templates/pair.png")){
                using(var g=Graphics.FromImage(frame))g.DrawImage(pair,840,6,pair.Width,pair.Height);
                Label(frame,1475,"");
                Verify(!Observe(selector,frame,0).Stable,"first sighting");
                var blank=Observe(selector,frame,200);
                Verify(blank.Stable && blank.ChoiceRef.HasValue && blank.ChoiceRef==blank.SelectedRef && blank.Choice.Contact.Distance==30000,"blank name");
                Label(frame,1475,"Unlisted");
                var named=Observe(selector,frame,400);
                Verify(named.Stable && named.ChoiceRef==blank.ChoiceRef,"name OCR change");
                using(var copy=new Bitmap(frame))
                using(var g=Graphics.FromImage(frame)){
                    for(int i=0;i<2;i++)
                        g.DrawImage(copy,new Rectangle(1376,221+i*19,544,19),1376,240-i*19,544,19,GraphicsUnit.Pixel);
                }
                var moved=Observe(selector,frame,600);
                Verify(moved.Stable && moved.ChoiceRef==blank.ChoiceRef && moved.Choice.Contact.Row==249 && moved.Choice.Contact.Distance==30000,
                    "follow the nearer aggressor through reorder");
                // Copy the nearer row, but leave only ONE selected so the double-selection
                // guard cannot hide failures in matching two similar tracks.
                using(var copy=new Bitmap(frame))
                using(var g=Graphics.FromImage(frame))
                    g.DrawImage(copy,new Rectangle(1376,221,544,19),1376,240,544,19,GraphicsUnit.Pixel);
                var peers=OverviewSensor.Read(frame);
                peers[0].Selected=false;
                Verify(peers[1].Selected && peers[0].Distance==peers[1].Distance,"duplicate setup");
                var both=selector.Observe(peers,800);
                Verify(!both.Stable && both.Choice==null && !both.SelectedRef.HasValue && both.Candidates.Length==2,"indistinguishable pair");
                Console.WriteLine("panel t=800 one selection, equal peers reason={0} stable={1}",both.Reason,both.Stable);
                Verify(!selector.Observe(new OverviewContact[0],1000).Stable,"lost contact");
                var again=selector.Observe(new[]{peers[1]},1200);
                Verify(!again.Stable && again.ChoiceRef.HasValue && again.ChoiceRef!=blank.ChoiceRef,"reacquire requires new evidence");
                // A substitution at the same range must not silently inherit continuity.
                using(var g=Graphics.FromImage(frame))g.DrawImage(pair,840,6,pair.Width,pair.Height);
                selector.Reset();
                Observe(selector,frame,1400);
                Verify(Observe(selector,frame,1600).Stable,"type control");
                Label(frame,1565,"Other hull");
                return !Observe(selector,frame,1800).Stable;
            }
        }

        // Re-evaluate the original panel observations with this host's TargetSelector.
        // No OCR or active executor is involved in this comparison.
        static OverviewContact Row(object entry){
            var m=entry.AsMap();
            return new OverviewContact{Row=m.Num("row",0,1008),
                Icon=(NpcIcon)Enum.Parse(typeof(NpcIcon),m.Str("icon")),
                Bracket=(IncomingAggression)Enum.Parse(typeof(IncomingAggression),m.Str("observed")),
                Selected=(bool)m["selected"],Distance=(int?)m.Get("distanceM"),
                Velocity=(int?)m.Get("velocityMps"),Radial=(int?)m.Get("radialMps")};
        }
        static void Replay(string file){
            var selector=new TargetSelector();
            int count=0,recorded=0,replayed=0,over500=0,previous=-1,missed=0,extra=0,lostAfterGap=0;
            foreach(var line in File.ReadLines(file)){
                var sample=Json.Parse(line).AsMap();
                if(sample.Get("panel")==null)continue;
                var panel=sample["panel"].AsMap();
                var shadow=panel["shadow"].AsMap();
                var decision=shadow["decision"].AsMap();
                var at=sample.Num("atMs",0,int.MaxValue);
                Verify(at>previous,"panel time order");
                bool gap=previous>=0 && at-previous>500;
                if(gap)over500++;
                previous=at;
                var rows=((object[])shadow["candidates"]).Concat((object[])shadow["skipped"]).Select(Row).ToArray();
                Verify(rows.Length==(int)shadow["rows"],"incomplete panel");
                var valid=decision.Str("reason")!="layout" && decision.Str("reason")!="hud_unrecognized";
                var d=selector.Observe(valid?rows:null,at,panel.Num("ageMs",0,int.MaxValue));
                bool prior=(bool)decision["stable"];
                count++;
                if(prior)recorded++;
                if(d.Stable)replayed++;
                if(prior && !d.Stable){missed++;if(gap)lostAfterGap++;}
                if(!prior && d.Stable)extra++;
            }
            Verify(count>0,"no recorded panels");
            Console.WriteLine("REPLAY panels={0} recordedStable={1} hostStable={2} gapsOver500ms={3} lostStable={4} lostAfterGap={5} addedStable={6}",
                count,recorded,replayed,over500,missed,lostAfterGap,extra);
        }

        static bool StartProbe(string target){
            using(var t=new AsyncCombatTests()){
                var result=t.Call(new Map{{"op","start"},{"requestId","probe"},{"frame",t.frame},
                    {"durationSec",5},{"target",target},{"objective","band"},{"allowed","WE"},{"mwd",false}});
                bool accepted=Equals(result.Get("state"),"accepted");
                // Never deliver this receipt. A target string cannot prove an encounter.
                Verify(t.owner.Effects==0,"gesture before delivery");
                Console.WriteLine("START target=[{0}] result={1} input=0",target,
                    accepted?"accepted":result.Str("reason"));
                return accepted;
            }
        }
        static void Readiness(string[] args){
            Console.WriteLine("DEMO {0} | diagnostic only, no flight clearance",Host);
            bool typeGuard=ContactChecks();
            Console.WriteLine(typeGuard?"CHECK type change breaks continuity":"BLOCKED type change still stable");
            if(args.Length>0)Replay(args.Single());
            Verify(StartProbe("Blood Collector"),"catalog control");
            foreach(string target in new[]{"","Sansha's Savage",TargetSelector.Target})
                StartProbe(target);
            using(var t=new AsyncCombatTests(false,true)){
                t.Start(2);
                t.jobs.Current.Join();
                var end=t.Read();
                Verify(t.owner.Effects==0 && end.Str("reason")=="elapsed" && (int)end["samples"]>1,
                    "unexpected blank Huge outcome "+Json.Encode(end));
                Console.WriteLine("HUGE state={0} reason={1} input=0",end["state"],end.Get("reason"));
            }
            using(var t=new AsyncCombatTests()){
                t.Start();
                var state=t.Wait(s=>(int)s["samples"]>=2);
                Verify(state.Str("state")=="running","worker stopped before concurrent calls");
                Console.WriteLine("EXCHANGE shieldField={0}",state["latest"].AsMap().ContainsKey("shieldPct"));
                foreach(string tool in new[]{"screenshot","ship_telemetry","drone"}){
                    var a=new Map();
                    if(tool!="screenshot")a["action"]=tool=="drone"?"status":"sample";
                    var result=t.Call(a,tool);
                    Verify(!Equals(result.Get("reason"),"combat_busy"),"busy "+tool);
                    Console.WriteLine("DURING {0} result={1}",tool,result.Get("reason")??result.Get("status"));
                }
                Verify(t.Read().Str("state")=="running","worker stopped during concurrent calls");
                t.End();
                Verify(t.owner.Effects==0,"unexpected input during read-only probes");
            }
        }
    }
}
