#if REFLEX_PILOT
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;
using Module=EveOS.Blueprint.Module;

namespace EveOS
{
    // For whom the reflex on duty takes the ship (#156): a pilot of an attack
    // colour who was seen to arrive. Looks at what the watcher has read, holds no
    // hands and no clock. Names are pictures, they are compared and never read.
    sealed class DutyRule
    {
        readonly int within,most;
        readonly HashSet<RowColour> prey;
        readonly List<DutyArrival> known=new List<DutyArrival>();
        int crowd;
        long lastAt=-1;
        bool begun;
        readonly HashSet<int> stood=new HashSet<int>();
        internal DutyRule(Blueprint b,AttackProfile profile){within=b.Ambush.WithinM;most=b.MaxEnemies;prey=Ambush.Wants(b,profile);}

        // Why nobody is taken, null with a reason.
        internal string Waits {get;private set;}
        // The one it is about, for the words of the message.
        internal PilotRow About {get;private set;}
        DutyArrival Find(double[] name){
            var best=known.OrderByDescending(k=>HugePanelReader.NameAlike(k.Name,name)).FirstOrDefault();
            return best!=null && HugePanelReader.NameAlike(best.Name,name)>=PilotTracks.SameName?best:null;
        }
        // Every look of the watcher. rows: null when the table of pilots was not read.
        // away: the own ship is in warp. Null when there is nobody to take it for.
        internal string Look(PilotRow[] rows,PilotTracks tracks,long at,bool away){
            About=null;
            // The first look after a flight. Meanwhile nobody was missing.
            foreach(var k in known)if(k.SeenAt<0)k.SeenAt=at;
            if(rows==null){
                // No sign that anybody has left.
                if(lastAt>=0)foreach(var k in known)k.SeenAt+=at-lastAt;
                lastAt=at;crowd=0;
                Waits="table_unread";
                return null;
            }
            lastAt=at;
            // One picture may be misread: a crowd is gone only when two do not show it.
            crowd=rows.Count(r=>r.Enemy)>most?2:Math.Max(0,crowd-1);
            string why=null;
            foreach(var p in tracks.All.Where(p=>p.SeenAt==at && p.Row.Enemy && prey.Contains(p.Row.Colour))
                .OrderBy(p=>p.Flight==PilotTracks.Flight.Inbound).ThenBy(p=>p.Row.Contact.Distance??int.MaxValue)){
                var k=Find(p.Row.Name);
                if(p.Flight==PilotTracks.Flight.Leaving){if(k!=null)known.Remove(k);continue;}
                bool inbound=p.Flight==PilotTracks.Flight.Inbound;
                if(k!=null && inbound && !k.Inbound){known.Remove(k);k=null;}
                if(k==null){
                    if(!inbound && p.Flight!=PilotTracks.Flight.Landed)continue;
                    // The watcher saw him land before the duty was set: he stands there,
                    // until he comes in warp once more.
                    if(inbound)stood.Remove(p.Ref);
                    else if(!begun)stood.Add(p.Ref);
                    if(stood.Contains(p.Ref))continue;
                    known.Add(k=new DutyArrival());
                }
                k.Name=p.Row.Name;k.SeenAt=at;k.Inbound=inbound;
                int? m=p.Row.Contact.Distance;
                if(!inbound && k.Inside && m>within*1.1)k.Inside=false;
                else if(!inbound && !k.Inside && m<=within){
                    k.Inside=true;
                    // Taken in warp and never looked at since: still the same arrival.
                    if(k.Spent && k.Outside)k.Spent=false;
                }
                if(!inbound && m>within)k.Outside=true;
                if(why!=null || k.Spent || !inbound && !k.Inside)continue;
                why=inbound?"inbound":p.Flight==PilotTracks.Flight.Landed && !k.Outside?"landed":"came_near";
                About=p.Row;
            }
            begun=true;
            known.RemoveAll(k=>at-k.SeenAt>PilotTracks.GoneMs);
            Waits=away?"own_warp":crowd>0?"more_enemies":why==null?"nobody":null;
            return Waits==null?why:null;
        }
        // The ship is taken for everybody who has arrived so far.
        internal double[][] Take(){
            foreach(var k in known)k.Spent=true;
            return known.Select(k=>k.Name).ToArray();
        }
        // The ship is back. some: who arrived, as the flight saw them last. again: it
        // ended before anybody was tried, so whoever is still there counts anew.
        internal void Back(IEnumerable<DutyArrival> some,bool again){
            lastAt=-1;crowd=0;
            if(again)foreach(var k in known)k.Spent=false;
            foreach(var a in some){
                var k=Find(a.Name);
                if(k!=null)known.Remove(k);
                a.Outside=!a.Inside;a.Spent|=!again;
                known.Add(a);
            }
            foreach(var k in known){k.SeenAt=-1;k.Inbound=false;}
        }
    }

