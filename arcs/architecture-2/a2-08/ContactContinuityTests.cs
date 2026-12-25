using System;
using System.Drawing;

namespace EveOS {
    internal static class ContactContinuityTests {
        static void Require(bool ok,string name){
            if(!ok)throw new Exception("Contact continuity: "+name);
        }
        static OverviewContact Npc(int row,int? range){
            return new OverviewContact{Row=row,Distance=range,Radial=0,Velocity=0,
                Icon=NpcIcon.SmallTriangle,Bracket=IncomingAggression.Aggressing};
        }
        internal static void Check(){
            var tracker=new TargetSelector();
            var legacy=new TargetSelector(legacy:true);
            var near=Npc(229,5000);
            var far=Npc(248,31000);
            near.Radial=-100;
            far.Radial=100;
            var pair=new[]{near,far};
            var gap=new[]{Npc(229,null),far};
            tracker.Observe(pair,0);
            Require(tracker.Observe(pair,400).Choice.Contact==near,"nearer aggressor");
            for(int t=800;t<=1600;t+=400){
                var d=tracker.Observe(gap,t);
                Require(!d.Stable && d.Choice==null && d.BandSignal==null &&
                    d.Reason=="incomplete_threat" && d.Candidates.Length==1 &&
                    d.Candidates[0].Contact==far,"missing range, retain only observations");
            }
            legacy.Observe(gap,800);
            Require(legacy.Observe(gap,1200).BandSignal=="W","historical replay");
            Require(tracker.Observe(pair,2000).Reason=="verify_again","fresh pair required");
            var restored=tracker.Observe(pair,2400);
            Require(restored.Stable && restored.Choice.Contact==near && restored.BandSignal=="E",
                "reacquire with fresh evidence");
            var passive=Npc(267,null);
            passive.Bracket=IncomingAggression.NoneObserved;
            Require(tracker.Observe(new[]{near,far,passive},2800).Stable,"passive gap");
            Require(tracker.Observe(new[]{gap[0]},3200).Reason=="incomplete_threat","only threat unreadable");
            Require(tracker.Observe(pair,3600,501).Reason=="invalid_capture","freshness bound");

            using(var frame=new Bitmap(1920,1008))
            using(var source=new Bitmap("assets/combat/templates/pair.png")){
                using(var g=Graphics.FromImage(frame))g.DrawImage(source,840,6,source.Width,source.Height);
                tracker.Reset();
                tracker.Observe(OverviewSensor.Read(frame),0);
                var first=OverviewSensor.Read(frame);
                Require(OverviewSensor.SameType(first[0].TypeMark,first[1].TypeMark),
                    "same Type under row highlight");
                using(var g=Graphics.FromImage(frame))g.FillRectangle(Brushes.Black,1475,222,85,16);
                Require(tracker.Observe(OverviewSensor.Read(frame),200).Stable,"blank Name");
                using(var g=Graphics.FromImage(frame)){
                    g.FillRectangle(Brushes.Black,1565,222,58,16);
                    g.DrawString("Other hull",SystemFonts.DefaultFont,Brushes.White,1565,222);
                }
                var changed=tracker.Observe(OverviewSensor.Read(frame),400);
                Require(!changed.Stable && changed.BandSignal==null && changed.Reason=="verify_again",
                    "Type changed at equal range and velocity");
                Require(tracker.Observe(OverviewSensor.Read(frame),600).Stable,"confirm new Type");
                using(var g=Graphics.FromImage(frame))g.FillRectangle(Brushes.Black,1565,222,58,16);
                tracker.Observe(OverviewSensor.Read(frame),800);
                Require(!tracker.Observe(OverviewSensor.Read(frame),1000).Stable,"missing Type");
                tracker.Reset();
                var original=tracker.Observe(first,0);
                Require(original.ChoiceRef.HasValue && original.Candidates[0].Ref!=original.Candidates[1].Ref,
                    "separate tracks for equal Type");
                using(var g=Graphics.FromImage(frame))g.DrawImage(source,840,6,source.Width,source.Height);
                var fresh=OverviewSensor.Read(frame);
                var closer=fresh[0];
                var farther=fresh[1];
                closer.Row=249;
                farther.Row=230;
                var moved=tracker.Observe(new[]{farther,closer},200);
                Require(moved.Stable && moved.ChoiceRef==original.ChoiceRef && moved.Choice.Contact==closer,"reordered contacts");
                var duplicate=Npc(230,closer.Distance);
                duplicate.Velocity=closer.Velocity;
                duplicate.Radial=closer.Radial;
                duplicate.TypeMark=closer.TypeMark;
                var collision=tracker.Observe(new[]{duplicate,closer},400);
                Require(!collision.Stable && collision.Choice==null && collision.SelectedRef==null,"indistinguishable peers");
                Require(tracker.Observe(new[]{closer},600).ChoiceRef==null,"missing peer");
                var freshTrack=tracker.Observe(new[]{closer},800);
                Require(!freshTrack.Stable && freshTrack.ChoiceRef.HasValue && freshTrack.ChoiceRef!=original.ChoiceRef,
                    "never transfer an ambiguous track");
                using(var g=Graphics.FromImage(frame)){
                    g.Clear(Color.Black);
                    g.DrawPolygon(Pens.White,new[]{new Point(1398,225),new Point(1394,229),new Point(1402,229)});
                }
                Require(OverviewSensor.PlayerTriangle(frame,229),"player outline");
                using(var g=Graphics.FromImage(frame))g.FillRectangle(Brushes.White,1394,225,9,5);
                Require(!OverviewSensor.PlayerTriangle(frame,229),"solid mark is not a player");
            }
        }
    }
}
