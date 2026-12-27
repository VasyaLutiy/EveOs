using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // Single event loop owns the card, version, delivery queue and encrypted checkpoints.
    sealed partial class Director
    {
        readonly Profile p;
        readonly Action<Profile> save;
        readonly Func<string,Intent> brain;
        readonly Func<string,CancellationToken,Intent> liveBrain;
        readonly Action<PanelLink,string> fly;
        readonly Func<CancellationToken,string,EveObservation> inspect;
        readonly FlightPermit permit;
        readonly Action<string> trace;
        internal bool ShutdownRequested { get; private set; }
        string flightReport;
        PilotReports.Snapshot lastPilotReport;
        long finalSeen;
        Task<EveObservation> observation;
        CancellationTokenSource stopLook;
        EveObservation lastLook;
        readonly Queue<string> outgoing=new Queue<string>();
        readonly Queue<ChatJob> chat=new Queue<ChatJob>();
        sealed class ChatJob
        {
            internal OperatorInbox.Ticket Sender;
            internal long Revision,Date;
            internal string Text;
            internal Task<Intent> Task;
            internal readonly CancellationTokenSource Cancel=new CancellationTokenSource();
        }
        PanelLink link;
        Task flight;
        string target,next;
        bool manual,offline,alert,locked;
        long since,demo,nextDate,lastFlightClosed;
        internal Director(Profile profile,Action<Profile> persist,Func<string,Intent> think,
            Action<PanelLink,string> launch,long started,Func<CancellationToken,string,EveObservation> look=null,FlightPermit live=null,
            Action<string> diagnostics=null,Func<string,CancellationToken,Intent> cancellable=null)
        {
            p=profile; save=persist;brain=think;fly=launch;since=started;
            liveBrain=cancellable;
            inspect=look;permit=live;trace=diagnostics??(_=>{});
            if(p.Mission!=null) p.Mission.Restore();
            locked=p.Locked;
            bool pending=p.Mission!=null && (p.Mission.State=="UNDOCK" || p.Mission.State=="DOCK");
            if(p.Running || pending) {
                if(pending) p.Mission.Add("uncertain",started);
                locked=p.Locked=true;
                p.Running=false;p.Pending=true;p.Revision++;
                p.Fact="Перезапуск во время этапа. Исход неизвестен. Повтора не будет. Сбросить тренажёр — /end.";
                p.Observed=0;save(p);
            }
        }
        internal bool Busy { get { return flight!=null || observation!=null || chat.Count!=0; } }
        internal bool HasOutput { get { return outgoing.Count>0; } }
        internal string Pop() { return outgoing.Dequeue(); }
        // Local text of the conversation. Only the event loop writes it.
        internal ConversationLog Talk {get;set;}
        void Log(string who,string text) { if(Talk!=null) Talk.Write(who,text); }
        void Say(string text)
        {
            ReplyTo(replyTo,text);
        }
        void SayTelegram(string text)
        {
            if(offline) {Log("СТАРШАЯ · не отправлено, нет связи",text);return;}
            if(!Telegram.Safe(text) || text.Contains(p.Token)) {
                // A silent drop would look like a hang on the phone.
                trace("reply_unavailable");Log("ОТКАЗ","reply_unavailable");
                text="Ответ не отправлен. "+Refusal.Explain("reply_unavailable")+Refusal.Tail("reply_unavailable");
            }
            Log("СТАРШАЯ",text);
            outgoing.Enqueue(text);
        }
        void Record(string fact,long seen)
        {
            p.Fact=fact;p.Observed=seen;save(p);
        }
        internal string Status(long now)
        {
            if(permit!=null) {
                string mode=permit.Owner.Mode==ControlMode.Locked?"Аварийная блокировка.":
                    permit.Manual?"Управление у оператора.":
                    permit.Revoked?"Допуск отозван.":permit.Used?"Малая выполняет поручение.":
                    RolePolicy.Current.Dispatch?"Жду поручение.":RolePolicy.Current.Flight?"Жду новый приказ /flight из ангара.":"Полётные поручения отключены.";
                string detail;
                if(link!=null) {
                    var report=link.Reports.Last;
                    detail=report==null?"Первого доклада ещё нет.":report.Status(now);
                } else if(lastLook!=null) detail=lastLook.Status(now);
                else if(flightReport!=null) {
                    detail=flightReport;
                    if(lastPilotReport!=null) detail+=" "+lastPilotReport.Status(now);
                    else if(finalSeen>0) detail+=" Наблюдение "+Math.Max(0,now-finalSeen)+" с назад.";
                } else detail="Доклада пока нет.";
                return "EVE · "+mode+" "+detail;
            }
            string control=locked?"блокировка":link!=null?(link.Stopping?"остановка":link.Attached?"Малая":"подготовка"):
                manual?"оператор":"пауза";
            long seen=p.Observed;
            string fact=p.Fact;
            if(link!=null) {
                long ticks=Interlocked.Read(ref link.Seen);
                seen=ticks==0?0:(ticks-new DateTime(1970,1,1).Ticks)/TimeSpan.TicksPerSecond;
                fact=target+". "+link.Fact;
            }
            return (observation!=null?"Проверяю EVE без ввода.\n":lastLook!=null?lastLook.Status(now)+"\n":
                inspect!=null?"EVE · Нет наблюдения. Для одного снимка напиши «Проверь EVE» или /eve.\n":"")+
                "Тренажёр. Управление — "+control+". "+fact+(seen>0?" Наблюдению "+Math.Max(0,now-seen)+" с.":"")+
                (p.Mission==null?"":p.Mission.Summary(now))+
                (alert?" Учебная угроза активна.":"");
        }
        string Context(string text,long now)
        {
            // Whitelist text. Never serialize the binding or a PilotRpc response.
            return Json.Encode(new {card=Status(now),pilotActive=permit!=null && link!=null,
                assignment=link==null?null:link.MissionOrder,preference=p.Preference,recent=p.Recent,current=text});
        }
        void Remember(string value)
        {
            p.Recent.Add(value);
            while(p.Recent.Count>8) p.Recent.RemoveAt(0);
        }
        internal void Lost()
        {
            if(offline) return;
            offline=true;p.Pending=true;outgoing.Clear();demo=0;
            Log("СЛУЖБА","Пропала связь с Telegram. Последние ответы могли не дойти.");
            commandEpoch=Guid.NewGuid().ToString("N");
            Halt(false,"connection_lost");
            save(p);
        }
        internal void Online(long now)
        {
            if(offline) { since=now;offline=false; }
            if(p.Pending) {
                p.Pending=false;save(p);
                Say("Связь восстановлена. "+Status(now));
            }
        }
        // The first cause wins: later ones only repeat a stop that has already happened.
        string stopCode;
        internal void Halt(bool takeover,string code=null)
        {
            if(stopCode==null) stopCode=code??(takeover?"takeover":"operator_stop");
            foreach(var job in chat) job.Cancel.Cancel();
            next=null;
            if(permit!=null) permit.Stop(takeover);
            if(stopLook!=null) stopLook.Cancel();
            if(link!=null) link.Stop();
            CancelQuestion();
            if(Events!=null)Events.Revoke(offline?"connection_lost":takeover?"takeover":"stop",true);
            EndReview();
            p.Revision++;manual=takeover;
            save(p);
        }
        void Order(string goal,long now)
        {
            if(permit!=null) { Say(Status(now));return; }
            if(observation!=null) { Say("Дождись окончания проверки EVE.");return; }
            if(p.Mission!=null) { Say("Открыта учебная миссия. Проверь /status. Для выхода из неё — /end.");return; }
            if(locked || offline || alert) { Say("Сейчас запуск заблокирован.");return; }
            if(link!=null && target==goal && !link.Stopping) { Say(Status(now));return; }
            if(flight!=null) {
                Halt(false);
                next=goal;nextDate=now;
                Say("Отзываю старое поручение. Новая цель на тренажёре — "+goal+".");
                return;
            }
            Start(goal,null);
        }
        void Exercise(string command,long now)
        {
            if(permit!=null) { Say("Тренажёр в этом режиме отключён.");return; }
            if(observation!=null) { Say("Дождись окончания проверки EVE.");return; }
            if(flight!=null) { Say("Сначала дождись остановки Малой или отправь /stop.");return; }
            if(command=="/end") {
                if(p.Mission==null && !locked) { Say("Учебная миссия не открыта.");return; }
                p.Mission=null;locked=p.Locked=false;manual=false;p.Revision++;
                Record("Учебная миссия закрыта. Виртуальная панель сброшена.",0);
                Say(p.Fact);return;
            }
            if(locked || offline || alert || demo!=0) { Say("Сейчас тренажёр заблокирован. Проверь /status.");return; }
            if(command=="/mission") {
                if(p.Mission!=null) { Say(Status(now));return; }
                p.Mission=new Mission();
                Start("UNDOCK",p.Mission.Begin("UNDOCK",now));return;
            }
            if(p.Mission==null || p.Mission.State!="manual") { Say("Передача сейчас недоступна. Проверь /status.");return; }
            if(command=="/return") { Start("DOCK",p.Mission.Begin("DOCK",now));return; }
            var position=command.Substring(6).ToUpperInvariant();
            p.Mission.Add("move",now,position);manual=true;p.Revision++;
            Record("Ручное перемещение на стенде — "+position+". Малая ещё не проверяла положение.",0);
            Say(p.Fact+" Передать управление новому пилоту — /return.");
        }
        void Start(string goal,RoutePanel route)
        {
            manual=false;target=goal;
            p.Revision++;p.Running=true;
            Record("Подготовка "+goal+".",0);
            var current=link=new PanelLink{Route=route};
            flight=Task.Run(()=>fly(current,goal));
            Say(route==null?"Приняла. Тренажёр, одна команда "+goal+".":
                "Тренажёр. Запускаю чистую сессию для "+goal+". Сначала проверим положение.");
        }
        void LaunchLive(long date,long now,string order=null,string[] skills=null,bool local=false,string commandId=null)
        {
            if(permit==null) { Say("Игровой ввод отключён. Доступно наблюдение через /eve. Запусти полётную службу Flight."+Refusal.Tail("training_only"));return; }
            var rights=RolePolicy.Current;
            if(order==null?!rights.Flight:!rights.Dispatch || skills==null || !skills.All(rights.Skill)) {
                Refuse("","dispatch_disabled","Запуск отклонён. Доступные права — /permissions.");return;
            }
            // Telegram timestamps have second precision. A delayed order from the previous
            // flight (including its final second) must never start another one.
            if(!local && lastFlightClosed!=0 && date<=lastFlightClosed) {
                Refuse("","flight_before_close","Новый вылет не начат.");return;
            }
            if(Busy || locked || alert || offline || p.Mission!=null || (!local && date<=since) || date>now+1 ||
                now-date>10 || !permit.Claim(order!=null)) {
                Refuse("",Busy?"flight_busy":permit.Used?"flight_used":permit.Revoked?"flight_revoked":"flight_not_admitted",
                    "Запуск отклонён. "+Status(now));return;
            }
            trace(order==null?"flight_accepted":"mission_accepted");
            Log("ПОРУЧЕНИЕ МАЛОЙ",(order??FlightStage.Order)+(skills==null || skills.Length==0?"":" Навыки: "+String.Join(", ",skills)+"."));
            stopCode=null;talkReport=null;
            p.Running=true;p.Revision++;
            Record(order==null?"Реальный вылет 317. Требуется подтверждение результата.":"Поручение принято. Жду отчёт Малой.",0);
            target="EVE";lastLook=null;flightReport=null;lastPilotReport=null;finalSeen=0;
            var current=link=new PanelLink{Live=permit,MissionOrder=order,Skills=skills};
            flightReply=replyTo;
            localHint=false;
            if(local)BindEvents(current,commandId,Events);
            else if(order!=null && Events!=null && Events.TelegramReview && rights.Senior("observe"))
                BeginReview(current);
            commandEpoch=Guid.NewGuid().ToString("N");
            flight=Task.Run(()=>{
                try { fly(current,"EVE"); }
                catch(Exception ex) {
                    string code=Refusal.Code(ex);
                    trace("flight_refused_"+code);
                    current.FailureCode=code;
                    // These stop the pilot before the first look. The earlier fact says nothing about them.
                    bool setup=ex is Prompts.PromptError || ex is PilotProgram.UnsupportedCli || code=="input_host_busy";
                    current.Fact=(setup?"":current.Fact+" ")+Refusal.Explain(ex,code)+Refusal.Tail(code);
                    throw;
                }
                finally { permit.End(); }
            });
            if(local || flightReply!=null)return;
            Say(order==null?"Приняла один вылет на 317. Запрошу фокус EVE и проверю ангар. Если окно не переключилось, выбери EVE в течение 15 с. /stop — остановка, /takeover — перехват.":
                "Передаю Малой — "+order+"\n"+(skills.Length==0?"":"Навыки — "+String.Join(", ",skills)+". ")+"/stop — остановка, /takeover — перехват.");
        }
        void Finish(long now)
        {
            if(flight==null || !flight.IsCompleted) return;
            var previous=link;
            if(previous.Live!=null) TalkReport();
            EndReview();
            bool failed=flight.IsFaulted;
            if(failed) GC.KeepAlive(flight.Exception);
            flight=null;link=null;p.Running=false;
            if(previous.Live!=null) {
                var recipient=flightReply;flightReply=null;
                CancelQuestion();
                locked=p.Locked=previous.Locked || permit.Owner.Mode==ControlMode.Locked;
                bool ok=previous.Done && !failed && !locked && !previous.Stopping && !permit.Revoked;
                bool custom=previous.MissionOrder!=null;
                bool halted=previous.Stopping || permit.Revoked;
                string code=ok?"done":locked?"locked":halted?stopCode??"permit_revoked":previous.FailureCode??
                    (previous.Outcome=="blocked"?"pilot_blocked":previous.Outcome=="uncertain"?"pilot_uncertain":"no_result");
                trace("flight_closed_"+code);
                Log("ИТОГ",code+(previous.FailureCode!=null && previous.FailureCode!=code?" ("+previous.FailureCode+")":"")+". "+previous.Fact);
                flightReport=locked?"Аварийная блокировка. Проверь состояние ввода и корабля.":
                    custom?(ok?"Малая завершила поручение. ":"Поручение остановлено. ")+previous.Fact:
                    ok?"Малая подтвердила возврат 317 в ангар "+FlightStage.Home+".":
                    "Вылет остановлен. Итог не подтверждён. "+previous.Fact+" Автоматического повтора нет.";
                // A failed worker has already named its code in the fact.
                if(!ok && (locked || halted || previous.FailureCode==null)) flightReport+=" "+Refusal.Explain(code)+Refusal.Tail(code);
                lastFlightClosed=now;
                lastPilotReport=ok?null:previous.Reports.Last;
                long finalTicks=Interlocked.Read(ref previous.Seen);
                finalSeen=ok && finalTicks>0?(finalTicks-new DateTime(1970,1,1).Ticks)/TimeSpan.TicksPerSecond:0;
                bool ready=!locked && permit.Retire();
                p.Revision++;Record(flightReport,0);
                if(CloseCommand(previous,now,ok,failed))return;
                ReplyTo(recipient,flightReport+(ready && !custom?" Новый вылет из ангара — /flight.":""),
                    locked?"locked":previous.Stopping || permit.Revoked?"interrupted":
                    ok?"done":failed?"failed":previous.Outcome=="blocked"?"blocked":"uncertain");return;
            }
            locked=p.Locked=previous.Locked;
            string result=previous.Route!=null?p.Mission.Finish(previous,failed,now):
                locked?"Ввод заблокирован. Требуется локальная проверка.":
                previous.Done?"Малая подтвердила "+target+" на тренажёре.":
                previous.Stopping?"Этап "+target+" остановлен. Выполнение не подтверждено.":
                "Не удалось подтвердить "+target+". Повторять не буду.";
            p.Revision++;
            long ticks=Interlocked.Read(ref previous.Seen);
            Record(result,previous.Route!=null || ticks==0?0:(ticks-new DateTime(1970,1,1).Ticks)/TimeSpan.TicksPerSecond);
            if(previous.Route!=null && p.Mission.State=="manual") manual=true;
            Say(result+(manual && !locked?" Управление у тебя.":""));
            string queued=next;next=null;
            if(queued!=null && now-nextDate<=30 && !failed && !offline && !locked && !previous.Done) Order(queued,now);
            else if(queued!=null) Say("Новый этап не запущен. Уточни цель ещё раз.");
        }
        internal void Threat(bool value)
        {
            if(alert==value) return;
            alert=value;
            if(value) {
                Halt(false);
                Say("Тренажёр. На подскане боевые пробы. Новые действия заблокированы.");
            } else Say("Тренажёр. Учебная угроза миновала. Автоматического старта нет.");
        }
        internal void Receive(Map raw,long now)
        {
            if(ShutdownRequested) return;
            long id=Incoming.Number(raw.Get("update_id"));
            if(id<0 || id<p.Offset || id==long.MaxValue) return;
            var item=Incoming.Parse(raw);
            p.Offset=id+1;
            if(item==null || !item.Bound(p) || item.Text.Contains(p.Token)) {
                p.Last="ignored";save(p);
                string why=Incoming.Dropped(raw,p);
                if(why!=null) {
                    trace(why);Log("ОТКАЗ",why+". Текст не сохранён.");
                    // Forwards stay without an answer, as before.
                    if(item==null && (why=="message_not_text" || why=="message_unsafe") && !offline)
                        Say("Сообщение не принято. "+Refusal.Explain(why)+Refusal.Tail(why));
                }
                return;
            }
            string text=item.Text;
            Log("ОПЕРАТОР",text);
            if(!item.Fresh(now,since) || offline) {
                p.Last="expired";save(p);
                Refuse("","message_expired","Сообщение устарело. Если поручение ещё актуально, напиши его заново.");
                return;
            }
            // Commit acceptance before any effect, including a model invocation.
            p.Last="accepted";save(p);
            HandleText(text,item.Date,now);
        }
        void HandleText(string text,long date,long now)
        {
            string lower=text.ToLowerInvariant();
            if(permit!=null && lower=="/permissions") { Say(RolePolicy.Current.Summary());return; }
            if(permit!=null && lower=="/shutdown") {
                Halt(false);ShutdownRequested=true;
                trace("shutdown_requested");
                Say(permit.Owner.Mode==ControlMode.Locked?"Аварийная блокировка. Завершаю службу.":"Ввод закрыт. Завершаю полётную службу.");
                return;
            }
            if(permit!=null && (lower=="/start" || lower=="/help")) {
                Say("EVE · Опиши задачу своими словами. Я сама передам её Малой. Ясная просьба о действии может запустить реальный ввод. /hint — подсказка. /permissions — права. "+
                    "/flight — контрольный вылет 317 из ангара. "+
                    "Задавай вопросы своими словами. /status — сводка. /eve — один снимок вне полёта. /stop и /takeover отзывают допуск. "+
                    "Удерживай Ctrl+Shift+F12 для аварийной остановки. Через 5 с без ответа Telegram ввод закроется. /shutdown — выход из службы.");
                return;
            }
            if(lower=="/flight") {
                LaunchLive(date,now);return;
            }
            if(lower=="/start" || lower=="/help") {
                Say("Я на связи ) «Старшая, проверь EVE» или /eve — один кадр EVE для Малой через Codex, в том числе в фоне. Без ввода. Все манёвры только на тренажёре.\n"+
                    "/dock и /undock — задание\n/status — обстановка\n/stop — пауза\n/takeover — перехват\n"+
                    "/hint текст — подсказка\n/demo — учебная тревога\n/remember текст и /forget — память\n"+
                    "/mission — учебный андок\n/move sun, /move home, /move away — ручное перемещение\n"+
                    "/return — новый пилот для возврата\n/end — закрыть упражнение и сбросить стенд");
            } else if(lower=="/status" || permit==null && (lower=="как там малая?" || lower=="статус")) Say(Status(now));
            else if(lower=="/stop" || lower=="/pause" || lower=="/takeover" ||
                Regex.IsMatch(lower,@"^(стоп|стой|пауза|я сам|я сама|стоп, я сам)[.! ]*$"))
                StopOrder(lower=="/takeover" || lower.Contains("я сам"));
            else if(lower=="/eve" || permit==null && EveObservation.Requested(lower)) Look(now);
            else if(permit==null && (lower=="/dock" || lower=="/undock")) Order(lower=="/dock"?"DOCK":"UNDOCK",now);
            else if(lower=="/mission" || lower=="/return" || lower=="/end" ||
                lower=="/move sun" || lower=="/move home" || lower=="/move away") Exercise(lower,now);
            else if(lower.StartsWith("/hint ")) Hint(text.Substring(6));
            else if(lower=="/demo") {
                if(permit!=null || flight!=null || observation!=null || alert || demo!=0) Say("Для учебной тревоги нужен свободный стенд.");
                else {demo=now+4;Say("Запускаю учебную тревогу. Дальше напишу сама.");}
            } else if(lower.StartsWith("/remember ") && text.Length<=410) {
                p.Preference=text.Substring(10).Trim();save(p);Say("Запомнила. Это предпочтение можно удалить через /forget.");
            } else if(lower=="/forget") {
                foreach(var job in chat) {
                    job.Cancel.Cancel();
                    if(job.Sender!=null)job.Sender.Complete("cancelled");
                }
                if(stopLook!=null) stopLook.Cancel();
                lastLook=null;p.Preference="";p.Recent.Clear();p.Revision++;chat.Clear();save(p);
                // The answer itself stays out of the log, so the file is really gone.
                var talk=Talk;
                bool erased=talk==null || talk.Forget();
                Talk=null;
                if(erased) Say("Предпочтение, недавний разговор и местный журнал удалены.");
                else Refuse("","log_not_deleted","Предпочтение и недавний разговор удалены.");
                Talk=talk;
            } else if(lower.StartsWith("/") && !(permit!=null && (lower.StartsWith("/pilot ") || lower=="/dock" || lower=="/undock"))) Say("Не узнала команду. Подсказка — /help.");
            else if(chat.Count>=4) Refuse("","chat_busy","Дай мне закончить текущий ответ. Стоп и статус доступны сразу.");
            else chat.Enqueue(new ChatJob{Text=text,Date=date,Revision=p.Revision,Sender=replyTo});
        }
        void Look(long now,string question=null)
        {
            if(permit!=null && link!=null) { Say(Status(now));return; }
            if(!RolePolicy.Current.Senior("observe")) { Refuse("","observe_disabled","Наблюдение отключено.");return; }
            if(inspect==null || Busy || p.Mission!=null || locked || alert || demo!=0 || offline) {
                Refuse("","observe_busy",permit==null?"Проверка EVE сейчас недоступна. Нужна свободная Малая и закрытая учебная миссия.":
                    "Новый снимок сейчас недоступен. "+Status(now));return;
            }
            lastLook=null;
            lookReply=replyTo;
            stopLook=new CancellationTokenSource();
            var token=stopLook.Token;
            observation=Task.Run(()=>inspect(token,question),token);
        }
        void FinishLook(long now)
        {
            if(observation==null || !observation.IsCompleted) return;
            var to=lookReply;lookReply=null;
            WithSender(to,()=>CompleteLook(now));
        }
        void CompleteLook(long now)
        {
            var finished=observation;observation=null;
            bool cancelled=stopLook.IsCancellationRequested || offline;
            stopLook.Dispose();stopLook=null;
            if(cancelled) {if(replyTo!=null)replyTo.Complete("cancelled");return;}
            string code=finished.IsFaulted?Refusal.Code(finished.Exception):
                finished.Status!=TaskStatus.RanToCompletion || finished.Result==null?"no_result":
                !Telegram.Safe(finished.Result.Report) || finished.Result.Report.Contains(p.Token)?"reply_unavailable":null;
            if(code!=null) {
                Refuse("eve_refused_",code,"Проверку EVE завершить не удалось. Ввода не было. Автоматического повтора нет.",
                    Refusal.Explain(finished.Exception,code));
                return;
            }
            lastLook=finished.Result;
            if(permit!=null) Remember("Наблюдение Малой в "+lastLook.Seen+" UTC (Unix): "+lastLook.Report);
            foreach(string field in lastLook.Unread) {
                trace("eve_unread_"+field+" invalid_label");Log("ОТКАЗ","invalid_label. Не прочитано поле "+field+".");
            }
            Say(lastLook.Status(now)+(lastLook.Unread.Length==0?"":" "+Refusal.Explain("invalid_label")+Refusal.Tail("invalid_label")));
        }
        // The same code in control.log and on the phone.
        void Refuse(string label,string code,string text,string why=null)
        {
            trace(label+code);
            Log("ОТКАЗ",code);
            Say(text+" "+(why??Refusal.Explain(code))+Refusal.Tail(code));
        }
        void StopOrder(bool takeover)
        {
            Halt(takeover);
            if(permit!=null) {
                Say(permit.Owner.Mode==ControlMode.Locked?"Аварийная блокировка. Требуется проверка.":
                    takeover?"Игровой ввод Малой закрыт. Управление у тебя.":"Игровой ввод Малой закрыт.");
                return;
            }
            if(observation!=null) Say("Проверка EVE отменена. Ввода в игру не было.");
            else if(locked) Say("Ввод заблокирован. Нужна локальная проверка.");
            else if(link!=null) Say("Останавливаю Малую. Жду подтверждения.");
            else Say(takeover?"Малая не управляет стендом. Управление у тебя.":"Пауза. Малая не управляет стендом.");
        }
        void Hint(string text)
        {
            if(permit!=null && (!RolePolicy.Current.Senior("steer_pilot") || link==null || link.MissionOrder==null)) {
                Say("Сейчас у Малой нет активного поручения с доступными подсказками.");return;
            }
            if(link==null || !link.Hint(text)) Say("Нет подходящего активного хода для этой подсказки.");
            else {localHint=replyTo!=null;Say("Передаю подсказку текущему пилоту.");}
        }
        void Decide(ChatJob job,Intent decision,long now)
        {
            string text=job.Text;
            if(permit!=null) trace("intent_"+decision.Kind);
            Remember("Оператор: "+text);
            switch(decision.Kind) {
                case "chat": Remember("Старшая: "+decision.Reply); Say(decision.Reply);break;
                case "status": Say(Status(now));break;
                case "observe":
                    if(permit==null || !PilotReports.Valid(decision.Target) || decision.Target.Contains(p.Token)) {
                        trace("invalid_question");Log("ОТКАЗ","invalid_question");
                        if(replyTo!=null)replyTo.Complete("invalid_question");
                        else Say("Не удалось передать вопрос Малой. "+Refusal.Explain("invalid_question")+Refusal.Tail("invalid_question"));
                        break;
                    }
                    Log("ВОПРОС МАЛОЙ",decision.Target);
                    if(!RolePolicy.Current.Senior("observe")) Refuse("","observe_disabled","Наблюдение отключено.");
                    else if(link==null) Look(now,decision.Target);
                    else if(link.Stopping || permit.Revoked || flight.IsCompleted) Say("Малая завершает работу. "+Status(now));
                    else if(link.Reports.Ask(decision.Target)) {
                        questionReply=replyTo;
                        if(replyTo==null)Say("Запросила у Малой. Жду её следующего наблюдения.");
                    }
                    else Say("Малая ещё готовит ответ на предыдущий вопрос.");
                    break;
                case "mission":
                    if(permit==null || !Telegram.Safe(decision.Target) || decision.Target.Length>800 ||
                        decision.Target.Contains(p.Token)) {
                        Refuse("","invalid_order","Не удалось составить задание. Малая не запущена.");break;
                    }
                    LaunchLive(job.Date,now,decision.Target,decision.Skills);break;
                case "stop": case "takeover": StopOrder(decision.Kind=="takeover");break;
                case "hint": Hint(text);break;
                case "route": if(permit!=null) LaunchLive(job.Date,now);break;
                case "order":
                    if(permit!=null) { Say(Status(now));break; }
                    // This step supports a single explicitly named, unambiguous simulator button.
                    bool exit=Regex.IsMatch(text,@"(?i)\b(undock|андок\w*|расстыкуй\w*|отстыкуй\w*)\b");
                    bool dock=Regex.IsMatch(text,@"(?i)\b(dock|док\w*|пристыкуй\w*|стыкуй\w*)\b");
                    if(dock==exit || decision.Target!=(exit?"UNDOCK":"DOCK") ||
                        Regex.IsMatch(text,@"(?i)[?«»“”""']|\b(не|нет|если|бы|шут\w*|представь|цитата|обсудим|потом|завтра)\b"))
                        Say("Уточни одну кнопку на тренажёре — /dock или /undock. Пока ничего не запускаю.");
                    else Order(decision.Target,now);
                    break;
            }
            save(p);
        }
        PilotReports.Snapshot talkReport;
        void TalkReport()
        {
            var report=link==null?null:link.Reports.Last;
            if(report==null || report==talkReport) return;
            talkReport=report;
            Log("МАЛАЯ · кадр "+report.Frame,report.Text);
        }
        internal void Tick(long now)
        {
            if(permit!=null && !permit.Revoked && permit.Owner.Mode==ControlMode.Locked) {
                // The chord works without any order. Its trace explains the next refused start.
                string cause=permit.Owner.Reason;
                Log("СЛУЖБА","Аварийная блокировка ввода, причина "+cause+".");
                stopCode="locked";
                permit.Stop(false);Say("EVE · Аварийная блокировка. Проверь корабль и состояние ввода.");
            }
            if(permit!=null && link!=null && permit.Revoked && !link.Stopping) link.Stop();
            if(Events!=null && permit!=null && permit.Revoked)
                Events.Revoke(permit.Owner.Mode==ControlMode.Locked?"locked":"permit_revoked",true);
            if(permit!=null) TalkReport();
            if(permit!=null && link!=null && !offline && !link.Stopping && !permit.Revoked) {
                bool waiting;
                bool closing=flight.IsCompleted;
                var answer=link.Reports.Read(out waiting);
                if(answer!=null) {
                    Remember("Доклад Малой в "+answer.Seen+" UTC (Unix): "+answer.Text);
                    EndQuestion(now,answer);
                } else if(waiting && closing) EndQuestion(now,null);
                if(closing) Finish(now);
            } else Finish(now);
            FinishLook(now);
            if(offline) return;
            if(reviewBus!=null)TickReview();
            if(link!=null && link.HintAccepted) {
                link.HintAccepted=false;
                if(commandActive==null && !localHint)Say("Малая приняла подсказку.");
                localHint=false;
            }
            if(demo!=0 && now>=demo) {
                if(now<demo+6) Threat(true);
                else { Threat(false);demo=0; }
            }
            if(chat.Count==0 || observation!=null) return;
            var job=chat.Peek();
            WithSender(job.Sender,()=>AdvanceChat(job,now));
        }
        void AdvanceChat(ChatJob job,long now)
        {
            if(job.Revision!=p.Revision || now-job.Date>90) {
                job.Cancel.Cancel();
                chat.Dequeue();
                if(job.Task!=null && job.Task.IsFaulted) GC.KeepAlive(job.Task.Exception);
                Refuse("","message_stale","Ответа на прошлое сообщение не будет. Повтори, если ещё актуально.");
            } else if(job.Task==null) {
                string context=Context(job.Text,now);
                job.Task=Task.Run(()=>liveBrain==null?brain(context):liveBrain(context,job.Cancel.Token));
            } else if(job.Task.IsCompleted) {
                chat.Dequeue();
                if(job.Task.IsCanceled) {
                    if(replyTo!=null)replyTo.Complete("cancelled");
                } else if(job.Task.IsFaulted) {
                    string code=Refusal.Code(job.Task.Exception);
                    Refuse("senior_refused_",code,"Старшая не смогла ответить. /status и /stop доступны.",Refusal.Explain(job.Task.Exception,code));
                } else Decide(job,job.Task.Result,now);
            }
        }
    }
}
