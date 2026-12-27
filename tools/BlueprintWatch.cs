using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Act=EveOS.Blueprint.Act;
using Map=System.Collections.Generic.Dictionary<string,object>;
using Module=EveOS.Blueprint.Module;
using Refusal=EveOS.Blueprint.Refusal;
using Rule=EveOS.Blueprint.Rule;
using Signal=EveOS.Blueprint.Signal;
using View=EveOS.BlueprintSight.View;

namespace EveOS
{
    // The operator flies, a blueprint says what it would do. The loop, the files
    // and the frames are those of ChaseWatch, and so is the promise: nothing
    // compiled in here can press a key or move the mouse.
    sealed class BlueprintWatch : FrameWatch
    {
        readonly Blueprint plan;
        readonly ShipPassport ship;
        readonly BlueprintSight sight;
        readonly RuleTable table;
        readonly AssumedShip assumed;
        internal readonly BlueprintReport Report;
        RuleTable.State state=new RuleTable.State();
        RuleTable.Decision made;
        View view;
        int? setting;
        string passport;
        internal string ReportFile;

        // assume: no client answers, so every action counts as done. Only for a
        // recording, whose ship did what its pilot wanted.
        internal BlueprintWatch(Blueprint b,ShipPassport passport,bool assume,long until=long.MaxValue){
            plan=b;ship=passport;sight=new BlueprintSight(b,passport,until);table=b.Table();
            assumed=assume?new AssumedShip(passport):null;Report=new BlueprintReport(b,passport,sight,assume);
        }
        protected override Map Order(){
            return new Map{{"skill","blueprint"},{"blueprintVersion",Blueprint.Version},{"ship",plan.Ship},{"assumed",assumed!=null},
                {"maneuver",Blueprint.Code(plan.Maneuver)},{"clientRangeM",plan.ClientRangeM},{"minM",plan.MinM},{"maxM",plan.MaxM},{"passport",ship.Report()}};
        }
        protected override void Think(ChaseSight.Reading r,Bitmap picture){Decide(BlueprintEyes.Read(r,picture,ship));}
        internal RuleTable.Decision Decide(BlueprintSight.Look look){
            view=sight.Observe(look);
            if(assumed!=null)assumed.Pretend(view);
            made=table.Step(view.Readings,state);
            state=made.Next;
            if(assumed!=null && made.Rule!=null)assumed.Do((Rule)made.Rule,made.At);
            return made;
        }
        protected override void Tell(ChaseFrame f,Map line){
            line.Add("view",view.Report());
            line.Add("decision",new {rule=made.Rule==null?null:made.Rule.Id,action=made.Rule==null?null:made.Rule.Action,reason=made.Reason,heldMs=made.HeldMs,
                silent=made.Silent,outcomes=made.Outcomes.Select(o=>o.Report()).ToArray()});
            foreach(string text in Note(f))Say(Clock(f.Utc)+"  "+text);
            if(made.Rule!=null)Count(Made,made.Rule.Id);
        }
        // The report first, then what the operator should hear now.
        internal IEnumerable<string> Note(ChaseFrame f){
            Report.Add(f,view,made);
            var all=new List<string>();
            if(view.Lost!=null)all.Add(BlueprintWords.Why(view.Lost));
            if(view.Assigned!=null)all.Add("цель №"+view.Readings.Subject+": "+BlueprintWords.Why(view.Assigned));
            if(sight.SettingM!=setting && assumed==null)all.Add(BlueprintWords.Setting(plan,sight.SettingM));
            setting=sight.SettingM;
            if(sight.Passport!=passport && sight.Passport=="stale")all.Add("ПАСПОРТ УСТАРЕЛ, жестов больше не будет: "+sight.PassportReason);
            passport=sight.Passport;
            foreach(var o in made.Outcomes.Where(o=>!o.Seen))all.Add("правило "+o.Rule+": на экране не видно, что совет выполнен. Вслепую не повторю");
            if(made.Rule!=null)all.Add(BlueprintWords.Action((Rule)made.Rule,plan,ship)+"  ("+made.Rule.Id+", кадр "+f.N+")");
            return all;
        }
        protected override void Close(ChaseWriter files){
            string file=Path.Combine(files.Folder,"report.txt");
            try{File.WriteAllText(file,Report.Text(),new UTF8Encoding(true));ReportFile=file;}
            catch(Exception e){files.Trouble=files.Trouble??e.Message;}
        }
        internal override void Summary(string reason,ChaseWriter files){
            base.Summary(reason,files);
            if(ReportFile!=null)Say("Отчёт для разбора: "+ReportFile);
        }

