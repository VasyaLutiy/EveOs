#if CAPTURE_ONLY
using System;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    static partial class SeniorProgram
    {
        static void CheckOperator(EventBus bus)
        {
            CheckOperatorCompletion(bus.PrivateChannel());
            using(var owner=new InputAuthority(5000,()=>0))
            using(var ready=new ManualResetEventSlim())
            using(var end=new ManualResetEventSlim()){
                var permit=new FlightPermit(owner,t=>owner.Grant("test",1,"run",t,new Demo()),s=>{});
                PanelLink active=null;
                var profile=Sample();
                int calls=0,launches=0;
                var d=new Director(profile,x=>{},s=>{throw new InvalidOperationException("wrong_brain");},(l,t)=>{
                    Interlocked.Increment(ref launches);
                    active=l;ready.Set();end.Wait(5000);
                },100,(token,q)=>new EveObservation("Panel",102),permit,null,(s,stop)=>{
                    var input=Json.Parse(s).AsMap();
                    string line=(string)input["current"];
                    Interlocked.Increment(ref calls);
                    if(line=="launch")return new Intent("mission","","Test panel"){Skills=new[]{"eve-flight"}};
                    if(line=="question")return new Intent("observe","","What is visible?");
                    return new Intent("chat","reply "+line);
                });
                d.Events=bus;
                Func<string,string,Map> post=(id,text)=>{
                    var hello=AsJson(d.Command(new Map{{"action","operator_status"}},true,101,true));
                    return AsJson(d.Command(new Map{{"action","operator_send"},{"epoch",hello["epoch"]},{"text",text},{"id",id}},true,101,true));
                };
                Func<string,Map> read=id=>AsJson(bus.Request(new Map{{"action","operator_wait"},{"id",id},{"timeoutMs",0}},()=>false));
                Func<string,Map> result=id=>{
                    for(int i=0;i<500;i++){
                        d.Tick(101);
                        var r=read(id);
                        if(Equals(r.Get("terminal"),true))return r.Items("messages",8).Last().AsMap();
                        Thread.Sleep(2);
                    }
                    throw new Exception("operator timeout "+id);
                };
                try{
                    Require(post("wrong","/shutdown").Str("error")=="telegram_admin_only","admin");
                    Require(post("bad",profile.Token).Str("error")=="invalid_message","secret");
                    Require(Equals(post("local","привет")["ok"],true),"local message");
                    Require(post("local","launch").Str("error")=="duplicate_message","replay");
                    Require(result("local").Str("text")=="reply привет" && !d.HasOutput && profile.Offset==0 &&
                        calls==1 && profile.Recent.Count==2,"private reply or offset");
                    d.Receive(Message(1,"phone",101),101);
                    Settle(d,101);
                    Require(d.HasOutput && d.Pop()=="reply phone" && profile.Offset==2 && calls==2,"phone reply");
                    post("observe","/eve");
                    Require(result("observe").Str("text").Contains("Panel") && !d.HasOutput,"observation route");
                    post("f","launch");
                    for(int i=0;i<400 && !ready.IsSet;i++){d.Tick(101);Thread.Sleep(2);}
                    Require(ready.IsSet && launches==1 && !d.HasOutput && Equals(read("f")["timedOut"],true),"early flight output");
                    Require(active.MissionOrder=="Test panel" && active.Skills.Single()=="eve-flight","senior chooses pilot");
                    active.Sensor("hud",new {shieldPct=100},"baseline",0);
                    d.Receive(Message(2,"/status",101),101);
                    Require(d.HasOutput && !d.Pop().Contains("reply привет") && !d.HasOutput && profile.Offset==3,"status crossed");
                    post("q","question");
                    active.Reports.Image(1,DateTime.UtcNow.Ticks);
                    for(int i=0;i<400 && active.Reports.Request()=="";i++){d.Tick(101);Thread.Sleep(2);}
                    active.Reports.Take(new Map{{"report",new Map{{"answerTo",1},{"frame",1},{"summary","Answer"}}}},s=>{});
                    Require(result("q").Str("text").Contains("Answer") && !d.HasOutput,"pilot answer crossed");
                    Require(Equals(read("f")["timedOut"],true) && BusSnapshot(bus)["missionId"]==null,"raw telemetry");
                    d.Receive(Message(3,"/takeover",101),101);
                    end.Set();
                    Require(result("f").Str("kind")=="interrupted" && d.HasOutput && permit.Manual &&
                        profile.Offset==4 && launches==1 && owner.Effects==0,"takeover");
                    d.Pop();
                    Require(!d.HasOutput && Equals(read("f")["after"],1),"duplicated flight reply");
                    Console.WriteLine("PASS one Director / two sources, same brain, private replies, deduplication, question, Telegram takeover");
                }finally{end.Set();d.Halt(false);Settle(d,103);}
            }
        }
        static void CheckOperatorCompletion(EventBus bus)
        {
            using(var owner=new InputAuthority(5000,()=>0)){
                var permit=new FlightPermit(owner,t=>owner.Grant("test",1,"run",t,new Demo()),s=>{});
                var profile=Sample();
                var d=new Director(profile,x=>{},s=>new Intent("mission","","Panel"),(l,t)=>{
                    l.Fact="Panel verified";l.Outcome="done";l.Done=true;
                },100,null,permit);
                d.Events=bus;
                string epoch=AsJson(d.Command(new Map{{"action","operator_status"}},true,101,true)).Str("epoch");
                var send=new Map{{"action","operator_send"},{"id","a1"},{"text","test mission"},{"epoch",epoch}};
                Require(AsJson(d.Command(send,false,101,true)).Str("error")=="offline","offline admission");
                Require(Equals(AsJson(d.Command(send,true,101,true))["accepted"],true),"not accepted");
                Settle(d,101);
                var read=new Map{{"action","operator_wait"},{"id","a1"},{"timeoutMs",0}};
                var result=AsJson(bus.Request(read,()=>false));
                var final=result.Items("messages",1)[0].AsMap();
                Require(Equals(result["terminal"],true) && final.Str("kind")=="done" &&
                    final.Str("text").Contains("Panel verified") && !d.HasOutput && owner.Effects==0 &&
                    !Json.Encode(result).Contains("pilotRun"),"operator final");
                read["after"]=1;
                Require(((object[])AsJson(bus.Request(read,()=>false))["messages"]).Length==0,"terminal replay");
                Console.WriteLine("PASS local Senior to pilot to local final / no Telegram send or telemetry");
            }
        }
    }
}
#endif
