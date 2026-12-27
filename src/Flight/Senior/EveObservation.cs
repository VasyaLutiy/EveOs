using System;
using System.Collections.Generic;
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
        // Names of the fields whose text was dropped.
        internal readonly string[] Unread;
        internal EveObservation(string report,long seen,string[] unread=null) { Report=report;Seen=seen;Unread=unread??new string[0]; }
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
        static readonly string[] Fields={"ship","type","system","station"};
        static readonly string[] Places={"hangar","space","unknown"};
        const string Odd=@"[^\p{L}\p{N} .,'’()#_–—\-]+";
        static string Text(Map m,string key)
        {
            PilotProgram.Verify(m[key]==null || m[key] is string,"invalid_observation");
            var s=((string)m[key]??"").Trim();
            return s.Length==0?null:s;
        }
        static bool Label(string s)
        {
            return s.Length<=96 && Telegram.Safe(s) && !Regex.IsMatch(s,Odd);
        }
        // One odd name costs its own field, never the whole answer.
        static string Value(Map m,string key,List<string> unread)
        {
            var s=Text(m,key);
            if(s==null || Label(s)) return s;
            unread.Add(key);
            return null;
        }
        // The player invents the name of a ship, so any symbol may stand in it. Odd ones
        // are left out. A link or a key is judged before that and drops the whole name.
        static string ShipName(Map m,string type,List<string> unread)
        {
            var s=Text(m,"ship");
            if(s==null) return null;
            bool fair=Telegram.Safe(s) && !Regex.IsMatch(s,@"(?i)://|www\.|@");
            s=Regex.Replace(Regex.Replace(s,Odd," ")," {2,}"," ").Trim();
            // The client prints the type after the name.
            if(type!=null && s.EndsWith("("+type+")",StringComparison.OrdinalIgnoreCase))
                s=s.Substring(0,s.Length-type.Length-2).Trim();
            if(s.Length==0 && type!=null && fair && ((string)m["ship"]).Trim().StartsWith("(",StringComparison.Ordinal)) return null;
            if(fair && Label(s) && Regex.IsMatch(s,@"[\p{L}\p{N}]")) return s;
            unread.Add("ship");
            return null;
        }
        internal static EveObservation Parse(string json,long seen)
        {
            PilotProgram.Verify(!String.IsNullOrEmpty(json) && json.Length<=1200,"missing_observation");
            var m=Json.Parse(json).AsMap();
            m.Only("place ship type system station");
            string place=m.Str("place");
            PilotProgram.Verify(m.Count==5 && Places.Contains(place),"invalid_observation");
            PilotProgram.Verify(place=="hangar" || m["station"]==null,"station_unverified");
            var unread=new List<string>();
            string type=Value(m,"type",unread),ship=ShipName(m,type,unread),
                system=Value(m,"system",unread),station=Value(m,"station",unread);
            string summary=place=="hangar"?"Виден ангар.":place=="space"?"Корабль в космосе.":"Положение не удалось определить.";
            Func<string,string,string,string> show=(value,key,absent)=>value??(unread.Contains(key)?"не прочитано":absent);
            return new EveObservation("EVE · Малая по одному кадру. "+summary+" Корабль — "+show(type,"type","тип не определён")+
                ". Имя корабля — "+show(ship,"ship","не видно")+". Система — "+show(system,"system","не определена")+"."+
                (place=="hangar"?" Станция — "+show(station,"station","не прочитана")+".":""),seen,unread.ToArray());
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
                string summary=PilotReports.Line(data.Get("summary") as string,320);
                PilotProgram.Verify(data.Count==1 && PilotReports.Valid(summary),"invalid_report");
                return new EveObservation("Малая · "+summary.Trim(),seen);
            }
            var label=new {type=new[]{"string","null"}};
            var schema=new {type="object",additionalProperties=false,required=Fields.Concat(new[]{"place"}).ToArray(),
                properties=new {place=new {type="string",@enum=Places},ship=label,type=label,system=label,station=label}};
            var answer=SeniorBrain.ReadOnlyTurn(Prompts.Read("observer-status"),
                schema,new object[]{new {type="text",text="Проверь текущее положение по этому кадру."},
                    new {type="image",url="data:image/jpeg;base64,"+jpeg}},stop);
            return Parse(answer,seen);
        }
    }
}
