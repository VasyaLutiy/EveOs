#if REFLEX_PILOT
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;
using Module=EveOS.Blueprint.Module;

namespace EveOS
{
    // One fight that the pilot handed to the reflex (#129). The dispatcher only
    // reads it, stops it and leaves calls for it. All input is on its own thread.
    sealed class BlueprintRun
    {
        internal sealed class Call {internal string Name;internal Map Args;internal object Reply;}
        // The longest a module press keeps the loop away from the pilot's call.
        const int PickMs=9000;
        readonly object sync=new object();
        readonly Stopwatch clock=Stopwatch.StartNew();
        readonly Map request;
        readonly Queue<object> events=new Queue<object>();
        readonly List<object> early=new List<object>();
        readonly Action<BlueprintRun> body;
        internal readonly string Id=Guid.NewGuid().ToString("N").Substring(0,12),Name;
        internal readonly int LimitMs;
        internal readonly Blueprint Plan;
        internal readonly ShipPassport Ship;
        internal readonly object Receipt;
        // Taken by the duty (#156), and for whom.
        internal BlueprintDuty Duty;
        internal double[][] Arrivals;
        int seq;
        Call side;
        Thread thread;
        BlueprintFlight flight;
        ChaseWriter files;
        string stop,end,alert;
        internal volatile bool Done;
        internal long Now {get{return clock.ElapsedMilliseconds;}}

        internal BlueprintRun(Map args,int seconds,Blueprint b,ShipPassport ship,Action<BlueprintRun> work){
            request=new Map(args);Name=args.Str("blueprint");LimitMs=seconds*1000;Plan=b;Ship=ship;body=work;
            Receipt=Session.Report(new {state="accepted",run=Id,requestId=args.Str("requestId"),blueprint=Name,durationSec=seconds,
                maneuver=BlueprintWords.Maneuver(b.Maneuver,b.ClientRangeM),maxEnemies=b.MaxEnemies,
                ambush=b.Ambush==null?null:AmbushWords.Tell(b,AttackProfile.Current)+".",
                detail="Принято. Как идёт, смотри в op=status. Рефлекс начнёт, когда EVE впереди и мышь две секунды неподвижна."},false);
        }
        internal bool Same(Map args){return request.Count==args.Count && request.All(x=>Equals(x.Value,args.Get(x.Key)));}
        // Nothing runs before the pilot has the receipt.
        internal void Begin(){
            lock(sync){
                if(thread!=null || Done)return;
                thread=new Thread(()=>{
                    try{body(this);}
                    catch(Exception e){Console.Error.WriteLine("blueprint "+e.GetType().Name+" "+e.Message);Finish("program_error",null);}
                    finally{lock(sync){Done=true;Monitor.PulseAll(sync);}}
                }){IsBackground=true,Name="Blueprint"};
                thread.Start();
            }
        }
        internal void Attach(BlueprintFlight f,ChaseWriter w){
            lock(sync){
                flight=f;files=w;
                foreach(var line in early)w.Line(line);
                early.Clear();
                if(stop!=null)f.Halt(stop);
            }
        }
        // Never waits for the loop, only until no key can go down any more. The
        // release of a key that is down is left to the owner of the input.
        internal void Stop(string why){
            BlueprintFlight f;
            lock(sync){
                if(Done || end!=null)return;
                if(stop==null || why!="pilot_stop")stop=why;
                if(thread==null){end=why;Done=true;return;}
                f=flight;
            }
            if(f==null)return;
            new Thread(()=>f.Halt(why)){IsBackground=true,Name="Blueprint stop"}.Start();
            for(var t=Stopwatch.StartNew();t.ElapsedMilliseconds<500 && !f.Shut;)Thread.Sleep(2);
        }
        internal void Join(){
            Thread t;
            lock(sync)t=thread;
            if(t!=null && t!=Thread.CurrentThread)t.Join();
        }
        internal void Say(string text){
            lock(sync){
                if(events.Count==128)events.Dequeue();
                events.Enqueue(new {seq=++seq,atMs=Now,text});
            }
        }
        internal void Finish(string why,string alarm){lock(sync){if(end==null){end=why;alert=alarm;}}}
        // For the question what the reflex did while the pilot was thinking.
        internal void Log(string name,string what,long from,long effects,string reason){
            object line=new {type="pilot_call",utc=ChaseWriter.Stamp(DateTime.UtcNow.AddMilliseconds(from-Now)),name,what,ms=Now-from,inputEvents=effects,refused=reason};
            lock(sync){
                if(Done || end!=null)return;
                if(files==null)early.Add(line);else files.Line(line);
                if(flight!=null)flight.Report.Pilot(flight.Now-(Now-from),name+(what==null?"":" "+what)+(reason==null?"":", отказ: "+reason));
            }
        }
        internal object Beside(string name,Map args){
            lock(sync){
                var f=flight;
                if(Done || end!=null || stop!=null)return Server.FightNo("reflex_ended","Бой рефлекса заканчивается. Прочитай op=status и возьми свежий полный кадр.");
                if(f!=null && f.Paused!=null)return Server.FightNo("reflex_paused","Засада на паузе, корабль держит оператор. Причина и что нужно в op=status. Нужен ввод самому, сначала op=stop.");
                if(f==null || !f.Flying)return Server.FightNo("reflex_waiting","Рефлекс ещё не ведёт корабль. Причина в op=status, waitingFor. Нужен ввод самому, сначала op=stop.");
                var call=side=new Call{Name=name,Args=new Map(args)};
                long until=Now+PickMs;
                while(call.Reply==null && !Done){
                    Monitor.Wait(sync,50);
                    if(side==call && (stop!=null || f.Paused!=null || Now>until)){side=null;break;}
                }
                return call.Reply??Server.FightNo("reflex_busy","Вызов не выполнен, ничего не нажато. Смотри op=status.");
            }
        }
        internal Call Take(){lock(sync){var c=side;side=null;return c;}}
        internal void Answer(Call c,object reply){lock(sync){c.Reply=reply;Monitor.PulseAll(sync);}}

