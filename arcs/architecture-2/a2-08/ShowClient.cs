#if !AUTHORITY_TESTS || !DIRECT_GUARD_TESTS
#error Only for the offline Demo builds.
#endif
// Each test uses only a part of the client.
#pragma warning disable 0649
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;

namespace EveOS
{
    // The virtual client of the show. Every pixel is cut from one local
    // recording of a real fight, the client only decides which piece is shown:
    // caption, speed, module icons, the row and the card of the only enemy.
    // It obeys nothing but the keys and clicks that reach the simulator. A group
    // is put together from the same pieces: a row and a card for each enemy, all
    // with one name. No recording shows several cards of a group on black space.
    sealed class ShowClient : IDisposable
    {
        // Frame of the recording and the number a person reads in it.
        static readonly int[,] rowAt={{555,32000},{561,31000},{571,30000},{577,29000},{582,28000},{586,27000},{590,26000},{594,25000},{597,24000},{598,23000},
            {600,22000},{602,21000},{603,20000},{605,19000},{607,18000},{610,17000},{612,16000},{613,15000},{615,14000},{617,13000},{618,12000},{620,11000},
            {621,9837},{622,8896},{623,7970},{1190,7892},{1183,7775},{1173,7551},{1199,7147},{1202,6830},{1204,6499},{1207,6168},{1211,5702},{1213,5427},
            {1140,5187},{769,4837},{767,4545},{766,4235},{631,3890},{634,3758},{645,3462},{648,3232},{651,2971},{654,2689}};
        static readonly int[,] cardAt={{555,32000},{564,31000},{575,30000},{580,29000},{584,28000},{590,27000},{592,26000},{594,25000},{598,24000},{600,23000},
            {602,21000},{605,19000},{608,18000},{611,17000},{613,16000},{615,14000},{618,13000},{620,11000},{624,8871},{1188,7878},{1182,7695},{1198,7476},
            {1200,7199},{1203,6890},{1204,6564},{1206,6237},{1211,5921},{1213,5626},{1215,5364},{1140,5184},{769,4408},{765,3792},{762,3188},{760,2601}};
        static readonly int[,] radialAt={{555,-217},{567,-358},{573,-513},{586,-619},{611,-1497},{613,-1704},{623,-1746},{1140,8},{1178,-43},{1165,563},{753,494}};
        static readonly int[,] ownAt={{555,0},{568,42},{570,129},{571,170},{572,212},{573,243},{575,285},{577,324},{579,347},{582,373},{588,400},{600,415},
            {1155,432},{1156,604},{1157,728},{1159,1183},{1160,1339},{1162,1522},{1164,1678},{1168,1778},{1178,1829}};
        static readonly int[] losing={555,641,654,659,686,691,707,728,734,766,768,881,905,918,957};
        const int Pace=380,MwdMs=10000;
        static readonly Rectangle Caption=new Rectangle(170,45,310,70),Speed=new Rectangle(76,332,58,28),
            Distance=new Rectangle(30,215,64,19),Speeds=new Rectangle(325,215,215,19),CardText=new Rectangle(45,108,95,20),Card=new Rectangle(45,0,95,130);
        internal static readonly Point Portrait=new Point(1469,38);

