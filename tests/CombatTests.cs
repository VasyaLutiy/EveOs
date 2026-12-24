using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using EveOS;
using Map=System.Collections.Generic.Dictionary<string,object>;

partial class Smoke
{
    // Independent expected map; do not derive test coverage from the shipped catalog.
    static readonly string[] CombatKeys=(
        "align:A approach:Q keep_at_range:E orbit:W warp:S dock_jump_activate:D directional_scan:V "+
        "refresh_probes:B lock_target:Ctrl unlock_target:Ctrl+Shift select:Shift look_at:Alt show_info:T "+
        "track:C toggle_auto_tracking:Shift+C defense_mode:Shift+1 sharpshooter_mode:Shift+2 propulsion_mode:Shift+3 "+
        "tag_1:1 tag_2:2 tag_3:3 tag_a:4 tag_b:5 tag_c:6 tag_sequence_123:7 tag_sequence_abc:8 tag_sequence_xyz:9").Split(' ');

    static Map CombatArgs(string command,bool target)
    {
        Call("screenshot",new {regions=regions});
        var a=new Map {{"command",command},{"sessionId",session},{"sourceFrameId",frame},
            {"operationId","combat-"+frame},{"regions",regions},{"waitAfterMs",0}};
        if (target) { a["x"]=850; a["y"]=430; }
        else a["holdMs"]=15;
        return a;
    }
    static void CombatTransport()
    {
        var init=Read(Send("initialize",new {protocolVersion="2025-11-25"}));
        Notify("notifications/initialized",new {});
        var tools=((object[])Read(Send("tools/list",new {}))["tools"]).Cast<Map>().ToArray();
        var info=Call("get_window",new {});
        Verify((string)((Map)init["serverInfo"])["name"]=="EveOS.MouseDemo" && info["window"].AsMap().ContainsKey("simulation") &&
            (int)State()["heldCount"]==0,"Combat requires offline simulator for tests");
        var catalog=info["combat"].AsMap();
        var keys=catalog["bindings"].AsMap();
        var clickable=((object[])catalog["clickCommands"]).Cast<string>().ToArray();
        var schema=tools.Single(r=>Equals(r["name"],"shortcut"))["inputSchema"].AsMap()["properties"].AsMap();
        var commands=((object[])schema["command"].AsMap()["enum"]).Cast<string>().ToArray();
        var physical=((object[])info["allowedKeys"]).Cast<string>().ToArray();
        var modifiers=((object[])info["allowedClickModifiers"]).Cast<string>().ToArray();
        Verify(tools.Length==11 && keys.Count==38 && commands.Length==27 && clickable.Length==22 &&
            physical.Length==29 && physical.Contains("F12") && physical.Contains("Alt+C") &&
            modifiers.Length==22 && !(bool)catalog["clientBindingsVerified"],"combat 38 commands, 27 bound, 22 target options");
        foreach (var pair in CombatKeys)
        {
            string name=pair.Split(':')[0],key=pair.Split(':')[1];
            bool canClick=key!="B" && !key.StartsWith("Shift+");
            int events=key.Contains("+")?4:2;
            var args=CombatArgs(name,false);
            var result=Call("shortcut",args);
            Verify(commands.Contains(name) && Equals(keys[name],key) && physical.Contains(key) &&
                clickable.Contains(name)==canClick && modifiers.Contains(key)==canClick &&
                Equals(result["key"],key) && Equals(result["command"],name) && (int)result["keyEvents"]==events &&
                (int)result["buttonEvents"]==0 && (bool)result["holdCompleted"] && (bool)result["releaseSucceeded"] &&
                pieces.Length==3 && (int)State()["heldCount"]==0,"combat press "+pair);
            if (!canClick) continue;
            args=CombatArgs(name,true);
            if (name!="unlock_target") args["modifierTailMs"]=0;
            result=Call("shortcut",args);
            Verify(Equals(result["modifier"],key) && Equals(result["command"],name) && (int)result["keyEvents"]==events &&
                (int)result["buttonEvents"]==2 && (int)result["completedClicks"]==1 && (bool)result["releaseSucceeded"] &&
                (int)result["modifierTailMs"]==(name=="unlock_target"?100:0) && pieces.Length==3 &&
                (int)State()["heldCount"]==0,"combat click "+pair);
            if (name=="unlock_target")
            {
                args.Remove("command"); args["kind"]="left"; args["modifier"]="Ctrl+Shift";
                Verify(Equals(Call("click",args,true)["reason"],"operation_already_seen"),"shared IDs reject shortcut replay through click");
            }
        }
        foreach (var item in keys.Where(k=>k.Value==null))
        {
            var r=Call("shortcut",CombatArgs(item.Key,false),true);
            Verify(!commands.Contains(item.Key) && Equals(r["reason"],"unbound_shortcut") &&
                (int)r["inputEvents"]==0,"unbound combat command "+item.Key);
        }
        foreach (string test in new[]{"invalid","x","y","key","modifier","holdMs","lead","press_only","outside","stale"})
        {
            var a=CombatArgs(test=="invalid"?"NOT_A_COMBAT_KEY":test=="press_only"?"defense_mode":"orbit",test!="lead");
            string why="unexpected_field";
            switch (test)
            {
                case "invalid": why="unknown_shortcut"; break;
                case "x": case "y": a.Remove(test); why="incomplete_target"; break;
                case "key": case "modifier": a[test]="Alt+F4"; break;
                case "holdMs": a["holdMs"]=50; break;
                case "lead": a["modifierLeadMs"]=35; break;
                case "press_only": why="shortcut_press_only"; break;
                case "outside": a["x"]=7; why="target_not_in_source"; break;
                case "stale": Call("get_cursor",new {}); why="stale_frame"; break;
            }
            var r=Call("shortcut",a,true);
            Verify(Equals(r["reason"],why) && (int)r["inputEvents"]==0,"combat preflight "+test);
        }
        var press=CombatArgs("directional_scan",false);
        press.Remove("command"); press["key"]="V";
        Verify((int)Call("press_key",press)["keyEvents"]==2,"physical V still accessible");
        var click=CombatArgs("orbit",true);
        click.Remove("command"); click["modifier"]="W"; click["kind"]="left";
        Verify((int)Call("click",click)["buttonEvents"]==2 && (int)State()["heldCount"]==0,"physical W with click");
        var denied=CombatArgs("orbit",false);
        denied.Remove("command"); denied["key"]="Alt+F4";
        Verify(Equals(Call("press_key",denied,true)["reason"],"unsupported_key"),"no arbitrary key recombination");
    }
    static void CombatLog(string root)
    {
        var rows=Directory.GetFiles(Path.Combine(root,"EveOS","Logs"),"*.jsonl")
            .SelectMany(file=>File.ReadLines(file)).Select(line=>Json.Parse(line).AsMap()).ToArray();
        var finish=rows.Single(r=>Equals(r.Get("command"),"unlock_target") && Equals(r.Get("modifier"),"Ctrl+Shift"));
        var inputs=rows.Where(r=>Equals(r["event"],"input") && Equals(r["callId"],finish["callId"]));
        string order=String.Join(",",inputs.Select(r=>r["action"]+"="+r["code"]));
        Verify(order=="key.down=17,key.down=16,button.down=1,button.up=1,key.up=16,key.up=17" &&
            Convert.ToDouble(finish["modifierTailActualMs"])>=100 && (int)rows.Last()["droppedBatches"]==0 &&
            !Json.Encode(rows).Contains("NOT_A_COMBAT_KEY"),"combat reverse release, tail, sanitized logs");
    }