        // duty: the standing ambush, when the pilot has set one. on: it goes on.
        internal object Read(int after,object duty=null,bool on=false){
            lock(sync){
                var f=flight;
                string paused=f==null?null:f.Paused;
                var m=f==null || paused!=null?null:f.Latest;
                var v=m==null?null:m.View;
                bool over=Done || end!=null,began=f!=null && f.Report.Began;
                string wait=over || stop!=null?null:!began?f==null?"still":f.Awaited??"still":m==null?"still":m.Wait;
                bool idle=began && wait!=null && !over && v!=null && !v.Readings.Subject.HasValue;
                string why=end??stop;
                if(why!=null)paused=null;
                int oldest=seq-events.Count;
                return Session.Report(new {run=Id,blueprint=Name,
                    state=over?on?"on_duty":"stopped":stop!=null?"stopping":paused!=null?"paused":!began?"waiting_start":idle?"waiting_target":"flying",
                    waitingFor=wait==null?null:paused!=null?f.Awaited=="still"?AmbushWords.Needs:ShowWords.Wait(f.Awaited):idle && Plan.Ambush!=null?AmbushWords.Wait(wait)+". Захватываю сам, жду":idle?"захваченная активная цель. Ничего не нажимаю, захвати следующую или дай stop":ShowWords.Wait(wait),
                    reason=why??paused,detail=why!=null?Server.FightEnd(why):paused!=null?"Засада на паузе: "+AmbushWords.Paused(paused)+". "+AmbushWords.Resting:null,alert,
                    elapsedSec=Now/1000,limitSec=LimitMs/1000,
                    target=v==null?null:v.Readings.Subject,distanceM=v==null?null:v[Blueprint.Distance],
                    order=v==null?null:BlueprintWords.Order(v),orderOnTarget=m==null?"unread":m.OrderOnTarget,
                    orderNote=v==null || !began?null:f.OrderNote(v),
                    modules=m==null?null:m.Modules,
                    capturedUtc=m==null?null:m.CapturedUtc,closingMps=m==null?null:m.Closing,
                    // Keep the legacy shieldPct floor. shieldMaxPct distinguishes it from an exact reading.
                    shieldMaxPct=m==null?null:m.ShieldMax,shieldLeftSec=v==null?null:v[Blueprint.ShieldLeft],
                    ambush=Plan.Ambush==null || f==null || over?null:f.Lurking,attack=Plan.Ambush==null?null:AttackProfile.Current.Report(),
                    shieldPct=v==null?null:v[Blueprint.Shield],enemies=v==null?null:v[Blueprint.Enemies],maxEnemies=Plan.MaxEnemies,
                    ageMs=m==null || over?(long?)null:f.Now-m.At,gestures=f==null?0:f.Gestures,
                    setting=new {blueprintM=Plan.ClientRangeM,clientM=m==null?null:m.ClientM},passport=m==null?null:m.Passport,
                    after,through=seq,lost=Math.Max(0,oldest-after),events=events.Skip(Math.Max(0,after-oldest)).ToArray(),
                    note=over && on?"Дежурство идёт, ввод у тебя. Остальные поля о последнем бое.":over || stop!=null?Server.FightNote:null,duty},false);
            }
        }
    }