        static int Usage(){
            Console.Error.WriteLine(@"Watch-Blueprint.cmd --ship <паспорт> --blueprint <чертёж> [--seconds 1..3600] [--no-whole] [--no-frames] [--check] [--replay <папка записи> [--assume]]
Имя без пути ищется в .local\ships\<имя>.json и .local\blueprints\<имя>.json
--assume  повтор, где каждый совет считается выполненным");
            return 2;
        }
        internal const int Refused=3;
        static string Local(string file,string folder){
            return Regex.IsMatch(file,@"\A[A-Za-z0-9\-]+\z")?Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..",".local",folder,file+".json")):file;
        }
        static int Main(string[] args){
            Console.OutputEncoding=new UTF8Encoding(false);
            int seconds=300;
            bool check=false,save=true,whole=true,limited=false,assume=false;
            string replay=null,shipFile=null,planFile=null;
            for(int i=0;i<args.Length;i++){
                bool value=i+1<args.Length;
                if(args[i]=="--check")check=true;
                else if(args[i]=="--no-frames")save=false;
                else if(args[i]=="--no-whole")whole=false;
                else if(args[i]=="--assume")assume=true;
                else if(args[i]=="--seconds" && value && int.TryParse(args[++i],out seconds) && seconds>=1 && seconds<=3600)limited=true;
                else if(args[i]=="--ship" && value)shipFile=args[++i];
                else if(args[i]=="--blueprint" && value)planFile=args[++i];
                else if(args[i]=="--replay" && value && Directory.Exists(args[++i]))replay=args[i];
                else return Usage();
            }
            if(shipFile==null || planFile==null || assume && replay==null)return Usage();
            ShipPassport ship;
            shipFile=Local(shipFile,"ships");planFile=Local(planFile,"blueprints");
            try{ship=ShipPassport.Parse(File.ReadAllText(shipFile));}
            catch(Exception e){
                Console.Error.WriteLine("Паспорт не принят, наблюдение не начато. "+shipFile+": "+e.Message);
                return Refused;
            }
            Blueprint b=null;
            Refusal[] no;
            try{b=Blueprint.Parse(File.ReadAllText(planFile));no=BlueprintCheck.Refusals(b,ship);}
            catch(Blueprint.FormatError e){no=new[]{e.Refusal};}
            catch(Exception e){
                Console.Error.WriteLine("Чертёж не прочитан, наблюдение не начато. "+planFile+": "+e.Message);
                return Refused;
            }
            if(no.Length>0){
                Console.Error.WriteLine("ЧЕРТЁЖ НЕ ПРИНЯТ, причин "+no.Length+". Наблюдение не начато.");
                foreach(var x in no)Console.Error.WriteLine("- "+BlueprintWords.Refuse(x));
                return Refused;
            }
            foreach(string line in BlueprintWords.Tell(b,ship))Console.WriteLine(line);
            Console.WriteLine();
            // A replay has its frames already.
            return Observe(check,replay,save && replay==null,whole,seconds,"Чертёж боя, "+b.Ship+(assume?", каждый совет считается выполненным":""),
                ()=>new BlueprintWatch(b,ship,assume,replay==null || limited?seconds*1000L:long.MaxValue));
        }
    }

