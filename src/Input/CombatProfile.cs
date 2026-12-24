using System;
using System.Collections.Generic;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // Default Combat bindings in https://wiki.eveuniversity.org/Keyboard_controls#Combat
    // (Havoc 21.06). No access to the player's in-client binding settings.
    sealed class CombatProfile
    {
        readonly Dictionary<string,string> keys=new Dictionary<string,string>(StringComparer.Ordinal) {
            {"align","A"},{"approach","Q"},{"keep_at_range","E"},{"orbit","W"},{"warp","S"},
            {"dock_jump_activate","D"},{"directional_scan","V"},{"refresh_probes","B"},
            {"lock_target","Ctrl"},{"unlock_target","Ctrl+Shift"},{"select","Shift"},
            {"look_at","Alt"},{"show_info","T"},{"track","C"},{"toggle_auto_tracking","Shift+C"},
            {"defense_mode","Shift+1"},{"sharpshooter_mode","Shift+2"},{"propulsion_mode","Shift+3"},
            {"tag_1","1"},{"tag_2","2"},{"tag_3","3"},{"tag_a","4"},{"tag_b","5"},{"tag_c","6"},
            {"tag_sequence_123","7"},{"tag_sequence_abc","8"},{"tag_sequence_xyz","9"},
            {"decrease_probe_range",null},{"increase_probe_range",null},{"open_location_menu",null},
            {"tag_x",null},{"tag_y",null},{"tag_z",null},{"tag_sequence_1_to_9",null},
            {"tag_sequence_a_to_i",null},{"toggle_lock_target",null},{"unlock_all_targets",null},{"untag",null}
        };
        static readonly HashSet<string> PressOnly=new HashSet<string>(StringComparer.Ordinal) {
            "refresh_probes","toggle_auto_tracking","defense_mode","sharpshooter_mode","propulsion_mode",
            "decrease_probe_range","increase_probe_range","open_location_menu","unlock_all_targets"
        };
        public string[] Commands { get { return keys.Where(p=>p.Value!=null).Select(p=>p.Key).ToArray(); } }
        internal void Restrict(HashSet<string> allowed)
        {
            foreach(string command in Commands)if(!allowed.Contains(keys[command]))keys[command]=null;
        }
        public bool CanClick(string command)
        {
            string key;
            return keys.TryGetValue(command,out key) && key!=null && !PressOnly.Contains(command);
        }
        public object Describe()
        {
            return new {bindings=keys,clickCommands=Commands.Where(CanClick).ToArray(),
                defaults="EVE University Havoc 21.06",clientBindingsVerified=false};
        }
        public CombatProfile(params string[] overrides)
        {
            var seen=new HashSet<string>(StringComparer.Ordinal);
            foreach (string item in overrides)
            {
                var pair=item.Split(':');
                if (pair.Length!=2 || !keys.ContainsKey(pair[0]) || !seen.Add(pair[0]))
                    throw new ArgumentException("invalid_combat_binding");
                if (pair[1]!="none") Codes(pair[1]);
                keys[pair[0]]=pair[1]=="none"?null:pair[1];
            }
            var used=new HashSet<string>(StringComparer.Ordinal);
            foreach (string value in keys.Values)
                if (value!=null && !used.Add(value)) throw new ArgumentException("duplicate_combat_binding");
            if (used.Count==0) throw new ArgumentException("empty_combat_profile");
        }
        // Only complete bindings selected locally at startup. No arbitrary sequences.
        internal static int[] Codes(string key)
        {
            var parts=key.Split('+');
            string last=parts[parts.Length-1];
            bool modifier=last=="Ctrl" || last=="Shift" || last=="Alt";
            bool letter=last.Length==1 && "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789".Contains(last);
            bool function=Enumerable.Range(1,12).Any(n=>last=="F"+n);
            if (parts.Length==1 && (letter || function || modifier)) return new[]{Step.Code(last)};
            if (parts.Length==2 && (parts[0]=="Ctrl" || parts[0]=="Shift" || parts[0]=="Alt") &&
                (letter || key=="Ctrl+Shift" || (function && key!="Alt+F4")))
                return new[]{Step.Code(parts[0]),Step.Code(last)};
            throw new ArgumentException("invalid_combat_binding");
        }
        public string Key(string command)
        {
            string key;
            if (!keys.TryGetValue(command,out key)) throw new ArgumentException("unknown_shortcut");
            if (key==null) throw new ArgumentException("unbound_shortcut");
            return key;
        }
        // Translate one named request into the same guarded press or click path.
        public Map Translate(Map request,bool click,out string command)
        {
            string name=request.Str("command");
            string key=Key(name);
            command=name;
            const string common="sessionId sourceFrameId operationId command waitAfterMs regions format";
            var args=new Map(request);
            args.Remove("command");
            if (click)
            {
                request.Only(common+" x y modifierLeadMs modifierTailMs");
                if (!request.ContainsKey("x") || !request.ContainsKey("y")) throw new ArgumentException("incomplete_target");
                if (!CanClick(name)) throw new ArgumentException("shortcut_press_only");
                args["kind"]="left";
                args["modifier"]=key;
                if (!args.ContainsKey("modifierTailMs")) args["modifierTailMs"]=100;
            }
            else
            {
                request.Only(common+" holdMs");
                args["key"]=key;
            }
            return args;
        }
    }
}