    sealed partial class Server
    {
        internal const string FightNote="Рефлекс больше ничего не нажимает. Корабль сохраняет последний приказ, модули остаются как есть. Перед своим вводом возьми свежий полный кадр.";
        // Only the --blueprint flag of the launcher sets it.
        internal bool FightOpen;
        // Beside the program, the tests have their own.
        internal string FightRoot=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..",".local"));
        readonly Dictionary<string,BlueprintRun> fights=new Dictionary<string,BlueprintRun>();
        volatile BlueprintRun fight;
        bool Fighting {get{var r=fight;return r!=null && !r.Done;}}
#if BLUEPRINT_TESTS
        internal Func<InputAuthority> BenchOwner;
        internal Func<InputAuthority,PilotChannel> BenchGrant;
        internal Action<string> BenchWake;
        internal Action BenchChime;
#endif

        internal static object FightNo(string reason,string detail,string[] why=null){
            return Session.Report(new {status="rejected",reason,detail,why,inputEvents=0},true);
        }
        static readonly Dictionary<string,string> fightEnds=new Dictionary<string,string>{
            {"operator_mouse","оператор взял мышь или клавиатуру"},{"operator_button","оператор нажал кнопку мыши"},{"operator_key","оператор нажал Esc"},
            {"pilot_stop","остановлено по твоей команде"},{"input_host_busy","ввод занят другой программой EveOS"},
            {"waited_too_long","EVE не была впереди с неподвижной мышью целую минуту"},{"capsule","корабль потерян"}};
        internal static string FightEnd(string code){string s;return fightEnds.TryGetValue(code,out s)?s:ShowWords.End(code);}

