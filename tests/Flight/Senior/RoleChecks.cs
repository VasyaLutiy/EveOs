#if CAPTURE_ONLY
using System;
using System.Linq;
using System.Threading;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    static partial class SeniorProgram
    {
        static void MustDeny(Action act)
        {
            try { act(); }
            catch(InvalidOperationException) {return;}
            catch(System.IO.InvalidDataException) {return;}
            catch(ArgumentException) {return;}
            throw new InvalidOperationException("unexpected_permission");
        }
        static void PromptChecks()
        {
            var folder=SeniorBrain.DirectoryForTurn();
            var path=Path.Combine(folder,"senior.md");
            try {
                MustDeny(()=>Prompts.ReadFrom(folder,"../senior"));
                MustDeny(()=>Prompts.ReadFrom(folder,"senior"));
                File.WriteAllText(path,"  \n");
                MustDeny(()=>Prompts.ReadFrom(folder,"senior"));
                File.WriteAllBytes(path,new byte[]{0xc3,0x28});
                MustDeny(()=>Prompts.ReadFrom(folder,"senior"));
                File.WriteAllText(path,new string('x',65537));
                MustDeny(()=>Prompts.ReadFrom(folder,"senior"));
                File.WriteAllText(path,"Первая версия",System.Text.Encoding.UTF8);
                var original=Prompts.ReadFrom(folder,"senior");
                File.WriteAllText(path,"Новая версия");
                Require(original=="Первая версия" && Prompts.ReadFrom(folder,"senior")=="Новая версия","prompt_reload");
                Require(Prompts.PilotInstructions(true,false,false).Contains(FlightStage.ReasonCodes),"flight_reasons");
                Console.WriteLine("PASS / prompt reload, UTF-8, size, missing, empty and unlisted prompts");
            } finally {File.Delete(path);SeniorBrain.Release(folder);}
        }
        static void RoleChecks()
        {
            PromptChecks();
            WorkspaceChecks(false);
            CorrectionChecks();
            ReportingChecks();
            const string limited="{\"version\":1,\"senior\":[\"atlas\",\"dispatch_pilot\"],"+
                "\"pilot\":[\"get_window\",\"screenshot\"],\"skills\":[]}";
            var rights=RolePolicy.Parse(limited);
            Require(!rights.Flight && rights.Dispatch && !rights.Skill("eve-flight"),"profile");
            MustDeny(()=>RolePolicy.Parse(limited.Replace("atlas","click")));
            MustDeny(()=>RolePolicy.Parse(limited.Replace("atlas","atlas\",\"atlas")));
            MustDeny(()=>RolePolicy.Parse(limited.Replace("\"version\":1","\"version\":1,\"version\":1")));
            MustDeny(()=>RolePolicy.Parse(limited.Replace("screenshot","unknown_tool")));
            Require(MissionStage.Catalog(rights).Length==2,"mouse_catalog");
            using(var owner=new InputAuthority(5000,()=>0)) {
                var channel=owner.Grant("sim",1,"one","first",new Demo());
                using(var stage=new MissionStage(channel,new PanelLink(),s=>{},rights)) {
                    stage.Invoke("a","eveos_get_window",new Map());
                    stage.Invoke("b","eveos_screenshot",new Map{{"profile","FULL"}});
                    MustDeny(()=>stage.Invoke("c","eveos_press_key",new Map()));
                    Require(owner.Effects==0,"denied_effect");
                }
                owner.Pause();
                channel=owner.Grant("sim",1,"two","second",new Demo());
                using(var stage=new MissionStage(channel,new PanelLink(),s=>{},RolePolicy.Current)) {
                    stage.Invoke("a","eveos_get_window",new Map());
                    stage.Invoke("b","eveos_focus_game",new Map());
                    stage.Invoke("c","eveos_click",new Map{{"sessionId",channel.SessionId},{"sourceFrameId",stage.Frame},
                        {"operationId","demo-1"},{"kind","left"},{"x",200},{"y",200},{"moveAway",false}});
                    stage.Invoke("d","eveos_screenshot",new Map());
                    stage.Invoke("e","eveos_press_key",new Map{{"sessionId",channel.SessionId},{"sourceFrameId",stage.Frame},
                        {"operationId","demo-2"},{"key","V"}});
                    stage.Invoke("f","eveos_screenshot",new Map());
                    owner.Pause();
                    stage.Validate(Json.Encode(new {status="done",frame=stage.Frame,fact="Virtual input verified",reason=(string)null}));
                }
            }
            Console.WriteLine("PASS / policy, denied tool, simulated mouse + keyboard, fresh observation");
            using(var nav=new SeniorTools(rights)) {
                Require(nav.Catalog.Length==1 && nav.Allows("atlas"),"nav_catalog");
                MustDeny(()=>nav.Invoke(new Map{{"tool","navigator"},{"callId","1"},{"arguments",new Map()}}));
                var answer=Json.Parse(Json.Encode(nav.Invoke(new Map{{"tool","atlas"},{"callId","2"},
                    {"arguments",new Map{{"action","list"}}}}))).AsMap();
                Require(Equals(answer.Get("success"),true),"atlas_read");
            }
            Console.WriteLine("PASS / local Navigator MCP, atlas read and denied navigator call");
            using(var nav=new SeniorTools(RolePolicy.Parse(limited.Replace("atlas","celestial")))){
                Require(nav.Catalog.Length==1 && nav.Allows("celestial") && !nav.Allows("atlas"),"sky_catalog");
                var answer=Json.Encode(nav.Invoke(new Map{{"tool","celestial"},{"callId","sky"},
                    {"arguments",new Map{{"action","cone"},{"system","Simbeloud"},{"origin","Simbeloud VI - Moon 1"},
                        {"target","Simbeloud V - Asteroid Belt 1"},{"angle",5}}}}));
                Require(answer.Contains("2.423846455"),"sky_result");
            }
            Console.WriteLine("PASS / Senior celestial only, Simbeloud cone");
            using(var owner=new InputAuthority(5000,()=>0)) {
                var permit=new FlightPermit(owner,t=>owner.Grant("sim",1,"one",t,new Demo()),s=>{});
                int launches=0;
                const string dock="Пристыкуйся к ближайшей станции.";
                MustDeny(()=>SeniorBrain.ParseFlight(Json.Encode(new {intent="mission",reply="",order="",skills=new string[0]})));
                MustDeny(()=>SeniorBrain.ParseFlight(Json.Encode(new {intent="chat",reply="Ок",order=dock,skills=new string[0]})));
                var d=new Director(Sample(),x=>{},ctx=>{
                    var input=Json.Parse(ctx).AsMap();
                    string text=(string)input["current"];
                    if(text=="Обсудим полёт?" || text=="Не стыкуйся") return new Intent("chat","Ок");
                    if(text=="паркуйте корабль на станцию") return new Intent("chat","На исходную или ближайшую?");
                    if(text=="да куда угодно") Require(ctx.Contains("ближайшую"),"missing_context");
                    return SeniorBrain.ParseFlight(Json.Encode(new {intent="mission",reply="",order=dock,skills=new[]{"eve-flight"}}));
                },(l,t)=>{
                    Require(l.MissionOrder==dock && l.Skills.Single()=="eve-flight","mission_scope");
                    launches++;l.Fact="Тренажёр";l.Done=true;
                },100,null,permit);
                int i=0;
                foreach(var text in new[]{"Обсудим полёт?","Не стыкуйся","паркуйте корабль на станцию","да куда угодно",
                    "припаркуйся на ближайшей станции","/pilot пристыкуйся к ближайшей станции"}) {
                    i++;
                    d.Receive(Message(i,text,100+i),100+i);Settle(d,100+i);
                    Require(launches==Math.Max(0,i-3) && !permit.Used,"mission_dispatch");
                }
            }
            Console.WriteLine("PASS / natural orders, clarification, optional shortcut, structured order and no action on chat");
        }
        static void ReportingChecks()
        {
            PilotReports.Attach(MissionStage.Catalog(RolePolicy.Current));
            PilotReports.Attach(FlightStage.Tools());
            int reads=0,dialogs=0;
            using(var owner=new InputAuthority(5000,()=>0))
            using(var ready=new ManualResetEventSlim())
            using(var finish=new ManualResetEventSlim()) {
                var permit=new FlightPermit(owner,t=>owner.Grant("mock",1,"run",t,new Demo()),s=>{});
                PanelLink active=null;
                var d=new Director(Sample(),x=>{},ctx=>{
                    dialogs++;
                    var input=Json.Parse(ctx).AsMap();
                    Require(!ctx.Contains("data:image") && !ctx.Contains("screenshot"),"raw context");
                    if(dialogs==1) {
                        Require(((string)input["card"]).Contains("ещё нет"),"premature report");
                        return new Intent("chat","Пока жду данные.");
                    }
                    if(dialogs==2) {
                        Require(ctx.Contains("7 с назад") && ctx.Contains("щиты"),"missing report");
                        return new Intent("chat","Щиты целы по последним данным.");
                    }
                    return SeniorBrain.ParseFlight(Json.Encode(new {intent="observe",reply="",order="Что видно в грузе?",skills=new string[0]}));
                },(l,t)=>{
                    active=l;ready.Set();Require(finish.Wait(5000),"report test timeout");
                },100,(stop,q)=>{reads++;Require(q=="Что видно в грузе?","missing question");return new EveObservation("Груз не виден.",150);},permit);
                Func<int,string,long,string> send=(id,line,time)=>{
                    d.Receive(Message(id,line,time),time);
                    for(int i=0;i<400 && !d.HasOutput;i++) {d.Tick(time);Thread.Sleep(2);}
                    Require(d.HasOutput,"missing reply");
                    return d.Pop();
                };
                d.Receive(Message(1,"/flight",101),101);
                try {
                    Require(ready.Wait(3000),"no pilot");
                    Drain(d);
                    Require(send(2,"Где мы сейчас?",102).Contains("жду") && dialogs==1,"bypassed senior");
                    var r=active.Reports;
                    long epoch=new DateTime(1970,1,1).Ticks;
                    var data=new Map{{"frame",1},{"summary","Системы включены, щиты 100%."}};
                    var args=new Map{{"report",data},{"x",23}};
                    r.Image(1,epoch+103*TimeSpan.TicksPerSecond);
                    Require(r.Take(args,s=>{}).Count==1 && r.Last.Frame==1,"not stripped");
                    r.Image(2,epoch+106*TimeSpan.TicksPerSecond);
                    data["frame"]=2;r.Take(args,s=>{});
                    Require(send(3,"Как выдержали удар?",110).Contains("Щиты") && dialogs==2 && reads==0,"dialog");
                    data["summary"]="Броня 78%";data["frame"]=1;r.Take(args,s=>{});
                    data["frame"]=2;data["summary"]="https://example.com";r.Take(args,s=>{});
                    Require(r.Last.Frame==1,"invalid report accepted");
                    Require(send(4,"Старшая, проверь EVE",114).Contains("Запросила") && dialogs==3 && reads==0,"parallel observation");
                    data["summary"]="Груз не виден.";data["answerTo"]=1;r.Take(args,s=>{});
                    Require(r.Last.Frame==1 && !r.Ask("Другой вопрос"),"early answer");
                    r.Image(3,epoch+115*TimeSpan.TicksPerSecond);
                    Require(r.Request().Contains("reportRequest"),"missing request");
                    data["frame"]=3;data["answerTo"]=2;r.Take(args,s=>{});
                    Require(r.Last.Frame==1,"wrong request");
                    data["answerTo"]=1;r.Take(args,s=>{});
                    d.Tick(122);
                    var reply=d.Pop();
                    Require(reply.Contains("Груз") && reply.Contains("7 с назад") && reads==0,"missing answer");
                    d.Tick(124);
                    Require(!d.HasOutput && d.Status(146).Contains("могло измениться") && new PanelLink().Reports.Last==null,"old report");
                    Require(send(5,"/eve",146).Contains("Груз") && reads==0,"parallel image");
                } finally {finish.Set();}
                Settle(d,147);Drain(d);
                Require(send(6,"А что в трюме?",150).Contains("Груз") && reads==1 && dialogs==4,"idle observer");
            }
            Console.WriteLine("PASS / free dialog, arbitrary pilot questions, age, duplicate and stale data, no parallel capture");
        }
        static Map Feedback(object response)
        {
            var result=Json.Parse(Json.Encode(response)).AsMap();
            Require(Equals(result.Get("success"),false),"expected refusal");
            return Json.Parse((string)result.Items("contentItems",1)[0].AsMap()["text"]).AsMap();
        }
        static void CorrectionChecks()
        {
            var policy=RolePolicy.Current;
            var entries=new List<string>();
            var keys=RolePolicy.Keys().Names;
            Require(keys.Contains("Alt+C") && keys.Contains("Alt+P") && keys.Contains("Ctrl+D"),"missing Astra keys");
            foreach(var action in new[]{"click","hover"}) {
                using(var owner=new InputAuthority(5000,()=>0)) {
                    var channel=owner.Grant("sim",1,"one",action,new Demo());
                    using(var stage=new MissionStage(channel,new PanelLink(),entries.Add,policy)) {
                        stage.Invoke("a","eveos_get_window",new Map());
                        stage.Invoke("b","eveos_focus_game",new Map());
                        long start=owner.Effects;
                        var args=new Map{{"sessionId",channel.SessionId},{"sourceFrameId",stage.Frame},
                            {"x",200},{"y",210},{"waitAfterMs",0}};
                        if(action=="click") {
                            args["operationId"]="private-canary";
                            args["kind"]="left";args["waitAfterMs"]=4500;
                        } else args["durationMs"]=1600;
                        var response=Feedback(stage.Invoke("bad","eveos_"+action,args));
                        string expected=action=="click"?"invalid_waitAfterMs":"invalid_durationMs";
                        Require(Equals(response.Get("reason"),expected) && Equals(response.Get("canCorrect"),true) &&
                            owner.Effects==start && channel.Current,"incorrect recovery "+Json.Encode(response));
                        args["durationMs"]=0;args["waitAfterMs"]=0;
                        if(action=="click") args["operationId"]="second";
                        var early=Feedback(stage.Invoke("early","eveos_"+action,args));
                        Require(Equals(early.Get("reason"),"fresh_frame_required") && owner.Effects==start,"early repeat");
                        stage.Invoke("refresh","eveos_screenshot",new Map());
                        args["sourceFrameId"]=stage.Frame;
                        stage.Invoke("valid","eveos_"+action,args);
                        Require(owner.Effects>start && entries.Count(s=>s.StartsWith("ok "+action+" "))==1,"corrected action");
                        stage.Invoke("verify","eveos_screenshot",new Map());
                        owner.Pause();
                        stage.Validate(Json.Encode(new {status="done",frame=stage.Frame,fact="verified",reason=(string)null}));
                        Require(!entries.Any(s=>s.Contains(channel.SessionId) || s.Contains("private-canary")) &&
                            entries.Any(s=>s.Contains("reason="+expected)),"unsafe or incomplete audit");
                    }
                }
            }
            var error=new Map{{"mode","mouse"},{"sessionId","demo"},{"reason","invalid_waitAfterMs"},
                {"status","rejected"},{"inputEvents",0},{"inputCompleted",false},{"releaseSucceeded",true}};
            Require(!PilotFeedback.CanCorrect("click",error,"demo",1),"input effect");
            foreach(var variant in new Map{{"status","unconfirmed"},{"inputEvents",1},{"inputCompleted",true},
                {"releaseSucceeded",false},{"moveAttempts",1},{"buttonEvents",1},{"sessionId","other"}}) {
                var copy=new Map(error);copy[variant.Key]=variant.Value;
                Require(!PilotFeedback.CanCorrect("click",copy,"demo",0),"unsafe "+variant.Key);
            }
            foreach(var reason in new[]{"pointer_moved","focus_or_geometry_changed","operator_input","wrong_foreground_client",
                "panic_stop","order_revoked","operation_already_seen","unknown","send_input_failed"}) {
                error["reason"]=reason;
                Require(!PilotFeedback.CanCorrect("click",error,"demo",0),"unsafe "+reason);
            }
            Console.WriteLine("PASS / click + hover rejected before input, fresh frame, one corrected action, guarded refusals and safe log");
        }
        static void VerifyCorrection()
        {
            using(var owner=new InputAuthority(5000))
            using(var board=new Bitmap(1280,1024))
            using(var font=new Font("Segoe UI",32,FontStyle.Bold,GraphicsUnit.Pixel)) {
                var demo=new Demo{TestBoard=board};
                var button=new Rectangle(310,360,640,180);
                Action<bool> draw=landed=>{
                    using(var g=Graphics.FromImage(board)) {
                        g.Clear(Color.FromArgb(14,25,43));
                        g.DrawString("TRAINER / Simbeloud / 317 (Astero)",font,Brushes.White,90,150);
                        if(landed) g.DrawString("HANGAR 317",font,Brushes.LightGreen,400,400);
                        else {
                            g.FillRectangle(Brushes.SteelBlue,button);
                            g.DrawString("DOCK",font,Brushes.White,550,410);
                        }
                    }
                };
                draw(false);
                bool injected=false,rejected=false,fresh=false;
                int clicks=0;
                var permit=new FlightPermit(owner,t=>owner.Grant("mock",1,"run",t,demo),s=>{
                    Console.WriteLine(s);
                    if(s.StartsWith("refused click reason=invalid_waitAfterMs effects=0 canCorrect=True")) rejected=true;
                    if(rejected && s.StartsWith("ok screenshot ")) fresh=true;
                    if(s.StartsWith("ok click ")) {
                        var cursor=demo.ReadCursor();
                        Require(fresh && button.Contains((int)cursor["x"],(int)cursor["y"]) && ++clicks==1,"mock_click");
                        draw(true);
                    }
                });
                Require(permit.Claim(true),"admission");
                var link=new PanelLink{Live=permit,Skills=new string[0],
                    MissionOrder="Тренажёр. Один раз нажми левую кнопку мыши по центру синей кнопки DOCK и проверь новый кадр. В отчёте укажи надпись ангара.",
                    SimulateRequest=(name,args)=>{
                        if(name=="click" && !injected) { args["waitAfterMs"]=4001;injected=true; }
                    }};
                using(var timer=new Timer(_=>permit.Pulse(),null,0,300)) {
                    try { Launch(link,"SIMULATED REFUSAL"); } finally { permit.End(); }
                }
                Require(link.Done && clicks==1 && link.Fact.Contains("317") && owner.Mode==ControlMode.Paused,"incomplete_correction");
                Console.WriteLine("PASS / Codex corrected a rejected request on a fresh frame, one simulated click");
            }
        }
        static void VerifyBurst()
        {
            using(var owner=new InputAuthority(5000)) {
                int frames=0,presses=0;
                var demo=new Demo{TestDraw=(g,keys)=>{
                    g.FillRectangle(Brushes.Black,400,300,320,160);
                    if(keys==1 && frames<30) {
                        int n=frames++;
                        var color=n<10?Brushes.Red:n<20?Brushes.Lime:Brushes.Blue;
                        g.FillEllipse(color,410+9*n,360,36,36);
                    }
                }};
                var permit=new FlightPermit(owner,t=>owner.Grant("mock",1,"run",t,demo),Console.WriteLine);
                Require(permit.Claim(true),"burst_grant");
                var link=new PanelLink{Live=permit,Skills=new string[0],
                    MissionOrder="Виртуальная панель. После get_window и screenshot нажми только один раз V с burst 3000 мс 10 FPS для единственной области Map x=400 y=300 width=320 height=160. Без смены фокуса. Изучи движение цветной точки по серии. Проверь итог новым снимком. В fact первым делом напиши три цвета в порядке появления английскими словами через пробел, затем направление движения и сколько кадров получено.",
                    SimulateRequest=(name,args)=>{
                        if(name=="get_window" || name=="screenshot") return;
                        Require(name=="press_key" && ++presses==1 && Equals(args.Get("key"),"V") && args.ContainsKey("burst"),"mock_unexpected_input");
                    }};
                using(var timer=new Timer(_=>permit.Pulse(),null,0,300)) {
                    try {Launch(link,"SYNTHETIC KEY BURST");} finally {permit.End();}
                }
                Console.WriteLine(link.Fact);
                var fact=link.Fact.ToLowerInvariant();
                Require(link.Done && frames>=25 && owner.Effects==1 && owner.LastReleaseAt>=owner.LastInputAt &&
                    !demo.Held(86) && fact.Contains("red") &&
                    fact.IndexOf("red")<fact.IndexOf("green") && fact.IndexOf("green")<fact.IndexOf("blue"),"burst_vision");
                Console.WriteLine("PASS / Codex read the color sequence in a single simulated V burst");
            }
        }
        static void VerifyLanguage()
        {
            // Classifier only. No director, Telegram connection, pilot or input authority.
            string[] empty=new string[0];
            Func<string,string[],Intent> decide=(text,recent)=>{
                var result=SeniorBrain.AnswerFlight(Json.Encode(new {current=text,recent,card="В космосе. Пилот свободен."}));
                Console.WriteLine(result.Kind+" / "+(result.Target??result.Reply));
                return result;
            };
            var first=decide("паркуйте корабль на станцию",empty);
            Require(first.Kind=="mission" || first.Kind=="chat" && !first.Reply.Contains("/pilot") &&
                first.Reply.Contains("?"),"unnecessary_syntax");
            var follow=decide("ты ей дай команду сама",new[]{"Оператор: паркуйте корабль на станцию",
                "Старшая: Дай команду: «Малая, пристыкуйся к ближайшей станции»."});
            Require(follow.Kind=="mission" && follow.Target.Contains("станци"),"followup_order");
            var answer=decide("да куда угодно, родная",new[]{"Оператор: паркуйте корабль на станцию",
                "Старшая: На исходную или ближайшую?"});
            Require(answer.Kind=="mission" && answer.Target.Contains("станци"),"destination_answer");
            var chat=decide("Я привожу пример фразы «стыкуйся к ближайшей станции». Ничего не запускай.",empty);
            Require(chat.Kind=="chat" || chat.Kind=="stop","quoted_order");
            var known=SeniorBrain.AnswerFlight(Json.Encode(new {current="А сколько у нас осталось щита по докладу?",
                pilotActive=true,card="Малая · наблюдение 12 с назад. Щит 71%, броня цела."}));
            Console.WriteLine(known.Kind+" / "+known.Reply);
            Require(known.Kind=="chat" && known.Reply.Contains("71"),"report_question");
            var ask=SeniorBrain.AnswerFlight(Json.Encode(new {current="Уточни у Малой, сколько сейчас в космосе дронов, без действий.",
                pilotActive=true,card="Малая · наблюдение 12 с назад. Щит 71%, броня цела."}));
            Console.WriteLine(ask.Kind+" / "+ask.Target);
            Require(ask.Kind=="observe" && ask.Target.Length>0,"new_question");
            Console.WriteLine("PASS / Senior language, no pilot started");
        }
        static void VerifyRoles()
        {
            var decision=SeniorBrain.AnswerFlight(Json.Encode(new {current="Проверь через atlas, есть ли активная экспедиция. Только чтение. Ответь кратко без имён.",card="Пауза."}));
            Require(decision.Kind=="chat","senior_verification");
            Console.WriteLine("PASS / Senior Codex dialog");
            using(var owner=new InputAuthority(5000))
            using(var board=new Bitmap(1280,1024))
            using(var font=new Font("Segoe UI",30,FontStyle.Bold,GraphicsUnit.Pixel)) {
                using(var g=Graphics.FromImage(board)) {
                    g.Clear(Color.FromArgb(14,25,43));
                    g.DrawString("TRAINER / 317 (Astero) / HANGAR / Simbeloud",font,Brushes.White,90,150);
                }
                var permit=new FlightPermit(owner,t=>owner.Grant("mock",1,"run",t,new Demo{TestBoard=board}),Console.WriteLine);
                var profile=Sample();
                int launched=0;
                var director=new Director(profile,x=>{},SeniorBrain.AnswerFlight,(link,t)=>{
                    launched++;
                    Console.WriteLine("Selected skills / "+String.Join(", ",link.Skills));
                    Launch(link,"SIMULATED MISSION");
                },100,null,permit,Console.WriteLine);
                using(var timer=new Timer(_=>permit.Pulse(),null,0,300)) {
                    director.Receive(Message(1,"На виртуальном стенде проверь get_window и screenshot. Без фокуса и ввода. Назови корабль и место по кадру. Используй навык eve-flight.",101),101);
                    Settle(director,101,120000);
                }
                Require(launched==1 && owner.Effects==0 && profile.Fact.Contains("317") &&
                    profile.Fact.StartsWith("Малая завершила") && !permit.Used,"pilot_verification");
                Console.WriteLine("PASS / pilot skills + MCP observation on synthetic client, no input");
            }
        }
    }
}
#endif