        // One of a group. The active one lives in RangeM and ClosingMps.
        internal sealed class Foe {
            internal double RangeM;internal bool Row=true;internal long? RowEnds;
            // A pilot on the tab Targets. Comes: when he appears there in warp.
            internal Color Paint;
            internal int Who;
            internal long Comes=long.MinValue,Goes=long.MaxValue/2;
            // The client takes the click and locks nobody.
            internal bool Refuses;
            // Another name on his card.
            internal bool Renamed;
            // Nobody can lock him so long after his warp (#160). Breaks: clicks that
            // came while his lock was under way. Marks: what is drawn around his icon.
            internal int ShieldMs,Breaks;
            internal long LockAt=long.MinValue/2,FlashAt=long.MinValue/2;
            internal bool Pending;
            // What his card shows, and since when.
            internal double CardM;internal long CardAt=long.MinValue/2;
        }
        // Cards from the right, null is the gap a dead one leaves for a moment.
        internal readonly List<Foe> Slots=new List<Foe>(),Rows=new List<Foe>();
        internal Foe Target,Selected;
        long? gapEnds,captionEnds;
        // The caption or the web of a dead target that will not go away.
        internal bool CaptionStays,WebStays;
        // The modules the blueprint uses. The enemy runs once they are all on.
        internal string Needs="24";
        internal void Group(params double[] ranges){
            foreach(double m in ranges){var f=new Foe{RangeM=m};Slots.Add(f);Rows.Add(f);}
            Target=Selected=Slots[0];RangeM=Target.RangeM;
        }
        // Next picture: the client has another active card.
        internal readonly System.Collections.Concurrent.ConcurrentQueue<Action> Next=new System.Collections.Concurrent.ConcurrentQueue<Action>();
        void Activate(Foe f){Target.RangeM=RangeM;Target=f;if(f!=null)RangeM=f.RangeM;}
        // As recorded: the card goes at once or leaves a gap, the row goes up to
        // 1.3 s before or .8 s after it. Then the caption goes with the row.
        internal void Kill(Foe f,bool gap=false,bool rowFirst=false){
            Next.Enqueue(()=>{
                f.RowEnds=Now+(rowFirst?0:800);
                bool active=f==Target;
                Action card=()=>{
                    int i=Slots.IndexOf(f);
                    if(gap){Slots[i]=null;gapEnds=Now+1200;}else Slots.RemoveAt(i);
                    if(!active)return;
                    Activate(Slots.FirstOrDefault(x=>x!=null)??new Foe{RangeM=RangeM});
                    Selected=null;scrambler=null;if(!WebStays)web=null;
                };
                if(active && !CaptionStays)captionEnds=f.RowEnds;
                if(rowFirst)later=new KeyValuePair<long,Action>(Now+1000,card);else card();
            });
        }
        KeyValuePair<long,Action> later;
        // The tab Targets, put together from the crops of the flight of 28 December
        // (private, the list stands in WakeTests). Rows only for those in Pilots.
        // An NPC that is locked has a card and no row there.
        internal readonly List<Foe> Pilots=new List<Foe>();
        int born;
        internal static readonly Color Red=Color.FromArgb(102,6,5),Orange=Color.FromArgb(130,50,4),Blue=Color.FromArgb(31,69,132),Grey=Color.FromArgb(95,97,96),Violet=Color.FromArgb(90,30,120);
        const int SwiftMs=1300,BrakeMs=700,GoingMs=900;
        // How long the client locks.
        internal int LockMs=1500;
        // Another tab is open, the heading is hidden, a window stands over the rows.
        // Stuck: a click on another card changes nothing.
        internal volatile bool Stuck,OtherTab,Bare,NoHeading,Window;
        Bitmap tab;
        Dictionary<string,Bitmap> strips;
        int firstRow;
        internal void Targets(string crops){
            Func<string,int,Bitmap> panel=(name,y)=>{
                var p=new Bitmap(544,610,PixelFormat.Format32bppRgb);
                using(var g=Graphics.FromImage(p)){
                    g.Clear(Color.FromArgb(10,11,12));
                    foreach(var c in y>150?new[]{new{Name="121138-669",X=6,Y=12},new{Name=name,X=6,Y=y}}:new[]{new{Name=name,X=y==0?-206:6,Y=y}})
                        using(var b=new Bitmap(Path.Combine(crops,c.Name+".jpg")))g.DrawImage(b,new Rectangle(c.X,c.Y,b.Width,b.Height),0,0,b.Width,b.Height,GraphicsUnit.Pixel);
                    Edges(g,0,141,610);
                }
                return p;
            };
            tab=panel("121138-669",12);
            strips=new Dictionary<string,Bitmap>();
            foreach(var x in new[]{new{Name="121142-673",Y=205},new{Name="121145-676",Y=12},new{Name="121147-678",Y=12},new{Name="121154-686",Y=0}})using(var p=panel(x.Name,x.Y)){
                HugeOverview.Header h;
                firstRow=HugePanelReader.PilotRows(p,out h)[0].Contact.Row;
                strips[x.Name.Substring(7)]=p.Clone(new Rectangle(0,firstRow-9,544,19),PixelFormat.Format32bppRgb);
            }
        }
        // Comes in warp, 12 km away he is out of it.
        internal Foe Comes(Color paint,int inMs=0,double at=12000){
            var f=new Foe{RangeM=at,Paint=paint,Who=born++,Comes=Now+inMs};
            Next.Enqueue(()=>Pilots.Add(f));
            return f;
        }
        internal Foe Stands(Color paint,double at){
            var f=new Foe{RangeM=at,Paint=paint,Who=born++};
            Next.Enqueue(()=>Pilots.Add(f));
            return f;
        }
        internal bool Out(Foe f){return Now>=f.Comes+SwiftMs+BrakeMs || f.Comes==long.MinValue;}
        bool Shielded(Foe f){return Now<Math.Max(0,f.Comes)+SwiftMs+BrakeMs+f.ShieldMs;}
        internal void Leave(Foe f){f.Goes=Now;}
        // As recorded: grey corners that run in and out while the client locks, and
        // on one picture after a click it refuses. Then two white arrows.
        void Mark(Graphics g,Foe f,int x,int y){
            Action<int,int,int,Color> put=(i,j,n,c)=>{using(var ink=new SolidBrush(c))g.FillRectangle(ink,x+i,y+j,n<0?1:n,n<0?-n:1);};
            if(Slots.Contains(f)){
                foreach(int s in new[]{-1,1})foreach(var p in new[]{new Point(3,0),new Point(4,0),new Point(5,0),new Point(4,-1),new Point(4,1),new Point(5,-1),new Point(5,1),new Point(6,-1),new Point(6,1),new Point(6,-2),new Point(6,2),new Point(6,-3),new Point(6,3)})
                    put(s*p.X,p.Y,1,Color.FromArgb(235,230,230));
            }else if(f.Pending || Now-f.FlashAt<300){
                int k=new[]{7,6,5,4,3}[(int)(Now/130%5)];
                var grey=Color.FromArgb(120,200,200,200);
                foreach(int sx in new[]{-1,1})foreach(int sy in new[]{-1,1})for(int i=0;i<4;i++)for(int two=0;two<2;two++){
                    put(sx*(k+i),sy*(k+two),1,grey);
                    if(i>1)put(sx*(k+two),sy*(k+i),1,grey);
                }
            }
        }
        // A locked NPC: a card, and no row on this tab.
        internal Foe Npc(double at){var f=new Foe{RangeM=at};Slots.Add(f);if(Target==null){Target=Selected=f;RangeM=at;}return f;}
        readonly List<KeyValuePair<long,Action>> timed=new List<KeyValuePair<long,Action>>();
        Foe[] Shown {get{return Pilots.Where(f=>Now>=f.Comes && Now<f.Goes+GoingMs).OrderBy(f=>Now<f.Comes+SwiftMs?653000:f.RangeM).ToArray();}}
        internal void Gone(Foe f){Next.Enqueue(()=>Unlock(f));}
        void Unlock(Foe f){
            int i=Slots.IndexOf(f);
            if(i<0)return;
            Slots.RemoveAt(i);
            if(f==FiresAt)FiresAt=null;
            if(f!=Target)return;
            scrambler=web=null;Ordered=false;coasts=true;Selected=null;
            Activate(Slots.FirstOrDefault()??new Foe{RangeM=RangeM});
        }
        static void Paint(Graphics g,Bitmap from,Rectangle part,Point to,Color old,Color fill){
            Func<int,int,float> k=(a,b)=>(255f-b)/(255f-a);
            float r=k(old.R,fill.R),gr=k(old.G,fill.G),b2=k(old.B,fill.B);
            using(var ink=new ImageAttributes()){
                ink.SetColorMatrix(new ColorMatrix{Matrix00=r,Matrix11=gr,Matrix22=b2,Matrix40=1-r,Matrix41=1-gr,Matrix42=1-b2});
                g.DrawImage(from,new Rectangle(to,part.Size),part.X,part.Y,part.Width,part.Height,GraphicsUnit.Pixel,ink);
            }
        }
        // The line of the client around a window, as on the pictures of 29 December. The
        // cuts of the flight begin inside it. A window that ends at 610 goes on below.
        static void Edges(Graphics g,int x,int top,int end){
            using(var line=new SolidBrush(Color.FromArgb(20,20,20)))using(var soft=new SolidBrush(Color.FromArgb(15,15,15))){
                g.FillRectangle(line,x,top,1,end-top);g.FillRectangle(line,x+543,top,1,end-top);g.FillRectangle(soft,x+542,top,1,end-top);
                g.FillRectangle(soft,x,top,544,1);g.FillRectangle(line,x,top+1,544,1);
                if(end<610 || end>640){g.FillRectangle(line,x,end-2,544,1);g.FillRectangle(soft,x,end-1,544,1);}
            }
        }
        // A window with the other tabs right under the one of Targets (#184): a table
        // of its own, with gates, stations and the same pilots, and without Militia.
        // Loose: a menu over the edge between them. Bar: the list of Targets is longer.
        internal volatile int SecondAt;
        // Where that pilot stands on the grid of the first list, or so many pixels off it.
        internal int OnGrid(int off){return firstRow+(int)(15*19.185)-103+off;}
        internal volatile bool Loose,Bar;
        internal const int SecondHigh=330;
        internal volatile int Tabbed;
        internal Rectangle SecondTab {get{return new Rectangle(1376+60,SecondAt+26,50,18);}}
        void Other(Graphics g){
            int at=SecondAt,y=at+84;
            using(var ground=new SolidBrush(Color.FromArgb(10,11,12)))using(var font=new Font("Consolas",12,GraphicsUnit.Pixel)){
                g.FillRectangle(Brushes.Black,1376,at,544,1008-at);
                g.FillRectangle(ground,1376,at,544,SecondHigh);
                Edges(g,1376,141,at);
                g.DrawImage(tab,new Rectangle(1376,y-28,544,18),0,firstRow-28,544,18,GraphicsUnit.Pixel);
                g.FillRectangle(ground,1376+226,y-28,70,18);
                g.DrawString("Size",font,Brushes.Gray,1376+240,y-26);
                using(var line=new SolidBrush(Color.FromArgb(20,20,20)))g.FillRectangle(line,1376,at+47,544,2);
                for(int i=0;i<4;i++)g.DrawString(new[]{"General","PvE","Loot","Travel"}[i],font,i==Tabbed?Brushes.White:Brushes.Gray,1376+13+50*i,at+28);
                Edges(g,1376,at,at+SecondHigh);
                int n=0;
                Action<string> thing=text=>g.DrawString(text,font,Brushes.WhiteSmoke,1376+42,y+(int)(n++*19.185)-7);
                thing("744 m  Gate      Stargate");
                foreach(var f in Shown)Row(g,f,y+(int)(n++*19.185)-9);
                foreach(string text in new[]{"21 km  Station   Caldari Ad","53 km  Depot     Mobile Dep","2.4 AU Planet    Planet"})thing(text);
            }
            if(Loose)g.FillRectangle(Brushes.DimGray,1376,at-6,544,14);
        }
        void Table(Graphics g){
            // Bare: nothing stands on that tab. On the recorded one an NPC does.
            if(OtherTab){Put(g,550,2,new Rectangle(0,0,544,610));if(Bare)using(var ground=new SolidBrush(Color.FromArgb(10,11,12)))g.FillRectangle(ground,1376+12,215,518,395);return;}
            g.DrawImage(tab,1376,0,544,610);
            if(NoHeading)g.FillRectangle(Brushes.Black,1376+290,196,60,16);
            int i=0;
            foreach(var f in Shown){
                Row(g,f,firstRow+(int)(i*19.185)-9);
                i++;
            }
            if(Bar)using(var bar=new SolidBrush(Color.FromArgb(84,126,139)))g.FillRectangle(bar,1376+526,firstRow-9,2,80);
            if(Window)g.FillRectangle(Brushes.DimGray,1390,firstRow-12,200,120);
            if(SecondAt>0)Other(g);
        }
        void Row(Graphics g,Foe f,int y){
            string look=Now>=f.Goes?"686":Now<f.Comes+SwiftMs?"673":!Out(f)?"676":"678";
            using(var row=(Bitmap)strips[look].Clone()){
                // Another name: the same letters in another order, eight of them.
                if(f.Who>0)using(var r=Graphics.FromImage(row))for(int part=0;part<4;part++)
                    r.DrawImage(strips[look],new Rectangle(100+18*part,0,18,19),100+18*((part*(f.Who/4%2==0?1:3)+f.Who)%4),0,18,19,GraphicsUnit.Pixel);
                // Only what the client paints. The margins and the line belong to the window.
                Paint(g,row,new Rectangle(13,0,518,19),new Point(1376+13,y),row.GetPixel(300,1),f.Paint);
                if(look=="678"){
                    var cell=Part(Near(rowAt,f.RangeM),2);
                    Paint(g,cell,Distance,new Point(1376+Distance.X,y),cell.GetPixel(300,Distance.Y+2),f.Paint);
                }
                Mark(g,f,1376+22,y+9);
            }
        }
        // As recorded: he comes straight on, and a card repaints once in so many ms.
        internal volatile int Rush,CardEveryMs;
        double OnCard(Foe f){
            if(CardEveryMs==0)return f.RangeM;
            if(Now-f.CardAt>=CardEveryMs){f.CardAt=Now;f.CardM=f.RangeM;}
            return f.CardM;
        }
        // Another one stands in his place, and as many cards as before. This one
        // does not come.
        internal void Swap(Foe f,Foe by){Next.Enqueue(()=>{int i=Slots.IndexOf(f);if(i<0)return;Rush=0;Slots[i]=by;Activate(by);Selected=by;});}
        internal void Choose(Foe f){Next.Enqueue(()=>{Activate(f);Selected=f;});}
        internal void Unlock(){Next.Enqueue(()=>Slots.Clear());}
        internal int Slot {get{return Target==null?0:Math.Max(0,Slots.IndexOf(Target));}}

