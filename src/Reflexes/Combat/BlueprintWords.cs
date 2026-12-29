using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Act=EveOS.Blueprint.Act;
using Module=EveOS.Blueprint.Module;
using Rule=EveOS.Blueprint.Rule;
using Signal=EveOS.Blueprint.Signal;
using View=EveOS.BlueprintSight.View;

namespace EveOS
{
    // Plain words. The files keep the codes.
    static class BlueprintWords
    {
        internal static readonly CultureInfo Ru=CultureInfo.GetCultureInfo("ru-RU");
        static readonly Dictionary<string,string> names=new Dictionary<string,string>{
            {"target_distance_m","дистанция до цели"},{"target_closing_mps","сближение с целью"},{"target_velocity_mps","скорость цели"},{"own_speed_mps","своя скорость"},
            {"shield_pct","щит"},{"shield_time_left_s","запас щита по времени"},{"capacitor_pct","конденсатор"},{"seconds_since_order","после приказа прошло"},
            {"order_active","приказ чертежа на цели"},{"mwd_or_ab_active","ускоритель"},{"scrambler_active","скрамблер"},{"web_active","сетка"},{"weapon_active","оружие"},
            {"nearer_enemy","другой враг ближе цели"},{"enemies_in_overview","врагов в Overview"}};
        // Why something was not done, or who chose the target.
        static readonly Dictionary<string,string> words=new Dictionary<string,string>{
            {"stale_frame","кадр не новее прежнего"},{"holding","условия держатся ещё слишком мало"},{"cooldown","пауза после прошлого срабатывания"},
            {"not_made","прошлая попытка не дошла до нажатия, повторю"},
            {"no_subject","нет назначенной цели"},{"no_target","нет захваченной цели"},{"effect_unread","не прочитано, сделано ли это уже"},{"already","это уже сделано"},
            {"unconfirmed","прошлый жест ещё не подтверждён на экране, жду"},{"gesture_running","ещё идёт прошлый жест"},{"press_open","клавиша этого модуля уже нажата, жду его на экране"},
            {"setting_outside_corridor","уставка клиента вне коридора чертежа"},{"time_over","время наблюдения вышло"},{"capsule","корабль потерян, на экране капсула"},
            {"passport_stale","паспорт не сошёлся с HUD"},{"cards_unread","карточки целей не прочитаны"},{"active_card_unread","не видно, какая карточка активна"},
            {"card_distance_unread","дистанция на карточке не прочитана"},{"target_unproven","жду, пропала прежняя цель или активна другая"},{"no_rule_applies","ни одно правило не подошло"},
            {"start","первая активная карточка"},{"operator","пилот выбрал другую карточку"},{"after_loss","прежняя карточка пропала"},{"next_locked","прежней цели больше нет, веду следующую захваченную"},
            {"again","одного врага больше нет, не видно, та же ли это цель, даю всё заново"},
            {"unclear","после перерыва не видно, что это прежняя цель"},{"target_lost","цели больше нет в захвате"}};
        static readonly HashSet<string> guards=new HashSet<string>{"no_subject","no_target","effect_unread","unconfirmed","gesture_running","press_open","setting_outside_corridor",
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
            return m==Module.Scrambler?"СКРАМБЛЕР":m==Module.Web?"СЕТКУ":m==Module.Weapon?"ОРУЖИЕ":ship.Module==ShipPassport.Propulsion.Afterburner?"ФОРСАЖ":ship.Module==ShipPassport.Propulsion.Mwd?"MWD":"УСКОРИТЕЛЬ";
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
            if(b.Ambush!=null)yield return "Засада: сам захватывает врагов на вкладке Targets не дальше "+km(b.Ambush.WithinM)+". Почему: "+b.Ambush.Why;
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
            {"no_such_module","на корабле нет такого модуля"},{"fire_needs_ambush","открывать огонь рефлексу можно только в засаде, а раздела ambush в чертеже нет"},{"bad_time","время вне разумных пределов, секунды"},{"not_binary","это показание бывает только 0 или 1, сравнивать через =="},
            {"exact_number","точного равенства с числом на экране не бывает, нужна граница"},{"out_of_bounds","такого числа у этого показания не бывает"},
            {"below_readable","так низко программа это показание не различает"},{"count_not_complete","видны не все враги, поэтому «меньше» доказать нельзя, можно только «не меньше»"},
            {"never_true","условия противоречат друг другу, правило не сработает никогда"},{"target_beyond_lock","цель так далеко не удержать в захвате: правило / захват"},
            {"changes_nothing","правило требует, чтобы сделанное уже было сделано"},{"beyond_module","модуль так далеко не достаёт, нужна верхняя граница дистанции: правило / модуль"},
            {"rules_in_circle","эти правила по кругу включали бы и выключали одно и то же"},{"too_complex","правила слишком сложны, чтобы проверить их на круг"},
            {"ship_not_compared","в паспорте нет имени корабля, проверь сам, что чертёж для него"},{"beyond_full_range","на дальнем краю оружие работает не в полную силу"},
            {"below_minimum_range","на ближнем краю оружие работает плохо"}};
        internal static string Refuse(Blueprint.Refusal r){
            return Capital(refusals[r.Code])+(r.Detail==null?"":": "+r.Detail)+". Место: "+r.Where+". ["+r.Code+"]";
        }
    }
}
