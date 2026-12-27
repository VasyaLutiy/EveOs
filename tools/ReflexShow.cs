#if !REFLEX_SHOW
#error Only cmd_runners\flight\Show-Reflex.cmd builds this program.
#endif
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Act=EveOS.Blueprint.Act;
using Map=System.Collections.Generic.Dictionary<string,object>;
using Module=EveOS.Blueprint.Module;
using Rule=EveOS.Blueprint.Rule;
using View=EveOS.BlueprintSight.View;

namespace EveOS
{
    // One show for the operator: for a minute the reflex flies by a blueprint.
    // Started by hand in a console, never by a model. The eyes and the rules are
    // those of the observer, the hands are CardManeuver and press_key behind
    // InputAuthority. What is added here is only when to begin and when to stop.
    sealed class ReflexShow
    {
        internal const int ShowMs=60000,StillMs=2000,JitterPx=5;
        // A module waits up to 2.4 s for a steady icon and 4 s for its effect.
        const int WorkMs=9000,LookMs=20,PeriodMs=100;
        const int BlindMs=3000;
        // One picture may lie, two in a row end the show.
        const int Twice=2;

        readonly Blueprint plan;
        readonly ShipPassport ship;
        // Looks at focus, mouse and keys on its own thread, sends nothing.
        readonly Device eyes;
        readonly InputAuthority owner;
        readonly Func<PilotChannel> grant;
        readonly ChaseWriter files;
        readonly Action<string> say;
        readonly Action<bool> sound;
        readonly BlueprintSight sight;
        readonly RuleTable table;
        readonly Rule[] danger;
        readonly CardTracker cards=new CardTracker();
        readonly Stopwatch clock=Stopwatch.StartNew();
        readonly ManualResetEvent halted=new ManualResetEvent(false);
        readonly object gate=new object();
        internal readonly ShowReport Report;

        RuleTable.State state=new RuleTable.State();
        volatile PilotChannel channel;
        CardManeuver order;
        Rule ordering;
        // Why the hands are off. The first reason stays.
        string halt,quit;
        // Where the mouse must rest. Null while our own gesture moves it.
        sealed class Place {internal int X,Y;}
        volatile Place rest;
        volatile bool over;
        long workAt;
        // The first gesture starts the minute.
        long firstAt=-1;
        int frames,requests;
        internal int Gestures {get;private set;}

        // The rules by which the blueprint itself calls the shield too low.
        internal static Rule[] Danger(Blueprint b){
            return b.Rules.Where(r=>r.Act==Act.Alert && r.When.All(c=>c.Signal==Blueprint.Shield.Name || c.Signal==Blueprint.ShieldLeft.Name)).ToArray();
        }
        // Null when the keyboard can do what the blueprint wants, else why not.
        internal static string Keys(Blueprint b,ShipPassport ship,KeyBindings keys){
            foreach(var m in b.Rules.Where(r=>r.Module.HasValue).Select(r=>r.Module.Value).Distinct()){
                string name=Key(m,ship),which="модуль «"+Blueprint.Code(m)+"»: ";
                if(name==null || !keys.Keyboard.Modules.Contains(name))return which+"в telemetry\\keyboard.json нет клавиши";
                int? mine=BlueprintSight.Slot(ship,m);
                if(!mine.HasValue)return which+"в паспорте не указано место";
                string slot=keys.Keyboard.SlotOf(name);
                if(slot!="middle-"+mine)return which+"в паспорте место "+mine+", в telemetry\\keyboard.json "+slot;
            }
            return null;
        }
        static string Key(Module m,ShipPassport ship){
            return m==Module.Web?"web":m==Module.Scrambler?"scrambler":ship.Module==ShipPassport.Propulsion.Mwd?"mwd":null;
        }

        internal ReflexShow(Blueprint b,ShipPassport passport,Device guard,InputAuthority authority,Func<PilotChannel> open,
            ChaseWriter writer,Action<string> tell,Action<bool> beep){
            plan=b;ship=passport;eyes=guard;owner=authority;grant=open;files=writer;say=tell;sound=beep;
            sight=new BlueprintSight(b,passport,long.MaxValue,true);table=b.Table();danger=Danger(b);
            Report=new ShowReport(b,passport);
        }

        // Any thread. After this no gesture can begin, and one that has begun is
        // cut short and released by the owner of the input.
        internal void Halt(string why){
            bool first;
            lock(gate){
                // These two end the program, also when something else came first.
                if(why=="ctrl_c" || why=="panic")quit=quit??why;
                first=halt==null;
                if(first)halt=why;
            }
            halted.Set();
            try{if(why=="panic")owner.Panic();else if(first)owner.Pause();}catch(ObjectDisposedException){}
        }
        string Why {get{lock(gate)return quit??halt;}}
        string Quit {get{lock(gate)return quit;}}