    // The standing ambush (#156). The pilot has set it with one command and works
    // on as usual. It looks through the watcher of the screen (#133), holds no
    // input, and hands the ship to the usual flight by the blueprint when somebody
    // arrives. Then it goes on duty again. Only the loss of the ship, the pilot, a
    // panic stop or the blueprint itself end it.
    sealed class BlueprintDuty
    {
        // The operator's mouse has to be at rest for so long, as after a pause.
        internal const int RestMs=BlueprintFlight.RestMs;
        const int SampleMs=50,Twice=2;
        // A tab that cannot be read for so long is told once.
        const int BlindMs=10000;
        internal readonly string Id=Guid.NewGuid().ToString("N").Substring(0,12),Name;
        internal readonly int Seconds;
        internal readonly Blueprint Plan;
        internal readonly ShipPassport Ship;
        internal readonly object Receipt;
        readonly Map request;
        readonly DutyRule rule;
        readonly OwnShip vessel;
        readonly Func<Device> open;
        readonly Func<int> moves;
        readonly Func<string> lost;
        readonly Func<BlueprintDuty,string,bool> take;
        readonly Action<string> tell;
        readonly System.Diagnostics.Stopwatch clock=System.Diagnostics.Stopwatch.StartNew();
        readonly ManualResetEvent stop=new ManualResetEvent(false);
        readonly object sync=new object();
        Thread hand;
        string off,wait="still",hold="still";
        bool longer;
        // Since when nobody but EveOS has moved the mouse, and where it rests.
        long handAt,readAt=-1;
        Point? place;
        // The last moves were our own, the place after them is not known yet.
        bool own=true,flying,blind,blindTold;
        int gone,taken,dead;
        object last;

        // device: a view of its own for the thread that watches the mouse. gestures:
        // odd while EveOS itself may move it. control: why the pilot has no input now.
        // go: takes the ship, false when somebody else was first.
        internal BlueprintDuty(Map args,int seconds,Blueprint b,ShipPassport ship,Func<Device> device,Func<int> gestures,Func<string> control,
            Func<BlueprintDuty,string,bool> go,Action<string> say){
            request=new Map(args);Name=args.Str("blueprint");Seconds=seconds;Plan=b;Ship=ship;open=device;moves=gestures;lost=control;take=go;tell=say;
            rule=new DutyRule(b,AttackProfile.Current);
            vessel=new OwnShip(ship,HudProfile.Load().Icons);
            Receipt=Session.Report(new {state="accepted",duty=Id,requestId=args.Str("requestId"),blueprint=Name,durationSec=seconds,maxEnemies=b.MaxEnemies,
                ambush=AmbushWords.Tell(b,AttackProfile.Current)+".",
                detail="Дежурство поставлено. Рефлекс только смотрит на вкладку Targets, ввод остаётся у тебя. Когда прилетит враг, он возьмёт корабль сам, проведёт бой и вернёт корабль. О взятии и возврате придёт сообщение. "+
                    "Кто уже стоит здесь, повода не даёт. durationSec — срок одного боя, у дежурства срока нет. Снять: op=stop, он снимает и бой, и дежурство."},false);
        }
        internal Map Request(){return new Map(request);}
        internal bool Same(Map args){return request.Count==args.Count && request.All(x=>Equals(x.Value,args.Get(x.Key)));}
        internal string Ended {get{lock(sync)return off;}}
        internal bool On {get{return Ended==null;}}
        internal long Now {get{return clock.ElapsedMilliseconds;}}
        internal OwnShip Vessel {get{return vessel.Copy();}}

        // Only after the pilot has the receipt. False when it stands already or is off.
        internal bool Begin(){
            lock(sync){
                if(hand!=null || off!=null)return false;
                handAt=readAt=Now;
                hand=new Thread(Hand){IsBackground=true,Name="Duty hand"};
                hand.Start();
                return true;
            }
        }
        // False when it was off already.
        internal bool Off(string why){
            lock(sync){
                if(off!=null)return false;
                off=why;
            }
            stop.Set();
            WakeLog.Write("duty_off",new Map{{"reason",why}});
            return true;
        }
        internal void Join(){var t=hand;if(t!=null && t!=Thread.CurrentThread)t.Join(1000);}