    // The ship of a replay with --assume: what was advised is done at once, and
    // the target flies as recorded, whatever we do.
    sealed class AssumedShip
    {
        readonly ShipPassport ship;
        readonly Dictionary<Module,long> on=new Dictionary<Module,long>();
        long? ordered;
        int? target;
        internal AssumedShip(ShipPassport passport){ship=passport;}
        internal void Pretend(View v){
            var r=v.Readings;
            if(r.Subject!=target){
                // Both hold one enemy and go out with it.
                target=r.Subject;ordered=null;on.Remove(Module.Scrambler);on.Remove(Module.Web);
            }
            if(on.ContainsKey(Module.Propulsion) && ship.ModuleAutoRepeat==false && r.At-on[Module.Propulsion]>ship.ModuleCycleMs)on.Remove(Module.Propulsion);
            foreach(Module m in Enum.GetValues(typeof(Module)))r.Values[Blueprint.Active(m).Name]=on.ContainsKey(m)?1:0;
            r.Values[Blueprint.Ordered.Name]=!target.HasValue?(double?)null:ordered.HasValue?1:0;
            r.Values[Blueprint.SinceOrder.Name]=(r.At-ordered)/1000.0;
            r.Blocked=null;
        }
        internal void Do(Rule rule,long at){
            if(rule.Act==Act.OrderManeuver)ordered=at;
            else if(rule.Act==Act.ModuleOn)on[rule.Module.Value]=at;
            else if(rule.Act==Act.ModuleOff)on.Remove(rule.Module.Value);
        }
    }

    // For a person who does not program: every action with its reason and its
    // numbers, and beside it what the screen showed afterwards. It never says
    // whether the blueprint was right.
    sealed class BlueprintReport
    {
        const int AfterMs=30000;
        static readonly int[] marks={0,5000,10000,20000,30000};
        sealed class Shot {internal int N;internal DateTime Utc;internal long At;internal View V;internal RuleTable.Decision D;}
        sealed class Shown {internal Shot Shot;internal RuleTable.Outcome Outcome;}
        readonly List<Shot> shots=new List<Shot>();
        readonly List<Shown> fired=new List<Shown>();
        readonly Blueprint plan;
        readonly ShipPassport ship;
        readonly BlueprintSight sight;
        readonly bool assume;
        internal BlueprintReport(Blueprint b,ShipPassport passport,BlueprintSight eyes,bool assumed){plan=b;ship=passport;sight=eyes;assume=assumed;}

