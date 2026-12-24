using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    abstract class PilotStage : IDisposable
    {
        internal int Frame {get; set;}
        internal abstract bool Renew(InputAuthority owner);
        internal abstract object Invoke(string id,string name,Map args);
        internal abstract Map Validate(string json);
        public abstract void Dispose();
    }

    // The pilot chooses the UI path. The host enforces mission boundaries and input ownership.
    sealed class FlightStage : PilotStage
    {
        internal const string Home="Simbeloud VI - Moon 1 - Freedom Extension Storage";
        internal const string Ship="317 (Astero)";
        internal const string Order="Контрольный вылет 317 (Astero) из "+Home+
            ". Только Undock, местная звезда Simbeloud на 0 м и Dock на ту же станцию. Без смены системы, боя и любых других действий.";
        static readonly Dictionary<string,string> Reasons=new Dictionary<string,string>{
            {"wrong_start","Не подтверждены корабль, система или исходная станция."},
            {"undock_unavailable","Undock недоступен."},
            {"sun_not_visible","Звезда не найдена в Overview."},
            {"warp_zero_unverified","Дистанция варпа 0 м не подтверждена."},
            {"warp_unverified","Начало варпа не подтверждено."},
            {"arrival_unverified","Прибытие к звезде не подтверждено."},
            {"station_not_visible","Исходная станция не найдена в Overview."},
            {"station_name_unreadable","Полное имя станции не читается."},
            {"station_ambiguous","Нельзя однозначно выбрать исходную станцию."},
            {"selection_unverified","Выбор станции не подтверждён в Selected Item."},
            {"dock_unavailable","Dock недоступен."},
            {"hangar_unverified","Возврат в исходный ангар не подтверждён."},
            {"unsafe","Малая заметила возможную угрозу."},
            {"obstructed","Интерфейс перекрыт."},
            {"other","Точная причина не указана."}
        };
        internal static string ReasonCodes { get { return String.Join(", ",Reasons.Keys); } }
        enum Phase { Start, Outbound, Return, Destination, Docking, Complete }
        Phase phase;
        static readonly string[] Stages={"undock","to_sun","select_home","verify_home","hangar","final"};
        static readonly string[] StageNames={"выход со станции","полёт к звезде","выбор исходной станции",
            "проверка станции и Dock","проверка ангара","проверка отчёта"};
        static readonly string[] Clicks={"undock","select_sun","sun_menu","warp_zero","select_home","home_menu","dock"};
        bool warpReported;
        int clicks;
        string[] Options()
        {
            switch(phase) {
                case Phase.Start: return new[]{"undock"};
                case Phase.Outbound: return new[]{"select_sun","sun_menu","warp_zero"};
                case Phase.Return: return warpReported?new[]{"select_home","home_menu"}:new[]{"warp_active","select_home","home_menu"};
                case Phase.Destination: return new[]{"select_home","home_menu","dock"};
                case Phase.Docking: return new[]{"hangar"};
                default: return new string[0];
            }
        }
        string Record(string step)
        {
            switch(step) {
                case "undock": phase=Phase.Outbound;return "Андок отправлен.";
                case "select_sun": return "Отправлен выбор звезды.";
                case "sun_menu": return "Отправлено открытие меню звезды.";
                case "warp_zero": phase=Phase.Return;return "Команда варпа отправлена.";
                case "warp_active": warpReported=true;return "Малая видит активный варп.";
                case "select_home": case "home_menu":
                    phase=Phase.Destination;return "Проверяю выбранную станцию перед Dock.";
                case "dock": phase=Phase.Docking;return "Dock отправлен. Жду ангар.";
                case "hangar": phase=Phase.Complete;return "Малая видит 317 в исходном ангаре.";
                default: throw new InvalidOperationException("wrong_step");
            }
        }
        internal static object[] Tools()
        {
            var empty=new {type="object",properties=new {},additionalProperties=false};
            var common=new {type="integer",minimum=1};
            var coordinate=new {type="integer",minimum=0};
            return new object[]{
                new {type="function",name="eveos_get_window",description="Identify the EVE client. It may initially be in the background.",inputSchema=empty},
                new {type="function",name="eveos_screenshot",description="Fresh full client image for one step.",inputSchema=empty},
                new {type="function",name="eveos_click",description="One click in client pixels. sun_menu and home_menu right-click. Other steps left-click. select_home can inspect a truncated station name. Verify destination before dock.",
                    inputSchema=new {type="object",additionalProperties=false,required=new[]{"step","frame","x","y"},
                        properties=new {step=new {type="string",@enum=Clicks},frame=common,x=coordinate,y=coordinate}}},
                new {type="function",name="eveos_confirm",description="No input. Optional warp_active report. Confirm hangar only after return to the ordered station in 317.",
                    inputSchema=new {type="object",additionalProperties=false,required=new[]{"step","frame"},
                        properties=new {step=new {type="string",@enum=new[]{"warp_active","hangar"}},frame=common}}}
            };
        }
        readonly PilotChannel channel;
        readonly PanelLink link;
        readonly HashSet<string> calls=new HashSet<string>();
        readonly Action<string> log;
        Map window;
        int shots;
        bool fresh,failed;
        internal FlightStage(PilotChannel pilot,PanelLink current,Action<string> audit)
        {
            channel=pilot;link=current;log=audit;
        }
        internal override bool Renew(InputAuthority owner) { return owner.Accepts(channel) && !link.Stopping; }
        static void Check(bool ok,string reason) { PilotProgram.Verify(ok,reason); }
        Map Call(string name,Map args,out object[] content)
        {
            var raw=Json.Parse(Json.Encode(name=="focus_game"?channel.InitialFlightFrame():channel.Call(name,args))).AsMap();
            content=raw.Items("content",2);
            var meta=Json.Parse((string)content[0].AsMap()["text"]).AsMap();
            if(!Equals(raw.Get("isError"),false)) {
                var cause=meta.Get("reason") as string;
                throw new InvalidOperationException(CallTrace.SafeReason(cause)??(cause!=null && System.Text.RegularExpressions.Regex.IsMatch(cause,"^[a-z_]{1,60}$")?cause:"mcp_refused"));
            }
            Check(Equals(meta.Get("sessionId"),channel.SessionId) && Equals(meta.Get("mode"),"mouse"),"foreign_frame");
            return meta;
        }
        void Window(bool initial=false,bool restored=false)
        {
            object[] blocks;
            var current=Call("get_window",new Map(),out blocks)["window"].AsMap();
            Check(Equals(current.Get("found"),true) && !Equals(current.Get("ambiguous"),true),"missing_or_ambiguous_client");
            if(!initial) Check(Equals(current.Get("active"),true) && Equals(current.Get("minimized"),false),"inactive_client");
            if(window!=null) {
                Check(Equals(current.Get("pid"),window.Get("pid")),"client_changed");
                if(!restored) Check(new[]{"x","y","width","height","dpi"}.All(k=>Equals(current.Get(k),window.Get(k))),"client_changed");
            }
            window=current;
        }
        static object Text(string text) { return new {success=true,contentItems=new[]{new {type="inputText",text}}}; }
        internal override object Invoke(string id,string name,Map args)
        {
            try { return Execute(id,name,args); }
            catch { failed=true;throw; }
        }
        object Execute(string id,string name,Map args)
        {
            Check(!failed && !link.Stopping && phase!=Phase.Complete && calls.Add(id),"flight_closed");
            args=link.Reports.Take(args,log);
            if(name=="eveos_get_window") {
                args.Only("");Check(window==null,"duplicate_window");Window(true);
                return Text("Client found. Request eveos_screenshot. Start only in the ordered hangar and ship. If already in space, report blocked / wrong_start.");
            }
            Check(window!=null,"window_unchecked");
            object[] content;
            if(name=="eveos_screenshot") {
                args.Only("");Check(++shots<=40,"frame_budget");
                bool initial=shots==1;
                Map image;
                if(initial) {
                    bool minimized=Equals(window.Get("minimized"),true);
                    link.Fact="Запрашиваю фокус EVE. Если Windows не переключит окно, выбери игру вручную.";
                    log("initial_focus");
                    image=Call("focus_game",new Map(),out content);
                    Check(Equals(image.Get("active"),true) && Equals(image.Get("inputCompleted"),true) &&
                        Equals(image.Get("releaseSucceeded"),true) && Equals(image.Get("buttonEvents"),0) &&
                        Equals(image.Get("keyEvents"),0) && Equals(image.Get("wheelEvents"),0) &&
                        (Equals(image.Get("inputEvents"),0) || Equals(image.Get("inputEvents"),1)),"focus_unverified");
                    Window(false,minimized);
                } else {
                    Window();
                    image=Call("screenshot",new Map{{"format","jpeg"}},out content);
                    Check(Equals(image.Get("inputEvents"),0),"unexpected_input");
                }
                var cursor=image.Get("cursor").AsMap();
                Check(Equals(cursor.Get("insideClient"),true) &&
                    new[]{"leftPressed","rightPressed","middlePressed"}.All(k=>Equals(cursor.Get(k),false)) &&
                    Equals(image.Get("clientWidth"),window["width"]) &&
                    Equals(image.Get("clientHeight"),window["height"]) && content.Length==2 &&
                    Equals(content[1].AsMap().Get("mimeType"),"image/jpeg"),"invalid_observation");
                Frame=image.Num("frameId",Frame+1,int.MaxValue);fresh=true;
                if(initial) link.Fact="EVE активна. Сверяю ангар и корабль.";
                link.Observation(Frame);
                log("frame "+Frame+" for "+Stages[(int)phase]);
                return new {success=true,contentItems=new object[]{
                    new {type="inputText",text="frame="+Frame+" active=true cursorInside=true size="+window["width"]+"x"+window["height"]+" available="+String.Join(",",Options())+" or observe again"+link.Reports.Request()},
                    new {type="inputImage",imageUrl="data:image/jpeg;base64,"+(string)content[1].AsMap()["data"]}}};
            }
            bool confirm=name=="eveos_confirm";
            Check(confirm || name=="eveos_click","unexpected_tool");
            args.Only(confirm?"step frame":"step frame x y");
            Check(fresh && Equals(args.Get("frame"),Frame),"stale_frame");
            fresh=false;
            string step=args.Get("step") as string;
            Check(Options().Contains(step) && (confirm?(step=="warp_active" || step=="hangar"):Clicks.Contains(step)),"wrong_step");
            Window();
            if(!confirm) {
                Check(++clicks<=8,"click_budget");
                var input=new Map{{"sessionId",channel.SessionId},{"sourceFrameId",Frame},{"operationId","flight-"+clicks},
                    {"kind",step=="sun_menu" || step=="home_menu"?"right":"left"},{"x",args.Num("x",0,(int)window["width"]-1)},
                    {"y",args.Num("y",0,(int)window["height"]-1)},{"moveAway",false},{"waitAfterMs",250}};
                log("attempt "+step+" frame "+Frame);
                link.Fact="Исход "+step+" пока неизвестен.";
                var reply=Call("click",input,out content);
                Check(Equals(reply.Get("inputCompleted"),true) && Equals(reply.Get("releaseSucceeded"),true) &&
                    Equals(reply.Get("completedClicks"),1) && Equals(reply.Get("sourceFrameId"),Frame),"uncertain_click");
            }
            log((confirm?"reported ":"sent ")+step+" frame "+Frame);
            link.Fact=Record(step);
            return Text(phase==Phase.Complete?"Report the result.":"Observe a fresh frame.");
        }
        internal override Map Validate(string json)
        {
            Check(!failed && !link.Stopping,"flight_closed");
            string step=Stages[(int)phase];
            string location=" Этап — "+StageNames[(int)phase]+
                (Frame>0?", последний кадр "+Frame:"")+".";
            Check(!String.IsNullOrEmpty(json) && json.Length<=1024,"missing_result");
            var m=Json.Parse(json).AsMap();m.Only("status frame fact reason");
            Check(m.Count==4,"incomplete_result");
            if(Equals(m["status"],"blocked") || Equals(m["status"],"uncertain")) {
                Check(m["fact"]==null && (m["frame"]==null || Frame>0 && Equals(m["frame"],Frame)),"unverified_stop");
                // Forward only known codes. The model can see arbitrary text in game chat.
                string reason=m["reason"] as string;
                if(reason==null || !Reasons.ContainsKey(reason)) reason="other";
                m["reason"]=reason;
                link.Fact+=location+" "+Reasons[reason];
                log("pilot_stop "+m["status"]+" step="+step+" frame="+Frame+" reason="+reason);
                return m;
            }
            Check(phase==Phase.Complete && Equals(m.Get("status"),"done") && Equals(m.Get("frame"),Frame) &&
                Equals(m.Get("fact"),Home) && m["reason"]==null,"unverified_dock");
            return m;
        }
        public override void Dispose() {}
    }
}