        // Returns why it ended. patienceMs: how long to wait for the beginning.
        internal string Run(int patienceMs){
            string told=null,end;
            var window=eyes as EveWindow;
            if(window!=null)window.Enter();
            var guard=new Thread(Watch){IsBackground=true,Name="show guard"};
            try{
                while(true){
                    end=Settle(patienceMs);
                    if(end!=null)break;
                    try{channel=grant();}
                    catch(InvalidOperationException e){
                        // The guard is still taking the last grant back.
                        if(e.Message=="grant_denied" && owner.Mode==ControlMode.Paused)continue;
                        end=e.Message;break;
                    }
                    Volatile.Write(ref workAt,clock.ElapsedMilliseconds);
                    if(!guard.IsAlive)guard.Start();
                    end=Fly(patienceMs,ref told);
                    // The guard names the end first and takes the grant back
                    // after that. Wait for it, else its mode is still the old one.
                    owner.Pause();
                    end=Quit??end;
                    if(Quit!=null || Gestures>0 || !Early(end) || owner.Mode!=ControlMode.Paused)break;
                    // Nothing was sent yet: the operator only moved the mouse, or
                    // the picture is not what it was. Begin anew, any time.
                    if(Report.Began)sound(false);
                    Report.Forget();
                    channel=null;rest=null;order=null;ordering=null;orderFor=null;again=false;firstAt=-1;state=new RuleTable.State();
                    lock(gate){halt=null;halted.Reset();}
                    say("Ещё ничего не нажато, начну заново. Причина: "+ShowWords.End(end)+".");
                }
            }finally{
                over=true;
                Halt("finished");
                owner.Pause();
                if(guard.IsAlive)guard.Join(1000);
                if(window!=null)window.Leave();
            }
            bool locked=owner.Mode==ControlMode.Locked;
            if(locked)end=owner.Reason=="panic"?"panic":"input_uncertain";
            if(Report.Began)sound(false);
            Report.End(end,clock.ElapsedMilliseconds,locked);
            return end;
        }
        static bool Early(string end){
            return end=="operator_mouse" || end=="operator_button" || end=="operator_key" || end=="focus_lost" || end=="control_lost" ||
                end=="target_lost" || end=="target_changed" || end=="target_unclear" || end=="more_enemies" || end=="shield_low" || end=="capture_failed";
        }

        // Before anything is taken: EVE in front, no button, a mouse at rest.
        string Settle(int patienceMs){
            Point? last=null;
            long still=0;
            string told=null;
            while(true){
                if(Why!=null)return Why;
                if(clock.ElapsedMilliseconds>patienceMs)return "waited_too_long";
                Point? at=null;
                string wait=null;
                try{
                    eyes.CheckOperatorStop();eyes.BeginFrame();eyes.Check();
                    var c=eyes.ReadCursor();
                    if(!Equals(c["insideClient"],true))wait="mouse_outside";
                    else if(Pressed(c))wait="operator_button";
                    else if(eyes.Width!=1920 || eyes.Height!=1008 || eyes.Dpi!=120)wait="geometry";
                    else at=Spot(c);
                }catch(OperationCanceledException e){
                    if(Chord(e))return "panic";
                    wait="operator_key";
                }
                catch(InvalidOperationException){wait="not_active";}
                long now=clock.ElapsedMilliseconds;
                if(!at.HasValue || !last.HasValue || Far(at.Value,last.Value)){last=at;still=now;}
                if(wait!=null && wait!=told)say("Жду: "+ShowWords.Wait(wait)+".");
                told=wait;
                if(at.HasValue && now-still>=StillMs){rest=new Place{X=at.Value.X,Y=at.Value.Y};return null;}
                halted.WaitOne(50);
            }
        }
        // CheckOperatorStop names the emergency chord and a plain Esc apart.
        bool Chord(OperationCanceledException e){return eyes.PanicChord && e.Message=="escape";}
        static Point Spot(Map c){return new Point((int)c["x"],(int)c["y"]);}
        static bool Far(Point a,Point b){return Math.Abs(a.X-b.X)>JitterPx || Math.Abs(a.Y-b.Y)>JitterPx;}
        bool Pressed(Map c){
            return Equals(c["leftPressed"],true) || Equals(c["rightPressed"],true) || Equals(c["middlePressed"],true) || eyes.Held(5) || eyes.Held(6);
        }

