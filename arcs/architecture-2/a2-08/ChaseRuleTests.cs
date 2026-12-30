#if !ASYNC_COMBAT_TESTS || !AUTHORITY_TESTS
#error Only for the offline Demo build.
#endif
using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using Act=EveOS.ChaseRule.Act;

namespace EveOS
{
    // Numbers only. Two enemies share a name, so a test names them itself and
    // the rule has to tell them apart from rows that sort by distance.
    sealed class ChaseBench
    {
        internal sealed class Foe {
            internal double At,Closing;
            internal int? Speed=1500;
            internal bool NoRadial,NoSpeed,NoDistance,Selected,Still;
            internal bool? InCaption;
            internal int Slot=-1;
        }
        internal readonly List<Foe> Foes=new List<Foe>();
        internal readonly ChaseRule Rule;
        // That somebody is there is said apart from what to do about a chase.
        internal readonly List<ChaseRule.Proposal> Made=new List<ChaseRule.Proposal>(),Present=new List<ChaseRule.Proposal>();
        internal ChaseRule.Proposal Seen;
        internal long Now=1000;
        internal string Mode="Q";
        internal int? Range,Own=423,Capacitor;
        internal bool? Mwd=false,Scrambled;
        internal bool NoCards,Stopping;
        internal HugePanelReader.CaptionState Caption;
        internal ChaseBench(ChaseRule.Intent intent=null){Rule=new ChaseRule(intent??new ChaseRule.Intent{CruiseMps=423,Until=600000});}
        internal Foe Add(double km,double closing,int? speed,int slot,bool selected=false){
            var f=new Foe{At=km*1000,Closing=closing,Speed=speed,Slot=slot,Selected=selected};
            Foes.Add(f);
            return f;
        }
        static int Print(double d){return d>=10000?(int)Math.Round(d/1000)*1000:(int)d;}
        internal ChaseRule.Proposal Step(int ms=300){
            Now+=ms;
            foreach(var f in Foes)f.At-=f.Closing*ms/1000;
            Seen=Rule.Observe(new ChaseRule.Observation{At=Now,Mode=Mode,Caption=Caption,Stopping=Stopping,RangeKm=Range,OwnMps=Own,MwdOn=Mwd,
                Scrambled=Scrambled,CapacitorPct=Capacitor,
                Rows=Foes.OrderBy(f=>f.At).Select(f=>new OverviewContact{Selected=f.Selected,InCaption=Mode=="E"?f.InCaption:null,
                    Distance=f.NoDistance?(int?)null:Print(f.At),Velocity=f.NoSpeed||f.Still?null:f.Speed,Immobile=f.Still?true:f.NoSpeed&&f.NoRadial?(bool?)null:false,
                    Radial=f.NoRadial||f.Still?(int?)null:-(int)f.Closing}).ToArray(),
                Cards=NoCards?null:Foes.Where(f=>f.Slot>=0).OrderBy(f=>f.Slot).Select(f=>new TargetCard{Slot=f.Slot,
                    Distance=Print(f.At),Active=f.Slot==0}).ToArray()});
            if(Seen.Act!=Act.None)(Seen.Reason=="threat_present"?Present:Made).Add(Seen);
            return Seen;
        }
        internal void Run(int ms){for(int t=0;t<ms;t+=300)Step();}
        internal ChaseRule.Proposal First(int ms){
            Made.Clear();
            for(int t=0;t<ms && Made.Count==0;t+=300)Step();
            return Made.FirstOrDefault();
        }
        // The client shows a new caption over the row selected at that moment.
        internal void Keep(Foe f){
            foreach(var x in Foes)x.Selected=x==f;
            Mode="E";Range=30;
        }
    }

    sealed partial class AsyncCombatTests
    {
        static void Chase(ChaseBench b,Act act,string reason,int? slot,string name){
            var p=b.Made.FirstOrDefault()??b.Seen;
            Verify(p.Act==act && p.Reason==reason && p.Slot==slot,name+": expected "+act+"/"+reason+"/"+slot+" got "+Json.Encode(p.Report()));
        }
        static void ChasePass(string name){Console.WriteLine("PASS "+Host+" chase: "+name);}

        // Frames of the lost ship and of an anomaly. Read by eye. H is a hostile
        // row, S one that cannot move, a dot any other row the reader reports.
        static void HostileRows(){
            Func<Bitmap,int,string> table=(panel,version)=>{
                int? km,dx;
                Func<int?,string> f=v=>v.HasValue?v.ToString():"?";
                return String.Join("; ",HugePanelReader.ShadowRows(panel,out km,out dx,version).Select(r=>
                    (r.Hostile?r.Immobile==true?"S":"H":".")+" "+f(r.Distance)+" "+f(r.Velocity)+" "+f(r.Radial)));
            };
            Func<string,string> file=name=>{using(var panel=new Bitmap(RowRoot+name+".png")){
                // Rows of others were painted over by hand on this one, the edge of the window
                // with them. The client never hides it.
                if(name=="hostile-warp")for(int y=315;y<372;y++)for(int x=0;x<13;x++){
                    panel.SetPixel(x,y,panel.GetPixel(x,312));panel.SetPixel(543-x,y,panel.GetPixel(543-x,312));
                }
                return table(panel,HugePanelReader.MotionReaderVersion);
            }};
            Action<string,string,string> same=(name,seen,expected)=>Verify(seen==expected,"hostile "+name+": "+seen+" expected "+expected);
            const string five="H 12000 250 617; H 12000 249 297; H 12000 249 286; H 13000 249 193; H 15000 132 347";
            same("selected",file("hostile"),five);
            // Red corners of those who aim at us, the highlight is on the sun.
            same("aimed",file("hostile-aimed"),"H 13000 180 213; H 13000 249 229; H 14000 249 163; H 14000 156 338; H 16000 155 323; . ? ? ?");
            // Still in warp, Radial is cut by the client and stays unread.
            same("warp",file("hostile-warp"),"H 1091000 0 ?; H 1093000 61 ?; H 1094000 0 ?; H 1094000 160 ?; H 1095000 0 ?");
            // Twelve rows down, structures between ships.
            same("structures",file("structures"),"H 16000 489 1384; H 16000 1079 -1034; S 20000 ? ?; H 21000 1242 88; H 24000 1079 451; "+
                "H 24000 721 -341; S 28000 ? ?; S 29000 ? ?; H 30000 1079 109; H 32000 958 -35; S 36000 ? ?; S 37000 ? ?");
            // Somebody who is not red aims at us. Painted, no recording has one.
            using(var panel=new Bitmap(RowRoot+"hostile-aimed.png")){
                for(int x=17;x<28;x++)for(int y=224;y<235;y++){int r=panel.GetPixel(x,y).R;panel.SetPixel(x,y,Color.FromArgb(r,r,r));}
                Verify(table(panel,HugePanelReader.MotionReaderVersion).StartsWith("H 13000 180 213; H 13000 249"),"red corners around another icon");
            }
            // The orange row of a flagged player, painted with its recorded
            // colour. A grey icon stays grey, a red one stays red.
            using(var panel=new Bitmap(RowRoot+"general.png")){
                string before=table(panel,HugePanelReader.MotionReaderVersion);
                Action<int> flag=row=>{
                    for(int x=13;x<519;x++)for(int y=row-9;y<row+10;y++){
                        var c=panel.GetPixel(x,y);
                        double ink=Math.Max(c.R,Math.Max(c.G,c.B))/255.0;
                        Func<int,int,int> mix=(fill,v)=>(int)(fill*(1-ink)+v);
                        panel.SetPixel(x,y,Color.FromArgb(Math.Min(255,mix(133,c.R)),Math.Min(255,mix(50,c.G)),Math.Min(255,mix(5,c.B))));
                    }
                };
                flag(229);flag(229+(int)(16*19.185));
                string after=table(panel,HugePanelReader.MotionReaderVersion);
                Verify(after.Replace(". ? ? ?; ","").Replace("; . ? ? ?","")==before && before.StartsWith("S 12000"),"a flagged row is no enemy: "+after);
                int enemies=after.Count(c=>c=='H');
                flag(229+(int)(2*19.185));
                Verify(table(panel,HugePanelReader.MotionReaderVersion).Count(c=>c=='H')==enemies,"a red icon on such a row");
            }
            using(var panel=new Bitmap(RowRoot+"hostile.png")){
                same("archive reader",table(panel,11),String.Join("; ",Enumerable.Repeat(". ? ? ?",5)));
                // The same picture in the colours of everything that is no enemy.
                foreach(var how in new Func<Color,Color>[]{c=>Color.FromArgb(c.R,c.R,c.B),c=>Color.FromArgb(c.R,c.R,c.R),c=>Color.FromArgb(c.R/2,c.R/2,c.R/2)}){
                    using(var other=new Bitmap(panel)){
                        for(int row=0;row<5;row++)for(int x=0;x<11;x++)for(int y=0;y<11;y++){
                            var c=other.GetPixel(17+x,224+19*row+y);
                            other.SetPixel(17+x,224+19*row+y,how(c));
                        }
                        Verify(!table(other,HugePanelReader.MotionReaderVersion).Contains("H"),"hostile in another colour");
                    }
                }
                // Something lies over the numbers. The enemy is still there.
                using(var g=Graphics.FromImage(panel))using(var brush=new SolidBrush(Color.FromArgb(40,40,40)))
                    g.FillRectangle(brush,34,238,480,38);
                same("covered numbers",table(panel,HugePanelReader.MotionReaderVersion),"H 12000 250 617; H ? ? ?; H ? ? ?; H 13000 249 193; H 15000 132 347");
            }
            ChasePass("a red icon of any shape is an enemy with its numbers, structures cannot move, other colours and covered numbers are told apart");
        }

