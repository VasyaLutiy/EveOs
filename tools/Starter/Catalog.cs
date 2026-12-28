using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace EveOS.Starter
{
    // Only catalog entries can become shell commands. Search strings and presentation text never do.
    internal sealed class Choice
    {
        public string Title { get; private set; }
        public string Args { get; private set; }
        public string Check { get; private set; }
        public bool Terminal { get; private set; }
        public string Action { get; private set; }
        internal Choice(string title, string args, string check, bool terminal, string action)
        {
            Title=title; Args=args; Check=check; Terminal=terminal; Action=action;
        }
    }

    internal sealed class Runner
    {
        public string Group { get; private set; }
        public string Name { get; private set; }
        public string Title { get; private set; }
        public string Note { get; private set; }
        public string Script { get { return @"cmd_runners\"+Group+@"\"+Name+".cmd"; } }
        public Choice[] Options { get; private set; }
        internal Runner(string group,string name,string title,string note,params Choice[] options)
        {
            Group=group; Name=name; Title=title; Note=note; Options=options;
        }
        internal string Command(Choice mode,bool check)
        {
            if(!Options.Contains(mode))throw new ArgumentException("Неизвестный вариант запуска");
            string args=check ? mode.Check : mode.Args;
            if(args==null || !Regex.IsMatch(args,@"\A[A-Za-z0-9 +\-]*\z") ||
                !Regex.IsMatch(Script,@"\Acmd_runners\\[a-z]+\\[A-Za-z0-9\-]+\.cmd\z"))
                throw new ArgumentException("Недопустимая команда");
            return @".\"+Script+(args.Length==0?"":" "+args);
        }
    }

    internal static class Catalog
    {
        // Keep the running updater independent of files replaced by git during step 1.
        internal static ProcessStartInfo UpdateDev(string root)
        {
            string script;
            using(var reader=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("Update-Dev.ps1")))
                script=reader.ReadToEnd();
            var shell=Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe");
            var info=new ProcessStartInfo(shell){
                WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8,
                Arguments="-NoProfile -NonInteractive -ExecutionPolicy Bypass -OutputFormat Text -EncodedCommand "+
                    Convert.ToBase64String(Encoding.Unicode.GetBytes(script))
            };
            foreach(var key in new[]{"GIT_DIR","GIT_WORK_TREE","GIT_INDEX_FILE","GIT_COMMON_DIR"})
                info.EnvironmentVariables.Remove(key);
            return info;
        }

        static Choice Run(string label,string args="",string check="check")
        {
            return new Choice(label,args,check,true,"Запустить");
        }
        static Choice Job(string label,string args="",string check=null,string action="Выполнить")
        {
            return new Choice(label,args,check,false,action);
        }
        static Choice Trial(string scope,string label)
        {
            string args="--debug --reflex-"+scope;
            return Run(label,args,args+" check");
        }
        static Runner Build(string name,string label,string note)
        {
            return new Runner("build",name,label,note,Job("Сборка x64","",null,"Собрать"));
        }
        static Runner Test(string name,string label,string note,params Choice[] extra)
        {
            return new Runner("tests",name,label,note,new[]{Job("Основной набор")}.Concat(extra).ToArray());
        }
        static Runner Lab(string name,string label,string note)
        {
            return new Runner("lab",name,label,note,Run("Открыть в Codex"));
        }

        internal static Runner[] Get()
        {
            string today=DateTime.Today.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
            string week=DateTime.Today.AddDays(-6).ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
            return new[] {
                new Runner("pilot","Start-Astra-Mouse","Новая сессия","Чистый диалог с Малой в EveElite. Диагностика включена. Пилот получает доступ к управлению EVE и ждёт поручения. «Бой с рефлексом» на всю сессию разрешает рефлексу вести корабль по чертежу, когда Малая его поручит. EveOS будит Малую сообщениями о враге и о выходе из варпа. «Прежний запуск» работает без них.",
                    Run("Обычный полёт","--debug","--debug check"),
                    Run("Бой с рефлексом","--debug --blueprint","--debug --blueprint check"),
                    Run("Обычный полёт  ·  прежний запуск","--debug --direct","--debug --direct check"),
                    Run("Бой с рефлексом  ·  прежний запуск","--debug --blueprint --direct","--debug --blueprint --direct check"),
                    Run("Shadow 03  ·  профиль наблюдения","--debug --shadow-03","--debug --shadow-03 check"),
                    Run("Motion 11D-2  ·  Huge HUD","--debug --motion-11d-2","--debug --motion-11d-2 check")),
                new Runner("pilot","Resume-Astra-Mouse","Продолжить сессию","Открывает закреплённый диалог Малой с доступом к EVE. «Бой с рефлексом» до закрытия окна разрешает рефлексу вести корабль по чертежу, когда Малая его поручит. Разовые испытания «Одна цель» и «Группа NPC» — прежний рефлекс, на Huge он недоступен.",
                    Run("С диагностикой","--debug","--debug check"),
                    Run("Бой с рефлексом","--debug --blueprint","--debug --blueprint check"),
                    Run("Без диагностики"),
                    Run("Прежний запуск","--debug --direct","--debug --direct check"),
                    Trial("Combat15","Одна цель  ·  15 с"),Trial("Combat120","Одна цель  ·  120 с"),
                    Trial("PvE120","Группа NPC  ·  120 с"),Trial("Combat15+MWD","Одна цель + MWD  ·  15 с"),
                    Trial("Combat120+MWD","Одна цель + MWD  ·  120 с"),Trial("PvE120+MWD","Группа NPC + MWD  ·  120 с")),

                new Runner("flight","Run-Flight","Flight","Служба управления миссией. Локальный канал Command и полёт через Telegram требуют свободного канала ввода. Для модельного хода проверь совместимость CLI.",
                    Job("Просмотреть разрешения","--permissions"),Job("Проверить шаблоны","--prompts"),
                    Job("Проверить канал ввода","--check"),Run("Локальная служба Command","--command","--check"),
                    Run("Первый полёт через Telegram","--first-flight","--check"),
                    Run("Снять блокировку после осмотра","--recover",null)),
                new Runner("flight","Run-Senior","Старшая","Служба Старшей, проверка ролей и сборка редактора навыков. Привязка и запуск Telegram выполняются в отдельной консоли.",
                    Job("Права и навыки","--permissions"),Job("Проверить роли","--roles-test"),
                    Job("Проверить события","--event-test"),Job("Собрать EveOS Skills","--build-skills"),
                    Run("Привязать Telegram","--setup",null),Run("Запустить Telegram","--start","--permissions")),
                new Runner("flight","Run-Pilot","Тренажёр пилота","Виртуальная панель. Режимы с моделью используют Codex. Офлайн-тест не вызывает модель.",
                    Job("Офлайн-тест","--test"),Job("Только сборка","--build-only"),
                    Job("Проверить CLI","--check"),Job("Проверить изоляцию","--isolation"),Run("Сценарий DOCK","--run DOCK","--check"),
                    Run("Сценарий UNDOCK","--run UNDOCK","--check"),Run("Проверка с моделью","--verify","--check")),
                new Runner("flight","Show-Reflex","Показ рефлекса","Рефлекс сам летит минуту по чертежу, без Малой. Начнёт только после слова SHOW в своём окне, остановится от движения мыши. Берёт .local\\ships\\current.json и .local\\blueprints\\current.json. Окно DirectPilot сначала закрой.",
                    Run("Одна минута","--ship current --blueprint current","--ship current --blueprint current --check")),

                new Runner("observe","Diagnostics","Диагностика","Локальные журналы EveOS. Сводка последних ошибок читается из error.log. Для разбора вызовов нужен собранный модуль Mouse.",
                    Job("Последние 20 ошибок","errors",null,"Показать"),Job("Сводка вызовов","",null,"Показать")),
                new Runner("observe","Start-Combat-Shadow","Combat Shadow","Запись через локальный MCP без ввода. Проверка читает каталог сервера. Запись требует подготовленного окна EVE.",
                    Job("Обычное наблюдение  ·  60 с","-Seconds 60","-Check","Записать"),
                    Job("Motion  ·  60 с","-Motion -Seconds 60","-Motion -Check","Записать"),
                    Job("Motion  ·  120 с","-Motion -Seconds 120","-Motion -Check","Записать")),
                new Runner("observe","Start-HUD-Recorder","Самописец HUD","Записывает приборы через локальный сервер захвата. Результаты хранятся в папке Logs\\HUD.",
                    Job("30 секунд","30","--check","Записать"),Job("1 минута","60","--check","Записать"),
                    Job("2 минуты","120","--check","Записать"),Job("5 минут","300","--check","Записать")),
                new Runner("observe","Watch-Chase","Правило преследования","Оператор летит сам, программа пишет, что и когда предложило бы правило. Предел 30 км. Ввода в игру нет.",
                    Run("5 минут","--seconds 300","--check"),Run("15 минут","--seconds 900","--check")),
                new Runner("observe","Watch-Hold","Держать дистанцию","Оператор летит сам, программа советует, как удержать назначенного врага в коридоре, и пишет отчёт для разбора. Паспорт корабля берёт из .local\\ships\\current.json. Ввода в игру нет.",
                    Run("12–20 км  ·  5 минут","--ship current --min 12 --max 20 --seconds 300","--ship current --min 12 --max 20 --check"),
                    Run("20–30 км  ·  5 минут","--ship current --min 20 --max 30 --seconds 300","--ship current --min 20 --max 30 --check")),
                new Runner("observe","Watch-Blueprint","Чертёж боя","Оператор летит сам, программа пишет, что и когда сделал бы рефлекс по чертежу. Берёт .local\\ships\\current.json и .local\\blueprints\\current.json. Ввода в игру нет.",
                    Run("5 минут","--ship current --blueprint current --seconds 300","--ship current --blueprint current --check")),
                new Runner("observe","Check-Shield","Сверка щита","Сравнивает щит на последней записи самописца HUD с журналом боя игры. Без подключения к клиенту.",
                    Job("Последняя запись HUD","",null,"Сверить")),

                new Runner("lab","Run-Motion11","Motion 11","Изолированный стенд Codex для проверки распознавания манёвра. Игра не подключается.",
                    Run("Скрытый сценарий"),Run("Подтверждение","confirmed","check confirmed"),Run("Конфликт","conflict","check conflict")),
                Lab("Run-Motion11C","Motion 11C","Закреплённый конфликт на стенде Motion 11."),
                Lab("Codex-EveOS","Демо Codex","Новый диалог с виртуальным устройством. Сначала собери базовый модуль EveOS."),
                Lab("Resume-Astra-EveOS","Продолжить демо","Существующий диалог с виртуальным устройством EveOS."),
                Lab("Resume-Astra-Capture","Захват окна","Профиль Capture. Доступ к снимкам окна EVE без ввода."),
                Lab("Resume-Astra-Pointer","Перемещение курсора","Профиль Pointer с доступом к реальному курсору."),
                Lab("Resume-Astra-Hover","Наведение","Профиль Hover. Доступ к наведению реального курсора без кликов."),
                Lab("Resume-Astra-Click","Клики","Профиль Click с доступом к реальным кликам мышью."),
                Lab("Run-Pointer-Test","Тест перемещения","Перемещает реальный курсор после подтверждения в терминале."),
                Lab("Run-Hover-Test","Тест наведения","Проверка подсказки на станции. После подтверждения в терминале двигается реальный курсор."),

                Build("build-pilot","DirectPilot","Сервер пилота и Combat Reflex для интерактивного Codex."),
                Build("build-mouse","Mouse и диагностика","Основной сервер мыши и консоль разбора журналов."),
                Build("build-navigator","Navigator","Навигация, Atlas и данные небесных объектов."),
                Build("build-command","Command","Клиент локальной службы управления миссией."),
                Build("build-observe","Observe","Сервер наблюдения для полётной службы."),
                Build("build","Базовый EveOS","Демонстрационный сервер и CaptureCheck."),
                Build("build-capture","Capture","Профиль захвата окна."),
                Build("build-hud-recorder","Самописец HUD","Модуль захвата и консоль записи HUD."),
                Build("build-pointer","Pointer","Профиль перемещения курсора."),
                Build("build-hover","Hover","Профиль наведения курсора."),
                Build("build-click","Click","Профиль кликов мышью."),

                Test("test","Базовые проверки","Сборка EveOS и запуск Smoke."),
                Test("test-control","Управление","Проверки полномочий и управления на стенде."),
                Test("test-drone","Дроны","Проверки распознавания дронов и поведения рефлекса."),
                Test("test-hud-recorder","Самописец HUD","Проверки записи HUD."),
                Test("test-navigator","Navigator","Проверки навигационного модуля."),
                Test("test-telemetry","Телеметрия","Проверки HUD и настроек корабля.",Job("Огромный HUD","--huge"),Job("Профиль","--profile")),

                new Runner("engineering","Resume-EveOS","Инженерная сессия","Закреплённый инженерный диалог Codex в корне проекта с сервером Mouse.",
                    Run("Обычный режим"),Run("С диагностикой","--debug","--debug check")),
                new Runner("engineering","Resume-EveOS-Flight-Test","Сравнение Flight","Инженерный диалог сравнения с включённой диагностикой.",Run("Продолжить диалог")),

                new Runner("research","Research","Отчёт полётов","Локальный анализ журналов и записей сессии. Для своего интервала укажи две даты в командной строке.",
                    Job("Сегодня",today+" "+today),Job("Последние 7 дней",week+" "+today),Job("Исходный интервал отчёта")),
                new Runner("research","Research-Replay","Повтор записей","Сборка ReplayPixels и автономная проверка записанных данных на Python.",
                    Job("Собрать и воспроизвести"))
            };
        }
    }
}
