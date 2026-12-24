using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace EveOS
{
    sealed class Step
    {
        public const string Mouse = "move click doubleClick mouseDown mouseUp drag scroll";
        public const string Keyboard = "keyPress keyDown keyUp combo";
        public static string Names(string tool)
        {
            return (tool=="mouse" ? Mouse : tool=="keyboard" ? Keyboard : Mouse+" "+Keyboard)+" wait";
        }
        public string Kind;
        public int X,Y,ToX,ToY,Button,Ms,Ticks;
        public int[] Keys;
        static readonly Dictionary<string,int> Named = new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase)
        {
            {"Ctrl",17},{"Shift",16},{"Alt",18},{"Enter",13},{"Tab",9},{"Space",32},{"Backspace",8},
            {"Left",37},{"Up",38},{"Right",39},{"Down",40},{"Home",36},{"End",35},{"PageUp",33},
            {"PageDown",34},{"Insert",45},{"Delete",46},{"Plus",187},{"Minus",189},{"Comma",188},{"Period",190}
        };
        // Canonical non-modifier names accepted for a one-shot keyboard read.
        // System keys and the emergency stop are never exposed as arbitrary VK codes.
        internal static readonly string[] ObservableKeys = Named
            .Where(pair => pair.Value<16 || pair.Value>18).Select(pair=>pair.Key)
            .Concat("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789".Select(c=>c.ToString()))
            .Concat(Enumerable.Range(1,12).Select(i=>"F"+i)).ToArray();
        internal static int Code(string text)
        {
            string s = (text ?? "").ToUpperInvariant();
            if (s.Length == 1 && ((s[0] >= 'A' && s[0] <= 'Z') || (s[0] >= '0' && s[0] <= '9'))) return s[0];
            int val;
            if (Named.TryGetValue(s, out val)) return val;
            if (s.StartsWith("F") && Int32.TryParse(s.Substring(1), out val) && val >= 1 && val <= 12)
                return 111 + val;
            throw new ArgumentException("unsupported_key");
        }
        static void Hold(HashSet<int> held, int code)
        {
            if (!held.Add(code)) throw new ArgumentException("duplicate_down");
            if ((held.Contains(18) && (held.Contains(9) || held.Contains(115) || held.Contains(32))) ||
                (held.Contains(17) && held.Contains(18) && held.Contains(46)))
                throw new ArgumentException("system_shortcut");
        }
        static void Release(HashSet<int> held, int code)
        {
            if (!held.Remove(code)) throw new ArgumentException("unmatched_up");
        }
        public static List<Step> Parse(string tool, Map args, int w, int h, int wait)
        {
            var held = new HashSet<int>();
            var result = new List<Step>();
            int total = wait;
            foreach (object item in args.Items("steps", 32))
            {
                var m = item.AsMap();
                Step s = new Step { Kind = m.Str("kind") };
                if (!Names(tool).Split(' ').Contains(s.Kind)) throw new ArgumentException("unknown_step");
                switch (s.Kind)
                {
                    case "wait":
                        m.Only("kind ms"); s.Ms = m.Num("ms", 1, 5000); break;
                    case "keyPress": case "keyDown": case "keyUp": case "combo":
                        if (s.Kind == "combo")
                        {
                            m.Only("kind keys ms");
                            s.Keys = m.Items("keys", 5).Select(k => Code(k as string)).ToArray();
                        }
                        else
                        {
                            m.Only(s.Kind == "keyPress" ? "kind key ms" : "kind key");
                            s.Keys = new [] { Code(m.Str("key")) };
                        }
                        if (s.Kind != "keyUp") foreach (int key in s.Keys) Hold(held, key);
                        if (s.Kind != "keyDown") foreach (int key in s.Keys) Release(held, key);
                        if (s.Kind == "keyPress" || s.Kind == "combo") s.Ms = m.Num("ms", 10, 3000, 90);
                        break;
                    default:
                        s.X = m.Num("x", 0, w-1); s.Y = m.Num("y", 0, h-1);
                        if (s.Kind == "move") { m.Only("kind x y"); break; }
                        if (s.Kind == "scroll")
                        {
                            m.Only("kind x y ticks"); s.Ticks = m.Num("ticks", -20, 20);
                            if (s.Ticks == 0) throw new ArgumentException("zero_ticks");
                            break;
                        }
                        string button = m.Str("button", "left");
                        s.Button = button == "left" ? 1 : button == "right" ? 2 : button == "middle" ? 4 : 0;
                        if (s.Button == 0) throw new ArgumentException("invalid_button");
                        if (s.Kind == "drag")
                        {
                            m.Only("kind x y toX toY button ms");
                            s.ToX = m.Num("toX", 0, w-1); s.ToY = m.Num("toY", 0, h-1);
                            s.Ms = m.Num("ms", 50, 5000, 650);
                        }
                        else m.Only("kind x y button");
                        if (s.Kind != "mouseUp") Hold(held, s.Button);
                        if (s.Kind != "mouseDown") Release(held, s.Button);
                        break;
                }
                total += s.Ms + 200;
                if (total > 20000) throw new ArgumentException("sequence_too_long");
                result.Add(s);
            }
            if (held.Count != 0) throw new ArgumentException("unbalanced_down");
            return result;
        }
    }

    // An operator selects whole chords at startup. A client cannot recombine their keys.
    sealed class KeyBindings
    {
        readonly Dictionary<string,int[]> bindings=new Dictionary<string,int[]>(StringComparer.Ordinal);
        readonly Dictionary<string,int[]> clickModifiers=new Dictionary<string,int[]>(StringComparer.Ordinal);
        public readonly CombatProfile Combat;
        internal readonly PressKeyContract PressKeys;
#if DSCAN
        internal readonly KeyboardProfile Keyboard;
        internal readonly string KeyboardError;
        internal readonly object PilotInfo;
        internal readonly bool AllowBookmark=true,AllowReflex=true;
        internal bool AllowsPilotTool(string name){
            if(PilotInfo==null)return true;
            if(name=="type_bookmark")return AllowBookmark;
            if(name=="drone")return bindings.ContainsKey("F") && bindings.ContainsKey("Shift+F") && bindings.ContainsKey("Shift+R");
            if(name=="shortcut")return Combat!=null && Combat.Commands.Length>0;
            if(name=="dscan")return Combat!=null && Combat.Commands.Contains("directional_scan");
            return true;
        }
#endif
        internal static readonly string[] SteeringKeys={"Left","Right","Up","Down"};
        public string[] Names { get { return bindings.Keys.ToArray(); } }
        public string[] ClickModifiers { get { return clickModifiers.Keys.ToArray(); } }

        public KeyBindings(params string[] combos) : this(combos,new string[0]) {}
        public KeyBindings(string[] combos,string[] modifiers,CombatProfile combat=null,bool arrows=false,bool drones=false
#if DSCAN
            ,PilotProfile profile=null
#endif
        )
        {
            bindings.Add("F12",new[]{Step.Code("F12")});
            if(drones)
                foreach(string key in new[]{"Shift+F","Shift+R","F"})
                    bindings.Add(key,CombatProfile.Codes(key));
            if(arrows)
                foreach(string key in SteeringKeys)
                    bindings.Add(key,new[]{Step.Code(key)});
            foreach (string combo in combos)
            {
                string[] parts=combo.Split('+');
                if (parts.Length!=2 || (parts[0]!="Ctrl" && parts[0]!="Shift" && parts[0]!="Alt") ||
                    parts[1].Length!=1 || !"ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789".Contains(parts[1]) ||
                    bindings.ContainsKey(combo))
                    throw new ArgumentException("invalid_combo");
                bindings.Add(combo,new[]{Step.Code(parts[0]),Step.Code(parts[1])});
            }
            foreach (string name in modifiers)
            {
                if ((name!="Ctrl" && name!="Shift" && name!="Alt") || clickModifiers.ContainsKey(name))
                    throw new ArgumentException("invalid_click_modifier");
                clickModifiers.Add(name,new[]{Step.Code(name)});
            }
            Combat=combat;
            if (combat!=null)
            {
                foreach (string command in combat.Commands)
                {
                    string chord=combat.Key(command);
                    var codes=CombatProfile.Codes(chord);
                    bindings[chord]=codes;
                    if (combat.CanClick(command)) clickModifiers[chord]=codes;
                }
#if DSCAN
                if(profile!=null){
                    Keyboard=profile.Keyboard(bindings);
                    PilotInfo=profile.Apply(combat,Keyboard,bindings,clickModifiers,out AllowBookmark,out AllowReflex);
                }else if(drones){
                    try { Keyboard=KeyboardProfile.Load(bindings); }
                    catch(Exception ex) { KeyboardError=ex is System.IO.IOException?"keyboard_profile_missing":"keyboard_profile_invalid"; }
                }
#endif
            }
            PressKeys=new PressKeyContract(this);
        }

        public int[] Resolve(string name)
        {
            int[] codes;
            if (!bindings.TryGetValue(name,out codes)) throw new ArgumentException("unsupported_key");
            return (int[])codes.Clone();
        }

        public int[] ClickModifier(string name)
        {
            int[] codes;
            if (!clickModifiers.TryGetValue(name,out codes)) throw new ArgumentException("unsupported_click_modifier");
            return (int[])codes.Clone();
        }

        public bool ContainsCode(int code) { return clickModifiers.Values.Any(keys=>keys.Contains(code)) || bindings.Values.Any(keys=>keys.Contains(code)); }
    }

    // One bounded press, optionally under a modifier. No holds cross a request boundary.
    sealed class KeyPress
    {
        public const int MinHoldMs=10, DefaultHoldMs=50, MaxHoldMs=3000;
        public const int DefaultWaitMs=650;
        public readonly string Name;
        public readonly int HoldMs;
        readonly int modifier, primary;
        bool primaryDown, modifierDown, waitedFullHold;
        public int Events { get; private set; }
        public bool Attempted { get; private set; }
        public bool ReleaseFailed { get; private set; }
        readonly string label;
        public bool Completed { get { return Events==(label!=null?2*label.Length:modifier==0?2:4) && !ReleaseFailed; } }
        public bool HoldCompleted { get { return waitedFullHold && Completed; } }
        public bool InputCompleted { get { return label!=null ? Events==2*label.Length : waitedFullHold && Events==(modifier==0?2:4); } }
        public long? HeldMs { get; private set; }
        public long ElapsedMs { get; private set; }

        public KeyPress(Map args,Device device)
        {
            args.Only("sessionId sourceFrameId operationId bookmarkId nameFieldReady waitAfterMs regions format");
            if(!Object.Equals(args.Get("nameFieldReady"),true)) throw new ArgumentException("name_field_not_ready");
            string id=args.Str("bookmarkId");
            if(!System.Text.RegularExpressions.Regex.IsMatch(id,@"\AA[0-9]{3,10}\z")) throw new ArgumentException("invalid_bookmark_id");
            label=device.AtlasLabel(id);
            if(label==null || !label.StartsWith(id+" ",StringComparison.Ordinal) || label.Length>64 || label.Trim()!=label ||
                label.Any(c=>char.IsControl(c) || char.IsSurrogate(c) || c=='\u2028' || c=='\u2029' ||
                    char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format))
                throw new ArgumentException("invalid_bookmark_label");
            Name="Atlas";
        }
        public KeyPress(Map args,KeyBindings bindings)
        {
            PressKeyContract.Ordinary.Validate(args);
            Name=args.Str("key");
            int[] codes=bindings.Resolve(Name);
            HoldMs=args.Num("holdMs",MinHoldMs,MaxHoldMs,DefaultHoldMs);
            primary=codes[codes.Length-1];
            modifier=codes.Length==2?codes[0]:0;
        }

        void Release(Device device,int code)
        {
            try { device.SendKey(code,false); Events++; }
            catch { ReleaseFailed=true; throw; }
        }

        public void VerifyReleased(Device device)
        {
            if ((modifierDown && device.Held(modifier)) || (primaryDown && device.Held(primary)))
            {
                ReleaseFailed=true;
                throw new InvalidOperationException("key_still_held");
            }
        }

        public void Run(Device device,PointerMotion pointer,int x,int y,CancellationToken token,Action onKeyDown=null)
        {
            if(label!=null)
            {
                var elapsed=Stopwatch.StartNew();
                try
                {
                    foreach(char c in label)
                    {
                        pointer.CheckAt(x,y,token);
                        token.ThrowIfCancellationRequested();
                        Attempted=true;
                        device.SendUnicode(c,true); Events++;
                        try { device.SendUnicode(c,false); Events++; }
                        catch { ReleaseFailed=true; throw; }
                    }
                }
                finally { ElapsedMs=elapsed.ElapsedMilliseconds; }
                return;
            }
            pointer.CheckAt(x,y,token);
            if (device.Held(primary)) throw new InvalidOperationException("already_held");
            token.ThrowIfCancellationRequested();
            var held=new Stopwatch();
            var timer=Stopwatch.StartNew();
            try
            {
                if (modifier!=0)
                {
                    Attempted=true;
                    device.SendKey(modifier,true);
                    modifierDown=true;
                    Events++;
                    pointer.WaitAt(x,y,20,token,ownModifier:modifier);
                    if (!device.Held(modifier)) throw new InvalidOperationException("modifier_lost");
                    if (device.Held(primary)) throw new InvalidOperationException("already_held");
                    token.ThrowIfCancellationRequested();
                }
                Attempted=true;
                device.SendKey(primary,true);
                primaryDown=true;
                held.Start();
                Events++;
                if(onKeyDown!=null) onKeyDown();
                pointer.WaitAt(x,y,HoldMs,token,ownModifier:modifier,ownKey:primary);
                waitedFullHold=true;
            }
            finally
            {
                // A failed primary up must never strand the modifier. Only release our own downs.
                try
                {
                    try
                    {
                        if (primaryDown)
                        {
                            Release(device,primary);
                            // Measure the interval between successful sends. A failed up has no end time.
                            HeldMs=held.ElapsedMilliseconds;
                        }
                    }
                    finally { if (modifierDown) Release(device,modifier); }
                    // GetAsyncKeyState may briefly lag SendInput. Never send another up.
                    for (int i=0;i<10 && ((modifierDown && device.Held(modifier)) ||
                        (primaryDown && device.Held(primary)));i++) Thread.Sleep(1);
                    VerifyReleased(device);
                }
                finally { ElapsedMs=timer.ElapsedMilliseconds; }
            }
        }
    }

    sealed class Execution
    {
        readonly Device d;
        readonly CancellationToken cancel;
        readonly List<int> held = new List<int>();
        int px=-1, py=-1;
        public int Completed, Events;
        public bool InputCompleted;
        public bool Released = true;
        public Execution(Device device, CancellationToken token) { d = device; cancel = token; }
        public void Check()
        {
            cancel.ThrowIfCancellationRequested();
            d.Check();
            foreach (int k in new [] {1,2,4,16,17,18,91,92})
                if (!held.Contains(k) && d.Held(k)) throw new InvalidOperationException("operator_input");
        }
        public void Pause(int ms)
        {
            var timer = Stopwatch.StartNew();
            for (;;)
            {
                Check();
                int remaining = ms - (int)timer.ElapsedMilliseconds;
                if (remaining <= 0) return;
                Thread.Sleep(Math.Min(remaining, 10));
            }
        }
        void Move(int x, int y)
        {
            Check();
            if (px >= 0 && (held.Contains(1) || held.Contains(2) || held.Contains(4))) d.VerifyPointer(px,py);
            d.Move(x,y); px=x; py=y; Events++;
        }
        void Set(int code, bool down)
        {
            if (code < 8) d.Button(code, down);
            else d.Key(code, down);
            Events++;
            if (down) held.Add(code);
            else held.Remove(code);
        }
        void Change(int code, bool down)
        {
            Check();
            if (code < 8) d.VerifyPointer(px, py);
            if (down && d.Held(code)) throw new InvalidOperationException("already_held");
            Set(code,down);
        }
        void RunOne(Step s)
        {
            if (s.Kind == "wait") { Pause(s.Ms); return; }
            if (s.Keys != null)
            {
                if (s.Kind != "keyUp") foreach (int code in s.Keys) Change(code,true);
                if (s.Ms > 0) Pause(s.Ms);
                if (s.Kind != "keyDown") foreach (int code in s.Keys.Reverse()) Change(code,false);
                return;
            }
            Move(s.X,s.Y);
            if (s.Kind == "move") return;
            if (s.Kind == "scroll") { Check(); d.VerifyPointer(px,py); d.Wheel(s.Ticks); Events++; return; }
            if (s.Kind == "mouseUp") { Change(s.Button,false); return; }
            Pause(20);
            Change(s.Button,true);
            if (s.Kind == "mouseDown") return;
            if (s.Kind == "drag")
            {
                Pause(40);
                var timer = Stopwatch.StartNew();
                for (;;)
                {
                    double t = Math.Min(1, timer.Elapsed.TotalMilliseconds / s.Ms);
                    double a = t*t*(3-2*t);
                    Move((int)Math.Round(s.X+(s.ToX-s.X)*a), (int)Math.Round(s.Y+(s.ToY-s.Y)*a));
                    if (t >= 1) break;
                    Pause(10);
                }
            }
            Pause(45);
            Change(s.Button,false);
            if (s.Kind == "doubleClick") { Pause(65); Change(s.Button,true); Pause(45); Change(s.Button,false); }
        }
        public void Run(List<Step> steps, int wait)
        {
            try
            {
                foreach (var s in steps) { RunOne(s); Completed++; }
                InputCompleted=true;
                Pause(wait);
            }
            finally
            {
                // Only release inputs pressed by this invocation, even after focus loss.
                foreach (int code in held.ToArray().Reverse())
                    try { Set(code,false); } catch { Released=false; }
            }
        }
    }
}
