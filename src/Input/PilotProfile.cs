#if DSCAN
using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // Deliberately closed YAML subset: top-level scalars, mappings and flat flow
    // sequences of plain identifiers. No implicit conversions, tags, merges or aliases.
    sealed class PilotProfile
    {
        const string Id=@"[A-Za-z][A-Za-z0-9_-]*";
        static readonly Regex Name=new Regex(@"\A"+Id+@"\z");
        static readonly Regex Slot=new Regex(@"\A(upper|middle|lower)-[1-8]\z");
        readonly Dictionary<string,string[]> groups=new Dictionary<string,string[]>();
        readonly Dictionary<string,string[]> missions=new Dictionary<string,string[]>();
        readonly string pilot,ship,mission,fit;
        internal readonly TargetSelectionPolicy TargetSelection;
        internal static string PathName(){
            return Path.Combine(Path.GetDirectoryName(KeyboardProfile.PathName()),"..","pilot-control","pilot.yaml");
        }
        internal static PilotProfile Load(string requested=null){
            var encoding=new UTF8Encoding(false,true);
            return new PilotProfile(File.ReadAllText(PathName(),encoding),
                file=>File.ReadAllText(Path.Combine(Path.GetDirectoryName(KeyboardProfile.PathName()),file),encoding),requested);
        }
        static void Check(bool ok,string error){
            if(!ok)throw new InvalidDataException("pilot_profile_"+error);
        }
        static string[] List(string value,int line){
            Check(value.StartsWith("[") && value.EndsWith("]"),"list_line_"+line);
            var items=value.Substring(1,value.Length-2).Split(',').Select(s=>s.Trim(' ')).ToArray();
            Check(items.Length<=64 && items.Distinct().Count()==items.Length &&
                items.All(s=>Regex.IsMatch(s,@"\A[A-Za-z][A-Za-z0-9_+-]*\z")),"items_line_"+line);
            return items;
        }
        internal PilotProfile(string yaml,Func<string,string> readFit,string requested=null){
            Check(yaml.Length<=32768,"size");
            var fields=new Dictionary<string,string>();
            var ships=new Dictionary<string,string>();
            var selection=new Dictionary<string,string>();
            string section=null;
            int line=0;
            foreach(string raw in yaml.Replace("\r\n","\n").Split('\n')){
                line++;
                string error="syntax_line_"+line;
                Check(raw.Length<=2048 && !raw.Any(char.IsControl),error);
                int comment=raw.IndexOf('#');
                Check(comment<=0 || raw[comment-1]==' ',error);
                string s=(comment<0?raw:raw.Substring(0,comment)).TrimEnd(' ');
                if(s=="")continue;
                int indent=s.Length-s.TrimStart(' ').Length;
                int colon=s.IndexOf(':');
                Check((indent==0 || indent==2) && colon>indent &&
                    (colon==s.Length-1 || s[colon+1]==' '),error);
                string key=s.Substring(indent,colon-indent),value=s.Substring(colon+1).TrimStart(' ');
                Check(Name.IsMatch(key),error);
                if(indent==0){
                    Check(!fields.ContainsKey(key) && new[]{"version","pilot","ship","mission","ships","capabilities","missions","targetSelection"}.Contains(key),error);
                    section=key=="ships" || key=="capabilities" || key=="missions" || key=="targetSelection"?key:null;
                    Check(section!=null?value=="":key=="version"?value=="1":Name.IsMatch(value),error);
                    fields.Add(key,value);
                }else if(section=="targetSelection"){
                    Check(!selection.ContainsKey(key),error);
                    selection.Add(key,value);
                }else if(section=="ships"){
                    Check(!ships.ContainsKey(key) && Regex.IsMatch(value,@"\A[A-Za-z0-9_-]+\.json\z"),error);
                    ships.Add(key,value);
                }else{
                    var dest=section=="missions"?missions:groups;
                    Check(section!=null && !dest.ContainsKey(key),error);
                    dest.Add(key,List(value,line));
                }
            }
            Check(new[]{"version","pilot","ship","mission","ships","capabilities","missions"}.All(fields.ContainsKey)
                && ships.ContainsKey(fields["ship"]) && missions.ContainsKey(fields["mission"]),"missing_field");
            TargetSelection=fields.ContainsKey("targetSelection")?
                TargetSelectionPolicy.Parse(selection):TargetSelectionPolicy.Default;
            foreach(var list in missions.Values)Check(list.All(groups.ContainsKey),"unknown_group");
            pilot=fields["pilot"];ship=fields["ship"];mission=requested??fields["mission"];
            Check(missions.ContainsKey(mission),"unknown_mission");
            // A launcher may narrow the configured grant, never enlarge it.
            Check(!missions[mission].Except(missions[fields["mission"]]).Any(),"mission_escalation");
            fit=readFit(ships[ship]);
        }
        internal KeyboardProfile Keyboard(Dictionary<string,int[]> keys){
            return new KeyboardProfile(Json.Parse(fit).AsMap(),HudProfile.Load(),keys);
        }
        internal object Apply(CombatProfile combat,KeyboardProfile keyboard,
            Dictionary<string,int[]> keys,Dictionary<string,int[]> modifiers,out bool bookmark,out bool reflex){
            var allowed=new HashSet<string>();
            var grantedSlots=new HashSet<string>();
            var inactive=new List<string>();
            var active=new HashSet<string>(missions[mission]);
            var commands=combat.Commands;
            var slots=keyboard.SlotKeys();
            bookmark=false;reflex=false;
            foreach(var group in groups){
                bool enabled=active.Contains(group.Key);
                foreach(string item in group.Value){
                    if(item=="type_bookmark"){bookmark|=enabled;continue;}
                    if(item=="combat_reflex"){reflex|=enabled;continue;}
                    string chord;
                    if(Slot.IsMatch(item)){
                        if(enabled)grantedSlots.Add(item);
                        if(!slots.TryGetValue(item,out chord)){
                            if(enabled)inactive.Add(item);
                            continue;
                        }
                    }else if(commands.Contains(item))chord=combat.Key(item);
                    else {
                        // No free-form keys. Combat actions and fitted modules must
                        // be requested by name/slot, never as another raw key.
                        Check(keys.ContainsKey(item) && !slots.ContainsValue(item) &&
                            !commands.Any(c=>combat.Key(c)==item),"unknown_capability_"+item);
                        chord=item;
                    }
                    if(enabled)allowed.Add(chord);
                }
            }
            Check(allowed.Count!=0,"empty_mission");
            Check(!reflex || new[]{"approach","orbit","keep_at_range"}.All(c=>allowed.Contains(combat.Key(c))),"reflex_requires_qwe");
            foreach(string k in keys.Keys.Where(k=>!allowed.Contains(k)).ToArray())keys.Remove(k);
            foreach(string k in modifiers.Keys.Where(k=>!allowed.Contains(k)).ToArray())modifiers.Remove(k);
            combat.Restrict(allowed);
            keyboard.Restrict(allowed,grantedSlots);
            return new {version=1,pilot,ship,mission,groups=missions[mission],unboundSlots=inactive.ToArray(),
                combatReflex=reflex,typeBookmark=bookmark,targetSelection=TargetSelection.Report()};
        }
    }
}
#endif
