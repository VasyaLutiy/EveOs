using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    static partial class SeniorProgram
    {
        static void TelemetryChecks()
        {
            var reading=Json.Parse("{\"shipTelemetry\":{\"mwd\":\"unknown\",\"cloak\":\"inactive\",\"fresh\":true,\"ageMs\":120,\"confidence\":\"partial\","+
                "\"reason\":\"transition_pending\",\"hugeHud\":{\"modules\":{\"mwd\":{\"status\":\"unknown\",\"slot\":null,\"reason\":\"not_seen\"},"+
                "\"cloak\":{\"status\":\"identified\",\"slot\":\"upper-2\",\"reason\":null}}}}}").AsMap();
            Require(PilotFeedback.Telemetry(reading)==" mwd=unknown cloak=inactive fresh=true ageMs=120 confidence=partial reason=transition_pending"+
                " mwdIcon=unknown/not_seen cloakIcon=identified/upper-2","telemetry "+PilotFeedback.Telemetry(reading));
            reading["shipTelemetry"].AsMap()["reason"]="data:image/jpeg;base64,AAAA";
            Require(PilotFeedback.Telemetry(reading).Contains(" reason=other") && PilotFeedback.Telemetry(new Map())==" telemetry=none","telemetry text");
            using(var owner=new InputAuthority(5000,()=>0)) {
                var lines=new List<string>();
                using(var stage=new MissionStage(owner.Grant("sim",1,"one","t",new Demo()),new PanelLink(),lines.Add,RolePolicy.Current)) {
                    stage.Invoke("a","eveos_get_window",new Map());stage.Invoke("b","eveos_focus_game",new Map());
                    stage.Invoke("c","eveos_screenshot",new Map());
                    stage.Invoke("d","eveos_ship_telemetry",new Map{{"action","sample"}});
                    var line=lines.FindLast(s=>s.StartsWith("ok ship_telemetry"));
                    Require(lines.Contains("request ship_telemetry action=sample") && line.Contains(" mwd=") && line.Contains(" cloak=") && line.Contains(" confidence="),"telemetry line "+line);
                    Console.WriteLine("FLIGHT LOG / "+line);
                    owner.Pause();
                }
            }
            Console.WriteLine("PASS / ship_telemetry line names module states and the reason of unknown");
        }
        static void TalkChecks()
        {
            TelemetryChecks();
            // Names in EVE carry any punctuation. Links and keys do not pass.
            const string names="*Стан*: 'A' \"B\" / C & D + [E] <F> Task-9 Sk-7 : готово";
            Require(PilotReports.Valid(names) && PilotReports.Note(names,240)==names && Telegram.Safe(names),"names");
            Require(PilotReports.Note("Док\r\n подтверждён",240)=="Док подтверждён" && PilotReports.Line("a\nb",320)=="a b","line break");
            string key="1234567890:"+new string('a',35);
            foreach(var secret in new[]{key,"https://example.com/x","sk-"+new string('b',30),"@somebody","bearer abcdef","www.example.com"}) {
                var note=PilotReports.Note("Док на "+secret+" подтверждён",240);
                Require(!note.Contains(secret) && note.StartsWith("Док на [скрыто]") && note.EndsWith("подтверждён"),"hidden "+note);
            }
            var longer=PilotReports.Note(String.Join(" ",Enumerable.Repeat("слово",90)),240);
            Require(longer.Length<=240 && longer.EndsWith("…") && PilotReports.Note(" \n",240)==null && PilotReports.Note(null,240)==null,"length");
            using(var owner=new InputAuthority(5000,()=>0)) {
                var link=new PanelLink();
                using(var stage=new MissionStage(owner.Grant("sim",1,"one","t",new Demo()),link,s=>{},RolePolicy.Current)) {
                    stage.Invoke("a","eveos_get_window",new Map());stage.Invoke("b","eveos_focus_game",new Map());
                    stage.Invoke("c","eveos_screenshot",new Map());
                    owner.Pause();
                    var result=stage.Validate(Json.Encode(new {status="done",frame=stage.Frame,fact=names+"\n"+key+" "+new string('я',260),reason=(string)null}));
                    Require(Equals(result["status"],"done") && link.Fact.Contains("Стан") && !link.Fact.Contains(key),"finished order lost");
                    MustDeny(()=>stage.Validate(Json.Encode(new {status="done",frame=stage.Frame,fact=" ",reason=(string)null})));
                }
            }
            foreach(var pair in new Dictionary<string,object>{{"invalid_reply",new {intent="chat",reply="",order="",skills=new string[0]}},
                {"invalid_order",new {intent="mission",reply="",order="",skills=new string[0]}},{"invalid_question",new {intent="observe",reply="",order="https://a.b",skills=new string[0]}},
                {"invalid_skills",new {intent="mission",reply="",order="Док",skills=new[]{"none"}}},{"invalid_intent",new {intent="",reply="",order="",skills=new string[0]}}})
                try { SeniorBrain.ParseFlight(Json.Encode(pair.Value));throw new Exception("accepted "+pair.Key); }
                catch(InvalidDataException e) { Require(Refusal.Code(e)==pair.Key,pair.Key+" "+e.Message); }
                catch(ArgumentException e) { Require(Refusal.Code(e)==pair.Key,pair.Key+" "+e.Message); }
            Console.WriteLine("PASS / EVE punctuation, line breaks and long notes keep a finished order, links and keys hidden, distinct decision codes");

            var folder=SeniorBrain.DirectoryForTurn();
            string file=Path.Combine(folder,ConversationLog.FileName);
            Func<string> text=()=>File.Exists(file)?File.ReadAllText(file):"";
            try {
                var now=new DateTime(2026,12,27,12,0,0,DateTimeKind.Utc);
                var p=new Profile{Bot=555000111,Chat=777000222,User=777000333,Token="1234567890:"+new string('T',35)};
                var trace=new List<string>();
                using(var owner=new InputAuthority(5000,()=>0)) {
                    var permit=new FlightPermit(owner,t=>owner.Grant("sim",1,"one",t,new Demo()),s=>{});
                    string outcome="done";
                    var d=new Director(p,x=>{},ctx=>{
                        var line=(string)Json.Parse(ctx).AsMap()["current"];
                        if(line=="сбой") throw new TimeoutException();
                        if(line=="лети") return new Intent("mission","","Осмотри <ангар>\nи доложи"){Skills=new[]{"eve-flight"}};
                        return new Intent("chat","Ответ Старшей");
                    },(l,t)=>{
                        l.Reports.Image(1,DateTime.UtcNow.Ticks);
                        l.Reports.Take(new Map{{"report",new Map{{"frame",1},{"summary","Щит 100%"}}}},s=>{});
                        if(outcome=="io") throw new IOException("C:\\private\\path");
                        l.Fact="Отчёт Малой — итог "+outcome;l.Outcome=outcome;l.Done=outcome=="done";
                    },100,null,permit,trace.Add);
                    d.Talk=new ConversationLog(folder,"0123456789abcdef",p,()=>now);
                    long n=0,at=101;
                    Func<string,string> send=line=>{
                        d.Receive(Message(++n,line,at,p.User,p.Chat),at);Settle(d,at);at+=2;
                        var got=new List<string>();while(d.HasOutput) got.Add(d.Pop());return String.Join("\n",got);
                    };
                    send("Привет, чат 777000222, ключ sk-"+new string('k',30).Substring(0,8));
                    send("лети");
                    string all=text();
                    foreach(var part in new[]{"01234567 ОПЕРАТОР | Привет","СТАРШАЯ | Ответ Старшей","ПОРУЧЕНИЕ МАЛОЙ | Осмотри <ангар> / и доложи Навыки: eve-flight.",
                        "МАЛАЯ · кадр 1 | Щит 100%","ИТОГ | done. Отчёт Малой — итог done"}) Require(all.Contains(part),"missing "+part+"\n"+all);
                    foreach(var pair in new Dictionary<string,string>{{"blocked","pilot_blocked"},{"uncertain","pilot_uncertain"},{"io","io_error"},{"","no_result"}}) {
                        outcome=pair.Key;
                        var said=send("лети");
                        Require(said.Contains("Код "+pair.Value+".") && said.Contains(Refusal.Explain(pair.Value)) && !said.Contains("private") &&
                            trace.Contains("flight_closed_"+pair.Value) && text().Contains("ИТОГ | "+pair.Value),"outcome "+pair.Key+" / "+said);
                    }
                    Require(send("сбой").Contains("Код timeout.") && trace.Contains("senior_refused_timeout") && text().Contains("ОТКАЗ | timeout"),"brain failure");
                    var photo=Message(++n,"x",at,p.User,p.Chat);photo["message"].AsMap().Remove("text");
                    d.Receive(photo,at);
                    Require(d.Pop().Contains("Код message_not_text.") && trace.Contains("message_not_text"),"photo");
                    var stranger=Message(++n,"x",at,5,5);stranger["message"].AsMap().Remove("text");
                    int size=text().Length;
                    d.Receive(stranger,at);d.Receive(Message(++n,"чужой",at,5,5),at);
                    Require(!d.HasOutput && text().Length==size,"stranger recorded");
                    d.Receive(Message(++n,"мой ключ "+p.Token,at,p.User,p.Chat),at);
                    Require(d.Pop().Contains("Код message_unsafe.") && !d.HasOutput && text().Contains("message_unsafe. Текст не сохранён"),"pasted token");
                    d.Receive(Message(++n,"поздно",at-95,p.User,p.Chat),at);
                    Require(d.Pop().Contains("Код message_expired.") && trace.Contains("message_expired"),"expired");
                    d.Talk.Write("ПРОБА",p.Token+" "+key+" data:image/jpeg;base64,"+new string('Q',300)+" 777000333 555000111 bearer zzz\r\nвторая строка");
                    all=text();
                    foreach(var secret in new[]{p.Token,key,"777000222","777000333","555000111","QQQ","base64","zzz"}) Require(!all.Contains(secret),"leak "+secret);
                    Require(all.Contains("вторая строка") && all.Split('\n').Length==File.ReadAllLines(file).Length+1,"one line per entry");
                    Require(!trace.Any(s=>s.Contains("Привет") || s.Contains("private") || s.Contains("777000")),"text in control.log");
                    var gone=send("/forget");
                    Require(gone.Contains("журнал удалены") && !File.Exists(file) && p.Recent.Count==0,"forget");
                    using(new FileStream(file,FileMode.Create,FileAccess.Write,FileShare.None)) {
                        gone=send("/forget");
                        Require(gone.Contains("Код log_not_deleted.") && !d.Busy,"forget failure hidden");
                    }
                    File.Delete(file);
                    owner.Panic();d.Tick(at);
                    Require(d.Pop().Contains("блокировка") && text().Contains("причина panic"),"panic cause");
                }
                using(var simulation=new InputAuthority(5000,()=>0)) simulation.RecoverAfterInspection();
                File.Delete(file);
                // Age and size limits.
                var talk=new ConversationLog(folder,"run",p,()=>now,20000);
                talk.Write("A","старое");now=now.AddDays(4);talk.Write("A","свежее");now=now.AddDays(4);talk.Write("A","новое");
                Require(!text().Contains("старое") && text().Contains("свежее") && text().Contains("новое"),"age");
                for(int i=0;i<400;i++) talk.Write("A",i+" "+String.Join(" ",Enumerable.Repeat("ж",60)));
                Require(new FileInfo(file).Length<=20400 && text().Contains("| 399 ") && !text().Contains("свежее"),"size");
                now=now.AddDays(30);new ConversationLog(folder,"run",p,()=>now);
                Require(!File.Exists(file),"old file kept after restart");
                // The same file name rules as the service: cause and nothing else.
                var control=ControlLog.Open(folder,"run");
                Parallel(control);
                Require(File.ReadAllLines(Path.Combine(folder,"control.log")).Length==200,"parallel control log");
            } finally {
                ConversationLog.Erase(folder);File.Delete(Path.Combine(folder,"control.log"));SeniorBrain.Release(folder);
            }
            Console.WriteLine("PASS / local conversation log: both sides, order, report, codes, no token, ids or images, age and size limits, /forget");
        }
        static void Parallel(Action<string> write)
        {
            var threads=Enumerable.Range(0,4).Select(n=>new Thread(()=>{for(int i=0;i<50;i++) write("label");})).ToArray();
            foreach(var t in threads) t.Start();
            foreach(var t in threads) t.Join();
        }
    }
}
