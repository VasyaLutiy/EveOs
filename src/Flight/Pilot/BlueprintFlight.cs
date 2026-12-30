#if REFLEX_SHOW || REFLEX_PILOT
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Act=EveOS.Blueprint.Act;
using Map=System.Collections.Generic.Dictionary<string,object>;
using Module=EveOS.Blueprint.Module;
using Rule=EveOS.Blueprint.Rule;
using View=EveOS.BlueprintSight.View;

namespace EveOS
{
    // The reflex flies by a blueprint, for a show or beside the pilot (#129). The
    // eyes and the rules are those of the observer, the hands are CardManeuver and
    // press_key behind InputAuthority. What is added here is only when to begin
    // and when to stop.
    sealed partial class BlueprintFlight
    {
        internal const int StillMs=2000,JitterPx=5;
        // The minute of the show.
        internal int LimitMs=60000;
        // A pilot sits beside it. Then the run is the frame of a whole fight: a
        // lull, another target or a stretch that cannot be read is no end of it.
        internal bool Piloted {get;set;}
        // The pilot's own calls, between two pictures and never inside a gesture.
        internal Action<PilotChannel> Serve {get;set;}
        internal string BlueprintName {get;set;}
        // For whoever asks how it goes, on any thread.
        internal sealed class Moment {
            internal View View;
            internal long At;
            internal DateTime Utc;
            internal string Wait,Passport;
            internal int? ClientM;
            static string StampUtc(DateTime utc){return utc==default(DateTime)?null:ChaseWriter.Stamp(utc);}
            internal string CapturedUtc {get{return StampUtc(Utc);}}
            // The tracker can remember a radial speed after the row has disappeared.
            internal double? Closing {get{return View.DistanceFrom=="overview"?View[Blueprint.Closing]:null;}}
            internal double? ShieldMax {get{return View.AtMost.Contains(Blueprint.Shield.Name)?View[Blueprint.Shield]:null;}}
            static string Lit(double? v){return !v.HasValue?"unread":v==1?"on":"off";}
            internal string OrderOnTarget {get{
                var on=View[Blueprint.Ordered];
                return View.OrderAssumed || !on.HasValue?"unread":on==1?"yes":"no";
            }}
            internal Dictionary<string,string> Modules {get{
                return Enum.GetValues(typeof(Module)).Cast<Module>().ToDictionary(x=>Blueprint.Code(x),x=>Lit(View[Blueprint.Active(x)]));
            }}
            internal static string Number(double? x){return x.HasValue?x.Value.ToString("0.###",System.Globalization.CultureInfo.InvariantCulture):"?";}
            internal static string When(string name,DateTime utc,long age){
                string stamp=StampUtc(utc);
                return " capturedUtc="+(stamp??"?")+" ageMs="+(stamp==null?"?":Math.Max(0,age).ToString())+" (при составлении) blueprint="+(name??"?");
            }
            internal string Brief(string name,long now,bool last=false){
                var v=View;
                return (last?" Последний кадр боя":" Кадр")+When(name,Utc,now-At)+
                    " target="+Number(v.Issue==null?v.Readings.Subject:null)+" distanceM="+Number(v[Blueprint.Distance])+" closingMps="+Number(Closing)+
                    " order="+BlueprintWords.Order(v)+" orderOnTarget="+(v.Issue==null?OrderOnTarget:"unread")+
                    " shieldPct="+(ShieldMax.HasValue?"?":Number(v[Blueprint.Shield]))+" shieldMaxPct="+Number(ShieldMax)+
                    " shieldLeftSec="+Number(v[Blueprint.ShieldLeft])+" (прогноз) modules="+String.Join(",",Modules.Select(x=>x.Key+":"+x.Value));
            }
        }
        internal static string Last(BlueprintFlight f,string name,string end){
            var m=f==null?null:f.Latest;
            return end=="capsule"?" Показаний капсулы нет. blueprint="+name:
                m==null?" Последнего кадра боя нет. blueprint="+name:m.Brief(name,f.Now,true);
        }
        internal volatile Moment Latest;
        // What the beginning waits for.
        internal volatile string Awaited;
        // The words of the blueprint for a shield that is too low.
        internal string Alarm {get;private set;}
        internal long Now {get{return clock.ElapsedMilliseconds;}}
        internal bool Flying {get{var c=channel;return c!=null && c.Current;}}
        // No key or button can go down any more, whatever still runs.
        internal bool Shut {get{return Why!=null && owner.Mode!=ControlMode.Pilot;}}
        internal string LossReason {get{var c=channel;return c==null?null:c.ControlLossReason;}}
        // Who took the foreground, as the guard saw it or the owner of the input.
        volatile Foreground front;
        internal Foreground Front {get{var c=channel;return front??(c==null?null:c.Front);}}
        // Rising: it flies. Falling: the ship is the operator's again.
        internal static void Tones(bool on){
            Sound(on?new[]{660,880}:new[]{440,330,330});
        }
        internal static void Sound(params int[] tones){
            try{foreach(int tone in tones)Console.Beep(tone,150);}catch(Exception){}
        }
        // A module waits up to 2.4 s for a steady icon and 4 s for its effect.
        const int WorkMs=9000,LookMs=20,PeriodMs=100;
        const int BlindMs=3000;
        // Pictures in a row that the client may fail to give beside a pilot.
        const int Failures=50;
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
        BlueprintSight sight;
        readonly RuleTable table;
        readonly Rule[] danger;
        CardTracker cards=new CardTracker();
        readonly Stopwatch clock=Stopwatch.StartNew();
        readonly ManualResetEvent halted=new ManualResetEvent(false);
        readonly object gate=new object();
        internal readonly ShowReport Report;

