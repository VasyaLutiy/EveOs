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
        internal sealed class Npc {
            internal readonly string Source;
            internal Npc(string source){Source=source;}
        }
        internal static Npc Far(){return new Npc("Keep30Shift");}
        internal static Npc Near(){return new Npc("Metres");}
        internal readonly List<Npc> Rows=new List<Npc>();
        internal Npc Selected;
        internal string Hud="Approach";
        internal bool Headings=true;
        readonly List<Bitmap> frames=new List<Bitmap>();

        // The client highlights a selected row. Remove only that uniform
        // background for the unselected copy, glyphs and icon stay intact.
        static void Row(Bitmap target,Bitmap panel,int y,bool selected){
            for(int j=-9;j<=9;j++){
                var line=Enumerable.Range(0,544).Select(x=>panel.GetPixel(x,229+j)).ToArray();
                var bg=line.OrderBy(c=>c.R+c.G+c.B).ElementAt(line.Length/3);
                for(int x=0;x<544;x++){
                    var c=line[x];
                    if(!selected)c=Color.FromArgb(Math.Max(0,c.R-bg.R),Math.Max(0,c.G-bg.G),Math.Max(0,c.B-bg.B));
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
                g.FillRectangle(Brushes.Black,1376,220,544,95);
                for(int i=0;i<Rows.Count;i++)
                    using(var panel=new Bitmap(Root+Rows[i].Source+"-panel.png"))Row(board,panel,229+19*i,Rows[i]==Selected);
                if(!Headings)g.FillRectangle(Brushes.Black,1376,204,544,12);
            }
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
        internal int Clicks,GestureMs=450;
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
        static void ContactManeuvers(){
            TargetCards();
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
            ContactDial();
            ContactProtocol();
        }
        static void ClosedClient(){
            using(var owner=new InputAuthority(60000))
            using(var scene=new ContactScene()){
                scene.Rows.Add(ContactScene.Near());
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
                Console.WriteLine("PASS "+Host+" contact: a real device stays closed, proposal only");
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
            foreach(string action in new[]{"none","stop","focus"}){
                using(var scene=new ContactScene())
                using(var t=new AsyncCombatTests(false,true)){
                    scene.Rows.Add(ContactScene.Far());
                    t.panel.TestBoard=scene.Draw();
                    int y=0;
                    t.panel.AfterEffect=(kind,code)=>{
                        if(kind=="button.down"){y=(int)t.panel.ReadCursor()["y"];scene.Click(y);t.panel.TestBoard=scene.Draw();}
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
                    }else t.jobs.Current.Join();
                    var end=t.End();
                    var result=end["result"].AsMap();
                    Verify(action=="none"?result.Get("timing")!=null && Equals(result["shadowOnly"],false):t.keys.Count==0,
                        action+" "+Json.Encode(end.Get("maneuver")));
                    Console.WriteLine("PASS "+Host+" contact: host run, "+(action=="none"?"one W, idempotent orders":action+" after click, no key"));
                }
            }
        }
    }
}
