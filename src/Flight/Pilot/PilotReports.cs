using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // One channel per turn. The producer is the pilot worker, the reader is the Telegram loop.
    // No MCP response or image is retained here.
    sealed class PilotReports
    {
        internal static object[] Attach(object[] tools,bool events=false)
        {
            var fields=new Map{{"frame",new {type="integer",minimum=1}},
                {"summary",new {type="string",minLength=1,maxLength=320}},{"answerTo",new {type="integer",minimum=1}}};
            if(events)fields.Add("needsHelp",new {type="boolean"});
            var schema=new {type="object",description="Brief observations before this action. Include on first sight, significant change or reportRequest.",
                additionalProperties=false,required=new[]{"frame","summary"},
                properties=fields};
            return tools.Select(tool=>{
                var m=Json.Parse(Json.Encode(tool)).AsMap();
                if(!Equals(m.Get("name"),"eveos_focus_game"))
                    m["inputSchema"].AsMap()["properties"].AsMap().Add("report",schema);
                return (object)m;
            }).ToArray();
        }

        internal sealed class Snapshot
        {
            internal readonly int Frame;
            internal readonly long Seen;
            internal readonly string Text;
            internal Snapshot(int frame,long seen,string text) { Frame=frame;Seen=seen;Text=text; }
            internal string Status(long now)
            {
                long age=Math.Max(0,now-Seen);
                return "Малая · наблюдение "+age+" с назад. "+Text+
                    (age>=30?" С тех пор всё могло измениться.":"");
            }
        }
        int frame;
        long seen;
        internal volatile Snapshot Last;
        internal Action<Snapshot,bool> Published {get;set;}
        readonly Queue<Snapshot> history=new Queue<Snapshot>();
        internal Snapshot[] History() { lock(gate) return history.ToArray(); }
        internal void Image(int id,long utcTicks)
        {
            if(id<=frame) return;
            frame=id;
            seen=(utcTicks-new DateTime(1970,1,1).Ticks)/TimeSpan.TicksPerSecond;
        }
        // Only one outstanding read per pilot. The question travels with an ordinary image,
        // never as a steering message, MCP argument or extra model turn.
        readonly object gate=new object();
        int number,firstFrame;
        string question;
        Snapshot answer;
        // Links and anything that looks like a credential. A key is long after "sk-", a name such as "Task-9" is not.
        const string Private=@"://|www\.|sk-[a-z0-9_-]{8,}|wsk_live_|bearer\s|data:image|base64,|[a-z0-9_+/=-]{40,}|[0-9]{5,20}:[a-z0-9_-]{25,}";
        internal static bool Valid(string value)
        {
            return !String.IsNullOrWhiteSpace(value) && value.Length<=320 &&
                !Regex.IsMatch(value,@"(?i)[\p{C}\p{Zl}\p{Zp}]|"+Private);
        }
        // Layout is not content: a line break or extra length must not lose a finished report.
        internal static string Line(string value,int max)
        {
            if(value==null) return null;
            string text=Regex.Replace(value,@"[\s\p{Cc}\p{Zl}\p{Zp}]+"," ").Trim();
            if(text.Length<=max) return text;
            // Never cut inside a word: half of a key would no longer look like one.
            int end=text.LastIndexOf(' ',max-2);
            return end>0?text.Substring(0,end)+" …":text;
        }
        // The closing note of an order that has already been carried out. Names in EVE may hold
        // any punctuation. Only a word with a link, a mention or a key is hidden.
        internal static string Note(string value,int max)
        {
            string text=Line(value,Int32.MaxValue);
            if(String.IsNullOrEmpty(text)) return null;
            text=Regex.Replace(text,@"(?i)\S*bearer\s+\S+","[скрыто]");
            text=Regex.Replace(text,@"\S+",m=>Regex.IsMatch(m.Value,@"(?i)@|"+Private)?"[скрыто]":m.Value);
            text=Line(text,max);
            return text.Length<=max?text:text.Substring(0,max-1)+"…";
        }
        internal bool Ask(string text)
        {
            lock(gate) {
                if(question!=null || answer!=null || !Valid(text)) return false;
                number++;question=text;firstFrame=0;
                return true;
            }
        }
        internal string Request()
        {
            lock(gate) {
                if(question==null || frame<=0) return "";
                if(firstFrame==0) firstFrame=frame;
                return "\n"+Json.Encode(new {reportRequest=new {id=number,question}});
            }
        }
        internal Snapshot Read(out bool waiting)
        {
            lock(gate) {
                waiting=question!=null;
                var result=answer;answer=null;return result;
            }
        }
        // Consume metadata before the MCP schema is checked. A bad report cannot invalidate a valid gesture.
        internal Map Take(Map args,Action<string> audit)
        {
            if(!args.ContainsKey("report")) return args;
            var copy=new Map(args);
            copy.Remove("report");
            var data=args["report"] as Map;
            string text=data==null?null:Line(data.Get("summary") as string,320);
            if(frame<=0 || !Valid(text) || !Equals(data.Get("frame"),frame) ||
                (data.ContainsKey("needsHelp") && (Published==null || !(data["needsHelp"] is bool))) ||
                data.Keys.Any(k=>k!="frame" && k!="summary" && k!="answerTo" && k!="needsHelp")) {
                audit("report_ignored");return copy;
            }
            bool reply=data.ContainsKey("answerTo");
            lock(gate) {
                if(reply && (question==null || firstFrame==0 || firstFrame>frame || !Equals(data["answerTo"],number))) {
                    audit("report_ignored");return copy;
                }
                bool help=Equals(data.Get("needsHelp"),true);
                if(reply || Last==null || frame>Last.Frame && (text!=Last.Text || help)) {
                    Last=new Snapshot(frame,seen,text);
                    history.Enqueue(Last);
                    if(history.Count>32)history.Dequeue();
                    if(reply) {answer=Last;question=null;}
                    audit("pilot_report frame="+frame+(reply?" reply":""));
                    if(Published!=null)Published(Last,help);
                }
            }
            return copy;
        }
    }
}