        readonly string root;
        readonly Dictionary<string,Bitmap> cache=new Dictionary<string,Bitmap>();
        readonly Stopwatch clock=Stopwatch.StartNew();
        internal readonly Demo Panel=new Demo{Width=1920,Height=1008,TestDpi=120};
        // What was pressed and when, counted from the birth of the client.
        internal readonly List<KeyValuePair<long,string>> Log=new List<KeyValuePair<long,string>>();
        internal Action<string> Pressed;
        internal long Now {get{return clock.ElapsedMilliseconds;}}

        // The world.
        internal double RangeM=31000,OwnMps,ClosingMps=217;
        internal bool Ordered,Obeys=true,Escapes,Locked=true,OtherCard,Second,Falling,Empty,Orbit30,BlindCard,NamelessCard;
        // The operator may move the Overview window down.
        internal int LowerPx;
        // A window over the cards and Overview.
        internal volatile bool Covered;
        // The picture of another drive over the recorded one, from the profile of
        // the HUD. The ring around it and its timer stay as recorded.
        internal volatile bool Afterburner;
        static readonly ModuleIcon[] burner=HudProfile.Load().Icons.Where(i=>i.Module=="afterburner").ToArray();
        void Drive(Graphics g){
            var at=HugeHud.SlotCenter("middle-1").Value;
            Tile(g,burner[0],at,mwd.HasValue?.5+.5*Math.Sin((Now-mwd.Value)/300.0):0);
        }
        static void Tile(Graphics g,ModuleIcon look,Point at,double glow){
            for(int i=0;i<81;i++){
                Func<int,int> c=k=>(int)(look.Idle[3*i+k]+glow*(look.Glow[3*i+k]-look.Idle[3*i+k]));
                using(var ink=new SolidBrush(Color.FromArgb(c(0),c(1),c(2))))g.FillRectangle(ink,at.X-13+3*(i%9),at.Y-13+3*(i/9),3,3);
            }
        }
        // A launcher in upper-1, painted from the profile of the HUD: the picture, the
        // plate with the charges, the plate of the group, the ring. It has its own
        // target, as in the client: another active card does not turn it.
        internal volatile bool Rockets;
        static readonly ModuleIcon[] rocket=HudProfile.Load().Icons.Where(i=>i.Module=="rocket_launcher").ToArray();
        internal Foe FiresAt;
        long firedAt;
        internal void Fire(){FiresAt=FiresAt==null?Target:null;firedAt=Now;}
        void Rack(Graphics g){
            var at=HugeHud.SlotCenter("upper-1").Value;
            bool on=FiresAt!=null && Now>=firedAt+LagMs;
            g.FillRectangle(Brushes.Black,at.X-28,at.Y-26,53,53);
            double glow=on?.65+.35*Math.Sin((Now-firedAt)/300.0):0;
            using(var disc=new SolidBrush(on?Color.FromArgb(90+(int)(40*glow),90+(int)(90*glow),90+(int)(105*glow)):Color.FromArgb(51,51,51)))g.FillEllipse(disc,at.X-20,at.Y-20,40,40);
            Tile(g,rocket[0],at,glow);
            g.FillRectangle(Brushes.Black,at.X-10,at.Y+7,20,12);
            using(var font=new Font("Arial",14,FontStyle.Bold,GraphicsUnit.Pixel))g.DrawString((40-(on?(Now-firedAt)/3000:0)).ToString(),font,Brushes.White,at.X-10,at.Y+5);
            using(var grey=new SolidBrush(Color.FromArgb(135,135,135)))g.FillRectangle(grey,at.X-27,at.Y+6,14,14);
            if(!on)return;
            using(var white=new Pen(Color.FromArgb(200,205,205),3))g.DrawArc(white,at.X-23,at.Y-23,46,46,-80,60+(Now-firedAt)%3000/12);
            using(var blue=new SolidBrush(Color.FromArgb(95,195,230)))g.FillRectangle(blue,at.X-3,at.Y-24,7,4);
        }
        // Keep at Range is put together, no recording shows it at this range: the
        // heading and the hint "Keep at Range" under the held key are cut from the
        // recorded heading "Keeping at Range" (N120), at the places where the reader
        // was calibrated for the client. The line below is the recorded one of the
        // orbit, "5,000 m". With Beacon it says 6,500 m: ",500 m" from there, the 6
        // from a recorded speed. "Click target" is written here, nothing reads it.
        const string motion="arcs/architecture-2/a2-08/ar-00/huge-hud/samples/motion/";
        bool keeping;
        // HUD of the fight of 28 December, not published: the caption "Orbiting,
        // Beacon - 2,500 m" and the same with the tooltip of the launcher over it.
        internal static string Beacon,Explained;
        void Cut(Graphics g,string file,Rectangle from,int x,int y){
            g.DrawImage(Strip(file),new Rectangle(620+x,602+y,from.Width,from.Height),from,GraphicsUnit.Pixel);
        }
        void Keep(Graphics g){
            g.FillRectangle(Brushes.Black,620+Caption.X,602+Caption.Y,Caption.Width,41);
            Cut(g,motion+"N120-hud.png",new Rectangle(124,34,204,32),124,54);
            if(Beacon==null)return;
            g.FillRectangle(Brushes.Black,620+355,602+86,70,20);
            g.DrawImage(Part(1156,3),new Rectangle(620+360,602+89,9,14),99,341,9,14,GraphicsUnit.Pixel);
            Cut(g,Beacon,new Rectangle(336,88,50,17),369,88);
        }
        void Hint(Graphics g){
            g.FillRectangle(Brushes.Black,620+100,602+25,330,110);
            Cut(g,motion+"N120-hud.png",new Rectangle(127,38,50,28),159,58);
            Cut(g,motion+"N120-hud.png",new Rectangle(228,38,98,28),230,58);
            using(var font=new Font("Segoe UI",13,GraphicsUnit.Pixel))g.DrawString("Click target",font,Brushes.Silver,620+190,602+90);
        }
        // The tooltip of a module: over the caption while the mouse rests on the
        // rack, or for good. Recorded, else painted where it stood in that fight.
        internal volatile bool Tooltip,TooltipStays;
        internal static readonly Point Launcher=new Point(981,837);
        static readonly Rectangle rack=Rectangle.FromLTRB(955,810,1260,990);
        void Explain(Graphics g){
            var box=new Rectangle(853,612,254,190);
            if(Explained!=null){Cut(g,Explained,new Rectangle(233,10,box.Width+1,box.Height+1),233,10);return;}
            using(var fill=new SolidBrush(Color.FromArgb(235,8,9,10)))g.FillRectangle(fill,box);
            using(var edge=new Pen(Color.FromArgb(40,42,44)))g.DrawRectangle(edge,box);
            using(var font=new Font("Segoe UI",15,GraphicsUnit.Pixel))
                for(int i=0;i<5;i++)g.DrawString(new[]{"4x Rocket Launcher I","39 Rocket","Max flight range 11 km","Damage Per Second 72.9","247 HP damage"}[i],font,Brushes.White,box.X+38,box.Y+18+34*i);
        }
        // The ship still follows an older order to something else and moves.
        bool elsewhere;
        // "W" or "E": until our click the ship already circles or keeps off something,
        // and the caption looks just like that of our own order.
        internal volatile string Around;
        internal void Elsewhere(){elsewhere=coasts=true;OwnMps=181;}
        internal string Dead="";
        // One spoilt picture: "crowd", "card", "table", "blank" or "cards".
        internal string Spoil;
        long? mwd,scrambler,web,away,falling;
        int escapes;
        long last;
        bool coasts;

