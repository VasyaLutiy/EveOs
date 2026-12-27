#if MANAGED_FLIGHT
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace EveOS
{
    static partial class SeniorProgram
    {
        static int Key(string text)
        {
            int number;
            if(!text.StartsWith("F") || !int.TryParse(text.Substring(1),out number) || number<6 || number>24 || number==12)
                throw new ArgumentException("use_F6_to_F11_or_F13_to_F24");
            if(number==9) throw new InvalidOperationException("F9 занята. Регистрация отменена.");
            return 111+number;
        }
        static void CheckOtherServers()
        {
            string found=null;
            foreach(var process in Process.GetProcesses()) using(process)
                if(found==null && InputServer(process.ProcessName)) found=process.ProcessName+", PID "+process.Id;
            if(found!=null) throw new InvalidOperationException("Открыт другой сервер ввода EveOS — "+found+
                ". Заверши эту сессию пилота и повтори.");
        }
        static int FlightMain(string[] args)
        {
            Action<string> trace=null;
            try {
                bool test=args.Length==1 && args[0]=="--check";
                bool command=args.Length==1 && args[0]=="--command";
                bool first=command || args.Length==1 && args[0]=="--first-flight";
                if(args.Length==1 && args[0]=="--recover") {
                    CheckOtherServers();
                    using(var vault=OpenVault())
                    using(var check=InputAuthority.Desktop()) {
                        check.Marker=ControlLog.Open(Home,"recover");
                        var profile=vault.Load();
                        Require(profile.Mission==null && !Console.IsInputRedirected,"local_inspection_required");
                        Console.WriteLine("Сверь фактическое положение корабля, отсутствие других пилотов, отпускание кнопок и клавиш.");
                        Console.Write("Подтвердить проверку и сбросить блокировку в паузу без запуска — введи INSPECTED > ");
                        if(Console.ReadLine()!="INSPECTED") return 2;
                        if(check.Mode==ControlMode.Locked) check.RecoverAfterInspection();
                        Require(check.Mode==ControlMode.Paused,"still_locked");
                        profile.Running=false;profile.Locked=false;profile.Revision++;
                        profile.Fact="Оператор проверил ввод. Предыдущее поручение закрыто без повтора.";
                        profile.Observed=0;vault.Save(profile);
                        Console.WriteLine("Блокировка снята. Служба не запущена.");
                    }
                    return 0;
                }
                if(!test && !first && (args.Length!=3 || args[0]!="--verified-keys")) {
                    Console.WriteLine(@".\cmd_runners\flight\Run-Flight.cmd --check | --first-flight | --command | --verified-keys <pause> <takeover> | --recover");return 2;
                }
                // Resolve the same immutable profile before opening any mission channel.
                var pilotKeys=RolePolicy.Keys();
                Console.WriteLine("Pilot profile "+Json.Encode(pilotKeys.PilotInfo));
                if(test) {
                    Console.WriteLine("Проверка без игрового ввода и регистрации клавиш.");
                    CheckOtherServers();
                    using(var check=InputAuthority.Desktop()) {
                        check.Marker=ControlLog.Open(Home,"check");
                        Require(check.Mode==ControlMode.Paused,"desktop_locked");
                        Console.WriteLine("Свободный канал EveOS. Ввод закрыт.");
                    }
                    return 0;
                }
                int pause=first?0:Key(args[1]),manual=first?0:Key(args[2]);
                if(!first) Require(pause!=manual,"duplicate_keys");
                using(var vault=OpenVault())
                using(var owner=InputAuthority.Desktop(perOrder:true))
                using(var stop=new CancellationTokenSource())
                using(var ready=new ManualResetEventSlim()) {
                    Require(vault.Exists,"profile_missing");
                    Require(owner.Mode==ControlMode.Paused,"desktop_locked");
                    var p=vault.Load();
                    Require(!p.Locked && !p.Running && p.Mission==null,"unresolved_previous_mission");
                    var api=new Telegram(p.Token);
                    Require(Incoming.Number(api.Identity()["id"])==p.Bot,"wrong_bot");
                    var run=Guid.NewGuid().ToString("N");
                    string path=Path.Combine(Home,"flight-"+run+".log");
                    Action<string> log=s=>File.AppendAllText(path,DateTime.UtcNow.ToString("O")+" "+s+Environment.NewLine);
                    // Fixed routing labels and refusal codes only. The text of the conversation goes to
                    // ConversationLog, which cleans, limits and forgets it. Neither file gets binding data or images.
                    trace=ControlLog.Open(Home,run);
                    owner.Marker=trace;
                    trace("flight_router_v14");
                    int pid=0;
                    var permit=new FlightPermit(owner,turn=>owner.GrantFlight(run,turn,pid,pilotKeys,RolePolicy.Current.Pilot),log,()=>{
                        try {CheckOtherServers();}
                        catch(InvalidOperationException ex) {throw new InvalidOperationException("input_host_busy",ex);}
                        string unused;
                        EveCapture.Read(false,CancellationToken.None,out unused,out pid);
                        Require(pid>0,"missing_or_ambiguous_eve");
                    });
                    int tested=0;
                    Console.CancelKeyPress+=(s,e)=>{e.Cancel=true;quit=true;permit.Stop(false);};
                    using(new ConsoleClose(()=>{
                        quit=true;
                        permit.Close();
                        trace("console_closed control="+owner.Mode);
                    })) {
                        if(first) {
                            // The emergency chord and the lease watchdog belong to InputAuthority.
                            // This mode never constructs LocalControls or registers function keys.
                            try {
                                Require(!quit && !permit.Revoked && owner.Mode==ControlMode.Paused,"flight_locked");
                                Console.WriteLine("Один вылет 317 на каждый новый приказ. Дополнительные клавиши не назначены. Ввод пока закрыт.");
                                Console.WriteLine("Telegram /stop или /takeover. Удержание Ctrl+Shift+F12 блокирует ввод. Без ответа Telegram 5 с — стоп.");
                                Console.WriteLine(command?"EveOS Command включён. Принимаю поручения из локального чата и Telegram.":
                                    "Жду приказ в Telegram. После него однократно запрошу фокус EVE.");
                                Serve(vault,p,api,permit,trace,command,run);
                                return 0;
                            } finally { permit.Close(); }
                        }
                        var keys=new Thread(delegate() {
                            try {
                                using(var controls=new LocalControls(owner,pause,manual,new HashSet<int>{pause,manual},mode=>{
                                    if(tested==0 && mode==ControlMode.Paused) {
                                        tested=1;Console.WriteLine("Пауза проверена. Теперь нажми "+args[2]+".");return;
                                    }
                                    if(tested==1 && mode==ControlMode.Manual) {
                                        owner.Pause();tested=2;ready.Set();return;
                                    }
                                    permit.Stop(mode==ControlMode.Manual);
                                    Console.WriteLine("Локальный отзыв. "+owner.Mode);
                                    if(tested<2) {quit=true;ready.Set();}
                                })) {
                                    Console.WriteLine("Проверка в консоли. Нажми "+args[1]+" для паузы и затем "+args[2]+" для перехвата.");
                                    controls.Run(stop.Token);
                                }
                            } catch(Exception) {
                                permit.Stop(false);quit=true;ready.Set();
                                Console.Error.WriteLine("Локальные клавиши недоступны. Ввод закрыт.");
                            }
                        }) {IsBackground=true};
                        keys.Start();
                        try {
                            var timer=Stopwatch.StartNew();
                            while(!quit && !ready.Wait(100) && timer.ElapsedMilliseconds<60000) {}
                            Require(!quit && ready.IsSet && tested==2 && !permit.Revoked,"keys_not_checked");
                            Console.WriteLine("Один вылет 317. Оставь EVE в фокусе и курсор внутри. Жду отдельную команду в Telegram. Ctrl+Shift+F12 — аварийный стоп.");
                            Serve(vault,p,api,permit,trace,false,run);
                            return 0;
                        } finally {
                            permit.Close();stop.Cancel();keys.Join();
                        }
                    }
                }
            } catch(Exception e) {
                string code=Refusal.Code(e);
                bool known=e is IOException || e is InvalidOperationException;
                Console.Error.WriteLine("STOP / "+(known?HostProblem(e):code+" / "+Refusal.Explain(e,code)));
                // The phone is silent now, so the log is the only trace of the cause.
                if(trace!=null) trace("service_stopped_"+code);
            }
            return 1;
        }
    }
}
#endif
