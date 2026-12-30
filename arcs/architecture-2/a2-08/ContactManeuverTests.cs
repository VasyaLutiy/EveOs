#if !ASYNC_COMBAT_TESTS || !AUTHORITY_TESTS
#error Only for the offline Demo build.
#endif
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // Pixels are real Huge crops read by the production reader. The scene only
    // decides which rows, selection and HUD caption the virtual client shows.
    // No Synthetic observation, charge or MWD value is supplied anywhere.
    sealed class ContactScene : IDisposable
    {
        const string Root="arcs/architecture-2/a2-08/ar-00/huge-hud/samples/motion/";
        internal const string CardRoot="arcs/architecture-2/a2-08/ar-00/huge-hud/samples/cards/";
        internal sealed class Npc {
            internal readonly string Source;
            internal Npc(string source){Source=source;}
        }
        internal static Npc Far(){return new Npc("Keep30Shift");}
        internal static Npc Near(){return new Npc("Metres");}
        internal readonly List<Npc> Rows=new List<Npc>();
        internal Npc Selected;
        internal string Hud="Approach";
        // Live card strip, drawn above the table as the client shows it.
        internal string Cards;
        internal bool Headings=true;
        // What the client writes instead of the caption while E is held.
        internal bool Hint,HintStays;
        readonly List<Bitmap> frames=new List<Bitmap>();
        internal bool Frozen;

        // The client highlights a selected row. Remove only that uniform
        // background for the unselected copy, glyphs and icon stay intact.
        static void Row(Bitmap target,Bitmap panel,int y,bool selected){
            for(int j=-9;j<=9;j++){
                var line=Enumerable.Range(0,544).Select(x=>panel.GetPixel(x,229+j)).ToArray();
                var bg=line.OrderBy(c=>c.R+c.G+c.B).ElementAt(line.Length/3);
                // The client paints no row in the margins of the window.
                var ground=line[8];
                for(int x=13;x<531;x++){
                    var c=line[x];
                    if(!selected)c=Color.FromArgb(Math.Min(255,Math.Max(0,c.R-bg.R)+ground.R),Math.Min(255,Math.Max(0,c.G-bg.G)+ground.G),Math.Min(255,Math.Max(0,c.B-bg.B)+ground.B));
                    target.SetPixel(1376+x,y+j,c);
                }
            }
        }
        internal Bitmap Draw(){
            var board=new Bitmap(1920,1008,PixelFormat.Format32bppRgb);
            using(var g=Graphics.FromImage(board))
            using(var item=new Bitmap(Root+(Selected??Rows[0]).Source+"-panel.png"))
            using(var ship=new Bitmap(Root+Hud+"-hud.png")){
                g.DrawImage(item,new Rectangle(1376,0,544,610),0,0,544,610,GraphicsUnit.Pixel);
                g.DrawImage(ship,HugePanelReader.ShipArea,0,0,640,406,GraphicsUnit.Pixel);
                using(var ground=new SolidBrush(item.GetPixel(8,220)))g.FillRectangle(ground,1376+13,220,518,95);
                for(int i=0;i<Rows.Count;i++)
                    using(var panel=new Bitmap(Root+Rows[i].Source+"-panel.png"))Row(board,panel,229+19*i,Rows[i]==Selected);
                // Live headings of a table frozen by the cursor, with its padlock.
                if(Frozen)using(var under=new Bitmap("arcs/architecture-2/a2-08/ar-00/huge-hud/samples/rows/padlock.png"))
                    g.DrawImage(under,new Rectangle(1376,200,544,18),0,200,544,18,GraphicsUnit.Pixel);
                if(!Headings)g.FillRectangle(Brushes.Black,1376,204,544,12);
            }
            if(Hint)using(var g=Graphics.FromImage(board))using(var keep=new Bitmap(Root+"N120-hud.png")){
                g.FillRectangle(Brushes.Black,740,638,370,54);
                g.DrawImage(keep,new Rectangle(779,660,50,28),new Rectangle(127,38,50,28),GraphicsUnit.Pixel);
                g.DrawImage(keep,new Rectangle(850,660,98,28),new Rectangle(228,38,98,28),GraphicsUnit.Pixel);
            }
            if(Cards!=null)using(var g=Graphics.FromImage(board))using(var strip=new Bitmap(CardRoot+Cards+".png"))
                g.DrawImage(strip,HugePanelReader.CardArea.X,0,580,140);
            frames.Add(board);
            return board;
        }
        // Reproduce the client: a click selects whatever is in that row now.
        internal void Click(int y){
            int i=(int)Math.Round((y-229)/19.0);
            if(i>=0 && i<Rows.Count)Selected=Rows[i];
        }
        public void Dispose(){foreach(var b in frames)b.Dispose();}
    }

    // One deterministic run on a simulated clock. A gesture advances that clock
    // the way the live tool does, by its motion and the capture inside the call.
    sealed class ContactBench : IDisposable
    {
        internal readonly ContactScene Scene=new ContactScene();
        internal readonly List<int> Keys=new List<int>();
        internal readonly InputAuthority Owner=new InputAuthority(60000);
        internal readonly Demo Panel=new Demo{Width=1920,Height=1008,TestDpi=120};
        internal readonly TargetSelector Tracker=new TargetSelector();
        readonly PilotChannel channel;
        internal ContactManeuver Order;
        internal int Clicks,GestureMs=450,FrozenFrames;
        internal long Now=1000;
        internal bool Current=true;
        internal Action BeforePress,AfterClick;
        internal Action<int> OnKey;
        internal HugePanelReader.Measurement Seen;
        internal TargetSelector.Decision Decision;
        int cursorY;
        bool dirty=true;

        internal ContactBench(string hud,params ContactScene.Npc[] rows){
            Scene.Hud=hud;Scene.Rows.AddRange(rows);
            channel=Owner.Grant("demo",1,"contact","test",Panel);
            OnKey=code=>{Scene.Hud=code==87?"Orbit":"Keep30Shift";};
            Panel.AfterEffect=(kind,code)=>{
                if(kind=="button.down"){
                    Clicks++;
                    if(BeforePress!=null)BeforePress();
                    cursorY=(int)Panel.ReadCursor()["y"];
                    Scene.Click(cursorY);dirty=true;
                }
                if(kind=="button.up"){Now+=GestureMs;if(AfterClick!=null)AfterClick();}
                if(kind=="key.down" && (code==87 || code==69)){Keys.Add(code);OnKey(code);dirty=true;}
                if(kind=="key.up" && (code==87 || code==69))Now+=GestureMs;
            };
        }
        internal void Changed(){dirty=true;}
        internal string Step(int age=330,int idle=5){
            Now+=idle;
            long captured=Now;
            var at=Panel.ReadCursor();
            bool frozen=Session.OverviewTable.Contains((int)at["x"],(int)at["y"]);
            if(frozen)FrozenFrames++;
            if(frozen!=Scene.Frozen){Scene.Frozen=frozen;dirty=true;}
            if(dirty){Panel.TestBoard=Scene.Draw();dirty=false;}
            var shot=AsyncCombatTests.Meta(channel.Call("screenshot",new Map{{"format","png"}}));
            Seen=HugePanelReader.ReadFull(Panel.TestBoard);
            Now+=age;
            if(Order!=null)Tracker.Excuse(Order.InputMs);
            Decision=Tracker.Observe(Seen.Contacts,(int)captured,(int)(Now-captured));
            return Order==null?null:Order.Observe((int)shot["frameId"],captured,Seen,Decision);
        }
        internal int Ref(ContactScene.Npc npc){
            int row=229+19*Scene.Rows.IndexOf(npc);
            var c=Decision.Candidates.Single(x=>x.Contact.Row==row);
            if(!c.Ref.HasValue)throw new Exception("no contactRef row "+row+" "+c.Confidence);
            return c.Ref.Value;
        }
        internal void Assign(ContactScene.Npc npc){
            Step();Step();
            Order=new ContactManeuver(channel,"demo",Ref(npc),()=>Now,()=>Current);
        }
        internal string Until(params string[] ends){
            for(int i=0;i<40;i++){
                string s=Step();
                if(ends.Contains(s))return s;
                if(Order.Done)break;
            }
            throw new Exception("expected "+String.Join("/",ends)+" got "+Json.Encode(Order.Report()));
        }
        internal void Idle(int n){for(int i=0;i<n;i++)Step();}
        public void Dispose(){Owner.Dispose();Scene.Dispose();}
    }

    // The virtual client obeys the confirmed rule: only a left click on a card
    // while W or E is held changes the course. A bare key or a click does not.
    sealed class CardBench : IDisposable
    {
        internal readonly ContactScene Scene=new ContactScene();
        internal readonly InputAuthority Owner=new InputAuthority(60000);
        internal readonly Demo Panel=new Demo{Width=1920,Height=1008,TestDpi=120};
        internal readonly CardTracker Tracker=new CardTracker();
        internal readonly List<string> Log=new List<string>();
        readonly PilotChannel channel;
        internal PilotChannel Channel {get{return channel;}}
        internal CardManeuver Order;
        internal long Now=1000;
        internal bool Current=true,Obeys=true;
        // Under the key, and after a click on a card. Both redraw the client.
        internal Action UnderKey,Clicked;
        internal CardBench(string cards,string hud="Approach",string item="Metres"){
            Scene.Hud=hud;Scene.Cards=cards;Scene.Rows.Add(new ContactScene.Npc(item));
            channel=Owner.Grant("demo",1,"card","test",Panel);
            Panel.AfterEffect=(kind,code)=>{
                if(kind=="key.down" || kind=="key.up")Log.Add((kind=="key.down"?"+":"-")+(char)code);
                if(kind=="key.down" && UnderKey!=null){UnderKey();Panel.TestBoard=Scene.Draw();}
                if(kind=="key.up" && !Scene.HintStays)Scene.Hint=false;
                if(kind=="button.down"){
                    var at=Cursor;
                    Log.Add("click"+at.X+","+at.Y);
                    if(Obeys && (at==new Point(1469,38) || at==new Point(1381,38))){
                        if(Panel.Held(87))Scene.Hud="Orbit";
                        if(Panel.Held(69))Scene.Hud="Keep30Shift";
                        if(Clicked!=null)Clicked();
                    }
                }
                if(kind=="button.up")Now+=120;
            };
        }
        internal Point Cursor {get{var c=Panel.ReadCursor();return new Point((int)c["x"],(int)c["y"]);}}
        internal void Step(int age=300){
            Now+=5;
            long captured=Now;
            Panel.TestBoard=Scene.Draw();
            var shot=AsyncCombatTests.Meta(channel.Call("screenshot",new Map{{"format","png"}}));
            var at=shot["cursor"].AsMap();
            var seen=HugePanelReader.ReadFull(Panel.TestBoard);
            Now+=age;
            Tracker.Observe(HugePanelReader.ReadCards(Panel.TestBoard),captured);
            if(Order!=null)Order.Observe((int)shot["frameId"],captured,seen,Tracker,new Point((int)at["x"],(int)at["y"]));
        }
        internal void Assign(int slot,string key,bool retarget=false){
            Step();
            Order=new CardManeuver(channel,"demo",Tracker.Tracks.Single(t=>t.Card.Slot==slot).Ref,key,()=>Now,()=>Current,null,retarget);
        }
        // Keep is on, the other of two identical names is active.
        internal static CardBench Trap(){
            var b=new CardBench("twin-late","Keep30Shift");
            b.UnderKey=()=>b.Scene.Hint=true;
            b.Clicked=()=>b.Scene.Cards="twin-line";
            return b;
        }
        internal object Again(string field){
            var r=Json.Parse(Json.Encode(Order.Report())).AsMap().Get("retarget");
            return r==null?null:r.AsMap()[field];
        }
        internal void Finish(){for(int i=0;i<60 && !Order.Done;i++)Step();}
        internal string Sent {get{return String.Join(" ",Log);}}
        public void Dispose(){Owner.Dispose();Scene.Dispose();}
    }

    // The production gate depends on the device type alone. This device is not
    // the simulator and fails on any physical effect.
    sealed class ClosedDevice : Device
    {
        internal ClosedDevice(){Width=1920;Height=1008;}
        static Exception Touched(){return new Exception("input on a closed client");}
        public override object Describe(){return new {found=true,active=true};}
        public override Map ReadCursor(){return new Map();}
        public override void BeginFrame(){}
        public override void Check(){}
        public override Bitmap Capture(){throw Touched();}
        public override void Move(int x,int y,Action beforeMove=null){throw Touched();}
        public override void Button(int button,bool down){throw Touched();}
        public override void Wheel(int ticks){throw Touched();}
        public override void Key(int code,bool down){throw Touched();}
        public override bool Held(int code){return false;}
        public override void VerifyPointer(int x,int y){}
    }

    sealed partial class AsyncCombatTests
    {
        static void Is(ContactBench b,string status,int clicks,string keys,string name){
            string sent=String.Concat(b.Keys.Select(k=>(char)k));
            Verify(b.Order.Status==status && b.Clicks==clicks && sent==keys,
                name+": expected "+status+"/"+clicks+"/"+keys+" got "+b.Clicks+"/"+sent+" "+Json.Encode(b.Order.Report()));
            Console.WriteLine("PASS "+Host+" contact: "+name);
        }
        // Live cards labelled by eye. The images stay local, see samples.
        static string Cards(Bitmap part){
            return String.Join(" ",HugePanelReader.ReadCardArea(part).Select(c=>c.Covered?"covered":
                (c.Active==null?"?":c.Active.Value?"A":"")+(c.Distance.HasValue?c.Distance.ToString():"null")));
        }
        static void TargetCards(){
            Verify(HugePanelReader.Ready,"calibration");
            const string dir="arcs/architecture-2/a2-08/ar-00/huge-hud/samples/cards/";
            // Rightmost card first. A marks the active card.
            var gold=new Dictionary<string,string>{
                {"one-far","A37000"},{"one-near","A4667"},{"twin-right","A14000 6483"},{"twin-left","13000 A6483"},
                {"twin-close","7733 A7702"},{"twin-zero","A6101 6550"},{"twin-line","A8372 5011"},{"twin-late","9062 A5152"},
                // Second recording: a grid line, five digit metres, a kill, a menu, a lock in progress.
                {"grid-line","A4566"},{"metres-five","A10000"},{"before-death","4491 Anull"},{"after-death","A4491"},{"menu","Anull"},{"locking","A6913"},{"locked","A6913 9868"},
                {"two-lines-one","A17000"},{"two-lines","5118 A4345"},{"two-lines-right","A5036 8256"},
                // Tooltips over the first card, over both its lines, over the whole pair.
                {"hidden-all","covered"},{"hidden-text","?null"},{"hidden-first","covered ?6237"}};
            foreach(var g in gold)using(var image=new Bitmap(dir+g.Key+".png")){
                string seen=Cards(image);
                Verify(seen==g.Value,"card "+g.Key+" "+seen+" expected "+g.Value);
            }
            using(var image=new Bitmap(dir+"twin-right.png"))
            using(var empty=new Bitmap(image.Width,image.Height,System.Drawing.Imaging.PixelFormat.Format24bppRgb)){
                Verify(Cards(empty)=="","empty space has no cards");
                using(var both=new Bitmap(image))using(var g=Graphics.FromImage(both)){
                    g.DrawImage(image,new Rectangle(397,0,88,140),new Rectangle(485,0,88,140),GraphicsUnit.Pixel);
                    Verify(Cards(both)=="?14000 ?14000","two active cards prove nothing "+Cards(both));
                }
                using(var gap=new Bitmap(image))using(var g=Graphics.FromImage(gap)){
                    g.FillRectangle(Brushes.Black,485,0,90,140);
                    Verify(Cards(gap)=="covered ?6483","a hole on the right is a hidden card "+Cards(gap));
                }
                using(var full=new Bitmap(1920,1008,System.Drawing.Imaging.PixelFormat.Format24bppRgb))using(var g=Graphics.FromImage(full)){
                    g.DrawImage(image,HugePanelReader.CardArea.X,0,image.Width,image.Height);
                    var cards=HugePanelReader.ReadCards(full);
                    Verify(cards.Length==2 && cards[0].Portrait==new Point(1469,38) && cards[1].Portrait==new Point(1381,38),"portrait point");
                }
                Verify(HugePanelReader.ReadCards(image)==null,"other client size is unreadable");
            }
            Console.WriteLine("PASS "+Host+" contact: target cards, "+gold.Count+" live samples, active card, distance, hidden cards");
        }
        static string Table(Bitmap panel,int version=HugePanelReader.MotionReaderVersion){
            int? km,dx;
            var rows=HugePanelReader.ShadowRows(panel,out km,out dx,version);
            Func<int?,string> f=v=>v.HasValue?v.ToString():"?";
            return rows==null?"none":String.Join("; ",rows.Select(r=>f(r.Distance)+" "+f(r.Velocity)+" "+f(r.Radial)));
        }
        // Paint over a part of a live panel, then read the table again.
        static void Covered(string file,string expected,string name,params object[] paint){
            using(var panel=new Bitmap(RowRoot+file+".png")){
                using(var g=Graphics.FromImage(panel))for(int i=0;i<paint.Length;i+=2){
                    int level=(int)paint[i+1];
                    using(var brush=new SolidBrush(Color.FromArgb(level,level,level)))g.FillRectangle(brush,(Rectangle)paint[i]);
                }
                string seen=Table(panel);
                Verify(seen==expected,"rows "+name+": "+seen+" expected "+expected);
            }
        }
        const string RowRoot="arcs/architecture-2/a2-08/ar-00/huge-hud/samples/rows/";
        static void OverviewRows(){
            Verify(HugePanelReader.GridReady,"overview digit samples");
            // Read by eye. None of these frames supplied a digit sample.
            var gold=new Dictionary<string,string>{
                // The cursor over the table: a padlock replaces the sort arrow.
                {"padlock","27000 1752 -1728; 25000 1529 -1525"},
                {"tooltip","25000 597 1362; 23000 583 1341"},
                {"fast","25000 1085 3793; 17000 1076 3719"},
                // The silhouette reader takes this -482 for -402.
                {"eight","19000 1706 -486; 11000 1758 -482"},
                // A tooltip on the unit, menus on the headings and on the rows.
                {"unit-hidden","? 1533 490; 12000 219 -273"},
                {"menu","4752 ? -120; 12000 ? -915"},
                {"menu-over-rows","? ? ?; ? ? ?; ? ? ?"}};
            foreach(var g in gold)using(var panel=new Bitmap(RowRoot+g.Key+".png")){
                string seen=Table(panel);
                Verify(seen==g.Value,"rows "+g.Key+": "+seen+" expected "+g.Value);
            }
            using(var panel=new Bitmap(RowRoot+"padlock.png"))
                Verify(Table(panel,9)=="none","the archive reader is unchanged");
            Func<Bitmap,string> across=panel=>{
                int? km,dx;
                return String.Join(" ",HugePanelReader.ShadowRows(panel,out km,out dx,HugePanelReader.MotionReaderVersion)
                    .Select(r=>r.Transversal.HasValue?r.Transversal.ToString():"?"));
            };
            foreach(var g in new Dictionary<string,string>{{"padlock","294 282"},{"eight","391 457"},{"fast","318 794"},
                {"unit-hidden","844 456"},{"menu-over-rows","208 227 301"}})
            using(var panel=new Bitmap(RowRoot+g.Key+".png")){
                Verify(across(panel)==g.Value,"transversal "+g.Key+": "+across(panel));
                if(g.Key!="fast")continue;
                // A tooltip on the leading digit of 794 must not leave 94.
                using(var draw=Graphics.FromImage(panel))using(var brush=new SolidBrush(Color.FromArgb(1,1,1)))
                    draw.FillRectangle(brush,436,239,13,18);
                Verify(across(panel)=="318 ?","transversal with a covered digit: "+across(panel));
            }
            const string whole="25000 1085 3793; 17000 1076 3719";
            Covered("fast",whole,"names are not needed",new Rectangle(98,205,200,60),0);
            // "3," hidden: 719 must never appear. A tooltip, then the edge of a
            // menu whose fill equals the row and whose border is barely visible.
            Covered("fast","25000 1085 3793; 17000 1076 ?","tooltip on a leading digit",new Rectangle(376,239,16,18),1);
            Covered("fast","25000 1085 3793; 17000 1076 ?","menu edge on a leading digit",
                new Rectangle(366,239,25,18),11,new Rectangle(389,239,2,18),20);
            Covered("fast","? 1085 3793; 17000 1076 3719","tooltip on a leading distance digit",new Rectangle(40,221,14,15),1);
            Covered("fast","25000 ? 3793; 17000 1076 3719","one damaged digit",new Rectangle(345,226,3,3),41);
            foreach(int x in new[]{34,322,370})
                Covered("fast","none","heading "+x+" hidden",new Rectangle(x,204,44,12),0);
            GeneralRows(across);
            Console.WriteLine("PASS "+Host+" contact: overview rows, "+gold.Count+" live samples, cursor on the table, fast speeds, covered digits");
        }
        // The General tab: up to twenty rows, a narrow Transversal column that
        // cuts "1,073" to "1,07". Structures show dashes for speeds. Read by eye.
        static void GeneralRows(Func<Bitmap,string> across){
            const string head="12000 ? ?; 13000 1090 -525; 13000 1246 -1138; 14000 1090 -1089; 15000 1074 -33; "+
                "16000 1288 62; 19000 1344 -824; 20000 1348 -826; 21000 ",tail="; 24000 ? ?; 29000 ? ?; 32000 ? ?; 36000 ? ?";
            Covered("general",head+"1090 -1038"+tail,"General, eight enemies");
            Covered("general-far","76000 1349 1497; 91000 943 1847; 93000 1099 1713; 98000 947 1829; 110000 1099 3044; "+
                "110000 ? ?; 113000 ? ?; 113000 ? ?; 115000 1099 2579; 116000 1099 2592; ? ? ?","General, selected row and a menu below");
            Action<string,string,string,Rectangle> transversal=(file,expected,name,hide)=>{
                using(var panel=new Bitmap(RowRoot+file+".png")){
                    using(var g=Graphics.FromImage(panel))using(var brush=new SolidBrush(Color.FromArgb(1,1,1)))g.FillRectangle(brush,hide);
                    string seen=across(panel);
                    Verify(seen==expected,"transversal "+name+": "+seen+" expected "+expected);
                }
            };
            // Four cut numbers stay unread, 107 or 128 must never appear.
            transversal("general","? 957 509 71 ? ? ? ? 335 ? ? ? ?","General, four cut numbers",Rectangle.Empty);
            transversal("general-far","270 550 393 372 368 ? ? ? 606 585 ?","General, all whole",Rectangle.Empty);
            transversal("general","? 957 509 71 ? ? ? ? ? ? ? ? ?","leading digit in the tenth row",new Rectangle(433,395,8,14));
            // The wide table: a comma between two pixels, its tail on the next digit.
            transversal("across","84 1758","four digits",Rectangle.Empty);
            transversal("across","84 ?","four digits, the first one covered",new Rectangle(431,239,10,14));
            // The tenth row: a tooltip on the minus and on the leading digit, the
            // edge of a menu with the fill of the row, and a damaged digit.
            Covered("general",head+"1090 ?"+tail,"tooltip on a minus",new Rectangle(380,395,7,14),1);
            Covered("general",head+"1090 ?"+tail,"tooltip on a leading digit in the tenth row",new Rectangle(386,395,10,14),1);
            Covered("general",head+"? -1038"+tail,"menu edge in the tenth row",new Rectangle(322,395,17,14),11,new Rectangle(339,395,2,14),20);
            Covered("general",head+"? -1038"+tail,"damaged digit in the tenth row",new Rectangle(350,400,3,3),41);
            Console.WriteLine("PASS "+Host+" contact: General tab, enemies and structures down to the fourteenth row, cut and covered numbers unread");
        }
        static void Captions(){
            Func<Bitmap,string> read=ship=>{
                string mode;int? km;
                string issue=HugePanelReader.MotionCaption(ship,out mode,out km);
                return (mode??"-")+" "+HugePanelReader.Caption(ship,mode,issue);
            };
            const string dir="arcs/architecture-2/a2-08/ar-00/huge-hud/samples/";
            // Another order, a request for a target, an empty place and a known
            // heading crossed by a label. Mode stays unknown for all of them.
            var gold=new Dictionary<string,string>{{"captions/aligning","- Other"},{"captions/stopping","- Other"},
                {"captions/prompt","- Prompt"},{"captions/none","- None"},{"captions/overlaid","- Unread"},
                {"motion/Orbit-hud","W Known"},{"motion/Keep25-hud","E Known"},{"motion/Approach-hud","Q Known"}};
            foreach(var g in gold)using(var ship=new Bitmap(dir+g.Key+".png")){
                string seen=read(ship);
                Verify(seen==g.Value,"caption "+g.Key+": "+seen+" expected "+g.Value);
            }
            foreach(string known in new[]{"Orbit","Keep25","Approach"})using(var ship=new Bitmap(dir+"motion/"+known+"-hud.png")){
                using(var g=Graphics.FromImage(ship))g.FillRectangle(Brushes.Black,215,30,30,60);
                Verify(read(ship)=="- Unread","half a known caption is not another order: "+known+" "+read(ship));
            }
            Console.WriteLine("PASS "+Host+" contact: another order, prompt, no caption and unread caption");
        }
        static void OwnSpeed(){
            using(var panel=new Bitmap(544,610))
            foreach(var g in new Dictionary<string,int>{{"still",0},{"tenths",45}})
            using(var ship=new Bitmap("arcs/architecture-2/a2-08/ar-00/huge-hud/samples/captions/"+g.Key+".png")){
                Func<int?> read=()=>HugePanelReader.ReadEvidence(panel,ship,null,null,null).OwnSpeedMps;
                Verify(read()==g.Value,"own speed "+g.Key+": "+read());
                // "45.0" without its dot must not become 450.
                using(var draw=Graphics.FromImage(ship))draw.FillRectangle(Brushes.Black,113,349,4,6);
                Verify(read()==null,"own speed without the dot: "+read());
            }
            Console.WriteLine("PASS "+Host+" contact: own speed 0.0 and 45.0, a lost dot stays unread");
        }
        static void Card(CardBench b,string status,string detail,string sent,string name){
            Verify(b.Order.Done && b.Order.Status==status && (detail==null || b.Order.Detail==detail) && b.Sent==sent &&
                !b.Panel.Held(1) && !b.Panel.Held(69) && !b.Panel.Held(87),
                name+": expected "+status+"/"+detail+"/"+sent+" got "+b.Sent+" "+Json.Encode(b.Order.Report()));
            Console.WriteLine("PASS "+Host+" card: "+name);
        }
        static void CardOrders(){
            const string right="+E click1469,38 -E",left="+E click1381,38 -E";
            using(var b=new CardBench("twin-line")){
                b.Assign(0,"E");b.Finish();
                Card(b,"confirmed","Q>E",right,"one E on the active card");
                Verify(b.Cursor==CardManeuver.Space,"cursor returned "+b.Cursor);
                for(int i=0;i<10;i++)b.Step();
                Verify(b.Sent==right,"no second gesture");
            }
            using(var b=new CardBench("twin-line")){
                b.Assign(0,"W");b.Finish();
                Card(b,"confirmed","Q>W","+W click1469,38 -W","one W on the active card");
            }
            using(var b=new CardBench("twin-close","Orbit")){
                b.Assign(1,"E");b.Finish();
                Card(b,"confirmed","W>E",left,"second of two identical targets");
            }
            using(var b=new CardBench("twin-line","Keep30Shift")){
                b.Assign(0,"E");b.Finish();
                Card(b,"already_in_mode",null,"","an unprovable gesture is not sent");
            }
            using(var b=new CardBench("twin-right")){
                b.Assign(1,"E");b.Finish();
                Card(b,"other_active",null,"","never a card that is not active");
            }
            using(var b=new CardBench("twin-right")){
                b.Assign(0,"E");b.Step();b.Scene.Cards="twin-left";b.Finish();
                Card(b,"other_active",null,"","target switched before the gesture");
            }
            using(var b=new CardBench("twin-left")){
                // The client closes the gap and activates the neighbour itself.
                b.Assign(1,"E");b.Step();b.Scene.Cards="one-near";b.Finish();
                Card(b,"lock_lost","card_gone","","target died, its neighbour took the place");
            }
            using(var b=new CardBench("one-near")){
                b.Assign(0,"E");b.Step();b.Scene.Cards="one-far";b.Finish();
                Card(b,"lock_lost","card_gone","","another ship on the same place");
            }
            foreach(string hidden in new[]{"menu","hidden-all"})using(var b=new CardBench("twin-line")){
                b.Scene.Cards="after-death";b.Assign(0,"E");b.Scene.Cards=hidden;b.Finish();
                Card(b,b.Order.Status,null,"","unreadable card "+hidden+" gets no input ("+b.Order.Status+")");
            }
            using(var b=new CardBench("twin-line")){
                b.Assign(0,"E");
                for(int i=0;i<60 && !b.Order.Done;i++){b.Panel.Move(700+10*(i%2),500);b.Step();}
                Card(b,"expired","await_operator","","the operator's moving mouse blocks the gesture");
            }
            using(var b=new CardBench("twin-line")){
                b.Obeys=false;
                b.Assign(0,"E");b.Finish();
                Card(b,"unconfirmed","mode_unchanged",right,"no change of mode, never repeated");
                Verify(b.Cursor==CardManeuver.Space,"cursor returned after failure");
            }
            using(var b=new CardBench("twin-line")){
                b.Assign(0,"E");
                while(b.Order.Detail!="confirm_again")b.Step();
                b.Scene.Hud="Approach";b.Finish();
                Card(b,"unconfirmed","mode_unchanged",right,"a hint seen on one frame is not a course");
            }
            using(var b=new CardBench("one-near")){
                b.Assign(0,"E");b.Finish();
                Card(b,"unconfirmed","addressee_conflict",right,"Selected Item shows another distance");
            }
            using(var b=new CardBench("twin-line")){
                b.Assign(0,"E");
                while(b.Log.Count==0)b.Step();
                b.Panel.Move(800,600);b.Finish();
                Verify(b.Cursor==new Point(800,600),"operator keeps the mouse "+b.Cursor);
                Verify(b.Log.Count(x=>x.StartsWith("click"))==1,"one click "+b.Sent);
                Console.WriteLine("PASS "+Host+" card: operator took the mouse after the gesture, cursor untouched ("+b.Order.Status+")");
            }
            using(var b=new CardBench("twin-line")){
                b.Assign(0,"E");
                for(int i=0;i<20 && !b.Order.Done;i++)b.Step(600);
                Card(b,"revoked","late_frames","","late frames end the run without input");
                Verify(b.Order.StopRun,"stop run");
            }
        }
        // Keep to Keep. The caption and the names are the same before and after.
        static void CardRetargets(){
            const string gesture="+E click1469,38 -E";
            using(var b=CardBench.Trap()){
                b.Assign(0,"E",true);long start=b.Now;b.Finish();
                Card(b,"confirmed","E>E",gesture,"retarget, hint under the key and the active card moved");
                Verify(Equals(b.Again("hintSeen"),true) && Equals(b.Again("activeBefore"),false) &&
                    b.Order.KeepAt>start && b.Order.KeepAt<b.Now && Equals(b.Again("keepAtMs"),(int)b.Order.KeepAt.Value),
                    "facts for the rule "+Json.Encode(b.Order.Report()));
                Verify(b.Cursor==CardManeuver.Space,"cursor returned "+b.Cursor);
                for(int i=0;i<10;i++)b.Step();
                Verify(b.Sent==gesture,"no second gesture");
            }
            // Without the flag both preconditions still end the order at once.
            foreach(bool active in new[]{true,false})using(var b=CardBench.Trap()){
                if(active)b.Scene.Cards="twin-line";
                b.Assign(0,"E");b.Finish();
                Card(b,active?"already_in_mode":"other_active",null,"","ordinary order in the same trap");
                Verify(!b.Order.KeepAt.HasValue && b.Again("hintSeen")==null,"ordinary report");
            }
            Action<string,string,string,Action<CardBench>> trap=(status,detail,name,change)=>{
                using(var b=CardBench.Trap()){
                    change(b);
                    b.Assign(0,"E",true);b.Finish();
                    Card(b,status,detail,status=="not_sent"?"+E -E":gesture,name);
                    Verify(b.Order.KeepAt.HasValue==(status=="confirmed"),"nothing for the rule "+name);
                    Verify(b.Cursor==CardManeuver.Space,"cursor returned, "+name);
                    b.Step();b.Step();
                    Verify(b.Log.Count(x=>x.StartsWith("+"))==1,"no second gesture, "+name);
                }
            };
            trap("sent_unconfirmed","key_unproven","a plain click moves the selection too, no hint is no proof",b=>b.UnderKey=null);
            trap("sent_unconfirmed","card_not_active","the active card did not move",b=>b.Clicked=null);
            trap("sent_unconfirmed","nothing_changed","the card was active before",b=>b.Scene.Cards="twin-line");
            trap("sent_unconfirmed","mode_unread","a hint that stays after the key is no result",b=>b.Scene.HintStays=true);
            trap("sent_unconfirmed","addressee_conflict","Selected Item belongs to another distance",b=>{
                b.Scene.Rows.Clear();b.Scene.Rows.Add(ContactScene.Far());});
            trap("sent_unconfirmed","card_gone","target died after the click",b=>b.Clicked=()=>b.Scene.Cards="one-near");
            trap("confirmed","E>E","another setpoint is a new caption",b=>{b.Scene.Hud="Keep25";b.UnderKey=null;});
            trap("confirmed","Q>E","from Approach to a card that was not active",b=>{b.Scene.Hud="Approach";b.UnderKey=null;});
            // Between the check and the button, under the key.
            trap("not_sent","cards_changed","target died under the key, its neighbour took the place",b=>b.UnderKey=()=>{
                b.Scene.Hint=true;b.Scene.Cards="one-near";});
            trap("not_sent","card_covered","a menu covers the card under the key",b=>b.UnderKey=()=>{
                b.Scene.Hint=true;b.Scene.Cards="hidden-first";});
            trap("not_sent","cards_changed","another ship on the same place under the key",b=>b.UnderKey=()=>{
                b.Scene.Hint=true;b.Scene.Cards="twin-left";});
            // One frame with everything in place is not enough.
            using(var b=CardBench.Trap()){
                b.Assign(0,"E",true);
                while(b.Order.Detail!="confirm_again")b.Step();
                b.Scene.Cards="twin-late";b.Finish();
                Card(b,"sent_unconfirmed","card_not_active",gesture,"active on one frame only");
            }
            // The client needs a frame to repaint the cards.
            using(var b=CardBench.Trap()){
                b.Clicked=null;
                b.Assign(0,"E",true);
                while(b.Order.Detail!="card_not_active")b.Step();
                b.Scene.Cards="twin-line";b.Finish();
                Card(b,"confirmed","E>E",gesture,"late repaint of the active card");
            }
            using(var b=CardBench.Trap()){
                b.Assign(0,"E",true);b.Step();b.Scene.Cards="one-near";b.Finish();
                Card(b,"lock_lost","card_gone","","retarget, target died before the gesture");
            }
            using(var b=CardBench.Trap()){
                b.UnderKey=()=>b.Panel.Move(800,600);
                b.Assign(0,"E",true);
                for(int i=0;i<10 && b.Log.Count==0;i++)b.Step();
                Verify(b.Sent=="+E -E" && !b.Channel.Current && !b.Panel.Held(69) && b.Order.Status=="not_sent" && b.Order.Detail=="pointer_moved" &&
                    b.Cursor==new Point(800,600),"operator under the key "+b.Sent+" "+Json.Encode(b.Order.Report()));
                Console.WriteLine("PASS "+Host+" card: operator took the mouse under the key, no click, key released");
            }
            bool refused=false;
            using(var b=CardBench.Trap())try{b.Assign(0,"Q",true);}catch(ArgumentException){refused=true;}
            Verify(refused,"retarget is for W and E only");
            // The show repeats W after a loss (#124). The hint is known for E only,
            // so under W none is seen: one click, unconfirmed. CombatRun refuses it.
            using(var b=CardBench.Trap()){
                b.UnderKey=null;
                b.Assign(0,"W",true);b.Finish();
                // From Keep the caption changes, that is a proof of its own.
                Verify(b.Order.Status=="confirmed" && b.Order.Detail=="E>W","E to W "+Json.Encode(b.Order.Report()));
                b.Log.Clear();b.Assign(0,"W",true);b.Finish();
                Verify(b.Sent=="+W click1469,38 -W" && b.Order.Status=="sent_unconfirmed","repeated W: "+b.Sent+" "+Json.Encode(b.Order.Report()));
                Console.WriteLine("PASS "+Host+" card: a repeated W is one click, unconfirmed without a hint ("+b.Order.Detail+")");
            }
        }
        static void ContactManeuvers(){
            OverviewRows();
            Captions();
            OwnSpeed();
            TargetCards();
            CardOrders();
            CardRetargets();
            ChaseRules();
            ContactScene.Npc a,z;
            using(var b=new ContactBench("Approach",a=ContactScene.Far())){
                b.Assign(a);
                using(var hud=b.Scene.Draw()){
                    var ship=ShipHud.Read(hud,HudProfile.Load(),960,907,120);
                    Verify(ship.Huge!=null && !ship.Cap.HasValue && ship.Mwd=="unknown","charge and MWD must stay unknown");
                }
                Verify(!b.Decision.Candidates[0].Contact.Selected,"fixture starts unselected");
                b.Until("confirmed");
                Is(b,"confirmed",1,"W","Approach at 30 km, one click, one W, no charge or MWD reading");
                b.Idle(8);
                Is(b,"confirmed",1,"W","held mode sends nothing more");
            }
            using(var b=new ContactBench("Approach",a=ContactScene.Near())){
                b.Assign(a);b.Until("confirmed");
                Is(b,"confirmed",1,"E","Approach at 9 km, one click, one E");
            }
            using(var b=new ContactBench("Orbit",a=ContactScene.Near(),z=ContactScene.Far())){
                b.Scene.Selected=a;
                b.Assign(z);b.Until("inherited_mode_unverified");
                Is(b,"inherited_mode_unverified",0,"","Orbit 30 around another NPC is not control of this one");
            }
            using(var b=new ContactBench("Orbit",a=ContactScene.Far(),z=ContactScene.Near())){
                b.Scene.Selected=a;
                b.Assign(z);b.Until("confirmed");
                Is(b,"confirmed",1,"E","Orbit to Keep is an observed change");
            }
            using(var b=new ContactBench("Approach",a=ContactScene.Far(),z=ContactScene.Near())){
                b.Assign(z);
                b.AfterClick=()=>{b.Scene.Rows.Reverse();b.Changed();};
                b.Until("selection_recheck");
                Verify(b.Keys.Count==0,"key before recheck");
                b.Until("confirmed");
                Is(b,"confirmed",1,"E","resort after click, same contact verified on its new row");
            }
            using(var b=new ContactBench("Approach",a=ContactScene.Far(),z=ContactScene.Near())){
                b.Assign(z);
                b.BeforePress=()=>b.Scene.Rows.Reverse();
                b.Until("await_selection");
                b.Idle(4);
                Verify(b.Keys.Count==0,"key to the NPC that took the old row");
                b.BeforePress=null;
                b.Until("confirmed");
                Is(b,"confirmed",2,"E","resort before the press, wrong NPC selected, no key until reselected");
            }
            using(var b=new ContactBench("Approach",a=ContactScene.Near())){
                b.Assign(a);
                b.Scene.Rows.Add(ContactScene.Near());b.Changed();
                b.Until("contact_lost");
                Verify(b.Order.Detail=="ambiguous" && b.Owner.Effects==0,"twin reason "+Json.Encode(b.Order.Report()));
                Is(b,"contact_lost",0,"","two indistinguishable NPCs, reason given, no input");
            }
            using(var b=new ContactBench("Approach",a=ContactScene.Near())){
                b.Assign(a);
                b.AfterClick=()=>{b.Scene.Headings=false;b.Changed();};
                b.Until("contact_lost");
                b.Scene.Headings=true;b.Changed();b.Idle(6);
                Is(b,"contact_lost",1,"","OCR loss after click, no key after recovery");
            }
            using(var b=new ContactBench("Approach",a=ContactScene.Near())){
                b.Assign(a);
                b.AfterClick=()=>b.Current=false;
                b.Until("revoked");
                b.Current=true;b.Idle(4);
                Is(b,"revoked",1,"","revoked after click, no key");
            }
            using(var b=new ContactBench("Approach",a=ContactScene.Near())){
                b.Assign(a);
                Verify(b.Step()=="verify_again" && b.Step(661)=="reacquire" && b.Clicks==0,"late before click");
                Verify(b.Step(330)=="reacquire" && b.Step()=="verify_again","two new confirmations");
                b.Until("confirmed");
                Is(b,"confirmed",1,"E","661 ms frame before click, run continues");
            }
            using(var b=new ContactBench("Approach",a=ContactScene.Near())){
                b.Assign(a);b.Until("selecting");
                Verify(b.Step(661)=="reacquire" && b.Keys.Count==0,"late between");
                b.Until("confirmed");
                Is(b,"confirmed",2,"E","661 ms frame between click and key, prepared gesture dropped");
            }
            using(var b=new ContactBench("Approach",a=ContactScene.Near())){
                b.Assign(a);b.Until("await_hud");
                Verify(b.Keys.Count==1 && b.Step(661)=="await_hud","late after key");
                b.Until("confirmed");
                Is(b,"confirmed",1,"E","661 ms frame after key, no repeat");
                Verify(b.Step(661)=="confirmed" && b.Step()=="confirmed","one late frame while holding");
                for(int i=0;i<12 && !b.Order.Done;i++)b.Step(661);
                Verify(b.Order.StopRun && b.Order.Detail=="late_frames","holding on stale frames");
                Is(b,"released",1,"E","late series after confirmation keeps the observed result");
            }
            using(var b=new ContactBench("Approach",a=ContactScene.Near())){
                b.Assign(a);b.OnKey=code=>{};
                b.Until("await_hud");
                long sent=b.Now-b.GestureMs;
                b.Step(661);
                b.Until("unconfirmed");
                Verify(b.Order.Detail=="hud_timeout" && b.Now-sent<ContactManeuver.FeedbackMs+700,"deadline moved");
                b.Idle(8);
                Is(b,"unconfirmed",1,"E","no HUD change, deadline not extended, no repeat");
            }
            using(var b=new ContactBench("Approach",a=ContactScene.Near())){
                b.Assign(a);
                for(int i=0;i<12 && !b.Order.Done;i++)b.Step(661);
                Verify(b.Order.StopRun && b.Owner.Effects==0,"late series must stop the run");
                Is(b,"late_frames",0,"","sustained late frames stop with a reason");
            }
            using(var b=new ContactBench("Approach",a=ContactScene.Near())){
                b.Assign(a);b.OnKey=code=>{b.Scene.Hud="Keep25";};
                b.Until("conflict");
                Is(b,"conflict",1,"E","Keep 25 instead of 30 is a conflict");
            }
            using(var b=new ContactBench("Approach",a=ContactScene.Near(),z=ContactScene.Far())){
                b.Assign(a);b.OnKey=code=>{b.Scene.Hud="Keep30Shift";b.Scene.Selected=z;};
                b.Until("unconfirmed");
                Verify(b.Order.Detail=="selection_changed","addressee");
                Is(b,"unconfirmed",1,"E","selection changed after key is not success");
            }
            using(var b=new ContactBench("Keep25",a=ContactScene.Far())){
                b.Assign(a);b.Until("expired");
                Is(b,"expired",0,"","wrong inherited setpoint, order expires without input");
            }
            ClosedClient();
            CursorRetreat();
            ContactDial();
            ContactProtocol();
            CardProtocol();
            RetargetProtocol();
            OperatorMouse();
        }
        static void ClosedClient(){
            using(var owner=new InputAuthority(60000))
            using(var scene=new ContactScene()){
                scene.Rows.Add(ContactScene.Near());
                scene.Cards="one-near";
                var issue=typeof(InputAuthority).GetMethod("Issue",BindingFlags.Instance|BindingFlags.NonPublic);
                var channel=(PilotChannel)issue.Invoke(owner,new object[]{"live",1,"live","t",new ClosedDevice(),RolePolicy.Keys(),null});
                Verify(!channel.Simulation && channel.Current,"closed channel");
                var tracker=new TargetSelector();
                var seen=HugePanelReader.ReadFull(scene.Draw());
                tracker.Observe(seen.Contacts,0,300);
                var d=tracker.Observe(seen.Contacts,330,300);
                long now=1000;
                var order=new ContactManeuver(channel,"live",d.Candidates[0].Ref.Value,()=>now,()=>true);
                for(int i=1;i<8 && !order.Done;i++){
                    now=1000+330*i;
                    order.Observe(i,now-300,seen,tracker.Observe(seen.Contacts,330+330*i,300));
                }
                Verify(order.Status=="input_closed" && order.Detail=="would_select_E" && owner.Effects==0,
                    "closed client "+Json.Encode(order.Report()));
                foreach(bool retarget in new[]{false,true})using(var board=scene.Draw()){
                    var cards=new CardTracker();
                    now=1000;
                    CardManeuver card=null;
                    seen=HugePanelReader.ReadFull(board);
                    Verify(seen.Mode=="Q","closed card scene "+seen.Mode);
                    for(int i=1;i<8 && (card==null || !card.Done);i++){
                        now=1000+330*i;
                        cards.Observe(HugePanelReader.ReadCards(board),now-300);
                        if(card==null)card=new CardManeuver(channel,"live",cards.Tracks[0].Ref,"E",()=>now,()=>true,null,retarget);
                        card.Observe(i,now-300,seen,cards,new Point(900,500));
                    }
                    Verify(card.Status=="input_closed" && card.Detail=="would_send_E" && owner.Effects==0,
                        "closed card "+Json.Encode(card.Report()));
                }
                Console.WriteLine("PASS "+Host+" contact: a real device stays closed, proposal only");
            }
        }

        // Put the operator's hand on the mouse without passing the input lease.
        static void Hand(Demo panel,Point to){
            const BindingFlags f=BindingFlags.Instance|BindingFlags.NonPublic;
            typeof(Demo).GetField("x",f).SetValue(panel,to.X);
            typeof(Demo).GetField("y",f).SetValue(panel,to.Y);
        }
        static Point At(Demo panel){
            var c=panel.ReadCursor();
            return new Point((int)c["x"],(int)c["y"]);
        }
        // The client stops sorting Overview under the cursor.
        static void CursorRetreat(){
            ContactScene.Npc a;
            Verify(Session.OpenSpace==CardManeuver.Space,"one open space for both gestures");
            using(var b=new ContactBench("Approach",a=ContactScene.Far(),ContactScene.Near())){
                Hand(b.Panel,new Point(1700,400));
                b.Idle(2);
                Verify(b.FrozenFrames==2 && b.Seen.Contacts!=null && b.Seen.Contacts.Length==2 &&
                    b.Seen.Contacts.All(c=>c.Distance.HasValue && c.Radial.HasValue),"numbers of a frozen table");
                Hand(b.Panel,new Point(900,400));
                b.Assign(a);
                b.Until("selecting");
                Verify(At(b.Panel)==Session.OpenSpace,"cursor after the click "+At(b.Panel));
                b.Until("confirmed");
                Verify(b.FrozenFrames==2,"table frozen by our own click");
                Is(b,"confirmed",1,"W","own click leaves Overview, the table never freezes");
            }
            using(var b=new ContactBench("Approach",a=ContactScene.Far())){
                b.Assign(a);
                b.AfterClick=()=>Hand(b.Panel,new Point(700,500));
                b.Until("rejected");
                Verify(b.Order.Detail=="pointer_moved" && At(b.Panel)==new Point(700,500),"operator's mouse "+At(b.Panel));
                Is(b,"rejected",1,"","operator takes the mouse after the click, cursor untouched, no key");
            }
            PilotClicks();
        }
        // The same tool for the pilot's own clicks.
        static void PilotClicks(){
            Point row=new Point(1500,248),stay;
            Func<Demo,PilotChannel,Point,Map,Map> act=(panel,channel,at,extra)=>{
                var args=new Map{{"sessionId",channel.SessionId},{"operationId",Guid.NewGuid().ToString("N")},{"x",at.X},{"y",at.Y},{"waitAfterMs",0}};
                string tool=extra.ContainsKey("toX")?"drag":extra.ContainsKey("command")?"shortcut":"click";
                if(tool=="click")args["kind"]="left";
                var source=new Map{{"format","png"}};
                foreach(var e in extra)if(e.Key=="regions")source["regions"]=e.Value;else args[e.Key]=e.Value;
                args["sourceFrameId"]=Meta(channel.Call("screenshot",source))["frameId"];
                return Meta(channel.Call(tool,args));
            };
            var crop=new object[]{new Map{{"name","Row"},{"x",1376},{"y",220},{"width",544},{"height",60}}};
            var cases=new[]{
                new {Name="row",At=row,Extra=new Map(),End=Session.OpenSpace},
                new {Name="row from a crop",At=row,Extra=new Map{{"regions",crop}},End=Session.OpenSpace},
                new {Name="tab",At=new Point(1693,180),Extra=new Map(),End=Session.OpenSpace},
                new {Name="moveAway=true",At=row,Extra=new Map{{"moveAway",true}},End=Session.OpenSpace},
                new {Name="moveAway=false",At=row,Extra=new Map{{"moveAway",false}},End=row},
                new {Name="right",At=row,Extra=new Map{{"kind","right"}},End=row},
                new {Name="double",At=row,Extra=new Map{{"kind","double"}},End=row},
                new {Name="Ctrl",At=row,Extra=new Map{{"modifier","Ctrl"}},End=Session.OpenSpace},
                new {Name="Ctrl moveAway=false",At=row,Extra=new Map{{"modifier","Ctrl"},{"moveAway",false}},End=row},
                new {Name="lock",At=row,Extra=new Map{{"command","lock_target"}},End=Session.OpenSpace},
                new {Name="unlock, two keys",At=row,Extra=new Map{{"command","unlock_target"}},End=Session.OpenSpace},
                new {Name="lock in space",At=new Point(400,400),Extra=new Map{{"command","lock_target"}},End=new Point(400,400)},
                new {Name="orbit on a card",At=new Point(1469,38),Extra=new Map{{"command","orbit"}},End=new Point(1469,38)},
                new {Name="drag",At=row,Extra=new Map{{"toX",1600},{"toY",248}},End=new Point(1600,248)},
                new {Name="title bar menu",At=new Point(1861,158),Extra=new Map(),End=new Point(1861,206)},
                new {Name="Selected Item",At=new Point(1600,60),Extra=new Map(),End=new Point(1600,108)},
                new {Name="space",At=new Point(400,400),Extra=new Map(),End=new Point(400,448)}};
            foreach(int height in new[]{1008,1040})foreach(var c in cases){
                if(height!=1008 && c.Extra.ContainsKey("regions"))continue;
                using(var owner=new InputAuthority(5000)){
                    var panel=new Demo{Width=1920,Height=height,TestDpi=120};
                    var channel=owner.Grant("demo",1,"cursor","test",panel);
                    var end=height!=1008 && c.End==Session.OpenSpace?
                        new Point(c.At.X,c.At.Y+(c.Extra.ContainsKey("modifier") || c.Extra.ContainsKey("command")?0:48)):c.End;
                    // Demo reports every release. The cursor must still be there.
                    int ups=0;
                    panel.AfterEffect=(kind,code)=>{
                        if(!kind.EndsWith(".up"))return;
                        ups++;
                        if(!c.Extra.ContainsKey("toX"))Verify(At(panel)==c.At,c.Name+" moved before "+kind);
                    };
                    var done=act(panel,channel,c.At,c.Extra);
                    Verify(Equals(done.Get("inputCompleted"),true) && At(panel)==end,
                        c.Name+" "+height+" ended at "+At(panel)+" "+Json.Encode(done));
                    Verify(ups==(c.Name=="double" || c.Name=="lock" || c.Name=="lock in space" || c.Name=="orbit on a card" ||
                        c.Name.StartsWith("Ctrl")?2:c.Name.StartsWith("unlock")?3:1) && !panel.Held(1) && !panel.Held(16) && !panel.Held(17),
                        c.Name+" releases "+ups);
                    // One jump. A path across the screen would hover other panels.
                    if(end==Session.OpenSpace)Verify(Equals(done["movedAway"],true) &&
                        Equals(done["moveAwayMotion"].AsMap()["completedMoves"],1),"one jump "+Json.Encode(done));
                }
            }
            Console.WriteLine("PASS "+Host+" cursor: left click and lock leave Overview after every release, right, double, drag, moveAway=false and other panels unchanged");
            // A lock can be interrupted under its key or right after it.
            foreach(string moment in new[]{"click button.up","lock button.up","lock key.up"})
            foreach(string why in new[]{"operator","focus","revoked"}){
                bool locks=moment.StartsWith("lock");
                using(var owner=new InputAuthority(5000)){
                    var panel=new Demo{Width=1920,Height=1008,TestDpi=120};
                    var channel=owner.Grant("demo",1,"cursor","test",panel);
                    Thread other=null;
                    stay=why=="operator"?new Point(1510,250):row;
                    panel.AfterEffect=(kind,code)=>{
                        if(!moment.EndsWith(kind))return;
                        if(why=="operator")Hand(panel,stay);
                        if(why=="focus")panel.InBackground=true;
                        if(why=="revoked"){
                            other=new Thread(owner.TakeOver);other.Start();
                            SpinWait.SpinUntil(()=>owner.Mode!=ControlMode.Pilot,2000);
                        }
                    };
                    long before=owner.Effects;
                    var done=act(panel,channel,row,locks?new Map{{"command","lock_target"}}:new Map());
                    if(other!=null)other.Join();
                    string reason=why=="operator"?"pointer_moved":why=="focus"?"focus_or_geometry_changed":"cancelled";
                    // Move, the key of a lock and button down. A retreat would be one more.
                    Verify(done.Str("reason")==reason && Equals(done["completedClicks"],1) && Equals(done["releaseSucceeded"],true) &&
                        At(panel)==stay && owner.Effects-before==(locks?3:2) && !panel.Held(1) && !panel.Held(17),
                        moment+" retreat after "+why+" at "+At(panel)+" effects="+(owner.Effects-before)+" "+Json.Encode(done));
                }
                Console.WriteLine("PASS "+Host+" cursor: "+moment+", "+why+" stops the retreat, nothing held");
            }
        }

        // Live dial over a black tactical scene. Its best scoring centre is two
        // pixels off the pinned one, although the dial itself has not moved.
        static void ContactDial(){
            using(var dial=new Bitmap("arcs/architecture-2/a2-08/ar-00/huge-hud/samples/Dark-dial.png"))
            foreach(int shift in new[]{0,-3,3}){
                using(var image=new Bitmap(1920,1008,PixelFormat.Format32bppRgb))
                using(var g=Graphics.FromImage(image)){
                    g.DrawImage(dial,new Rectangle(HugeHud.Region.X+shift,HugeHud.Region.Y,184,184));
                    bool seen=HugeHud.TryRead(image,new Rectangle(Point.Empty,image.Size),120)!=null;
                    Verify(seen==(shift==0),"dark dial shift "+shift);
                }
            }
            Console.WriteLine("PASS "+Host+" contact: Huge dial on a black scene, moved dial refused");
        }
        Map Command(Map state,int card,string request,int revision,string objective="keep",string allowed="E",object retarget=null){
            var change=new Map{{"objective",objective},{"allowed",allowed},{"cardRef",card}};
            if(retarget!=null)change["retarget"]=retarget;
            return Call(new Map{{"op","exchange"},{"run",run},{"requestId",request},{"ifRevision",revision},
                {"targetEpoch",1},{"basedOnFrame",state["frameSeq"]},
                {"change",change}});
        }
        static int? ActiveCard(Map state){
            if(state.Get("latest")==null)return null;
            var hit=(state["latest"].AsMap()["cards"] as object[]).Select(c=>c.AsMap()).FirstOrDefault(c=>Equals(c["active"],true));
            return hit==null?null:hit["cardRef"] as int?;
        }
        // The same path through the MCP host, its worker and real admission.
        static void CardProtocol(){
            foreach(string action in new[]{"none","stop","focus","slow"}){
                using(var scene=new ContactScene())
                using(var t=new AsyncCombatTests(false,true)){
                    scene.Rows.Add(ContactScene.Near());scene.Cards="twin-line";
                    t.panel.TestBoard=scene.Draw();
                    int clicks=0;
                    t.panel.AfterEffect=(kind,code)=>{
                        if(kind=="key.down"){
                            t.keys.Add(code);
                            if(action=="stop")t.jobs.Current.Stop("requested");
                            if(action=="focus")t.panel.InBackground=true;
                            if(action=="slow")Thread.Sleep(600);
                        }
                        if(kind=="button.down"){
                            clicks++;
                            Verify(t.panel.Held(69) && Equals(t.panel.ReadCursor()["x"],1469),"click under E on the card");
                            scene.Hud="Keep30Shift";t.panel.TestBoard=scene.Draw();
                        }
                    };
                    t.Start(8,true,true);
                    var s=t.Wait(x=>ActiveCard(x).HasValue);
                    int card=ActiveCard(s).Value;
                    Verify(t.Command(s,card,"bad",1,"keep","W").Str("reason")=="combat_scope" &&
                        t.Command(s,card,"bad",1,"band","WE").Str("reason")=="combat_scope" && t.owner.Effects==0,"card order scope");
                    var receipt=t.Command(s,card,"go",1);
                    Verify(receipt.Str("state")=="queued" && t.Command(s,card,"go",1).Str("state")=="queued" &&
                        t.Command(s,card,"go",1,"orbit","W").Str("reason")=="request_conflict","card idempotent "+Json.Encode(receipt));
                    if(action=="none"){
                        s=t.Wait(x=>Maneuver(x)=="confirmed");
                        Thread.Sleep(600);
                        s=t.Read();
                        Verify(clicks==1 && t.keys.SequenceEqual(new[]{69}) && s.Str("state")=="running" &&
                            Equals(s["maneuver"].AsMap()["cursorReturned"],true),"host card E "+Json.Encode(s["maneuver"]));
                        Verify(t.Command(s,999,"lost",2).Str("state")=="queued","unknown card order");
                        t.Wait(x=>Maneuver(x)=="lock_lost");
                        Verify(clicks==1 && t.keys.Count==1,"unknown card gets nothing");
                    }else if(action=="slow")t.Wait(x=>Maneuver(x)=="unconfirmed");
                    else t.jobs.Current.Join();
                    var end=t.End();
                    Verify(clicks==(action=="none"?1:0) && t.keys.Count==1 && (action=="none" || action=="slow" || Equals(end["maneuver"].AsMap()["cursorReturned"],false)),action+" clicks "+clicks+" "+Json.Encode(end.Get("maneuver")));
                    Console.WriteLine("PASS "+Host+" card: host run, "+(action=="none"?"one E, idempotent orders":action+" under the key, key released, no click")+
                        " "+Json.Encode(end.Get("maneuver")));
                }
            }
        }
        // Real clock and admission: the look under the key has to fit into them.
        static void RetargetProtocol(){
            foreach(string action in new[]{"none","stop","focus","slow","mouse"}){
                using(var scene=new ContactScene())
                using(var t=new AsyncCombatTests(false,true)){
                    scene.Rows.Add(ContactScene.Near());scene.Cards="twin-late";scene.Hud="Keep30Shift";
                    t.panel.TestBoard=scene.Draw();
                    int clicks=0,ups=0;
                    t.panel.AfterEffect=(kind,code)=>{
                        if(kind=="key.down"){
                            t.keys.Add(code);
                            scene.Hint=true;t.panel.TestBoard=scene.Draw();
                            if(action=="stop")t.jobs.Current.Stop("requested");
                            if(action=="focus")t.panel.InBackground=true;
                            if(action=="slow")Thread.Sleep(600);
                            if(action=="mouse")t.panel.Move(800,600);
                        }
                        if(kind=="key.up"){ups++;scene.Hint=false;t.panel.TestBoard=scene.Draw();}
                        if(kind=="button.down"){
                            clicks++;
                            Verify(t.panel.Held(69) && Equals(t.panel.ReadCursor()["x"],1469),"click under E on the card");
                            scene.Cards="twin-line";t.panel.TestBoard=scene.Draw();
                        }
                    };
                    t.Start(8,true,true);
                    var s=t.Wait(x=>ActiveCard(x).HasValue);
                    int card=(int)(s["latest"].AsMap()["cards"] as object[]).Select(c=>c.AsMap()).Single(c=>Equals(c["slot"],0))["cardRef"];
                    Verify(card!=ActiveCard(s),"another card is active");
                    foreach(object bad in new object[]{false,"yes",1})
                        Verify(t.Command(s,card,"bad",1,"keep","E",bad).Str("reason")=="combat_scope","retarget value "+bad);
                    Verify(t.Command(s,card,"bad",1,"orbit","W",true).Str("reason")=="combat_scope" && t.owner.Effects==0,"no retarget for W");
                    int revision=1;
                    if(action=="none"){
                        t.Command(s,card,"plain",revision++);
                        s=t.Wait(x=>Maneuver(x)=="other_active");
                        Verify(t.owner.Effects==0,"ordinary order sends nothing");
                    }
                    Verify(t.Command(s,card,"go",revision,"keep","E",true).Str("state")=="queued" &&
                        t.Command(s,card,"go",revision,"keep","E",true).Str("state")=="queued" &&
                        t.Command(s,card,"go",revision).Str("reason")=="request_conflict","retarget idempotent");
                    if(action=="none"){
                        t.Wait(x=>Maneuver(x)=="confirmed");
                        Thread.Sleep(600);
                    }else if(action=="slow")t.Wait(x=>Maneuver(x)=="not_sent");
                    else t.jobs.Current.Join();
                    var end=t.End()["maneuver"].AsMap();
                    Verify(clicks==(action=="none"?1:0) && t.keys.SequenceEqual(new[]{69}) && ups==1 && !t.panel.Held(69) &&
                        Equals(end["status"],action=="none"?"confirmed":"not_sent") &&
                        (end["retarget"].AsMap()["keepAtMs"]!=null)==(action=="none"),"host retarget "+action+" clicks "+clicks+" "+Json.Encode(end));
                    Console.WriteLine("PASS "+Host+" card: host retarget, "+(action=="none"?"one E":action+" under the key, key released, no click")+" "+Json.Encode(end));
                }
            }
        }
        // The director of Flight has to be heard every five seconds.
        void Alive(){if(permit!=null)permit.Pulse();}
        static string Paused(Map s){return s.Get("paused")==null?null:s["paused"].AsMap().Str("reason");}
        static bool UnderCursor(Map s){return s.Get("latest")!=null && Equals(s["latest"].AsMap().Get("cursorOnOverview"),true);}
        static int Count(Map s,string field){return Convert.ToInt32(s[field]);}
        static string Distances(Map s){
            var rows=s["latest"].AsMap()["overview"].AsMap().Get("contacts") as object[];
            return rows==null?"none":String.Join(" ",rows.Select(r=>r.AsMap()["distanceM"]??"?"));
        }
        // Live tables with the cursor on them, see OverviewRows.
        void Table(ContactScene scene,string name){
            var board=scene.Draw();
            using(var g=Graphics.FromImage(board))using(var part=new Bitmap(RowRoot+name+".png"))
                g.DrawImage(part,new Rectangle(1376,0,544,610),0,0,544,610,GraphicsUnit.Pixel);
            panel.TestBoard=board;
        }
        void ScanTimer(bool on){
            const BindingFlags f=BindingFlags.Instance|BindingFlags.NonPublic;
#if DIRECT_PILOT
            object host=server;
#else
            object host=typeof(PilotChannel).GetField("executor",f).GetValue(typeof(MissionStage).GetField("channel",f).GetValue(stage));
#endif
            typeof(Server).GetField("scanTimer",f).SetValue(host,on?new Timer(_=>{}):null);
        }
        // The operator's mouse does not end a run that only watches (#67).
        static void OperatorMouse(int part=-1){
            var parts=new Action[]{WatchStart,WatchTerm,WatchOrders,WatchEnds};
            for(int i=0;i<parts.Length;i++)if(part<0 || part==i)parts[i]();
        }
        static void Watched(string name){Console.WriteLine("PASS "+Host+" watching: "+name);}
        static void WatchStart(){
            using(var scene=new ContactScene())
            using(var t=new AsyncCombatTests(false,true)){
                scene.Rows.Add(ContactScene.Far());
                t.panel.TestBoard=scene.Draw();
                // Spends the last FULL of the caller.
                t.Call(new Map(),"get_cursor");
                var args=new Map{{"op","start"},{"requestId","armed"},{"frame",t.frame},{"durationSec",5},{"target","Blood Collector"},
                    {"objective","band"},{"allowed","WE"},{"mwd",false}};
                Verify(t.Call(args).Str("status")=="rejected","a start with a target still needs FULL");
                args.Remove("target");args["requestId"]="scan";
                t.ScanTimer(true);
                var denied=t.Call(args);
                t.ScanTimer(false);
                Verify(denied.Str("reason")=="combat_denied","D-scan is checked "+Json.Encode(denied));
                args.Remove("frame");args["requestId"]="test";args["durationSec"]=6;
                var receipt=t.Call(args);
                Verify(receipt.Get("state") as string=="accepted" && Equals(receipt["trackingOnly"],true),"start without FULL "+Json.Encode(receipt));
                t.run=receipt.Str("run");
                args["requestId"]="second";
                Verify(t.Call(args).Str("reason")=="combat_busy","one run at a time");
                t.jobs.Delivered();
                var s=t.Wait(x=>Count(x,"samples")>=2);
                Verify(Tracked(s).HasValue && !UnderCursor(s) && Equals(s["latest"].AsMap()["inputEnabled"],false),"own frames");
                t.End();
                Watched("start without a fresh FULL, D-scan and second run refused");
            }
        }
        static void WatchTerm(){
            using(var scene=new ContactScene())
            using(var t=new AsyncCombatTests(false,true)){
                scene.Rows.Add(ContactScene.Far());
                t.panel.TestBoard=scene.Draw();
                t.Start(6,true,true);
                var s=t.Wait(x=>Count(x,"samples")>=2);
                // The cursor on the table. The padlock is what the client draws then.
                t.Table(scene,"padlock");t.panel.Hand(1500,250);
                s=t.Wait(x=>UnderCursor(x) && Distances(x)=="27000 25000");
                int seen=Count(s,"samples");
                t.Table(scene,"menu");
                s=t.Wait(x=>Distances(x)=="4752 12000" && Count(x,"samples")>seen+1);
                var hidden=(s["latest"].AsMap()["overview"].AsMap()["contacts"] as object[])[0].AsMap();
                Verify(hidden["velocityMps"]==null && Paused(s)==null && Count(s,"skippedFrames")==0,"covered number "+Json.Encode(hidden));
                Watched("cursor on Overview, frames read and marked, a covered number stays null");

                t.panel.Hand(900,400,1);
                s=t.Wait(x=>Paused(x)=="input_busy");
                seen=Count(s,"samples");
                Thread.Sleep(700);
                t.Alive();
                s=t.Read();
                Verify(s.Str("state")=="running" && Count(s,"samples")==seen && Count(s,"skippedFrames")>=3 && Count(s,"ageMs")>600 &&
                    Count(s["paused"].AsMap(),"sinceMs")>600,"a pause must not hide the age "+Json.Encode(s));
                t.panel.TestBoard=scene.Draw();t.panel.Hand(900,400);
                s=t.Wait(x=>Paused(x)==null && Count(x,"samples")>seen+1 && Tracked(x).HasValue);
                Verify(!UnderCursor(s) && s.Items("events",64).Select(e=>e.AsMap()).Any(e=>e.Str("kind")=="observation_skipped" &&
                    e["data"].AsMap().Str("reason")=="input_busy"),"pause in the history");
                // Outside the client the picture is the same.
                t.panel.Hand(2100,400);seen=Count(s,"samples");
                s=t.Wait(x=>Count(x,"samples")>seen+2);
                Verify(!UnderCursor(s) && Paused(s)==null,"cursor outside the client");
                do{t.Alive();Thread.Sleep(100);}while(t.Read().Str("state")!="stopped");
                s=t.Read();
                var timing=s["result"].AsMap()["timing"].AsMap();
                var skipped=timing["skipped"].AsMap();
                Verify(s.Str("reason")=="elapsed" && Count(s,"elapsedMs")>=5900 && t.owner.Effects==0 && Equals(s["result"].AsMap()["effects"],0),
                    "watching must last its whole term "+s.Str("reason"));
                Verify(Equals(skipped["pauses"],1) && Equals(skipped["inputBusy"],s["skippedFrames"]) && Count(skipped,"longestMs")>600 &&
                    Count(timing,"cursorOnOverview")>=3 && Equals(timing["invalidCapture"],0) &&
                    Count(timing["gap"].AsMap(),"count")==Count(s,"samples")-2 && Count(timing["gap"].AsMap(),"maxMs")<Count(s,"maxGapMs") &&
                    Count(s,"maxGapMs")>600,"pause apart from late frames "+Json.Encode(timing)+" "+s["maxGapMs"]);
                Watched("a held button skips frames, whole term, no input "+Json.Encode(timing));
            }
        }
        static void WatchEnds(){
            // A panic locks every later grant of this process, so it is the last.
            foreach(string end in new[]{"stop","takeover","focus","panic"})foreach(bool held in new[]{true,false}){
                if(end=="panic" && !held)continue;
                using(var scene=new ContactScene())
                using(var t=new AsyncCombatTests(false,true)){
                    scene.Rows.Add(ContactScene.Far());
                    t.panel.TestBoard=scene.Draw();
                    t.Start(8,true,true);
                    t.Wait(x=>Count(x,"samples")>=1);
                    if(held){t.panel.Hand(900,400,2);t.Wait(x=>Paused(x)!=null);}
                    else {t.panel.Hand(1700,400);t.Wait(UnderCursor);}
                    if(end=="stop")t.Call(new Map{{"op","stop"},{"run",t.run}});
                    if(end=="takeover")t.permit.Stop(true);
                    if(end=="panic")t.owner.Panic();
                    // Once between two frames, once in the middle of a capture.
                    if(end=="focus")
#if DIRECT_PILOT
                        if(!held)t.panel.OnCapture=()=>t.panel.InBackground=true;else
#endif
                        t.panel.InBackground=true;
                    Verify(SpinWait.SpinUntil(()=>t.jobs.Current.Done,2000),end+" must end the run");
                    var s=t.Read();
                    string reason=s.Str("reason");
                    Verify(s.Str("state")=="stopped" && reason!="elapsed" && reason!="worker_failed" && t.owner.Effects==0 && s["paused"]==null &&
                        (end!="focus" || reason=="focus_lost" || reason=="focus_paused" || reason=="control_lost") && (end!="stop" || reason=="requested"),
                        end+" "+Json.Encode(s));
                    // The return of the focus starts nothing by itself.
#if DIRECT_PILOT
                    t.panel.OnCapture=null;
#endif
                    t.panel.InBackground=false;t.panel.Hand(900,400);
                    Thread.Sleep(300);
                    Verify(t.jobs.Current.Done && Equals(t.Read()["samples"],s["samples"]),"no revival");
                    Watched(end+(held?" with a held button":" with the cursor on Overview")+" ends the run, reason "+reason);
                }
            }
        }
        // An order dies of the same events, before the click and after it.
        static void WatchOrders(){
            foreach(string when in new[]{"prepare","between","card"})foreach(string what in new[]{"input_busy","cursor_on_overview","cursor_outside"}){
                using(var scene=new ContactScene())
                using(var t=new AsyncCombatTests(false,true)){
                    scene.Rows.Add(ContactScene.Far());
                    // Another setpoint or an unread caption keeps the order waiting.
                    if(when=="prepare")scene.Hud="Keep25";
                    if(when=="card")scene.Cards="twin-line";
                    t.panel.TestBoard=scene.Draw();
                    // The click selects nothing, the order waits between click and key.
                    t.panel.AfterEffect=(kind,code)=>{if(kind=="key.down")t.keys.Add(code);};
                    t.Start(8,true,true);
                    var s=t.Wait(x=>Tracked(x).HasValue);
                    if(when=="card"){
                        s=t.Wait(x=>ActiveCard(x).HasValue);
                        scene.Hint=true;t.panel.TestBoard=scene.Draw();
                        int drawn=Count(s,"samples");
                        s=t.Wait(x=>Count(x,"samples")>drawn+1);
                    }
                    var reply=when=="card"?t.Command(s,ActiveCard(s).Value,"go",1,"orbit","W"):t.Engage(s,Tracked(s).Value,"go",1);
                    Verify(reply.Str("state")=="queued","order");
                    t.Wait(x=>Maneuver(x)==(when=="between"?"await_selection":when=="card"?"await_card":"await_mode"));
                    long before=t.owner.Effects;
                    if(when=="between")Verify(before>0,"clicked");
                    if(what=="input_busy")t.panel.Hand(900,400,1);
                    else if(what=="cursor_on_overview")t.panel.Hand(1500,400);
                    else t.panel.Hand(-5,400);
                    s=t.Wait(x=>Equals(x.Get("maneuver")==null?null:x["maneuver"].AsMap()["done"],true));
                    Verify(Maneuver(s)=="revoked" && s["maneuver"].AsMap().Str("detail")==what,when+" "+what+" "+Json.Encode(s["maneuver"]));
                    // A free mouse and a readable caption must not bring the old gesture back.
                    scene.Selected=scene.Rows[0];scene.Hud="Approach";scene.Hint=false;t.panel.TestBoard=scene.Draw();t.panel.Hand(900,400);
                    int seen=Count(s,"samples");
                    s=t.Wait(x=>Count(x,"samples")>seen+4);
                    Verify(s.Str("state")=="running" && t.keys.Count==0 && t.owner.Effects==before,when+" "+what+" old gesture "+Json.Encode(s["maneuver"]));
                    t.End();
                    Watched("order, "+when+", "+what+", dropped for good, watching goes on");
                }
            }
        }
        // The same path through the MCP host, its worker and real admission.
        Map Engage(Map state,int contact,string request,int revision){
            return Call(new Map{{"op","exchange"},{"run",run},{"requestId",request},{"ifRevision",revision},
                {"targetEpoch",1},{"basedOnFrame",state["frameSeq"]},
                {"change",new Map{{"objective","band"},{"allowed","WE"},{"contactRef",contact}}}});
        }
        static int? Tracked(Map state){
            if(state.Get("latest")==null)return null;
            var rows=state["latest"].AsMap()["overview"].AsMap().Get("contacts") as object[];
            var hit=rows==null?null:rows.Select(r=>r.AsMap()).FirstOrDefault(r=>Equals(r["confidence"],"confirmed"));
            return hit==null?null:hit["contactRef"] as int?;
        }
        static string Maneuver(Map state){
            return state.Get("maneuver")==null?null:state["maneuver"].AsMap().Str("status");
        }
        static void ContactProtocol(){
            foreach(string action in new[]{"none","slow","stop","focus","mouse"}){
                using(var scene=new ContactScene())
                using(var t=new AsyncCombatTests(false,true)){
                    scene.Rows.Add(ContactScene.Far());
                    t.panel.TestBoard=scene.Draw();
                    int y=0;
                    t.panel.AfterEffect=(kind,code)=>{
                        if(kind=="button.down"){y=(int)t.panel.ReadCursor()["y"];scene.Click(y);t.panel.TestBoard=scene.Draw();}
                        // The source frame grows too old for a press, not for the retreat.
                        if(kind=="button.down" && action=="slow")Thread.Sleep(500);
                        if(kind=="button.up" && action=="mouse")Hand(t.panel,new Point(700,500));
                        if(kind=="button.up" && action=="stop")t.jobs.Current.Stop("requested");
                        if(kind=="button.up" && action=="focus")t.panel.InBackground=true;
                        if(kind=="key.down"){t.keys.Add(code);if(code==87){scene.Hud="Orbit";t.panel.TestBoard=scene.Draw();}}
                    };
                    t.Start(8,true,true);
                    var s=t.Wait(x=>Tracked(x).HasValue);
                    var first=s;
                    int contact=Tracked(s).Value;
                    Verify(t.Change(s).Str("reason")=="observation_only" && t.owner.Effects==0,"contact alone grants nothing");
                    Verify(t.Engage(s,contact,"go",2).Str("reason")=="wrong_revision","revision");
                    var receipt=t.Engage(s,contact,"go",1);
                    Verify(receipt.Str("state")=="queued" && t.Engage(s,contact,"go",1).Str("state")=="queued" &&
                        t.Engage(s,contact+1,"go",1).Str("reason")=="request_conflict","idempotent "+Json.Encode(receipt));
                    if(action=="none"){
                        s=t.Wait(x=>Maneuver(x)=="confirmed");
                        Verify(t.keys.SequenceEqual(new[]{87}) && (int)s["revision"]==2 &&
                            Equals(s["maneuver"].AsMap()["contactRef"],contact),"host W "+Json.Encode(s["maneuver"]));
                        Verify(t.Engage(first,contact,"go",1).Str("state")=="queued" &&
                            t.Engage(s,contact,"go",1).Str("reason")=="request_conflict","late repeat returns the receipt");
                        Thread.Sleep(500);
                        Verify(t.keys.Count==1,"repeat pressed again");
                        s=t.Read();
                        Verify(t.Engage(s,999,"lost",2).Str("state")=="queued","second order");
                        t.Wait(x=>Maneuver(x)=="contact_lost");
                        Verify(t.keys.Count==1 && t.Read().Str("state")=="running","unknown contact must not stop tracking");
                        Verify(At(t.panel)==Session.OpenSpace,"host retreat");
                    }else if(action=="slow"){
                        t.Wait(x=>Maneuver(x)=="confirmed");
                        Verify(At(t.panel)==Session.OpenSpace && t.keys.SequenceEqual(new[]{87}),"slow retreat");
                    }else t.jobs.Current.Join();
                    var end=t.End();
                    var result=end["result"].AsMap();
                    if(action=="stop" || action=="focus" || action=="mouse")
                        Verify(At(t.panel)==(action=="mouse"?new Point(700,500):new Point(1608,y)),action+" moved the cursor to "+At(t.panel));
                    Verify(action=="none" || action=="slow"?result.Get("timing")!=null && Equals(result["shadowOnly"],false):t.keys.Count==0,
                        action+" "+Json.Encode(end.Get("maneuver")));
                    Console.WriteLine("PASS "+Host+" contact: host run, "+(action=="none"?"one W, idempotent orders":action=="slow"?"slow click, cursor still leaves":action+" after click, no key, cursor stays"));
                }
            }
        }
    }
}