        internal void Add(ChaseFrame f,View v,RuleTable.Decision d){
            var s=new Shot{N=f.N,Utc=f.Utc,At=f.At,V=v,D=d};
            shots.Add(s);
            // Seen late still counts for the last time the rule spoke.
            foreach(var o in d.Outcomes)fired.Last(x=>x.Shot.D.Rule.Id==o.Rule).Outcome=o;
            if(d.Rule!=null)fired.Add(new Shown{Shot=s});
        }
        static string Seconds(double ms){return (ms/1000).ToString("0.0",BlueprintWords.Ru)+" с";}
        string Loss(Shot[] part){
            Func<Shot,double?> pct=s=>s.V.AtMost.Contains(Blueprint.Shield.Name)?null:s.V[Blueprint.Shield];
            var read=part.Where(s=>pct(s).HasValue).ToArray();
            if(read.Length<2)return "щит не прочитан";
            double from=pct(read.First()).Value,to=pct(read.Last()).Value;
            string hp=sight.Passport!="stale" && ship.ShieldHp.HasValue && from>to?" ("+Math.Round((from-to)*ship.ShieldHp.Value/100)+" HP)":"";
            return "щит "+from.ToString("0.0",BlueprintWords.Ru)+" → "+to.ToString("0.0",BlueprintWords.Ru)+" %"+hp;
        }
        internal string Text(){
            var t=new StringBuilder();
            Action<string> add=line=>t.AppendLine(line);
            add("ЧЕРТЁЖ БОЯ · отчёт для разбора");
            add("Ввода в игру не было. Оценку ставит человек: верно, лишнее или поздно. Программа себя не оценивает.");
            add(assume?"Повтор записи: каждый совет считается выполненным сразу. Корабль и враг в записи на советы не отвечали, поэтому исход боя здесь не виден. Видно только, когда и почему сработало бы правило.":
                "Состояние приказа и модулей взято с экрана: что включил пилот, то и включено.");
            add("");
            foreach(string line in BlueprintWords.Tell(plan,ship))add(line);
            add("");
            if(shots.Count==0){add("Кадров нет.");return t.ToString();}
            add("Кадров: "+shots.Count+", "+FrameWatch.Clock(shots.First().Utc)+" – "+FrameWatch.Clock(shots.Last().Utc)+".");
            add("Паспорт против HUD: "+(sight.Passport=="stale"?"не сошёлся, "+sight.PassportReason:sight.Passport=="current"?"длины дуг сходятся":"не сверен")+".");
            add(assume?"Уставка клиента не сверялась: в этом повторе приказы пилота не учитываются.":BlueprintWords.Setting(plan,sight.SettingM));

            add("");
            add("ЦЕЛИ · "+sight.Assignments);
            foreach(var s in shots.Where(s=>s.V.Assigned!=null || s.V.Lost!=null)){
                if(s.V.Lost!=null)add(FrameWatch.Clock(s.Utc)+"  "+BlueprintWords.Why(s.V.Lost));
                if(s.V.Assigned!=null)add(FrameWatch.Clock(s.Utc)+"  №"+s.V.Readings.Subject+", "+BlueprintWords.Why(s.V.Assigned)+
                    (s.V[Blueprint.Distance].HasValue?", "+BlueprintWords.Number(Blueprint.Distance,s.V[Blueprint.Distance].Value):""));
            }

            add("");
            add("ЧТО СДЕЛАЛ БЫ ЧЕРТЁЖ · "+fired.Count);
            for(int i=0;i<fired.Count;i++)One(add,i);

            add("");
            add("ПРАВИЛА, КОТОРЫЕ НЕ СРАБОТАЛИ");
            var target=shots.Where(s=>s.V.Readings.Subject.HasValue).ToArray();
            for(int k=0;k<plan.Rules.Length;k++){
                var rule=plan.Rules[k];
                if(fired.Any(x=>x.Shot.D.Rule==rule))continue;
                var why=target.GroupBy(s=>s.D.Silent[k]).OrderByDescending(g=>g.Count()).Take(3).Select(g=>BlueprintWords.Silent(g.Key,rule)+", кадров "+g.Count()).ToArray();
                add(rule.Id+". "+BlueprintWords.Action(rule,plan,ship)+". "+(why.Length==0?"Цели не было.":BlueprintWords.Capital(String.Join("; ",why))+"."));
            }

            add("");
            add("ПРЕДОХРАНИТЕЛИ. Условия были выполнены, но действие удержано");
            var held=shots.SelectMany(s=>s.D.Silent.Select((x,k)=>new {why=x,rule=plan.Rules[k].Id})).Where(x=>x.why!=null && BlueprintWords.Guard(x.why))
                .GroupBy(x=>x.rule+": "+BlueprintWords.Silent(x.why)).OrderByDescending(g=>g.Count()).ToArray();
            if(held.Length==0)add("Не было.");
            foreach(var g in held)add(g.Key+", кадров "+g.Count());

            add("");
            add("НЕ ПРОЧИТАНО, пока была цель. Условие с таким показанием не выполнено");
            int lines=0;
            foreach(var s in plan.Rules.SelectMany(r=>r.When).Select(c=>c.Signal).Distinct().Select(Blueprint.Named)){
                // Empty is an answer here, not a gap in the reading.
                if(s==Blueprint.ShieldLeft || s==Blueprint.SinceOrder)continue;
                double total=0,now=0,longest=0;
                for(int k=1;k<shots.Count;k++){
                    if(!shots[k].V.Readings.Subject.HasValue || shots[k].V[s].HasValue){now=0;continue;}
                    double step=Math.Min(ChaseRule.GapMs,shots[k].At-shots[k-1].At);
                    total+=step;now+=step;longest=Math.Max(longest,now);
                }
                if(total==0)continue;
                lines++;
                add(BlueprintWords.Name(s)+": всего "+Seconds(total)+", дольше всего подряд "+Seconds(longest));
            }
            if(lines==0)add("Прочитано всё.");
            return t.ToString();
        }
        void One(Action<string> add,int i){
            var s=fired[i].Shot;
            var rule=(Rule)s.D.Rule;
            long end=s.At+AfterMs;
            var after=shots.Where(x=>x.At>=s.At && x.At<=end).ToArray();
            add("");
            add((i+1)+". "+FrameWatch.Clock(s.Utc)+", кадр "+s.N+". "+BlueprintWords.Action(rule,plan,ship));
            add("   Правило "+rule.Id+": "+String.Join("; ",rule.When.Select(c=>BlueprintWords.Condition(c)+
                (Blueprint.Named(c.Signal).Binary?"":" (было "+BlueprintWords.Reading(s.V,Blueprint.Named(c.Signal))+")")))+(rule.HoldS>0?". Держалось "+Seconds(s.D.HeldMs):"")+".");
            add("   Показания: "+String.Join(", ",new[]{Blueprint.Distance,Blueprint.Closing,Blueprint.OwnSpeed,Blueprint.Shield,Blueprint.Capacitor}
                .Select(x=>BlueprintWords.Name(x)+" "+BlueprintWords.Reading(s.V,x)))+", приказ: "+BlueprintWords.Order(s.V)+".");
            if(rule.Act!=Act.Alert && !assume){
                var o=fired[i].Outcome;
                add("   Пилот: "+(o!=null && o.Seen?(o.AfterMs>AfterMs?"не сразу. Экран показал это только через ":"сделано, экран показал через ")+Seconds(o.AfterMs):"на экране не видно, что это сделано")+".");
            }
            add("   Дальше в записи: "+String.Join(", ",marks.Select(ms=>{
                var x=after.FirstOrDefault(y=>y.At-s.At>=ms);
                if(x==null || x.At-s.At>ms+ChaseRule.GapMs)return null;
                return "+"+ms/1000+" с "+(x.V.Readings.Subject!=s.V.Readings.Subject?"другая цель":BlueprintWords.Reading(x.V,Blueprint.Distance));
            }).Where(x=>x!=null))+". За "+Seconds(after.Last().At-s.At)+" "+Loss(after)+".");
            add("   Оценка: ______");
        }
    }