        internal static object FightTool(){
            return new {name="combat_blueprint",
                description="Hands a fight to the combat reflex, which flies by a blueprint: orbit or keep at range on the active locked target, drive, scrambler, web, and in an ambush the weapon when a rule says so. "+
                    "list: blueprints with their ship, limits and rules. Take one for the ship you fly, see keyboardFit.ship. start: requestId, blueprint, durationSec (default 300). Returns at once. One requestId never starts twice, no automatic restart. "+
                    "A low shield ends it only when the blueprint has an alert on the shield. Without one it fights on until the ship is lost, and you are told once. status: state, target, order, orderNote (no range order given yet and why, or not confirmed), modules, distance, shield, enemies, events after a given number. stop: no more reflex input, the ship keeps its last order and modules. "+
                    "It never commands drones. A blueprint without an ambush never locks anybody: without a locked target it waits and presses nothing, and takes the next active card. "+
                    "A blueprint with an ambush watches the tab Targets, which you open first, and locks a pilot of an attack colour by itself as soon as he is out of warp and near enough, then flies on him alone. list and status tell its limits, the colours and why it waits. You get a message when the fight begins and when it is lost. Until it locks somebody, the operator's mouse, Esc or another window only pauses it: status says paused, why and what is needed, and it goes on by itself. Meanwhile the cursor stays off Overview and you lock nobody. "+
                    "duty: the standing ambush. Same fields as start, a blueprint with an ambush, durationSec limits one fight, the duty has no limit. It holds no input, you go on working with everything. When a pilot of an attack colour arrives in warp, or one who has arrived comes near enough, the reflex takes the ship by itself, fights, gives it back and stays on duty. You get a message when it takes the ship and when it gives it back. Whoever stood there already starts nothing, that is your decision: op=start. Keep the tab Targets open, status tells when the duty is blind or paused. stop ends the fight and the duty. It also ends with the loss of the ship and when the blueprint hands the ship over. While it flies you may use screenshot, get_window, ship_telemetry status/sample, drone status/launch/engage/recall, press_key F, Shift+F, Shift+R, and lock_target on an Overview row. For anything else stop first.",
                annotations=new {readOnlyHint=false,destructiveHint=true},
                inputSchema=new {type="object",additionalProperties=false,required=new[]{"op"},properties=new Map{
                    {"op",new {type="string",@enum=new[]{"list","start","duty","status","stop"}}},
                    {"requestId",new {type="string",maxLength=96}},{"blueprint",new {type="string"}},
                    {"durationSec",new {type="integer",minimum=15,maximum=600,@default=300}},
                    {"run",new {type="string"}},{"after",new {type="integer",minimum=0}}}}};
        }

        // On the thread of the reader. Only start looks at the other calls.
        void FightRequest(object id,Map args,long received){
            var trace=log==null?null:log.Begin("combat_blueprint",args,received);
            lock(gate){
                object result=Fight(args);
                try{Reply(id,result,trace);}
                catch{MarkStopped("reply_failed");throw;}
                FightDelivered(result);
            }
        }
        internal void FightDelivered(object result){
            var r=fight;
            if(r!=null && ReferenceEquals(result,r.Receipt) && !stopped)r.Begin();
            var d=duty;
            if(d!=null && ReferenceEquals(result,d.Receipt) && !stopped && d.Begin())Chime();
        }
        // The operator hears that the duty stands (#179). Nobody waits for the sound.
        void Chime(){
#if BLUEPRINT_TESTS
            if(BenchChime!=null)BenchChime();
#endif
            if(!session.MouseSimulation)System.Threading.Tasks.Task.Run(()=>BlueprintFlight.Sound(550));
        }
        internal object Fight(Map args){
            var r=fight;
            try{
                string op=args.Str("op");
                if(op=="list"){args.Only("op");return FightList();}
                if(op=="start")return FightStart(args);
                if(op=="duty")return DutyStart(args);
                if(op!="status" && op!="stop")return FightNo("invalid_op",null);
                args.Only(op=="stop"?"op run":"op run after");
                bool wasOn=OnDuty;
                if(wasOn && op=="stop")duty.Off("pilot_stop");
                if(duty!=null && (r==null || wasOn && r.Done && op=="stop"))
                    return Session.Report(new {state=OnDuty?"on_duty":"stopped",duty=DutyReport()},false);
                if(r==null)return FightNo("no_run","Бой рефлексу ещё не поручали.");
                if(args.ContainsKey("run") && args.Str("run")!=r.Id)return FightNo("wrong_run","Текущий run: "+r.Id);
                long from=r.Now;
                if(op=="stop")r.Stop("pilot_stop");
                int after=args.Num("after",0,int.MaxValue,0);
                r.Log("combat_blueprint",op,from,0,null);
                return r.Read(after,DutyReport(),OnDuty);
            }catch(ArgumentException e){return FightNo(e.Message,null);}
        }

