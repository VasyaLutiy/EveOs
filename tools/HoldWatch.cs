using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Act=EveOS.HoldDistance.Act;
using Kind=EveOS.HoldDistance.Kind;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // The operator flies, HoldDistance says what it would advise. The loop, the
    // files and the frames are those of ChaseWatch, and so is the promise:
    // nothing compiled in here can press a key or move the mouse.
    sealed class HoldWatch : FrameWatch
    {
        readonly ShipPassport ship;
        readonly HoldDistance.Task task;
        readonly HoldDistance skill;
        readonly HoldReport report;
        HoldDistance.Answer answer;
        internal string ReportFile;

        internal HoldWatch(ShipPassport passport,HoldDistance.Task order){
            ship=passport;task=order;skill=new HoldDistance(passport,order);report=new HoldReport(passport,order,skill);
        }
        protected override Map Order(){
            return new Map{{"skill","hold_distance"},{"minM",task.MinM},{"maxM",task.MaxM},{"untilMs",task.Until==long.MaxValue?(long?)null:task.Until},
                {"notes",task.Notes(ship).Select(n=>n.Report()).ToArray()},{"corridorOff",HoldDistance.Lacks(ship)},{"passport",ship.Report()}};
        }
        protected override void Think(ChaseSight.Reading r,Bitmap picture){answer=skill.Observe(HoldSight.Read(r,picture,ship));}
        protected override void Tell(ChaseFrame f,Map line){
            line.Add("decision",answer.Report());
            line.Add("events",answer.Events.Select(e=>e.Report()).ToArray());
            report.Add(f,answer);
            foreach(var e in answer.Events)Say(Clock(f.Utc)+"  "+HoldWords.Event(e));
            if(answer.Act==Act.None)return;
            Count(Made,answer.Act+" "+answer.Reason);
            Say(Clock(f.Utc)+"  СОВЕТ "+HoldWords.Advice(answer,ship)+"  (кадр "+f.N+")");
        }
        protected override void Close(ChaseWriter files){
            foreach(var e in skill.Finish()){files.Line(new {type="event",@event=e.Report()});report.Add(e);}
            string file=Path.Combine(files.Folder,"report.txt");
            try{File.WriteAllText(file,report.Text(),new UTF8Encoding(true));ReportFile=file;}
            catch(Exception e){files.Trouble=files.Trouble??e.Message;}
        }
        internal override void Summary(string reason,ChaseWriter files){
            base.Summary(reason,files);
            if(ReportFile!=null)Say("Отчёт для разбора: "+ReportFile);
        }

        static int Usage(){
            Console.Error.WriteLine(@"Watch-Hold.cmd --ship <имя или файл .json> --min <км> --max <км> [--seconds 1..3600] [--no-whole] [--no-frames] [--check] [--replay <папка записи>]
Имя без пути ищется в .local\ships\<имя>.json");
            return 2;
        }
        internal const int Refused=3;
        static int Main(string[] args){
            Console.OutputEncoding=new UTF8Encoding(false);
            int seconds=300,min=0,max=0;
            bool check=false,save=true,whole=true,limited=false;
            string replay=null,file=null;
            for(int i=0;i<args.Length;i++){
                bool value=i+1<args.Length;
                if(args[i]=="--check")check=true;
                else if(args[i]=="--no-frames")save=false;
                else if(args[i]=="--no-whole")whole=false;
                else if(args[i]=="--seconds" && value && int.TryParse(args[++i],out seconds) && seconds>=1 && seconds<=3600)limited=true;
                else if(args[i]=="--min" && value && int.TryParse(args[++i],out min) && min>=1 && min<=500){}
                else if(args[i]=="--max" && value && int.TryParse(args[++i],out max) && max>=1 && max<=500){}
                else if(args[i]=="--ship" && value)file=args[++i];
                else if(args[i]=="--replay" && value && Directory.Exists(args[++i]))replay=args[i];
                else return Usage();
            }
            if(file==null || min==0 || max==0)return Usage();
            if(Regex.IsMatch(file,@"\A[A-Za-z0-9\-]+\z"))
                file=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..",".local","ships",file+".json"));
            ShipPassport ship;
            try{ship=ShipPassport.Parse(File.ReadAllText(file));}
            catch(Exception e){
                Console.Error.WriteLine("Паспорт не принят, наблюдение не начато. "+file+": "+e.Message);
                return Refused;
            }
            // A deadline counts from the first frame, on the clock of the frames.
            var task=new HoldDistance.Task(min*1000,max*1000,replay==null || limited?seconds*1000L:long.MaxValue);
            var no=task.Refusal(ship);
            if(no!=null){
                Console.Error.WriteLine("ОТКАЗ. "+HoldWords.Limit(no,task));
                return Refused;
            }
            foreach(string line in HoldWords.Start(ship,task))Console.WriteLine(line);
            return Observe(check,replay,save,whole,seconds,"Держать дистанцию "+min+"–"+max+" км",()=>new HoldWatch(ship,task));
        }
    }

    // Advice beside what the operator did, for a person to judge. This program
    // never says who was right.
    sealed class HoldReport
    {
        // How long after an advice its consequences are shown.
        const int AfterMs=30000;
        static readonly int[] marks={0,5000,10000,20000,30000};
        sealed class Shot {internal ChaseFrame Frame;internal HoldDistance.Answer A;}
        sealed class Move {internal long At;internal string Clock,Text,Before;internal bool Advised;}
        readonly List<Shot> shots=new List<Shot>();
        readonly List<Move> moves=new List<Move>();
        readonly List<HoldDistance.Event> events=new List<HoldDistance.Event>();
        readonly ShipPassport ship;
        readonly HoldDistance.Task task;
        readonly HoldDistance skill;
        string order,whom,said;
        int? range;
        Move given;
        bool? module;
        internal HoldReport(ShipPassport passport,HoldDistance.Task corridor,HoldDistance hold){ship=passport;task=corridor;skill=hold;}

        internal void Add(HoldDistance.Event e){events.Add(e);}
        internal void Add(ChaseFrame f,HoldDistance.Answer a){
            // The pictures are not kept.
            shots.Add(new Shot{Frame=new ChaseFrame{N=f.N,At=f.At,Utc=f.Utc},A=a});
            events.AddRange(a.Events);
            string clock=FrameWatch.Clock(f.Utc);
            // What was read counts. A caption or an icon that was not read is
            // no action, and the same one after it is none either.
            if(a.Order!=null){
                string who=a.OrderOn=="unknown" || a.OrderOn=="enemy"?null:a.OrderOn;
                // The range and whom it addresses are often known a frame later.
                bool same=a.Order==order && (!range.HasValue || !a.RangeM.HasValue || a.RangeM==range) && (whom==null || who==null || who==whom);
                if(order==null || same){
                    if(given!=null && (whom==null && who!=null || !range.HasValue && a.RangeM.HasValue))given.Text="приказ: "+HoldWords.Order(a)+given.Before;
                }else{
                    given=new Move{At=a.At,Clock=clock,Text="приказ: "+HoldWords.Order(a)+" (был: "+said+")",Before=" (был: "+said+")"};
                    moves.Add(given);whom=null;range=null;
                }
                order=a.Order;whom=who??whom;range=a.RangeM??range;said=HoldWords.Order(a);
            }
            if(a.ModuleOn.HasValue){
                if(module.HasValue && module!=a.ModuleOn)moves.Add(new Move{At=a.At,Clock=clock,Text=a.ModuleOn.Value?"ускоритель включён":"ускоритель погас"});
                module=a.ModuleOn;
            }
            foreach(var e in a.Events.Where(e=>e.Kind==Kind.Assigned && e.Reason=="operator" && e.Count>1))
                moves.Add(new Move{At=a.At,Clock=clock,Text="назначен другой враг, №"+e.Count});
        }
        static string Seconds(long ms){return (ms/1000.0).ToString("0.0",HoldWords.Ru)+" с";}
        // First reading of the shield from here on, and the last one before there.
        string Loss(IEnumerable<Shot> part){
            var read=part.Where(s=>s.A.ShieldPct.HasValue).ToArray();
            if(read.Length<2)return "щит не прочитан";
            double from=read.First().A.ShieldPct.Value,to=read.Last().A.ShieldPct.Value;
            int? hp=skill.Hp(from-to);
            return "щит "+from.ToString("0.0",HoldWords.Ru)+" → "+to.ToString("0.0",HoldWords.Ru)+" %"+
                (from<to?", прибавилось":", потеря "+(from-to).ToString("0.0",HoldWords.Ru)+" п.п."+(hp.HasValue?" ("+hp+" HP)":""));
        }
        string Course(Shot from,Shot[] after){
            return String.Join(", ",marks.Select(ms=>{
                var s=after.FirstOrDefault(x=>x.A.At-from.A.At>=ms);
                if(s==null || s.A.At-from.A.At>ms+ChaseRule.GapMs)return null;
                string other=s.A.Assignment!=from.A.Assignment?" (другой враг)":"";
                return "+"+ms/1000+" с: "+(s.A.DistanceM.HasValue?HoldWords.Km(s.A.DistanceM.Value):"не прочитана")+other;
            }).Where(x=>x!=null));
        }
        internal string Text(){
            var t=new StringBuilder();
            Action<string> add=line=>t.AppendLine(line);
            add("ДЕРЖАТЬ ДИСТАНЦИЮ · отчёт для разбора");
            add("Оценку ставит человек: верный, лишний или пропущенный. Программа себя не оценивает.");
            add("Ввода в игру не было.");
            add("");
            foreach(string line in HoldWords.Start(ship,task))add(line);
            add("Паспорт против HUD: "+HoldWords.Passport(skill,ship));
            if(shots.Count==0){add("Кадров нет.");return t.ToString();}
            add("Кадров: "+shots.Count+", "+FrameWatch.Clock(shots.First().Frame.Utc)+" – "+FrameWatch.Clock(shots.Last().Frame.Utc)+". За всё время "+Loss(shots)+".");

            var advice=shots.Where(s=>s.A.Act!=Act.None).ToArray();
            add("");
            add("СОВЕТЫ · "+advice.Length);
            for(int i=0;i<advice.Length;i++){
                var s=advice[i];
                // The next advice has its own consequences.
                long end=Math.Min(s.A.At+AfterMs,i+1<advice.Length?advice[i+1].A.At:long.MaxValue);
                var after=shots.Where(x=>x.A.At>=s.A.At && x.A.At<=end).ToArray();
                var done=moves.Where(m=>m.At>=s.A.At && m.At<=end).ToArray();
                foreach(var m in done)m.Advised=true;
                add("");
                add((i+1)+". "+FrameWatch.Clock(s.Frame.Utc)+", кадр "+s.Frame.N+". "+HoldWords.Advice(s.A,ship));
                add("   Приказ в этот момент: "+(s.A.Order==null?"не прочитан":HoldWords.Order(s.A))+", ускоритель "+
                    (!s.A.ModuleOn.HasValue?"не прочитан":s.A.ModuleOn.Value?"включён":"выключен")+".");
                add("   Оператор за "+Seconds(after.Last().A.At-s.A.At)+": "+(done.Length==0?"изменений приказа и ускорителя не видно":
                    String.Join("; ",done.Select(m=>"+"+Seconds(m.At-s.A.At)+" "+m.Text)))+".");
                add("   Дистанция: "+Course(s,after)+".");
                add("   За это время "+Loss(after)+".");
                add("   Оценка: ______");
            }

            // Where an advice may be missing: outside, or on the way there.
            add("");
            var spells=Spells().Where(x=>x.Last().A.At-x.First().A.At>=HoldDistance.SilentMs).ToArray();
            add("ВРАГ ВНЕ КОРИДОРА ИЛИ УХОДИТ ИЗ НЕГО · "+spells.Length);
            foreach(var part in spells){
                int given=part.Count(s=>s.A.Act!=Act.None);
                add(FrameWatch.Clock(part.First().Frame.Utc)+", "+Seconds(part.Last().A.At-part.First().A.At)+", кадры "+part.First().Frame.N+"–"+part.Last().Frame.N+
                    ", "+HoldWords.Km(part.Min(s=>s.A.DistanceM.Value))+" – "+HoldWords.Km(part.Max(s=>s.A.DistanceM.Value))+". Советов "+given+
                    ". Кадры без совета: "+Reasons(part)+". "+Capital(Loss(part))+"."+(given==0?" Пропущен? ______":""));
            }
            add("");
            add("ПОЧЕМУ СОВЕТА НЕ БЫЛО, все кадры: "+Reasons(shots)+".");

            add("");
            var alone=moves.Where(m=>!m.Advised).ToArray();
            add("ДЕЙСТВИЯ ОПЕРАТОРА БЕЗ СОВЕТА · "+alone.Length);
            foreach(var m in alone)add(m.Clock+"  "+m.Text);

            add("");
            add("ПРЕДУПРЕЖДЕНИЯ");
            add("Другой враг ближе назначенного: случаев "+skill.NearerCount+", щита за это время потеряно "+
                skill.NearerLostPct.ToString("0.0",HoldWords.Ru)+" п.п."+(skill.Hp(skill.NearerLostPct).HasValue?" ("+skill.Hp(skill.NearerLostPct)+" HP)":"")+
                " с учётом восстановления"+(skill.NearerLossUnread>0?", в "+skill.NearerLossUnread+" случаях щит не прочитан":"")+".");
            long start=shots.First().A.At;
            var clock=shots.First().Frame.Utc;
            foreach(var e in events.Where(e=>e.Kind!=Kind.Unread && e.Kind!=Kind.ReadAgain))add(FrameWatch.Clock(clock.AddMilliseconds(e.At-start))+"  "+HoldWords.Event(e));
            add("");
            add("НЕ ПРОЧИТАНО");
            if(skill.Unread.Count==0)add("Прочитано всё.");
            foreach(var x in skill.Unread)add(HoldWords.Part(x.Key)+": всего "+Seconds(x.Value.TotalMs)+", дольше всего подряд "+Seconds(x.Value.LongestMs)+
                ", последняя причина: "+HoldWords.Why(x.Value.Reason));
            return t.ToString();
        }
        static string Capital(string s){return Char.ToUpper(s[0],HoldWords.Ru)+s.Substring(1);}
        static string Reasons(IEnumerable<Shot> part){
            string all=String.Join(", ",part.Where(s=>s.A.Act==Act.None).GroupBy(s=>s.A.Reason).OrderByDescending(g=>g.Count()).Select(g=>HoldWords.Why(g.Key)+" "+g.Count()));
            return all==""?"нет":all;
        }
        // Frames in a row with a distance that is outside or leads there.
        IEnumerable<List<Shot>> Spells(){
            List<Shot> now=null;
            foreach(var s in shots){
                bool away=s.A.DistanceM.HasValue && (s.A.Outside || s.A.Side!=null ||
                    s.A.DistanceM<task.MinM || s.A.DistanceM>task.MaxM);
                if(now!=null && (!s.A.DistanceM.HasValue && s.A.At-now.Last().A.At<=ChaseRule.GapMs))continue;
                if(now!=null && (!away || s.A.At-now.Last().A.At>HoldDistance.SilentMs || s.A.Assignment!=now[0].A.Assignment)){yield return now;now=null;}
                if(!away)continue;
                now=now??new List<Shot>();
                now.Add(s);
            }
            if(now!=null)yield return now;
        }
    }

    // Plain words. The log keeps the codes.
    static class HoldWords
    {
        internal static readonly CultureInfo Ru=CultureInfo.GetCultureInfo("ru-RU");
        static readonly Dictionary<string,string> words=new Dictionary<string,string>{
            {"stale_frame","кадр не новее прежнего"},{"order_expired","срок задания вышел"},{"passport_stale","паспорт устарел"},
            {"passport_main_weapon_missing","в паспорте нет основного оружия"},{"passport_weapon_range_missing","в паспорте нет дальности основного оружия"},
            {"passport_weapon_main_missing","в паспорте не сказано, основное ли это оружие"},{"passport_weapon_loaded_missing","в паспорте не сказано, заряжен ли этот заряд"},
            {"passport_lock_range_missing","в паспорте нет дальности захвата"},{"passport_cruise_missing","в паспорте нет скорости без ускорителя"},
            {"passport_align_missing","в паспорте нет времени разгона в варп"},{"passport_module_missing","в паспорте не сказано про ускоритель"},
            {"passport_module_speed_missing","в паспорте нет скорости с ускорителем"},{"passport_module_slot_missing","в паспорте нет места ускорителя"},
            {"no_target","нет захваченной цели"},{"cards_unread","карточки целей не прочитаны"},{"active_card_unread","не видно, какая карточка активна"},
            {"card_distance_unread","дистанция на карточке не прочитана"},{"overview_unread","Overview не прочитан"},
            {"target_not_in_overview","цели нет в открытой вкладке Overview"},{"target_row_unread","не все дистанции в Overview прочитаны, цель может быть среди них"},{"target_ambiguous","цель не отличить от соседей"},
            {"distance_unread","дистанция не прочитана"},{"closing_unread","сближение не прочитано"},{"speed_unread","скорости не прочитаны"},
            {"inside_corridor","враг в коридоре"},{"returning","враг возвращается в коридор"},{"order_unread","приказ не прочитан"},
            {"order_target_unknown","неясно, на ком стоит приказ"},{"order_range_unread","дистанция приказа не прочитана"},
            {"order_holds","приказа достаточно"},{"module_unread","ускоритель не прочитан"},{"module_running","ускоритель уже работает"},
            {"order_still_turns","корабль ещё идёт к дистанции приказа"},{"taking_effect","прежнее ещё действует"},{"confirm_again","ждёт второго кадра"},{"told","уже сказано"},
            {"no_order_on_target","приказа держать дистанцию на нём нет"},{"order_on_other","приказ стоит на другом враге"},
            {"order_range_outside","дистанция приказа вне коридора"},{"cruise_too_slow","без ускорителя не удержать"},
            {"enemy_faster","он быстрее корабля даже с ускорителем"},{"no_module","он быстрее корабля, а ускорителя нет"},
            {"unread","не прочитано"},{"unknown","неизвестно"},{"capsule","корабль потерян, на экране капсула"},{"hud_unread","HUD не найден"},
            {"dial_unresolved","центр прибора не найден"},{"dividers_unseen","границы дуг не видны"},{"vessel_unknown","корабль не отличить от капсулы"},
            {"covered","закрыт"},{"uneven_edge","граница щита неровная"},{"arc_and_tooltip_disagree","подсказка расходится с дугой"},
            {"shield_scale_unverified","щита меньше 22 %, точный уровень не подтверждён"}};
        static readonly Dictionary<string,string> parts=new Dictionary<string,string>{
            {"overview","Overview"},{"target","назначенная цель"},{"distance","дистанция цели"},{"closing","сближение цели"},{"order","приказ"},
            {"order_target","адресат приказа"},{"order_range","дистанция приказа"},{"own_speed","своя скорость"},{"module","ускоритель"},{"shield","щит"}};
        internal static bool Knows(string code){return words.ContainsKey(code);}
        internal static string Why(string code){string s;return code!=null && words.TryGetValue(code,out s)?s:code;}
        internal static string Part(string code){return parts[code];}
        internal static string Km(int m){return (m/1000.0).ToString(m>=10000?"0.##":"0.0",Ru)+" км";}
        internal static string Module(ShipPassport ship){return ship.Module==ShipPassport.Propulsion.Afterburner?"форсаж":ship.Module==ShipPassport.Propulsion.Mwd?"MWD":"ускоритель";}

        internal static string Limit(HoldDistance.Limit x,HoldDistance.Task task){
            string corridor="Коридор "+Km(task.MinM)+" – "+Km(task.MaxM)+": ";
            string weapon=x.Weapon+", ";
            return x.Reason=="corridor_invalid"?corridor+"дальний край должен быть дальше ближнего хотя бы на 2 км.":
                corridor+(x.Reason=="corridor_beyond_lock"?"дальний край за дальностью захвата, "+Km(x.M.Value):
                x.Reason=="corridor_beyond_weapon"?"дальний край за дальностью оружия: "+weapon+Km(x.M.Value):
                x.Reason=="corridor_beyond_full"?"на дальнем краю оружие работает не в полную силу: "+weapon+"полностью до "+Km(x.M.Value):
                "на ближнем краю оружие работает плохо: "+weapon+"не ближе "+Km(x.M.Value))+".";
        }
        internal static IEnumerable<string> Start(ShipPassport ship,HoldDistance.Task task){
            yield return "Коридор: "+Km(task.MinM)+" – "+Km(task.MaxM)+". Дальность захвата: "+(ship.LockRangeM.HasValue?Km(ship.LockRangeM.Value):"не указана")+".";
            foreach(var w in ship.MainWeapons)
                yield return "Основное оружие по паспорту: "+w.Name+", заряд: "+(w.Charge??"не указан")+", полностью до "+(w.FullM.HasValue?Km(w.FullM.Value):"не указано")+
                    ", предел "+(w.LimitM.HasValue?Km(w.LimitM.Value):"не указан")+(w.MinM>0?", не ближе "+Km(w.MinM.Value):"")+".";
            if(ship.MainWeapons.Any(w=>w.Charge!=null))yield return "Смену заряда программа не видит. Перезарядил другим: останови и запусти с другим паспортом.";
            foreach(var note in task.Notes(ship))yield return "Заметка. "+Limit(note,task);
            string off=HoldDistance.Lacks(ship);
            if(off!=null)yield return "Советы о дистанции выключены: "+Why(off)+".";
            var missing=ship.Missing();
            if(missing.Length>0)yield return "В паспорте не заполнено: "+String.Join(", ",missing)+".";
        }
        internal static string Passport(HoldDistance skill,ShipPassport ship){
            return skill.Passport=="stale"?"устарел, "+(skill.PassportReason=="capsule"?Why("capsule"):skill.PassportReason):
                skill.Passport=="current"?"длины дуг сходятся. Это доказывает пропорцию HP, а не сами числа":
                ship.Checkable?"не сверен, дуги не прочитаны":"не сверен, в паспорте не все HP";
        }
        internal static string Order(HoldDistance.Answer a){
            string range=a.RangeM.HasValue?" "+Km(a.RangeM.Value):", дистанция не прочитана";
            string who=a.OrderOn=="target"?" на назначенном":a.OrderOn=="other"?" на другом":"";
            return a.Order=="E"?"Keep at Range"+range+who:a.Order=="W"?"Orbit"+range+who:a.Order=="Q"?"Approach":
                a.Order=="none"?"нет, корабль стоит":a.Order=="manual"?"ручной курс":a.Order=="other"?"другой":a.Order;
        }
        internal static string Advice(HoldDistance.Answer a,ShipPassport ship){
            string act=a.Act==Act.Keep?"KEEP на назначенном в пределах коридора":a.Act==Act.KeepAndModule?"KEEP на назначенном в пределах коридора и "+Module(ship):
                a.Act==Act.Module?"ВКЛЮЧИТЬ "+Module(ship):"НЕ УДЕРЖАТЬ: ни Keep, ни ускоритель";
            var facts=new List<string>{"враг "+Km(a.DistanceM.Value)+(a.Side=="near"?", слишком близко":", слишком далеко")};
            if(a.ClosingMps>0)facts.Add("сближение "+a.ClosingMps+" м/с");
            else if(a.ClosingMps<0)facts.Add("отходит "+-a.ClosingMps+" м/с");
            if(a.NeedMps.HasValue)facts.Add("нужно до "+a.NeedMps+" м/с");
            return act+": "+Why(a.Reason)+". "+String.Join(", ",facts)+(a.Note==null?"":". Про ускоритель не скажу: "+Why(a.Note));
        }
        internal static string Event(HoldDistance.Event e){
            string loss=e.LostPct.HasValue?"щита потеряно "+e.LostPct.Value.ToString("0.0",Ru)+" п.п."+(e.LostHp.HasValue?" ("+e.LostHp+" HP)":""):"щит не прочитан";
            switch(e.Kind){
                case Kind.Assigned:return "Назначен враг №"+e.Count+": "+(e.Reason=="start"?"активная карточка в начале":e.Reason=="operator"?"оператор сделал активной эту карточку":
                    e.Reason=="after_loss"?"карточек стало меньше, эту клиент мог выбрать сам":"карточки сменились, кто выбрал, не видно");
                case Kind.TargetLost:return "Враг №"+e.Count+" пропал из захвата";
                case Kind.NearerEnemy:return "ДРУГОЙ ВРАГ БЛИЖЕ: "+(e.Structure?"сооружение, ":"")+Km(e.DistanceM.Value)+", назначенный "+Km(e.TargetM.Value)+". Цель не меняю, случай "+e.Count;
                case Kind.NearerOver:return "Ближе назначенного никого, случай "+e.Count+": "+(e.ForMs.Value/1000.0).ToString("0.0",Ru)+" с, "+loss;
                case Kind.ShieldShort:return "ПОРА УХОДИТЬ: щита "+e.ShieldPct.Value.ToString("0.0",Ru)+" %, хватит не больше чем на "+e.LeftS+" с";
                case Kind.Unread:return "Не читается "+Part(e.Part)+": "+Why(e.Reason);
                case Kind.ReadAgain:return "Снова читается "+Part(e.Part)+", не было "+(e.ForMs.Value/1000.0).ToString("0.0",Ru)+" с";
                case Kind.PassportCurrent:return "Паспорт сошёлся с дугами HUD";
                default:return "ПАСПОРТ УСТАРЕЛ, советы о дистанции выключены: "+(e.Reason=="capsule"?Why("capsule"):e.Reason);
            }
        }
    }
}