        // Fifty times a second and apart from the pictures: whatever the reader
        // is busy with, the operator's hand ends the show at once.
        void Watch(){
            var window=eyes as EveWindow;
            if(window!=null)window.Enter();
            try{
                while(!over){
                    var now=channel;
                    if(now!=null && Why==null){
                        string why=Look();
                        long at=clock.ElapsedMilliseconds,first=Interlocked.Read(ref firstAt);
                        if(why==null && first>=0 && at-first>=ShowMs)why="time_over";
                        if(why!=null)Halt(why);
                        // The right to press lives only while the loop does.
                        else if(at-Volatile.Read(ref workAt)<WorkMs)owner.Heartbeat(now);
                    }
                    Thread.Sleep(LookMs);
                }
            }finally{if(window!=null)window.Leave();}
        }
        string Look(){
            var place=rest;
            try{
                eyes.CheckOperatorStop();
                eyes.Check();
                var c=eyes.ReadCursor();
                // Our own gesture checks the mouse itself, more strictly.
                if(place==null || rest!=place)return null;
                return Pressed(c)?"operator_button":Far(Spot(c),new Point(place.X,place.Y))?"operator_mouse":null;
            }catch(OperationCanceledException e){return Chord(e)?"panic":"operator_key";}
            catch(InvalidOperationException){return "focus_lost";}
        }

        // The frames of one grant, until something ends it.
        string Fly(int patienceMs,ref string told){
            int ready=0,crowd=0,low=0,range=0;
            long shieldAt=clock.ElapsedMilliseconds;
            while(true){
                string end=Ended();
                if(end!=null)return end;
                long at=clock.ElapsedMilliseconds;
                if(!Report.Began && at>patienceMs)return "waited_too_long";
                Volatile.Write(ref workAt,at);
                using(var shot=new Shot()){
                    if(!Capture(shot))return Ended()??"capture_failed";
                    var seen=shot.Read.Seen;
                    var view=sight.Observe(BlueprintEyes.Read(shot.Read,shot.Ship,ship));
                    var active=seen.Cards==null || view.DistanceFrom!="overview"?null:seen.Cards.FirstOrDefault(c=>c.Active==true);
                    // The row is known to be this card's.
                    if(active!=null && !active.Distance.HasValue)active.Distance=(int?)view[Blueprint.Distance];
                    cards.Observe(seen.Cards,shot.At);
                    shot.AgeMs=clock.ElapsedMilliseconds-shot.At;
                    if(seen.Rows!=null)crowd=seen.Rows.Length>plan.MaxEnemies?crowd+1:0;
                    // Below the reader's floor the blueprint cannot count any more.
                    if(view[Blueprint.Shield].HasValue)low=view.AtMost.Contains(Blueprint.Shield.Name) ||
                        danger.Any(r=>r.When.All(c=>c.Holds(view.Readings.Read(c.Signal))))?low+1:0;
                    if(view[Blueprint.Shield].HasValue)shieldAt=shot.At;
                    // The client orbits where it is told to in its own settings.
                    range=view.Readings.Blocked!=null?range+1:0;
                    // Blind to the shield the hands pause, they do not give up.
                    string wait=crowd>0?"more_enemies":low>0?"shield_low":shot.At-shieldAt>BlindMs?"shield_unread":view.Readings.Stop??view.Readings.NoHands;
                    // Of a group the client makes the next locked one active itself.
                    bool next=plan.Group && (view.Assigned=="after_loss" || view.Assigned=="again");
                    if(Report.Began){
                        end=view.Readings.Stop??(crowd>=Twice?"more_enemies":low>=Twice?"shield_low":range>=Twice?"wrong_setting":view.Lost!=null?"target_lost":
                            view.Assigned!=null && !next?plan.Group && view.Assigned=="unclear"?"target_unclear":"target_changed":null);
                        if(end!=null){
                            Halt(end);
                            Note(shot,view,null);
                            return end;
                        }
                        if(next){
                            string news=BlueprintWords.Capital(BlueprintWords.Why(view.Assigned=="again"?"again":"next_locked"))+". ";
                            say(news);
                            Report.Next(clock.ElapsedMilliseconds,view,news);
                        }
                        // Meant for the last target, and nothing was sent yet.
                        if(order!=null && order.Gestures==0 && (next || view.Issue=="target_unproven")){order.Revoke("target_gone");Drop();}
                    }else{
                        wait=wait??(seen.Rows==null || seen.Rows.Length==0?"no_enemy":!view[Blueprint.Distance].HasValue?"card_distance_unread":
                            !view[Blueprint.Shield].HasValue?"shield_unread":null);
                        ready=wait==null?ready+1:0;
                        if(ready<Twice){
                            if(wait!=null && wait!=told){say("Жду: "+ShowWords.Wait(wait)+".");told=wait;}
                            Note(shot,view,null);
                            halted.WaitOne(PeriodMs);
                            continue;
                        }
                        told=null;
                        Report.Begin(clock.ElapsedMilliseconds,view);
                        say("ЛЕЧУ САМ. Двинь мышь, и я сразу отпущу управление.");
                        sound(true);
                        // The sound took longer than a picture stays fresh.
                        continue;
                    }
                    view.Readings.NoHands=wait??(order!=null?"gesture_running":null);
                    var made=table.Step(view.Readings,state);
                    state=made.Next;
                    foreach(var o in made.Outcomes)Report.Outcome(o);
                    if(made.Rule!=null)Do((Rule)made.Rule,shot,view);
                    if(order!=null)Steer(shot,view);
                    Note(shot,view,made);
                }
                halted.WaitOne((int)Math.Max(0,PeriodMs-(clock.ElapsedMilliseconds-at)));
            }
        }
        // The owner of the input may notice the end before the guard does.
        string Ended(){
            if(Why!=null)return Why;
            var c=channel;
            if(c.Current)return null;
            return c.LostControl?ShowWords.Lost(c.ControlLossReason):"control_lost";
        }