        // The mouse and the keys of the operator, all the time, so that nobody has to
        // wait for them to rest once an enemy is there.
        void Hand(){
            Device eyes=null;
            try{
                eyes=open();
                var window=eyes as EveWindow;
                if(window!=null)window.Enter();
                try{do Sample(eyes);while(!stop.WaitOne(SampleMs));}
                finally{if(window!=null)window.Leave();}
            }catch(Exception e){
                Console.Error.WriteLine("duty "+e.GetType().Name+" "+e.Message);
                if(Off("program_error"))tell(DutyWords.Over("program_error"));
            }
        }
        void Sample(Device eyes){
            int before=moves();
            string why=null;
            Point? at=null;
            try{
                eyes.CheckOperatorStop();eyes.BeginFrame();eyes.Check();
                var c=eyes.ReadCursor();
                if(!Equals(c["insideClient"],true))why="mouse_outside";
                else if(BlueprintFlight.Pressed(eyes,c))why="operator_button";
                else at=new Point((int)c["x"],(int)c["y"]);
            }catch(OperationCanceledException e){
                why="operator_key";
                if(eyes.PanicChord && e.Message=="escape"){if(Off("panic"))tell(DutyWords.Over("panic"));return;}
            }catch(InvalidOperationException){why="focus_lost";}
            lock(sync){
                // Our own gesture was under way, and its session has watched the hand.
                if(flying || (before&1)!=0 || moves()!=before){own=true;return;}
                if(why==null && !own && place.HasValue && BlueprintFlight.Far(place.Value,at.Value))why="operator_mouse";
                if(at.HasValue){place=at;own=false;}
                if(why==null)return;
                hold=why;handAt=Now;
            }
        }
        // Seen by a call of the pilot that was refused for it and sent nothing (#179).
        internal void Handed(){lock(sync){hold="operator_mouse";handAt=Now;}}
        // Whether the hands may begin with the mouse right there: null, "still" while
        // that is not known yet, else what the operator does.
        internal string Rested(Point at){
            lock(sync){
                if(off!=null)return off;
                if(own)return "still";
                if(Now-handAt<RestMs)return hold=="still" || hold=="mouse_outside"?"operator_mouse":hold;
                if(!place.HasValue || BlueprintFlight.Far(place.Value,at))return "operator_mouse";
                // From here on the guard of the flight watches it.
                flying=own=true;
                return null;
            }
        }
        // Why the ship cannot be taken now, whoever comes.
        string Held(){
            string control=lost();
            if(control!=null)return control;
            lock(sync)return Now-handAt<RestMs?hold:null;
        }
        internal DateTime TakenUtc {get;private set;}
        // Every look of the watcher, on its thread. True when the reflex has the ship.
        internal bool Look(WakeRule.Look o,Bitmap hud,WakeRule seen){
            if(!On || flying || Dead())return false;
            bool here=vessel.Look(hud);
            gone=vessel.Gone?gone+1:0;
            if(gone>=Twice){
                if(Off("capsule"))tell(DutyWords.Over("capsule"));
                return false;
            }
            Read(o.Pilots!=null,o.Lost==HugePanelReader.NoEdge?"edge_unread":"table_unread");
            var s=o.Speed.Unit;
            string why=rule.Look(o.Pilots,seen.Tracks,o.At,seen.Warping || s==WarpSpeed.Scale.Kilometres || s==WarpSpeed.Scale.Au);
            string held=Held()??(here?null:"ship_unseen");
            lock(sync){wait=held??rule.Waits;longer=o.More;}
            if(why==null || held!=null)return false;
            TakenUtc=o.Utc;
            return take(this,why);
        }
        // No picture at all: another window, another size, the pilot elsewhere.
        internal void Shut(string why){if(On && !flying && !Dead()){lock(sync)wait=why;Read(false,why);}}
        // The session of the pilot has lost the control for good, only a restart brings it back.
        bool Dead(){
            dead=lost()=="control_lost"?dead+1:0;
            if(dead<Twice)return false;
            if(Off("control_lost"))tell(DutyWords.Over("control_lost"));
            return true;
        }
        void Read(bool ok,string why){
            long now=Now;
            if(ok){
                if(blind)WakeLog.Write("duty_sees");
                blind=blindTold=false;readAt=now;
                return;
            }
            if(readAt<0)readAt=now;
            if(now-readAt<BlindMs || blindTold)return;
            blind=blindTold=true;
            WakeLog.Write("duty_blind",new Map{{"reason",why}});
            tell("Дежурство не видит пилотов: "+DutyWords.Wait(why)+". Пока так, корабль рефлекс не возьмёт. Увидит снова — продолжит сам.");
        }
        // The run is ready to begin. Names of those who have arrived.
        internal double[][] Take(string why,out PilotRow about){
            taken++;
            about=rule.About;
            WakeLog.Write("duty_take",new Map{{"reason",why},{"distanceM",about==null?null:(object)about.Contact.Distance},{"n",taken}});
            return rule.Take();
        }
        // On the thread of the flight, while the watcher still sleeps. Null end:
        // the ship was never flown. hard: the session needs a restart after it. Returns
        // whether the duty goes on.
        internal bool Back(string end,BlueprintFlight flight,string words,bool hard){
            bool over=hard || !Goes(end);
            if(over)Off(hard && Goes(end)?"control_lost":end);
            var some=flight==null?new DutyArrival[0]:flight.Arrived();
            bool hands=end=="operator_mouse" || end=="operator_button" || end=="operator_key" || end=="focus_lost" || end==BlueprintFlight.Obstructed || end=="control_lost" || end=="waited_too_long";
            rule.Back(some,hands || end=="more_enemies");
            lock(sync){
                flying=false;own=true;gone=0;readAt=Now;
                if(hands){hold=end;handAt=Now;}
                last=new {n=taken,reason=end,detail=words,atSec=Now/1000};
            }
            WakeLog.Write("duty_back",new Map{{"reason",end},{"on",!over}});
            return !over && On;
        }
        // Everything else ends the duty as well. Another program that holds the input
        // would refuse every take, and the duty would say that it watches.
        internal static bool Goes(string end){
            return new[]{"nobody_left","more_enemies","time_over","operator_mouse","operator_button","operator_key","focus_lost",BlueprintFlight.Obstructed,"control_lost","capture_failed","waited_too_long"}.Contains(end);
        }
        internal object Report(bool fighting){
            string control=lost();
            lock(sync){
                bool rests=hold!="still" && Now-handAt<RestMs;
                string state=off!=null?"off":fighting?"flying":control!=null || rests?"paused":blind?"blind":"watching",code=off??(fighting?null:control??wait);
                return new {duty=Id,blueprint=Name,state,code,waitingFor=off!=null || code==null?null:DutyWords.Wait(code),
                    detail=off!=null?DutyWords.Over(off):state!="paused"?null:"Корабль рефлекс сейчас не возьмёт. "+
                        (control=="focus_paused"?DutyWords.Resume:control=="control_lost"?"Нужен перезапуск сессии.":"Дежурство продолжится само."),
                    list=longer?WakeWords.Longer:null,fightLimitSec=Seconds,onSec=Now/1000,taken,last};
            }
        }
    }

