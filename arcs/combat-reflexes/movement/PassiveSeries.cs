using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // Passive by default. Movement is a separate executable with a fixed order.
    static class PassiveSeries
    {
        #if BELT_MWD
        const string Prefix="belt-mwd-";
        static readonly string[] Skills={"eve-flight","eve-logic","eve-combat-tactics"};
        const string Order="Astero в белте. screenshot waitForActiveMs=30000, ship_telemetry 5 Гц. Активно удерживай 15 км от выбранного ближайшего NPC до 60 с. Orbit 15 км явно через меню без изменения дефолтов. Тренируй MWD Alt+F1 импульсом по ситуации, проверяй состояние, инерцию и отключение. При тесном сближении E для разрыва. Обстрел и спад щита не повод прекращать. Докладывай дистанцию, Vr, скорость, MWD. Без атаки, дронов, иных модулей и варпа. При критической угрозе, перехвате, потере фокуса стоп. Верни управление.";
        #elif BELT_MOVEMENT
        const string Prefix="belt-movement-";
        static readonly string[] Skills={"eve-flight","eve-logic","eve-combat-tactics"};
        const string Order="Активный тест Astero в белте. Первый screenshot waitForActiveMs=30000. Включи ship_telemetry 5 Гц. Три NPC и обстрел ожидаемы. Маневрируй сама до 30 с от первой команды. Выбери NPC ЛКМ, проверь Selected Item и фокус. По ситуации переключай E и W без координат, без подсказок, сверяй режим HUD. Удерживай дистанцию, при сближении приоритет E. Доложи цель, дальность, Vr, скорость и щит. Без оружия, дронов, модулей и варпа. При устойчивом падении щита, потере цели, фокуса или перехвате прекрати ввод и сообщи. Верни управление.";
        #else
        const string Prefix="belt-passive-";
        static readonly string[] Skills={"eve-flight","eve-logic"};
        const string Order="Только наблюдение в белте. Не вызывай focus_game. Запрещён ввод мышью и клавиатурой. get_window, первый полный screenshot с waitForActiveMs=30000. Если нет белта — заверши. Три NPC, обстрел и урон ожидаемы оператором и не мешают чтению. Сразу ship_telemetry start 5 Гц. Три свежих кадра за 20 секунд. При критическом щите сообщи оператору. Докладывай Selected Item, выделенную строку, обе дистанции, Radial, режим, щит. При потере фокуса или вмешательстве оператора сразу заверши. Без повторного захвата. Верни управление.";
        #endif
        static Map Read(string action){
            return CommandPipe.Send(false,new Map{{"action",action}});
        }
        static void Save(StreamWriter file,string kind,object value){
            file.WriteLine(Json.Encode(new {utc=DateTime.UtcNow.ToString("o"),kind,value}));
            file.Flush();
        }
        static int Main(){
            var before=Read("status");
            if(!Equals(before.Get("ready"),true)||!Equals(before.Get("eventBus"),true)||
               !Equals(before.Get("mode"),"live"))return 2;
            string epoch=before.Str("epoch");
            string id=Prefix+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
            Console.WriteLine(id+" waiting 15 seconds");
            Thread.Sleep(15000);
            var status=Read("status");
            if(!Equals(status.Get("ready"),true)||!Equals(status.Get("epoch"),epoch))return 3;
            using(var file=new StreamWriter(new FileStream(id+".jsonl",FileMode.CreateNew,FileAccess.Write,FileShare.Read))){
                var accepted=CommandPipe.Send(false,new Map{{"action","dispatch"},{"epoch",epoch},
                    {"id",id},{"skills",Skills},{"order",Order}});
                Save(file,"dispatch",accepted);
                if(!Equals(accepted.Get("ok"),true))return 4;
                var cursor=accepted["after"].AsMap();
                var timer=Stopwatch.StartNew();
                while(timer.ElapsedMilliseconds<120000){
                    var response=CommandPipe.Send(false,new Map{{"action","wait_events"},{"missionId",id},
                        {"after",cursor},{"timeoutMs",130},{"types",new[]{"mission.started","mission.closed",
                        "pilot.report","pilot.needs_help","sensor.stopped","hud.alert","hud.changed","control.revoked"}}});
                    if(!Equals(response.Get("ok"),true)){Save(file,"error",response);return 5;}
                    cursor=response["cursor"].AsMap();
                    foreach(var item in (object[])response["events"]){
                        var r=item.AsMap();
                        Save(file,"event",r);
                        Console.WriteLine(r.Str("type"));
                        if(r.Str("type")=="mission.closed"){
                            Save(file,"debrief",CommandPipe.Send(false,new Map{{"action","debrief"},{"id",id}}));
                            Save(file,"status",Read("status"));
                            return 0;
                        }
                    }
                    var snap=Read("snapshot")["snapshot"].AsMap();
                    if(Equals(snap.Get("missionId"),id))Save(file,"hud",snap["sensors"].AsMap()["hud"]);
                }
                Save(file,"recorder_timeout",Read("status"));
                return 6;
            }
        }
    }
}