        sealed class Shot : IDisposable
        {
            internal int Frame;
            internal long At,AgeMs;
            internal DateTime Utc;
            internal Map Cursor;
            internal Bitmap Cards,Panel,Ship;
            internal ChaseSight.Reading Read;
            public void Dispose(){foreach(var b in new[]{Cards,Panel,Ship})if(b!=null)b.Dispose();}
        }
        // The picture that is judged is the very one the gesture refers to.
        bool Capture(Shot s){
            s.At=clock.ElapsedMilliseconds;s.Utc=DateTime.UtcNow;
            using(var profile=new CombatFrameProfile{FullOverview=true}){
                profile.RequestedSession=channel.SessionId;
                Map meta;
                try{meta=Reply(channel.Call("screenshot",new Map{{"format","png"}}));}
                catch(InvalidOperationException){return false;}
                finally{profile.RequestedSession=null;}
                if(profile.Image==null || !Equals(meta.Get("frameId"),profile.ImageId))return false;
                s.Frame=profile.ImageId;s.Cursor=meta["cursor"].AsMap();
                Func<Rectangle,Bitmap> part=r=>profile.Image.Clone(r,PixelFormat.Format24bppRgb);
                s.Cards=part(HugePanelReader.CardArea);s.Panel=part(ChaseSight.PanelArea);s.Ship=part(HugePanelReader.ShipArea);
            }
            s.Read=ChaseSight.Read(s.Cards,s.Panel,s.Ship,s.At);
            return true;
        }
        static Map Reply(object raw){
            return Json.Parse((string)Json.Parse(Json.Encode(raw)).AsMap().Items("content",64)[0].AsMap()["text"]).AsMap();
        }

