using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace EveOS {
sealed partial class Server {
    internal Map FixtureCall(string name,Map q,bool error=false){
        lock(deviceGate){
            var response=Json.Parse(Json.Encode(DroneAwareCall(name,q,CancellationToken.None,null))).AsMap();
            if(!Equals(response["isError"],error)) throw new Exception("unexpected reply "+Json.Encode(((object[])response["content"])[0]));
            return Json.Parse(((object[])response["content"])[0].AsMap().StrForTest()).AsMap();
        }
    }
    internal bool PassiveSampled(){lock(deviceGate) return droneSamples>=2;}
    internal bool CanWarpForTest(){lock(deviceGate) return DroneClear();}
    internal void GapForTest(){lock(deviceGate) PauseDrones("drone_count_uncertain");}
    internal void SetFlyingBaseline(){
        lock(deviceGate){
            droneHistory=new DroneHistory();
            droneHistory.Add(DroneReading.Parse(new[]{"Drones in Bay (1)","Drones in Space (4/4)"}));
            droneAt=scanClock.ElapsedMilliseconds;
        }
    }
    internal void SimulateLaunch(){
        lock(deviceGate) droneHistory.Add(DroneReading.Parse(new[]{"Drones in Bay (4)","Drones in Space (2/4)","Hobgoblin I (Idle)"}));
    }
}
static class DroneTests {
    internal static string StrForTest(this Map m){return (string)m["text"];}
    sealed class Simulator:Device {
        internal Bitmap frame;internal string keys="";
        readonly HashSet<int> held=new HashSet<int>();
        public override object Describe(){return new {};}
        public override Map ReadCursor(){return CursorSample(40,40,0,0,Width,Height,96);}
        public override void Check(){}
        public override void BeginFrame(){}
        public override Bitmap Capture(){return (Bitmap)frame.Clone();}
        public override void Move(int x,int y,Action beforeMove=null){throw new Exception();}
        public override void Button(int b,bool down){throw new Exception();}
        public override void Wheel(int ticks){throw new Exception();}
        public override void Key(int code,bool down){keys+=(down?"+":"-")+code;if(down)held.Add(code);else held.Remove(code);}
        public override bool Held(int k){return held.Contains(k);}
        public override void VerifyPointer(int x,int y){}
    }
    static void Check(bool ok,string name){if(!ok) throw new Exception(name); Console.WriteLine("PASS "+name);}
    static DroneReading Flying(int red){
        var d=DroneReading.Parse(new[]{"Drones in Bay (4)","Drones in Space (1/4)","Hobgoblin I (Idle)"});
        d.RedPixels[0]=red;return d;
    }
    const string Flight="arcs/preflight-calibration/drone-astero-317-20261221/";
    static Bitmap Panel(string file){
        using(var b=new Bitmap(Flight+file+".png"))
            return b.Clone(new Rectangle(42,25,b.Width-42,b.Height-25),System.Drawing.Imaging.PixelFormat.Format32bppRgb);
    }
    static void FieldCalibration(){
        var readings=new Dictionary<string,DroneReading>();
        var data=Json.Parse(File.ReadAllText(Flight+"calibration.json")).AsMap();
        foreach(var item in data.Items("samples",64)){
            var sample=item.AsMap();
            string file=Path.GetFileNameWithoutExtension(sample.Str("file"));
            using(var full=new Bitmap(Flight+file+".png"))
            using(var panel=Panel(file)){
                foreach(var image in new[]{full,panel}){
                    var r=DroneReading.Read(image);
                    Check(r.Compact && r.Bay==(int)sample["bay"] && r.Space==(int)sample["space"] &&
                        r.Limit==(int)data["limit"] && r.Empty==(bool)sample["noItem"],file+" "+image.Width+" counts");
                    if(sample.Str("state","idle")=="returning")
                        Check(!r.Idle && r.States.Length==r.Space && r.States.All(s=>s=="returning") &&
                            r.RedPixels.Length==r.Space && r.RedPixels.All(p=>p==0),file+" returning rows and bars");
                    else if(r.Space>0) Check(r.Idle && r.Lines.Length==r.Space &&
                        r.Lines.All(s=>s=="Warrior I Idle") && r.States.All(s=>s=="idle") && r.RedPixels.Length==r.Space &&
                        r.RedPixels.All(p=>p==0),file+" idle rows and bars");
                    readings[file]=r;
                }
            }
        }
        var history=new DroneHistory();
        history.Add(readings["baseline"]);
        Check(history.CanWarp && history.VerifyChange("launch",readings["idle"])=="confirmed","launch counts");
        history.Add(readings["launch-transition"]);
        Check(history.Pending && !history.CanWarp && !history.Alerts.Any(),"9+0: no clear or loss alert");
        history.Add(readings["idle"]);
        Check(!history.Pending && !history.CanWarp && history.Alerts.SetEquals(new[]{"drones_idle"}),"6+4: total recovered");
        history.Add(readings["tooltip"]);
        foreach(var key in new[]{"returning-four","returning-three","returning-two"}){
            history.Add(readings[key]);
            Check(!history.CanWarp && !history.Pending && !history.Alerts.Contains("all_drones_returned"),key+" wait");
        }
        Check(history.VerifyChange("recall",readings["recalled"])=="confirmed","recall counts");
        history.Add(readings["recalled"]);
        Check(history.CanWarp && history.Alerts.SetEquals(new[]{"drones_idle","all_drones_returned"}),"10+0: return");
        history.Add(readings["idle"]);history.Alerts.Clear();
        history.Add(readings["launch-transition"]);history.Add(readings["launch-transition"]);
        Check(!history.CanWarp && history.Alerts.SetEquals(new[]{"verify_drone_count"}),"persistent deficit blocks warp");
        var late=new DroneHistory();
        late.Add(readings["launch-transition"]);late.Add(readings["idle"]);late.Add(readings["launch-transition"]);
        Check(!late.CanWarp,"mid-launch baseline cannot lower observed total");
        late.Add(readings["recalled"]);
        Check(late.CanWarp,"mid-launch baseline recovers");
        using(var hidden=Panel("baseline")){
            using(var g=Graphics.FromImage(hidden)) g.FillRectangle(Brushes.Black,120,53,28,13);
            try{DroneReading.Read(hidden);throw new Exception("covered count accepted");}
            catch(InvalidOperationException e){Check(e.Message=="drone_count_uncertain","covered count fails closed");}
        }
        using(var start=Panel("baseline"))
        using(var next=Panel("launch-transition"))
        using(var idle=Panel("idle"))
        using(var end=Panel("recalled")){
            var dev=new Simulator{Width=start.Width,Height=start.Height,frame=start};
            var keys=new KeyBindings(new[]{"Alt+C"},new[]{"Ctrl"},new CombatProfile(),true,true);
            var session=new Session("mouse",dev,true,keys,true);
            var server=new Server("mouse",session);
            bool pendingOnBus=false,idleOnBus=false,stoppedOnBus=false;
            server.SensorSink=(source,payload,state,age)=>{
                if(source!="drone")return;
                if(payload==null){stoppedOnBus=true;return;}
                stoppedOnBus=false;
                var sample=Json.Parse(Json.Encode(payload)).AsMap();
                pendingOnBus|=Equals(sample["countPending"],true);
                idleOnBus|=Equals(sample["idleHint"],true) && Equals(sample["countPending"],false);
            };
            server.FixtureCall("screenshot",new Map());
            var bounds=new Map{{"action","monitor"},{"x",0},{"y",0},{"width",dev.Width},{"height",dev.Height},{"guardWarp",true}};
            var req=new Map{{"action","prewarp"}};
            try{
                server.FixtureCall("drone",bounds);
                Check(SpinWait.SpinUntil(server.PassiveSampled,2000),"compact passive monitor");
                server.GapForTest();
                Check(!server.CanWarpForTest(),"unreadable tick invalidates clearance");
                Check(SpinWait.SpinUntil(server.CanWarpForTest,2000),"monitor recovers after one gap");
                dev.frame=next;
                var r=server.FixtureCall("drone",req)["drone"].AsMap();
                Check((bool)r["countPending"] && r.Str("prewarp")=="verify_manually","transition manual check");
                var warp=new Map{{"command","warp"}};
                Check(server.FixtureCall("shortcut",warp,true).Str("reason")=="check_drones_before_warp","transition guard");
                dev.frame=idle;
                r=server.FixtureCall("drone",req)["drone"].AsMap();
                Check(!(bool)r["countPending"] && r.Str("prewarp")=="drones_out","idle guard");
                dev.frame=end;
                r=server.FixtureCall("drone",req)["drone"].AsMap();
                Check(r.Str("prewarp")=="none_visible" && dev.keys=="","return confirmed without input");
            }finally{server.FixtureCall("drone",new Map{{"action","stop"}});}
            Check(pendingOnBus && idleOnBus && stoppedOnBus,"observer tracks uncertain, idle and stopped");
            bounds["action"]="drone_status";bounds.Remove("guardWarp");
            server.FixtureCall("drone",bounds);
            Func<string,Bitmap,Map> send=(action,result)=>{
                var shot=server.FixtureCall("screenshot",new Map());
                dev.frame=result;
                return server.FixtureCall("drone",new Map{{"action",action},{"operationId","field-"+action},
                    {"sessionId",session.Id},{"sourceFrameId",shot["frameId"]},{"waitAfterMs",0}});
            };
            var partial=send("launch",next);
            Check(Equals(partial["visualConfirmed"],false) && partial.Str("visualStatus")=="counts_pending" &&
                !server.CanWarpForTest(),"post-launch 9+0 invalidates previous clearance");
            dev.frame=idle;
            server.FixtureCall("drone",req);
            Check(Equals(send("recall",end)["visualConfirmed"],true) && server.CanWarpForTest(),"fresh recall verified");
            Check(dev.keys=="+16+70-70-16+16+82-82-16","exactly one launch and recall");
        }
    }
    // Two windows of Overview stand one under the other now, so the drones are lower
    // (#184). Only the place the pilot names counts, and what stands above is not read.
    static void UnderTwoWindows(){
        using(var panel=Panel("idle"))
        using(var client=new Bitmap(1920,1008)){
            int x=1376,y=1008-panel.Height;
            using(var g=Graphics.FromImage(client))using(var font=new Font("Consolas",13,GraphicsUnit.Pixel)){
                g.Clear(Color.Black);
                using(var ground=new SolidBrush(Color.FromArgb(10,11,12)))g.FillRectangle(ground,x,0,544,y);
                for(int row=0;y-20*row>300;row++)g.DrawString("Drones in Bay (9)   Drones in Space (1/4)",font,Brushes.WhiteSmoke,x+30,y-20*(row+1));
                g.DrawImage(panel,new Rectangle(x,y,panel.Width,panel.Height),0,0,panel.Width,panel.Height,GraphicsUnit.Pixel);
            }
            var dev=new Simulator{Width=1920,Height=1008,frame=client};
            var server=new Server("mouse",new Session("mouse",dev,true,new KeyBindings(new[]{"Alt+C"},new[]{"Ctrl"},new CombatProfile(),true,true),true));
            server.FixtureCall("screenshot",new Map());
            var r=server.FixtureCall("drone",new Map{{"action","drone_status"},{"x",x},{"y",y},{"width",panel.Width},{"height",panel.Height}})["drone"].AsMap();
            Check((int)r["bay"]==6 && (int)r["inSpace"]==4 && dev.keys=="","drones under two windows of Overview");
        }
    }
    static void ColorFixtures(){
        var dir=Path.Combine("tests","fixtures","drones");
        using(var idle=new Bitmap(Path.Combine(dir,"DroneReflex-Irnin-Panel-28.png")))
        using(var combat=new Bitmap(Path.Combine(dir,"DroneReflex-030-Savage-engage.png")))
        using(var partial=new Bitmap(Path.Combine(dir,"DroneReflex-Irnin-Fighting-78.png")))
        using(var recall=new Bitmap(Path.Combine(dir,"DroneReflex-Irnin-Returning-83.png"))){
            var h=new DroneHistory();
            h.Add(DroneReading.Read(idle));
            var fighting=DroneReading.Read(combat);
            Check(fighting.States.Length==4 && fighting.States.All(s=>s=="fighting") &&
                h.VerifyChange("engage",fighting)=="confirmed","Idle to Fighting by icon and status");
            var cut=DroneReading.Read(partial);
            Check(cut.Space==4 && cut.States.Length==3 && cut.States.All(s=>s=="fighting") &&
                h.VerifyChange("engage",cut)!="confirmed","partial list ignores notification and missing row");
            var returning=DroneReading.Read(recall);
            Check(returning.Space==2 && returning.States.Length==2 &&
                returning.States.All(s=>s=="returning"),"Returning by icon and status");
        }
    }
    static int Main(string[] args){
        try{Run(args);return 0;}
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
    static void Run(string[] args){
        FieldCalibration();
        UnderTwoWindows();
        ColorFixtures();
        var h=new DroneHistory();
        var back=DroneReading.Parse(new[]{"Drones in Bay (S)","Drones in Space (ø/4)","No Item"});
        h.Add(back);Check(back.Clear && !h.Alerts.Any(),"no false return at baseline");
        Check(h.VerifyChange("launch",Flying(0))=="confirmed" && h.VerifyChange("launch",back)=="no_transition","launch evidence");
        var baseline=new DroneHistory();baseline.Add(Flying(0));
        Check(baseline.VerifyChange("engage",DroneReading.Parse(new[]{"Drones in Bay (4)","Drones in Space (1/4)","Hobgoblin I Fighting"}))=="confirmed","idle to fighting");
        Check(baseline.VerifyChange("recall",back)=="confirmed" && baseline.VerifyChange("recall",Flying(0))=="no_transition","recall evidence");
        h.Add(Flying(0));h.Add(Flying(12));
        Check(h.Alerts.Contains("drones_idle") && h.Alerts.Contains("drone_taking_damage"),"idle and damage");
        h.Add(DroneReading.Parse(new[]{"Drones in Bay (4)","Drones in Space (0/4)","No Item"}));
        Check(h.Missing && !h.Alerts.Contains("all_drones_returned"),"loss is not return");
        h.Add(back);Check(h.Alerts.Contains("all_drones_returned"),"total restored");
        var folded=DroneReading.Parse(new[]{"Drones in Bay (5)","Drones in Space (0/4)"});
        Check(!folded.Clear,"collapsed is unknown");
        Check(DroneReading.ReadMeters("81.5 km")==81500 && DroneReading.ReadMeters("1,500 m")==1500 && DroneReading.ReadMeters("?")==null,"distances");
        using(var b=new Bitmap(370,30)){
            using(var g=Graphics.FromImage(b)){
                g.Clear(Color.Black);g.FillRectangle(Brushes.Gray,260,12,75,4);g.FillRectangle(Brushes.Red,335,12,15,4);
            }
            Check(DroneReading.Red(b,10)==15,"bar red segments");
        }
        if(args.Length==2){
            using(var full=new Bitmap(args[0]))
            using(var crop=full.Clone(new Rectangle(1446,759,474,350),System.Drawing.Imaging.PixelFormat.Format32bppRgb))
            using(var panel=new Bitmap(args[1])){
                Check(full.Width==1920 && full.Height==1111 && panel.Size==crop.Size,"Irnin fixture geometry");
                foreach(var frame in new[]{crop,panel}){
                    var d=DroneReading.Read(frame);
                    Console.WriteLine(Json.Encode(new {d.Bay,d.Space,d.Limit,d.Idle,d.Lines,d.RedPixels}));
                    Check(d.Bay==1 && d.Space==4 && d.Limit==4,"Irnin counts");
                    Check(d.Idle && d.Lines.Length==4 && d.Lines.All(l=>l.IndexOf("idle",StringComparison.OrdinalIgnoreCase)>=0),"four idle rows");
                    Check(d.RedPixels.Length==4 && d.RedPixels.All(v=>v==0),"four visible health bars without red");
                }
            }
            return;
        }
        if(args.Length==0) return;
        using(var b=new Bitmap(args[0])){
            var d=new Simulator{Width=b.Width,Height=b.Height,frame=b};
            var keys=new KeyBindings(new[]{"Alt+C"},new[]{"Ctrl"},new CombatProfile(),true,true);
            var session=new Session("mouse",d,true,keys,true);
            var srv=new Server("mouse",session);
            Func<Map> screenshot=()=>srv.FixtureCall("screenshot",new Map());
            screenshot();
            var q=new Map{{"action","drone_status"},{"x",1396},{"y",787},{"width",470},{"height",146},
                {"distanceRegion",new Map{{"x",1475},{"y",59},{"width",90},{"height",24}}},{"controlRangeM",60000}};
            var r=srv.FixtureCall("drone",q)["drone"].AsMap();
            Console.WriteLine(Json.Encode(r));
            Check((int)r["bay"]==5 && (int)r["inSpace"]==0 && (int)r["limit"]==4 && (bool)r["noItem"],"real EVE panel");
            Check(Equals(r["selectedDistanceM"],158000) && Equals(r["selectedOutsideRange"],true),"Selected Item distance");
            srv.FixtureCall("drone",new Map{{"action","monitor"},{"guardWarp",true}});
            Check(SpinWait.SpinUntil(srv.PassiveSampled,2000),"monitor");
            Thread.Sleep(800);
            r=srv.FixtureCall("drone",new Map{{"action","prewarp"}})["drone"].AsMap();
            Check((int)r["samples"]>=4 && r.Str("prewarp")=="none_visible" && d.keys=="","500 ms passive samples");
            srv.SimulateLaunch();
            Check(srv.FixtureCall("shortcut",new Map{{"command","warp"}},true).Str("reason")=="check_drones_before_warp" && d.keys=="","guard mismatched bay total");
            var messages=srv.FixtureCall("drone",new Map{{"action","status"}})["drone"].AsMap();
            Check(((object[])messages["alerts"]).Contains("verify_drone_count"),"alert kept");
            srv.FixtureCall("drone",new Map{{"action","stop"}});
            Check(srv.FixtureCall("drone",new Map{{"action","engage"}},true).Str("reason")=="confirm_active_target","engage confirmation");
            Check(srv.FixtureCall("drone",new Map{{"action","engage"},{"targetConfirmed",true},{"controlRangeM",1000},{"targetDistanceM",1001}},true).Str("reason")=="target_outside_control_range","outside range");
            foreach(string action in new[]{"launch","engage","recall"}){
                var req=new Map{{"action",action},{"sessionId",session.Id},{"operationId","drone-"+action},{"sourceFrameId",screenshot()["frameId"]},{"waitAfterMs",0}};
                if(action=="engage") req["targetConfirmed"]=true;
                if(action=="recall"){
                    srv.FixtureCall("drone",q);
                    srv.SetFlyingBaseline();
                }
                var result=srv.FixtureCall("drone",req);
                Check((bool)result["releaseSucceeded"],action);
                Check((bool)result["inputCompleted"] && (bool)result["visualConfirmed"]==(action=="recall") &&
                    result.Str("visualStatus")==(action=="recall"?"confirmed":"no_baseline"),"action evidence "+action);
                Check(srv.FixtureCall("drone",req,true).Str("reason")=="operation_already_seen","replay "+action);
            }
            Check(d.keys=="+16+70-70-16+70-70+16+82-82-16","exact keyboard events");
        }
    }
}
}
