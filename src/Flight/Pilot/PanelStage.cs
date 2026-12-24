using System;
using System.Drawing;
using System.Linq;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // Simulation-only visual challenge. The result code is never in tool metadata.
    sealed partial class PanelStage : PilotStage
    {
        const int Left=200,Top=100,W=760,H=340;
        readonly Bitmap board=new Bitmap(W,H);
        readonly Demo panel=new Demo();
        readonly int targetX;
        readonly string code;
        readonly PilotChannel pilot;
        readonly RoutePanel route;
        readonly HashSet<string> requests=new HashSet<string>();
        readonly object[] region={new Map{{"name","Panel"},{"x",Left},{"y",Top},{"width",W},{"height",H}}};
        internal readonly string Target;
        internal bool Confirmed { get; private set; }
        internal bool Clicked { get; private set; }
        bool observed,attempted;
        int shots;
        internal static object[] Tools(bool mission=false)
        {
            var empty=new {type="object",properties=new {},additionalProperties=false};
            var tools=new object[]{
                new {type="function",name="eveos_get_window",description="Check the virtual panel once before observing.",inputSchema=empty},
                new {type="function",name="eveos_screenshot",description="Read the full simulator panel. Returns a frame number and a 760 by 340 image.",inputSchema=empty},
                new {type="function",name="eveos_click",description="One left click on the ordered button. Use the latest frame and image-local pixels from top left.",
                    inputSchema=new {type="object",additionalProperties=false,required=new[]{"frame","x","y"},
                        properties=new {frame=new {type="integer"},x=new {type="integer"},y=new {type="integer"}}}}
            };
            return mission?tools.Concat(new[]{RoutePanel.Tool()}).ToArray():tools;
        }
        static readonly string[] Names={"eveos_get_window","eveos_screenshot","eveos_click","eveos_identify"};
        internal static bool Allowed(string tool) { return Names.Contains(tool); }

        internal PanelStage(InputAuthority owner,string turn,string target,RoutePanel mission=null)
        {
            PilotProgram.Verify(target=="DOCK" || target=="UNDOCK","unknown_objective");
            Target=target;
            route=mission;
            PilotProgram.Verify(route==null || route.Target==target,"wrong_mission");
            var random=new Random(Guid.NewGuid().GetHashCode());
            targetX=random.Next(2)==0?60:420;
            code=random.Next(10000,100000).ToString();
            panel.TestBoard=board;
            Render();
            pilot=owner.Grant("panel-"+target,1,Guid.NewGuid().ToString("N"),turn,panel);
        }
        internal override bool Renew(InputAuthority owner) { return owner.Heartbeat(pilot); }
        void Render()
        {
            using(var g=Graphics.FromImage(board))
            using(var title=new Font("Segoe UI",25,FontStyle.Bold,GraphicsUnit.Pixel))
            using(var label=new Font("Consolas",39,FontStyle.Bold,GraphicsUnit.Pixel))
            using(var center=new StringFormat {Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center}) {
                g.Clear(Color.FromArgb(10,22,34));
                if(route==null) g.DrawString("EveOS    /    PILOT TRAINER    /    317",title,Brushes.LightSteelBlue,60,38);
                else route.Draw(g,Clicked);
                if(route!=null && route.ReadOnly) {
                    g.DrawString(route.Position+" "+route.Mark,label,Brushes.Aquamarine,new RectangleF(0,100,W,160),center);
                    return;
                }
                if(Clicked) {
                    g.DrawString(Target+" "+code,label,Brushes.Aquamarine,new RectangleF(0,100,W,160),center);
                    return;
                }
                foreach(int x in new[]{60,420}) {
                    var rect=new Rectangle(x,132,280,112);
                    g.FillRectangle(Brushes.DarkSlateGray,rect);
                    g.DrawRectangle(Pens.Aquamarine,rect);
                    g.DrawString(x==targetX?Target:Target=="DOCK"?"UNDOCK":"DOCK",label,Brushes.White,rect,center);
                }
            }
        }
        static Map Metadata(object result,out object[] blocks)
        {
            var reply=Json.Parse(Json.Encode(result)).AsMap();
            blocks=reply.Items("content",8);
            var meta=Json.Parse((string)blocks[0].AsMap()["text"]).AsMap();
            if(!Equals(reply.Get("isError"),false))
                throw new InvalidOperationException("eveos_"+(meta.Get("reason")??"rejected"));
            return meta;
        }
        internal override object Invoke(string id,string name,Map args)
        {
            PilotProgram.Verify(Allowed(name) && (route!=null || name!="eveos_identify") &&
                requests.Count<8 && requests.Add(id),"tool_denied_or_duplicate");
            object[] blocks;
            if(name=="eveos_get_window") {
                args.Only("");
                PilotProgram.Verify(!observed,"duplicate_check");
                var info=Metadata(pilot.Call("get_window",new Map()),out blocks);
                PilotProgram.Verify(Equals(info["window"].AsMap()["active"],true),"inactive");
                observed=true;
                return Text("Simulator active. No focus change required.");
            }
            PilotProgram.Verify(observed,"window_unchecked");
            if(name=="eveos_identify") {
                route.Identify(args,Frame);
                return Text(route.ReadOnly?"Observation verified. No click allowed. Report now.":"Observation verified.");
            }
            if(name=="eveos_screenshot") {
                args.Only("");
                PilotProgram.Verify(++shots<=4 && (!attempted || Clicked),"observation_limit");
                var image=Metadata(pilot.Call("screenshot",new Map{{"regions",region},{"format","png"}}),out blocks);
                Frame=(int)image["frameId"];
                PilotProgram.Verify(blocks.Length==2 && Equals(blocks[1].AsMap()["mimeType"],"image/png"),"bad_image");
                if(route!=null) route.Observe(Clicked);
                Confirmed=Clicked;
                return new {success=true,contentItems=new object[]{
                    new {type="inputText",text="frame="+Frame},
                    new {type="inputImage",imageUrl="data:image/png;base64,"+(string)blocks[1].AsMap()["data"]}}};
            }
            args.Only("frame x y");
            PilotProgram.Verify(!attempted,"repeat_denied");
            attempted=true;
            PilotProgram.Verify(route==null || route.Identified && !route.ReadOnly,"route_input_denied");
            PilotProgram.Verify(Frame!=0 && args.Num("frame",1,int.MaxValue)==Frame,"stale_frame");
            int px=args.Num("x",0,W-1),py=args.Num("y",0,H-1);
            PilotProgram.Verify(new Rectangle(targetX,132,280,112).Contains(px,py),"outside_order");
            var click=new Map{{"sessionId",pilot.SessionId},{"sourceFrameId",Frame},{"operationId","panel-one"},
                {"x",Left+px},{"y",Top+py},{"kind","left"},{"moveAway",false},{"waitAfterMs",0},{"regions",region}};
            if(route!=null) route.Attempted=true;
            var sent=Metadata(pilot.Call("click",click),out blocks);
            PilotProgram.Verify(Equals(sent.Get("inputCompleted"),true) && Equals(sent.Get("completedClicks"),1),"click_uncertain");
            Clicked=true;
            Render();
            return Text("Click sent. Observe a fresh frame to verify the result.");
        }
        static object Text(string text) { return new {success=true,contentItems=new[]{new {type="inputText",text}}}; }

        internal override Map Validate(string json)
        {
            PilotProgram.Verify(!String.IsNullOrEmpty(json) && json.Length<=1024,"missing_result");
            var m=Json.Parse(json).AsMap();
            m.Only("status frame fact reason");
            PilotProgram.Verify(m.Count==4,"incomplete_result");
            var state=m.Str("status");
            PilotProgram.Verify(new[]{"done","blocked","uncertain","need_order"}.Contains(state),"unknown_status");
            if(m["frame"]!=null) PilotProgram.Verify(Frame>0 && Equals(m["frame"],Frame),"unverified_frame");
            if(m["fact"]!=null) m.Str("fact");
            if(state=="done" && route!=null && route.Home)
                PilotProgram.Verify(route.Identified && !attempted && Equals(m["frame"],Frame) &&
                    Equals(m["fact"],"HOME "+route.Mark) && m["reason"]==null,"unverified_home");
            else if(state=="done")
                PilotProgram.Verify(Confirmed && Equals(m["frame"],Frame) && Equals(m["fact"],Target+" "+code)
                    && m["reason"]==null,"unverified_done");
            else {
                m.Str("reason");
                // Never copy an unverified free-form claim into the status channel.
                m["fact"]=null;
                if(attempted && !Confirmed) m["status"]="uncertain";
            }
            return m;
        }
        internal static void TestRoundtrip()
        {
            using(var owner=new InputAuthority(15000))
            using(var stage=new PanelStage(owner,"t2","UNDOCK")) {
                stage.Invoke("1","eveos_get_window",new Map());
                stage.Invoke("2","eveos_screenshot",new Map());
                stage.Invoke("3","eveos_click",new Map{{"x",stage.targetX+70},{"y",180},{"frame",stage.Frame}});
                PilotProgram.Verify(stage.Clicked && !stage.Confirmed,"premature_confirmation");
                stage.Invoke("4","eveos_screenshot",new Map());
                var result=stage.Validate(Json.Encode(new {status="done",frame=stage.Frame,fact=stage.Target+" "+stage.code,reason=(string)null}));
                PilotProgram.Verify(Equals(result["status"],"done"),"test_done");
                owner.Pause();
                Console.WriteLine("PASS / one validated click, fresh image and verified JSON");
            }
        }
        public override void Dispose() { board.Dispose(); }
    }
}
