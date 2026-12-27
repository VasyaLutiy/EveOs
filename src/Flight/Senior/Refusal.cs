using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Text.RegularExpressions;

namespace EveOS
{
    // One short code per refusal. The same code goes to control.log, to the local
    // conversation log and, with a plain sentence, to the operator's phone.
    static class Refusal
    {
        internal static string Code(Exception error)
        {
            var group=error as AggregateException;
            if(group!=null) error=group.Flatten().InnerException;
            if(error==null) return "internal_error";
            if(error is Prompts.PromptError) return "prompt_unreadable";
            if(error is OperationCanceledException) return FromText(error.Message)??"cancelled";
            var phone=error as TelegramFailure;
            if(phone!=null) return phone.Code==0?"telegram_offline":"telegram_"+phone.Code;
            string known=FromText(error.Message);
            if(known!=null) return known;
            if(error is TimeoutException) return "timeout";
            if(error is Win32Exception) return "win32_error";
            if(error is FileNotFoundException) return "file_missing";
            if(error is UnauthorizedAccessException) return "access_denied";
            if(error is IOException) return "io_error";
            if(error is ArgumentException) return "invalid_json";
            return "internal_error";
        }
        // Only fixed labels pass. Free text of a library or of Codex never becomes a code.
        static string FromText(string text)
        {
            string safe=CallTrace.SafeReason(text);
            if(safe!=null) return safe;
            if(String.IsNullOrEmpty(text)) return null;
            if(Regex.IsMatch(text,@"\A[a-z_]{1,60}\z")) return text;
            if(text.StartsWith("unexpected_item_",StringComparison.Ordinal)) return "unexpected_item";
            if(Regex.IsMatch(text,@"\A[a-z]+(?:/[a-zA-Z]+)+ failed ")) return "codex_request_failed";
            var first=Regex.Match(text,@"\A([a-z]+(?:_[a-z]+)+|timeout) ");
            return first.Success?first.Groups[1].Value:null;
        }
        // A failed Codex turn names its cause in a closed list. Its free message stays out.
        internal static string Turn(object codexErrorInfo,string otherwise)
        {
            switch(codexErrorInfo as string) {
                case "usageLimitExceeded": case "sessionBudgetExceeded": case "rateLimitExceeded": return "usage_limit";
                case "serverOverloaded": case "internalServerError": case "policyCapacityUnavailable": return "codex_overloaded";
                case "unauthorized": return "codex_login";
                case "modelNotFound": return "model_unavailable";
                case "contextWindowExceeded": return "context_full";
                default: return otherwise;
            }
        }
        static readonly Dictionary<string,string> Texts=Table(
            "timeout","Codex не ответил вовремя.",
            "capture_timeout","Снимок окна EVE не пришёл вовремя.",
            "cancelled","Запрос отменён.",
            "senior_incomplete","Codex прервал ответ раньше конца.",
            "turn_failed","Codex прервал ход Малой.",
            "usage_limit","Исчерпан лимит Codex в ChatGPT. Подожди его обновления.",
            "codex_overloaded","Серверы Codex перегружены. Попробуй позже.",
            "codex_login","Codex не принял вход в ChatGPT. Проверь его на компьютере.",
            "model_unavailable","Codex не нашёл нужную модель.",
            "context_full","Разговор не поместился в память модели.",
            "app_server_start app_server_closed codex_request_failed unexpected_response unexpected_server_request",
                "Связь с Codex на компьютере оборвалась.",
            "win32_error file_missing","На компьютере не запустилась нужная программа или не найден её файл.",
            "access_denied io_error","Не удалось прочитать или записать файл на компьютере.",
            "model_changed","Codex подставил другую модель.",
            "senior_tool_blocked unexpected_item unexpected_dynamic_tool unexpected_namespace forbidden_server_request",
                "Модель попросила закрытый для неё инструмент.",
            "invalid_label","Часть названий не прочитана. В них необычные символы.",
            "station_unverified","Модель назвала станцию, хотя корабль не в ангаре.",
            "missing_observation invalid_observation invalid_report invalid_json unexpected_field invalid_decision "+
                "invalid_mission_report invalid_mission_note mission_incomplete missing_result incomplete_result",
                "Ответ модели не подошёл по форме.",
            "invalid_reply invalid_order invalid_question invalid_skills","Старшая составила ответ, который не прошёл проверку.",
            "unverified_done","Малая сообщила об успехе, но свежего кадра с результатом нет.",
            "reply_unavailable","Готовый ответ слишком длинный или похож на ключ доступа.",
            "capture_refused capture_blocks capture_server_mismatch capture_tools_mismatch wrong_capture_mode invalid_mcp_response untrusted_frame bad_jpeg",
                "Программа захвата вернула непригодный снимок.",
            "window_changed client_changed focus_or_geometry_changed","Окно EVE сменило размер, место или фокус.",
            "wrong_foreground_client inactive_client no_foreground_window focus_unavailable focus_unverified","EVE не в фокусе.",
            "client_unavailable missing_or_ambiguous_client missing_or_ambiguous_eve no_matching_window ambiguous_client",
                "Окно EVE не найдено или их несколько.",
            "input_host_busy","Ввод занят отдельным сервером EveOS. Закрой отдельную сессию пилота.",
            "input_host_locked desktop_locked locked","Действует аварийная блокировка. Осмотри игру и сними её на компьютере.",
            "pointer_moved","Координаты курсора изменились. Жест не повторяю.",
            "point_obstructed","Точка перекрыта другим окном. Жест не повторяю.",
            "cursor_unavailable","Не удалось прочитать координаты курсора. Жест не повторяю.",
            "operator_input mouse_button_held","Замечено движение или нажатие оператора.",
            "operator_stop","Остановлено по команде оператора.",
            "takeover","Управление взял оператор.",
            "connection_lost telegram_offline","Пропала связь с Telegram.",
            "permit_revoked link_expired order_revoked flight_revoked not_armed",
                "Допуск отозван. Telegram молчал дольше 5 с или остановка нажата на компьютере.",
            "service_stopping console_closed","Служба завершается.",
            "control_timeout mission_deadline","Вышло время поручения.",
            "pilot_blocked","Малая остановилась сама.",
            "pilot_uncertain","Малая не уверена в результате.",
            "no_result","Малая не прислала итог.",
            "message_expired","Сообщение пришло слишком поздно.",
            "message_stale","Обстановка изменилась, пока готовился ответ.",
            "message_not_text","Понимаю только обычный текст.",
            "message_unsafe","Сообщение длиннее 2400 знаков или похоже на ключ доступа.",
            "chat_busy","Предыдущие ответы ещё готовятся.",
            "observe_disabled dispatch_disabled","Это отключено в permissions.json.",
            "observe_busy flight_busy","Малая или служба сейчас заняты.",
            "flight_used","Прошлый допуск ещё не закрыт.",
            "flight_before_close","Команда отправлена до завершения прошлого вылета.",
            "flight_not_admitted","Приказ устарел или ввод сейчас закрыт.",
            "telegram_401","Telegram не принял токен бота.",
            "telegram_403","Бот не может писать в этот чат.",
            "telegram_409","У бота есть другой получатель сообщений.",
            "telegram_429","Telegram просит писать реже.");
        static Dictionary<string,string> Table(params string[] rows)
        {
            var result=new Dictionary<string,string>(StringComparer.Ordinal);
            for(int i=0;i<rows.Length;i+=2)
                foreach(string code in rows[i].Split(' ')) result.Add(code,rows[i+1]);
            return result;
        }
        internal static string Explain(string code)
        {
            string text;
            return Texts.TryGetValue(code,out text)?text:"Подробности — в журнале на компьютере.";
        }
        internal static string Explain(Exception error,string code)
        {
            var group=error as AggregateException;
            if(group!=null) error=group.Flatten().InnerException;
            var cli=error as PilotProgram.UnsupportedCli;
            if(cli!=null) return cli.Detail;
            var prompt=error as Prompts.PromptError;
            if(prompt!=null) return "Не удалось прочитать pilot-control/prompts/"+prompt.FileName+". Проверь файл и кодировку UTF-8.";
            return Explain(code);
        }
        internal static string Tail(string code) { return " Код "+code+"."; }
    }
}