        // The name under "Keeping at Range" against the names of the hostile
        // rows, y same, n another, a question mark for one that is covered.
        static void Names(){
            foreach(var g in new Dictionary<string,string>{{"hostile","ynnnn"},{"structures","ynnnnynnnnnn"},{"name-covered","?y"}})
            using(var panel=new Bitmap(RowRoot+g.Key+".png"))using(var ship=new Bitmap(RowRoot+g.Key+"-hud.png"))
            using(var cards=new Bitmap(580,140)){
                Func<string> read=()=>String.Concat(ChaseSight.Read(cards,panel,ship,0).Seen.Rows.Select(r=>r.InCaption.HasValue?r.InCaption.Value?"y":"n":"?"));
                Verify(read()==g.Value,"names "+g.Key+": "+read()+" expected "+g.Value);
                // Without its name the caption tells nothing about any row.
                using(var draw=Graphics.FromImage(ship))draw.FillRectangle(Brushes.Black,60,66,300,20);
                Verify(!read().Contains("y"),"no name, "+g.Key+": "+read());
            }
            const string captions="arcs/architecture-2/a2-08/ar-00/huge-hud/samples/captions/";
            foreach(string heading in new[]{"stopping","aligning"})using(var ship=new Bitmap(captions+heading+".png")){
                bool stopping;
                var state=HugePanelReader.Caption(ship,null,"mode_unknown",out stopping);
                Verify(state==HugePanelReader.CaptionState.Other && stopping==(heading=="stopping"),"heading "+heading);
            }
            ChasePass("the name in the caption is found among the rows, a covered one stays unread, stopping is told from aligning");
        }
        // The mouse is on the HUD: tooltips and menus cover parts of it.
        static void HudUnderMouse(){
            foreach(var g in new Dictionary<string,string>{{"covered","Q Known 478 off"},{"hover","- None 0 -"},{"menu","- Unread 478 off"},
                {"dying","E Known 410 on"},{"warp","- Unread - off"},{"ab-idle","E Known 286 -"},{"ab-hover","- None 204 -"},{"ab-lit","- None 367 on"}})
            using(var panel=new Bitmap(RowRoot+"hostile.png"))using(var ship=new Bitmap(RowRoot+"ship-"+g.Key+".png"))
            using(var cards=new Bitmap(580,140))using(var full=new Bitmap(1920,1008)){
                var o=ChaseSight.Read(cards,panel,ship,0).Seen;
                string read=(o.Mode??"-")+" "+o.Caption+" "+(o.OwnMps.HasValue?o.OwnMps.ToString():"-")+" "+(!o.MwdOn.HasValue?"-":o.MwdOn.Value?"on":"off");
                Verify(read==g.Value,"ship HUD "+g.Key+": "+read+" expected "+g.Value);
                // Whoever may press a key still needs the whole dial.
                using(var draw=Graphics.FromImage(full))draw.DrawImage(ship,HugePanelReader.ShipArea,0,0,640,406,GraphicsUnit.Pixel);
                bool strict=g.Key=="covered" || g.Key=="dying";
                Verify(HugePanelReader.ReadFull(full).Issue=="hud_position"==strict,"input path "+g.Key);
            }
            ChasePass("the order is read beside a tooltip and on a dying ship, a menu is no empty place, hover is not a lit MWD, a cut speed is unread");
        }
        // 423 m/s belongs to one recorded ship. Another one shows its own speed.
        static void Cruise(){
            Func<int,bool?,ChaseBench,ChaseBench> fly=(own,mwd,b)=>{b=b??new ChaseBench();b.Own=own;b.Mwd=mwd;b.Run(4500);return b;};
            Verify(fly(480,false,null).Seen.CruiseMps==480,"a steady speed is learned");
            foreach(int own in new[]{0,150,900})Verify(fly(own,false,null).Seen.CruiseMps==423,"no cruise speed "+own);
            foreach(bool? mwd in new bool?[]{true,null})Verify(fly(480,mwd,null).Seen.CruiseMps==423,"MWD "+mwd);
            // A slower ship too, and a web later does not lower it.
            Verify(fly(250,false,fly(300,false,null)).Seen.CruiseMps==300,"a web");
            Verify(fly(480,false,fly(250,false,null)).Seen.CruiseMps==480,"full speed after a slow start");
            var c=new ChaseBench{Mwd=false,Own=300};
            for(int i=0;i<20;i++){c.Own+=6;c.Step();}
            Verify(c.Seen.CruiseMps==423,"still gaining speed "+c.Seen.CruiseMps);
            // What the caller knows about the ship is not learned away.
            Verify(fly(480,false,new ChaseBench(ChaseSight.Intent(30,287))).Seen.CruiseMps==287,"a given speed stays");
            foreach(int wrong in new[]{0,-5,19,3001}){
                bool refused=false;
                try{ChaseSight.Intent(30,wrong);}catch(ArgumentOutOfRangeException){refused=true;}
                Verify(refused,"cruise speed "+wrong);
            }
            // 450 m/s catches a ship of 423, not one of 480.
            foreach(int own in new[]{423,480}){
                c=fly(own,false,null);
                c.Add(20,440,450,0);
                bool chased=c.First(3000)!=null;
                Verify(chased==(own==423),"450 m/s after "+own+": "+c.Seen.Reason);
            }
            ChasePass("the cruise speed is learned from steady flight without MWD, a web, a burning or unread MWD teach nothing");
        }
        // The live crash: one card has an identity, two nearer ones never had a
        // distance, and the enemy of one of them dies.
        static void CardGone(){
            var cards=new CardTracker();
            cards.Observe(new[]{new TargetCard{Slot=0,Covered=true},new TargetCard{Slot=1,Active=true},new TargetCard{Slot=2,Distance=22000}},1000);
            Verify(cards.Tracks.Length==1 && cards.Tracks[0].Card.Slot==2,"one named card");
            int old=cards.Tracks[0].Ref;
            cards.Observe(new[]{new TargetCard{Slot=0,Active=true},new TargetCard{Slot=1,Distance=22000}},1640);
            Verify(cards.Tracks.Length==1 && cards.Tracks[0].Card.Slot==1 && cards.Tracks[0].Ref!=old,"a vanished card ends every identity");
            // The second live crash, frame 226: four cards, only the last one read.
            cards=new CardTracker();
            cards.Observe(new[]{new TargetCard{Slot=0},new TargetCard{Slot=1},new TargetCard{Slot=2},new TargetCard{Slot=3,Active=true,Distance=17000}},1000);
            Verify(cards.Tracks.Length==1 && cards.Tracks[0].Card.Slot==3,"the last of four");
            cards.Observe(new[]{new TargetCard{Slot=0},new TargetCard{Slot=1},new TargetCard{Slot=2,Active=true}},1800);
            Verify(cards.Tracks.All(t=>t.Card.Slot<3),"three are left");
            ChasePass("a card beside unnamed ones disappears with its target");
        }
        // Anything the reader may ever return, in any order.
        static void AnyFrames(){
            for(int seed=0;seed<400;seed++){
                var r=new Random(seed);
                Func<int,int?> some=max=>r.Next(5)==0?(int?)null:r.Next(-max,max);
                var rule=new ChaseRule(new ChaseRule.Intent{CruiseMps=423,Until=600000});
                long at=0;
                try{
                    for(int n=0;n<150;n++){
                        at+=r.Next(12)==0?r.Next(6000):250+r.Next(500);
                        int rows=r.Next(7),cards=r.Next(7);
                        rule.Observe(new ChaseRule.Observation{At=at,Mode=new[]{null,"E","W","Q"}[r.Next(4)],
                            Caption=(HugePanelReader.CaptionState)r.Next(5),Stopping=r.Next(9)==0,RangeKm=r.Next(3)==0?(int?)null:30,
                            OwnMps=r.Next(4)==0?(int?)null:r.Next(3000),MwdOn=new bool?[]{null,true,false}[r.Next(3)],
                            Rows=r.Next(8)==0?null:Enumerable.Range(0,rows).Select(i=>new OverviewContact{Row=229+19*i,Hostile=true,
                                Selected=r.Next(3)==0,Distance=r.Next(5)==0?(int?)null:r.Next(4)*1000+18000,Velocity=r.Next(5)==0?(int?)null:r.Next(2500),
                                Radial=some(2000),Immobile=new bool?[]{null,true,false,false}[r.Next(4)],InCaption=new bool?[]{null,true,false}[r.Next(3)],
                                Bracket=(IncomingAggression)r.Next(4)}).ToArray(),
                            Cards=r.Next(8)==0?null:Enumerable.Range(0,cards).Select(i=>new TargetCard{Slot=i,Active=r.Next(3)==0,
                                Covered=r.Next(4)==0,Distance=r.Next(3)==0?(int?)null:r.Next(4)*1000+18000}).ToArray()});
                        if(r.Next(20)==0)rule.KeepConfirmed(r.Next(20),at);
                        if(r.Next(30)==0)rule.KeepFailed();
                        rule.TakeRecords();
                    }
                }catch(Exception e){throw new InvalidOperationException("frames of seed "+seed+" at "+at,e);}
            }
            ChasePass("60000 random frames of rows, cards and orders");
        }
        // Nobody saw the click. The caption still tells whom the order means.
        static void Addressee(){
            Names();
            HudUnderMouse();
            Cruise();
            CardGone();
            AnyFrames();
            foreach(string who in new[]{"alone","tower","named","namesakes","unread"}){
                var b=new ChaseBench{Mode="E",Range=30};
                var foe=b.Add(28,1500,1600,-1);
                if(who=="tower")b.Add(50,0,null,-1).Still=true;
                if(who!="alone" && who!="tower"){
                    var other=b.Add(70,0,60,-1,true);
                    foe.InCaption=true;other.InCaption=who=="named"?false:who=="namesakes"?true:(bool?)null;
                }
                var p=b.First(3000);
                bool known=who=="alone" || who=="named";
                Verify(p!=null && (known?p.Act==Act.Mwd && p.OrderOn=="threat":p.Act!=Act.Mwd && p.OrderOn=="unknown"),who+" "+Json.Encode(p==null?null:p.Report()));
            }
            // A tower is named, the ship is not: the order is on the tower.
            var c=new ChaseBench{Mode="E",Range=30};
            var chaser=c.Add(28,1500,1600,0);chaser.InCaption=false;
            var tower=c.Add(50,0,null,-1);tower.Still=true;tower.InCaption=true;
            c.First(3000);
            Chase(c,Act.Keep,"order_on_other",0,"Keep on a structure");
            // The highlight went elsewhere, the name did not. And the other way.
            c=new ChaseBench();
            var a=c.Add(28,0,60,0);var d=c.Add(37,0,60,1);
            c.Step();c.Keep(a);a.InCaption=true;d.InCaption=false;c.Run(900);
            a.Selected=false;d.Selected=true;a.Closing=300;c.Step();
            Verify(c.Seen.OrderOn=="threat","selection is not an order when the name is unique "+Json.Encode(c.Seen.Report()));
            // One frame may be the hint of a held key.
            c=new ChaseBench();
            a=c.Add(28,1500,1600,-1);c.Run(300);c.Mode="E";c.Range=30;c.Step();
            Verify(c.Seen.OrderOn!="threat","one frame of Keep "+Json.Encode(c.Seen.Report()));
            ChasePass("Keep is on the only enemy, or on the only row with the name in the caption, namesakes and covered names stay unknown");
        }