    sealed class CombatDevice : Device
    {
        public readonly HashSet<int> Down=new HashSet<int>();
        public readonly List<string> Actions=new List<string>();
        public Action<string> OnSend;
        public int Lost;
        public bool Focus=true;
        public CombatDevice() { Width=100; Height=100; }
        public override void BeginFrame() { Check(); }
        public override Bitmap Capture() { return new Bitmap(Width,Height); }
        public override object Describe() { return new {}; }
        public override Map ReadCursor() { return CursorSample(10,10,0,0,Width,Height,96); }
        public override void Check() { if (!Focus) throw new InvalidOperationException("focus_or_geometry_changed"); }
        public override bool Held(int code) { return code!=Lost && Down.Contains(code); }
        public override void VerifyPointer(int x,int y) { if (x!=10 || y!=10) throw new Exception("unexpected pointer"); }
        public override void Move(int x,int y,Action beforeMove=null) { throw new Exception("unexpected movement"); }
        public override void Wheel(int ticks) { throw new Exception("unexpected wheel"); }
        public override void Button(int code,bool down) { Key(code,down); }
        public override void Key(int code,bool down)
        {
            string action=(down?"+":"-")+code;
            Actions.Add(action);
            if (OnSend!=null) OnSend(action);
            if (!(down?Down.Add(code):Down.Remove(code))) throw new Exception("input ownership");
        }
    }
    static Map CombatResult(Session s,string tool,Map args,CancellationToken token)
    {
        var response=Json.Parse(Json.Encode(s.Call(tool,args,token))).AsMap();
        return Json.Parse((string)response.Items("content",9)[0].AsMap()["text"]).AsMap();
    }
    static void CombatFailures()
    {
        var plain=new KeyBindings(new[]{"Alt+C"},new[]{"Ctrl"});
        Verify(!Tools.Allows("mouse","shortcut",true) && !Tools.Allows("click","shortcut",true,true) &&
            !plain.Names.Contains("V") && !plain.ClickModifiers.Contains("W"),"combat disabled without startup flag");
        var remap=new CombatProfile("directional_scan:K","tag_x:Z","approach:none");
        var bound=new KeyBindings(new[]{"Alt+C"},new[]{"Ctrl"},remap);
        Verify(!bound.Names.Contains("V") && !bound.Names.Contains("Q") && bound.Names.Contains("K") &&
            bound.ClickModifiers.Contains("Z") && remap.Key("tag_x")=="Z","startup override, disabling and unbound action");
        var mappedDevice=new CombatDevice();
        var mapped=new Session("mouse",mappedDevice,true,bound);
        var picture=CombatResult(mapped,"screenshot",new Map(),CancellationToken.None);
        var named=new Map {{"sessionId",mapped.Id},{"sourceFrameId",picture["frameId"]},{"command","tag_x"},
            {"x",10},{"y",10},{"operationId","mapped"},{"waitAfterMs",0}};
        var result=CombatResult(mapped,"shortcut",named,CancellationToken.None);
        Verify(Equals(result["modifier"],"Z") && String.Join("",mappedDevice.Actions)=="+90+1-1-90",
            "startup mapping reaches the target click unchanged");
        var baseSession=new Session("mouse",mappedDevice,true,plain);
        Verify(Equals(CombatResult(baseSession,"shortcut",named,CancellationToken.None)["reason"],"unknown_tool") &&
            mappedDevice.Actions.Count==4,"no dispatch of shortcut in a base session");
        foreach (var item in new[]{"unknown:K","approach:Alt+F4","approach:Win","orbit:Ctrl+Alt+Delete","tag_x:V",
            "approach:Esc","approach:Q+W","approach:Ctrl+Tab","approach:","approach:shift","approach:Alt+Tab"})
        {
            bool rejected=false;
            try { new CombatProfile(item); } catch (ArgumentException) { rejected=true; }
            Verify(rejected,"invalid combat profile "+item);
        }
        foreach (string fault in new[]{"cancel_first","cancel_second","cancel_button","cancel_tail","focus","right_shift",
            "escape","down_failure","up_failure","all_up_fail","letter_held","letter_lost"})
        using (var cts=new CancellationTokenSource())
        {
            var device=new CombatDevice();
            var s=new Session("mouse",device,true,new KeyBindings(new string[0],new string[0],new CombatProfile()));
            var first=CombatResult(s,"screenshot",new Map(),cts.Token);
            bool letter=fault.StartsWith("letter_");
            var a=new Map {{"sourceFrameId",first["frameId"]},{"sessionId",s.Id},{"operationId","unique"},
                {"command",letter?"orbit":"unlock_target"},{"x",10},{"y",10},{"waitAfterMs",0}};
            if (fault=="letter_held") device.Down.Add(87);
            device.OnSend=delegate(string eventName) {
                if ((fault=="cancel_first" && eventName=="+17") || (fault=="cancel_second" && eventName=="+16") ||
                    (fault=="cancel_button" && eventName=="+1") || (fault=="cancel_tail" && eventName=="-1")) cts.Cancel();
                if (fault=="letter_lost" && eventName=="+1") device.Lost=87;
                if (fault=="focus" && eventName=="+16") device.Focus=false;
                if (fault=="escape" && eventName=="+1") device.Down.Add(27);
                if (fault=="right_shift" && eventName=="+16") device.Down.Add(161);
                if ((fault=="down_failure" && eventName=="+16") || (fault=="up_failure" && eventName=="-16") ||
                    (fault=="all_up_fail" && eventName.StartsWith("-"))) throw new InvalidOperationException("injected_failure");
            };
            var r=CombatResult(s,"shortcut",a,cts.Token);
            string expected=fault=="letter_held"?"":fault=="letter_lost"?"+87+1-1-87":
                fault=="cancel_first"?"+17-17":fault=="down_failure"?"+17+16-17":
                fault=="cancel_second" || fault=="focus" || fault=="right_shift"?"+17+16-16-17":"+17+16+1-1-16-17";
            bool failed=fault=="up_failure" || fault=="all_up_fail";
            Verify(String.Join("",device.Actions)==expected && s.Halted==(failed || fault=="escape") &&
                (bool)r["releaseSucceeded"]==!failed && !r.ContainsKey("frameId") &&
                (fault!="letter_lost" || (r.Str("reason")=="modifier_lost" && device.Down.Count==0)) &&
                (fault!="letter_held" || device.Down.Contains(87)),"combat cleanup "+fault);
        }
    }
}
