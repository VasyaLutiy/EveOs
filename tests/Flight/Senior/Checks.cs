using System;
using System.IO;
using System.Threading;
using System.Diagnostics;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    static partial class SeniorProgram
    {
        static Map Message(long n,string text,long now,long user=13,long chat=13)
        {
            return new Map {{"update_id",n},{"message",new Map {
                {"from",new Map{{"id",user},{"is_bot",false}}},
                {"chat",new Map{{"id",chat},{"type","private"}}},{"text",text},{"date",now}}}};
        }
        static Profile Sample()
        {
            return new Profile { Bot=11,Chat=13,User=13,Token="offline-test-no-credential" };
        }
        static void Settle(Director d,long now,int limit=3000)
        {
            var clock=Stopwatch.StartNew();
            do { d.Tick(now+clock.ElapsedMilliseconds/1000);Thread.Sleep(20); } while(d.Busy && clock.ElapsedMilliseconds<limit);
            Require(!d.Busy,"timeout");
        }
        static void Drain(Director d) { while(d.HasOutput) d.Pop(); }
        static void ObservationTests()
        {
            var window=new Map{{"found",true},{"pid",1},{"active",false},{"minimized",false}};
            Require(EveCapture.Observable(window),"background");
            window["minimized"]=true;
            Require(EveCapture.Identified(window) && !EveCapture.Observable(window),"minimized");
            window["ambiguous"]=true;
            Require(!EveCapture.Identified(window),"ambiguous client");
            foreach(var phrase in new[]{"не проверь eve","а если скажу проверь eve?","«проверь EVE»",
                "проверь EVE и нажми undock","проверь статус тренажёра","какой статус EVE?"})
                Require(!EveObservation.Requested(phrase),"indirect observation");
            foreach(var phrase in new[]{"Старшая, проверь EVE","Старшая, проверь  EVE","Старшая, проверь ЕVЕ)",
                "Астра, проверь, пожалуйста, EVE","проверь\u00a0статус EVE","проверь Еву","/eve"})
                Require(EveObservation.Requested(phrase),"direct observation");
            try {
                EveCapture.CheckTools(new object[]{new Map{{"name","get_window"}},new Map{{"name","screenshot"}},new Map{{"name","click"}}});
                throw new InvalidOperationException("unsafe tools");
            } catch(InvalidOperationException e) { if(e.Message!="capture_tools_mismatch") throw; }
            try {
                EveObservation.Parse(Json.Encode(new {place="space",ship="317",system="A",station="B"}));
                throw new InvalidOperationException("false station");
            } catch(InvalidOperationException e) { if(e.Message!="station_unverified") throw; }
            string report=EveObservation.Parse(Json.Encode(new {place="hangar",ship="317 (Astero)",system="A",station="B"}));
            int reads=0,flights=0;
            var p=Sample();
            var d=new Director(p,x=>{},null,(l,t)=>flights++,100,(stop,q)=>{
                if(Interlocked.Increment(ref reads)>1) stop.WaitHandle.WaitOne(2000);
                return new EveObservation(report,101);
            });
            d.Receive(Message(1,"/eve",100,99),100);
            d.Receive(Message(2,"/eve",99),100);
            Require(!d.Busy && reads==0,"foreign observation");
            Drain(d);
            d.Receive(Message(3,"/status",100),100);
            string initial=d.Pop();
            Require(initial.Contains("Нет наблюдения") && initial.Contains("Тренажёр") &&
                initial.Contains("/eve") && !d.Busy && reads==0,"status before first observation");
            d.Receive(Message(4,"Старшая, проверь EVE",101),101);
            d.Receive(Message(4,"/eve",101),101);
            Settle(d,101);
            Require(d.Pop().Contains("317 (Astero)") && !d.HasOutput,"missing report");
            d.Receive(Message(5,"/status",104),104);
            Require(d.Pop().Contains("3 с назад") && reads==1 && flights==0 && !p.Running,"status triggered capture");
            d.Receive(Message(6,"/eve",105),105);
            Require(SpinWait.SpinUntil(()=>reads==2,1000),"observation start");
            d.Receive(Message(7,"/eve",105),105);
            d.Receive(Message(8,"/undock",105),105);
            d.Receive(Message(9,"/stop",105),105);
            Drain(d);Settle(d,105);
            Require(!d.HasOutput && flights==0 && reads==2 && !d.Status(106).Contains("Astero"),"late observation");
            Console.WriteLine("PASS / capture-only MCP, private explicit look, cached status, no replay or late report");
        }
        static int Tests()
        {
            try {
                var p=Sample();
                int turns=0,launches=0;
                Func<string,Intent> think=context=>{
                    Require(!context.Contains(p.Token),"leak");
                    Interlocked.Increment(ref turns);
                    return new Intent("order","","DOCK");
                };
                Action<PanelLink,string> simulate=(l,t)=>{Interlocked.Increment(ref launches);l.Done=true;};
                var d=new Director(p,x=>{},think,simulate,100);
                d.Receive(Message(1,"/dock",100,12),100);
                d.Receive(Message(2,"/dock",100,13,14),100);
                var group=Message(3,"/dock",100);group["message"].AsMap()["chat"].AsMap()["type"]="group";
                d.Receive(group,100);
                var f=Message(4,"летим",100);f["message"].AsMap()["forward_origin"]=new Map();
                d.Receive(f,100);
                d.Receive(new Map{{"update_id",5},{"edited_message",new Map()}},100);
                d.Receive(Message(6,p.Token,100),100);
                Require(!d.HasOutput && !d.Busy && launches==0 && turns==0,"foreign");
                Console.WriteLine("PASS / sender, chat, group, forward, edit, credential");
                d.Receive(Message(7,"А если бы мы нажали DOCK? ))",100),100);
                Settle(d,100);
                Require(launches==0 && turns==1 && d.Pop().Contains("Уточни"),"joke");
                d.Receive(Message(8,"/dock",101),101);
                Settle(d,101);
                d=new Director(p,x=>{},think,simulate,102);
                d.Receive(Message(8,"/dock",102),102);
                d.Receive(Message(9,"/dock",101),103);
                Require(launches==1 && turns==1 && !d.Busy,"duplicate");
                Console.WriteLine("PASS / joke, one order, replay after restart, old timestamp");
                Drain(d);d.Receive(Message(10,"/demo",104),104);Drain(d);
                for(int i=0;i<5;i++) d.Tick(108+i);
                Require(d.Pop().Contains("пробы") && !d.HasOutput,"duplicate alert");
                d.Tick(115);
                Require(d.Pop().Contains("миновала") && !d.HasOutput,"recovery");
                d.Lost();d.Lost();d.Online(123);
                Require(d.Pop().Contains("восстановлена") && !d.HasOutput,"offline summary");
                d.Receive(Message(11,"/undock",116),123);
                Require(!d.Busy && launches==1,"queued order");
                Console.WriteLine("PASS / 5 events -> one alert, one update, one reconnect summary");
                bool stopped=false;
                var targets=new List<string>();
                var ready=new ManualResetEventSlim();
                d=new Director(Sample(),x=>{},think,(l,t)=>{
                    lock(targets) targets.Add(t);
                    if(t=="DOCK") {
                        l.Attach(()=>stopped=true,_=>true);
                        ready.Set();
                        SpinWait.SpinUntil(()=>l.Stopping,2000);
                        l.Detach(false);
                    } else l.Done=true;
                },1);
                d.Receive(Message(21,"/dock",2),2);
                Require(ready.Wait(1000),"pilot start");
                d.Receive(Message(22,"/status",3),3);
                d.Receive(Message(23,"/undock",4),4);
                Settle(d,4);
                Require(stopped && String.Join(",",targets)=="DOCK,UNDOCK","handoff");
                Console.WriteLine("PASS / status and replacement only after local stop");
                var root=SeniorBrain.DirectoryForTurn();
                try {
                    using(var vault=new Vault(root)) {
                        vault.Save(p);
                        vault.Save(p);
                        var state=vault.Load();
                        Require(state.Token==p.Token && state.Offset==p.Offset && state.Recent.Count==p.Recent.Count,"dpapi");
                        vault.Unlink();
                    }
                    Console.WriteLine("PASS / DPAPI encrypted save, replace, reload and unlink");
                } finally { File.Delete(Path.Combine(root,"running.lock"));SeniorBrain.Release(root); }
                ObservationTests();
                return CheckHandoff(false);
            } catch(InvalidOperationException e) { Console.Error.WriteLine("FAIL / "+PilotRpc.Safe(e.Message));return 1; }
        }

        static int VerifyOnCodex()
        {
            var p=Sample();
            int launches=0;
            var d=new Director(p,x=>{},SeniorBrain.Answer,(link,target)=>{
                Interlocked.Increment(ref launches);Launch(link,target);
            },Now()-1);
            d.Receive(Message(101,"Привет, Старшая! А что если бы Малая нажала DOCK? )) Пока просто обсуждаем.",Now()),Now());
            Settle(d,Now(),90000);
            Require(launches==0 && p.Recent.Count==2,"discussion");
            Console.WriteLine("CHAT / "+d.Pop());
            d.Receive(Message(102,"Старшая, отправь Малую нажать DOCK на тренажёре сейчас.",Now()),Now());
            Settle(d,Now(),180000);
            while(d.HasOutput) Console.WriteLine("BOT / "+d.Pop());
            Require(launches==1 && p.Fact.Contains("подтвердила DOCK"),"pilot");
            return 0;
        }
    }
}