        // Cards of two other recordings, with whatever stood below the distance:
        // a number of the tactical grid, and the icon the client draws there for
        // a module that works on the target.
        readonly string[] cards;
        static readonly int[,] scavenger={{1,27000},{2,25000},{4,24000},{8,23000},{14,22000},{19,21000},{21,19000},{23,18000},{24,16000},{28,15000},
            {29,13000},{31,12000},{33,9959},{36,8428},{38,6995},{39,5737},{41,4794},{44,4373}},
            webbed={{44,9602},{51,9264},{55,8933},{57,8550},{59,8133},{62,7695},{66,7244},{68,6787},{70,6328},{72,5871},{76,5420},{77,4978},{79,4550},{81,4144}};
        // The ship is lost: its locks and its modules go, the HUD is that of a capsule
        // from a recording, not published. DialHidden: something over a part of the shield arc.
        // HudHidden: over the modules as well.
        internal volatile bool DialHidden,HudHidden;
        internal static string[] Capsules=new string[0];
        volatile string pod;
        internal long LostAt=-1;
        internal void Lose(string capsule){Next.Enqueue(()=>{pod=capsule;LostAt=Now;Slots.Clear();FiresAt=null;Target=Selected=null;mwd=scrambler=web=null;Ordered=false;});}
        // A picture for somebody who looks beside the session.
        readonly object world=new object();
        internal Bitmap Peek(){if(Panel.InBackground)throw new FocusUnavailable("wrong_foreground_client");if(CaptureMs>0)Thread.Sleep(CaptureMs);lock(world)return Draw();}
        // How long one capture takes. The live client is slower than this one.
        internal int CaptureMs;
        internal ShowClient(string folder,string[] other){
            root=folder;cards=other;
            Panel.Hand(1200,300);
            Panel.OnCapture=()=>{if(CaptureMs>0)Thread.Sleep(CaptureMs);var old=Panel.TestBoard;lock(world)Panel.TestBoard=Draw();if(old!=null)old.Dispose();};
            Panel.AfterEffect=Feel;
        }
        void Feel(string kind,int code){
            string what=null;
            if(kind=="key.down" && Panel.Held(18) && code>=112 && code<=115){
                what="Alt+F"+(code-111);
                if(Dead.IndexOf((char)('0'+code-111))<0){
                    if(code==112)mwd=mwd??Now;
                    if(code==113 && RangeM<9000)scrambler=scrambler??Now;
                    if(code==115 && RangeM<10000)web=web??Now;
                }
            }
            if(kind=="key.down" && code==112 && !Panel.Held(18) && !Panel.Held(16) && Rockets){
                what=FiresAt!=null?"F1 off":Target==null?"F1 nobody":Pilots.Contains(Target)?"F1 pilot "+Target.Who:"F1 npc";
                Fire();
            }
            // The drone keys of the pilot.
            if(kind=="key.down" && (code==70 || code==82) && Panel.Held(16))what="Shift+"+(char)code;
            if(kind=="button.down" && Panel.Held(17)){
                // Ctrl and a click on a row lock that enemy.
                int row=(Panel.Cursor.Y-215)/19;
                what="Ctrl+row "+row;
                if(SecondAt>0 && Panel.Cursor.Y>=SecondAt)what="Ctrl+other window";
                else if(strips!=null){
                    var f=Shown.ElementAtOrDefault(row);
                    what="Ctrl+"+(f==null || OtherTab?"nothing":"pilot "+f.Who);
                    if(f!=null && !OtherTab)Next.Enqueue(()=>{
                        // Nobody knows what the client does then. Here the lock is lost.
                        if(f.Pending){f.Breaks++;f.Pending=false;f.LockAt=long.MinValue/2;return;}
                        f.FlashAt=Now;
                        if(!Out(f) || f.Refuses || Shielded(f) || Now>=f.Goes || Slots.Contains(f))return;
                        long began=f.LockAt=Now;
                        f.Pending=true;
                        timed.Add(new KeyValuePair<long,Action>(Now+LockMs,()=>{
                            if(f.LockAt!=began)return;
                            f.Pending=false;
                            if(Now>=f.Goes)return;
                            bool first=Slots.Count==0;
                            Slots.Add(f);
                            if(first){if(Target==null){Target=f;RangeM=f.RangeM;}else Activate(f);Selected=f;}
                        }));
                    });
                }else
                Next.Enqueue(()=>{
                    var f=Rows.OrderBy(x=>x.RangeM).ElementAtOrDefault(row);
                    if(f==null || Slots.Contains(f))return;
                    bool first=Slots.Count==0;
                    Slots.Add(f);
                    if(first){Activate(f);Selected=f;}
                });
            }
            else if(kind=="button.down"){
                var c=Panel.Cursor;
                bool card=Math.Abs(c.X-Portrait.X+88*Slot)<12 && Math.Abs(c.Y-Portrait.Y)<12;
                int other=Math.Abs(c.Y-Portrait.Y)<12?(Portrait.X-c.X+44)/88:-1;
                what=(Panel.Held(87)?"W":Panel.Held(69)?"E":"")+"+"+(card?"card":other>=0 && other<Slots.Count?"other "+other:"nothing");
                if(SecondAt>0 && SecondTab.Contains(c)){what="+tab";Tabbed=1;}
                if(what.StartsWith("+other") && !Stuck)Next.Enqueue(()=>{Activate(Slots[other]);Selected=Slots[other];});
                if((what=="W+card" || what=="E+card") && Locked && Obeys){Ordered=true;Around=null;keeping=what=="E+card";captionEnds=null;Selected=Target;}
            }
            if(what!=null)lock(Log)Log.Add(new KeyValuePair<long,string>(Now,what));
            if(Pressed!=null)Pressed(what??kind+" "+code);
        }
        internal string Sent {get{lock(Log)return String.Join(" ",Log.Select(x=>x.Value));}}
        internal long[] At(string what){lock(Log)return Log.Where(x=>x.Value==what).Select(x=>x.Key).ToArray();}

