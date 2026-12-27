using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Security.Cryptography;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    static partial class SeniorProgram
    {
        static readonly string Home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"EveOS","Senior");
        static readonly DateTime Epoch=new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc);
        internal static long Now() { return (long)(DateTime.UtcNow-Epoch).TotalSeconds; }
        static volatile bool quit;
        static void Require(bool ok,string name) { if(!ok) throw new InvalidOperationException(name); }
        static string HiddenToken()
        {
            if(Console.IsInputRedirected) throw new InvalidOperationException();
            Console.Write("Токен от BotFather (ввод скрыт) > ");
            var buffer=new StringBuilder();
            for(;;) {
                var key=Console.ReadKey(true);
                if(key.Key==ConsoleKey.Enter) break;
                if(key.Key==ConsoleKey.Escape) throw new OperationCanceledException();
                if(key.Key==ConsoleKey.Backspace) { if(buffer.Length>0) buffer.Length--; }
                else if(!Char.IsControl(key.KeyChar) && buffer.Length<180) buffer.Append(key.KeyChar);
            }
            Console.WriteLine();
            return buffer.ToString().Trim();
        }
        static string PairCode()
        {
            var b=new byte[8];
            using(var rng=RandomNumberGenerator.Create()) rng.GetBytes(b);
            return BitConverter.ToString(b).Replace("-","");
        }
        static int Setup(Vault vault)
        {
            if(vault.Exists) { Console.WriteLine("Привязка уже есть. Для замены используй --unlink.");return 2; }
            var secret=HiddenToken();
            var api=new Telegram(secret);
            var bot=api.Identity();
            var code=PairCode();
            long issued=Now(),offset=0;
            Console.WriteLine("Шаг 1. На телефоне открой личный чат с @"+bot.Str("username")+" в Telegram.");
            Console.WriteLine("Отправь боту следующую строку целиком, включая пробел и код. Срок действия — 5 минут.");
            Console.WriteLine("/start "+code);
            Console.WriteLine("Жду сообщение в Telegram. Ввод на ноутбуке откроется после получения команды с кодом.");
            bool reminded=false;
            while(Now()-issued<300) {
                foreach(var raw in api.Poll(offset)) {
                    var update=raw.AsMap();
                    var id=Incoming.Number(update.Get("update_id"));
                    if(id<offset) continue;
                    offset=id+1;
                    var item=Incoming.Parse(update);
                    if(item==null || !item.Fresh(Now(),issued)) continue;
                    if(item.Text!="/start "+code) {
                        if(!reminded) Console.WriteLine("Получено сообщение без верного кода. Отправь в Telegram всю строку /start с кодом выше.");
                        reminded=true;
                        continue;
                    }
                    Console.WriteLine("Шаг 2. Команда получена. Подтверди привязку на ноутбуке.");
                    Console.WriteLine("Telegram user "+item.User+" / private chat "+item.Chat);
                    Console.Write("Если это твой чат, введи YES на ноутбуке > ");
                    if(Console.ReadLine()!="YES") { Console.WriteLine("Привязка отменена.");return 2; }
                    if(Now()-issued>=300) { Console.WriteLine("Код истёк. Запусти .\\cmd_runners\\flight\\Run-Senior.cmd --setup заново.");return 2; }
                    vault.Save(new Profile{Token=secret,Bot=Incoming.Number(bot["id"]),
                        Chat=item.Chat,User=item.User,Offset=offset});
                    Console.WriteLine("Привязка сохранена. Запусти .\\cmd_runners\\flight\\Run-Senior.cmd --start");
                    return 0;
                }
            }
            Console.WriteLine("Срок кода истёк. Начни настройку заново.");
            return 1;
        }
        static int PolicyError(Exception error)
        {
            var reason=error is InvalidDataException && error.Message.StartsWith("permissions_",StringComparison.Ordinal)
                ?error.Message:error.GetType().Name;
            Console.Error.WriteLine("STOP / pilot-control/permissions.json / "+reason);
            return 1;
        }
        static int Main(string[] args)
        {
#if CAPTURE_ONLY
            DScanFixture.LoseFocusAfterTwo=false;
#if FLIGHT_CHECKS
            if(args.Length==1 && args[0]=="--command-demo")return CommandDemo();
            if(args.Length==1 && args[0]=="--command-demo-no-events")return CommandDemo(false);
            if(args.Length==1 && args[0]=="--event-test")return CheckEvents();
            if(args.Length==3 && args[0]=="--close-stand")return CloseStand(args[1],args[2]);
#endif
            if(args.Length==1 && args[0]=="--skills-mcp") {
                // Fail closed before the MCP handshake. stdout is reserved for JSON-RPC.
                RolePolicy policy;
                try { policy=RolePolicy.Current; }
                catch(Exception e) { return PolicyError(e); }
                try { return TrainingServer.Serve(policy,SeniorFiles.Local(policy)); }
                catch(Exception e) {
                    Console.Error.WriteLine("STOP / EveOS.Skills / "+e.GetType().Name);
                    return 1;
                }
            }
#endif
            Console.OutputEncoding=new UTF8Encoding(false);
            if(args.Length==1 && args[0]=="--prompts") {
                try { Prompts.Check();return 0; }
                catch(Prompts.PromptError e) { Console.Error.WriteLine("STOP / pilot-control/prompts/"+e.FileName);return 1; }
                catch(InvalidOperationException e) { Console.Error.WriteLine("STOP / "+e.Message);return 1; }
            }
            System.Net.ServicePointManager.SecurityProtocol=System.Net.SecurityProtocolType.Tls12;
            if(args.Length==1 && (args[0]=="--permissions" || args[0]=="--first-flight" || args[0]=="--start") ||
                args.Length>0 && args[0]=="--verified-keys") {
                try {
                    var policy=RolePolicy.Current;
                    if(args[0]=="--permissions") {
                        Console.WriteLine(policy.Summary());
                        Console.WriteLine("MCP Mouse: "+MissionStage.Catalog(policy).Length);
                        return 0;
                    }
                } catch(Exception e) { return PolicyError(e); }
            }
#if MANAGED_FLIGHT
            return FlightMain(args);
#else
            try {
                if(args.Length!=1) return Help();
#if FLIGHT_CHECKS
                if(args[0]=="--roles-test") { RoleChecks();return 0; }
                if(args[0]=="--workspace-verify") { WorkspaceChecks(true);return 0; }
                if(args[0]=="--burst-verify") { VerifyBurst();return 0; }
                if(args[0]=="--roles-verify") { VerifyRoles();return 0; }
                if(args[0]=="--roles-recovery") { VerifyCorrection();return 0; }
                if(args[0]=="--language-verify") { VerifyLanguage();return 0; }
                if(args[0]=="--flight-test") { FlightChecks();return 0; }
                if(args[0]=="--flight-verify") return FlightVerify();
                if(args[0]=="--test") return Tests();
                if(args[0]=="--verify") return VerifyOnCodex();
                if(args[0]=="--handoff") return CheckHandoff(true);
#endif
                if(args[0]=="--eve-look") {
                    using(var cancel=new CancellationTokenSource()) {
                        ConsoleCancelEventHandler handler=(s,e)=>{e.Cancel=true;cancel.Cancel();};
                        Console.CancelKeyPress+=handler;
                        try {
                            var result=EveObservation.Inspect(cancel.Token,true);
                            Console.WriteLine(result.Status(Now()));return 0;
                        } finally { Console.CancelKeyPress-=handler; }
                    }
                }
                if(args[0]=="--eve-check") {
                    string unused;
                    Console.WriteLine(EveCapture.Read(false,CancellationToken.None,out unused));return 0;
                }
                if(args[0]!="--start" && args[0]!="--setup" && args[0]!="--unlink" && args[0]!="--check") return Help();
                using(var vault=new Vault(Home)) {
                    if(args[0]=="--setup") return Setup(vault);
                    if(!vault.Exists) { Console.WriteLine("Сначала запусти .\\cmd_runners\\flight\\Run-Senior.cmd --setup"); return 2; }
                    if(args[0]=="--unlink") {
                        Console.Write("Удалить локальную привязку и память Старшей? Введи UNLINK > ");
                        if(Console.ReadLine()!="UNLINK") return 2;
                        vault.Unlink();
                        ConversationLog.Erase(Home);
                        Console.WriteLine("Привязка и локальная память удалены.");
                        return 0;
                    }
                    var profile=vault.Load();
                    var api=new Telegram(profile.Token);
                    var bot=api.Identity();
                    if(profile.Bot!=Incoming.Number(bot["id"])) throw new TelegramFailure(401);
                    Console.WriteLine("@"+bot.Str("username")+" / привязка проверена / EVE только чтение, ввод только на тренажёре");
                    if(args[0]=="--check") return 0;
                    Console.CancelKeyPress+=(s,e)=>{e.Cancel=true;quit=true;};
                    Serve(vault,profile,api);
                    return 0;
                }
            } catch(InvalidOperationException e) {
                if(args.Length==1 && (args[0]=="--eve-check" || args[0]=="--eve-look" || args[0].StartsWith("--flight-") || args[0].StartsWith("--roles-")))
                    Console.Error.WriteLine("EVE / "+PilotRpc.Safe(e.Message));
                else Console.Error.WriteLine("Остановлено / InvalidOperationException");
            } catch(TelegramFailure e) {
                Console.Error.WriteLine(e.Code==409?"Telegram занят другим получателем или настроен webhook. Используй отдельного бота.":
                    e.Code==401?"Проверь токен бота.":"Telegram недоступен. Код "+e.Code);
            } catch(CryptographicException) { Console.Error.WriteLine("DPAPI недоступен. Проверь профиль Windows."); }
            catch(IOException) { Console.Error.WriteLine("Проверь локальные файлы и отсутствие второго экземпляра."); }
            catch(Exception e) { Console.Error.WriteLine("Остановлено / "+e.GetType().Name); }
            return 1;
#endif
        }
        static int Help()
        {
            Console.WriteLine(@".\cmd_runners\flight\Run-Senior.cmd --setup | --check | --start | --unlink | --test | --verify | --handoff | --eve-check | --eve-look | --flight-test | --flight-verify | --permissions | --prompts | --roles-test | --roles-verify | --roles-recovery | --language-verify | --workspace-verify | --burst-verify");
            return 2;
        }
    }
}
