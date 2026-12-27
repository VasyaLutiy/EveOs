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
        static EveObservation Look(string ship,string type="Astero",string system="Irnin",string station="Irnin VIII - Moon 8 - Bureau")
        {
            return EveObservation.Parse(Json.Encode(new {place="hangar",ship,type,system,station}),1);
        }
        static void LabelTests()
        {
            // The name belongs to the player, the client prints the type after it.
            foreach(var name in new[]{"*Мой - Astero (Astero)","Мой - Astero","<Мой> - [Astero] (Astero)","\"Мой\" & : - / Astero +"}) {
                var seen=Look(name);
                Require(seen.Unread.Length==0 && seen.Report.Contains("Корабль — Astero. Имя корабля — Мой") &&
                    !seen.Report.Contains("*") && !seen.Report.Contains("(Astero)") && seen.Report.Contains("Irnin VIII"),"ship name "+seen.Report);
            }
            foreach(var name in new[]{"***","https://example.com/x","1234567890:"+new string('a',35),"sk-"+new string('b',30),
                "bearer abc","name@example",new string('x',97)}) {
                var seen=Look(name);
                Require(String.Join(",",seen.Unread)=="ship" && seen.Report.Contains("Корабль — Astero. Имя корабля — не прочитано") &&
                    seen.Report.Contains("Irnin VIII") && !seen.Report.Contains(name),"unread name "+seen.Report);
            }
            var part=Look("317",system:"Irnin<script>");
            Require(String.Join(",",part.Unread)=="system" && part.Report.Contains("Система — не прочитано") &&
                part.Report.Contains("317") && part.Report.Contains("Irnin VIII"),"one bad field");
            var none=Look("*","A*","B*","C*");
            Require(none.Unread.Length==4 && none.Report.Contains("Виден ангар") && !none.Report.Contains("*"),"all fields bad");
            Require(Look(null,null,null,null).Unread.Length==0 && Look("","","","").Unread.Length==0,"empty fields");
            foreach(var json in new[]{"{\"place\":\"hangar\",\"ship\":1,\"type\":null,\"system\":null,\"station\":null}",
                "{\"place\":\"hangar\",\"ship\":null,\"type\":null,\"system\":null}","{\"place\":\"dock\",\"ship\":null,\"type\":null,\"system\":null,\"station\":null}",
                "{\"place\":\"hangar\",\"ship\":null,\"type\":null,\"system\":null,\"station\":null,\"note\":\"x\"}"})
                try { EveObservation.Parse(json,1);throw new Exception("loose schema"); }
                catch(InvalidOperationException) {} catch(ArgumentException) {}
            // The phone, control.log and the code agree, whatever the exception was.
            foreach(var pair in new Dictionary<string,Exception>{{"timeout",new TimeoutException()},{"capture_timeout",new TimeoutException("capture_timeout")},
                {"senior_incomplete",new InvalidOperationException("senior_incomplete")},{"io_error",new IOException("C:\\private")},
                {"app_server_closed",new IOException("app_server_closed")},{"internal_error",new Exception("private text")},
                {"codex_request_failed",new InvalidOperationException("turn/start failed -32000 private text")},{"usage_limit",new InvalidOperationException(PilotRpc.TurnCode("usageLimitExceeded","x"))}}) {
                var trace=new List<string>();
                var d=new Director(Sample(),x=>{},null,(l,t)=>{},100,(stop,q)=>{throw pair.Value;},null,trace.Add);
                d.Receive(Message(1,"/eve",100),100);Settle(d,100);
                var text=d.Pop();
                Require(trace.Contains("eve_refused_"+pair.Key) && text.Contains("Код "+pair.Key+".") && text.Contains(Refusal.Explain(pair.Key)) &&
                    !text.Contains("private") && !d.HasOutput,"refusal "+pair.Key+" / "+text);
            }
            var log=new List<string>();
            var partial=new Director(Sample(),x=>{},null,(l,t)=>{},100,(stop,q)=>Look("***"),null,log.Add);
            partial.Receive(Message(1,"/eve",100),100);Settle(partial,100);
            var shown=partial.Pop();
            Require(shown.Contains("Astero") && shown.Contains("Код invalid_label.") && log.Contains("eve_unread_ship invalid_label"),"partial answer");
            Console.WriteLine("PASS / player's ship name, one unreadable field, links and keys, strict schema, refusal code on the phone and in the log");
        }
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
                EveObservation.Parse(Json.Encode(new {place="space",ship="317",type="Astero",system="A",station="B"}),1);
                throw new InvalidOperationException("false station");
            } catch(InvalidOperationException e) { if(e.Message!="station_unverified") throw; }
            LabelTests();
            string report=EveObservation.Parse(Json.Encode(new {place="hangar",ship="317",type="Astero",system="A",station="B"}),1).Report;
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
            Require(d.Pop().Contains("Astero. Имя корабля — 317") && !d.HasOutput,"missing report");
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
        static void HostChecks()
        {
            foreach(var name in new[]{"EveOS","EveOS.DirectPilot","EveOS.DirectPilot.Profile","EveOS.DirectPilot.Profile.v4",
                "EveOS.DirectPilot.Profile.v5","EveOS.Mouse","EveOS.Click","EveOS.Hover","EveOS.Pointer"})
                Require(InputServer(name),"input server "+name);
            foreach(var name in new[]{"EveOS.Flight","EveOS.Starter","EveOS.Observe","EveOS.MouseDemo","EveOS.Navigator","NotEveOS",null})
                Require(!InputServer(name),"not input server "+name);
            var folder=SeniorBrain.DirectoryForTurn();
            string busy=null,channel=null;
            try {
                using(OpenVault(folder)) {
                    try { using(OpenVault(folder)) {} }
                    catch(IOException e) { busy=HostProblem(e); }
                }
            } finally { File.Delete(Path.Combine(folder,"running.lock"));SeniorBrain.Release(folder); }
            // Another pilot keeps the shared channel open, as DirectPilot does during its session.
            using(new InputHost(true,false)) {
                try { using(new InputHost(true,true)) {} }
                catch(IOException e) { channel=HostProblem(e); }
            }
            var texts=new List<string>{busy,channel,HostProblem(new IOException("disk")),
                HostProblem(new FileNotFoundException("x",@"C:\private\profile.yaml")),HostProblem(new InvalidOperationException("desktop_locked")),
                HostProblem(new InvalidOperationException("profile_missing")),HostProblem(new InvalidOperationException("wrong_bot"))};
            Require(channel!=null && channel.StartsWith("input_host_busy") && busy!=null && busy.StartsWith("senior_busy") && new HashSet<string>(texts).Count==texts.Count &&
                texts[3].Contains("profile.yaml") && !texts[3].Contains("private"),"host problems");

            // The operator must see both versions, even in a plain chat.
            var d=new Director(Sample(),x=>{},c=>{PilotProgram.RequireCli("eveos_pilot/0.181.0 (Windows)");return null;},(l,t)=>{},100);
            d.Receive(Message(1,"Привет",100),100);
            Settle(d,100);
            var answer=d.Pop();
            Require(answer.Contains("0.181.0") && answer.Contains("0.180.0"),"cli answer");
            Console.WriteLine("PASS / input servers of any version, distinct host causes, CLI versions in chat");
        }
        static int Tests()
        {
            try {
                HostChecks();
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
                TalkChecks();
                CloseChecks();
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