        // The enemy comes, is held at about 5 km and, when told so, slips away
        // past the ship: out of reach of web and scrambler, and stays there
        // until the drive runs again.
        void Live(){
            long now=Now;
            double s=(now-last)/1000.0;
            last=now;
            if(mwd.HasValue && now-mwd>MwdMs)mwd=null;
            Action change;
            while(Next.TryDequeue(out change))change();
            foreach(var t in timed.Where(t=>now>=t.Key).ToArray()){timed.Remove(t);t.Value();}
            foreach(var f in Pilots.Where(f=>now>=f.Goes))Unlock(f);
            if(later.Value!=null && now>=later.Key){later.Value();later=new KeyValuePair<long,Action>();}
            if(now>=gapEnds){Slots.RemoveAll(x=>x==null);gapEnds=null;}
            if(now>=captionEnds){Ordered=false;coasts=true;captionEnds=null;}
            Rows.RemoveAll(f=>now>=f.RowEnds);
            double wish=!Ordered?coasts?415:0:mwd.HasValue?1829:415;
            OwnMps+=Math.Max(-900*s,Math.Min((mwd.HasValue?900:200)*s,wish-OwnMps));
            if(Escapes && escapes==0 && Needs.All(c=>c=='2'?now-scrambler>4000:now-web>4000)){away=now;escapes++;}
            if(away.HasValue && mwd.HasValue && mwd>away)away=null;
            ClosingMps=away.HasValue?(RangeM<12500?-1000:43):RangeM<=(keeping?6400:5200)?0:!Ordered?217:mwd.HasValue?1746:619;
            if(Rush>0)ClosingMps=RangeM>3000?Rush:0;
            RangeM-=ClosingMps*s;
            if(RangeM>9000)scrambler=null;
            if(RangeM>10000)web=null;
            if(Falling)falling=falling??now;
        }
        static int Near(int[,] t,double v){
            return t[Enumerable.Range(0,t.GetLength(0)).OrderBy(i=>Math.Abs(t[i,1]-v)).First(),0];
        }
        // The icon of a running module lives, so its frames are played in turn.
        // So long after the key the icon of a module still looks idle.
        internal volatile int LagMs;
        int Phase(long? since,int from,int to){return since.HasValue && Now>=since+LagMs?from+(int)((Now-since.Value)/Pace)%(to-from+1):555;}
        Bitmap Strip(string folder,int frame){
            string name=Path.Combine(folder,frame.ToString("0000")+"-1.png");
            Bitmap b;
            if(!cache.TryGetValue(name,out b))cache[name]=b=new Bitmap(name);
            return b;
        }
        Bitmap Part(int frame,int part){
            string name=frame.ToString("0000")+"-"+part+".png";
            Bitmap b;
            if(!cache.TryGetValue(name,out b))cache[name]=b=new Bitmap(Path.Combine(root,name));
            return b;
        }
        void Put(Graphics g,int frame,int part,Rectangle from,int dx=0,int dy=0){
            var origin=part==2?ChaseSight.PanelArea:HugePanelReader.ShipArea;
            g.DrawImage(Part(frame,part),new Rectangle(origin.X+from.X+dx,origin.Y+from.Y+dy,from.Width,from.Height),from.X,from.Y,from.Width,from.Height,GraphicsUnit.Pixel);
        }
        static Rectangle Icon(int slot){return new Rectangle(361+(int)Math.Round((slot-1)*53.4),256,53,58);}
        Bitmap Draw(){
            Live();
            string spoil=Interlocked.Exchange(ref Spoil,null);
            var board=new Bitmap(1920,1008);
            using(var g=Graphics.FromImage(board)){
                g.Clear(Color.Black);
                // 1140: the table with the enemy in front, one card. 550: before the lock.
                Put(g,Locked?1140:550,2,new Rectangle(0,0,544,610));
                if(Target!=null || strips!=null)Pack(g,board,spoil);
                else{
                    Put(g,Near(rowAt,RangeM),2,Distance);
                    Put(g,Near(radialAt,-ClosingMps),2,Speeds);
                }
                if(Locked && Target==null && strips==null){
                    if(cards==null)Put(g,Near(cardAt,RangeM),2,CardText);
                    else g.DrawImage(web.HasValue || scrambler.HasValue?Strip(cards[1],Near(webbed,RangeM)):Strip(cards[0],Near(scavenger,RangeM)),new Rectangle(1420,0,100,140),480,0,100,140,GraphicsUnit.Pixel);
                    // The client draws a working module right below the distance.
                    if(cards==null && (web.HasValue || scrambler.HasValue))
                        Put(g,web.HasValue && scrambler.HasValue?Phase(web,1100,1112):web.HasValue?Phase(web,634,652):Phase(scrambler,660,678),2,new Rectangle(45,124,95,16));
                    if(BlindCard)g.FillRectangle(Brushes.Black,1420,108,100,32);
                    if(OtherCard){Put(g,1140,2,Card,-88);g.FillRectangle(Brushes.Black,1376+45,0,95,130);}
                }
                if(Second || spoil=="crowd")Put(g,1140,2,new Rectangle(0,215,544,19),0,19);
                if(LowerPx>0)using(var table=board.Clone(new Rectangle(1376,141,544,440),board.PixelFormat)){
                    g.FillRectangle(Brushes.Black,1376,141,544,LowerPx);
                    g.DrawImage(table,new Rectangle(1376,141+LowerPx,544,440),0,0,544,440,GraphicsUnit.Pixel);
                }
                // The shield of the recording, played fast: 100 % to 69 %.
                int hud=falling.HasValue?losing[Math.Min(losing.Length-1,(int)((Now-falling.Value)/200))]:555;
                Put(g,hud,3,new Rectangle(0,0,640,406));
                // Painted, not recorded: nine tenths of the shield arc are gone.
                if(Empty){
                    g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    foreach(var ring in new[]{new{R=64f,Width=10f,Ink=Color.FromArgb(51,4,4)},new{R=73f,Width=8.5f,Ink=Color.FromArgb(125,41,44)}})
                        using(var lost=new Pen(ring.Ink,ring.Width))g.DrawArc(lost,844-ring.R,888-ring.R,2*ring.R,2*ring.R,237,78);
                }
                if(Ordered && Orbit30)using(var other=new Bitmap("arcs/architecture-2/a2-08/ar-00/huge-hud/samples/motion/Orbit-hud.png"))
                    g.DrawImage(other,new Rectangle(620+Caption.X,602+Caption.Y,Caption.Width,Caption.Height),Caption.X,Caption.Y,Caption.Width,Caption.Height,GraphicsUnit.Pixel);
                else if(!Ordered && elsewhere)Cut(g,Beacon??motion+"Approach-hud.png",new Rectangle(70,25,350,105),70,25);
                else{Put(g,Ordered || Around!=null?1140:555,3,Caption);if(Ordered?keeping:Around=="E")Keep(g);}
                if(Panel.Held(69))Hint(g);
                Put(g,Near(ownAt,OwnMps),3,Speed);
                if(TooltipStays || Tooltip && rack.Contains(Panel.Cursor))Explain(g);
                Put(g,Phase(mwd,1151,1178),3,Icon(1));
                if(Afterburner)Drive(g);
                if(Rockets)Rack(g);
                Put(g,Phase(scrambler,641,652),3,Icon(2));
                Put(g,Phase(web,630,652),3,Icon(4));
                if(pod!=null)Cut(g,pod,new Rectangle(0,0,640,406),0,0);
                if(DialHidden)g.FillRectangle(Brushes.DimGray,800,805,60,30);
                if(HudHidden)g.FillRectangle(Brushes.DimGray,740,780,500,220);
                if(Covered)g.FillRectangle(Brushes.Black,940,0,980,610);
                if(spoil=="blank")g.Clear(Color.Black);
                if(spoil=="table")g.FillRectangle(Brushes.Black,1376,141,544,469);
                if(spoil=="cards")g.FillRectangle(Brushes.Black,1376,0,170,130);
            }
            return board;
        }
        // Sorted by distance, as the table of the operator is.
        void Pack(Graphics g,Bitmap board,string spoil){
            if(Target!=null)Target.RangeM=RangeM;
            if(strips!=null)Table(g);
            int i=0;
            var rows=Rows.OrderBy(f=>f.RangeM).ToArray();
            if(strips==null)using(var ground=new SolidBrush(Color.FromArgb(10,11,12)))g.FillRectangle(ground,1376+12,215,518,19*rows.Length);
            foreach(var f in rows.Skip(spoil=="fewer"?1:0)){
                Put(g,1140,2,new Rectangle(0,215,544,19),0,19*i);
                Put(g,Near(rowAt,f.RangeM),2,Distance,0,19*i);
                Put(g,Near(radialAt,f==Target?-ClosingMps:0),2,Speeds,0,19*i);
                if(f!=Selected){
                    // The highlight turned into the plain ground, white stays white. The
                    // margins of the window are plain already.
                    var row=new Rectangle(1376+12,215+19*i,518,19);
                    Color bg=board.GetPixel(1376+300,215+19*i+2),plain=board.GetPixel(1376+300,215+19*rows.Length+190);
                    Func<int,int,float> k=(a,b)=>(255f-b)/(255f-a);
                    float kr=k(bg.R,plain.R),kg=k(bg.G,plain.G),kb=k(bg.B,plain.B);
                    using(var copy=board.Clone(row,board.PixelFormat))using(var less=new ImageAttributes()){
                        less.SetColorMatrix(new ColorMatrix{Matrix00=kr,Matrix11=kg,Matrix22=kb,Matrix40=1-kr,Matrix41=1-kg,Matrix42=1-kb});
                        g.DrawImage(copy,row,0,0,518,19,GraphicsUnit.Pixel,less);
                    }
                }
                i++;
            }
            g.FillRectangle(Brushes.Black,940,0,580,140);
            for(int s=0;s<Slots.Count-(spoil=="fewer"?1:0);s++){
                var f=Slots[s];
                if(f==null)continue;
                if(f==Target)Put(g,1140,2,Card,-88*s);
                else g.DrawImage(Strip("arcs/architecture-2/a2-08/ar-00/huge-hud/samples/cards/two-lines.png"),new Rectangle(1420-88*s,0,95,108),480,0,95,108,GraphicsUnit.Pixel);
                Put(g,Near(cardAt,OnCard(f)),2,CardText,-88*s);
                if(f==Target && (web.HasValue || scrambler.HasValue))
                    Put(g,web.HasValue && scrambler.HasValue?Phase(web,1100,1112):web.HasValue?Phase(web,634,652):Phase(scrambler,660,678),2,new Rectangle(45,124,95,16),-88*s);
                if(f==Target && f.Renamed)g.DrawImage(Strip("arcs/architecture-2/a2-08/ar-00/huge-hud/samples/cards/two-lines.png"),new Rectangle(1420-88*s,80,95,28),392,80,95,28,GraphicsUnit.Pixel);
                if(f==Target && NamelessCard)g.FillRectangle(Brushes.Black,1420-88*s,80,95,28);
                if(f==Target && BlindCard)g.FillRectangle(Brushes.Black,1420-88*s,108,95,32);
            }
            if(spoil=="card")g.DrawImage(Strip("arcs/architecture-2/a2-08/ar-00/huge-hud/samples/cards/two-lines.png"),new Rectangle(1420-88*Slots.Count,0,95,140),392,0,95,140,GraphicsUnit.Pixel);
        }
        Bitmap Strip(string name){
            Bitmap b;
            if(!cache.TryGetValue(name,out b))cache[name]=b=new Bitmap(name);
            return b;
        }
        public void Dispose(){foreach(var b in cache.Values)b.Dispose();if(Panel.TestBoard!=null)Panel.TestBoard.Dispose();}
    }
}
