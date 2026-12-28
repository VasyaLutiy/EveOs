#if DSCAN
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // Shared by the CLI and the managed pilot. Only explicit, complete chords.
    sealed partial class KeyboardProfile
    {
        internal readonly HudProfile Hud;
        readonly Map config;
        Map[] slots;
        readonly Map shortcuts;
        internal string[] ShortcutKeys {get{return shortcuts.Values.Cast<string>().ToArray();}}
        internal string[] CandidateKeys {get{return slots.GroupBy(s=>s.Str("key"))
            .Where(g=>g.All(s=>s.Str("source")=="candidate")).Select(g=>g.Key).ToArray();}}
        internal string[] CandidateModules {get{return slots.GroupBy(s=>s.Str("module"))
            .Where(g=>g.All(s=>s.Str("source")=="candidate")).Select(g=>g.Key).ToArray();}}
        static readonly Dictionary<string,string> UiKeys=new Dictionary<string,string>{
            {"stop_ship","Ctrl+Space"},{"directional_scanner","Alt+D"},{"system_map","F9"},
            {"save_location","Ctrl+B"},{"locations","L"}
        };
        internal static string PathName()
        {
            var dir=new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            if(dir.Name.StartsWith("mouse-",StringComparison.OrdinalIgnoreCase))dir=dir.Parent;
            return Path.Combine(dir.Parent.FullName,"telemetry","keyboard.json");
        }
        internal KeyboardProfile(Map file,HudProfile hud,Dictionary<string,int[]> keys)
        {
            file.Only("version profile shortcuts modules emptySlots");
            file.Num("version",1,1);
            if(file.Str("profile")!=hud.Name)throw new ArgumentException("keyboard_profile_mismatch");
            Hud=hud;
            config=file;
            shortcuts=file.Get("shortcuts").AsMap();
            var extra=new Dictionary<string,int[]>();
            foreach(var pair in shortcuts){
                string key;
                if(!UiKeys.TryGetValue(pair.Key,out key) || !Equals(pair.Value,key))
                    throw new ArgumentException("invalid_ui_key");
                extra.Add(key,key=="Ctrl+Space"?new[]{Step.Code("Ctrl"),Step.Code("Space")}:CombatProfile.Codes(key));
            }
            var configured=file.Get("modules") as object[];
            if(configured==null || configured.Length>32)throw new ArgumentException("invalid_keyboard_modules");
            slots=configured.Select(v=>v.AsMap()).ToArray();
            ReadEmptySlots(file);
            var known=new List<Map>();
            foreach(var s in slots){
                s.Only("module offsetX slot key source date ships");
                string module=s.Str("module"),key=s.Str("key"),slot=s.Str("slot");
                // Only the classic HUD finds an icon by its offset. It knows two modules.
                bool other=module!="mwd" && module!="cloak";
                if(other && (s.ContainsKey("offsetX") || !hud.Icons.Any(i=>i.Module==module)))
                    throw new ArgumentException("invalid_module_slot");
                int x=other?0:s.Num("offsetX",-360,360);
                s.Str("date");
                if((s.Str("source")!="candidate" && s.Str("source")!="operator" && s.Str("source")!="client") || !(other || module=="mwd" && (x==hud.Mwd.X || x==hud.AlternateMwd.X) ||
                    module=="cloak" && x==hud.Cloak.X))throw new ArgumentException("invalid_module_slot");
                // A remap must still be one of the bounded function chords.
                if(emptySlots.Contains(slot) || (slot=="middle-4" && s.Str("source")=="candidate"))
                    throw new ArgumentException("invalid_module_slot");
                // Alt+F4 closes another window if one is in front. The operator allowed it
                // on 2026-12-27 for middle-4, with the same input guard as any other key.
                bool closing=key=="Alt+F4";
                if(closing && (slot!="middle-4" || s.Str("source")!="operator"))
                    throw new ArgumentException("invalid_module_key");
                // One key for one place. Two modules may share it only when they never
                // stand on the same ship.
                if(known.Any(o=>{
                    bool place=o.Str("slot")==slot,same=o.Str("module")==module && Equals(o.Get("offsetX"),s.Get("offsetX"));
                    return place!=(o.Str("key")==key) || place && same || (place || same) && Ships(o).Intersect(Ships(s)).Any();
                }) || !System.Text.RegularExpressions.Regex.IsMatch(slot,@"\A(upper|middle|lower)-[1-8]\z") ||
                    !System.Text.RegularExpressions.Regex.IsMatch(key,@"\A((Ctrl|Alt)\+)?F[1-8]\z"))
                    throw new ArgumentException("invalid_module_key");
                known.Add(s);
                extra[key]=closing?new[]{Step.Code("Alt"),Step.Code("F4")}:CombatProfile.Codes(key);
            }
            fitted=slots.SelectMany(s=>Ships(s).Where(n=>n!="").Select(n=>new {ship=n,module=s.Str("module"),slot=s.Str("slot")}))
                .GroupBy(f=>f.ship).ToDictionary(g=>g.Key,g=>g.Select(f=>new KeyValuePair<string,string>(f.module,f.slot)).ToArray());
            if(extra.Keys.Any(keys.ContainsKey))throw new ArgumentException("duplicate_keyboard_binding");
            foreach(var pair in extra)keys.Add(pair.Key,pair.Value);
        }
        internal static KeyboardProfile Load(Dictionary<string,int[]> keys)
        {
            return new KeyboardProfile(Json.Parse(File.ReadAllText(PathName())).AsMap(),HudProfile.Load(),keys);
        }
        internal object Describe(bool pressAllowed=true){
            var info=new Map(config);
            info.Remove("emptySlots");
            if(!pressAllowed){
                info["shortcuts"]=new Map();
                info["modules"]=new object[0];
            }
            info["middleSlots"]=MiddleSlots(null,pressAllowed);
            return info;
        }
        internal Dictionary<string,string> SlotKeys(){
            return slots.GroupBy(s=>s.Str("slot")).ToDictionary(g=>g.Key,g=>g.First().Str("key"));
        }
        // Its places on all ships.
        internal string[] SlotsOf(string module){
            return slots.Where(s=>s.Str("module")==module).Select(s=>s.Str("slot")).Distinct().ToArray();
        }
        // Module and slot of every ship. Empty when the file is loaded without a list
        // of ships: then there is only one, and it has no name.
        readonly Dictionary<string,KeyValuePair<string,string>[]> fitted;
        static string[] Ships(Map slot){return slot.Get("ships") as string[]??new[]{""};}
        // Ships that nothing on this frame contradicts.
        string[] Possible(HugeHud hud){
            return fitted.Where(f=>hud==null || hud.Identified.All(f.Value.Contains)).Select(f=>f.Key).ToArray();
        }
        // The bindings that may be meant on this frame. When no listed ship fits,
        // all of them, and the picture of each module decides.
        Map[] Likely(IEnumerable<Map> bindings,HugeHud hud){
            var all=bindings.ToArray();
            var ships=Possible(hud);
            return ships.Length==0?all:all.Where(s=>Ships(s).Intersect(ships).Any()).ToArray();
        }
        // The modules tell the ship, not its hull: another one with the same modules
        // in the same slots looks the same. A module that is hidden for a moment
        // leaves it open.
        void Recognise(HugeHud hud,Map result)
        {
            if(fitted.Count==0)return;
            var ships=Possible(hud);
            bool sure=hud.CompleteBank && ships.Length==1 && fitted[ships[0]].Length==hud.Identified.Count;
            result["ship"]=sure?ships[0]:null;
            result["shipReason"]=sure?null:ships.Length==0?"other_ship":"ship_unclear";
        }
        internal string[] Modules {get{return slots.Select(s=>s.Str("module")).Distinct().ToArray();}}
        internal void Restrict(HashSet<string> allowed,HashSet<string> positions){
            grantedSlots=positions;
            foreach(var name in shortcuts.Keys.Where(k=>!allowed.Contains(shortcuts.Str(k))).ToArray())
                shortcuts.Remove(name);
            slots=slots.Where(s=>allowed.Contains(s.Str("key"))).ToArray();
            config["modules"]=slots;
        }
        bool MatchesSlot(Map binding,ShipHud frame)
        {
            string module=binding.Str("module"),slot=binding.Str("slot");
            if(frame.Huge!=null)return slot==frame.Huge.Module(module).Name;
            bool mwd=module=="mwd";
            if(!mwd && module!="cloak")return false;
            return frame.Matched && slot==(mwd?frame.ClassicMwdSlot:frame.ClassicCloakSlot) &&
                (int)binding["offsetX"]==(mwd?frame.Propulsion.X:Hud.Cloak.X);
        }
        internal object Fit(ShipHud h,bool pressAllowed=true)
        {
            var result=new Map{{"profile",Hud.Name},{"middleSlots",MiddleSlots(h,pressAllowed)}};
            if(h.Huge!=null)Recognise(h.Huge,result);
            if(!pressAllowed){
                result["status"]="blocked";
                result["reason"]="mission_denied";
                return result;
            }
            if(h.Huge!=null){
                bool available=false;
                foreach(string name in new[]{"mwd","cloak"}.Union(Modules)){
                    var icon=h.Huge.Module(name);
                    var binding=slots.SingleOrDefault(s=>s.Str("module")==name && MatchesSlot(s,h));
                    string evidence=h.Huge.IconState(icon);
                    result[name+"Slot"]=icon.Name;
                    if(evidence=="unknown")result[name]="unknown";
                    else if(binding==null)result[name]="unbound";
                    else {
                        result[name]=binding.Str("source")=="candidate"?"verify_binding":"recheck";
                        available=true;
                    }
                }
                result["status"]=available?"guarded":"blocked";
                if(!available)result["reason"]="module_state_uncertain";
                return result;
            }
            if(!h.Matched){
                result["status"]=h.Visible?"blocked":"deferred";
                result["reason"]=h.Reason;
                return result;
            }
            foreach(string name in new[]{"mwd","cloak"}){
                var s=slots.SingleOrDefault(v=>v.Str("module")==name && MatchesSlot(v,h));
                string state=name=="mwd"?h.Mwd:h.Cloak;
                result[name+"Slot"]=name=="mwd"?h.ClassicMwdSlot:h.ClassicCloakSlot;
                result[name]=s==null?"unbound":state=="unknown" || state=="deactivating"?state:
                    s.Str("source")=="candidate"?"verify_binding":state;
            }
            result["mwdOffsetX"]=h.Propulsion.X;
            return result;
        }
        internal ShipHud Read(Bitmap frame,int dpi)
        {
            return ShipHud.Read(frame,Hud,frame.Width/2+Hud.Offset,frame.Height-Hud.Bottom,dpi);
        }
        internal ModuleRequest Prepare(ref Map args,PressKeyContract.Rule variant,ShipHud source,Map trace=null)
        {
            if(variant==PressKeyContract.Ordinary)return null;
            if(variant==PressKeyContract.Shortcut){
                args=new Map(args);
                args.Remove("uiReady");
                return null;
            }
            string key=args.Str("key","");
            string module=args.Str("module","");
            if(module!="" && !Modules.Contains(module))throw new ArgumentException("module_slot_unbound");
            if(module!="" && trace!=null)trace["module"]=module;
            if(source==null || (!source.Matched && source.Huge==null))
                throw new InvalidOperationException("module_profile_unrecognized");
            var bound=slots.Where(s=>(module=="" || s.Str("module")==module) &&
                (key=="" || s.Str("key")==key)).ToArray();
            var slot=bound.SingleOrDefault(s=>MatchesSlot(s,source));
            if(slot==null && bound.Length>1)bound=Likely(bound,source.Huge);
            // One unreadable frame is no refusal. The series before the press
            // still has to prove this module in this slot.
            if(slot==null && bound.Length==1 && ModuleRequest.Hidden(bound[0],source.Huge))slot=bound[0];
            if(slot==null)throw new ArgumentException("module_slot_unbound");
            if(trace!=null){
                trace["module"]=slot.Str("module");trace["moduleSlot"]=slot.Str("slot");
                trace["moduleKey"]=slot.Str("key");
            }
            if(slot.Str("source")=="candidate" && !Equals(args.Get("bindingVerified"),true))
                throw new ArgumentException("verify_module_binding");
            var request=new ModuleRequest(slot,source,args.Str("desired"));
            if(trace!=null)trace["previous"]=request.Before;
            args=new Map{{"sessionId",args["sessionId"]},{"sourceFrameId",args["sourceFrameId"]},
                {"operationId",args["operationId"]},{"key",slot["key"]},
                {"waitAfterMs",request.Verification==null?450:ModuleConfirmation.PollMs}};
            return request;
        }
    }

    sealed class ModuleRequest
    {
        readonly ShipHud source;
        readonly string module,key,desired,slotName;
        string before;
        internal bool Huge {get{return source.Huge!=null;}}
        internal readonly ModuleConfirmation Verification;
        internal string Name {get{return module;}}
        internal string Slot {get{return slotName;}}
        internal string Desired {get{return desired;}}
        internal object Progress(long now){
            return Verification!=null && Verification.Started?Verification.Report(now):null;
        }
        // The cloak keeps its own check: its red timer runs after the switch-off.
        static bool Series(string module){return module!="cloak";}
        internal static bool Hidden(Map slot,HugeHud hud)
        {
            string module=slot.Str("module"),position=slot.Str("slot");
            return hud!=null && Series(module) && hud.CompleteBank && hud.Module(module).Reason=="icon_unverified" &&
                HugeHud.SlotCenter(position).HasValue && hud.At(position)==null;
        }
        internal ModuleRequest(Map slot,ShipHud first,string goal)
        {
            source=first;module=slot.Str("module");key=slot.Str("key");slotName=slot.Str("slot");desired=goal;
            if(goal!="active" && goal!="inactive")throw new ArgumentException("invalid_desired");
            before=State(first);
            if(Huge && Series(module))Verification=new ModuleConfirmation(source.Huge,module,slotName,before,desired);
            else if(before!="active" && before!="inactive")throw new InvalidOperationException("module_state_uncertain");
        }
        internal string State(ShipHud h)
        {
            if(h==null)return "unknown";
            if(Huge){
                if(h.Huge==null)return "unknown";
                var icon=h.Huge.Module(module);
                return icon.Name==slotName?h.Huge.IconState(icon):"unknown";
            }
            if(!h.Matched || slotName!=(module=="mwd"?h.ClassicMwdSlot:h.ClassicCloakSlot) ||
                h.Scale!=source.Scale || h.Propulsion.X!=source.Propulsion.X ||
                Math.Abs(h.CenterX-source.CenterX)>3 || Math.Abs(h.CenterY-source.CenterY)>3)return "unknown";
            return module=="mwd"?h.Mwd:h.Cloak;
        }
        internal bool NeedsPress(string observed,Func<string,string> monitor)
        {
            if(Verification!=null && Verification.TimedOut)throw new InvalidOperationException("module_state_uncertain");
            if(Ending){
                // The client neither cuts nor restarts a cycle that is running out.
                if(desired=="active" || !Verification.Identified)throw new InvalidOperationException("module_cycle_ending");
                return false;
            }
            if(before=="unknown"){
                if(observed=="unknown")throw new InvalidOperationException("module_state_uncertain");
                before=observed;
            }
            if(observed!=before)throw new InvalidOperationException("module_observation_changed");
            var live=monitor==null?null:monitor(module);
            if(live!=null && live!=observed)throw new InvalidOperationException("module_state_uncertain");
            return observed!=desired;
        }
        internal string Result(string reading,Func<string,string> monitor,out string observed)
        {
            observed=reading;
            if(Verification!=null && Verification.TimedOut){
                observed=Verification.Last;
                return desired=="inactive" && observed=="deactivating"?"pending":"unconfirmed";
            }
            string live=monitor==null?null:monitor(module);
            if(observed=="inactive" && desired=="inactive" && live!="inactive" && !(Huge && live==null)){
                // An active ring can dim briefly. Let the passive timer settle without
                // blocking D-Scan or sending a second toggle. No timer: sample later.
                observed=live??"unknown";
                return "pending";
            }
            if(live!=null && live!=observed)return "unconfirmed";
            return observed==desired?"confirmed":observed=="deactivating" && desired=="inactive"?"pending":"unconfirmed";
        }
        internal object Reply(string session,string operation,int sourceId,string status,string observed,
            int events,long age,long elapsed,object verification=null)
        {
            return Session.Report(new {sessionId=session,operationId=operation,sourceFrameId=sourceId,
                status=status,module=module,slot=slotName,key=key,desired=desired,previous=before,current=observed,
                confirmed=status=="confirmed" || status=="already_satisfied",inputCompleted=events>0,
                completedPresses=events==0?0:1,inputEvents=events,keyEvents=events,completedMoves=0,buttonEvents=0,
                releaseSucceeded=true,visualConfirmed=status=="confirmed" || status=="already_satisfied",
                visualStatus=status,ageMs=age,elapsedMs=elapsed,imageBytes=0,verification},false);
        }
        internal string Before {get{return before;}}
        internal bool Ending {get{return Verification!=null && Verification.Ending;}}
    }
}
#endif