        // The operator steers by hand and nothing is written over the ship.
        static void ManualCourse(){
            const HugePanelReader.CaptionState none=HugePanelReader.CaptionState.None,other=HugePanelReader.CaptionState.Other;
            // The recorded dash: away from it at 425 m/s, it gains 1,250.
            var b=new ChaseBench{Mode=null,Caption=none,Own=425};
            var foe=b.Add(44,1250,1680,0);
            var p=b.First(15000);
            Chase(b,Act.Mwd,"outrun",null,"away by hand");
            Verify(p.Direction=="away" && p.OrderOn=="nobody" && p.DistanceM>30000,"before the limit "+Json.Encode(p.Report()));
            b.Run(9000);
            Verify(b.Made.Count==1 && b.Made.All(x=>x.Act!=Act.Keep),"one press, never Keep");
            // Pressed. For a moment it still seems to gain on us.
            b.Mwd=true;foe.Closing=300;b.Run(3000);
            Verify(b.Made.Count==1 && b.Seen.Reason=="mwd_running","picking up speed "+b.Seen.Reason);
            // Across its way or towards it MWD does not help. The pilot decides.
            foreach(int closing in new[]{1600,2000,400}){
                b=new ChaseBench{Mode=null,Caption=none,Own=425};
                b.Add(30,closing,1680,0);b.Run(6000);
                Verify(b.Made.Count==1 && b.Made[0].Act==Act.TellPilot && b.Made[0].Reason=="manual_course","closing "+closing+" "+Json.Encode(b.Made.Select(x=>x.Report())));
            }
            // Another one lies ahead.
            b=new ChaseBench{Mode=null,Caption=none,Own=425};
            b.Add(28,1250,1680,0);b.Add(25,520,120,1);b.First(6000);
            Chase(b,Act.TellPilot,"between_enemies",null,"a slow one ahead");
            ChasePass("on a manual course a chaser is reported, MWD only when the course leads away, Keep never");

            // "Aligning" is a course at once, "Ship Stopping" is none, however
            // fast the ship still glides.
            foreach(bool stop in new[]{false,true}){
                b=new ChaseBench{Mode=null,Caption=other,Stopping=stop,Own=1400};
                b.Run(900);b.Caption=none;b.Stopping=false;b.Run(300);
                b.Add(28,1600,1680,0);p=b.First(900);
                Verify(p!=null && (stop?p.Act==Act.Keep:p.Reason=="manual_course"),"heading, stop="+stop+" "+b.Seen.Reason);
            }
            // MWD has just gone out: gliding without a caption proves nothing.
            b=new ChaseBench{Own=2600,Mwd=true};
            foe=b.Add(60,0,1680,0);b.Run(900);
            b.Mode=null;b.Caption=none;b.Run(900);b.Mwd=false;b.Step();
            long outAt=b.Now;foe.At=28000;foe.Closing=1600;
            while(b.Now<outAt+ChaseRule.CoastMs-300)b.Step();
            Verify(b.Made.Count==0 && b.Seen.Reason=="order_unread","coasting "+b.Seen.Reason);
            Verify(b.First(1500).Reason=="manual_course","still no caption");
            // But a course seen before MWD went out is not forgotten.
            b=new ChaseBench{Mode=null,Caption=none,Own=2600,Mwd=true};
            foe=b.Add(60,0,1680,0);b.Run(1800);b.Mwd=false;b.Step();
            foe.At=28000;foe.Closing=1600;
            Verify(b.First(900).Reason=="manual_course","known before "+b.Seen.Reason);
            ChasePass("a missing caption is a manual course only when the ship is not stopping or coasting after MWD");
        }