        RuleTable.State state=new RuleTable.State();
        volatile PilotChannel channel;
        CardManeuver order;
        Rule ordering;
        // Keys that went down and whose module was not seen to obey yet. A pause does
        // not settle them, nor does another target.
        sealed class OpenPress {internal Rule Rule;internal PressWatch Watch;internal long At;}
        readonly Dictionary<Module,OpenPress> pressed=new Dictionary<Module,OpenPress>();
        // Why the hands are off. The first reason stays.
        string halt,quit;
        // Whether this run has given an order of its own, whether the screen has
        // shown it since, and what else speaks for the pilot's question.
        volatile bool ordered,orderSeen;
        volatile string orderWhy,orderTry;
        // Attempts in a row to take the mouse away that did not work.
        int stays;
        // Where the mouse must rest. Null while our own gesture moves it.
        sealed class Place {internal int X,Y;}
        volatile Place rest;
        volatile bool over;
        long workAt;
        // The first gesture starts the minute.
        long firstAt=-1,beganAt=-1;
        int frames,requests;
        internal int Gestures {get;private set;}

        // The rules by which the blueprint itself calls the shield too low.
        internal static Rule[] Danger(Blueprint b){
            return b.Rules.Where(r=>r.Act==Act.Alert && r.When.All(c=>c.Signal==Blueprint.Shield.Name || c.Signal==Blueprint.ShieldLeft.Name)).ToArray();
        }
        // Whether a shield that is low, or not read, takes the hands away (#155).
        // Beside a pilot only the blueprint says so. Without such a rule it fights
        // on, and what depends on the shield simply stays unknown.
        bool Yields {get{return !Piloted || danger.Length>0;}}
        // Null when the keyboard can do what the blueprint wants, else why not.
        internal static string Keys(Blueprint b,ShipPassport ship,KeyBindings keys){
            foreach(var m in b.Rules.Where(r=>r.Module.HasValue).Select(r=>r.Module.Value).Distinct()){
                string name=Key(m,ship),which="модуль «"+Blueprint.Code(m)+"»: ";
                if(name==null || !keys.Keyboard.Modules.Contains(name))return which+(name==null?m==Module.Weapon?"в паспорте у главного оружия нет module и slot":"в паспорте не указан ускоритель":"в привязках telemetry нет клавиши для "+name);
                string mine=BlueprintSight.Slot(ship,m);
                if(mine==null)return which+"в паспорте не указано место";
                var slots=keys.Keyboard.SlotsOf(name);
                if(!slots.Contains(mine))return which+"в паспорте место "+mine+", в привязках telemetry "+String.Join(", ",slots);
            }
            return null;
        }
        static string Key(Module m,ShipPassport ship){
            if(m==Module.Weapon)return ship.Trigger==null?null:ship.Trigger.Module;
            return m==Module.Web?"web":m==Module.Scrambler?"scrambler":ship.Module==ShipPassport.Propulsion.Mwd?"mwd":
                ship.Module==ShipPassport.Propulsion.Afterburner?"afterburner":null;
        }
        // What stands in a slot instead of the module the passport has there. Null
        // when nothing contradicts, a slot that cannot be read contradicts nothing.
        string Foreign(Bitmap hud){
            foreach(Module m in Enum.GetValues(typeof(Module))){
                string slot=BlueprintSight.Slot(ship,m),mine=Key(m,ship),
                    seen=slot==null || mine==null?null:HugeHud.ModuleIn(hud,HugePanelReader.ShipArea,slot,icons);
                if(seen!=null && seen!=mine)return "в "+slot+" стоит "+seen+", а в паспорте"+(ship.Name==null?"":" «"+ship.Name+"»")+" там "+mine;
            }
            return null;
        }
        readonly ModuleIcon[] icons=HudProfile.Load().Icons;
        OwnShip vessel;

        internal BlueprintFlight(Blueprint b,ShipPassport passport,Device guard,InputAuthority authority,Func<PilotChannel> open,
            ChaseWriter writer,Action<string> tell,Action<bool> beep){
            plan=b;ship=passport;eyes=guard;owner=authority;grant=open;files=writer;say=tell;sound=beep;
            table=b.Table();danger=Danger(b);
            Blank();
            Report=new ShowReport(b,passport);
            Lay();
        }
        // Eyes that have seen nothing yet.
        void Blank(){
            sight=new BlueprintSight(plan,ship,long.MaxValue,true){NoOrderYet=true,AnySetting=Piloted};
            cards=new CardTracker();
            vessel=new OwnShip(ship,icons);
        }

