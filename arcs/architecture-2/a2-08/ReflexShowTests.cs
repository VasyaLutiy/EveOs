#if !REFLEX_SHOW || !AUTHORITY_TESTS || !DIRECT_GUARD_TESTS
#error Only for the offline Demo build.
#endif
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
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
        static readonly Point Portrait=new Point(1469,38);

        // One of a group. The active one lives in RangeM and ClosingMps.
        internal sealed class Foe {internal double RangeM;internal bool Row=true;internal long? RowEnds;}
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
        internal bool Ordered,Obeys=true,Escapes,Locked=true,OtherCard,Second,Falling,Empty,Orbit30,BlindCard;
        // The operator may move the Overview window down.
        internal int LowerPx;
        internal string Dead="";
        // One spoilt picture: "crowd", "blank" or "cards".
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
        // How long one capture takes. The live client is slower than this one.
        internal int CaptureMs;
        internal ShowClient(string folder,string[] other){
            root=folder;cards=other;
            Panel.Hand(1200,300);
            Panel.OnCapture=()=>{if(CaptureMs>0)Thread.Sleep(CaptureMs);var old=Panel.TestBoard;Panel.TestBoard=Draw();if(old!=null)old.Dispose();};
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
            if(kind=="button.down"){
                var c=Panel.Cursor;
                bool card=Math.Abs(c.X-Portrait.X+88*Slot)<12 && Math.Abs(c.Y-Portrait.Y)<12;
                what=(Panel.Held(87)?"W":Panel.Held(69)?"E":"")+"+"+(card?"card":"nothing");
                if(what=="W+card" && Locked && Obeys){Ordered=true;captionEnds=null;Selected=Target;}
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
            if(later.Value!=null && now>=later.Key){later.Value();later=new KeyValuePair<long,Action>();}
            if(now>=gapEnds){Slots.RemoveAll(x=>x==null);gapEnds=null;}
            if(now>=captionEnds){Ordered=false;coasts=true;captionEnds=null;}
            Rows.RemoveAll(f=>now>=f.RowEnds);
            double wish=!Ordered?coasts?415:0:mwd.HasValue?1829:415;
            OwnMps+=Math.Max(-900*s,Math.Min((mwd.HasValue?900:200)*s,wish-OwnMps));
            if(Escapes && escapes==0 && Needs.All(c=>c=='2'?now-scrambler>4000:now-web>4000)){away=now;escapes++;}
            if(away.HasValue && mwd.HasValue && mwd>away)away=null;
            ClosingMps=away.HasValue?(RangeM<12500?-1000:43):RangeM<=5200?0:!Ordered?217:mwd.HasValue?1746:619;
            RangeM-=ClosingMps*s;
            if(RangeM>9000)scrambler=null;
            if(RangeM>10000)web=null;
            if(Falling)falling=falling??now;
        }
        static int Near(int[,] t,double v){
            return t[Enumerable.Range(0,t.GetLength(0)).OrderBy(i=>Math.Abs(t[i,1]-v)).First(),0];
        }
        // The icon of a running module lives, so its frames are played in turn.
        int Phase(long? since,int from,int to){return since.HasValue?from+(int)((Now-since.Value)/Pace)%(to-from+1):555;}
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
                if(Target!=null)Pack(g,board,spoil);
                else{
                    Put(g,Near(rowAt,RangeM),2,Distance);
                    Put(g,Near(radialAt,-ClosingMps),2,Speeds);
                }
                if(Locked && Target==null){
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
                else Put(g,Ordered?1140:555,3,Caption);
                Put(g,Near(ownAt,OwnMps),3,Speed);
                Put(g,Phase(mwd,1151,1178),3,Icon(1));
                Put(g,Phase(scrambler,641,652),3,Icon(2));
                Put(g,Phase(web,630,652),3,Icon(4));
                if(spoil=="blank")g.Clear(Color.Black);
                if(spoil=="cards")g.FillRectangle(Brushes.Black,1376,0,170,130);
            }
            return board;
        }
        // Sorted by distance, as the table of the operator is.
        void Pack(Graphics g,Bitmap board,string spoil){
            Target.RangeM=RangeM;
            int i=0;
            var rows=Rows.OrderBy(f=>f.RangeM).ToArray();
            g.FillRectangle(Brushes.Black,1376,215,544,19*rows.Length);
            foreach(var f in rows.Skip(spoil=="fewer"?1:0)){
                Put(g,1140,2,new Rectangle(0,215,544,19),0,19*i);
                Put(g,Near(rowAt,f.RangeM),2,Distance,0,19*i);
                Put(g,Near(radialAt,f==Target?-ClosingMps:0),2,Speeds,0,19*i);
                if(f!=Selected){
                    // The highlight turned into the plain ground, white stays white.
                    var row=new Rectangle(1376,215+19*i,544,19);
                    Color bg=board.GetPixel(1376+300,215+19*i+2),plain=board.GetPixel(1376+300,215+19*rows.Length+190);
                    Func<int,int,float> k=(a,b)=>(255f-b)/(255f-a);
                    float kr=k(bg.R,plain.R),kg=k(bg.G,plain.G),kb=k(bg.B,plain.B);
                    using(var copy=board.Clone(row,board.PixelFormat))using(var less=new ImageAttributes()){
                        less.SetColorMatrix(new ColorMatrix{Matrix00=kr,Matrix11=kg,Matrix22=kb,Matrix40=1-kr,Matrix41=1-kg,Matrix42=1-kb});
                        g.DrawImage(copy,row,0,0,544,19,GraphicsUnit.Pixel,less);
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
                Put(g,Near(cardAt,f.RangeM),2,CardText,-88*s);
                if(f==Target && (web.HasValue || scrambler.HasValue))
                    Put(g,web.HasValue && scrambler.HasValue?Phase(web,1100,1112):web.HasValue?Phase(web,634,652):Phase(scrambler,660,678),2,new Rectangle(45,124,95,16),-88*s);
                if(f==Target && BlindCard)g.FillRectangle(Brushes.Black,1420-88*s,108,95,32);
            }
        }
        Bitmap Strip(string name){
            Bitmap b;
            if(!cache.TryGetValue(name,out b))cache[name]=b=new Bitmap(name);
            return b;
        }
        public void Dispose(){foreach(var b in cache.Values)b.Dispose();if(Panel.TestBoard!=null)Panel.TestBoard.Dispose();}
    }

    // One run of the real show on the simulator, in real time.
    sealed class ShowBench : IDisposable
    {
        internal readonly ShowClient Client;
        internal readonly InputAuthority Owner=new InputAuthority(5000);
        internal readonly ReflexShow Show;
        internal readonly List<string> Said=new List<string>();
        internal readonly List<bool> Sounds=new List<bool>();
        readonly ChaseWriter files;
        readonly string folder;
        Thread flying;
        internal string End;
        internal long EndedAt;
        internal Exception Failed;

        internal ShowBench(string record,string[] cards,Blueprint b,ShipPassport ship){
            Client=new ShowClient(record,cards);
            folder=Path.Combine(Path.GetTempPath(),"show-test-"+Guid.NewGuid().ToString("N"));
            files=new ChaseWriter(folder,false);
            // The simulator keeps its lock in a file of its own after a panic.
            if(Owner.Mode==ControlMode.Locked)Owner.RecoverAfterInspection();
            int turn=0;
            Show=new ReflexShow(b,ship,Client.Panel,Owner,()=>{
                    // Live, every grant has a device of its own. There is one simulator.
                    if(turn>0)typeof(Device).GetField("dispatch",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(Client.Panel,null);
                    return Owner.Grant("demo",1,"show","turn-"+ ++turn,Client.Panel);
                },files,
                s=>{lock(Said)Said.Add(s);},up=>{lock(Sounds)Sounds.Add(up);});
        }
        internal ShowBench Go(int patienceMs=20000){
            flying=new Thread(()=>{
                try{End=Show.Run(patienceMs);}catch(Exception e){Failed=e;End="exception";}
                EndedAt=Client.Now;
            }){IsBackground=true};
            flying.Start();
            return this;
        }
        internal bool Until(Func<bool> seen,int ms){
            var t=Stopwatch.StartNew();
            while(!seen()){
                if(t.ElapsedMilliseconds>ms || !flying.IsAlive)return seen();
                Thread.Sleep(5);
            }
            return true;
        }
        // Waits for the end, then makes sure that nothing more is pressed.
        internal string Finish(int ms){
            if(!flying.Join(ms)){Show.Halt("test_timeout");flying.Join(5000);throw new Exception("still flying: "+Client.Sent+" | "+Tail());}
            if(Failed!=null)throw new Exception("show failed",Failed);
            // Let go of the operator's own button before looking for ours.
            var c=Client.Panel.Cursor;
            Client.Panel.Hand(c.X,c.Y);
            long before=Owner.Effects;
            Thread.Sleep(400);
            if(Owner.Effects!=before)throw new Exception("input after the end");
            foreach(int code in new[]{1,2,4,16,17,18,69,81,87,112,113,114,115})
                if(Client.Panel.Held(code))throw new Exception("still held "+code);
            return End;
        }
        internal string Tail(){lock(Said)return String.Join(" / ",Said.Skip(Math.Max(0,Said.Count-6)));}
        internal string Text {get{return Show.Report.Text();}}
        public void Dispose(){
            files.Dispose();Owner.Dispose();Client.Dispose();
            if(Environment.GetEnvironmentVariable("SHOW_KEEP")!=null){Console.WriteLine(folder);return;}
            try{Directory.Delete(folder,true);}catch(IOException){}
        }
    }

    static class ReflexShowTests
    {
        static string record;
        static string[] cards;
        static Blueprint plan;
        static ShipPassport ship;
        static int failed;

        static void Check(string name,Func<string> test){
            var t=Stopwatch.StartNew();
            string wrong;
            try{wrong=test();}catch(Exception e){wrong=e.ToString();}
            if(wrong!=null)failed++;
            Console.WriteLine((wrong==null?"PASS ":"FAIL ")+name+" ("+(t.ElapsedMilliseconds/1000.0).ToString("0.0",BlueprintWords.Ru)+" с)"+(wrong==null?"":"\r\n  "+wrong));
        }
        static ShowBench Bench(bool other=false){return new ShowBench(record,other?cards:null,use??plan,ship);}
        static Blueprint use;

        // The whole minute with the very blueprint of the show: order, drive,
        // web, scrambler, the enemy slips away and is caught again.
        static string Whole(Action<ShowClient> how=null,bool other=false){
            using(var b=Bench(other)){
                b.Client.Escapes=true;
                // What this blueprint switches on, by the keys of the client.
                Func<EveOS.Blueprint.Module,bool> uses=m=>(use??plan).Rules.Any(r=>r.Act==EveOS.Blueprint.Act.ModuleOn && r.Module==m);
                bool web=uses(EveOS.Blueprint.Module.Web),scram=uses(EveOS.Blueprint.Module.Scrambler);
                b.Client.Needs=(scram?"2":"")+(web?"4":"");
                var tackle=new[]{web?"Alt+F4":null,scram?"Alt+F2":null}.Where(x=>x!=null).ToArray();
                if(tackle.Length==0)return "this blueprint holds nobody, the enemy would never slip away";
                if(how!=null)how(b.Client);
                b.Go();
                string end=b.Finish(90000);
                Console.WriteLine(b.Text);
                if(end!="time_over")return "ended "+end+": "+b.Tail();
                int all=2+tackle.Length;
                var first=b.Client.Log.Select(x=>x.Value).Take(all).ToArray();
                if(String.Join(" ",first)!="W+card Alt+F1 "+String.Join(" ",tackle))return "order "+b.Client.Sent;
                foreach(string key in new[]{"Alt+F2","Alt+F4"}.Except(tackle))if(b.Client.At(key).Length>0)return "nobody asked for "+key+" "+b.Client.Sent;
                long lost=b.Client.Log[all-1].Key;
                if(!b.Client.At("Alt+F1").Any(t=>t>lost))return "no return "+b.Client.Sent;
                long back=b.Client.At("Alt+F1").First(t=>t>lost);
                if(tackle.Any(key=>!b.Client.At(key).Any(t=>t>back)))return "not caught again "+b.Client.Sent;
                if(b.Client.At("W+card").Length!=1)return "order repeated "+b.Client.Sent;
                long took=b.EndedAt-b.Client.Log[0].Key;
                if(took<58000 || took>61500)return "lasted "+took;
                return b.Sounds.SequenceEqual(new[]{true,false})?null:"sounds";
            }
        }
        // Real cards with the icon of a web, moved by one line up and down.
        static string Lines(){
            foreach(string file in Directory.GetFiles(cards[1],"*-1.png").OrderBy(x=>x).Skip(30))
                using(var card=new Bitmap(file)){
                    var two=HugePanelReader.ReadCardArea(card).Single().Distance;
                    foreach(int by in new[]{-14,15})using(var moved=card.Clone(new Rectangle(0,0,580,140),PixelFormat.Format24bppRgb)){
                        using(var g=Graphics.FromImage(moved)){
                            g.FillRectangle(Brushes.Black,480,82,100,58);
                            g.DrawImage(card,new Rectangle(480,96+by,100,140-96-Math.Max(0,by)),480,96,100,140-96-Math.Max(0,by),GraphicsUnit.Pixel);
                        }
                        var other=HugePanelReader.ReadCardArea(moved).Single().Distance;
                        if(other!=two)return Path.GetFileName(file)+" by "+by+": "+other+" instead of "+two;
                    }
                }
            return null;
        }
        // Waits for the first order, then the event, then the end.
        // want may name two ends, the mouse and its button come from one hand.
        static string Stop(string want,Action<ShowBench> happens,int withinMs,string after="W+card",int laterMs=300){
            using(var b=Bench()){
                b.Go();
                if(!b.Until(()=>b.Client.At(after).Length>0,20000))return "never pressed "+after+": "+b.Tail();
                Thread.Sleep(laterMs);
                long at=b.Client.Now;
                happens(b);
                string end=b.Finish(20000);
                long took=b.EndedAt-at;
                if(!want.Split(' ').Contains(end))return "ended "+end+" instead of "+want+": "+b.Tail();
                if(took>withinMs)return "took "+took+" ms";
                var late=b.Client.Log.Where(x=>x.Key>at+withinMs).ToArray();
                if(late.Length>0)return "pressed later "+late[0].Value;
                Console.WriteLine("  "+want+": конец через "+took+" мс");
                return b.Text.Contains(ShowWords.End(end))?null:"report "+b.Text;
            }
        }
        // The very blueprint of the show, allowed to fight so many.
        static Blueprint For(int enemies){
            var b=Blueprint.Parse(text);
            b.MaxEnemies=enemies;
            return b;
        }
        static string text;
        static ShowBench Pack(int most,params double[] ranges){
            var b=new ShowBench(record,null,For(most),ship);
            b.Client.Group(ranges);
            return b;
        }
        static string[] Tackle(){
            return plan.Rules.Where(r=>r.Act==Blueprint.Act.ModuleOn && r.Module!=Blueprint.Module.Propulsion).Select(r=>r.Module==Blueprint.Module.Web?"Alt+F4":"Alt+F2").Distinct().ToArray();
        }
        // The order and everything that holds a target were given, all after at.
        static bool Holds(ShowBench b,long at,int ms=30000){
            return b.Until(()=>new[]{"W+card"}.Concat(Tackle()).All(k=>b.Client.At(k).Any(t=>t>at)),ms);
        }
        static string Quit(ShowBench b,string wrong){
            b.Show.Halt("ctrl_c");
            string end=b.Finish(10000);
            Console.WriteLine("  "+b.Client.Sent);
            return wrong!=null?wrong+", ended "+end+", "+b.Client.Sent+": "+b.Tail():end=="ctrl_c"?null:"ended "+end+": "+b.Tail();
        }
        // The target dies: everything is given anew, and nothing before the
        // death is proven.
        static string Dies(double[] ranges,bool gap,bool rowFirst){
            using(var b=Pack(3,ranges)){
                b.Go();
                if(!Holds(b,-1))return Quit(b,"first target not held");
                Thread.Sleep(1500);
                int left=ranges.Length;
                while(--left>0){
                    long at=b.Client.Now;
                    b.Client.Kill(b.Client.Target,gap,rowFirst);
                    if(!Holds(b,at))return Quit(b,"next target not held, left "+left);
                    long first=b.Client.Log.First(x=>x.Key>at).Key-at;
                    Console.WriteLine("  осталось "+left+", первое нажатие через "+first+" мс");
                    if(first<800)return Quit(b,"pressed before the loss was proven");
                    Thread.Sleep(1500);
                }
                // The last one. Nothing is left to do.
                b.Client.Kill(b.Client.Target);
                string end=b.Finish(8000);
                Console.WriteLine("  "+b.Client.Sent);
                Console.WriteLine(b.Text);
                if(end!="target_lost")return "ended "+end+": "+b.Tail();
                foreach(string k in new[]{"W+card"}.Concat(Tackle()))if(b.Client.At(k).Length!=ranges.Length)return k+" "+b.Client.At(k).Length+" times: "+b.Client.Sent;
                return null;
            }
        }
        static string Format(){
            Func<string,string> with=v=>text.Replace("\"version\"","\"max_enemies\": "+v+", \"version\"");
            if(Blueprint.Parse(text).MaxEnemies!=1)return "without the field "+Blueprint.Parse(text).MaxEnemies;
            foreach(int n in new[]{1,3,Blueprint.MostEnemies})if(Blueprint.Parse(with(n.ToString())).MaxEnemies!=n)return "not "+n;
            foreach(string bad in new[]{"0","-1","2.5",(Blueprint.MostEnemies+1).ToString(),"\"3\"","null","true"})
                try{Blueprint.Parse(with(bad));return "accepted "+bad;}
                catch(Blueprint.FormatError e){if(e.Refusal.Where!="max_enemies" || BlueprintWords.Refuse(e.Refusal)=="")return bad+": "+e.Refusal;}
            return null;
        }
        // Rows and their times of a recorded fight of another ship, in groups of
        // up to five. The light nebula hides the cards from the reader, so whose
        // card stands where and which one is active was read by eye.
        // Frame, cards from the right, active place. A letter is a name in Rows.
        static readonly string[][] fight={
            new[]{"460 EMFS 2","469 EMFS 3","470 EMFSC 3","485 EMSC 3","491 ESC 2","493 EC 1","496 EC 0","507 E 0","512",
                "MFESC MFESC MESC ESC EC E","460 485 486 491 493 508"},
            new[]{"684 DPB 0","695 DB 0","712 DB 1","713 B 0","723 BA 0","736 BA 1","747 A 0","750",
                "BPAD BAD BA A","684 694 711 745"}};
        static string Recorded(string folder,bool order){
            var said=new List<string>();
            var all=ChaseSight.Recording(folder).ToArray();
            foreach(var part in fight){
                var steps=part.Take(part.Length-2).Select(x=>x.Split(' ')).ToArray();
                var names=part[part.Length-2].Split(' ');
                var since=part[part.Length-1].Split(' ').Select(int.Parse).ToArray();
                int from=int.Parse(steps[0][0]),to=int.Parse(steps.Last()[0]);
                var sight=new BlueprintSight(For(Blueprint.MostEnemies),ship,long.MaxValue,true);
                foreach(var e in all.Where(x=>x.N>=from && x.N<=to))
                    using(var c=new Bitmap(e.Files+"-1.png"))using(var p=new Bitmap(e.Files+"-2.png"))using(var s=new Bitmap(e.Files+"-3.png")){
                        var look=BlueprintEyes.Read(ChaseSight.Read(c,p,s,e.At),s,ship);
                        var o=look.Seen;
                        var step=steps.Last(x=>x.Length>1 && int.Parse(x[0])<=e.N);
                        string rows=names[since.Count(n=>n<=e.N)-1];
                        if(o.Rows==null || o.Rows.Length!=rows.Length)return e.N+": rows "+(o.Rows==null?"unread":o.Rows.Length+", by eye "+rows);
                        o.Cards=step[1].Select((who,i)=>new TargetCard{Slot=i,Portrait=new Point(1469-88*i,38),Active=i==int.Parse(step[2]),
                            Distance=rows.IndexOf(who)<0?null:o.Rows[rows.IndexOf(who)].Distance}).ToArray();
                        // The order stands until the row of its enemy goes.
                        o.Mode=order && e.N<711?"W":null;o.RangeM=o.Mode==null?(int?)null:2000;
                        o.Caption=o.Mode==null?HugePanelReader.CaptionState.None:HugePanelReader.CaptionState.Unread;
                        var v=sight.Observe(look);
                        if(order && (e.N==from || v.Assigned=="again"))sight.Given();
                        if(v.Assigned!=null)said.Add(e.N+" "+v.Assigned);
                        if(v.Lost!=null)said.Add(e.N+" "+v.Lost);
                    }
            }
            string told=String.Join(", ",said);
            Console.WriteLine("  "+told);
            // By eye: the pilot chose at 469, 485, 493 and 736, the target died at
            // 712. Its row is as far as the one of an enemy that lives, so only
            // the end of the order tells who is gone.
            string want="460 start, 473 operator, 489 unclear, 500 operator, 684 start, "+(order?"700 again, 713 after_loss":"712 unclear")+", 742 operator";
            return told==want?null:"expected "+want;
        }

        // The hand comes while the reflex holds a key of its own.
        static string Inside(string key,string wants){
            using(var b=Bench()){
                bool done=false;
                b.Client.Pressed=what=>{
                    if(done || what!=key)return;
                    done=true;
                    b.Client.Panel.Hand(700,500);
                };
                b.Go();
                string end=b.Finish(30000);
                if(!done)return "never "+key;
                if(end!=wants)return "ended "+end;
                return b.Client.Log.Count<=2?null:"pressed on "+b.Client.Sent;
            }
        }

        static int Main(string[] args){
            Console.OutputEncoding=new UTF8Encoding(false);
            record=args[0];
            text=File.ReadAllText(args[1]);
            plan=Blueprint.Parse(text);
            ship=ShipPassport.Parse(File.ReadAllText(args[2]));
            cards=args[3]=="-"?null:args[3].Split('|');
            string only=args.Length>4 && args[4]!="-"?args[4]:"",group=args.Length>5?args[5]:"-";
            FrameWatch.Warm();
            Action<string,Func<string>> run=(name,test)=>{if(name.IndexOf(only,StringComparison.OrdinalIgnoreCase)>=0)Check(name,test);};

            run("whole minute, the enemy slips away and is caught again",()=>Whole());
            // Live a picture took .35 to .47 s from capture to numbers.
            run("whole minute with the slow pictures of the live client",()=>Whole(c=>c.CaptureMs=330));
            run("whole minute, no distance on the card at all",()=>Whole(c=>c.BlindCard=true));
            run("whole minute, the Overview window 20 px lower",()=>Whole(c=>{c.LowerPx=20;c.BlindCard=true;}));
            if(cards!=null)run("the distance is read below a name of one, two and three lines",Lines);
            if(cards!=null)run("whole minute, a grid number and module icons below the card",()=>Whole(null,true));

            run("format: the number of enemies",Format);
            if(group!="-")foreach(bool with in new[]{false,true}){
                bool order=with;
                run("group: a recorded fight, who died and who was chosen, "+(order?"with":"without")+" an order",()=>Recorded(group,order));
            }
            run("group: two enemies of one name, the target dies",()=>Dies(new[]{12000.0,9000},false,false));
            run("group: three, the row goes first and the card leaves a gap",()=>Dies(new[]{9000.0,14000,8000},true,true));
            run("group: three, the row goes last",()=>Dies(new[]{7000.0,12000,9500},true,false));
            run("group: a whole minute with a loss in it",()=>{
                using(var b=Pack(2,12000,9000)){
                    b.Go();
                    if(!Holds(b,-1))return Quit(b,"not held");
                    b.Client.Kill(b.Client.Target);
                    string end=b.Finish(90000);
                    long took=b.EndedAt-b.Client.Log[0].Key;
                    return end=="time_over" && took>=58000 && took<=61500 && b.Client.At("W+card").Length==2?null:"ended "+end+" after "+took+", "+b.Client.Sent+": "+b.Tail();
                }
            });
            run("group: another card is active and the last target lives, stop",()=>{
                using(var b=Pack(3,9000,14000,8000)){
                    b.Go();
                    if(!Holds(b,-1))return Quit(b,"not held");
                    long at=b.Client.Now;
                    b.Client.Choose(b.Client.Slots[1]);
                    string end=b.Finish(12000);
                    Console.WriteLine("  конец через "+(b.EndedAt-at)+" мс");
                    return end=="target_changed" && b.Client.Log.All(x=>x.Key<at+300)?null:"ended "+end+", "+b.Client.Sent+": "+b.Tail();
                }
            });
            foreach(int which in new[]{0,2}){
                int place=which;
                run("group: another enemy dies, card "+(place+1)+", the target stays",()=>{
                    using(var b=Pack(3,20000,14000,26000)){
                        b.Client.Target=b.Client.Selected=b.Client.Slots[1];b.Client.RangeM=14000;
                        b.Go();
                        if(!Holds(b,-1))return Quit(b,"not held");
                        long at=b.Client.Now;
                        b.Client.Kill(b.Client.Slots[place]);
                        bool ended=b.Until(()=>b.End!=null,9000);
                        return Quit(b,ended?"stopped":b.Client.Log.Any(x=>x.Key>at+300 && x.Value!="Alt+F1")?"given again":null);
                    }
                });
            }
            // On its way in the target passed both others at their very distance.
            // Which row is whose is lost then: one more order, no module.
            foreach(int which in new[]{0,2}){
                int place=which;
                run("group: another enemy dies after the target passed it, card "+(place+1)+", one more order",()=>{
                    using(var b=Pack(3,9000,14000,8000)){
                        b.Client.Target=b.Client.Selected=b.Client.Slots[1];b.Client.RangeM=14000;
                        b.Go();
                        if(!Holds(b,-1))return Quit(b,"not held");
                        long at=b.Client.Now;
                        b.Client.Kill(b.Client.Slots[place]);
                        bool ended=b.Until(()=>b.End!=null,15000);
                        var after=b.Client.Log.Where(x=>x.Key>at+300 && x.Value!="Alt+F1").Select(x=>x.Value).ToArray();
                        return Quit(b,ended?"stopped":after.Length>1 || after.Any(x=>x!="W+card")?"after it "+string.Join(" ",after):null);
                    }
                });
            }
            // Then nobody can tell whose order it is, so it is given once more.
            run("group: the caption of the dead target stays",()=>{
                using(var b=Pack(3,7000,5500)){
                    b.Client.CaptionStays=true;
                    b.Go();
                    if(!Holds(b,-1))return Quit(b,"not held");
                    long at=b.Client.Now;
                    b.Client.Kill(b.Client.Target);
                    if(!Holds(b,at))return Quit(b,"not given again");
                    Thread.Sleep(9000);
                    return Quit(b,b.Client.At("W+card").Length==2?null:"again and again");
                }
            });
            run("group: a web that still glows is not this target's and is not touched",()=>{
                using(var b=Pack(3,7000,5500)){
                    if(!Tackle().Contains("Alt+F4"))return null;
                    b.Client.WebStays=true;
                    b.Go();
                    if(!Holds(b,-1))return Quit(b,"not held");
                    long at=b.Client.Now;
                    b.Client.Kill(b.Client.Target);
                    if(!b.Until(()=>b.Client.At("W+card").Any(t=>t>at),15000))return Quit(b,"no order");
                    Thread.Sleep(6000);
                    return Quit(b,b.Client.At("Alt+F4").Length==1?null:"pressed a running web");
                }
            });
            run("group: all cards are gone, enemies are left",()=>{
                using(var b=Pack(3,9000,14000)){
                    b.Go();
                    if(!Holds(b,-1))return Quit(b,"not held");
                    b.Client.Unlock();
                    string end=b.Finish(8000);
                    return end=="target_lost"?null:"ended "+end;
                }
            });
            run("group: one enemy more than allowed",()=>{
                using(var b=Pack(2,9000,14000)){
                    b.Go();
                    if(!Holds(b,-1))return Quit(b,"not held");
                    b.Client.Next.Enqueue(()=>b.Client.Rows.Add(new ShowClient.Foe{RangeM=20000}));
                    string end=b.Finish(8000);
                    return end=="more_enemies"?null:"ended "+end;
                }
            });
            run("group: does not begin with more than allowed, nor with a blueprint for one",()=>{
                foreach(int most in new[]{1,2})using(var b=Pack(most,9000,14000,8000)){
                    b.Go(6000);
                    string end=b.Finish(12000);
                    if(end!="waited_too_long" || b.Owner.Effects!=0)return "for "+most+" ended "+end+", "+b.Client.Sent;
                }
                return null;
            });
            run("group: two rows fit the card, no distance is borrowed",()=>{
                using(var b=Pack(3,5200,5700)){
                    b.Client.BlindCard=true;
                    b.Go(6000);
                    string end=b.Finish(12000);
                    return end=="waited_too_long" && b.Owner.Effects==0?null:"ended "+end+", "+b.Client.Sent;
                }
            });
            run("group: one bad picture does not end the show",()=>{
                using(var b=Pack(3,12000,9000,14000)){
                    b.Go();
                    if(!b.Until(()=>b.Client.At("W+card").Length>0,20000))return Quit(b,"never ordered");
                    foreach(string kind in new[]{"crowd","blank","cards","fewer"}){
                        Thread.Sleep(900);
                        b.Client.Spoil=kind;
                    }
                    bool held=Holds(b,-1);
                    Thread.Sleep(3500);
                    return Quit(b,!held?"not held":b.Client.At("W+card").Length>1?"order given again":null);
                }
            });

            run("stop: the mouse moved",()=>Stop("operator_mouse",b=>b.Client.Panel.Hand(1100,420),250,"W+card",2500));
            run("stop: a mouse button",()=>Stop("operator_button operator_mouse",b=>{var c=b.Client.Panel.Cursor;b.Client.Panel.Hand(c.X,c.Y,2);},250,"W+card",2500));
            run("stop: Esc",()=>Stop("operator_key",b=>{var c=b.Client.Panel.Cursor;b.Client.Panel.Hand(c.X,c.Y,27);},250,"W+card",2500));
            run("stop: another window",()=>Stop("focus_lost",b=>b.Client.Panel.InBackground=true,250,"W+card",2500));
            run("stop: Ctrl+Shift+F12",()=>Stop("panic",b=>b.Owner.Panic(),400,"W+card",2500));
            run("stop: the target is gone",()=>Stop("target_lost",b=>b.Client.Locked=false,4500,"Alt+F1",0));
            run("stop: another target",()=>Stop("target_changed",b=>b.Client.OtherCard=true,4500,"Alt+F1",0));
            run("stop: a second enemy",()=>Stop("more_enemies",b=>b.Client.Second=true,7500,"Alt+F1",0));
            // The recorded fight took the shield to 69 % only, never as fast as
            // the 15 s of this blueprint. So this one test asks for 25 s.
            run("stop: the shield",()=>{
                use=Blueprint.Parse(new Regex("\"value\":\\s*15\\b").Replace(File.ReadAllText(args[1]),"\"value\": 25",1));
                if(!ReflexShow.Danger(use).Single().When.Any(c=>c.Value==25))return "no 25 in the blueprint";
                try{return Stop("shield_low",b=>b.Client.Falling=true,9000,"Alt+F1",0);}finally{use=null;}
            });
            run("stop: the shield below what can be read",()=>Stop("shield_low",b=>b.Client.Empty=true,6000,"W+card",200));
            run("stop: the client orbits at 30 km",()=>{
                using(var b=Bench()){
                    b.Client.Orbit30=true;
                    b.Go();
                    string end=b.Finish(20000);
                    return end=="wrong_setting" && b.Client.Sent=="W+card"?null:"ended "+end+", "+b.Client.Sent+": "+b.Tail();
                }
            });
            run("stop: the mouse under the card gesture",()=>Inside("key.down 87","operator_mouse"));
            run("stop: the mouse during a module",()=>Inside("Alt+F1","operator_mouse"));

            // Tolerance: one lying picture of each kind changes nothing.
            run("one bad picture does not end the show",()=>{
                using(var b=Bench()){
                    b.Go();
                    if(!b.Until(()=>b.Client.At("W+card").Length>0,20000))return "never ordered";
                    foreach(string kind in new[]{"crowd","blank","cards"}){
                        Thread.Sleep(700);
                        b.Client.Spoil=kind;
                    }
                    bool web=b.Until(()=>b.Client.At("Alt+F4").Length>0,25000);
                    b.Show.Halt("ctrl_c");
                    string end=b.Finish(10000);
                    return web && end=="ctrl_c"?null:"ended "+end+": "+b.Tail();
                }
            });
            // No blind repeat, but not a dead end either.
            run("a gesture without effect is decided anew, not before its time",()=>{
                using(var b=Bench()){
                    b.Client.Obeys=false;b.Client.Dead="4";
                    b.Go();
                    if(!b.Until(()=>b.Client.At("W+card").Length>1,30000))return "never again: "+b.Tail();
                    b.Client.Obeys=true;
                    if(!b.Until(()=>b.Client.At("Alt+F4").Length>1,40000))return "web never again: "+b.Tail();
                    b.Show.Halt("ctrl_c");
                    b.Finish(10000);
                    foreach(string what in new[]{"W+card","Alt+F4"}){
                        var at=b.Client.At(what);
                        if(at[1]-at[0]<4500)return what+" again after "+(at[1]-at[0]);
                    }
                    Console.WriteLine("  "+b.Client.Sent);
                    return null;
                }
            });
            run("waits for one locked enemy and a still mouse, then begins",()=>{
                using(var b=Bench()){
                    b.Client.Locked=false;
                    b.Go(60000);
                    Thread.Sleep(3500);
                    if(b.Owner.Effects!=0)return "pressed without a target";
                    b.Client.Panel.Hand(1100,350);
                    Thread.Sleep(500);
                    b.Client.Second=true;b.Client.Locked=true;
                    Thread.Sleep(4000);
                    if(b.Owner.Effects!=0)return "pressed with two enemies";
                    b.Client.Second=false;
                    bool ok=b.Until(()=>b.Client.At("W+card").Length>0,15000);
                    b.Show.Halt("ctrl_c");
                    string end=b.Finish(10000);
                    return ok?null:"never began, ended "+end+": "+b.Tail();
                }
            });
            // Whatever the operator does before the first gesture, it only waits.
            run("the hand of the operator before the first gesture, 30 times",()=>{
                using(var b=Bench()){
                    b.Client.Locked=false;
                    b.Go(200000);
                    for(int i=0;i<30;i++){
                        // Into the running grant, at another moment of the picture each time.
                        if(!b.Until(()=>b.Owner.Mode==ControlMode.Pilot,8000))return "gone after "+i+", ended "+b.End+": "+b.Tail();
                        Thread.Sleep(20+i*13%170);
                        int x=1000+i%2*60;
                        if(i%4==0)b.Client.Panel.Hand(x,360,27);
                        else if(i%4==1)b.Client.Panel.InBackground=true;
                        else if(i%4==2)b.Client.Panel.Hand(x,360,1);
                        else b.Client.Panel.Hand(x,360);
                        if(!b.Until(()=>b.Owner.Mode==ControlMode.Paused,3000))return "no pause at "+i+", ended "+b.End;
                        b.Client.Panel.InBackground=false;
                        b.Client.Panel.Hand(x,360);
                    }
                    if(b.Owner.Effects!=0)return "pressed";
                    b.Client.Locked=true;
                    bool ok=b.Until(()=>b.Client.At("W+card").Length>0,20000);
                    b.Show.Halt("ctrl_c");
                    string end=b.Finish(10000);
                    return ok && end=="ctrl_c"?null:"never began, ended "+end+": "+b.Tail();
                }
            });
            foreach(string last in new[]{"ctrl_c","panic"}){
                string why=last;
                run("ends the wait at once: "+why,()=>{
                    using(var b=Bench()){
                        b.Client.Locked=false;
                        b.Go(60000);
                        if(!b.Until(()=>b.Owner.Mode==ControlMode.Pilot,8000))return "no grant";
                        b.Client.Panel.Hand(1000,360);
                        b.Show.Halt(why);
                        string end=b.Finish(1500);
                        return end==why && b.Owner.Effects==0?null:"ended "+end;
                    }
                });
            }
            run("gives up when nothing comes",()=>{
                using(var b=Bench()){
                    b.Client.Locked=false;
                    b.Go(4000);
                    string end=b.Finish(12000);
                    return end=="waited_too_long" && b.Owner.Effects==0 && b.Sounds.Count==0?null:end;
                }
            });
            Console.WriteLine(failed==0?"PASS reflex show":"FAILED "+failed);
            return failed==0?0:1;
        }
    }
}