        ShipPassport Passport(string name,out string wrong){
            wrong=null;
            try{return ShipPassport.Parse(File.ReadAllText(Path.Combine(FightRoot,"ships",name+".json")));}
            catch(Exception e){wrong="Паспорт корабля .local\\ships\\"+name+".json не принят: "+e.Message;return null;}
        }
        // Null when the blueprint may fly on this ship, else every reason.
        string[] FightCheck(string name,out Blueprint b,out ShipPassport ship){
            b=null;ship=null;
            if(!Regex.IsMatch(name,@"\A[A-Za-z0-9_\-]+\z"))return new[]{"Имя чертежа берут из list."};
            try{b=Blueprint.Parse(File.ReadAllText(Path.Combine(FightRoot,"blueprints",name+".json")));}
            catch(Blueprint.FormatError e){return new[]{BlueprintWords.Refuse(e.Refusal)};}
            catch(Exception e){return new[]{"Чертёж не прочитан: "+e.Message};}
            // The blueprint names its ship, and that chooses the passport: the current
            // one when it is of this ship, else the file with the name of the ship. A
            // name that is no plain file name has only the current one.
            string wrong,own=null;
            ship=Passport("current",out wrong);
            if(ship==null || !String.Equals(ship.Name,b.Ship,StringComparison.OrdinalIgnoreCase)){
                bool plain=Regex.IsMatch(b.Ship,@"\A[A-Za-z0-9_\-]{1,64}\z");
                if(plain && File.Exists(Path.Combine(FightRoot,"ships",b.Ship+".json")))ship=Passport(b.Ship,out wrong);
                else if(ship==null || ship.Name!=null)own=plain?"Нет паспорта .local\\ships\\"+b.Ship+".json.":"Имя корабля в чертеже не годится для имени файла паспорта.";
            }
            if(ship==null)return new[]{wrong,own}.Where(x=>x!=null).ToArray();
            var no=BlueprintCheck.Refusals(b,ship).Select(BlueprintWords.Refuse).ToList();
            if(own!=null)no.Add(own);
            string trap=Ambush.Refuse(b,AttackProfile.Current);
            if(trap!=null)no.Add(trap);
            if(b.Ambush!=null && !session.Bindings.Combat.Commands.Contains("lock_target"))no.Add("Засада: в правах миссии нет захвата цели.");
            string keys=BlueprintFlight.Keys(b,ship,session.Bindings);
            if(keys!=null)no.Add("Клавиши не сходятся, "+keys+".");
            return no.Count==0?null:no.ToArray();
        }
        object FightList(){
            string folder=Path.Combine(FightRoot,"blueprints");
            var all=new List<object>();
            foreach(string file in Directory.Exists(folder)?Directory.GetFiles(folder,"*.json").OrderBy(x=>x,StringComparer.Ordinal).ToArray():new string[0]){
                string name=Path.GetFileNameWithoutExtension(file);
                Blueprint b;ShipPassport ship;
                var no=FightCheck(name,out b,out ship);
                if(no!=null)all.Add(new {name,ok=false,why=no});
                else all.Add(new {name,ok=true,ship=b.Ship,maneuver=BlueprintWords.Maneuver(b.Maneuver,b.ClientRangeM),maxEnemies=b.MaxEnemies,
                    ambush=b.Ambush==null?null:AmbushWords.Tell(b,AttackProfile.Current)+".",
                    rules=b.Rules.Select(r=>r.Id+": "+String.Join(", ",r.When.Select(BlueprintWords.Condition))+" → "+BlueprintWords.Action(r,b,ship)).ToArray()});
            }
            return Session.Report(new {status="ok",input=FightOpen?"open":"closed",attack=AttackProfile.Current.Report(),blueprints=all},false);
        }
        object FightStart(Map args){
            args.Only("op requestId blueprint durationSec");
            string id=args.Str("requestId");
            BlueprintRun prior;
            if(fights.TryGetValue(id,out prior))return prior.Same(args)?prior.Receipt:FightNo("request_conflict","Этот requestId уже был с другими полями.");
            Blueprint b;ShipPassport ship;int seconds;
            object no=FightGate(args,out b,out ship,out seconds);
            if(no!=null)return no;
            var run=new BlueprintRun(args,seconds,b,ship,FightWork);
            fights.Add(id,run);
            fight=run;
            return run.Receipt;
        }
        // Whether the reflex may fly at all, now and by this blueprint. Null when it may.
        object FightGate(Map args,out Blueprint b,out ShipPassport ship,out int seconds){
            b=null;ship=null;seconds=0;
            string name=args.Str("blueprint");
            if(!FightOpen)return FightNo("input_closed","Бой рефлекса открыт только в сессии, запущенной в EveOS.Starter режимом «Бой с рефлексом».");
            seconds=args.Num("durationSec",15,600,300);
            if(Fighting || directJobs.Busy || cancel!=null)return FightNo("combat_busy","Сначала дождись конца или останови текущее.");
            if(stopped || session.Halted || session.ReleaseFailed)return Denied("stopped");
            if(session.LostControl)return ControlLost("combat_blueprint",args);
            var no=FightCheck(name,out b,out ship);
            if(no!=null)return FightNo("blueprint_refused","Чертёж не подходит, причины в why.",no);
            if(!HugePanelReader.Ready)return FightNo("no_references","Нет локальных эталонов чтения экрана.");
            if(b.Group && !RolePolicy.Current.Reflex("group") || !RolePolicy.Current.Reflex("mwd") && b.Rules.Any(r=>r.Module==Module.Propulsion))
                return FightNo("combat_denied","Права пилота этого не разрешают.");
            var window=session.ScanDevice as EveWindow;
            return !session.MouseSimulation && (window==null || window.SelectedPid<=0)?FightNo("window_required","Сначала focus_game."):null;
        }