        // That somebody is there, whoever moves and whatever could be read.
        static void Threats(){
            ChaseBench b=new ChaseBench{Own=5000};
            for(int i=0;i<5;i++)b.Add(1091+i,0,0,-1).NoRadial=true;
            b.Step();
            Verify(b.Present.Count==0 && b.Seen.Threats.Seen==5,"one picture announces nothing");
            b.Run(3000);
            Verify(b.Present.Count==1 && b.Present[0].At-1300<=ChaseRule.RefreshMs && b.Present[0].Act==Act.TellPilot && b.Present[0].Threats.NearestM==1091000 && b.Made.Count==0,
                "seen from the warp "+Json.Encode(b.Present.Select(x=>x.Report())));
            ChasePass("enemies on the list are reported once, on the second picture, before anybody comes");

            // Enemies with every number covered are no empty list, and neither
            // is a list that could not be read.
            b=new ChaseBench();
            var foe=b.Add(20,0,200,-1);foe.NoDistance=foe.NoSpeed=foe.NoRadial=true;
            b.Run(1200);
            Verify(b.Present.Count==1 && b.Seen.Reason=="distance_unread" && b.Seen.Threats.Seen==1 && b.Seen.Threats.DistanceUnread==1 && !b.Seen.Threats.NearestM.HasValue,
                "numbers unread "+Json.Encode(b.Seen.Report()));
            b.Foes.Clear();b.Step();
            Verify(b.Seen.Reason=="no_rows_visible" && b.Seen.Threats.Seen==0,"empty list "+b.Seen.Reason);
            var none=new ChaseRule(new ChaseRule.Intent{CruiseMps=423,Until=600000}).Observe(new ChaseRule.Observation{At=5});
            Verify(none.Reason=="overview_unread" && none.Threats==null,"unread list "+none.Reason);
            // The list flickers, then the enemies are gone and others come.
            b.Foes.Add(foe);b.Run(1200);
            Verify(b.Present.Count==1,"a short gap is not an end");
            b.Foes.Clear();b.Run(6000);b.Foes.Add(foe);b.Run(1200);
            Verify(b.Present.Count==2,"a new threat is news");
            ChasePass("unread list, empty list and enemies without numbers are three different answers");

            // Structures are a threat and never a chaser, near or unread.
            b=new ChaseBench();
            var tower=b.Add(20,420,null,-1);tower.Still=true;
            b.Run(9000);
            Verify(b.Present.Count==1 && b.Present[0].Threats.Structures==1 && b.Made.Count==0 && b.Seen.Reason=="structures_only","tower "+b.Seen.Reason);
            tower.NoDistance=true;
            b.Add(45,1400,1600,0);b.First(12000);
            Chase(b,Act.Keep,"no_keep_order",0,"a chaser behind an unread tower");
            Verify(b.Made[0].Threats.Seen==2 && b.Made[0].EnemyMps==1600,"the ship, not the tower");
            // A ship and a tower at one distance keep their identities.
            b=new ChaseBench();
            tower=b.Add(27,0,null,-1);tower.Still=true;
            var ship=b.Add(33,1400,1600,-1);b.First(1500);int first=b.Made[0].Enemy.Value;
            b.Run(6000);
            Verify(b.Seen.Enemy==first,"passing a tower "+Json.Encode(b.Seen.Report()));
            // Whoever is already in a proposal is not announced again.
            b=new ChaseBench();
            b.Add(28,1400,1600,0);b.Run(3000);
            Verify(b.Made.Count==1 && b.Present.Count==0,"Keep already says it");
            b=new ChaseBench(new ChaseRule.Intent{CruiseMps=423,Until=500});
            b.Add(28,0,200,0);b.Run(3000);
            Verify(b.Present.Count==0,"expired");
            ChasePass("a structure is a threat, blocks nothing and is never the one who comes");
        }

