using System;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    static partial class SeniorProgram
    {
        static void Launch(PanelLink link,string target)
        {
            if(link.Live!=null && link.ResolveSkill==null)
                link.ResolveSkill=SeniorFiles.Local(RolePolicy.Current).ResolveSkill;
            var folder=SeniorBrain.DirectoryForTurn();
            try { PilotProgram.Fly(link,target,folder); }
            finally { SeniorBrain.Release(folder); }
        }

        static void Serve(Vault vault,Profile profile,Telegram api,FlightPermit permit=null,Action<string> trace=null,bool command=false,string run=null)
        {
            Func<string,Intent> think=SeniorBrain.Answer;
            Func<string,CancellationToken,Intent> live=null;
            if(permit!=null) live=(ctx,stop)=>SeniorBrain.AnswerFlight(ctx,RolePolicy.Current,null,stop);
            var director=new Director(profile,vault.Save,think,Launch,Now(),(token,q)=>EveObservation.Inspect(token,false,q),permit,trace,live);
            director.Talk=new ConversationLog(Home,run??Guid.NewGuid().ToString("N"),profile);
            bool connected=false;
            Console.WriteLine("Старшая на связи. /help в личном чате. Ctrl+C завершает службу.");
            Task<object[]> poll=null;
            long pollCompleted=0;
            Task sending=null;
            long retry=0;
            int wait=2;
            using(var bridge=command?new CommandBridge(false):null)
            try {
                while(!quit) {
                    long now=Now();
                    try {
                        if(sending!=null && sending.IsCompleted) {
                            var sent=sending;sending=null;
                            sent.GetAwaiter().GetResult();
                        }
                        if(poll!=null && poll.IsCompleted) {
                            var read=poll;poll=null;
                            var updates=read.GetAwaiter().GetResult();
                            if(now<retry) continue;
                            if(permit!=null) permit.Pulse(pollCompleted);
                            if(!connected && trace!=null) {trace("telegram_online");connected=true;}
                            director.Online(now);
                            foreach(var update in updates) director.Receive(update.AsMap(),now);
                        }
                        if(director.ShutdownRequested) {
                            if(sending==null && !director.HasOutput) break;
                        } else director.Tick(now);
                        if(bridge!=null && !director.ShutdownRequested)
                            bridge.Pump(director,connected,now);
                        if(now>=retry) {
                            if(poll==null && !director.ShutdownRequested) {
                                long offset=profile.Offset;
                                poll=Task.Run(()=>{
                                    var updates=api.Poll(offset);
                                    if(permit!=null) pollCompleted=permit.Owner.ClockMs;
                                    return updates;
                                });
                            }
                            if(sending==null && director.HasOutput) {
                                var reply=director.Pop();
                                sending=Task.Run(()=>api.Send(profile.Chat,reply));
                            }
                        }
                    } catch(TelegramFailure ex) {
                        director.Lost();
                        if(trace!=null) trace("telegram_offline code="+ex.Code);
                        connected=false;
                        if(director.ShutdownRequested) break;
                        if(ex.Code==401 || ex.Code==403 || ex.Code==409) throw;
                        retry=now+(ex.Code==429?60:wait);
                        wait=Math.Min(30,wait*2);
                        Console.WriteLine("Telegram недоступен. Запуски приостановлены.");
                    }
                    Thread.Sleep(80);
                }
            } finally {
                director.Halt(false,"service_stopping");
                var limit=Stopwatch.StartNew();
                while(director.Busy && limit.ElapsedMilliseconds<18000) {
                    director.Tick(Now());Thread.Sleep(100);
                }
            }
        }
    }
}