        void FightWork(BlueprintRun run){
            var post=run.Duty;
            if(post==null)ChaseSight.Warm();
            // On duty the call that runs is finished first. Only its waiting is cut.
            lock(deviceGate){
                session.Hurry=false;
                // The timers of the pilot skip their turns until this lock is free.
                session.InvalidateScanSource();
                if(directHost!=null)directHost.Dispose();
                string end="program_error";
                BlueprintFlight flight=null;
                try{
                    // The hand of the operator came into that very call.
                    if(post!=null && DutyLost()!=null){end="control_lost";return;}
                    var window=session.ScanDevice as EveWindow;
                    int pid=window==null?0:window.SelectedPid,turn=0;
                    string folder=Path.Combine(FightRoot,"chase","pilot-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+run.Id.Substring(0,4));
                    Func<InputAuthority> open=()=>InputAuthority.Desktop(true);
                    Func<InputAuthority,PilotChannel> grant=o=>{
                        var c=o.GrantFlight("blueprint",run.Id+"-"+ ++turn,pid,session.Bindings,FightTools.Contains);
                        c.ShowOpen=FightOpen;
                        return c;
                    };
#if BLUEPRINT_TESTS
                    if(session.MouseSimulation){open=BenchOwner;grant=BenchGrant;}
#endif
                    using(var files=new ChaseWriter(folder,!session.MouseSimulation)){
                        files.Line(new {type="start",utc=ChaseWriter.Stamp(DateTime.UtcNow),run=run.Id,blueprint=run.Name,limitMs=run.LimitMs,maxEnemies=run.Plan.MaxEnemies});
                        using(var owner=open()){
                            owner.Marker=line=>files.Line(new {type="control",utc=ChaseWriter.Stamp(DateTime.UtcNow),line});
                            Device eyes=session.MouseSimulation?session.ScanDevice:new EveWindow(pid){PanicChord=true};
                            flight=new BlueprintFlight(run.Plan,run.Ship,eyes,owner,()=>{var c=grant(owner);c.Drones(this);c.Presses=session.Presses;return c;},files,
                                run.Say,session.MouseSimulation?(Action<bool>)(on=>{}):post==null?BlueprintFlight.Tones:(Action<bool>)(on=>{System.Threading.Tasks.Task.Run(()=>BlueprintFlight.Tones(on));})){Piloted=true,LimitMs=run.LimitMs};
                            if(post!=null){flight.Arrivals=run.Arrivals;flight.Vessel=post.Vessel;flight.Rested=post.Rested;}
                            flight.Serve=c=>FightServe(run,flight,c);
                            flight.Glance=()=>Table(eyes);
                            flight.BlueprintName=run.Name;
                            flight.Wake=Awaken;
                            run.Attach(flight,files);
                            try{end=flight.Run(post==null?60000:DutySettleMs);}
                            catch(Exception e){
                                owner.Pause();
                                files.Line(new {type="error",error=e.ToString()});
                                flight.Report.End(end,flight.Now,owner.Mode==ControlMode.Locked);
                            }
                        }
                        run.Finish(end,end=="shield_low" || end=="other_ship"?flight.Alarm:null);
                        files.Line(new {type="end",utc=ChaseWriter.Stamp(DateTime.UtcNow),reason=end,alert=end=="shield_low" || end=="other_ship"?flight.Alarm:null,gestures=flight.Gestures});
                        File.WriteAllText(Path.Combine(folder,"report.txt"),flight.Report.Text(),new UTF8Encoding(true));
                    }
                }catch(IOException e){end=e.Message=="input_host_busy"?e.Message:"program_error";Console.Error.WriteLine("blueprint "+e.Message);}
                finally{
                    run.Finish(end,null);
                    if(post!=null)DutyBack(run,flight,end);
                    else if(run.Plan.Ambush!=null && end!="pilot_stop" && end!="pilot_exit")Awaken("Засада закончена: "+FightEnd(end)+". "+FightNote+(end==BlueprintFlight.Obstructed?" "+DutyWords.Pause:"")+BlueprintFlight.Last(flight,run.Name,end));
                    bool sent=flight!=null && flight.Gestures>0;
                    if(post!=null && (flight==null || flight.Spared)){}
                    else if(end=="operator_mouse" || end=="operator_button" || end=="operator_key")session.NoteGuardFailure("operator_input",true,sent);
                    else if(end=="focus_lost")session.NoteGuardFailure("focus_lost",true,sent,flight!=null && flight.LossReason==null?"combat_blueprint":null,flight==null?null:flight.Front);
                    else if(end==BlueprintFlight.Obstructed)session.NoteGuardFailure(end,true,sent,front:flight.Front);
                    else if(end=="control_lost" && flight!=null && flight.LossReason!=null)session.NoteGuardFailure(flight.LossReason,front:flight.Front);
                    if(directHost!=null)try{directHost.Resume();}catch(Exception){session.StopScanFault(false);}
                }
            }
        }
        // A picture of Overview for the ambush, beside the frames of the session.
        Bitmap Table(Device eyes){
            var window=eyes as EveWindow;
            if(window==null)using(var full=eyes.Capture())return full.Clone(ChaseSight.PanelArea,full.PixelFormat);
            using(var shot=window.CaptureWake()){
                var panel=shot.Panel;
                shot.Panel=null;
                return panel;
            }
        }
        // The watcher of the screen sleeps while the reflex flies, its line to the
        // pilot does not.
        void Awaken(string text){
#if BLUEPRINT_TESTS
            if(BenchWake!=null)BenchWake(text);
#endif
            var w=wake;
            if(w!=null)w.Say(text);
        }
        // The hands of the reflex and what the pilot may do beside it.
        static readonly HashSet<string> FightTools=new HashSet<string>{"screenshot","click","hover","press_key","shortcut","drone","ship_telemetry","get_window"};
        enum Beside {No,Look,Key,Lock}
        Beside FightKind(string name,Map args){
            string action=args.Get("action") as string;
            if(name=="screenshot" || name=="get_window" || name=="ship_telemetry" && (action=="status" || action=="sample") ||
                name=="drone" && (action=="status" || action=="drone_status"))return Beside.Look;
            if(name=="drone" && (action=="launch" || action=="engage" || action=="recall"))return Beside.Key;
            string key=args.Get("key") as string;
            if(name=="press_key" && !args.ContainsKey("module") && (key=="F" || key=="Shift+F" || key=="Shift+R"))return Beside.Key;
            // A lock moves neither the ship nor a module. The reflex takes the card.
            bool named=name=="shortcut" && Equals(args.Get("command"),"lock_target"),
                click=name=="click" && Equals(args.Get("kind"),"left") && args.ContainsKey("modifier") && Equals(args["modifier"],session.Bindings.Combat.Key("lock_target"));
            return (named || click) && args.Get("x") is int && args.Get("y") is int && Session.OverviewTable.Contains((int)args["x"],(int)args["y"])?Beside.Lock:Beside.No;
        }
        object FightBeside(BlueprintRun run,string name,Map args){
            var kind=FightKind(name,args);
            if(kind==Beside.Lock && run.Plan.Ambush!=null){
                // A card more would look like the one the reflex waits for.
                run.Log(name,Told(args),run.Now,0,"reflex_locks");
                return FightNo("reflex_locks","В засаде цели захватывает рефлекс. Хочешь выбрать сама, сначала combat_blueprint op=stop.");
            }
            if(kind!=Beside.No)return run.Beside(name,args);
            run.Log(name,Told(args),run.Now,0,"reflex_flying");
            return FightNo("reflex_flying",(run.Duty==null?"":"Дежурный рефлекс взял корабль и вернёт его сам. op=stop снимает и бой, и дежурство. ")+"Кораблём управляет рефлекс. Сначала combat_blueprint op=stop, затем свежий полный кадр. Без остановки доступны screenshot, get_window, ship_telemetry status/sample, drone status/launch/engage/recall, press_key F, Shift+F, Shift+R и lock_target по строке Overview.");
        }
        static string Told(Map args){
            foreach(string k in new[]{"action","command","module","key","modifier"})if(args.Get(k) is string)return (string)args[k];
            return null;
        }
        // On the thread of the flight, between two pictures.
        void FightServe(BlueprintRun run,BlueprintFlight flight,PilotChannel c){
            var call=run.Take();
            if(call==null)return;
            object reply=null;
            long from=run.Now,before=c.Effects;
            try{
                var args=new Map(call.Args);
                var kind=FightKind(call.Name,args);
                args.Remove("waitForActiveMs");
                // The monitor of the pilot sleeps now, its last numbers are old.
                if(call.Name=="ship_telemetry")args["action"]="sample";
                if(kind!=Beside.Look){
                    int frame=flight.Fresh();
                    if(frame==0)throw new InvalidOperationException("capture_failed");
                    args["sessionId"]=c.SessionId;args["sourceFrameId"]=frame;
                    if(!args.ContainsKey("operationId"))args["operationId"]="pilot-"+Guid.NewGuid().ToString("N");
                    args["waitAfterMs"]=Math.Min(1000,args.Num("waitAfterMs",0,60000,650));
                }
                if(kind==Beside.Lock)flight.Clicked(()=>reply=c.Call(call.Name,args),new Point((int)args["x"],(int)args["y"]));
                else if(kind==Beside.Key)flight.Own(()=>reply=c.Call(call.Name,args));
                else reply=c.Call(call.Name,args);
            }catch(ArgumentException e){reply=FightNo(e.Message,null);}
            catch(OperationCanceledException e){reply=FightNo(e.Message,null);}
            catch(InvalidOperationException e){reply=FightNo(e.Message,null);}
            finally{
                reply=reply??FightNo("reflex_ended",null);
                run.Log(call.Name,Told(call.Args),from,c.Effects-before,Equals(Field(reply,"isError"),true)?"смотри ответ":null);
                run.Answer(call,reply);
            }
        }
        // The panel the pilot has framed before stays framed.
        internal void SameDrones(Server from){
            droneBounds=from.droneBounds;distanceBounds=from.distanceBounds;controlRange=from.controlRange;
            droneWidth=from.droneWidth;droneHeight=from.droneHeight;droneDpi=from.droneDpi;
        }
        void FightStop(string reason){
            var r=fight;
            var d=duty;
            string why=reason=="ctrl_shift_f12"?"panic":"pilot_exit";
            if(d!=null)d.Off(why);
            if(r!=null)r.Stop(why);
        }
        void FightClose(){var r=fight;if(r!=null)r.Join();var d=duty;if(d!=null)d.Join();}
    }
}
#endif
