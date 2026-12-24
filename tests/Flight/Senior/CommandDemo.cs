#if CAPTURE_ONLY
using System;
using System.Diagnostics;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    static partial class SeniorProgram
    {
        // Deterministic fixture: no API, real account, desktop or Telegram.
        static void CommandWorker(PanelLink link,string target)
        {
            using(var stage=link.Live.OpenMission(Guid.NewGuid().ToString("N"),link)){
                int hint=0;
                link.Attach(link.Live.Owner.Pause,s=>Interlocked.Exchange(ref hint,1)==0);
                try{
                    stage.Invoke("window","eveos_get_window",new Map());
                    stage.Invoke("view","eveos_screenshot",new Map());
                    stage.Invoke("observe","eveos_screenshot",new Map{{"report",new Map{
                        {"frame",stage.Frame},{"summary","Тренажёр. Панель видна."}}}});
                    var timer=Stopwatch.StartNew();
                    while(!link.Stopping && timer.ElapsedMilliseconds<10000){
                        if(Interlocked.Exchange(ref hint,0)!=0){
                            link.ConfirmHint();
                            stage.Invoke("hint","eveos_screenshot",new Map{{"report",new Map{
                                {"frame",stage.Frame},{"summary","Тренажёр. Уточнение получено."}}}});
                            break;
                        }
                        Thread.Sleep(20);
                    }
                    if(link.Stopping)return;
                    link.CountUsage(new Map{{"total",new Map{{"inputTokens",101},{"cachedInputTokens",40},
                        {"outputTokens",7},{"totalTokens",108},{"private","never_forward"}}}});
                    var result=stage.Validate(Json.Encode(new {status="done",frame=stage.Frame,
                        fact="Тренажёр. Осмотр завершён.",reason=(string)null}));
                    link.Outcome=result.Str("status");link.Done=true;
                }finally{link.Detach(false);}
            }
        }
        static int CommandDemo(bool withEvents=true)
        {
            Console.OutputEncoding=new System.Text.UTF8Encoding(false);
            using(var owner=new InputAuthority(5000))
            using(var bridge=new CommandBridge(true,withEvents)){
                var permit=new FlightPermit(owner,t=>owner.Grant("demo",1,"sim",t,new Demo()),s=>{});
                var director=new Director(Sample(),p=>{},ctx=>new Intent("chat","Demo: "+Json.Parse(ctx).AsMap()["current"]),
                    CommandWorker,Now()-1,null,permit);
                var clock=Stopwatch.StartNew();
                Console.WriteLine("Command simulation ready");
                var input=System.Threading.Tasks.Task.Run(()=>Console.ReadLine());
                try{
                    while(!input.IsCompleted && clock.ElapsedMilliseconds<120000){
                        permit.Pulse();
                        director.Tick(Now());
                        bridge.Pump(director,true,Now());
                        Thread.Sleep(15);
                    }
                }finally{
                    director.Halt(false);
                    Settle(director,Now());
                }
                Require(owner.Effects==0,"unexpected_simulated_input");
                return 0;
            }
        }
    }
}
#endif
