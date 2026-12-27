using System;
using System.Collections.Generic;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // Built from the final mission allowlist. Keep the MCP root an extensible object
    // so Flight can add its report field before passing the schema to the pilot.
    sealed class PressKeyContract
    {
        internal static readonly string[] Common={"sessionId","sourceFrameId","operationId"};
        internal sealed class Rule
        {
            internal readonly string Name;
            internal readonly string[] Required,Optional,Fields;
            internal Rule(string name,string required,string optional)
            {
                Name=name;
                Required=required.Split(' ');
                Optional=optional.Split(' ');
                Fields=Common.Concat(Required).Concat(Optional).ToArray();
            }
            internal string Help(string selector)
            {
                return Name+" ("+selector+") requires "+String.Join(", ",Required)+
                    ". Other allowed fields are "+String.Join(", ",Optional)+". ";
            }
            internal void Validate(Map args)
            {
                if(args.Keys.Any(k=>!Fields.Contains(k)))throw new ArgumentException("unexpected_field");
                foreach(string field in Required)
                    if(!args.ContainsKey(field))throw new ArgumentException(field=="uiReady"?"ui_not_ready":"invalid_"+field);
                if(Required.Contains("uiReady") && !Equals(args.Get("uiReady"),true))
                    throw new ArgumentException("ui_not_ready");
            }
            internal Map Schema(IEnumerable<string> all)
            {
                return new Map{{"required",Required},{"properties",all.Except(Fields).ToDictionary(k=>k,k=>(object)false)}};
            }
        }

        internal static readonly Rule Ordinary=new Rule("ordinary","key","holdMs waitAfterMs regions format burst");
        internal static readonly Rule Shortcut=new Rule("shortcut","key uiReady","waitAfterMs regions format");
        internal static readonly Rule Module=new Rule("module","uiReady desired","key module bindingVerified");
        readonly string[] shortcuts=new string[0],moduleKeys=new string[0],ordinary;
        readonly string[] candidateKeys=new string[0],candidateModules=new string[0];
        internal readonly string[] Modules=new string[0];
        // Derived once from this mission's final bindings. This describes the keyboard
        // only. No current profile maps a direct throttle key for a manual start.
        internal readonly object ManualFlight;
        internal bool NeedsUi { get {return shortcuts.Length+moduleKeys.Length>0;} }
        internal PressKeyContract(KeyBindings keys)
        {
#if DSCAN
            if(keys.Keyboard!=null){
                shortcuts=keys.Keyboard.ShortcutKeys;
                moduleKeys=keys.Keyboard.SlotKeys().Values.ToArray();
                candidateKeys=keys.Keyboard.CandidateKeys;
                candidateModules=keys.Keyboard.CandidateModules;
                Modules=keys.Keyboard.Modules;
            }
#endif
            ordinary=keys.Names.Except(shortcuts).Except(moduleKeys).ToArray();
            var steering=ordinary.Where(KeyBindings.SteeringKeys.Contains).ToArray();
            if(steering.Length!=0)ManualFlight=new {
                steeringKeys=steering, startFromRestKey=(string)null,
                stopKey=shortcuts.FirstOrDefault(k=>k=="Ctrl+Space"),
                mwdMapped=Modules.Contains("mwd")
            };
        }
        internal Rule Select(Map args)
        {
            string key=args.Get("key") as string;
            if(args.ContainsKey("module") || moduleKeys.Contains(key))return Module;
            return shortcuts.Contains(key)?Shortcut:Ordinary;
        }
        internal static string SafeField(string field)
        {
            return Ordinary.Fields.Contains(field) || Shortcut.Fields.Contains(field) || Module.Fields.Contains(field)
                ? field : "other";
        }
        internal string Description()
        {
            string help="One key from get_window.allowedKeys. Check binding, focus, cursor inside EVE and no text field or modal. "+
                "Send "+String.Join(", ",Common)+". Use a fresh single-use screenshot (30 s) and a unique operationId. Never retry. "+
                "Send only the fields of one variant. Moving the mouse does not cancel a key. ";
            if(ManualFlight!=null)help+="Arrows steer. Check your ship's HUD speed before turning. "+
                "Read ownSpeedDisplay on a fresh Huge screenshot (imageIndex, or request its region if null). "+
                "At rest, establish motion by a permitted method first. No manual start key is mapped. "+
                "If no start is permitted, report this before input. "+
                "A sent key does not confirm a turn. Check motion against fixed references. ";
            if(ordinary.Length>0)help+=Ordinary.Help("remaining keys"+(ManualFlight!=null?", including arrows":""))+
                (NeedsUi?"Omit uiReady. ":"")+"Default hold "+KeyPress.DefaultHoldMs+" ms, wait "+KeyPress.DefaultWaitMs+" ms. "+
                "Check holdCompleted, releaseSucceeded and image. Burst replaces waitAfterMs and needs one small crop (default 3000 ms at 10 fps). ";
            if(shortcuts.Length>0)help+=Shortcut.Help(String.Join(", ",shortcuts))+"Set uiReady=true. ";
            if(Modules.Length>0)help+=Module.Help(String.Join(", ",moduleKeys))+
                "Supply module or its key, uiReady=true and desired active or inactive. For candidate bindings verify in client before bindingVerified=true. "+
                "Check keyboardFit on Huge. The server rechecks slot and state before and after a single command. "+
                "On Huge a module waits for stable readings through brief gaps, including shutdown. "+
                "current=active: it works. deactivating: the cycle ends by itself, send nothing. unknown: it was not read. "+
                "Without auto-repeat a module stops after its cycle. A key never cuts a cycle short. Activation does not prove movement. Stop on unconfirmed. Never toggle again to verify. ";
            return help;
        }
        static object ByKey(string[] keys)
        {
            return new {required=new[]{"key"},properties=new {key=new {@enum=keys}}};
        }
        internal Map Schema(Map properties)
        {
            var examples=new List<Map>();
            Action<Rule,Map> add=(rule,sample)=>{
                sample.Add("sessionId","example-session");
                sample.Add("sourceFrameId",1);
                sample.Add("operationId","example-"+rule.Name);
                rule.Validate(sample);
                examples.Add(sample);
            };
            if(ordinary.Length>0)add(Ordinary,new Map{{"key",ordinary.Contains("Left")?"Left":ordinary[0]},{"holdMs",150}});
            if(shortcuts.Length>0)add(Shortcut,new Map{{"key",shortcuts.Contains("Ctrl+Space")?"Ctrl+Space":shortcuts[0]},{"uiReady",true}});
            var exampleModule=Modules.Except(candidateModules).FirstOrDefault();
            if(exampleModule!=null)add(Module,new Map{{"module",exampleModule},{"desired","inactive"},{"uiReady",true}});
            var root=new Map{{"type","object"},{"properties",properties},{"additionalProperties",false},
                {"required",Modules.Length>0?Common:Common.Concat(Ordinary.Required).ToArray()},{"examples",examples}};
            if(!NeedsUi)return root;
            var ordinarySchema=Ordinary.Schema(properties.Keys);
            var shortcutSchema=new Map{{"if",ByKey(shortcuts)},{"then",Shortcut.Schema(properties.Keys)},{"else",ordinarySchema}};
            if(Modules.Length>0){
                var selected=new {required=new[]{"module"}};
                var moduleSchema=Module.Schema(properties.Keys);
                moduleSchema["properties"].AsMap()["key"]=new {@enum=moduleKeys};
                if(candidateKeys.Length>0){
                    var candidates=new List<object>{ByKey(candidateKeys)};
                    if(candidateModules.Length>0)candidates.Add(new {required=new[]{"module"},properties=new {module=new {@enum=candidateModules}}});
                    moduleSchema["if"]=new {anyOf=candidates};
                    moduleSchema["then"]=new {required=new[]{"bindingVerified"},properties=new {bindingVerified=new {@enum=new[]{true}}}};
                }
                root["if"]=new {anyOf=new object[]{selected,ByKey(moduleKeys)}};
                root["then"]=moduleSchema;
                root["else"]=shortcuts.Length>0?shortcutSchema:ordinarySchema;
            }else{
                foreach(var field in shortcutSchema)root.Add(field.Key,field.Value);
            }
            return root;
        }
    }
}