        void Do(Rule rule,Shot shot,View view){
            if(rule.Act==Act.Alert){
                say(Stamp()+"  "+BlueprintWords.Action(rule,plan,ship));
                Report.Act(rule,clock.ElapsedMilliseconds,view,"сказано");
            }
            else if(rule.Act!=Act.OrderManeuver)Press(rule,shot,view);
            else{
                var card=cards.Tracks.FirstOrDefault(t=>t.Card.Active==true);
                // Without a card the rule asks again after its cooldown.
                if(card==null)return;
                ordering=rule;
                order=new CardManeuver(channel,"show-"+ ++requests,card.Ref,plan.Maneuver==Blueprint.Order.Orbit?"W":"E",
                    ()=>clock.ElapsedMilliseconds,()=>Why==null,null,
                    // The caption of the last target may still stand there.
                    plan.Group && shot.Read.Panel.Mode==(plan.Maneuver==Blueprint.Order.Orbit?"W":"E"));
                orderFor=view.Readings.Subject;again=order.Again;
            }
        }
        // Drives the one card gesture: look twice, press, take the mouse away.
        void Steer(Shot shot,View view){
            bool waiting=order.AwaitingFeedback;
            var huge=shot.Read.Panel;
            // The gesture knows one range only. The blueprint names another one,
            // and the reader has seen that this is what the caption shows.
            if(huge.RangeM.HasValue && plan.Inside(huge.RangeM.Value) && huge.Issue=="hud_wrong_range")huge.Issue=null;
            Point? at=shot.Cursor.Get("x") is int && shot.Cursor.Get("y") is int?Spot(shot.Cursor):(Point?)null;
            bool sent=Hands(()=>order.Observe(shot.Frame,shot.At,huge,cards,at));
            if(!waiting && order.Gestures>0){
                if(sent)Gestures++;
                say(Stamp()+"  "+BlueprintWords.Action(ordering,plan,ship)+(order.AwaitingFeedback?"":" · прервано: "+order.Detail));
                Report.Act(ordering,Interlocked.Read(ref lastAt),view,order.AwaitingFeedback?"отправлено":"прервано: "+order.Detail);
                // The caption was another one before, so the next one is ours.
                if(plan.Group && order.AwaitingFeedback && !again && orderFor==view.Readings.Subject)sight.Given();
            }
            // The table looks for the order itself, no need to wait for more.
            else if(waiting && view[Blueprint.Ordered]==1)order.Revoke("order_seen");
            if(Operator(order.Detail))Halt("operator_mouse");
            if(!order.Done)return;
            // The caption did not change, see Agreed.
            if(again && order.Agreed && orderFor==view.Readings.Subject)sight.Given();
            Drop();
        }
        void Drop(){
            files.Line(new {type="maneuver",utc=ChaseWriter.Stamp(DateTime.UtcNow),report=order.Report()});
            order=null;ordering=null;orderFor=null;again=false;
        }
        // Whom the running gesture was meant for, and whether it repeats the
        // caption that was there before.
        int? orderFor;
        bool again;
        long lastAt;
        void Press(Rule rule,Shot shot,View view){
            Map reply=null;
            bool sent=false;
            // The mouse stays where it is. Moving it ends the press as well.
            Begun(()=>{
                channel.CombatSource(0,()=>0);
                try{reply=Reply(channel.Call("press_key",new Map{{"sessionId",channel.SessionId},{"sourceFrameId",shot.Frame},
                    {"operationId","show-key-"+ ++requests},{"module",Key(rule.Module.Value,ship)},
                    {"desired",rule.Act==Act.ModuleOn?"active":"inactive"},{"uiReady",true}}));}
                finally{channel.CombatSource(0,null);}
            },ref sent);
            if(sent)Gestures++;
            long took=clock.ElapsedMilliseconds-lastAt;
            string status=reply.Get("status") as string,reason=reply.Get("reason") as string;
            string word=!sent?status=="already_satisfied"?"уже так, не нажимал":"не нажато: "+ShowWords.End(reason??status):
                status=="confirmed"?"нажато, HUD подтвердил":"нажато, HUD пока не подтвердил";
            say(Stamp()+"  "+BlueprintWords.Action(rule,plan,ship)+" · "+word);
            Report.Act(rule,lastAt,view,word+", вместе с проверкой "+ShowWords.Seconds(took));
            files.Line(new {type="press",utc=ChaseWriter.Stamp(DateTime.UtcNow),rule=rule.Id,ms=took,reply});
            if(Operator(reason))Halt("operator_mouse");
        }
        // Causes that mean the operator's hand, whoever noticed it first.
        static bool Operator(string reason){
            return reason=="mouse_button_held" || reason=="modifier_held" || reason=="pointer_moved" || reason=="modifier_lost" ||
                reason=="key_lost" || reason=="button_lost" || reason=="escape_cancelled" || reason=="cursor_outside_client";
        }
        // The mouse belongs to the gesture until it is over. Then it must rest
        // where the gesture left it: on the card, in open space, or untouched.
        bool Hands(Action gesture){
            var old=rest;
            var marks=cards.Tracks.Select(t=>t.Card.Portrait).Concat(new[]{CardManeuver.Space,new Point(old.X,old.Y)}).ToArray();
            bool sent=false;
            rest=null;
            try{Begun(gesture,ref sent);}
            finally{
                try{
                    var at=Spot(eyes.ReadCursor());
                    if(marks.Any(m=>!Far(m,at)))rest=new Place{X=at.X,Y=at.Y};
                    else Halt("operator_mouse");
                }catch(InvalidOperationException){Halt("focus_lost");}
            }
            return sent;
        }
        // The minute may end in the middle of a gesture, so it runs from its
        // beginning. An attempt that sent nothing does not count.
        void Begun(Action gesture,ref bool sent){
            lastAt=clock.ElapsedMilliseconds;
            long before=owner.Effects;
            bool first=Interlocked.CompareExchange(ref firstAt,lastAt,-1)==-1;
            try{gesture();}
            finally{
                sent=owner.Effects!=before;
                if(first && !sent)Interlocked.CompareExchange(ref firstAt,-1,lastAt);
            }
        }
        string Stamp(){return firstAt<0?"+0,0 с":"+"+ShowWords.Seconds(lastAt-firstAt);}