        static void ChaseRules(){
            Verify(HugePanelReader.GridReady,"overview digit samples");
            HostileRows();
            ChaseBench b;
            ChaseBench.Foe near,far;

            b=new ChaseBench();
            far=b.Add(37,200,220,1,true);near=b.Add(33,1500,1600,0);
            Verify(b.Step().Reason=="confirm_again" && b.Made.Count==0,"one frame proposes nothing "+b.Seen.Reason);
            b.First(3000);
            Chase(b,Act.Keep,"no_keep_order",0,"fast enemy");
            Verify(b.Seen.OrderOn!="threat" && b.Seen.Direction=="unknown" && b.Seen.ClosingFrom=="radial","evidence "+Json.Encode(b.Seen.Report()));
            Verify(b.Step().Reason=="keep_proposed","no second Keep at once "+b.Seen.Reason);
            ChasePass("Approach, one of two namesakes comes fast, Keep on its card after two frames");

            // A frozen picture: same distance and radial on every capture.
            var frozen=new ChaseRule(new ChaseRule.Intent{CruiseMps=423,Until=600000});
            Func<long,ChaseRule.Proposal> same=at=>frozen.Observe(new ChaseRule.Observation{At=at,Mode="Q",OwnMps=423,MwdOn=false,
                Rows=new[]{new OverviewContact{Distance=28000,Velocity=1600,Radial=-1500}},
                Cards=new[]{new TargetCard{Slot=0,Distance=28000,Active=true}}});
            Verify(same(1000).Reason=="confirm_again" && same(1250).Reason=="confirm_again" && same(1500).Reason=="confirm_again" &&
                same(1700).Act==Act.Keep,"same picture is one reading");
            Verify(same(1700).Reason=="stale_frame" && same(1600).Reason=="stale_frame","old capture");
            ChasePass("the same picture is one reading until Overview had time to repaint");

            // Keep on the threat. Beyond 30 km Keep itself flies towards it.
            b=new ChaseBench();
            near=b.Add(44,1400,1600,0);
            b.Step();b.Keep(near);
            var p=b.First(15000);
            Chase(b,Act.Mwd,"outrun",null,"MWD on the threat");
            Verify(p.OrderOn=="threat" && p.DistanceM>30000 && p.DistanceM<=33000 && near.At>30000,"before the limit "+Json.Encode(p.Report()));
            ChasePass("Keep on the chaser, MWD at "+p.DistanceM+" m, before the limit is crossed");

            // Keep has just been given with the chaser already inside. Wait one
            // tick, then judge the enemy, not our own speed of the old course.
            foreach(int ownSpeed in new[]{137,1900}){
                b=new ChaseBench{Own=ownSpeed};
                near=b.Add(28,1500,1600,0);
                b.Step();b.Keep(near);b.Step();
                long given=b.Now;
                p=b.First(3000);
                Chase(b,Act.Mwd,"outrun",null,"right after Keep");
                Verify(p.At-given>=ChaseRule.TickMs && p.At-given<=1500,"one tick "+(p.At-given));
            }
            b=new ChaseBench(new ChaseRule.Intent{CruiseMps=1700,Until=600000});
            near=b.Add(28,1500,1600,0);
            b.Step();b.Keep(near);b.Run(3000);
            Verify(b.Seen.Reason=="slow_enemy" && b.Made.All(x=>x.Act!=Act.Mwd),"a faster ship needs no MWD "+b.Seen.Reason);
            ChasePass("MWD one tick after a new Keep, by the enemy's speed against this ship without MWD");

            // The recorded trap: Keep 30 on a far enemy flies us into the near one.
            b=new ChaseBench();
            far=b.Add(37,0,60,1);near=b.Add(28,0,60,0);
            b.Step();b.Keep(far);b.Run(1500);
            Verify(b.Made.Count==0,"trap at rest "+b.Seen.Reason);
            far.Closing=near.Closing=470;
            p=b.First(4000);
            Chase(b,Act.Keep,"order_on_other",0,"trap");
            Verify(p.OrderOn=="other" && p.EnemyMps==60,"trap evidence "+Json.Encode(p.Report()));
            near.Closing=far.Closing=1500;near.Speed=far.Speed=1600;
            b.Made.Clear();b.Run(4500);
            Verify(b.Made.Count==0 && b.Seen.Reason=="keep_proposed","one dash, one Keep "+b.Seen.Reason);
            b.Rule.KeepFailed();b.Run(4500);
            Verify(b.Made.Count==1 && b.Made[0].Act==Act.Keep && b.Made[0].Slot==0,"no MWD towards the threat, Keep again after a failed gesture");
            ChasePass("the trap: Keep on the near card, MWD never while the order is on the far one");

            // Rows re-sort at 5 km, where the selected one overtakes the other.
            b=new ChaseBench(new ChaseRule.Intent{CruiseMps=423,Until=600000,LimitM=3000});
            far=b.Add(8,900,1500,0);near=b.Add(5,50,219,1);
            b.Step();b.Keep(far);b.Run(4500);
            Verify(far.At<near.At && b.Seen.OrderOn=="threat" && b.Seen.Enemy.HasValue,"swap keeps the addressee "+Json.Encode(b.Seen.Report()));
            ChasePass("two namesakes swap rows, the order stays with the same one");
            b=new ChaseBench();
            far=b.Add(29.2,1400,1600,0);near=b.Add(27,0,60,1);
            b.Step();b.Keep(far);b.Run(900);
            Verify(b.Seen.OrderOn=="threat","addressee before crossing "+Json.Encode(b.Seen.Report()));
            far.Selected=false;b.Run(900);
            Verify(b.Seen.OrderOn=="unknown","no highlight, no identity "+Json.Encode(b.Seen.Report()));
            ChasePass("namesakes pass each other without a highlight, the addressee is unknown");

            // The operator may have clicked, or given a new order. Nobody knows.
            b=new ChaseBench();
            far=b.Add(36,0,60,1);near=b.Add(27,0,60,0);
            b.Step();b.Keep(far);b.Run(900);
            Verify(b.Made.Count==0,"nobody comes yet");
            b.Keep(near);near.Closing=far.Closing=300;near.Speed=far.Speed=1600;b.First(300);
            Verify(b.Seen.OrderOn=="unknown","selection changed under Keep "+Json.Encode(b.Seen.Report()));
            p=b.First(6000);
            Chase(b,Act.Keep,"keep_target_unknown",0,"unknown addressee, fast enemy");
            b.Rule.KeepConfirmed(p.CardRef.Value,b.Now);
            long keptAt=b.Now;
            p=b.First(6000);
            Chase(b,Act.Mwd,"outrun",null,"confirmed Keep");
            Verify(p.At-keptAt>=ChaseRule.TickMs && p.At-keptAt<=1500,"one tick after our own Keep "+(p.At-keptAt));
            b=new ChaseBench{Mode="E",Range=30};
            b.Add(29,300,60,0,true);b.Add(60,0,60,1);b.First(3000);
            Chase(b,Act.TellPilot,"keep_target_unknown",null,"an inherited Keep has no known addressee");
            b.Made.Clear();b.Run(15000);
            Verify(b.Made.Count==0,"said once");
            // The menu of a card gives an order and leaves the other row selected.
            foreach(string how in new[]{"menu","only_card","asked","two_cards"}){
                b=new ChaseBench();
                near=b.Add(8,0,60,how=="only_card"?-1:0);far=b.Add(11,0,60,how=="only_card"?0:how=="menu"?-1:1,true);
                b.Run(3000);
                if(how=="asked"){b.Mode=null;b.Caption=HugePanelReader.CaptionState.Prompt;b.Step();}
                b.Mode="E";b.Range=30;b.Run(900);
                far.Closing=300;b.Step();
                bool known=how=="only_card" || how=="asked";
                Verify(b.Seen.OrderOn==(known?"threat":"unknown"),"order from "+how+" "+Json.Encode(b.Seen.Report()));
            }
            ChasePass("addressee unknown after a new selection, an order from a card's menu or an inherited Keep, known after our own gesture");

            Addressee();

            // Velocity and Radial unread: slope of printed kilometres.
            b=new ChaseBench();
            near=b.Add(36,1400,1600,0);near.NoRadial=near.NoSpeed=true;
            p=b.First(8000);
            Chase(b,Act.Keep,"no_keep_order",0,"slope");
            Verify(p.ClosingFrom=="distance" && p.ClosingMps>600 && p.ClosingMps<=1500,"slope "+Json.Encode(p.Report()));
            // Velocity alone unread: gaining on a fleeing ship is proof enough,
            // but not while the distance of the last seconds still grew.
            foreach(bool opening in new[]{false,true}){
                b=new ChaseBench();
                near=b.Add(opening?20:29,opening?-1200:0,1600,0);near.NoSpeed=true;
                b.Step();b.Keep(near);b.Own=opening?2500:900;b.Run(4800);
                near.Closing=300;p=b.First(900);
                Verify(opening?p==null && b.Seen.Reason=="speed_unread":p!=null && p.Act==Act.Mwd && p.EnemyFrom=="closing" && p.EnemyMps==1200,
                    "speed from closing "+opening+" "+Json.Encode(b.Seen.Report()));
            }
            b=new ChaseBench();
            near=b.Add(28.6,60,60,0);near.NoRadial=true;
            b.Run(9000);
            Verify(b.Made.Count==0,"one kilometre step is rounding "+Json.Encode(b.Made.Select(x=>x.Report())));
            b=new ChaseBench();
            near=b.Add(28,1400,1600,0);far=b.Add(33,1400,1600,1,true);far.NoDistance=true;
            b.Run(3000);
            Verify(b.Made.Count==0 && b.Seen.Reason=="distance_unread","an unread row may be the nearest "+b.Seen.Reason);
            b=new ChaseBench();
            near=b.Add(28,1400,1600,0);near.NoRadial=true;
            b.Run(900);
            Verify(b.Made.Count==0 && b.Seen.Reason=="closing_unread","closing unread "+b.Seen.Reason);
            b=new ChaseBench{NoCards=true};
            b.Add(28,1400,1600,0);b.Run(1500);
            Verify(b.Made.Count==0 && b.Seen.Reason=="cards_unread","cards unread "+b.Seen.Reason);
            b=new ChaseBench{Mode=null};
            b.Add(28,1400,1600,0);b.Run(1500);
            Verify(b.Made.Count==0 && b.Seen.Reason=="order_unread","order unread "+b.Seen.Reason);
            b.Caption=HugePanelReader.CaptionState.Other;b.Stopping=true;b.First(3000);
            Chase(b,Act.Keep,"no_keep_order",0,"stopping is not an unread order");
            // Stopped ships show no caption. A flying one may follow any order.
            foreach(var c in new[]{HugePanelReader.CaptionState.None,HugePanelReader.CaptionState.Unread,HugePanelReader.CaptionState.Prompt})
            foreach(int mps in new[]{0,423}){
                b=new ChaseBench{Mode=null,Caption=c,Own=mps};
                b.Add(28,1400,1600,0);b.Run(1800);
                bool stands=mps==0 && c!=HugePanelReader.CaptionState.Prompt,hand=mps>0 && c==HugePanelReader.CaptionState.None;
                Verify(b.Made.Count==(stands || hand?1:0) && b.Made.All(x=>hand?x.Reason=="manual_course":x.Act==Act.Keep && x.Reason=="no_keep_order") &&
                    (stands || hand || b.Seen.Reason=="order_unread"),
                    "caption "+c+" at "+mps+" "+b.Seen.Reason);
            }
            // One unread frame between two that agree, or an unread second one.
            b=new ChaseBench();
            near=b.Add(28,1400,1600,0);b.Step();near.NoRadial=true;b.Step();near.NoRadial=false;
            Verify(b.Made.Count==0 && b.Step().Act==Act.Keep,"unread frame between "+b.Seen.Reason);
            b=new ChaseBench();
            b.Add(28,1400,1600,0);b.Step();b.Mode=null;
            Verify(b.Step().Act==Act.Keep,"caption read a moment ago "+b.Seen.Reason);
            b=new ChaseBench();
            near=b.Add(28,0,60,0);b.Step();b.Mode=null;b.Run(1800);near.Closing=1400;near.Speed=1600;b.Run(1200);
            Verify(b.Made.Count==0 && b.Seen.Reason=="order_unread","caption read too long ago "+b.Seen.Reason);
            ChasePass("a ship that stands still follows no order, one unread frame does not restart the confirmation");

            ManualCourse();

            // A tab lists only what its filter lets through.
            var rows=new[]{new OverviewContact{Icon=NpcIcon.SmallTriangle,Distance=28000},new OverviewContact{Hostile=true},new OverviewContact(),new OverviewContact{Selected=true}};
            Verify(ChaseRule.Enemies(null)==null && ChaseRule.Enemies(rows).SequenceEqual(rows.Take(2)),"stations and wrecks are not enemies");
            b=new ChaseBench();
            near=b.Add(28,1400,1600,0);b.Run(1500);b.Rule.TakeRecords();b.Made.Clear();
            b.Foes.Clear();b.Run(3000);
            Verify(b.Made.Count==0 && b.Seen.Reason=="no_rows_visible" && b.Rule.TakeRecords().All(x=>x.Kind!=ChaseRule.Kind.Threat),
                "an empty table is not safety "+b.Seen.Reason);
            ChasePass("rows without an enemy icon are left out, an empty table is unknown and never safe");

            Threats();

            // Somebody slow and near, a dash from behind.
            b=new ChaseBench{Mode=null,Caption=HugePanelReader.CaptionState.None,Own=0};
            near=b.Add(14,200,210,-1);far=b.Add(23,0,60,0,true);
            b.Run(1500);
            Verify(b.Made.Count==0 && b.Seen.Reason=="slow_enemy","cruising "+b.Seen.Reason);
            far.Closing=1100;far.Speed=1000;p=b.First(900);
            Verify(p!=null && p.Act==Act.Keep && p.Slot==0 && p.DistanceM>20000,"fast behind slow "+Json.Encode(b.Seen.Report()));
            // A crowd at equal distances has no identities, the news stays one.
            b=new ChaseBench{Own=0};
            for(int i=0;i<6;i++)b.Add(20+i*.3,1100,1200,-1);
            p=b.First(900);
            Verify(p!=null && p.Act==Act.TellPilot && p.Reason=="not_locked","crowd "+b.Seen.Reason);
            b.Made.Clear();b.Run(9000);
            Verify(b.Made.Count==0,"one attack, one message "+b.Made.Count);
            foreach(var f in b.Foes)f.Closing=-900;
            b.Run(6000);
            foreach(var f in b.Foes)f.Closing=1100;
            Verify(b.First(1500).Reason=="not_locked","a new attack is news");
            ChasePass("a slow enemy hides no dash, a crowd without identities is told once per attack");

            var none=new ChaseRule(new ChaseRule.Intent{CruiseMps=423,Until=600000});
            Verify(none.Observe(new ChaseRule.Observation{At=5}).Reason=="overview_unread","all null");
            ChasePass("unread values fall back to the slope of distance or give no proposal");

            // One press per cycle, whatever the icon shows meanwhile.
            b=new ChaseBench();
            near=b.Add(60,0,1600,0);b.Run(900);
            near.At=31000;near.Closing=1000;
            b.Step();b.Keep(near);
            Verify(b.Step().Reason=="order_settling","a caption of one frame is a hint "+b.Seen.Reason);
            Verify(b.First(6000).Act==Act.Mwd,"first press");
            long press=b.Now;
            near.Closing=300;
            b.Made.Clear();
            while(b.Now<press+1200)b.Step();
            b.Mwd=true;long glow=b.Now+300;
            b.Own=600;
            while(b.Now<glow+3000)b.Step();
            Verify(b.Made.Count==0 && b.Seen.Reason=="mwd_running","lit "+b.Seen.Reason);
            b.Mwd=false;
            while(b.Now<glow+8100)b.Step();
            Verify(b.Made.Count==0 && b.Seen.Reason=="mwd_cycle","inside the cycle "+b.Seen.Reason);
            ChasePass("one press per 10 s cycle, none while lit");

            // The cycle ends by itself. Still near: press on the first frame that
            // shows it, though the ship is still faster and gaining distance.
            Func<double,int,ChaseRule.Intent,ChaseBench> burnt=(km,keep,intent)=>{
                var n=new ChaseBench(intent);
                var foe=n.Add(km,900,1600,0);
                n.Step();n.Keep(foe);n.Range=keep;n.Mwd=true;n.Own=2400;
                for(int t=0;t<9900;t+=300){n.Step();foe.Closing=-600;}
                Verify(n.Made.All(x=>x.Act!=Act.Mwd),"no press while lit");
                n.Made.Clear();
                return n;
            };
            Func<ChaseRule.Intent> order=()=>new ChaseRule.Intent{CruiseMps=423,Until=600000};
            b=burnt(15,30,order());
            Verify(b.Seen.Mwd=="on" && !b.Seen.MwdReadyAt.HasValue,"no promise with an unknown setting");
            b.Mwd=false;p=b.Step();
            Verify(p.Act==Act.Mwd && p.Reason=="next_cycle" && p.ClosingMps<0 && p.OwnMps>p.EnemyMps,"next cycle at once "+Json.Encode(p.Report()));
            b.Run(3000);
            Verify(b.Made.Count==1,"one press "+b.Seen.Reason);
            b=burnt(15,30,order());b.Mwd=null;b.Run(900);
            Verify(b.Made.Count==0,"an unread icon may still be lit");
            b.Mwd=false;b.Capacitor=ChaseRule.MinCapacitorPct-1;b.Run(1200);
            Verify(b.Made.Count==1 && b.Made[0].Act==Act.TellPilot && b.Made[0].Reason=="capacitor_low","low capacitor "+Json.Encode(b.Made.Select(x=>x.Report()))+b.Seen.Reason);
            // Beyond the limit and growing: save the capacitor.
            b=burnt(33,400,order());b.Mwd=false;b.Step();
            Verify(b.Seen.Act==Act.None && b.Seen.Reason=="clear" && b.Rule.TakeRecords().Any(x=>x.Kind==ChaseRule.Kind.Decision && x.Facts.Reason=="clear"),
                "clear "+b.Seen.Reason);
            b.Run(6000);
            Verify(b.Made.Count==0,"no press when clear");
            // Later the normal rule decides, and there our speed counts again.
            b.Foes[0].Closing=1500;while(b.Foes[0].At>31000)b.Step();
            Verify(b.Made.Count==0 && b.Seen.Reason=="still_faster","still faster "+b.Seen.Reason);
            ChasePass("a cycle ends: the next press on the first fresh frame, none when clear, unread or low on capacitor");

            // With auto-repeat a second press would switch it off.
            foreach(bool? told in new bool?[]{null,false,true}){
                var set=order();set.MwdAutoRepeat=told;
                b=burnt(15,400,set);
                Verify(b.Seen.MwdReadyAt.HasValue==(told==false),"promise "+told+" "+b.Seen.MwdReadyAt);
                b.Run(1500);
                Verify(b.Made.Count==0 && b.Seen.MwdAutoRepeat==told,"11.7 s of glow prove nothing");
                b.Run(6000);
                Verify(b.Made.Count==(told==true?0:1) && b.Made.All(x=>x.Reason=="mwd_auto_repeat") && b.Seen.MwdAutoRepeat==true && !b.Seen.MwdReadyAt.HasValue,
                    "a longer burn is auto-repeat "+Json.Encode(b.Made.Select(x=>x.Report())));
                b.Made.Clear();b.Foes[0].At=31000;b.Run(6000);
                Verify(b.Made.Count==1 && b.Made[0].Act==Act.TellPilot && b.Made[0].Reason=="mwd_keeps_running","somebody has to switch it off "+b.Seen.Reason);
            }
            // An afterburner on a stable capacitor is meant to stay on.
            Verify(ChaseSight.Intent(30,null,ChaseRule.Propulsion.Afterburner).StaysOn && !ChaseSight.Intent(30).StaysOn,"which module stays on");
            var steady=order();steady.StaysOn=true;
            b=burnt(15,400,steady);b.Run(6000);b.Foes[0].At=31000;b.Run(6000);
            Verify(b.Made.Count==0 && b.Seen.Mwd=="on" && b.Seen.MwdAutoRepeat==true,"a module that stays on is no news "+b.Seen.Reason);
            // Two cycles with an unwatched moment between them.
            b=burnt(15,400,order());b.Step(1300);b.Run(6000);
            Verify(b.Made.Count==0 && !b.Seen.MwdAutoRepeat.HasValue,"a press may hide in a gap");
            ChasePass("a burn longer than one cycle is auto-repeat, the pilot hears it once and again beyond the limit, nothing presses while lit");

            Verify(ChaseSight.Lit(75,221,0)==false && ChaseSight.Lit(86,238,0)==null && ChaseSight.Lit(91,239,0)==true && ChaseSight.Lit(96,243,17)==true,"MWD icon");
            Verify(ChaseSight.Lit(63,180,0)==null && ChaseSight.Lit(76.2,179,0)==null && ChaseSight.Lit(89,180,22)==true,"another icon tells only that it is lit");
            // A menu, a tooltip, a countdown, a drawing nobody has recorded.
            Verify(ChaseSight.Lit(21,16,0)==null && ChaseSight.Lit(68.7,220,0)==null && ChaseSight.Lit(77,60,20)==null && ChaseSight.Lit(75,150,0)==null,"no known icon");
            b=new ChaseBench();
            near=b.Add(31,1000,1600,0);
            b.Step();b.Keep(near);b.Mwd=null;b.Run(3000);
            Verify(b.Made.Count==0 && b.Seen.Reason=="mwd_unread","hover "+b.Seen.Reason);
            // Hover is no edge: the cycle has not started, the press is free.
            b.Mwd=false;
            Verify(b.First(900).Act==Act.Mwd,"after hover");
            ChasePass("mouse over the icon is an unknown state, neither a press nor a cycle");

            foreach(string bar in new[]{"scrambled","capacitor_low","mwd_not_allowed","unknown","afterburner"}){
                b=new ChaseBench(new ChaseRule.Intent{CruiseMps=423,Until=600000,AllowMwd=bar!="mwd_not_allowed",
                    Propulsion=bar=="afterburner"?ChaseRule.Propulsion.Afterburner:ChaseRule.Propulsion.Unknown});
                if(bar=="scrambled" || bar=="afterburner")b.Scrambled=true;
                if(bar=="capacitor_low")b.Capacitor=ChaseRule.MinCapacitorPct-1;
                near=b.Add(31,1000,1600,0);
                b.Step();b.Keep(near);b.First(3000);
                bool open=bar=="unknown" || bar=="afterburner";
                Chase(b,open?Act.Mwd:Act.TellPilot,open?"outrun":bar,null,"bar "+bar);
            }
            ChasePass("known scrambler, low capacitor or no permission tells the pilot, unknown does not forbid, an afterburner ignores a scrambler");

            b=new ChaseBench();
            b.Add(28,1400,1600,-1);b.First(3000);
            Chase(b,Act.TellPilot,"not_locked",null,"no card");
            Verify(b.Step().Reason=="told","told once "+b.Seen.Reason);
            b=new ChaseBench();
            b.Add(28,1400,1600,-1);b.Add(28.2,1400,1600,0,true);b.Run(1200);
            Verify(b.Made.Count==0 && b.Seen.Reason=="card_unclear","one card fits both "+b.Seen.Reason);
            b=new ChaseBench(new ChaseRule.Intent{CruiseMps=423,Until=600000,AllowKeep=false});
            b.Add(28,1400,1600,0);b.First(3000);
            Chase(b,Act.TellPilot,"keep_not_allowed",null,"Keep not allowed");
            ChasePass("threat without a card tells the pilot, a card that fits two is nobody's");

            // Our own 420 m/s is what closes on a slow enemy.
            b=new ChaseBench();
            b.Add(29,480,60,0,true);b.Run(6000);
            Verify(b.Made.Count==0 && b.Seen.Reason=="slow_enemy","own approach "+b.Seen.Reason);
            b=new ChaseBench();
            near=b.Add(32,480,60,0);
            b.Step();b.Keep(near);b.Run(3000);
            Verify(b.Made.Count==0 && b.Seen.Reason=="slow_enemy","Keep comes to its own range "+b.Seen.Reason);
            ChasePass("our own flight towards a slow enemy is not a chase");

            // Keep flies away from one at 25 km, the other is on that course.
            b=new ChaseBench();
            near=b.Add(25,-300,120,0);far=b.Add(36,520,120,1);
            b.Step();b.Keep(near);
            p=b.First(16000);
            Chase(b,Act.TellPilot,"between_enemies",null,"opposite sides");
            Verify(p.Direction=="toward_other" && p.OrderOn=="other","direction "+Json.Encode(p.Report()));
            ChasePass("flight from one enemy brings us to another, the pilot is told");
            // Keep leaves one at 28 km, now the other comes from an unknown side.
            b=new ChaseBench();
            near=b.Add(28,1500,1600,0);far=b.Add(37,0,1600,1);
            p=b.First(3000);
            Verify(p.Act==Act.Keep && p.Slot==0,"first side");
            near.Closing=0;b.Keep(near);b.Run(900);
            far.Closing=1700;
            p=b.First(8000);
            Chase(b,Act.TellPilot,"between_enemies",null,"back and forth");
            Verify(p.Direction=="unknown","no bearing "+Json.Encode(p.Report()));
            ChasePass("a turn that may lead back to a nearer enemy is the pilot's decision");
            // But not when the other is about to be far nearer.
            b=new ChaseBench();
            near=b.Add(26,0,1600,0);far=b.Add(21,1500,1600,1);
            b.Step();b.Keep(near);b.First(3000);
            Chase(b,Act.Keep,"order_on_other",1,"much nearer");
            // The caption is hidden for three seconds, the selection is not.
            b=new ChaseBench();
            far=b.Add(37,0,60,1);near=b.Add(28,0,60,0);
            b.Step();b.Keep(far);b.Run(900);
            b.Mode=null;b.Run(3000);b.Mode="E";
            far.Closing=near.Closing=470;b.First(3000);
            Chase(b,Act.Keep,"order_on_other",0,"caption gap");
            ChasePass("order on the farther of two, and through a hidden caption while the selection stays");

            b=new ChaseBench(new ChaseRule.Intent{CruiseMps=423,Until=2500});
            b.Add(45,1400,1600,0);
            b.Run(1500);
            Verify(b.Made.Count==0,"far");
            b.Foes[0].At=28000;b.Run(6000);
            Verify(b.Made.Count==0 && b.Seen.Reason=="intent_expired","expired "+b.Seen.Reason);
            ChasePass("an expired intent proposes nothing");

            // Everything needed for a later summary leaves as typed records.
            b=new ChaseBench();
            far=b.Add(45,0,60,1);near=b.Add(31,1000,1600,0);
            b.Step();b.Keep(near);b.First(3000);
            near.Closing=-500;b.Run(1200);
            far.At=31000;far.Closing=1500;near.Closing=0;b.Run(900);
            near.NoDistance=true;b.Run(1800);
            var log=b.Rule.TakeRecords();
            var threats=log.Where(x=>x.Kind==ChaseRule.Kind.Threat).ToArray();
            var press1=log.Single(x=>x.Kind==ChaseRule.Kind.Decision && x.Facts.Act==Act.Mwd);
            Verify(threats.Length>=3 && threats[0].Enemy.HasValue && !threats[0].Before.HasValue && !threats[1].Enemy.HasValue &&
                threats[1].Before==threats[0].Enemy && threats[2].Enemy.HasValue && threats[2].Enemy!=threats[0].Enemy,
                "threat changes "+Json.Encode(threats.Select(x=>new {x.At,x.Enemy,x.Before}).ToArray()));
            Verify(press1.Enemy==threats[0].Enemy && press1.Facts.DistanceM.HasValue && press1.Facts.Reason=="outrun" &&
                log.Any(x=>x.Facts.Reason=="distance_unread") && log.Any(x=>x.Facts.MwdReadyAt==press1.At+ChaseRule.CycleMs) &&
                log.Zip(log.Skip(1),(x,y)=>x.At<=y.At).All(x=>x) && log.Length<b.Now/300,"decisions "+Json.Encode(log.Select(x=>x.Facts.Reason).ToArray()));
            Verify(b.Rule.TakeRecords().Length==0 && b.Rule.Lost==0,"taken once");
            ChasePass("decisions, changes of threat, unread values and the next press leave as records");

            Verify(typeof(ChaseRule).GetFields(BindingFlags.Instance|BindingFlags.NonPublic).All(f=>
                !typeof(Delegate).IsAssignableFrom(f.FieldType) && f.FieldType!=typeof(PilotChannel) && f.FieldType!=typeof(InputAuthority)),
                "the rule holds nothing it could act with");
        }

