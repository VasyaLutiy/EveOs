using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // Independent of the simulator. Only a bounded text report crosses into the senior chat.
    sealed class EveObservation
    {
        internal readonly long Seen;
        internal readonly string Report;
        internal EveObservation(string report,long seen) { Report=report;Seen=seen; }
        internal string Status(long now)
        {
            return Report+" Проверка "+Math.Max(0,now-Seen)+" с назад.";
        }
        internal static bool Requested(string text)
        {
            if(text=="/eve") return true;
            // Tolerate phone punctuation without triggering on quoted or negated requests.
            string line=Regex.Replace(text.ToLowerInvariant(),@"[\s,\u200b]+"," ").Trim();
            return Regex.IsMatch(line,@"\A(?:(?:старшая|астра|старшая астра) )?(?:пожалуйста )?"+
                @"(?:проверь|посмотри|покажи) (?:пожалуйста )?(?:(?:окно|статус|состояние|что в) )?"+
                @"(?:[eе][vв][eе]|еву)(?: online)?(?: пожалуйста)?[.!? )…]*\z");
        }
        static readonly string[] Fields={"ship","system","station"};
        static readonly string[] Places={"hangar","space","unknown"};
        static string Value(Map m,string key)
        {
            if(m[key]==null) return null;
            var s=m.Str(key).Trim();
            PilotProgram.Verify(Regex.IsMatch(s,@"\A[\p{L}\p{N} .,'’()#_–—\-]+\z") && Telegram.Safe(s),"invalid_label");
            return s;
        }
        internal static string Parse(string json)
        {
            PilotProgram.Verify(!String.IsNullOrEmpty(json) && json.Length<=1200,"missing_observation");
            var m=Json.Parse(json).AsMap();
            m.Only("place ship system station");
            string place=m.Str("place");
            PilotProgram.Verify(m.Count==4 && Places.Contains(place),"invalid_observation");
            string ship=Value(m,"ship"),system=Value(m,"system"),station=Value(m,"station");
            PilotProgram.Verify(place=="hangar" || station==null,"station_unverified");
            string summary=place=="hangar"?"Виден ангар.":place=="space"?"Корабль в космосе.":"Положение не удалось определить.";
            return "EVE · Малая по одному кадру. "+summary+" Корабль — "+(ship??"не определён")+
                ". Система — "+(system??"не определена")+"."+(place=="hangar"?" Станция — "+(station??"не прочитана")+".":"");
        }
        internal static EveObservation Inspect(CancellationToken stop,bool wait=false,string question=null)
        {
            PilotProgram.Verify(question==null || PilotReports.Valid(question),"invalid_question");
            string jpeg;
            string status=EveCapture.Read(true,stop,out jpeg,wait);
            long seen=SeniorProgram.Now();
            if(jpeg==null) return new EveObservation(status+" Снимок не сделан. Проверь, что окно EVE открыто и не свёрнуто.",seen);
            stop.ThrowIfCancellationRequested();
            Console.WriteLine(status+" Получен один кадр, событий ввода 0.");
            if(question!=null) {
                var result=SeniorBrain.ReadOnlyTurn(Prompts.Read("observer"),
                    new {type="object",additionalProperties=false,required=new[]{"summary"},
                        properties=new {summary=new {type="string",maxLength=320}}},
                    new object[]{new {type="text",text=Json.Encode(new {question})},
                        new {type="image",url="data:image/jpeg;base64,"+jpeg}},stop);
                var data=Json.Parse(result).AsMap();
                string summary=data.Get("summary") as string;
                PilotProgram.Verify(data.Count==1 && PilotReports.Valid(summary),"invalid_report");
                return new EveObservation("Малая · "+summary.Trim(),seen);
            }
            var label=new {type=new[]{"string","null"}};
            var schema=new {type="object",additionalProperties=false,required=Fields.Concat(new[]{"place"}).ToArray(),
                properties=new {place=new {type="string",@enum=Places},ship=label,system=label,station=label}};
            var answer=SeniorBrain.ReadOnlyTurn(Prompts.Read("observer-status"),
                schema,new object[]{new {type="text",text="Проверь текущее положение по этому кадру."},
                    new {type="image",url="data:image/jpeg;base64,"+jpeg}},stop);
            return new EveObservation(Parse(answer),seen);
        }
    }
}