        // After the gesture, so that none waits for the disk.
        void Note(Shot s,View view,RuleTable.Decision made){
            var f=new ChaseFrame{N=++frames,Utc=s.Utc,At=s.At,Cursor=Json.Encode(s.Cursor),Png=new[]{s.Cards,s.Panel,s.Ship}.Select(b=>{
                using(var m=new MemoryStream()){b.Save(m,ImageFormat.Png);return m.ToArray();}}).ToArray()};
            files.Frame(f);
            files.Line(new {type="frame",n=f.N,utc=ChaseWriter.Stamp(f.Utc),atMs=f.At,ageMs=s.AgeMs,view=view.Report(),
                rows=s.Read.Seen.Rows==null?null:s.Read.Seen.Rows.Select(r=>new {distanceM=r.Distance,selected=r.Selected,inCaption=r.InCaption}).ToArray(),
                cards=s.Read.Seen.Cards==null?null:s.Read.Seen.Cards.Select(c=>new {slot=c.Slot,active=c.Active,distanceM=c.Distance,covered=c.Covered}).ToArray(),
                maneuver=order==null?null:order.Report(),
                decision=made==null?null:new {rule=made.Rule==null?null:made.Rule.Id,reason=made.Reason,silent=made.Silent}});
            Report.Frame(s.AgeMs);
        }
    }

    // For the operator: what the reflex did, when, and why it ended.
    sealed class ShowReport
    {
        sealed class Deed {internal Rule Rule;internal long At;internal string Text,Then;}
        readonly List<Deed> deeds=new List<Deed>();
        readonly List<long> ages=new List<long>();
        readonly Blueprint plan;
        readonly ShipPassport ship;
        long ended;
        string from,end;
        bool locked;
        internal bool Began {get{return from!=null;}}
        internal ShowReport(Blueprint b,ShipPassport passport){plan=b;ship=passport;}
        static string Facts(View v){
            return String.Join(", ",new[]{Blueprint.Distance,Blueprint.Closing,Blueprint.OwnSpeed,Blueprint.Shield}
                .Select(s=>BlueprintWords.Name(s)+" "+BlueprintWords.Reading(v,s)))+", приказ: "+BlueprintWords.Order(v);
        }
        internal void Begin(long at,View v){from=Facts(v);}
        // Began, but nothing was pressed: the next beginning counts.
        internal void Forget(){from=null;deeds.Clear();}
        // A group: somebody is gone, the show goes on with the active card.
        internal void Next(long at,View v,string news){if(deeds.Count>0)deeds.Add(new Deed{At=at,Text=news+BlueprintWords.Capital(Facts(v))});}
        internal void Frame(long age){ages.Add(age);}
        internal void Act(Rule r,long at,View v,string what){
            deeds.Add(new Deed{Rule=r,At=at,Text=what+". Правило "+r.Id+": "+String.Join("; ",r.When.Select(BlueprintWords.Condition))+". Было: "+Facts(v)});
        }
        internal void Outcome(RuleTable.Outcome o){
            var d=deeds.LastOrDefault(x=>x.Rule!=null && x.Rule.Id==o.Rule);
            if(d!=null)d.Then=o.Seen?"на экране видно через "+ShowWords.Seconds(o.AfterMs):"за "+ShowWords.Seconds(o.AfterMs)+" на экране не видно";
        }
        internal void End(string why,long at,bool shut){end=why;ended=at;locked=shut;}
        internal string Text(){
            var t=new StringBuilder();
            t.AppendLine("ПОКАЗ РЕФЛЕКСА · отчёт");
            t.AppendLine("Чертёж: "+plan.Ship+", "+BlueprintWords.Maneuver(plan.Maneuver,plan.ClientRangeM)+".");
            if(!Began)t.AppendLine("До управления не дошло, ничего не нажато.");
            else{
                t.AppendLine("Перед началом: "+from+".");
                long zero=deeds.Count==0?0:deeds[0].At;
                foreach(var d in deeds)t.AppendLine("+"+ShowWords.Seconds(d.At-zero)+"  "+(d.Rule==null?"":BlueprintWords.Action(d.Rule,plan,ship)+" · ")+d.Text+(d.Then==null?"":". Потом: "+d.Then)+".");
                t.AppendLine(deeds.Count==0?"Ни одно правило не сработало.":"От первого действия до конца "+ShowWords.Seconds(ended-zero)+".");
            }
            t.AppendLine("Конец: "+ShowWords.End(end)+".");
            if(locked)t.AppendLine(ShowWords.Locked);
            if(ages.Count>0)t.AppendLine("Кадров "+ages.Count+", от снимка до показаний обычно "+
                ShowWords.Seconds(ages.OrderBy(x=>x).ElementAt(ages.Count/2))+", дольше всего "+ShowWords.Seconds(ages.Max())+".");
            return t.ToString();
        }
    }