    static class DutyWords
    {
        const string Again="Поставить снова: op=duty с новым requestId.";
        internal const string Pause="Ввод на паузе. Верни его через focus_game.",Resume="Ввод на паузе. Верни его через focus_game, без этого дежурство не продолжится.";
        static readonly Dictionary<string,string> waits=new Dictionary<string,string>{
            {"nobody","никто из атакуемых не прилетал. Кто уже стоит здесь, повода не даёт"},{"own_warp","корабль сам в варпе"},{"still","мышь должна 5 с стоять на месте"},
            {"operator_mouse","оператор двигал мышь, нужно 5 с покоя"},{"operator_button","оператор нажимал кнопку мыши, нужно 5 с покоя"},{"operator_key","оператор нажимал Esc, нужно 5 с покоя"},
            {"waited_too_long","условий для начала не дождался, попробую через 5 с"},{"mouse_outside","мышь выходила из окна EVE, нужно 5 с покоя внутри него"},
            {"focus_lost","впереди было не окно EVE, нужно вернуть его и 5 с покоя мыши"},{"point_obstructed","место клика было закрыто другим окном, нужно 5 с покоя"},{"eve_not_in_front","впереди не окно EVE"},{"geometry","окно EVE не 1920×1008 или масштаб не 125 %"},
            {"focus_paused","ввод на паузе после руки оператора или потери окна, верни его через focus_game"},{"control_lost","управление потеряно, нужен перезапуск сессии"},
            {"table_unread","вкладка Targets не читается: открыта другая, закрыт заголовок, поверх стоит окно или корабль в доке"},
            {"other_reflex","закончится combat_reflex, он ведёт корабль"},
            {"another_session","окно Codex показывает другую сессию"}};
        internal static string Wait(string code){string s;return waits.TryGetValue(code,out s)?s:AmbushWords.Wait(code);}
        internal static string Over(string code){
            return "Дежурство снято: "+(code=="control_lost"?"управление потеряно, нужен перезапуск сессии. После него поставь снова: op=duty.":Server.FightEnd(code)+". "+Again);
        }
        static readonly Dictionary<string,string> reasons=new Dictionary<string,string>{{"inbound","летит сюда в варпе"},{"landed","вышел из варпа"},{"came_near","прилетел раньше и подошёл"}};
        // Instead of the message of the watcher about the same pilot.
        internal static string Taken(string why,PilotRow p){
            return "Дежурный рефлекс взял корабль. Вражеский пилот"+(p==null || p.Colour==null?"":" ("+p.Colour.Told+")")+" "+reasons[why]+
                (p!=null && p.Contact.Distance.HasValue?", "+BlueprintWords.Number(Blueprint.Distance,p.Contact.Distance.Value):"")+". Верну корабль сам, забрать раньше — op=stop.";
        }
        static string Unit(Module m,ShipPassport ship){
            return m==Module.Scrambler?"скрамблер":m==Module.Web?"сетка":m==Module.Weapon?"оружие":ship.Module==ShipPassport.Propulsion.Afterburner?"форсаж":ship.Module==ShipPassport.Propulsion.Mwd?"MWD":"ускоритель";
        }
        // Why, the shield and what still runs. off: why the duty is over, null when it
        // goes on. paused: once the pilot has the input back.
        internal static string Back(string end,string detail,BlueprintSight.View v,Blueprint b,ShipPassport ship,string off,bool paused){
            var used=b.Rules.Where(r=>r.Module.HasValue).Select(r=>r.Module.Value).Distinct().ToArray();
            Func<double?,string> named=x=>String.Join(", ",used.Where(m=>v[Blueprint.Active(m)]==x).Select(m=>Unit(m,ship)));
            string text="Дежурный рефлекс вернул корабль: "+(detail??Server.FightEnd(end))+".";
            if(end!="capsule"){
                if(v==null)text+=" Щит и модули не прочитаны.";
                else{
                    string run=named(1),unread=named(null);
                    text+=" На последнем кадре боя щит "+(!v[Blueprint.Shield].HasValue?"не прочитан":(v.AtMost.Contains(Blueprint.Shield.Name)?"не больше ":"")+BlueprintWords.Number(Blueprint.Shield,v[Blueprint.Shield].Value))+
                        ". "+(run!=""?"Ещё работают: "+run+".":unread==""?"Все модули из правил чертежа выключены.":"")+(unread==""?"":" Не прочитаны: "+unread+".");
                }
            }
            return text.Replace(".  ",". ")+" "+(off!=null?Over(off):paused?Resume:"Дежурство продолжается.");
        }
    }