        // Any thread. After this no gesture can begin, and one that has begun is
        // cut short and released by the owner of the input.
        internal void Halt(string why){
            bool first;
            lock(gate){
                // These two end the program, also when something else came first.
                if(why=="ctrl_c" || why=="panic" || why=="pilot_stop" || why=="pilot_exit")quit=quit??why;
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
            Report.Beside=Piloted;sight.AnySetting=Piloted;
            string told=null,end;
            var window=eyes as EveWindow;
            if(window!=null)window.Enter();
            var guard=new Thread(Watch){IsBackground=true,Name="show guard"};
            try{
                while(true){
                    end=Paused!=null?Rest():Settle(Piloted?clock.ElapsedMilliseconds+patienceMs:patienceMs);
                    if(end!=null){Spared=arrivals!=null;break;}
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
                    if(Pauses(end)){
                        // The duty itself waits for the hand, and the pilot has the ship meanwhile.
                        if(arrivals!=null){Spared=true;break;}
                        Break(end);continue;
                    }
                    if(arrivals!=null)break;
                    // Any other end of an ambush that has begun is final, it must not lie
                    // in wait again behind the back of the operator.
                    if(Quit!=null || Gestures>0 || ambush!=null && Report.Began || !Early(end) || owner.Mode!=ControlMode.Paused)break;
                    // Nothing was sent yet: the operator only moved the mouse, or
                    // the picture is not what it was. Begin anew, any time.
                    if(Report.Began)sound(false);
                    Report.Forget();
                    channel=null;rest=null;order=null;ordering=null;stays=0;orderFor=null;again=false;firstAt=-1;state=new RuleTable.State();Lay();
                    lock(gate){halt=null;bound=false;halted.Reset();}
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
        bool Early(string end){
            return end=="operator_mouse" || end=="operator_button" || end=="operator_key" || end=="focus_lost" || end==Obstructed || end=="control_lost" ||
                !Piloted && (end=="target_lost" || end=="target_changed" || end=="target_unclear" || end=="more_enemies" || end=="shield_low" || end=="capture_failed");
        }

        // Before anything is taken: EVE in front, no button, a mouse at rest.
        string Settle(long patienceMs,int stillMs=StillMs){
            Point? last=null;
            long still=0;
            string told=null;
            while(true){
                if(Why!=null)return Why;
                // The emergency chord may be too short for this loop. The owner has seen it.
                if(Paused!=null && owner.Mode==ControlMode.Locked)return "control_lost";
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
                if(wait!=null && wait!=told && Paused==null)say("Жду: "+ShowWords.Wait(wait)+".");
                told=wait;Awaited=wait??"still";
                if(Rested!=null && at.HasValue){
                    string hand=Rested(at.Value);
                    if(hand==null){rest=new Place{X=at.Value.X,Y=at.Value.Y};return null;}
                    if(hand!="still")return hand;
                }
                else if(at.HasValue && now-still>=stillMs){rest=new Place{X=at.Value.X,Y=at.Value.Y};return null;}
                halted.WaitOne(50);
            }
        }
        // CheckOperatorStop names the emergency chord and a plain Esc apart.
        bool Chord(OperationCanceledException e){return eyes.PanicChord && e.Message=="escape";}
        static Point Spot(Map c){return new Point((int)c["x"],(int)c["y"]);}
        internal static bool Far(Point a,Point b){return Math.Abs(a.X-b.X)>JitterPx || Math.Abs(a.Y-b.Y)>JitterPx;}
        bool Pressed(Map c){return Pressed(eyes,c);}
        internal static bool Pressed(Device eyes,Map c){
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
                        if(Piloted)first=Interlocked.Read(ref beganAt);
                        if(why==null && first>=0 && at-first>=LimitMs)why="time_over";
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
            catch(InvalidOperationException e){
                front=front??eyes.Front;
                // Another size or another client is more than another window in front.
                if(!(e is FocusUnavailable))lock(gate)bound=true;
                return "focus_lost";
            }
        }

        // The frames of one grant, until something ends it.
        string Fly(int patienceMs,ref string told){
            int ready=0,crowd=0,low=0,faint=0,range=0,gone=0,failed=0,foreign=0;
            long shieldAt=clock.ElapsedMilliseconds;
            while(true){
                string end=Ended();
                if(end!=null)return end;
                long at=clock.ElapsedMilliseconds;
                if(!Piloted && !Report.Began && at>patienceMs)return "waited_too_long";
                Volatile.Write(ref workAt,at);
                if(Serve!=null && order==null){
                    Serve(channel);
                    end=Ended();
                    if(end!=null)return end;
                    Volatile.Write(ref workAt,clock.ElapsedMilliseconds);
                }
                // A click on a card leaves the mouse there, its tooltip hides the next one.
                if((order==null || order.AwaitingFeedback) && Clear()){
                    end=Ended();
                    if(end!=null)return end;
                    at=clock.ElapsedMilliseconds;
                    Volatile.Write(ref workAt,at);
                }
                if(Leave()){
                    end=Vacant=="more_enemies"?Vacant:"nobody_left";
                    Halt(end);
                    return end;
                }
                if(Lurk(at))continue;
                using(var shot=new Shot()){
                    if(!Capture(shot)){
                        end=Ended()??(!Piloted || ++failed>=Failures?"capture_failed":null);
                        if(end!=null)return end;
                        halted.WaitOne(PeriodMs);
                        continue;
                    }
                    failed=0;
                    // A blueprint of another ship. The modules do not change in flight, so
                    // this is settled before the first gesture. Any press after that
                    // looks for the picture of its own module anyway.
                    string other=Gestures==0?Foreign(shot.Ship):null;
                    foreign=other==null?0:foreign+1;
                    if(foreign>=Twice){Alarm=other;Halt("other_ship");return "other_ship";}
                    var seen=shot.Read.Seen;
                    var look=BlueprintEyes.Read(shot.Read,shot.Ship,ship);
                    bool unseen=false;
                    if(Piloted){
                        unseen=!vessel.Look(shot.Ship);
                        // Its full shield is not that of the ship.
                        if(vessel.Gone){look.Capsule=true;look.ShieldPct=look.CapacitorPct=null;look.ShieldIssue=look.CapacitorIssue="capsule";}
                    }
                    Settle(look,shot.At);
                    if(ambush!=null){
                        // More pilots may come any moment, being alone proves nothing.
                        foreach(var c in seen.Cards??new TargetCard[0])c.Sole=false;
                        look.Seen=Ambushed(shot,look);
                    }
                    var view=sight.Observe(look);
                    var active=seen.Cards==null || view.DistanceFrom!="overview"?null:seen.Cards.FirstOrDefault(c=>c.Active==true);
                    // The row is known to be this card's.
                    if(active!=null && !active.Distance.HasValue){
                        active.Distance=(int?)view[Blueprint.Distance];active.Lent=active.Distance.HasValue;
                    }
                    cards.Observe(seen.Cards,shot.At,Known);
                    shot.AgeMs=clock.ElapsedMilliseconds-shot.At;
                    if(seen.Rows!=null)crowd=seen.Rows.Length>plan.MaxEnemies?crowd+1:0;
                    // Below the reader's floor the blueprint cannot count any more.
                    bool floor=view.AtMost.Contains(Blueprint.Shield.Name);
                    if(view[Blueprint.Shield].HasValue)low=Yields && (floor || danger.Any(r=>r.When.All(c=>c.Holds(view.Readings.Read(c.Signal)))))?low+1:0;
                    if(view[Blueprint.Shield].HasValue || !Yields)shieldAt=shot.At;
                    if(view[Blueprint.Shield].HasValue)faint=floor?faint+1:0;
                    var moment=new Moment{View=view,At=shot.At,Utc=shot.Utc,Passport=sight.Passport,ClientM=sight.SettingM};
                    if(faint>=Twice && !Yields)Faint(moment);
                    // The client orbits where it is told to in its own settings.
                    range=view.Readings.Blocked!=null?range+1:0;
                    // Blind to the shield the hands pause, they do not give up.
                    string wait=foreign>0?"other_ship":crowd>0?"more_enemies":low>0?"shield_low":shot.At-shieldAt>BlindMs?"shield_unread":view.Readings.Stop??(unseen?"ship_unseen":view.Readings.NoHands);
                    // An ambush waits until the others are gone. A fight does not.
                    bool many=crowd>=Twice && !(ambush!=null && ambush.Now!=Ambush.Phase.Held);
                    if(ambush!=null){
                        calm=foreign>0?"other_ship":low>0?"shield_low":shot.At-shieldAt>BlindMs?"shield_unread":view.Readings.Stop??(unseen?"ship_unseen":null);
                        if(wait=="no_target" || wait=="active_card_unread")wait=ambush.Waits??wait;
                    }
                    gone=view.Readings.Stop!=null?gone+1:0;
                    if(low>=Twice && Alarm==null)Alarm=danger.Where(r=>r.When.All(c=>c.Holds(view.Readings.Read(c.Signal)))).Select(r=>r.Text).FirstOrDefault()??"щит так низко, что не читается";
                    moment.Wait=wait;
                    Latest=moment;
                    RememberActive(moment);
                    if(Paused!=null){
                        Resume();
                        // The sound took longer than a picture stays fresh.
                        continue;
                    }
                    // Of a group the client makes the next locked one active itself.
                    bool next=Piloted?view.Assigned!=null:plan.Group && (view.Assigned=="after_loss" || view.Assigned=="again");
                    if(Report.Began){
                        if(Piloted)end=gone>=Twice?view.Readings.Stop:many?"more_enemies":low>=Twice?"shield_low":null;
                        else end=view.Readings.Stop??(crowd>=Twice?"more_enemies":low>=Twice?"shield_low":range>=Twice?"wrong_setting":view.Lost!=null?"target_lost":
                            view.Assigned!=null && !next?plan.Group && view.Assigned=="unclear"?"target_unclear":"target_changed":null);
                        if(end!=null){
                            Halt(end);
                            Note(shot,view,null);
                            return end;
                        }
                        if(next){
                            string news=BlueprintWords.Capital(BlueprintWords.Why(view.Assigned=="after_loss"?"next_locked":view.Assigned))+". ";
                            if(Piloted){
                                news="Цель "+view.Readings.Subject+". "+news;
                                files.Line(new {type="target",utc=ChaseWriter.Stamp(DateTime.UtcNow),target=view.Readings.Subject,by=view.Assigned});
                            }
                            say(news);
                            Report.Next(clock.ElapsedMilliseconds,view,news);
                        }
                        else if(view.Lost!=null){
                            if(ambush==null)say("Захваченной цели больше нет, жду следующую.");
                            files.Line(new {type="target",utc=ChaseWriter.Stamp(DateTime.UtcNow),target=(int?)null,by="lost"});
                        }
                        // Meant for the last target, and nothing was sent yet.
                        if(order!=null && order.Gestures==0 && (next || view.Lost!=null || view.Issue=="target_unproven")){order.Revoke("target_gone");Drop();}
                    }else if(Piloted){
                        // Whatever is missing now is waited for in the flight itself.
                        Report.Begin(clock.ElapsedMilliseconds,view);
                        Interlocked.CompareExchange(ref beganAt,clock.ElapsedMilliseconds,-1);
                        say(ambush!=null?AmbushWords.Tell(plan,AttackProfile.Current)+".":"Рефлекс ведёт корабль."+(view.Assigned!=null?" Цель "+view.Readings.Subject+".":""));
                        if(view.Assigned!=null)files.Line(new {type="target",utc=ChaseWriter.Stamp(DateTime.UtcNow),target=view.Readings.Subject,by=view.Assigned});
                        Note(shot,view,null);
                        sound(true);
                        continue;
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
                    // An order that only looks for its picture yet holds nobody back,
                    // it may look for seconds (#176).
                    view.Readings.NoHands=wait??(order!=null && order.Gestures>0?"gesture_running":null);
                    Hold(view.Readings);
                    var made=table.Step(view.Readings,state);
                    state=made.Next;
                    foreach(var o in made.Outcomes)Report.Outcome(o);
                    if(view[Blueprint.Ordered]==1)orderSeen=true;
                    orderWhy=Unordered(made,view,wait);
                    if(made.Rule!=null)Do((Rule)made.Rule,shot,view);
                    // The ship may be gone. One picture is enough to press nothing more.
                    if(order!=null && view.Readings.Stop!=null){order.Revoke(view.Readings.Stop);Drop();}
                    // After a key this picture is too old for the order, the next one is not.
                    if(order!=null && !unseen && (made.Rule==null || ((Rule)made.Rule).Module==null))Steer(shot,view);
                    if(ambush!=null){
                        if(made.Rule==null){Pick(shot);Again(shot);}
                        Told();
                    }
                    Note(shot,view,made);
                }
                halted.WaitOne((int)Math.Max(0,PeriodMs-(clock.ElapsedMilliseconds-at)));
            }
        }
        // Once in a run. Whether to go on is the pilot's question, the reflex does.
        bool faintTold;
        void Faint(Moment moment){
            if(faintTold)return;
            faintTold=true;
            string text="Щит "+BlueprintWords.Number(Blueprint.Shield,Blueprint.Shield.Floor)+" или меньше, точнее не читается. В чертеже нет правила отдать корабль, рефлекс продолжает.";
            say(Stamp()+"  "+text);
            Report.Step(clock.ElapsedMilliseconds,text);
            files.Line(new {type="shield",utc=ChaseWriter.Stamp(DateTime.UtcNow),atMost=Blueprint.Shield.Floor});
            if(Wake!=null)Wake(text+" Забрать корабль — op=stop."+moment.Brief(BlueprintName,Now));
        }
        internal const string Obstructed="point_obstructed";
        // The owner of the input may notice the end before the guard does.
        string Ended(){
            if(Why!=null)return Why;
            var c=channel;
            if(c.Current)return null;
            // Another window over the point of a click. Nothing is left half done, so it is
            // a pause for the pilot as under a click of its own (#173).
            return !c.LostControl?"control_lost":c.FocusPaused && c.ControlLossReason==Obstructed?Obstructed:ShowWords.Lost(c.ControlLossReason);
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
#if BLUEPRINT_TESTS
        // A machine that reads slower, and the moment before the click of an order.
        internal static int ReadingMs {get;set;}
        internal static Action Clicking {get;set;}
#endif
        // The picture that is judged is the very one the gesture refers to.
        bool Capture(Shot s,bool read=true){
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
            if(read)s.Read=ChaseSight.Read(s.Cards,s.Panel,s.Ship,s.At);
#if BLUEPRINT_TESTS
            if(read)Thread.Sleep(ReadingMs);
            if(read && Judged!=null)Judged(s.Read.Seen);
#endif
            return true;
        }
        // For a call of the pilot. The frame it saw is older than ours by now.
        internal int Fresh(){using(var s=new Shot())return Capture(s,false)?s.Frame:0;}
        // Its click moves the mouse, and that is not the operator's hand.
        internal void Clicked(Action gesture,Point at){Hands(gesture,at);}
        static Map Reply(object raw){
            return Json.Parse((string)Json.Parse(Json.Encode(raw)).AsMap().Items("content",64)[0].AsMap()["text"]).AsMap();
        }

        void Do(Rule rule,Shot shot,View view){
            if(rule.Act==Act.Alert){
                say(Stamp()+"  "+BlueprintWords.Action(rule,plan,ship));
                Report.Act(rule,clock.ElapsedMilliseconds,view,"сказано");
                files.Line(new {type="alert",utc=ChaseWriter.Stamp(DateTime.UtcNow),rule=rule.Id,target=view.Readings.Subject,text=rule.Text});
            }
            else if(rule.Act!=Act.OrderManeuver)Press(rule,shot,view);
            else{
                var card=cards.Tracks.FirstOrDefault(t=>t.Card.Active==true);
                if(card==null){Undone(rule);return;}
                ordering=rule;orderView=view;orderMade=false;orderNo.Clear();
                order=new CardManeuver(channel,"show-"+ ++requests,card.Ref,plan.Maneuver==Blueprint.Order.Orbit?"W":"E",
                    ()=>clock.ElapsedMilliseconds,()=>Why==null,null,
                    // The caption of the last target may still stand there.
                    sight.ByClick(view) && shot.Read.Panel.Mode==(plan.Maneuver==Blueprint.Order.Orbit?"W":"E"),view.OrderAssumed,true,
                    rest==null?(Point?)null:new Point(rest.X,rest.Y));
                if(ambush!=null)order.Follows=(full,c)=>ambush.Same(c,()=>Seated(full),clock.ElapsedMilliseconds);
                orderFor=view.Readings.Subject;again=order.Again;
            }
        }
        // Nothing went down, so the rule need not wait for its pause.
        void Undone(Rule rule){state=table.Unmade(state,rule,clock.ElapsedMilliseconds);}
        // The click of the order. The cards and the mouse on one picture of its own,
        // see CardManeuver: a full one is too old by the time it is read.
        bool Click(){
#if BLUEPRINT_TESTS
            if(Clicking!=null)Clicking();
#endif
            using(var s=new Shot()){
                if(!Capture(s,false))return false;
                var now=HugePanelReader.ReadCardArea(s.Cards);
                // The ship may be gone since the last full picture.
                string no=Piloted && !vessel.Look(s.Ship)?"ship_unseen":ambush==null?null:ambush.Holds(now,()=>Table(s.Panel),s.At);
                if(no!=null){order.Reacquire(no);Vain(no);return false;}
                var at=Spot(s.Cursor);
                bool sent=Hands(()=>order.Click(s.Frame,s.At,now,cards,at,ambush!=null,s.Panel),(now??new TargetCard[0]).Select(c=>c.Portrait).ToArray());
                // The gesture takes a while. Counted from the picture before this one,
                // the next would come too late to know the card again.
                cards.Observe(now,s.At,Known);
                if(order.Gestures==0 && order.Detail!=null)Vain(order.Detail);
                files.Line(new {type="order_click",n=Keep(s),utc=ChaseWriter.Stamp(s.Utc),sent,status=order.Status,detail=order.Detail,ms=clock.ElapsedMilliseconds-s.At});
                return sent;
            }
        }
        bool Known(TargetCard c){return ambush!=null && ambush.Owns(c);}
        void Vain(string why){why=ShowWords.End(why);if(!orderNo.Contains(why))orderNo.Add(why);}
        // Drives the one card gesture: look, look again and click, wait for the caption.
        void Steer(Shot shot,View view){
            bool waiting=order.AwaitingFeedback;
            var huge=shot.Read.Panel;
            // The gesture knows one range only. The blueprint names another one,
            // and the reader has seen that this is what the caption shows.
            if(huge.RangeM.HasValue && (Piloted || plan.Inside(huge.RangeM.Value)) && huge.Issue=="hud_wrong_range")huge.Issue=null;
            Point? at=shot.Cursor.Get("x") is int && shot.Cursor.Get("y") is int?Spot(shot.Cursor):(Point?)null;
            order.Observe(shot.Frame,shot.At,huge,cards,at);
            bool sent=order.Ready && Click();
            orderMade|=sent;
            if(!waiting && order.Gestures>0){
                if(sent)Gestures++;
                // Refused before the click, so the client has no order from us.
                if(sent && order.Status!="not_sent"){ordered=true;orderSeen=false;sight.NoOrderYet=false;}
                else orderTry=order.Detail;
                say(Stamp()+"  "+BlueprintWords.Action(ordering,plan,ship)+(order.AwaitingFeedback?"":" · прервано: "+order.Detail));
                Report.Act(ordering,Interlocked.Read(ref lastAt),view,(order.AwaitingFeedback?"отправлено":"прервано: "+order.Detail)+(orderNo.Count==0?"":", не с первого раза: "+String.Join(", ",orderNo)));
                // The caption was another one before, so the next one is ours.
                if(sight.ByClick(view) && order.AwaitingFeedback && !again && orderFor==view.Readings.Subject)sight.Given();
            }
            // The table looks for the order itself, no need to wait for more.
            else if(waiting && view[Blueprint.Ordered]==1){
                // The name of his ship may be hidden on the next picture.
                if(view.ShipNames && orderFor==view.Readings.Subject)sight.Given();
                order.Revoke("order_seen");
            }
            if(Operator(order.Detail))Halt("operator_mouse");
            if(!order.Done)return;
            // The caption did not change, see Agreed.
            if(again && order.Agreed && orderFor==view.Readings.Subject)sight.Given();
            Drop();
        }
        void Drop(){
            if(order.Gestures==0)orderTry=order.Detail??order.Status;
            // Whoever was locked is gone, or the order stands: no attempt that failed.
            if(!orderMade && order.Detail!="target_gone" && order.Status!="already_in_mode" && Why==null){
                Undone(ordering);
                Report.Act(ordering,clock.ElapsedMilliseconds,orderView,"не отдан: "+ShowWords.End(order.Detail??order.Status));
            }
            files.Line(new {type="maneuver",utc=ChaseWriter.Stamp(DateTime.UtcNow),rule=ordering.Id,target=orderFor,report=order.Report()});
            order=null;ordering=null;orderFor=null;again=false;
        }
        // Whom the running gesture was meant for, and whether it repeats the
        // caption that was there before.
        int? orderFor;
        bool again;
        // What was seen when the rule decided, and whether any key went down for it.
        View orderView;
        bool orderMade;
        // Why it was not clicked on the pictures before.
        readonly List<string> orderNo=new List<string>();
        long lastAt;
        void Press(Rule rule,Shot shot,View view){
            Map reply=null;
            bool sent=false;
            // The mouse stays where it is. Moving it ends the press as well.
            Begun(()=>{
                channel.CombatSource(0,()=>0);
                channel.Swift(Piloted);
                // The key works on whoever is active when it goes down, and proving
                // the module takes a second. In an ambush only one card may be that.
                if(ambush!=null && rule.Act==Act.ModuleOn && rule.Module!=Module.Propulsion)channel.UnderKey(Aimed);
                try{reply=Reply(channel.Call("press_key",new Map{{"sessionId",channel.SessionId},{"sourceFrameId",shot.Frame},
                    {"operationId","show-key-"+ ++requests},{"module",Key(rule.Module.Value,ship)},
                    {"desired",rule.Act==Act.ModuleOn?"active":"inactive"},{"uiReady",true}}));}
                finally{channel.CombatSource(0,null);channel.UnderKey(null);channel.Swift(false);}
            },ref sent);
            if(sent)Gestures++;
            if(sent && Piloted){
                long up=clock.ElapsedMilliseconds;
                pressed[rule.Module.Value]=new OpenPress{Rule=rule,At=up,Watch=new PressWatch(rule.Act==Act.ModuleOn,up)};
            }
            long took=clock.ElapsedMilliseconds-lastAt;
            string status=reply.Get("status") as string,reason=reply.Get("reason") as string;
            if(!sent && status!="already_satisfied")Undone(rule);
            string word=!sent?status=="already_satisfied"?"уже так, не нажимал":"не нажато: "+ShowWords.End(reason??status):
                status=="sent"?"нажато":status=="confirmed"?"нажато, HUD подтвердил":"нажато, HUD пока не подтвердил";
            say(Stamp()+"  "+BlueprintWords.Action(rule,plan,ship)+" · "+word);
            Report.Act(rule,lastAt,view,word+", вместе с проверкой "+ShowWords.Seconds(took));
            files.Line(new {type="press",utc=ChaseWriter.Stamp(DateTime.UtcNow),rule=rule.Id,target=view.Readings.Subject,ms=took,reply});
            if(Operator(reason))Halt("operator_mouse");
        }
        // Each press is settled by the pictures of its own slot and by nothing else.
        void Settle(BlueprintSight.Look look,long at){
            foreach(var m in pressed.Keys.ToArray()){
                var p=pressed[m];
                bool? on;
                if(!look.On.TryGetValue(m,out on))on=null;
                string end=look.Capsule?"ship_lost":p.Watch.Observe(on,at);
                if(end==null)continue;
                pressed.Remove(m);
                channel.Presses.Settle(BlueprintSight.Slot(ship,m));
                files.Line(new {type="press_end",utc=ChaseWriter.Stamp(DateTime.UtcNow),rule=p.Rule.Id,module=Blueprint.Code(m),result=end,afterMs=at-p.At});
                if(end=="no_effect")say(Stamp()+"  "+BlueprintWords.Action(p.Rule,plan,ship)+" · не сработало, на HUD без изменений");
            }
        }
        // The key would undo what the first one has begun.
        void Hold(RuleTable.Readings r){
            if(pressed.Count==0 && order==null)return;
            var no=r.Blocked==null?new Dictionary<string,string>():new Dictionary<string,string>(r.Blocked);
            foreach(var rule in plan.Rules.Where(x=>x.Module.HasValue && pressed.ContainsKey(x.Module.Value)))no[rule.Action]="press_open";
            // One order at a time.
            if(order!=null)no[Blueprint.ManeuverAction]="gesture_running";
            r.Blocked=no;
        }
        // Where the mouse may not rest: under it the client explains things with a
        // tooltip, and that hides the captions, numbers and icons the reader needs.
        // The margin is for a tooltip that begins beside the HUD.
        static readonly Rectangle[] needed={Rectangle.Inflate(HugePanelReader.ShipArea,120,120),HugePanelReader.CardArea,ChaseSight.PanelArea};
        // Takes the mouse to open space, as after a click on a card. It gives no
        // order, so it is no deed and the time of the show does not begin with it.
        bool Clear(){
            var at=rest;
            if(at==null || stays>Twice || !needed.Any(r=>r.Contains(at.X,at.Y)))return false;
            int frame=Fresh();
            if(frame==0 || !Bind())return true;
            var to=CardManeuver.Space;
            Map reply=null;
            Mouse(()=>{
                channel.CombatSource(0,()=>0);
                // A moment for the tooltip to go.
                try{reply=Reply(channel.Call("hover",new Map{{"sessionId",channel.SessionId},{"sourceFrameId",frame},{"x",to.X},{"y",to.Y},{"durationMs",0},{"waitAfterMs",150},
                    {"regions",new object[]{new Map{{"name","Space"},{"x",to.X-8},{"y",to.Y-8},{"width",16},{"height",16}}}}}));}
                finally{channel.CombatSource(0,null);}
            });
            bool left=Equals(reply.Get("inputCompleted"),true);
            string reason=left?null:reply.Get("reason") as string;
            stays=left?0:stays+1;
            files.Line(new {type="cursor",utc=ChaseWriter.Stamp(DateTime.UtcNow),fromX=at.X,fromY=at.Y,left,reason});
            if(Operator(reason))Halt("operator_mouse");
            Unbind(false);
            return true;
        }
        // Causes that mean the operator's hand, whoever noticed it first.
        static bool Operator(string reason){
            return reason=="mouse_button_held" || reason=="modifier_held" || reason=="pointer_moved" || reason=="modifier_lost" ||
                reason=="key_lost" || reason=="button_lost" || reason=="escape_cancelled" || reason=="cursor_outside_client";
        }
        // The mouse belongs to the gesture until it is over. Then it must rest
        // where the gesture left it: on the card, in open space, or untouched.
        bool Hands(Action gesture,params Point[] places){
            bool sent=false;
            Mouse(()=>Begun(gesture,ref sent),places);
            return sent;
        }
        void Mouse(Action gesture,params Point[] places){
            var old=rest;
            var marks=cards.Tracks.Select(t=>t.Card.Portrait).Concat(new[]{CardManeuver.Space,new Point(old.X,old.Y)}).Concat(places).ToArray();
            rest=null;
            try{gesture();}
            finally{
                try{
                    var at=Spot(eyes.ReadCursor());
                    if(marks.Any(m=>!Far(m,at)))rest=new Place{X=at.X,Y=at.Y};
                    else Halt("operator_mouse");
                }catch(InvalidOperationException){front=front??eyes.Front;Halt("focus_lost");}
            }
        }
        // Why the range order was not given on this picture.
        string Unordered(RuleTable.Decision made,View view,string wait){
            int i=Array.FindIndex(plan.Rules,r=>r.Act==Act.OrderManeuver);
            string code=i<0?null:made.Silent[i];
            return i<0?"в чертеже нет правила, которое его отдаёт":order!=null || code==null?"жест уже начат":view[Blueprint.Ordered]==1?"он уже стоит на цели, его дал не рефлекс":
                wait!=null && code==wait?"жду: "+ShowWords.Wait(wait):BlueprintWords.Silent(code,plan.Rules[i]);
        }
        // For the pilot: the range order was not given yet, or nothing on the
        // screen confirms it. Null when there is nothing to say.
        internal string OrderNote(View v){
            string what="Приказ держать дистанцию ("+BlueprintWords.Maneuver(plan.Maneuver,plan.ClientRangeM)+")",blind=v.Order==null?" Подпись приказа на экране не читается.":"";
            if(ordered)return orderSeen?null:what+" отдан, но на экране пока не подтверждён."+blind+" Вслепую не повторяю, проверь по кадру.";
            string tried=orderTry;
            return what+" рефлекс ещё не отдавал: "+(orderWhy??"только начинаю смотреть")+"."+(tried==null?"":" Прошлая попытка не дошла до клика: "+tried+".")+blind;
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
        string Stamp(){return Stamp(Piloted?clock.ElapsedMilliseconds:lastAt);}
        string Stamp(long at){long zero=Piloted?beganAt:firstAt;return zero<0?"+0,0 с":"+"+ShowWords.Seconds(Math.Max(0,at-zero));}

        // After the gesture, so that none waits for the disk.
        void Note(Shot s,View view,RuleTable.Decision made){
            // An ambush may wait for minutes, and most of its pictures are alike.
            int n=Watching && frames%10!=0?++frames:Keep(s);
            files.Line(new {type="frame",n,utc=ChaseWriter.Stamp(s.Utc),atMs=s.At,ageMs=s.AgeMs,view=view.Report(),
                rows=s.Read.Seen.Rows==null?null:s.Read.Seen.Rows.Select(r=>new {distanceM=r.Distance,selected=r.Selected,inCaption=r.InCaption}).ToArray(),
                cards=s.Read.Seen.Cards==null?null:s.Read.Seen.Cards.Select(c=>new {slot=c.Slot,active=c.Active,distanceM=c.Distance,covered=c.Covered}).ToArray(),
                maneuver=order==null?null:order.Report(),
                decision=made==null?null:new {rule=made.Rule==null?null:made.Rule.Id,reason=made.Reason,silent=made.Silent}});
            Report.Frame(s.AgeMs);
        }
        int Keep(Shot s){
            int n=++frames;
            files.Frame(new ChaseFrame{N=n,Utc=s.Utc,At=s.At,Cursor=Json.Encode(s.Cursor),Png=new[]{s.Cards,s.Panel,s.Ship}.Select(b=>{
                using(var m=new MemoryStream()){b.Save(m,ImageFormat.Png);return m.ToArray();}}).ToArray()});
            return n;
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
        // The pilot's calls come from another thread and stand between the deeds.
        internal bool Beside;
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
        internal void Forget(){from=null;lock(deeds)deeds.RemoveAll(d=>!Beside || d.Rule!=null);}
        internal void Pilot(long at,string what){lock(deeds)deeds.Add(new Deed{At=at,Text="Малая: "+what});}
        // A group: somebody is gone, the show goes on with the active card.
        internal void Next(long at,View v,string news){lock(deeds)if(Beside || deeds.Count>0)deeds.Add(new Deed{At=at,Text=news+BlueprintWords.Capital(Facts(v))});}
        // One step of the ambush.
        internal void Step(long at,string what){lock(deeds)deeds.Add(new Deed{At=at,Text=what.TrimEnd('.')});}
        internal void Frame(long age){ages.Add(age);}
        internal void Act(Rule r,long at,View v,string what){
            lock(deeds)deeds.Add(new Deed{Rule=r,At=at,Text=what+". Правило "+r.Id+": "+String.Join("; ",r.When.Select(BlueprintWords.Condition))+". Было: "+Facts(v)});
        }
        internal void Outcome(RuleTable.Outcome o){
            Deed d;
            lock(deeds)d=deeds.LastOrDefault(x=>x.Rule!=null && x.Rule.Id==o.Rule);
            if(d!=null)d.Then=o.Seen?"на экране видно через "+ShowWords.Seconds(o.AfterMs):"за "+ShowWords.Seconds(o.AfterMs)+" на экране не видно";
        }
        internal void End(string why,long at,bool shut){end=why;ended=at;locked=shut;}
        internal string Text(){
            Deed[] deeds;
            lock(this.deeds)deeds=this.deeds.OrderBy(d=>d.At).ToArray();
            var t=new StringBuilder();
            t.AppendLine(Beside?"РЕФЛЕКС И МАЛАЯ · отчёт":"ПОКАЗ РЕФЛЕКСА · отчёт");
            t.AppendLine("Чертёж: "+plan.Ship+", "+BlueprintWords.Maneuver(plan.Maneuver,plan.ClientRangeM)+".");
            if(!Began)t.AppendLine("До управления не дошло, ничего не нажато.");
            else{
                t.AppendLine("Перед началом: "+from+".");
                long zero=deeds.Length==0?0:deeds[0].At;
                foreach(var d in deeds)t.AppendLine("+"+ShowWords.Seconds(d.At-zero)+"  "+(d.Rule==null?"":BlueprintWords.Action(d.Rule,plan,ship)+" · ")+d.Text+(d.Then==null?"":". Потом: "+d.Then)+".");
                t.AppendLine(deeds.Length==0?"Ни одно правило не сработало.":"От первого действия до конца "+ShowWords.Seconds(ended-zero)+".");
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
            {"time_over","время вышло"},{"operator_mouse","ты взял мышь или клавиатуру"},{"operator_button","нажата кнопка мыши"},{"operator_key","нажат Esc или Ctrl+Shift+F12"},
            {"focus_lost","окно EVE больше не впереди или изменилось"},{"point_obstructed","место клика закрыто другим окном, его нужно убрать"},{"panic","аварийная остановка Ctrl+Shift+F12"},{"ctrl_c","остановлено в окне программы"},
            {"pilot_stop","остановлено пилотом"},{"pilot_exit","сервер пилота закрылся"},
            {"target_lost","цели больше нет в захвате"},{"target_changed","активна другая цель"},{"target_unclear","не видно, прежняя ли это цель"},{"more_enemies","врагов в Overview больше, чем разрешает чертёж"},
            {"shield_low","щит ниже порога чертежа или так низко, что не читается"},{"capsule","корабль потерян"},{"control_lost","управление отозвано"},{"capture_failed","кадр не получен"},
            {"input_uncertain","не удалось подтвердить, что ввод отпущен"},{"waited_too_long","условий для начала не дождался"},{"program_error","ошибка программы"},
            {"input_host_busy","ввод занят другой программой EveOS. Закрой окно DirectPilot или Flight и запусти показ снова"},
            {"wrong_setting","в игре другая дистанция орбиты, не та, что в чертеже. Поставь её правой кнопкой по кнопке орбиты и запусти снова"},
            {"nobody_left","захватывать больше некого"},{"input_host_locked","ввод закрыт на замок после прошлой остановки"},
            {"other_card_active","активна не его карточка"},{"other_card_distance","дистанция на карточке не сходится с его строкой"},{"other_card_name","дистанции на карточке нет, а имя другое или не читается"},
            {"not_alone","дистанции на карточке нет, а в Overview не ровно один враг"},{"overview_unread","дистанции на карточке нет, а Overview не читается"},{"cards_changed","карточки изменились"},
            {"card_covered","карточка закрыта"},{"card_gone","карточки больше нет"},{"late_frame","кадр устарел"},{"mouse_moving","мышь не стоит на месте"},{"mode_unread","подпись приказа не читается"},
            {"active_unknown","не видно, какая карточка активна"},{"distance_unread","дистанция на карточке не читается"},{"expired_frame","кадр устарел"},{"ship_unseen","на HUD не видно ни одного модуля"},
            {"module_state_uncertain","не разобрал состояние модуля"},{"module_profile_unrecognized","не разобрал приборы"},{"module_slot_unbound","не узнал модуль на его месте"},
            {"other_ship","чертёж не от этого корабля, модули стоят другие"},{"module_observation_changed","состояние модуля менялось"},{"module_cycle_ending","цикл модуля ещё заканчивается"},{"module_press_open","клавиша этого модуля уже нажата"}};
        static readonly Dictionary<string,string> waits=new Dictionary<string,string>{
            {"not_active","окно EVE должно быть впереди"},{"mouse_outside","мышь должна быть внутри окна EVE, на пустом космосе слева от Overview"},{"operator_button","отпусти кнопку мыши"},
            {"operator_key","отпусти Esc"},{"still","мышь должна две секунды стоять на месте"},{"geometry","окно EVE должно быть 1920×1008 при масштабе 125 %"},{"no_target","нужна захваченная цель с активной карточкой"},
            {"no_enemy","нужен враг в Overview"},{"more_enemies","врагов в Overview должно быть не больше, чем разрешает чертёж"},{"shield_low","щит должен быть выше порога чертежа"},
            {"shield_unread","щит на HUD не читается, убери мышь и окна с приборов"},{"ship_unseen","на HUD не видно ни одного модуля, мой ли это ещё корабль, неизвестно. Убери окна с приборов"}};
        internal static string End(string code){string s;return code!=null && ends.TryGetValue(code,out s)?s:BlueprintWords.Why(code);}
        internal static string Wait(string code){string s;return waits.TryGetValue(code,out s)?s:End(code);}
    }
}
#endif