    static class ShowWords
    {
        internal const string Locked="Ввод закрыт на замок до осмотра. Проверь в игре, что ничего не зажато, потом в EveOS.Starter выбери «Снять блокировку после осмотра».";
        internal static string Seconds(double ms){return (ms/1000).ToString("0.0",BlueprintWords.Ru)+" с";}
        // Codes of the input guard for a loss it noticed first.
        internal static string Lost(string reason){
            return reason=="pointer_moved" || reason=="cursor_outside_client"?"operator_mouse":
                reason=="focus_lost" || reason=="focus_or_geometry_changed" || reason=="wrong_foreground_client" || reason=="no_foreground_window"?"focus_lost":"control_lost";
        }
        static readonly Dictionary<string,string> ends=new Dictionary<string,string>{
            {"time_over","минута вышла"},{"operator_mouse","ты взял мышь или клавиатуру"},{"operator_button","нажата кнопка мыши"},{"operator_key","нажат Esc или Ctrl+Shift+F12"},
            {"focus_lost","окно EVE больше не впереди или изменилось"},{"panic","аварийная остановка Ctrl+Shift+F12"},{"ctrl_c","остановлено в окне программы"},
            {"target_lost","цели больше нет в захвате"},{"target_changed","активна другая цель"},{"target_unclear","не видно, прежняя ли это цель"},{"more_enemies","врагов в Overview больше, чем разрешает чертёж"},
            {"shield_low","щит ниже порога чертежа или так низко, что не читается"},{"capsule","корабль потерян"},{"control_lost","управление отозвано"},{"capture_failed","кадр не получен"},
            {"input_uncertain","не удалось подтвердить, что ввод отпущен"},{"waited_too_long","условий для начала не дождался"},{"program_error","ошибка программы"},
            {"input_host_busy","ввод занят другой программой EveOS. Закрой окно DirectPilot или Flight и запусти показ снова"},
            {"wrong_setting","в игре другая дистанция орбиты, не та, что в чертеже. Поставь её правой кнопкой по кнопке орбиты и запусти снова"},
            {"input_host_locked","ввод закрыт на замок после прошлой остановки"},
            {"module_state_uncertain","не разобрал состояние модуля"},{"module_profile_unrecognized","не разобрал приборы"},{"module_slot_unbound","не узнал модуль на его месте"},
            {"module_observation_changed","состояние модуля менялось"},{"module_cycle_ending","цикл модуля ещё заканчивается"}};
        static readonly Dictionary<string,string> waits=new Dictionary<string,string>{
            {"not_active","окно EVE впереди"},{"mouse_outside","мышь внутри окна EVE, на пустом космосе слева от Overview"},{"operator_button","отпусти кнопку мыши"},
            {"operator_key","отпусти Esc"},{"geometry","окно EVE 1920×1008 при масштабе 125 %"},{"no_target","захваченная цель, её карточка активна"},
            {"no_enemy","враг в Overview"},{"more_enemies","врагов в Overview должно быть не больше, чем разрешает чертёж"},{"shield_low","щит выше порога чертежа"},
            {"shield_unread","щит на HUD не читается, убери мышь и окна с приборов"}};
        internal static string End(string code){string s;return code!=null && ends.TryGetValue(code,out s)?s:BlueprintWords.Why(code);}
        internal static string Wait(string code){string s;return waits.TryGetValue(code,out s)?s:End(code);}
    }

