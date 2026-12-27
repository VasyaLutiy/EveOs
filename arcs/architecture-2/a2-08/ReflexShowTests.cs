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
    // One run of the real show on the simulator, in real time.
    sealed class ShowBench : IDisposable
    {
        internal readonly ShowClient Client;
        internal readonly InputAuthority Owner=new InputAuthority(5000);
        internal readonly BlueprintFlight Show;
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
            Show=new BlueprintFlight(b,ship,Client.Panel,Owner,()=>{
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
            ChaseSight.Warm();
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
                if(!BlueprintFlight.Danger(use).Single().When.Any(c=>c.Value==25))return "no 25 in the blueprint";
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
