using System;
using System.Linq;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // One immutable snapshot for the entire process, including in-flight tool calls.
    sealed class RolePolicy
    {
        static readonly Lazy<RolePolicy> instance=new Lazy<RolePolicy>(()=>Parse(File.ReadAllText(
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","pilot-control","permissions.json"),new UTF8Encoding(false,true))));
        internal static RolePolicy Current { get { return instance.Value; } }
        readonly HashSet<string> senior,pilot,skills,training,reflexes;
        internal bool Reflex(string name){return reflexes.Contains(name);}
        const string Bundles="eve-flight eve-astero-drones eve-buzzard-scout eve-relic-hacking eve-dscan";
        internal static bool Bundled(string name) {return Bundles.Split(' ').Contains(name);}
        internal bool Training(string name) {return training.Contains(name);}
        internal bool AcceptsLearned {get {return skills.Contains("learned");}}
        internal bool Learned(string name)
        {
            return AcceptsLearned && SkillLibrary.ValidName(name) && !Bundled(name);
        }
        internal bool Senior(string name) { return senior.Contains(name); }
        internal bool Pilot(string name) {
#if MANAGED_FLIGHT && COMBAT_REFLEX
            if(name=="reaction_test")return pilot.Contains("get_window") && pilot.Contains("screenshot") &&
                pilot.Contains("ship_telemetry");
#endif
            return pilot.Contains(name);
        }
        internal bool Skill(string name) { return Available(name,SkillLibrary.Root); }
        internal bool PermitsSkill(string name) {
            return SkillLibrary.ValidName(name) && (skills.Contains(name) || Learned(name));
        }
        internal bool Available(string name,string folder) {
            if(!PermitsSkill(name))return false;
            string dir=Path.Combine(folder,name),file=Path.Combine(dir,"SKILL.md");
            return Directory.Exists(dir) && (File.GetAttributes(dir)&FileAttributes.ReparsePoint)==0 &&
                File.Exists(file) && (File.GetAttributes(file)&FileAttributes.ReparsePoint)==0;
        }
        internal string[] Names(string folder) {
            if(!Directory.Exists(folder))return new string[0];
            return Directory.EnumerateDirectories(folder,"eve-*").Select(Path.GetFileName)
                .Where(n=>Available(n,folder)).OrderBy(n=>n,StringComparer.Ordinal).ToArray();
        }
        internal string[] Skills { get { return Names(SkillLibrary.Root); } }
        internal bool Flight { get { return Senior("dispatch_flight") && Skill("eve-flight") &&
            Pilot("get_window") && Pilot("focus_game") && Pilot("screenshot") && Pilot("click"); } }
        internal bool Dispatch { get { return Senior("dispatch_pilot") && Pilot("get_window") && Pilot("screenshot"); } }
        internal string Summary()
        {
            return "EveOS · permissions.json v1\nСтаршая — "+String.Join(", ",senior)+
                "\nМалая — "+String.Join(", ",pilot)+"\nНавыки — "+String.Join(", ",Skills)+
                "\n/flight "+(Flight?"✓":"выкл.")+" · /pilot "+(Dispatch?"✓":"выкл.")+
                "\nCombat Reflex — "+String.Join(", ",reflexes)+
                "\n/stop, /takeover и аварийная остановка доступны всегда.";
        }
        static HashSet<string> Read(Map m,string key,string names)
        {
            var allowed=names.Split(' ');
            var list=m.Get(key) as object[];
            if(list==null) throw new InvalidDataException("permissions_array_"+key);
            var set=new HashSet<string>(StringComparer.Ordinal);
            foreach(var item in list) {
                string name=item as string;
                if(name==null || !allowed.Contains(name) || !set.Add(name))
                    throw new InvalidDataException("permissions_unknown_or_duplicate_"+key);
            }
            return set;
        }
        RolePolicy(Map m)
        {
            senior=Read(m,"senior","navigator atlas wormhole_chain celestial observe dispatch_flight dispatch_pilot steer_pilot files_read files_write skills_write");
            if(!Senior("files_read") && (Senior("files_write") || Senior("skills_write")))
                throw new InvalidDataException("permissions_files_read_required");
            pilot=Read(m,"pilot","get_window focus_game screenshot get_cursor get_keyboard move_cursor hover click drag scroll press_key shortcut type_bookmark drone dscan hacking_vision ship_telemetry");
            skills=Read(m,"skills",Bundles+" learned");
            reflexes=m.ContainsKey("reflexes")?Read(m,"reflexes","maneuver group mwd"):new HashSet<string>();
            training=m.ContainsKey("training")?Read(m,"training","read update create"):new HashSet<string>();
            if(training.Count!=0 && !Training("read")) throw new InvalidDataException("permissions_training_read_required");
        }
        internal static RolePolicy Parse(string text)
        {
            // The Framework JSON parser coalesces duplicate properties. Restrict this
            // small format to literal ASCII names and unique top-level fields.
            if(text.Length>16384 || Regex.IsMatch(text,@"[^a-z0-9_\-""\[\]{}:,\s]") ||
                text.Count(c=>c=='{')!=1 ||
               Regex.IsMatch(text,@",\s*[\]}]")) throw new InvalidDataException("permissions_format");
            var m=Json.Parse(text).AsMap();
            m.Only("version senior pilot skills training reflexes");
            if(text.Count(c=>c==':')!=m.Count || !Equals(m.Get("version"),1)) throw new InvalidDataException("permissions_version_or_duplicate");
            return new RolePolicy(m);
        }
        internal static KeyBindings Keys()
        {
            return PilotChannel.AstraKeys();
        }
        internal static object Tool(Map t,string prefix)
        {
            return new {name=prefix+t.Str("name"),description=(string)t["description"],inputSchema=t["inputSchema"]};
        }
        internal static object Reply(Map raw,PilotReports reports=null)
        {
            var items=new List<object>();
            foreach(var obj in raw.Items("content",64)) {
                var block=obj.AsMap();
                if(Equals(block.Get("type"),"text")) items.Add(new {type="inputText",text=(string)block["text"]});
                else if(Equals(block.Get("type"),"image") && (Equals(block.Get("mimeType"),"image/jpeg") ||
                    Equals(block.Get("mimeType"),"image/png")))
                    items.Add(new {type="inputImage",imageUrl="data:"+block["mimeType"]+";base64,"+block["data"]});
                else throw new InvalidDataException("tool_content");
            }
            if(reports!=null) {
                var request=reports.Request();
                if(request.Length!=0) items.Add(new {type="inputText",text=request});
            }
            return new {success=!Equals(raw.Get("isError"),true),contentItems=items.ToArray()};
        }
    }
}