    // Plain words. The files keep the codes.
    static class BlueprintWords
    {
        internal static readonly CultureInfo Ru=CultureInfo.GetCultureInfo("ru-RU");
        static readonly Dictionary<string,string> names=new Dictionary<string,string>{
            {"target_distance_m","дистанция до цели"},{"target_closing_mps","сближение с целью"},{"target_velocity_mps","скорость цели"},{"own_speed_mps","своя скорость"},
            {"shield_pct","щит"},{"shield_time_left_s","запас щита по времени"},{"capacitor_pct","конденсатор"},{"seconds_since_order","после приказа прошло"},
            {"order_active","приказ чертежа на цели"},{"mwd_or_ab_active","ускоритель"},{"scrambler_active","скрамблер"},{"web_active","сетка"},
            {"nearer_enemy","другой враг ближе цели"},{"enemies_in_overview","врагов в Overview"}};
        // Why something was not done, or who chose the target.
        static readonly Dictionary<string,string> words=new Dictionary<string,string>{
            {"stale_frame","кадр не новее прежнего"},{"holding","условия держатся ещё слишком мало"},{"cooldown","пауза после прошлого срабатывания"},
            {"no_subject","нет назначенной цели"},{"no_target","нет захваченной цели"},{"effect_unread","не прочитано, сделано ли это уже"},{"already","это уже сделано"},
            {"unconfirmed","прошлый жест ещё не подтверждён на экране, жду"},{"gesture_running","ещё идёт прошлый жест"},
            {"setting_outside_corridor","уставка клиента вне коридора чертежа"},{"time_over","время наблюдения вышло"},{"capsule","корабль потерян, на экране капсула"},
            {"passport_stale","паспорт не сошёлся с HUD"},{"cards_unread","карточки целей не прочитаны"},{"active_card_unread","не видно, какая карточка активна"},
            {"card_distance_unread","дистанция на карточке не прочитана"},{"target_unproven","жду, пропала прежняя цель или активна другая"},{"no_rule_applies","ни одно правило не подошло"},
            {"start","первая активная карточка"},{"operator","пилот выбрал другую карточку"},{"after_loss","прежняя карточка пропала"},{"next_locked","прежней цели больше нет, веду следующую захваченную"},
            {"again","одного врага больше нет, не видно, та же ли это цель, даю всё заново"},
            {"unclear","после перерыва не видно, что это прежняя цель"},{"target_lost","цели больше нет в захвате"}};
        static readonly HashSet<string> guards=new HashSet<string>{"no_subject","no_target","effect_unread","unconfirmed","gesture_running","setting_outside_corridor",
            "passport_stale","cards_unread","active_card_unread","card_distance_unread","target_unproven"};
        internal static bool Knows(string code){return words.ContainsKey(code) || refusals.ContainsKey(code);}
        internal static string Why(string code){string s;return code!=null && words.TryGetValue(code,out s)?s:code;}
        internal static bool Guard(string silent){return guards.Contains(silent);}
        internal static string Capital(string s){return s==""?s:Char.ToUpper(s[0],Ru)+s.Substring(1);}
        internal static string Name(Signal s){return names[s.Name];}
        internal static string Silent(string code,Rule rule=null){
            if(code==null)return "сработало";
            int space=code.IndexOf(' ');
            string head=space<0?code:code.Substring(0,space),rest=space<0?"":code.Substring(space+1);
            string wanted=rule==null?null:String.Join(", ",rule.When.Where(c=>c.Signal==rest).Select(Condition));
            return head=="not_yet"?"не выполнено «"+(wanted??names[rest])+"»":head=="unread"?
                rest==Blueprint.ShieldLeft.Name?"щит не убывает":rest==Blueprint.SinceOrder.Name?"приказа чертежа ещё не было":"не прочитано: "+names[rest]:
                head=="after"?"в этот момент раньше сработало правило "+rest:Why(code);
        }
        internal static string Number(Signal s,double v){
            if(s.Binary)return v==1?"да":"нет";
            if(s==Blueprint.Distance)return (Math.Abs(v)>=1000?(v/1000).ToString("0.##",Ru)+" км":v.ToString("0",Ru)+" м");
            string unit=s.Name.EndsWith("_pct",StringComparison.Ordinal)?" %":s.Name.EndsWith("_mps",StringComparison.Ordinal)?" м/с":
                s==Blueprint.ShieldLeft || s==Blueprint.SinceOrder?" с":"";
            return v.ToString("0.#",Ru)+unit;
        }
        internal static string Reading(View v,Signal s){
            double? x=v[s];
            return !x.HasValue?s==Blueprint.ShieldLeft?"не убывает":"не прочитано":(v.AtMost.Contains(s.Name)?"не больше ":"")+Number(s,x.Value);
        }
        internal static string Condition(RuleTable.Condition c){
            var s=Blueprint.Named(c.Signal);
            if(s.Of.HasValue)return Name(s)+(c.Value==1?" работает":" не работает");
            if(s==Blueprint.Ordered)return c.Value==1?"приказ чертежа на цели действует":"приказа чертежа на цели нет";
            if(s==Blueprint.Nearer)return c.Value==1?"другой враг ближе цели":"ближе цели никого нет";
            return Name(s)+" "+(c.Op==RuleTable.Op.Less?"меньше ":c.Op==RuleTable.Op.LessOrEqual?"не больше ":c.Op==RuleTable.Op.Greater?"больше ":"не меньше ")+Number(s,c.Value);
        }
        static string Unit(Module m,ShipPassport ship){
            return m==Module.Scrambler?"СКРАМБЛЕР":m==Module.Web?"СЕТКУ":ship.Module==ShipPassport.Propulsion.Afterburner?"ФОРСАЖ":ship.Module==ShipPassport.Propulsion.Mwd?"MWD":"УСКОРИТЕЛЬ";
        }
        internal static string Maneuver(Blueprint.Order o,int m){return (o==Blueprint.Order.Orbit?"орбита ":"Keep at Range ")+Number(Blueprint.Distance,m);}
        internal static string Action(Rule r,Blueprint b,ShipPassport ship){
            return r.Act==Act.OrderManeuver?"ПРИКАЗ: "+Maneuver(b.Maneuver,b.ClientRangeM)+" на цели":r.Act==Act.Alert?"СКАЗАТЬ ПИЛОТУ: «"+r.Text.TrimEnd('.')+"»":
                (r.Act==Act.ModuleOn?"ВКЛЮЧИТЬ ":"ВЫКЛЮЧИТЬ ")+Unit(r.Module.Value,ship);
        }
        internal static string Order(View v){
            string range=v.OrderRangeM.HasValue?" "+Number(Blueprint.Distance,v.OrderRangeM.Value):", дистанция не прочитана";
            string who=v.OrderOn=="target"?" на цели":v.OrderOn=="other"?" на другом":v.OrderOn=="unknown"?", на ком, неясно":"";
            return v.Order==null?"не прочитан":v.Order=="E"?"Keep at Range"+range+who:v.Order=="W"?"орбита"+range+who:v.Order=="Q"?"Approach":
                v.Order=="none"?"нет, корабль стоит":v.Order=="manual"?"ручной курс":"другой";
        }
        internal static string Setting(Blueprint b,int? seen){
            string want="Уставка клиента: чертежу нужна "+Maneuver(b.Maneuver,b.ClientRangeM)+". ";
            return want+(!seen.HasValue?"Такого приказа на экране ещё не было, уставка не проверена.":seen==b.ClientRangeM?"На экране она и стоит.":
                "На экране "+Number(Blueprint.Distance,seen.Value)+(b.Inside(seen.Value)?", это другая, но в коридоре.":", ВНЕ КОРИДОРА. Манёвр не отдаю, поменяй уставку."));
        }
        // The whole blueprint for a person, before the flight.
        internal static IEnumerable<string> Tell(Blueprint b,ShipPassport ship){
            Func<double,string> km=m=>Number(Blueprint.Distance,m);
            yield return "Корабль: "+b.Ship+". Манёвр: "+Maneuver(b.Maneuver,b.ClientRangeM)+". Коридор: "+km(b.MinM)+" – "+km(b.MaxM)+".";
            yield return "Почему: "+b.Why;
            yield return "Врагов в Overview: не больше "+b.MaxEnemies+(b.Group?". Захваченные цели по очереди.":".");
            foreach(var n in BlueprintCheck.Notes(b,ship))yield return "Заметка. "+Refuse(n);
            yield return "До вылета:";
            foreach(var s in b.Preflight)yield return s.Setting.HasValue?"- УСТАВКА КЛИЕНТА: "+Maneuver(s.Setting.Value,s.Metres.Value)+". "+s.Value:"- "+s.What+": "+s.Value;
            yield return "Правила, по порядку. За раз срабатывает одно, верхнее важнее:";
            int i=0;
            foreach(var r in b.Rules)yield return ++i+". "+r.Id+". Если "+String.Join(", ",r.When.Select(Condition))+(r.HoldS>0?", и так "+r.HoldS.ToString("0.##",Ru)+" с":"")+
                ": "+Action(r,b,ship)+". Не чаще раза в "+r.CooldownS.ToString("0.##",Ru)+" с.";
            if(b.Missing.Length>0)yield return "Чего модели не хватило: "+String.Join(" | ",b.Missing);
            if(b.WeakPoints.Length>0)yield return "Слабые места по её словам: "+String.Join(" | ",b.WeakPoints);
        }