    static class ReflexShowProgram
    {
        const int Refused=3,PatienceMs=300000;
        const string Word="SHOW";
        static int Usage(){
            Console.Error.WriteLine(@"Show-Reflex.cmd --ship <паспорт> --blueprint <чертёж> [--check]
Имя без пути ищется в .local\ships\<имя>.json и .local\blueprints\<имя>.json
--check  проверить чертёж, клавиши и свободен ли ввод. Ничего не нажимает");
            return 2;
        }
        static string Local(string file,string folder){
            return Regex.IsMatch(file,@"\A[A-Za-z0-9\-]+\z")?Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..",".local",folder,file+".json")):file;
        }
        static int No(string why){Console.Error.WriteLine("ПОКАЗ НЕ НАЧАТ. "+why);return Refused;}
        // Null when nobody else holds the input. Opens the file, never marks it.
        static string Busy(){
            try{using(var h=new InputHost(false,true))return h.RecoveryRequired?"input_host_locked":null;}
            catch(IOException){return "input_host_busy";}
        }
        static int Main(string[] args){
            Console.OutputEncoding=new UTF8Encoding(false);
            bool check=false;
            string shipFile=null,planFile=null;
            for(int i=0;i<args.Length;i++){
                if(args[i]=="--check")check=true;
                else if(args[i]=="--ship" && i+1<args.Length)shipFile=args[++i];
                else if(args[i]=="--blueprint" && i+1<args.Length)planFile=args[++i];
                else return Usage();
            }
            if(shipFile==null || planFile==null)return Usage();
            ShipPassport ship;
            Blueprint b;
            KeyBindings keys;
            try{ship=ShipPassport.Parse(File.ReadAllText(Local(shipFile,"ships")));}
            catch(Exception e){return No("Паспорт не принят: "+e.Message);}
            try{b=Blueprint.Parse(File.ReadAllText(Local(planFile,"blueprints")));}
            catch(Blueprint.FormatError e){return No("Чертёж не принят. "+BlueprintWords.Refuse(e.Refusal));}
            catch(Exception e){return No("Чертёж не прочитан: "+e.Message);}
            var no=BlueprintCheck.Refusals(b,ship);
            if(no.Length>0)return No("Чертёж не принят:\r\n"+String.Join("\r\n",no.Select(x=>"- "+BlueprintWords.Refuse(x))));
            if(ReflexShow.Danger(b).Length==0)return No("В чертеже нет сообщения о щите, а по нему показ останавливается.");
            try{keys=PilotChannel.ProfileKeys(PilotProfile.Load());}
            catch(Exception e){return No("Раскладка клавиш не прочитана: "+e.Message);}
            string wrong=ReflexShow.Keys(b,ship,keys);
            if(wrong!=null)return No("Клавиши не сходятся, "+wrong+".");
            if(!HugePanelReader.Ready)return No("Нет локальных эталонов чтения экрана.");
            foreach(string line in BlueprintWords.Tell(b,ship))Console.WriteLine(line);
            Console.WriteLine();
            string busy=Busy();
            if(busy!=null)return No(BlueprintWords.Capital(ShowWords.End(busy))+"."+(busy=="input_host_locked"?" "+ShowWords.Locked:""));
            if(check){Console.WriteLine("Готово к показу. Окно игры не запрашивалось, ничего не нажато.");return 0;}
            // On the bench only, until the operator decides about a group (#124).
            if(b.Group)return No("Чертёж для группы врагов, а показ против группы в игре ещё не разрешён. Нужен чертёж, где max_enemies нет или он равен 1.");
            // Only a person at the console starts it, never a pipe.
            if(Console.IsInputRedirected)return No("Слово набирает только человек в окне программы.");
            Console.WriteLine("Рефлекс минуту будет сам нажимать клавиши и мышь в EVE. Остановится сразу, если двинуть мышь, нажать её кнопку или Esc, либо уйти из окна игры.");
            Console.Write("Чтобы разрешить, набери "+Word+" и нажми Enter: ");
            if(!String.Equals((Console.ReadLine()??"").Trim(),Word,StringComparison.OrdinalIgnoreCase))return No("Слово не набрано.");
            return Show(b,ship,keys);
        }
        static int Show(Blueprint b,ShipPassport ship,KeyBindings keys){
            FrameWatch.Warm();
            string folder=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..",".local","chase","show-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")));
            string end;
            ReflexShow show;
            using(var files=new ChaseWriter(folder,true))
            using(var owner=InputAuthority.Desktop(true)){
                owner.Marker=line=>files.Line(new {type="control",utc=ChaseWriter.Stamp(DateTime.UtcNow),line});
                var allowed=new HashSet<string>{"screenshot","click","hover","press_key"};
                var eyes=new EveWindow(0){PanicChord=true};
                int turn=0;
                show=new ReflexShow(b,ship,eyes,owner,()=>{
                    var c=owner.GrantFlight("show","turn-"+ ++turn,eyes.SelectedPid,keys,allowed.Contains);
                    c.ShowOpen=true;
                    return c;
                },files,Console.WriteLine,on=>{
                    // Rising: it flies. Falling: the ship is yours again.
                    try{foreach(int tone in on?new[]{660,880}:new[]{440,330,330})Console.Beep(tone,150);}catch(Exception){}
                });
                Console.CancelKeyPress+=(s,e)=>{e.Cancel=true;show.Halt("ctrl_c");};
                Console.WriteLine("Перейди в окно EVE. "+(b.Group?"Врагов в Overview не больше "+b.MaxEnemies+", цели захвачены заранее, одна активна.":"Нужен один враг, он захвачен и активен.")+" Оставь мышь на пустом космосе и не трогай.");
                try{end=show.Run(PatienceMs);}
                catch(Exception e){
                    owner.Pause();
                    files.Line(new {type="error",error=e.ToString()});
                    Console.Error.WriteLine("Ошибка, ввод отпущен: "+e.GetBaseException().Message);
                    end="program_error";
                    show.Report.End(end,0,owner.Mode==ControlMode.Locked);
                }
            }
            string text=show.Report.Text();
            File.WriteAllText(Path.Combine(folder,"report.txt"),text,new UTF8Encoding(true));
            Console.WriteLine();
            Console.WriteLine(text);
            Console.WriteLine("Отчёт и кадры: "+folder);
            return end=="time_over" || end=="target_lost"?0:1;
        }
    }
}