        // A local recording of the operator's own flight. It shows what the rule
        // would have proposed, never what would have followed. Per frame: 1 cards,
        // 2 Selected Item and Overview, 3 ship HUD.
        static void ChaseReplay(string dir,int limitKm,bool all,int? cruise,ChaseRule.Propulsion propulsion){
            var rule=new ChaseRule(ChaseSight.Intent(limitKm,cruise,propulsion));
            string mode="",reason="";
            bool? mwd=false;
            int frames=0,made=0;
            foreach(var shot in ChaseSight.Recording(dir)){
                long ms=shot.At;
                using(var cards=new Bitmap(shot.Files+"-1.png"))using(var panel=new Bitmap(shot.Files+"-2.png"))
                using(var ship=new Bitmap(shot.Files+"-3.png")){
                    var o=ChaseSight.Read(cards,panel,ship,ms).Seen;
                    var p=rule.Observe(o);
                    frames++;
                    string head=(ms/1000.0).ToString("0.0",CultureInfo.InvariantCulture)+"s #"+shot.N+" ";
                    string order=o.Mode??(o.Caption==HugePanelReader.CaptionState.Other?"other":null);
                    if(order!=null && order!=mode)Console.WriteLine(head+"  operator: mode "+(mode=order)+" "+o.RangeKm);
                    if(o.MwdOn.HasValue && o.MwdOn!=mwd)Console.WriteLine(head+"  operator: MWD "+((mwd=o.MwdOn)==true?"lit":"out"));
                    if(p.Act!=Act.None){made++;Console.WriteLine(head+p.Act.ToString().ToUpperInvariant()+" "+Json.Encode(p.Report()));}
                    string now=p.Reason+" enemy="+p.Enemy+" on="+p.OrderOn;
                    if(all && p.Act==Act.None && now!=reason)Console.WriteLine(head+"  "+now+" d="+p.DistanceM+" c="+p.ClosingMps);
                    reason=now;
                }
            }
            Console.WriteLine("chase replay limit="+limitKm+" km frames="+frames+" proposals="+made);
        }
    }
}