        static readonly Dictionary<string,string> refusals=new Dictionary<string,string>{
            {"not_json","файл не читается как JSON"},{"wrong_type","здесь должно стоять значение другого вида"},{"missing_field","нет обязательного поля"},
            {"unknown_field","лишнее поле, программа его не знает"},{"unknown_version","другая версия формата, нужна "+Blueprint.Version},
            {"unknown_signal","такого показания программа не читает"},{"unknown_value","такого значения в наборе нет"},{"empty","пусто, а должно быть хотя бы одно"},{"bad_enemies","число врагов должно быть целым и в пределах"},
            {"too_many","слишком много записей, предел"},{"too_long","текст слишком длинный, предел знаков"},{"duplicate_rule","два правила с одним именем"},
            {"bad_id","имя правила: только латинские буквы, цифры, дефис и подчёркивание"},{"bad_metres","метры должны быть целым числом больше нуля"},
            {"setting_incomplete","уставка клиента указана наполовину, нужны и вид, и метры"},{"action_fields","модуль нужен только включению и выключению, текст только сообщению"},
            {"other_ship","чертёж для другого корабля: чертёж / паспорт"},{"corridor_empty","ближний край коридора не ближе дальнего"},
            {"setting_outside_corridor","уставка манёвра вне коридора чертежа"},{"setting_missing","в подготовке нет уставки клиента, на которую рассчитан манёвр"},
            {"setting_differs","уставка в подготовке и в манёвре разная"},{"passport_lacks","в паспорте этого нет, проверить нельзя"},
            {"beyond_weapon","дальний край коридора дальше предела оружия"},{"beyond_lock","дальний край коридора дальше захвата цели"},
            {"no_such_module","на корабле нет такого модуля"},{"bad_time","время вне разумных пределов, секунды"},{"not_binary","это показание бывает только 0 или 1, сравнивать через =="},
            {"exact_number","точного равенства с числом на экране не бывает, нужна граница"},{"out_of_bounds","такого числа у этого показания не бывает"},
            {"below_readable","так низко программа это показание не различает"},{"count_not_complete","видны не все враги, поэтому «меньше» доказать нельзя, можно только «не меньше»"},
            {"never_true","условия противоречат друг другу, правило не сработает никогда"},{"target_beyond_lock","цель так далеко не удержать в захвате: правило / захват"},
            {"changes_nothing","правило требует, чтобы сделанное уже было сделано"},{"beyond_module","модуль так далеко не достаёт, нужна верхняя граница дистанции: правило / модуль"},
            {"rules_in_circle","эти правила по кругу включали бы и выключали одно и то же"},{"too_complex","правила слишком сложны, чтобы проверить их на круг"},
            {"ship_not_compared","в паспорте нет имени корабля, проверь сам, что чертёж для него"},{"beyond_full_range","на дальнем краю оружие работает не в полную силу"},
            {"below_minimum_range","на ближнем краю оружие работает плохо"}};
        internal static string Refuse(Refusal r){
            return Capital(refusals[r.Code])+(r.Detail==null?"":": "+r.Detail)+". Место: "+r.Where+". ["+r.Code+"]";
        }
    }
}