    sealed partial class Server
    {
        volatile BlueprintDuty duty;
        readonly Dictionary<string,BlueprintDuty> duties=new Dictionary<string,BlueprintDuty>();
        // The mouse was seen at rest right before, so this only looks once more.
        const int DutySettleMs=1500;
        // Odd while a gesture of the pilot may move the mouse.
        int moving;
        // Calls that never touch it. The hand of the operator is watched meanwhile.
        static bool Quiet(string name,Map args){
            string action=args.Get("action") as string;
            return name=="screenshot" || name=="get_window" || name=="get_cursor" || name=="get_keyboard" || name=="hacking_vision" ||
                (name=="dscan" || name=="ship_telemetry" || name=="drone") && (action=="status" || action=="sample" || action=="drone_status");
        }
        internal bool OnDuty {get{var d=duty;return d!=null && d.On;}}
        object DutyReport(){var d=duty;return d==null?null:d.Report(Fighting && fight.Duty==d);}
        string DutyLost(){return session.Halted || stopped?"control_lost":session.LostControl?session.FocusPaused?"focus_paused":"control_lost":null;}
        object DutyStart(Map args){
            args.Only("op requestId blueprint durationSec");
            string id=args.Str("requestId");
            BlueprintDuty d;
            if(duties.TryGetValue(id,out d))return d.Same(args)?d.Receipt:FightNo("request_conflict","Этот requestId уже был с другими полями.");
            if(OnDuty)return FightNo("duty_on","Дежурство уже стоит. Другое — сначала op=stop.");
            Blueprint b;ShipPassport ship;int seconds;
            object no=FightGate(args,out b,out ship,out seconds);
            if(no!=null)return no;
            if(b.Ambush==null)return FightNo("no_ambush","Дежурить можно только по чертежу с полем ambush.");
            var w=wake;
            if(w==null || !w.Looks)return FightNo("no_watch","Дежурство смотрит глазами сообщений EveOS, а в этой сессии их нет. Они есть при запуске из Starter без --direct.");
            ChaseSight.Warm();
            var window=session.ScanDevice as EveWindow;
            int pid=window==null?0:window.SelectedPid;
            duty=d=new BlueprintDuty(args,seconds,b,ship,()=>session.MouseSimulation?session.ScanDevice:new EveWindow(pid){PanicChord=true},
                ()=>Volatile.Read(ref moving),()=>DutyLost()??(directJobs.Busy || directFlying?"other_reflex":null),DutyTake,Awaken);
            session.HandSeen=()=>{var on=duty;if(on!=null)on.Handed();};
            duties.Add(id,d);
            return d.Receipt;
        }
        // On the thread of the watcher. From here on every call of the pilot meets the
        // fight, and the flight itself waits until a gesture of theirs is over.
        bool DutyTake(BlueprintDuty d,string why){
            BlueprintRun run;
            string text;
            PilotRow about;
            lock(gate){
                if(!d.On || stopped || session.Halted || session.LostControl || Fighting || directJobs.Busy || directFlying)return false;
                var names=d.Take(why,out about);
                run=new BlueprintRun(d.Request(),d.Seconds,d.Plan,d.Ship,FightWork){Duty=d,Arrivals=names};
                text=DutyWords.Taken(why,about);
                session.Hurry=true;
                fight=run;
            }
            run.Say(text);
            var utc=d.TakenUtc;
            var row=about==null?null:about.Contact;
            Awaken(text+" Наблюдение"+BlueprintFlight.Moment.When(run.Name,utc,(long)(DateTime.UtcNow-utc).TotalMilliseconds)+
                " target=? distanceM="+BlueprintFlight.Moment.Number(row==null?null:row.Distance)+" closingMps="+BlueprintFlight.Moment.Number(row==null?null:-row.Radial));
            run.Begin();
            return true;
        }
        // On the thread of the flight. The ship is the pilot's again after this.
        void DutyBack(BlueprintRun run,BlueprintFlight flight,string end){
            var m=flight==null?null:flight.Latest;
            string detail=end=="nobody_left"?AmbushWords.Vacant(flight.Vacant):end=="shield_low" && flight.Alarm!=null?"сработало правило чертежа, «"+flight.Alarm.TrimEnd('.')+"»":FightEnd(end);
            if(flight!=null && flight.Locking && end!="capsule")detail+=". Захват уже нажат и мог пройти";
            // What FightWork is about to tell the session of the pilot.
            string control=DutyLost();
            bool hard=control=="control_lost" || end=="control_lost" && flight!=null && flight.LossReason!=null;
            bool paused=control=="focus_paused" || flight!=null && !flight.Spared && new[]{"operator_mouse","operator_button","operator_key","focus_lost",BlueprintFlight.Obstructed}.Contains(end);
            run.Duty.Back(end,flight,detail,hard);
            string text=DutyWords.Back(end,detail,m==null?null:m.View,run.Plan,run.Ship,run.Duty.Ended,paused);
            run.Say(text);
            if(end!="pilot_stop" && end!="pilot_exit")Awaken(text+BlueprintFlight.Last(flight,run.Name,end));
        }
        // For a call that came when the ship was gone already, or was cut by that.
        static object DutyTook(){
            return FightNo("reflex_took_the_ship","Дежурный рефлекс взял корабль раньше, чем начался этот вызов. Ничего не нажато. Как идёт бой, смотри в op=status. Потом возьми свежий полный кадр.");
        }
    }
}
#endif
