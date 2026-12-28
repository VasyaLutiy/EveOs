#if !CAPTURE_ONLY || !DSCAN || !AUTHORITY_TESTS
#error Simulator only
#endif
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    sealed partial class Server
    {
        // Same serialization as standalone Mouse over stdio. This test
        // executable contains no OS input backend.
        internal object SimulatedMouseCall(string tool,Map args,CallTrace trace=null)
        {
            lock(deviceGate)return TelemetryCall(tool,args,CancellationToken.None,trace);
        }
    }

    sealed class HudTests
    {
        static HudProfile p;
        static void Assert(bool ok,string what)
        {
            if(!ok)throw new Exception(what);
            Console.WriteLine("PASS "+what);
        }
        static void Paint(Graphics g,int x,int y,int armor)
        {
            PaintFixture(g,x,y,armor,p);
        }
        internal static void PaintFixture(Graphics g,int x,int y,int armor,HudProfile p)
        {
            g.Clear(Color.Black);
            foreach(int r in new[]{50,59,68}){
                using(var white=new Pen(Color.White,5))
                using(var red=new Pen(Color.Red,5)){
                    g.DrawArc(red,x-r,y-r,r*2,r*2,180,180);
                    g.DrawArc(white,x-r,y-r,r*2,r*2,180,r==59?armor*1.8f:180);
                }
            }
            foreach(var icon in new[]{p.Cloak,p.Mwd,p.Launcher})
                PaintIcon(g,icon,x+icon.X,y+icon.Y);
        }
        static void PaintIcon(Graphics g,HudProfile.Icon icon,int x,int y){PaintIcon(g,icon.Rgb,x,y);}
        static void PaintIcon(Graphics g,byte[] a,int x,int y)
        {
            int idx=0;
            for(int j=-12;j<=12;j+=3) for(int i=-12;i<=12;i+=3){
                using(var brush=new SolidBrush(Color.FromArgb(a[idx++],a[idx++],a[idx++])))
                    g.FillRectangle(brush,x+i-1,y+j-1,3,3);
            }
        }
        static void Pixels()
        {
            using(var b=new Bitmap(420,280)){
                using(var g=Graphics.FromImage(b)) Paint(g,177,173,50);
                var h=ShipHud.Read(b,p,177,173);
                Assert(h.Matched && h.Shield==100 && h.Hull==100 && h.Armor>=48 && h.Armor<=52 && h.Cap==null,
                    "half armor, unreadable cap "+Json.Encode(new {h.Shield,h.Hull,h.Armor,h.Cap,h.Reason}));
                using(var g=Graphics.FromImage(b)){
                    Paint(g,177,173,0);
                    using(var pen=new Pen(Color.LimeGreen,5))g.DrawEllipse(pen,177+p.Mwd.X-23,173+p.Mwd.Y-23,46,46);
                }
                h=ShipHud.Read(b,p,177,173);
                Assert(h.Armor==0 && h.Mwd=="active","red zero vs missing, green propulsion");
                using(var g=Graphics.FromImage(b)){
                    Paint(g,177,173,100);
                    using(var pen=new Pen(Color.Red,5))g.DrawArc(pen,177+p.Mwd.X-23,173+p.Mwd.Y-23,46,46,0,85);
                }
                Assert(ShipHud.Read(b,p,177,173).Mwd!="deactivating","local red arc is not MWD shutdown");
                using(var g=Graphics.FromImage(b))g.FillRectangle(Brushes.Black,177+p.Cloak.X-18,173+p.Cloak.Y-18,36,36);
                h=ShipHud.Read(b,p,177,173);
                Assert(!h.Matched && h.Cloak=="unknown" && h.Mwd=="unknown","occluded icon rejects profile");
                Assert(!ShipHud.Read(b,p,150,173).Visible,"moved HUD");
                using(var g=Graphics.FromImage(b))g.Clear(Color.Black);
                Assert(!ShipHud.Read(b,p,177,173).Shield.HasValue,"absent panel");
            }
        }
        static void ScaleCheck()
        {
            var box=Server.HudRegion(1920,1008,p);
            using(var source=new Bitmap(2400,1261,System.Drawing.Imaging.PixelFormat.Format32bppRgb)){
                using(var g=Graphics.FromImage(source))Paint(g,1201,1161,100);
                var clock=Stopwatch.StartNew();
                using(var full=EveWindow.ScaleClient(source,1920,1008)){
                    long ms=clock.ElapsedMilliseconds;
                    clock.Restart();
                    using(var part=EveWindow.ScaleRegion(source,1920,1008,box,false)){
                        double cost=clock.Elapsed.TotalMilliseconds;
                        int diff=0,max=0;
                        for(int j=0;j<part.Height;j++)for(int i=0;i<part.Width;i++){
                            var c=part.GetPixel(i,j);var f=full.GetPixel(i+box.X,j+box.Y);
                            if(c!=f)diff++;
                            max=Math.Max(max,Math.Max(Math.Abs(c.R-f.R),Math.Max(Math.Abs(c.B-f.B),Math.Abs(c.G-f.G))));
                        }
                        var a=ShipHud.Read(full,p,960,907,120);
                        var b=ShipHud.Read(part,p,960-box.X,907-box.Y,120);
                        // GDI+ interpolation rounds differently at a clipped edge.
                        Assert(max<=12 && diff<part.Width*part.Height/20 && a.Matched && b.Matched &&
                            a.CenterX==b.CenterX+box.X && a.CenterY==b.CenterY+box.Y &&
                            a.Shield==b.Shield && a.Hull==b.Hull && a.Armor==b.Armor &&
                            a.Mwd==b.Mwd && a.Cloak==b.Cloak,"HUD vs full scale differences="+diff+", max="+max+", fit="+a.Matched+"/"+b.Matched+", full="+ms+" ms, region="+cost.ToString("F2")+" ms");
                    }
                }
            }
        }
        static ShipHud H(string state,int cap=100,int armor=100)
        {
            return new ShipHud{Visible=true,Matched=true,Cloak=state,Mwd="inactive",Cap=cap,Armor=armor,Reason=null};
        }
        static void Events()
        {
            var log=new ShipEvents();log.Expect(true,false);
            for(int i=0;i<=20;i++)log.Add(H(i<4 || i>=15?"active":"inactive"),200*i,p);
            var result=log.Snapshot(p,4000,null,false);
            var events=result.Items("events",32);
            Assert(events.Length==2 && events[0].AsMap().Str("event")=="CLOAK_LOST" &&
                events[1].AsMap().Str("event")=="CLOAK_ON" && result.Str("cloak")=="active","4 s silent reader, loss then recovery");
            log.Delivered();
            log.Add(H("unknown"),4200,p);log.Add(H("inactive"),4400,p);log.Add(H("inactive"),4600,p);
            Assert(!log.Snapshot(p,4600,null,false).ContainsKey("events"),"no duplicate or inferred loss across occlusion");
            log.Add(H("active"),4800,p);log.Add(H("active"),5000,p);log.Delivered();
            log.Add(H("inactive"),7000,p);log.Add(H("inactive"),7200,p);
            log.Add(H("inactive"),7600,p);
            var gap=log.Snapshot(p,7600,null,true);
            var item=gap.Items("events",32).Single().AsMap();
            Assert(item.Str("event")=="CLOAK_OFF" && (long)item["gapMs"]==2000 && !((bool)item["alert"]),
                "observed change across a gap without inferred cloak loss");
            log=new ShipEvents();
            for(int i=0;i<8;i++)log.Add(H("inactive",i%2==0 || i<2?20:30,65),7400+i*100,p);
            Assert(log.Snapshot(p,8200,null,false).Items("alerts",4).Length==2,"cap and armor thresholds, hysteresis");
            Assert(log.Snapshot(p,9600,null,false).Get("armorPct")==null,"stale data cleared");
            log.Delivered();log.Expect(false,true);
            for(int i=0;i<80;i++){var h=H(i%4<2?"active":"inactive");h.Mwd="active";log.Add(h,9800+i*650,p);}
            var bounded=log.Snapshot(p,61800,null,true);
            Assert(bounded.Items("history",32).Length==32 && bounded.ContainsKey("droppedEvents") &&
                ((object[])bounded["alerts"]).Length==0,"bounded backlog, dropped count, neutral cloak transitions");
            log=new ShipEvents();log.Expect(true,true);
            for(int i=0;i<10;i++){
                var h=H(i==3 || i==4?"inactive":"active");h.Mwd="active";log.Add(h,i*100,p);
            }
            var alerts=log.Snapshot(p,1000,null,false).Items("alerts",4);
            Assert(alerts.Length==1 && (string)alerts[0]=="PROPULSION_STILL_ACTIVE","short dimming rejected, propulsion warning");
            log=new ShipEvents();
            for(int i=0;i<14;i++){
                var h=H("inactive");
                h.Mwd=i<2?"inactive":i==3?"unknown":i<6?"active":i<9?"deactivating":"inactive";
                log.Add(h,i*200+(i<2?0:1200),p);
            }
            var transitions=log.Snapshot(p,3800,null,false).Items("events",5);
            log.Delivered();
            var status=log.Snapshot(p,3900,null,true);
            Assert(String.Join(",",transitions.Select(t=>t.AsMap().Str("event")))=="MWD_ON,MWD_DEACTIVATING,MWD_OFF" &&
                status.Items("history",5).Length==3 && !status.ContainsKey("events"),"MWD gap, dim glow, red ring, end and persistent history");
            log=new ShipEvents();
            for(int i=0;i<9;i++){
                var h=H("inactive");h.Mwd=i<4?"active":i<6?"deactivating":"inactive";
                if(i==2)log.Expect(false,true);
                log.Add(h,i*200,p);
            }
            var stale=log.Snapshot(p,3000,null,true);
            Assert(stale.Str("mwd")=="unknown" && stale.Items("history",4).Length==2 &&
                stale.Items("alerts",2).Length==1,"watch preserves baseline and stale shutdown stays unknown");
        }

        static Server service;
        static Map Call(string name,Map args,bool error=false,int blocks=1)
        {
            var result=Json.Parse(Json.Encode(service.PilotCall(name,args,()=>true))).AsMap();
            var parts=result.Items("content",12);
            var meta=Json.Parse((string)parts[0].AsMap()["text"]).AsMap();
            if(!Equals(result["isError"],error) || parts.Length!=blocks)
                throw new Exception(name+" "+Json.Encode(meta));
            return meta;
        }
        const string HugeDir="arcs/architecture-2/a2-08/ar-00/huge-hud/";
        static Bitmap HugeFrame(string file){
            var frame=new Bitmap(1920,1008);
            using(var ship=new Bitmap(file))
            using(var g=Graphics.FromImage(frame))g.DrawImage(ship,620,602,640,406);
            return frame;
        }
        static bool IsPassive(ShipHud h){
            return h.Huge!=null && h.Reason==ShipHud.HugeReason && !h.Visible && !h.Matched &&
                h.Shield==null && h.Armor==null && h.Hull==null && h.Cap==null &&
                h.Mwd=="unknown" && h.Cloak=="unknown" && h.Propulsion==null;
        }
        // The keys of the middle row in the operator's binding file.
        static readonly string[] MiddleKeys={"Alt+F1","Alt+F2","Alt+F3","Alt+F4",null,null,null,null};
        // The binding file with its two oldest modules only.
        static string PlainFit(){
            var file=Json.Parse(File.ReadAllText(KeyboardProfile.PathName())).AsMap();
            file["modules"]=file.Items("modules",12).Where(m=>m.AsMap().ContainsKey("offsetX")).ToArray();
            return Json.Encode(file);
        }
        // Exercise the serialized contract, including the shape visible to MCP clients.
        static Map[] MiddleRows(object report){
            var rows=Json.Parse(Json.Encode(report)).AsMap().Items("middleSlots",8).Select(v=>v.AsMap()).ToArray();
            if(!rows.Select(r=>r.Str("slot")).SequenceEqual(Enumerable.Range(1,8).Select(n=>"middle-"+n)) ||
                rows.Where((r,i)=>!Equals(r.Get("systemRestriction"),i==3 && !Equals(r.Get("key"),"Alt+F4")?"Alt+F4":null)).Any())
                throw new Exception("Expected eight ordered middle slots and one system restriction");
            return rows;
        }
        static void MiddleRejected(Map frame,string key,string reason,string module=null){
            var args=new Map{{"sessionId",frame["sessionId"]},{"sourceFrameId",frame["frameId"]},
                {"operationId","private-operation-"+frame["frameId"]},{"key",key}};
            if(module!=null){
                args["module"]=module;args["desired"]="active";args["uiReady"]=true;
            }
            var trace=new CallTrace(null,1,Stopwatch.GetTimestamp());
            var start=trace.Start("press_key",args);
            var reply=Json.Parse(Json.Encode(service.SimulatedMouseCall("press_key",args,trace))).AsMap();
            var result=Json.Parse((string)reply.Items("content",1)[0].AsMap()["text"]).AsMap();
            Assert(Equals(reply["isError"],true) && result.Str("reason")==reason && Equals(result["inputEvents"],0) &&
                trace.Status=="rejected" && trace.Reason==reason &&
                !Json.Encode(new[]{start,trace.Fields}).Contains("private-operation-"),
                key+" rejected before input, bounded trace reason "+reason);
        }
        static void MiddleMission(string mission){
            // Same profile resolver and serialized objects as --check-profile.
            var keys=PilotChannel.ProfileKeys(PilotProfile.Load(mission));
            var profile=Json.Parse(Json.Encode(keys.PilotInfo)).AsMap();
            var config=keys.Keyboard.Describe();
            var rows=MiddleRows(config);
            bool enabled=mission=="standard";
            int effects=0;
            var demo=new Demo{Width=1920,Height=1008,TestDpi=120};
            demo.AfterEffect=(kind,code)=>effects++;
            demo.TestDraw=(g,n)=>PaintHuge(g,"idle","idle");
            service=new Server("mouse",new Session("mouse",demo,true,keys,true));
            var info=Call("get_window",new Map());
            var schema=Json.Parse(Json.Encode(Tools.List("mouse","fast",keys))).AsMap().Items("tools",64)
                .Select(t=>t.AsMap()).Single(t=>t.Str("name")=="press_key")["inputSchema"].AsMap()["properties"].AsMap();
            var advertised=schema["key"].AsMap().Items("enum",64).Cast<string>().ToArray();
            Assert(profile.Str("mission")==mission && Json.Encode(info["pilotProfile"])==Json.Encode(profile) &&
                Json.Encode(info["keyboard"])==Json.Encode(config) && info.Items("allowedKeys",64).SequenceEqual(keys.Names) &&
                advertised.SequenceEqual(keys.Names) && advertised.Contains("Alt+F1")==enabled && advertised.Contains("F2")==enabled &&
                MiddleKeys.Where(k=>k!=null).All(k=>advertised.Contains(k)==enabled) &&
                advertised.Contains("Alt+F4")==(enabled && MiddleKeys.Contains("Alt+F4")) && schema.ContainsKey("module")==enabled &&
                (!enabled || schema["module"].AsMap().Items("enum",12).SequenceEqual(keys.Keyboard.Modules)),
                mission+" profile, get_window and tools/list agree on effective keys and modules");
            Assert(rows.All(r=>Equals(r["missionAllowed"],enabled) && r.Str("visibility")=="unknown" &&
                r.Str("presence")=="unknown" && r.Str("status")=="blocked") &&
                rows.Where((r,i)=>!enabled || MiddleKeys[i]==null).All(r=>r.Get("key")==null && r.Get("source")==null && r.Get("module")==null),
                mission+" inventory needs a frame and never assigns by index");
            if(enabled){
                // Two ships, one key: which module it is, only a frame tells.
                Assert(rows[0].Get("module")==null && rows[0].Items("oneOf",4).SequenceEqual(new object[]{"mwd","afterburner"}) &&
                    rows[1].Str("module")=="scrambler" && rows[1].Get("oneOf")==null && rows[0].Str("key")=="Alt+F1" && rows[0].Str("source")=="operator" &&
                    rows[0].Str("reason")=="frame_required" && rows.Select(r=>r.Get("key") as string).SequenceEqual(MiddleKeys) &&
                    rows.Where((r,i)=>MiddleKeys[i]==null).All(r=>r.Str("binding")=="unmapped") &&
                    rows[3].Str("reason")==(MiddleKeys[3]==null?"system_shortcut":"frame_required") &&
                    profile.Items("unboundSlots",24).Cast<string>().Where(s=>s.StartsWith("middle-"))
                        .SequenceEqual(rows.Where((r,i)=>MiddleKeys[i]==null).Select(r=>r.Str("slot"))),
                    "the middle row has the operator's bindings and no others");
            }else Assert(rows.All(r=>r.Str("reason")=="mission_denied") && rows[0].Str("binding")=="restricted",
                mission+" excludes all middle-slot commands");

            Func<Map> capture=()=>Call("screenshot",new Map(),false,2);
            var frame=capture();
            var live=MiddleRows(frame["keyboardFit"]);
            Assert(live[0].Str("presence")=="present" && live[0].Str("observedModule")=="mwd" &&
                live[0].Str("state")=="inactive" && live[0].Str("status")== (enabled?"recheck":"blocked") &&
                live.Take(4).All(r=>r.Str("visibility")=="visible") &&
                live.Skip(4).All(r=>r.Str("visibility")=="unsupported" && r.Str("presence")=="unknown") &&
                live.Skip(1).Select((r,i)=>r.Str("status")=="blocked" && Equals(r.Get("key"),enabled?MiddleKeys[i+1]:null)).All(ok=>ok),
                mission+" observes Huge independently of mission authority");
            if(enabled){
                Assert(live[0].Get("reason")==null && live[1].Str("reason")=="icon_unknown" &&
                    live[3].Str("reason")==(MiddleKeys[3]==null?"system_shortcut":"icon_unknown") && live.Skip(4).All(r=>r.Str("reason")=="unsupported_geometry"),
                    "unread and unsupported are distinct");
                MiddleRejected(frame,"Alt+F5","unsupported_key");
                if(MiddleKeys[3]==null)MiddleRejected(capture(),"Alt+F4","unsupported_key");
                MiddleRejected(capture(),"F2","verify_module_binding","cloak");
                var old=capture();
                demo.TestDraw=(g,n)=>PaintHuge(g,"active","idle",1062);
                var changed=capture();
                MiddleRejected(old,"Alt+F1","stale_frame","mwd");
                var moved=MiddleRows(changed["keyboardFit"]);
                Assert(moved[0].Get("observedModule")==null && moved[0].Str("reason")=="icon_unknown" &&
                    moved[1].Str("observedModule")=="mwd" && moved[1].Str("state")=="active" &&
                    moved[1].Str("key")=="Alt+F2" && moved[1].Str("binding")=="conflict" &&
                    moved.All(r=>r.Str("status")=="blocked"),"new frame moves the MWD observation without moving Alt+F1");
                MiddleRejected(changed,"Alt+F1","module_slot_unbound","mwd");
                demo.TestDraw=(g,n)=>g.Clear(Color.Black);
                var lost=MiddleRows(capture()["keyboardFit"]);
                Assert(lost.All(r=>r.Get("observedModule")==null && r.Str("presence")=="unknown" && r.Str("status")=="blocked") &&
                    lost[0].Str("reason")=="hud_unrecognized","a missing HUD clears observations");
            }else{
                Assert(live.All(r=>r.Str("reason")=="mission_denied" && r.Get("key")==null),mission+" cannot acquire keys from pixels");
                MiddleRejected(frame,"Alt+F1","module_slot_unbound","mwd");
            }
            Assert(effects==0,mission+" inventory and refusals produced no input");
            service.Retire();
        }
        static void MiddleSlots(){
            foreach(var mission in new[]{"standard","motion","navigation","shadow-03"})MiddleMission(mission);
            string yaml=File.ReadAllText(PilotProfile.PathName());
            string fit=PlainFit();
            Func<string,KeyBindings> load=data=>PilotChannel.ProfileKeys(new PilotProfile(yaml,f=>data));
            var original=load(fit);
            var verified=fit.Replace("middle-1","middle-4").Replace("Alt+F1","Ctrl+F6");
            var remap=load(verified);
            var fourth=MiddleRows(remap.Keyboard.Fit(HugeMwdFrame("idle",1170)))[3];
            Assert(fourth.Str("status")=="recheck" && fourth.Str("key")=="Ctrl+F6" &&
                !remap.Names.Contains("Alt+F1") && !remap.Names.Contains("Alt+F4") && original.Names.Contains("Alt+F1") &&
                !original.Names.Contains("Ctrl+F6"),"independent remap on middle-4 in a new fit");
            var candidate=load(fit.Replace("operator","candidate"));
            var first=MiddleRows(candidate.Keyboard.Fit(HugeMwdFrame("idle")))[0];
            Assert(first.Str("status")=="verify_binding" && first.Str("reason")=="binding_unconfirmed",
                "candidate requires confirmation even on an identified icon");
            var empty=load(fit.Insert(fit.IndexOf('{')+1,"\"emptySlots\":[\"middle-3\"],"));
            var blank=MiddleRows(empty.Keyboard.Fit(HugeMwdFrame("idle")))[2];
            Assert(blank.Str("presence")=="empty" && blank.Str("reason")=="no_module" &&
                MiddleRows(empty.Keyboard.Describe())[2].Str("presence")=="unknown","explicit empty slot needs visible geometry");
            var occupied=MiddleRows(empty.Keyboard.Fit(HugeMwdFrame("idle",1116)))[2];
            Assert(occupied.Str("reason")=="binding_conflict" && occupied.Str("presence")=="present",
                "a positive identification conflicts with an empty declaration");
            string fourKey=verified.Replace("Ctrl+F6","Alt+F4");
            Assert(load(fourKey).Resolve("Alt+F4").SequenceEqual(new[]{18,115}),"Alt+F4 only by the operator's binding on middle-4");
            foreach(string invalid in new[]{verified.Replace("operator","candidate"),fit.Replace("Alt+F1","Alt+F4"),
                fourKey.Replace("middle-4","middle-2"),fourKey.Replace("middle-4","lower-1"),fourKey.Replace("operator","client"),fourKey.Replace("operator","candidate"),
                fit.Insert(fit.IndexOf('{')+1,"\"emptySlots\":[\"middle-1\"],"),fit.Replace("upper-2","middle-1")}){
                bool rejected=false;
                try{load(invalid);}catch(ArgumentException){rejected=true;}
                Assert(rejected,"unsafe or conflicting fit rejected");
            }
            using(var frame=new Bitmap(1920,1008)){
                using(var g=Graphics.FromImage(frame))PaintHuge(g,"idle","idle");
                var box=Rectangle.FromLTRB(710,645,1054,987);
                using(var part=frame.Clone(box,frame.PixelFormat)){
                    var crop=ShipHud.ReadArea(part,p,960-box.X,907-box.Y,120,box,frame.Size);
                    var rows=MiddleRows(empty.Keyboard.Fit(crop));
                    Assert(rows[0].Str("visibility")=="visible" && rows[0].Str("presence")=="present" &&
                        rows[0].Str("status")=="blocked" && rows[1].Str("visibility")=="partial" &&
                        rows[2].Str("visibility")=="unseen" && rows[2].Str("presence")=="unknown",
                        "clipped bank reports independent coverage without filling gaps");
                }
                using(var g=Graphics.FromImage(frame)){
                    PaintHuge(g,"absent","absent");
                    PaintIcon(g,p.Cloak,1008,889);
                }
                var conflict=MiddleRows(original.Keyboard.Fit(ShipHud.Read(frame,p,960,907,120)))[0];
                Assert(conflict.Str("observedModule")=="cloak" && conflict.Str("reason")=="binding_conflict" &&
                    conflict.Str("status")=="blocked","wrong module at a bound slot cannot inherit the command");
            }
            var demo=new Demo{Width=1920,Height=1008,TestDpi=120,TestDraw=(g,n)=>PaintHuge(g,"idle","idle")};
            service=new Server("mouse",new Session("mouse",demo,true,original,true){ShowPressKeys=false});
            var info=Call("get_window",new Map());
            var hidden=MiddleRows(Call("screenshot",new Map(),false,2)["keyboardFit"]);
            Assert(Equals(info["pressEnabled"],false) && ((object[])info["allowedKeys"]).Length==0 &&
                ((object[])info["keyboard"].AsMap()["modules"]).Length==0 && hidden.All(row=>row.Str("reason")=="mission_denied") &&
                hidden[0].Str("observedModule")=="mwd","observe-only role hides press keys while preserving observations");
            service.Retire();
        }
        // No flight images required. Slot evidence never authorizes a module.
        static void HugeSlots(){
            using(var frame=new Bitmap(1920,1008)){
                Func<ShipHud> read=()=>ShipHud.Read(frame,p,960,907,120);
                using(var g=Graphics.FromImage(frame)){
                    g.Clear(Color.Black);
                    using(var pen=new Pen(Color.White,5))g.DrawEllipse(pen,845-73,889-73,146,146);
                    PaintIcon(g,p.Mwd,1008,889);
                    PaintIcon(g,p.Cloak,1035,836);
                }
                var h=read();
                Assert(IsPassive(h) && h.Huge.CompleteBank && h.Huge.MwdSlot.Name=="middle-1" && h.Huge.CloakSlot.Name=="upper-2" &&
                    h.Huge.MwdSlot.Center==new Point(1008,889) && h.Huge.CloakSlot.Center==new Point(1035,836),
                    "Huge two independent icons without module authority");
                var conflict=HugeHud.TryRead(frame,new Rectangle(Point.Empty,frame.Size),120,
                    new ModuleIcon("mwd",p.Mwd.Rgb),new ModuleIcon("cloak",p.Mwd.Rgb));
                Assert(conflict.MwdSlot.Reason=="conflicting_icons" && conflict.CloakSlot.Reason=="conflicting_icons",
                    "Huge one slot cannot identify two modules");
                var box=Server.HudRegion(1920,1008,p,120);
                using(var part=frame.Clone(box,frame.PixelFormat)){
                    var crop=ShipHud.ReadArea(part,p,960-box.X,907-box.Y,120,box,frame.Size);
                    Assert(IsPassive(crop) && Json.Encode(h.Huge.Report())==Json.Encode(crop.Huge.Report()),
                        "Huge slot positions in client pixels on both capture paths");
                }
                using(var part=frame.Clone(HugeHud.Region,frame.PixelFormat)){
                    var gauges=HugeHud.TryRead(part,HugeHud.Region,120,p.Icons);
                    Assert(gauges!=null && gauges.MwdSlot.Reason=="bank_incomplete" && !gauges.CloakSlot.Center.HasValue,
                        "Huge missing bank preserves gauges without slot evidence");
                }
                var clipped=Rectangle.FromLTRB(710,645,1038,987);
                using(var part=frame.Clone(clipped,frame.PixelFormat)){
                    var crop=ShipHud.ReadArea(part,p,960-clipped.X,907-clipped.Y,120,clipped,frame.Size);
                    Assert(IsPassive(crop) && !crop.Huge.CompleteBank && crop.Huge.MwdSlot.Name=="middle-1" &&
                        crop.Huge.CloakSlot.Reason=="bank_incomplete","Huge cropped bank keeps only complete icons");
                }
                using(var g=Graphics.FromImage(frame)){
                    PaintIcon(g,p.Cloak,1008,889);
                    PaintIcon(g,p.Mwd,1035,836);
                }
                h=read();
                Assert(IsPassive(h) && h.Huge.MwdSlot.Name=="upper-2" && h.Huge.CloakSlot.Name=="middle-1",
                    "Huge swapped icons follow the pixels");
                using(var g=Graphics.FromImage(frame))PaintIcon(g,p.Mwd,1116,889);
                h=read();
                Assert(IsPassive(h) && h.Huge.MwdSlot.Reason=="ambiguous_icon" && !h.Huge.MwdSlot.Center.HasValue &&
                    h.Huge.CloakSlot.Name=="middle-1","Huge duplicate affects one module only");
                using(var g=Graphics.FromImage(frame)){
                    g.FillRectangle(Brushes.Black,1100,873,32,32);
                    g.FillRectangle(Brushes.Gray,1028,829,15,15);
                }
                h=read();
                Assert(IsPassive(h) && h.Huge.MwdSlot.Reason=="icon_unverified" && h.Huge.CloakSlot.Name=="middle-1",
                    "Huge tooltip interrupts one icon");
                using(var g=Graphics.FromImage(frame)){
                    PaintIcon(g,p.Launcher,1035,836);
                    g.FillRectangle(Brushes.Black,990,871,36,36);
                }
                h=read();
                Assert(IsPassive(h) && !h.Huge.MwdSlot.Center.HasValue && !h.Huge.CloakSlot.Center.HasValue,
                    "Huge unrelated icon and empty slot are unknown");
                using(var g=Graphics.FromImage(frame)){
                    g.TranslateTransform(1008,889);
                    g.RotateTransform(180);
                    PaintIcon(g,p.Mwd,0,0);
                }
                h=read();
                Assert(IsPassive(h) && h.Huge.MwdSlot.Reason=="icon_unverified",
                    "Huge matching colours without the icon pattern are insufficient");
                using(var g=Graphics.FromImage(frame)){
                    PaintIcon(g,p.Cloak,1035,836);
                    g.FillRectangle(Brushes.Black,1021,822,28,14);
                    PaintIcon(g,p.Mwd,1008,889);
                }
                h=read();
                Assert(IsPassive(h) && h.Huge.MwdSlot.Name=="middle-1" && h.Huge.CloakSlot.Reason=="icon_unverified",
                    "Huge partial cloak does not hide MWD");
            }
        }
        static void PaintModule(Graphics g,HudProfile.Icon icon,int x,int y,string phase){PaintModule(g,icon.Rgb,x,y,phase);}
        static void PaintModule(Graphics g,byte[] icon,int x,int y,string phase)
        {
            if(phase=="active" || phase=="pulse" || phase=="steady"){
                g.FillEllipse(phase=="steady"?Brushes.Gray:Brushes.SteelBlue,x-20,y-20,41,41);
                if(phase!="steady")using(var pen=new Pen(Color.White,3))g.DrawArc(pen,x-23,y-23,46,46,0,150);
                g.FillRectangle(Brushes.Cyan,x-3,y-24,6,4);
            }
            if(phase!="absent" && phase!="pulse")PaintIcon(g,icon,x,y);
            if(phase=="hover")g.FillRectangle(Brushes.Cyan,x-24,y-3,4,6);
            if(phase=="red")g.FillRectangle(Brushes.Red,x-3,y-19,6,6);
            if(phase=="timer"){
                g.FillEllipse(Brushes.Red,x-20,y-20,41,41);
                g.FillRectangle(Brushes.Black,x-9,y-11,19,23);
                g.FillRectangle(Brushes.White,x-1,y-7,2,14);
            }
        }
        static void PaintHuge(Graphics g,string mwd,string cloak,int mx=1008,int cx=1035)
        {
            g.Clear(Color.Black);
            using(var pen=new Pen(Color.White,5))g.DrawEllipse(pen,845-73,889-73,146,146);
            PaintModule(g,p.Mwd,mx,889,mwd);
            PaintModule(g,p.Cloak,cx,836,cloak);
        }
        static ShipHud HugeMwdFrame(string phase,int x=1008,string cloak="absent",int cx=1035)
        {
            using(var frame=new Bitmap(1920,1008)){
                using(var g=Graphics.FromImage(frame))PaintHuge(g,phase,cloak,x,cx);
                return ShipHud.Read(frame,p,960,907,120);
            }
        }
        static void HugeMwd(){
            var events=new ShipEvents();
            Action<string,long> next=(phase,at)=>events.Add(HugeMwdFrame(phase),at,p);
            var idle=HugeMwdFrame("idle");
            events.Add(idle,0,p);events.Add(idle,100,p);
            Assert(IsPassive(idle) && events.MwdReading=="unknown" && events.Samples==1,
                "Huge MWD single sample and repeated frame stay unknown");
            next("idle",200);
            Assert(events.MwdReading=="inactive" && events.Snapshot(p,1001,null,false).Str("mwd")=="unknown",
                "Huge MWD confirmed idle expires");
            next("hover",400);next("hover",600);
            Assert(events.MwdReading=="unknown" && events.Changes().Length==0,"Huge MWD hover cannot start a cycle");
            next("pulse",800);next("pulse",1000);
            Assert(events.MwdReading=="unknown","Huge MWD no activation from an obscured icon");
            next("active",1200);next("active",1400);
            Assert(events.MwdReading=="active" && events.Changes().Single().Str("event")=="MWD_ON",
                "Huge MWD active from two fresh icons");
            next("pulse",1600);next("active",1800);
            Assert(events.MwdReading=="active" && events.Changes().Length==0,"Huge MWD glow phase without duplicate");
            next("red",2000);next("active",2200);
            Assert(events.MwdReading=="active" && events.Changes().Length==0,"Huge MWD red mark is not a timer");
            next("timer",2400);next("timer",2600);
            Assert(events.MwdReading=="deactivating" && events.Changes().Single().Str("event")=="MWD_DEACTIVATING",
                "Huge MWD countdown at last active slot");
            next("idle",2800);next("idle",3000);next("idle",3200);
            Assert(events.MwdReading=="unknown" && events.Changes().Length==0,"Huge MWD waits for stable shutdown");
            next("idle",3400);
            var history=(Map[])events.Snapshot(p,3400,null,true)["history"];
            Assert(events.MwdReading=="inactive" && history.Select(e=>e.Str("event")).SequenceEqual(
                new[]{"MWD_ON","MWD_DEACTIVATING","MWD_OFF"}),"Huge MWD one event per transition");
            next("active",3600);next("active",3800);
            next("absent",4000);next("timer",4200);next("timer",4400);
            Assert(events.MwdReading=="unknown" && events.Changes().Length==0,"Huge MWD lost slot cannot inherit countdown");
            next("active",4600);next("active",4800);
            events.Add(HugeMwdFrame("idle",1062),5000,p);
            Assert(events.MwdReading=="unknown" && events.Changes().Length==0,"Huge MWD relocation requires a fresh baseline");
            next("active",5200);next("active",5400);
            next("timer",6400);next("timer",6600);
            Assert(events.MwdReading=="unknown" && events.Gaps==1 && events.Changes().Length==0,
                "Huge MWD cannot bridge a stale gap");
        }
        static void HugeCloak(){
            foreach(bool expected in new[]{false,true}){
                var events=new ShipEvents();
                Action<string,long> add=(phase,t)=>events.Add(HugeMwdFrame("idle",1008,phase),t,p);
                add("pulse",0);add("pulse",200);
                Assert(events.CloakReading=="unknown","Huge glow without cloak cannot establish state");
                add("idle",400);add("idle",600);
                Assert(events.CloakReading=="inactive","Huge cloak idle baseline");
                var first=HugeMwdFrame("idle",1008,"steady");
                events.Add(first,800,p);events.Add(first,900,p);
                Assert(events.CloakReading=="unknown","Huge repeated frame cannot confirm cloak");
                add("steady",1000);
                Assert(events.CloakReading=="active" && events.Changes().Single().Str("event")=="CLOAK_ON",
                    "Huge steady cloak on");
                events.Expect(expected,false);
                add("pulse",1200);add("active",1400);
                Assert(events.Snapshot(p,1400,null,false).Str("cloak")=="active" &&
                    events.Snapshot(p,2201,null,false).Str("cloak")=="unknown","Huge cloak expires");
                add("idle",1600);add("timer",1800);
                Assert(events.CloakReading=="unknown","Huge cloak off confirmation pending");
                add("timer",2200);
                var change=events.Changes().Single();
                Assert(events.CloakReading=="inactive" && change.Str("event")==(expected?"CLOAK_LOST":"CLOAK_OFF") &&
                    Equals(change["alert"],expected),"Huge cloak correct transition expectCloak="+expected);
                add("timer",2400);add("idle",2600);
                Assert(events.Changes().Length==0 && events.Snapshot(p,2600,null,true).Items("history",8).Length==2,
                    "Huge cloak no repeated loss");
            }
            foreach(var gap in new[]{"absent","hover","stale","moved","hud"}){
                var events=new ShipEvents();
                events.Expect(true,false);
                Action<string,long> add=(phase,t)=>events.Add(HugeMwdFrame("idle",1008,phase),t,p);
                add("active",0);add("active",200);
                if(gap=="hud")events.Add(new ShipHud(),400,p);
                else if(gap=="moved")events.Add(HugeMwdFrame("idle",1008,"idle",1089),400,p);
                else if(gap!="stale")add(gap,400);
                add("idle",1100);
                Assert(events.CloakReading=="unknown","Huge cloak track interrupted "+gap);
                add("idle",1300);
                var data=events.Snapshot(p,1300,null,true);
                Assert(data.Str("cloak")=="inactive" && (int)data["cloakGaps"]>0 && ((Map[])data["history"]).Length==0,
                    "Huge cloak new baseline without false loss "+gap);
            }
        }
        static void HugeTakeover(string name,int primary,int count)
        {
            using(var owner=new InputAuthority(5000,()=>0)){
                var panel=new Demo{Width=1920,Height=1008,TestDpi=120};
                panel.TestDraw=(g,n)=>PaintHuge(g,"active","active");
                var channel=owner.Grant("demo",1,"modules","test",panel);
                Func<string,Map,Map> call=(tool,args)=>{
                    var data=Json.Parse(Json.Encode(channel.Call(tool,args))).AsMap();
                    return Json.Parse((string)data.Items("content",2)[0].AsMap()["text"]).AsMap();
                };
                var frame=call("screenshot",new Map());
                var order=new Map{{"sessionId",channel.SessionId},{"sourceFrameId",frame["frameId"]},
                    {"operationId","takeover"},{"module",name},{"desired","inactive"},{"uiReady",true}};
                if(name=="cloak")order["bindingVerified"]=true;
                var manual=new Thread(owner.TakeOver);
                panel.AfterEffect=(kind,code)=>{
                    if(kind!="key.down" || code!=primary)return;
                    manual.Start();
                    SpinWait.SpinUntil(()=>owner.Mode==ControlMode.Revoking,1000);
                };
                var reply=call("press_key",order);
                Assert(reply.Str("status")=="unconfirmed" && manual.Join(2000) && owner.Mode==ControlMode.Manual &&
                    owner.Interrupted && !panel.Held(primary) && !panel.Held(18) && Equals(reply["keyEvents"],count),
                    name+" takeover during key hold releases exactly once");
                Assert(call("press_key",order).Str("reason")=="order_revoked",name+" retired authority cannot send");
            }
        }
        static void MwdSequence()
        {
            var active=HugeMwdFrame("active");
            var idle=HugeMwdFrame("idle");
            var check=new ModuleConfirmation(idle.Huge,"mwd","middle-1","inactive","active");
            check.Begin(0,false,false);
            Assert(check.Observe(idle,1,null)=="unknown","source frame is not a new sample");
            check=new ModuleConfirmation(idle.Huge,"mwd","middle-1","inactive","active");
            check.Begin(0,false,false);
            Assert(check.Observe(HugeMwdFrame("idle"),40,null)==null &&
                check.Observe(active,110,null)=="unknown","preflight rejects a changed state");
            check=new ModuleConfirmation(idle.Huge,"mwd","middle-1","inactive","active");
            check.Begin(0,false,false);
            Assert(check.Observe(HugeMwdFrame("idle"),10,null)==null &&
                check.Observe(HugeMwdFrame("idle"),811,null)=="unknown","stale series cannot authorize a gesture");
            check=new ModuleConfirmation(idle.Huge,"mwd","middle-1","inactive","active");
            check.Begin(0,false,false);
            check.Begin(0,true,false);
            Assert(check.Observe(active,100,null)==null && check.Observe(HugeMwdFrame("pulse"),200,null)==null &&
                check.Observe(active,300,null)=="unknown","nonconsecutive repeated sample cannot confirm");
            check=new ModuleConfirmation(idle.Huge,"mwd","middle-1","inactive","active");
            check.Begin(0,false,true);
            check.Begin(0,true,true);
            Assert(check.Observe(active,100,"active")==null &&
                check.Observe(HugeMwdFrame("active"),310,null)=="unknown","a disappearing monitor cannot turn into unmonitored confirmation");
            check=new ModuleConfirmation(idle.Huge,"mwd","middle-1","inactive","active");
            check.Begin(0,false,true);
            check.Begin(0,true,true);
            Assert(check.Observe(active,100,"active")==null && check.Observe(HugeMwdFrame("active"),330,"inactive")==null &&
                check.Observe(HugeMwdFrame("active",1062),430,"active")=="unknown","monitor alone cannot override mismatch or wrong slot");
            check=new ModuleConfirmation(idle.Huge,"mwd","middle-1","inactive","active");
            check.Begin(0,false,false);
            check.Begin(0,true,false);
            Assert(check.Observe(active,100,null)==null && check.Observe(HugeMwdFrame("active"),920,null)=="unknown",
                "late confirmation after a stale gap is discarded");
            check=new ModuleConfirmation(idle.Huge,"mwd","middle-1","inactive","active");
            check.Begin(0,false,false);
            check.Begin(0,true,false);
            Assert(check.Observe(HugeMwdFrame("active"),ModuleConfirmation.OnMs,null)=="unknown","deadline excludes late active");
            check=new ModuleConfirmation(active.Huge,"mwd","middle-1","active","inactive");
            check.Begin(0,false,false);
            check.Begin(0,true,false);
            for(int i=1;i<=20;i++)if(check.Observe(HugeMwdFrame("timer"),500*i,null)!=null)
                throw new Exception("unexpected result during deactivation");
            Assert(check.Observe(idle,10200,null)==null && check.Observe(HugeMwdFrame("idle"),10400,null)==null &&
                check.Observe(HugeMwdFrame("idle"),10600,null)==null && check.Observe(HugeMwdFrame("idle"),10800,null)=="inactive",
                "ten-second countdown needs a new stable idle series");
        }
        static void MwdFlight(bool monitor)
        {
            var demo=new Demo{Width=1920,Height=1008,TestDpi=120};
            var session=new Session("mouse",demo,true,PilotChannel.AstraKeys(),true);
            service=new Server("mouse",session);
            var keys=new System.Collections.Generic.List<string>();
            var sinceRelease=new Stopwatch();
            int presses=0,obscureBefore=0;
            int delay=monitor?1300:2800;
            demo.TestDraw=(g,n)=>{
                string phase="idle";
                if(presses==1)phase=sinceRelease.ElapsedMilliseconds<delay?"pulse":"active";
                if(presses==2)phase=sinceRelease.ElapsedMilliseconds<750?"timer":"idle";
                PaintHuge(g,phase,"idle");
            };
            demo.AfterEffect=(kind,code)=>{
                keys.Add(kind+code);
                if(kind=="key.up" && code==18){presses++;sinceRelease.Restart();}
            };
            Func<string,Map> request=goal=>{
                var frame=Call("screenshot",new Map(),false,2);
                return new Map{{"sessionId",session.Id},{"sourceFrameId",frame["frameId"]},
                    {"operationId","mwd-"+frame["frameId"]},{"module","mwd"},{"desired",goal},{"uiReady",true}};
            };
            var original=session.ModuleSample;
            session.ModuleSample=()=>{
                if(obscureBefore>0){obscureBefore--;return HugeMwdFrame("pulse");}
                return original();
            };
            const string sequence="key.down18,key.down112,key.up112,key.up18";
            try {
                var order=request("active");
                if(monitor)Call("ship_telemetry",new Map{{"action","start"},{"fps",10}});
                var prior=session.PublishModuleCheck;
                Map status=null;
                var trace=new CallTrace(null,1,Stopwatch.GetTimestamp());
                session.PublishModuleCheck=progress=>{
                    prior(progress);
                    if(presses!=1 || progress==null || status!=null)return;
                    var reader=new Thread(()=>{
                        var reply=Json.Parse(Json.Encode(service.PilotCall("ship_telemetry",
                            new Map{{"action","status"}},()=>true))).AsMap();
                        status=Json.Parse((string)reply.Items("content",1)[0].AsMap()["text"]).AsMap();
                    });
                    reader.Start();
                    if(!reader.Join(500))throw new Exception("status waited for the command");
                };
                trace.Start("press_key",order);
                var raw=Json.Parse(Json.Encode(service.SimulatedMouseCall("press_key",order,trace))).AsMap();
                var result=Json.Parse((string)raw.Items("content",1)[0].AsMap()["text"]).AsMap();
                var v=result["verification"].AsMap();
                Assert(result.Str("status")=="confirmed" && result.Str("current")=="active" &&
                    Equals(result["operationId"],order["operationId"]) && Equals(result["sourceFrameId"],order["sourceFrameId"]) &&
                    result.Str("sessionId")==session.Id && result.Str("slot")=="middle-1" && result.Str("desired")=="active" &&
                    Equals(v["monitoring"],monitor) && (int)v["elapsedMs"]>=delay && (int)v["gaps"]>0 &&
                    String.Join(",",keys)==sequence,"single delayed activation "+delay+" ms, confirmed at "+v["elapsedMs"]+" ms, monitor="+monitor);
                Assert(status!=null && Equals(status["inputEvents"],0) && status.Str("status")== (monitor?"running":"off") &&
                    Equals(status["moduleCheck"].AsMap()["operationId"],order["operationId"]) &&
                    (!monitor || Equals(status["shipTelemetry"].AsMap()["fresh"],true)),
                    "concurrent status is read only, monitor="+monitor);
                Assert(trace.Fields.Str("moduleConfirmResult")=="stable" && trace.Fields.Str("moduleConfirmLastGap")=="icon_obscured" &&
                    (int)trace.Fields["moduleConfirmGaps"]>0 && (long)trace.Fields["moduleConfirmMs"]>=delay &&
                    trace.Fields.Str("moduleCheckResult")=="stable","trace distinguishes verification phase, gaps and delay");
                Assert(Call("ship_telemetry",new Map{{"action","status"}}).Get("moduleCheck")==null,"progress retired with operation");
                Assert(Call("press_key",order,true).Str("reason")=="stale_frame" && presses==1,"consumed activation cannot replay");
                var satisfied=Call("press_key",request("active"));
                Assert(satisfied.Str("status")=="already_satisfied" && Equals(satisfied["keyEvents"],0) && presses==1,
                    "desired state already reached does not toggle");
                var off=request("inactive");
                obscureBefore=2;
                result=Call("press_key",off);
                v=result["verification"].AsMap();
                Assert(result.Str("status")=="confirmed" && result.Str("current")=="inactive" && result.Str("desired")=="inactive" &&
                    Equals(result["operationId"],off["operationId"]) && (int)v["gaps"]>0 && (int)v["elapsedMs"]>=1300 &&
                    presses==2 && String.Join(",",keys)==sequence+","+sequence,"separate shutdown after transient precheck gap and countdown, monitor="+monitor);
                if(monitor){
                    var summary=Call("ship_telemetry",new Map{{"action","stop"}})["shipTelemetry"].AsMap();
                    Assert(summary.Str("mwd")=="inactive" && (int)summary["samples"]>=12,"foreground checks keep HUD sampling");
                }
            }finally{service.Retire();}
        }
        static void MwdInterruption()
        {
            using(var owner=new InputAuthority(5000,()=>0)){
                var panel=new Demo{Width=1920,Height=1008,TestDpi=120};
                var manual=new Thread(owner.TakeOver);
                int sent=0;
                panel.AfterEffect=(kind,code)=>sent++;
                panel.TestDraw=(g,n)=>{
                    PaintHuge(g,sent==0?"idle":"pulse","idle");
                    if(sent==4 && !manual.IsAlive && owner.Mode==ControlMode.Pilot){
                        manual.Start();
                        SpinWait.SpinUntil(()=>owner.Mode==ControlMode.Revoking,1000);
                    }
                };
                var channel=owner.Grant("demo",1,"modules","test",panel);
                Func<string,Map,Map> call=(tool,args)=>{
                    var data=Json.Parse(Json.Encode(channel.Call(tool,args))).AsMap();
                    return Json.Parse((string)data.Items("content",2)[0].AsMap()["text"]).AsMap();
                };
                var frame=call("screenshot",new Map());
                var order=new Map{{"sessionId",channel.SessionId},{"sourceFrameId",frame["frameId"]},
                    {"operationId","takeover-after-release"},{"module","mwd"},{"desired","active"},{"uiReady",true}};
                var r=call("press_key",order);
                Assert(manual.Join(2000) && owner.Mode==ControlMode.Manual && sent==4 && !panel.Held(18) && !panel.Held(112) &&
                    r.Str("status")=="unconfirmed" && r["verification"].AsMap().Str("result")=="interrupted",
                    "manual takeover interrupts confirmation after release");
                Assert(call("ship_telemetry",new Map{{"action","status"}}).Str("reason")=="order_revoked" && sent==4,
                    "revoked session cannot retrieve late confirmation");
            }
        }
        static void MwdTimeout()
        {
            var panel=new Demo{Width=1920,Height=1008,TestDpi=120};
            var session=new Session("mouse",panel,true,PilotChannel.AstraKeys(),true);
            service=new Server("mouse",session);
            int sent=0;
            panel.AfterEffect=(kind,code)=>sent++;
            panel.TestDraw=(g,n)=>PaintHuge(g,sent==0?"idle":"absent","idle");
            var frame=Call("screenshot",new Map(),false,2);
            var order=new Map{{"sessionId",session.Id},{"sourceFrameId",frame["frameId"]},
                {"operationId","timeout-once"},{"module","mwd"},{"desired","active"},{"uiReady",true}};
            var trace=new CallTrace(null,1,Stopwatch.GetTimestamp());
            trace.Start("press_key",order);
            var raw=Json.Parse(Json.Encode(service.SimulatedMouseCall("press_key",order,trace))).AsMap();
            var r=Json.Parse((string)raw.Items("content",1)[0].AsMap()["text"]).AsMap();
            Assert(sent==4 && r.Str("status")=="unconfirmed" && r.Str("current")=="unknown" &&
                r["verification"].AsMap().Str("result")=="timeout" && trace.Fields.Str("moduleConfirmResult")=="timeout" &&
                trace.Fields.Str("moduleConfirmLastGap")=="icon_obscured","timeout recorded without a second gesture");
            service.Retire();
            panel.TestDraw=(g,n)=>PaintHuge(g,"active","idle");
            service=new Server("mouse",new Session("mouse",panel,true,PilotChannel.AstraKeys(),true));
            Call("screenshot",new Map(),false,2);
            Assert(Call("press_key",order,true).Str("reason")=="wrong_session" && sent==4 &&
                Call("ship_telemetry",new Map{{"action","status"}}).Get("moduleCheck")==null,
                "late active in another session cannot complete an expired request");
            service.Retire();
        }
        static void MwdConfirmationTests(){
            MwdSequence();
            MwdFlight(false);
            MwdFlight(true);
            MwdTimeout();
            MwdPrecheckTimeout();
            MwdInterruption();
        }
        static void MwdPrecheckTimeout()
        {
            var panel=new Demo{Width=1920,Height=1008,TestDpi=120};
            var session=new Session("mouse",panel,true,PilotChannel.AstraKeys(),true);
            service=new Server("mouse",session);
            int sent=0;
            panel.AfterEffect=(kind,code)=>sent++;
            panel.TestDraw=(g,n)=>PaintHuge(g,"active","idle");
            var frame=Call("screenshot",new Map(),false,2);
            var order=new Map{{"sessionId",session.Id},{"sourceFrameId",frame["frameId"]},
                {"operationId","private-timeout-order"},{"module","mwd"},{"desired","inactive"},{"uiReady",true}};
            panel.TestDraw=(g,n)=>PaintHuge(g,"pulse","idle");
            string folder=Path.Combine(Path.GetTempPath(),"eveos-mwd-"+Guid.NewGuid().ToString("N"));
            string file=Path.Combine(folder,ErrorLog.FileName);
            try{
                using(var log=new DebugLog(session,folder,errorsOnly:true)){
                    var trace=log.Begin("press_key",order,Stopwatch.GetTimestamp());
                    var raw=Json.Parse(Json.Encode(service.SimulatedMouseCall("press_key",order,trace))).AsMap();
                    var r=Json.Parse((string)raw.Items("content",1)[0].AsMap()["text"]).AsMap();
                    trace.Delivery="local";trace.Finish();
                    Assert(Equals(raw["isError"],true) && r.Str("status")=="rejected" && r.Str("reason")=="module_state_uncertain" &&
                        r["verification"].AsMap().Str("result")=="timeout" && sent==0,"no key when the original slot cannot be reverified");
                }
                string line=File.ReadAllLines(file).Single();
                var e=Json.Parse(line).AsMap();
                Assert(e.Str("moduleCheckResult")=="timeout" && e.Str("moduleCheckLastGap")=="icon_obscured" &&
                    e.Str("delivery")=="local" && (int)e["moduleCheckMs"]>=ModuleConfirmation.BeforeMs &&
                    Equals(e["inputAttempts"],0) && !line.Contains(session.Id) && !line.Contains("private-timeout-order"),
                    "error.log keeps phase, cause, timeout and delivery without request identifiers");
                panel.TestDraw=(g,n)=>PaintHuge(g,"active","idle");
                Assert(Call("press_key",order,true).Str("reason")=="stale_frame" && sent==0,"precheck timeout consumes the source");
            }finally{
                service.Retire();File.Delete(file);
                if(Directory.Exists(folder))Directory.Delete(folder);
            }
        }
        static void HugeCommands(){
            foreach(string name in new[]{"mwd","cloak"}){
                bool mwd=name=="mwd";
                string hotkey=mwd?"Alt+F1":"F2";
                int primary=mwd?112:113, count=mwd?4:2;
                string sequence=mwd?"key.down18,key.down112,key.up112,key.up18":"key.down113,key.up113";
                var demo=new Demo{Width=1920,Height=1008,TestDpi=120};
                var session=new Session("mouse",demo,true,PilotChannel.AstraKeys(),true);
                service=new Server("mouse",session);
                string phase="idle",other="idle",effect="toggle";
                bool relocated=false;
                var events=new System.Collections.Generic.List<string>();
                demo.TestDraw=(g,n)=>PaintHuge(g,mwd?phase:other,mwd?other:phase,
                    mwd && relocated?1062:1008,!mwd && relocated?1089:1035);
                demo.AfterEffect=(kind,code)=>{
                    events.Add(kind+code);
                    if(kind!="key.down" || code!=primary)return;
                    if(effect=="toggle")phase=phase=="idle"?"active":"idle";
                    if(effect=="other")other="active";
                    if(effect=="moved")relocated=true;
                    if(effect=="lost")phase="absent";
                    if(effect=="focus")demo.LoseFocus=true;
                };
                Func<string,Map> request=goal=>{
                    var frame=Call("screenshot",new Map(),false,2);
                    var args=new Map{{"sessionId",session.Id},{"sourceFrameId",frame["frameId"]},
                        {"operationId","huge-"+frame["frameId"]},{"module",name},{"desired",goal},{"uiReady",true}};
                    if(!mwd)args["bindingVerified"]=true;
                    return args;
                };
                const string tool="press_key";
                var a=request("active");
                a["key"]=mwd?"F2":"Alt+F1";
                Assert(Call(tool,a,true).Str("reason")=="module_slot_unbound",name+" wrong key");
                if(!mwd){
                    a=request("active");a.Remove("bindingVerified");
                    Assert(Call(tool,a,true).Str("reason")=="verify_module_binding","Huge F2 still requires client verification");
                }
                a=request("active");request("active");
                Assert(Call(tool,a,true).Str("reason")=="stale_frame",name+" stale source");
                a=request("active");relocated=true;
                Assert(Call(tool,a,true).Str("reason")=="module_observation_changed",name+" moved before gesture");
                Assert(Call(tool,request("active"),true).Str("reason")=="module_slot_unbound",name+" wrong slot");
                relocated=false;
                a=request("active");phase="timer";
                Assert(Call(tool,a,true).Str("reason")==(mwd?"module_cycle_ending":"module_observation_changed"),name+" countdown before input");
                phase="hover";
                Assert(Call(tool,request("active"),true).Str("reason")=="module_state_uncertain",name+" uncertain state");
                phase="idle";
                var original=session.ModuleSample;
                var frozen=HugeMwdFrame("idle",1008,"idle");
                session.ModuleSample=()=>frozen;
                Assert(Call(tool,request("active"),true).Str("reason")=="module_observation_changed",name+" repeated sample");
                session.ModuleSample=original;
                Assert(events.Count==0,name+" no input on validation failures");
                other="absent";
                a=request("active");
                var trace=new CallTrace(null,1,Stopwatch.GetTimestamp());
                var start=trace.Start(tool,a);
                var reply=Json.Parse(Json.Encode(service.SimulatedMouseCall(tool,a,trace))).AsMap();
                var r=Json.Parse((string)reply.Items("content",1)[0].AsMap()["text"]).AsMap();
                Assert(r.Str("status")=="confirmed" && r.Str("current")=="active" && Equals(r["inputEvents"],count) &&
                    r.Str("slot")==(mwd?"middle-1":"upper-2") && string.Join(",",events)==sequence,name+" one verified gesture with other module hidden");
                Assert(start.Str("module")==name && start.Str("desired")=="active" &&
                    trace.Fields.Str("moduleBeforeInput")=="inactive" && trace.Fields.Str("moduleObserved")=="active" &&
                    trace.Fields.Str("moduleResult")=="confirmed",name+" request and result trace");
                Call(tool,a,true);
                Assert(Call(tool,request("active")).Str("status")=="already_satisfied" && events.Count==count,name+" no replay or duplicate");
                a=request("inactive");a.Remove("module");a["key"]=hotkey;
                r=Call(tool,a);
                Assert(r.Str("status")=="confirmed" && r.Str("current")=="inactive" && events.Count==count*2,
                    name+" hotkey off with sustained evidence and no monitor");
                foreach(var failure in new[]{"lost","other","moved"}){
                    effect=failure;events.Clear();relocated=false;phase=other="idle";
                    r=Call(tool,request("active"));
                    Assert(r.Str("status")=="unconfirmed" && Equals(r["confirmed"],false) &&
                        string.Join(",",events)==sequence,name+" no retry after "+failure);
                }
                relocated=false;effect="toggle";events.Clear();
                Call("ship_telemetry",new Map{{"action","start"},{"fps",5}});
                r=Call(tool,request("active"));
                Call("ship_telemetry",new Map{{"action","stop"}});
                Assert(r.Str("status")=="confirmed" && string.Join(",",events)==sequence,name+" monitor agrees");
                service.Retire();
                foreach(bool focus in new[]{false,true}){
                    demo.LoseFocus=false;events.Clear();phase="active";
                    session=new Session("mouse",demo,true,PilotChannel.AstraKeys(),true);
                    service=new Server("mouse",session);
                    demo.AfterEffect=(kind,code)=>{
                        if(code==27)return;
                        events.Add(kind+code);
                        if(kind=="key.down" && code==primary){
                            if(focus)demo.LoseFocus=true;
                            else demo.Key(27,true);
                        }
                    };
                    r=Call(tool,request("inactive"),true);
                    Assert(r.Str("status")=="unconfirmed" && Equals(r["releaseSucceeded"],true) &&
                        !demo.Held(18) && !demo.Held(primary) && string.Join(",",events)==sequence,
                        name+" releases after "+(focus?"lost focus":"operator stop"));
                    if(!focus)demo.Key(27,false);
                    service.Retire();
                }
                HugeTakeover(name,primary,count);
            }
        }
        // Module, slot, key and the chord it sends. The slots and keys are data.
        static readonly string[][] Astero={
            new[]{"mwd","middle-1","Alt+F1"},new[]{"scrambler","middle-2","Alt+F2"},new[]{"injector","middle-3","Alt+F3"},
            new[]{"web","middle-4","Alt+F4"},new[]{"repair","lower-1","Ctrl+F1"}};
        // The second ship. The rest of its bank has no picture in the profile.
        static readonly string[][] Kestrel={
            new[]{"afterburner","middle-1","Alt+F1"},new[]{"scrambler","middle-2","Alt+F2"},new[]{"web","middle-4","Alt+F4"},
            new[]{"rocket_launcher","upper-1","F1"}};
        static string[][] Fitted=Astero;
        static string ModuleFit(Action<Map> change=null){
            var file=Json.Parse(PlainFit()).AsMap();
            file["modules"]=file.Items("modules",12).Concat(Fitted.Skip(1).Select(f=>(object)new Map{
                {"module",f[0]},{"slot",f[1]},{"key",f[2]},{"source","operator"},{"date","2026-12-27"}})).ToArray();
            if(change!=null)change(file.Items("modules",12).Last().AsMap());
            return Json.Encode(file);
        }
        static KeyBindings ModuleKeys(Action<Map> change=null){
            // The keyboard as it is shipped, with both of them.
            if(Fitted==Kestrel)return PilotChannel.ProfileKeys(PilotProfile.Load(null));
            string fit=ModuleFit(change);
            return PilotChannel.ProfileKeys(new PilotProfile(File.ReadAllText(PilotProfile.PathName()),f=>fit));
        }
        // The disc behind the picture pulses. The last look of a module is the
        // one it has while working, the first one while idle.
        static void PaintLook(Graphics g,ModuleIcon look,Point at,string phase,double bright){
            var rgb=look.Glow==null || phase=="idle"?look.Idle:look.Idle.Select((v,i)=>
                (byte)Math.Max(0,Math.Min(255,v+bright*(look.Glow[i]-v)))).ToArray();
            PaintModule(g,rgb,at.X,at.Y,phase);
        }
        static ModuleIcon Look(string module,string phase){
            // The first mwd signature belongs to the classic HUD.
            var looks=p.Icons.Skip(2).Where(i=>i.Module==module).ToArray();
            return phase=="active" || phase=="timer"?looks.Last():looks.First();
        }
        static void PaintBank(Graphics g,Func<string,string> phase,double bright,Func<string,string> slot=null){
            PaintHuge(g,"absent",Fitted==Kestrel?"absent":"idle");
            foreach(var f in Fitted){
                var at=HugeHud.SlotCenter(slot==null?f[1]:slot(f[0])).Value;
                PaintLook(g,Look(f[0],phase(f[0])),at,phase(f[0]),bright);
                if(f[0]!="rocket_launcher" || phase(f[0])=="absent")continue;
                // The charges that are left and the number of launchers in the group.
                using(var plate=new SolidBrush(Color.FromArgb(140,140,140)))g.FillRectangle(plate,at.X-27,at.Y+6,14,14);
                using(var font=new Font("Arial",12,FontStyle.Bold,GraphicsUnit.Pixel))
                    g.DrawString((11+(int)(bright*30)).ToString(),font,Brushes.White,at.X-9,at.Y+6);
            }
        }
        static ShipHud Bank(Func<string,string> phase,double bright,Func<string,string> slot=null){
            using(var frame=new Bitmap(1920,1008)){
                using(var g=Graphics.FromImage(frame))PaintBank(g,phase,bright,slot);
                return ShipHud.Read(frame,p,960,907,120);
            }
        }
        static void ModuleLooks(){
            int seen=0;
            var names=Fitted.Select(f=>f[0]).ToArray();
            foreach(double bright in new[]{0,.25,.5,.75,1}){
                foreach(string phase in new[]{"idle","active"})
                for(int shift=0;shift<names.Length;shift++){
                    // Every module visits every slot of the others.
                    Func<string,string> slot=m=>Fitted[(Array.IndexOf(names,m)+shift)%names.Length][1];
                    var h=Bank(m=>phase,bright,slot).Huge;
                    foreach(string m in names){
                        if(h.At(slot(m))!=m || h.IconState(h.Module(m))!=(phase=="idle"?"inactive":"active"))
                            throw new Exception(m+" "+phase+" "+bright+" in "+slot(m)+" read as "+h.At(slot(m))+" "+h.IconState(h.Module(m)));
                        seen++;
                    }
                }
            }
            // The two that share a slot and the weapon, in every slot and phase of the glow.
            foreach(double bright in new[]{0,.25,.5,.75,1})
            foreach(string phase in new[]{"idle","active"})
            foreach(string m in new[]{"afterburner","mwd","rocket_launcher"})
            foreach(string slot in Fitted.Select(f=>f[1]))
            using(var frame=new Bitmap(1920,1008)){
                using(var g=Graphics.FromImage(frame)){
                    PaintHuge(g,"absent","absent");
                    PaintLook(g,Look(m,phase),HugeHud.SlotCenter(slot).Value,phase,bright);
                }
                var h=ShipHud.Read(frame,p,960,907,120).Huge;
                if(h.At(slot)!=m || h.Identified.Count!=1 || h.IconState(h.Module(m))!=(phase=="idle"?"inactive":"active") ||
                    HugeHud.ModuleIn(frame,new Rectangle(0,0,1920,1008),slot,p.Icons)!=m)
                    throw new Exception(m+" "+phase+" "+bright+" in "+slot+" read as "+h.At(slot));
            }
            Assert(seen==250,"five modules, idle and working, five phases of the glow, every slot: 250 readings, none substituted");
            var lost=Bank(m=>m=="web"?"absent":m=="repair"?"timer":"idle",0).Huge;
            Assert(lost.At("middle-4")==null && lost.At("lower-1")==null && lost.At("middle-2")=="scrambler",
                "a covered icon and a countdown identify nothing");
        }
        static void ModuleFits(){
            var keys=ModuleKeys();
            Assert(keys.Keyboard.Modules.SequenceEqual(new[]{"mwd","cloak","scrambler","injector","web","repair"}) &&
                Fitted.All(f=>keys.Names.Contains(f[2])),"modules, slots and keys come from the binding file");
            Action<string,Action<Map>> bad=(what,change)=>{
                bool denied=false;
                try{ModuleKeys(change);}catch(ArgumentException){denied=true;}
                Assert(denied,"binding refused: "+what);
            };
            bad("module without a picture",m=>m["module"]="painter");
            bad("offset of the classic HUD",m=>m["offsetX"]=130);
            bad("second key in one slot",m=>m["slot"]="middle-2");
            bad("one key for two modules",m=>m["key"]="Alt+F2");
            bad("the same module twice",m=>m["module"]="web");
            var fit=Json.Parse(Json.Encode(keys.Keyboard.Fit(Bank(m=>"idle",0)))).AsMap();
            var rows=MiddleRows(fit);
            Assert(Fitted.All(f=>fit.Str(f[0])=="recheck" && fit.Str(f[0]+"Slot")==f[1]) &&
                rows.Take(4).Select(r=>r.Str("observedModule")).SequenceEqual(new[]{"mwd","scrambler","injector","web"}) &&
                rows.Take(4).All(r=>r.Str("status")=="recheck" && r.Str("state")=="inactive"),"keyboardFit reports every fitted module");
            var classic=new Demo();
            classic.TestDraw=(g,n)=>Paint(g,640,923,100);
            int sent=0;
            classic.AfterEffect=(kind,code)=>sent++;
            service=new Server("mouse",new Session("mouse",classic,true,keys,true));
            var frame=Call("screenshot",new Map(),false,2);
            MiddleRejected(frame,"Alt+F2","module_slot_unbound","scrambler");
            Assert(sent==0,"the classic HUD never authorizes a module it cannot see");
            service.Retire();
        }
        static void ModuleKey(string[] fitted){
            string name=fitted[0],slot=fitted[1];
            var keys=ModuleKeys();
            var codes=keys.Resolve(fitted[2]);
            int last=codes[codes.Length-1];
            string sequence=String.Join(",",codes.Select(c=>"key.down"+c).Concat(codes.Reverse().Select(c=>"key.up"+c)));
            var demo=new Demo{Width=1920,Height=1008,TestDpi=120};
            string phase="idle",effect="toggle";
            string taken=null;
            var events=new System.Collections.Generic.List<string>();
            demo.TestDraw=(g,n)=>{
                // A new phase of the glow on every capture.
                PaintBank(g,m=>m==name?phase:m==taken?"absent":"idle",n%5/4.0);
                if(taken!=null){
                    var at=HugeHud.SlotCenter(slot).Value;
                    g.FillRectangle(Brushes.Black,at.X-24,at.Y-24,49,49);
                    PaintLook(g,Look(taken,"idle"),at,"idle",0);
                }
            };
            demo.AfterEffect=(kind,code)=>{
                if(code==27 || code==16)return;
                events.Add(kind+code);
                if(kind!="key.down")return;
                if(effect=="focus-between" && code==codes[0])demo.LoseFocus=true;
                if(code!=last)return;
                if(effect=="toggle")phase=phase=="active"?"timer":"active";
                if(effect=="mouse")demo.Hand(300,200);
                if(effect=="mouse")phase="active";
                if(effect=="stop")demo.Key(27,true);
            };
            Session session=null;
            Action open=()=>{
                if(service!=null)service.Retire();
                session=new Session("mouse",demo,true,keys,true);
                service=new Server("mouse",session);
                demo.LoseFocus=false;demo.Hand(900,300);
                effect="toggle";phase="idle";taken=null;events.Clear();
            };
            Func<string,Map> request=goal=>{
                var frame=Call("screenshot",new Map(),false,2);
                return new Map{{"sessionId",session.Id},{"sourceFrameId",frame["frameId"]},{"operationId","fit-"+frame["frameId"]},
                    {"module",name},{"desired",goal},{"uiReady",true}};
            };
            Func<string> sent=()=>String.Join(",",events);
            open();
            var r=Call("press_key",request("active"));
            Assert(r.Str("status")=="confirmed" && r.Str("current")=="active" && r.Str("previous")=="inactive" && r.Str("slot")==slot &&
                r.Str("key")==fitted[2] && sent()==sequence,name+" on by "+fitted[2]+", one press through the changing glow");
            r=Call("press_key",request("active"));
            Assert(r.Str("status")=="already_satisfied" && r.Str("current")=="active" && sent()==sequence,name+" already on sends nothing");
            phase="timer";
            var late=request("inactive");
            Assert(Call("press_key",late,true).Str("reason")=="module_cycle_ending" && sent()==sequence,
                name+" countdown from the first frame proves no module, sends nothing");
            phase="active";
            late=request("inactive");phase="timer";
            r=Call("press_key",late);
            Assert(r.Str("status")=="pending" && r.Str("current")=="deactivating" && Equals(r["keyEvents"],0) && sent()==sequence,
                name+" cycle already ending needs no key");
            phase="active";
            late=request("active");phase="timer";
            Assert(Call("press_key",late,true).Str("reason")=="module_cycle_ending" && sent()==sequence,name+" ending cycle is not restarted");
            open();
            phase="absent";
            var hidden=request("active");phase="idle";
            r=Call("press_key",hidden);
            Assert(r.Str("status")=="confirmed" && r.Str("previous")=="inactive" && sent()==sequence,
                name+" one unreadable source frame is settled by the series");
            open();
            phase="absent";
            r=Call("press_key",request("active"),true);
            Assert(r.Str("reason")=="module_state_uncertain" && r["verification"].AsMap().Str("result")=="timeout" && events.Count==0,
                name+" unreadable series forbids the key");
            open();
            string stranger=name=="afterburner"?"mwd":name=="mwd"?"afterburner":Fitted.First(f=>f[0]!=name)[0];
            taken=stranger;
            Assert(Call("press_key",request("active"),true).Str("reason")=="module_slot_unbound" && events.Count==0,
                name+" slot with "+taken+" in it gets no key");
            taken=null;
            var swapped=request("active");taken=stranger;
            Assert(Call("press_key",swapped,true).Str("reason")=="module_observation_changed" && events.Count==0,
                name+" replaced after the source frame gets no key");
            open();
            var moved=request("active");demo.Hand(1200,700);effect="mouse";
            r=Call("press_key",moved);
            Assert(r.Str("status")=="confirmed" && sent()==sequence,name+" moved mouse before and during the key cancels nothing");
            open();
            var button=request("active");demo.Hand(900,300,1);
            Assert(Call("press_key",button,true).Str("reason")=="mouse_button_held" && events.Count==0,name+" held mouse button cancels");
            open();
            var shift=request("active");demo.Key(16,true);
            Assert(Call("press_key",shift,true).Str("reason")=="modifier_held" && events.Count==0,name+" operator's Shift cancels");
            demo.Key(16,false);
            open();
            var stop=request("active");demo.Key(27,true);
            Assert(Call("press_key",stop,true).Str("reason")=="escape_stop" && events.Count==0,name+" stop before the key");
            demo.Key(27,false);
            open();
            var away=request("active");demo.LoseFocus=true;
            Assert(Call("press_key",away,true).Str("reason")=="focus_or_geometry_changed" && events.Count==0,name+" another window gets no key");
            if(codes.Length>1){
                open();
                away=request("active");effect="focus-between";
                r=Call("press_key",away,true);
                Assert(r.Str("reason")=="focus_or_geometry_changed" && sent()=="key.down"+codes[0]+",key.up"+codes[0],
                    name+" window changed after "+fitted[2].Split('+')[0]+": the function key is not sent");
            }
            open();
            stop=request("active");effect="stop";
            r=Call("press_key",stop,true);
            Assert(r.Str("status")=="unconfirmed" && sent()==sequence && Equals(r["releaseSucceeded"],true),name+" stop during the key releases it once");
            demo.Key(27,false);
            service.Retire();service=null;
        }
        static void ModuleEndings(){
            var demo=new Demo{Width=1920,Height=1008,TestDpi=120};
            var keys=ModuleKeys();
            string phase="active";
            int presses=0;
            var since=new Stopwatch();
            demo.TestDraw=(g,n)=>{
                string now=phase=="ending"?since.ElapsedMilliseconds<900?"timer":"idle":phase;
                PaintBank(g,m=>m=="web"?now:"idle",n%5/4.0);
            };
            string next="ending";
            demo.AfterEffect=(kind,code)=>{
                if(kind=="key.down" && code==keys.Resolve("Alt+F4")[1]){presses++;phase=next;since.Restart();}
            };
            var session=new Session("mouse",demo,true,keys,true);
            service=new Server("mouse",session);
            Func<string,Map> ask=goal=>{
                var frame=Call("screenshot",new Map(),false,2);
                return Call("press_key",new Map{{"sessionId",session.Id},{"sourceFrameId",frame["frameId"]},
                    {"operationId","end-"+frame["frameId"]},{"module","web"},{"desired",goal},{"uiReady",true}});
            };
            var r=ask("inactive");
            Assert(r.Str("status")=="confirmed" && r.Str("current")=="inactive" && presses==1,"web off through its countdown, one press");
            next="idle";phase="idle";
            r=ask("active");
            Assert(r.Str("status")=="unconfirmed" && r.Str("current")=="inactive" && presses==2,"ignored key: idle is reported, no second press");
            next=phase="active";
            r=ask("inactive");
            Assert(r.Str("status")=="unconfirmed" && r.Str("current")=="active" && presses==3,"a cycle outliving the wait is reported as working");
            phase="active";next="timer";
            r=ask("inactive");
            Assert(r.Str("status")=="pending" && r.Str("current")=="deactivating" && presses==4,"a countdown outliving the wait is reported as ending");
            phase="idle";next="absent";
            r=ask("active");
            Assert(r.Str("status")=="unconfirmed" && r.Str("current")=="unknown" && presses==5,"nothing read after the key is reported as unknown");
            service.Retire();service=null;
        }
        // Seen in flight: the cloak worked, its bright disc hid it from the classic
        // signature and the single F2 came back unconfirmed.
        static void CloakGlow(){
            foreach(string phase in new[]{"idle","active","steady"})
            foreach(double bright in new[]{0,.25,.5,.75,1})
            using(var frame=new Bitmap(1920,1008)){
                using(var g=Graphics.FromImage(frame)){
                    PaintHuge(g,"idle","absent");
                    PaintLook(g,Look("cloak",phase),HugeHud.SlotCenter("upper-2").Value,phase,bright);
                }
                var h=ShipHud.Read(frame,p,960,907,120).Huge;
                if(h.At("upper-2")!="cloak" || h.At("middle-1")!="mwd" || h.IconState(h.CloakSlot)!=(phase=="idle"?"inactive":"active"))
                    throw new Exception("cloak "+phase+" "+bright+" read as "+h.At("upper-2")+" "+h.IconState(h.CloakSlot));
            }
            var demo=new Demo{Width=1920,Height=1008,TestDpi=120};
            string now="idle";
            var events=new System.Collections.Generic.List<string>();
            demo.TestDraw=(g,n)=>{
                PaintHuge(g,"idle","absent");
                PaintLook(g,Look("cloak",now),HugeHud.SlotCenter("upper-2").Value,now,n%5/4.0);
            };
            demo.AfterEffect=(kind,code)=>{events.Add(kind+code);if(kind=="key.down" && code==113)now="active";};
            var session=new Session("mouse",demo,true,ModuleKeys(),true);
            service=new Server("mouse",session);
            var source=Call("screenshot",new Map(),false,2);
            var r=Call("press_key",new Map{{"sessionId",session.Id},{"sourceFrameId",source["frameId"]},{"operationId","cloak-glow"},
                {"module","cloak"},{"desired","active"},{"uiReady",true},{"bindingVerified",true}});
            Assert(r.Str("status")=="confirmed" && r.Str("current")=="active" && String.Join(",",events)=="key.down113,key.up113",
                "cloak read through its glow, one F2 confirmed");
            service.Retire();service=null;
        }
        // One keyboard for all the ships in pilot.yaml. Nobody says which one flies.
        static void BothShips(){
            string yaml=File.ReadAllText(PilotProfile.PathName()),dir=Path.GetDirectoryName(KeyboardProfile.PathName());
            Func<string,string> file=name=>File.ReadAllText(Path.Combine(dir,name));
            Func<string,Func<string,string>,KeyBindings> load=(ship,read)=>
                PilotChannel.ProfileKeys(new PilotProfile(yaml.Replace("ship: auto","ship: "+ship),read));
            Func<KeyBindings,string[][],Func<string,string>,Map> fit=(keys,ship,phase)=>{
                Fitted=ship;
                try{return Json.Parse(Json.Encode(keys.Keyboard.Fit(Bank(phase,0)))).AsMap();}finally{Fitted=Astero;}
            };
            Func<Map,string> told=f=>(f.Get("ship")??"-")+" "+(f.Get("shipReason")??"-");
            Func<Map,string[]> modules=f=>MiddleRows(f).Take(4).Select(r=>(r.Get("module")??"-")+(r.Get("oneOf")==null?"":"?")).ToArray();
            var both=load("auto",file);
            Assert(both.Keyboard.Modules.SequenceEqual(new[]{"mwd","scrambler","injector","web","repair","cloak","rocket_launcher","afterburner"}) &&
                both.Names.Except(load("Astero-317",file).Names).SequenceEqual(new[]{"F1"}),"both ships share the keys, only the launchers bring a new one");
            var one=fit(both,Astero,m=>"idle");
            Assert(told(one)=="Astero-317 -" && one.Str("mwd")=="recheck" && modules(one).SequenceEqual(new[]{"mwd","scrambler","injector","web"}),
                "the first ship is recognised");
            var two=fit(both,Kestrel,m=>"idle");
            Assert(told(two)=="Kestrel -" && two.Str("afterburner")=="recheck" && two.Str("afterburnerSlot")=="middle-1" &&
                modules(two).SequenceEqual(new[]{"afterburner","scrambler","-","web"}) && MiddleRows(two)[2].Str("binding")=="unmapped",
                "the second ship is recognised, a passive module gets no key of the first ship");
            Assert(told(fit(both,Astero,m=>m=="repair"?"timer":"idle"))=="- ship_unclear" &&
                told(fit(both,Kestrel,m=>m=="afterburner"?"timer":"idle"))=="- ship_unclear","one countdown leaves the ship open");
            Assert(told(fit(both,new[]{new[]{"web","middle-1"},new[]{"scrambler","middle-2"}},m=>"idle"))=="- other_ship","other modules are neither ship");
            var asKestrel=load("Kestrel",file);
            Assert(!asKestrel.Names.Contains("Alt+F3") && !asKestrel.Keyboard.Modules.Contains("mwd") &&
                told(fit(asKestrel,Astero,m=>"idle"))=="- other_ship","a ship chosen by name has only its own keys, the other ship is noticed");
            Action<string,string> bad=(what,data)=>{
                bool denied=false;
                try{load("auto",f=>f=="keyboard.json"?file(f):data);}catch(ArgumentException){denied=true;}catch(InvalidDataException){denied=true;}
                Assert(denied,"second ship refused: "+what);
            };
            string kestrel=file("keyboard-kestrel.json");
            bad("another key for the same slot",kestrel.Replace("Alt+F1","Ctrl+F6"));
            bad("the same key for another slot",kestrel.Replace("\"middle-1\"","\"middle-3\""));
            bad("two modules of one ship in one slot",kestrel.Replace("middle-2","middle-1").Replace("Alt+F2","Alt+F1"));
            bad("its own list of ships",kestrel.Replace("\"module\": \"web\",","\"module\": \"web\", \"ships\": [\"x\"],"));

            // A key without a module, and the frame does not show what stands there.
            foreach(var ship in new[]{Astero,Kestrel}){
                Fitted=ship;
                try{
                    string phase="absent",others=ship==Kestrel?"absent":"idle";
                    int sent=0;
                    var demo=new Demo{Width=1920,Height=1008,TestDpi=120,TestDraw=(g,n)=>PaintBank(g,m=>m==ship[0][0]?phase:m=="rocket_launcher"?others:"idle",0)};
                    demo.AfterEffect=(kind,code)=>{if(kind=="key.down" && code==112){sent++;phase="active";}};
                    var session=new Session("mouse",demo,true,both,true);
                    service=new Server("mouse",session);
                    var frame=Call("screenshot",new Map(),false,2);
                    phase="idle";
                    // The rest of the second ship also fits the first one with some of
                    // its modules hidden. Then the key alone is not enough, a name is.
                    // The launchers tell the second one, unless they are hidden as well.
                    bool open=ship==Kestrel;
                    var r=Call("press_key",new Map{{"sessionId",session.Id},{"sourceFrameId",frame["frameId"]},{"operationId","both-ships"},
                        {"key","Alt+F1"},{"desired","active"},{"uiReady",true}},open);
                    Assert(open?r.Str("reason")=="module_slot_unbound" && sent==0:r.Str("status")=="confirmed" && r.Str("module")=="mwd" && sent==1,
                        "Alt+F1 without a name and with the icon hidden: "+(open?"no press, it may be either ship":"mwd, told by the rest of the bank"));
                    service.Retire();service=null;
                }finally{Fitted=Astero;}
            }
        }
        static void ModuleKeysTest(){
            ModuleLooks();
            ModuleFits();
            foreach(var f in Fitted)ModuleKey(f);
            BothShips();
            Fitted=Kestrel;
            foreach(var f in Fitted)ModuleKey(f);
            Fitted=Astero;
            ModuleEndings();
            CloakGlow();
        }
        // Private 1920 x 1008 frames. Prints what stands in every slot of the bank.
        static void ModuleReplay(string dir){
            var counts=new System.Collections.Generic.SortedDictionary<string,int>();
            int frames=0,blind=0;
            foreach(string file in Directory.GetFiles(dir).OrderBy(f=>f))
            using(var image=new Bitmap(file)){
                if(image.Width!=1920 || image.Height!=1008)continue;
                frames++;
                var h=ShipHud.Read(image,p,960,907,120).Huge;
                if(h==null){blind++;continue;}
                var line=new System.Text.StringBuilder(Path.GetFileName(file));
                foreach(string row in new[]{"upper","middle","lower"})for(int n=1;n<=4;n++){
                    string slot=row+"-"+n,name=h.At(slot);
                    string key=slot+" "+(name??"-")+" "+(name==null?h.MarkerAt(HugeHud.SlotCenter(slot).Value).ToString():h.IconState(h.Module(name)));
                    int seen;
                    counts.TryGetValue(key,out seen);
                    counts[key]=seen+1;
                    if(name!=null || row=="middle" || slot=="lower-1")line.Append(", "+key);
                }
                Console.WriteLine(line);
            }
            Console.WriteLine("frames "+frames+", HUD not found "+blind);
            foreach(var c in counts)Console.WriteLine(c.Key+" "+c.Value);
        }
        // Repaint one arc of the reference dial from the given angle to its end,
        // 6 x 6 samples per pixel, the way the client draws the lost part: red
        // ring and dark red inside it, 51/4/4 on every recorded loss.
        static void LoseArc(Bitmap b,double middle,double angle,bool fill=true,double limit=47){
            const double x0=844.95,y0=888.87;
            for(int y=800;y<970;y++)for(int x=760;x<930;x++){
                int inside=0,under=0;
                for(int j=0;j<6;j++)for(int i=0;i<6;i++){
                    double dx=x+(i+.5)/6-x0,dy=y+(j+.5)/6-y0,r=Math.Sqrt(dx*dx+dy*dy);
                    double a=Math.Atan2(dx,-dy)*180/Math.PI-middle;
                    a-=360*Math.Floor((a+180)/360);
                    if(a<=angle || a>=limit)continue;
                    if(r>(fill?68:64) && r<79)inside++;
                    else if(fill && r>58 && r<=68)under++;
                }
                if(inside+under==0)continue;
                var c=b.GetPixel(x,y);
                if(under>0){
                    // The dividers stay black.
                    double u=under/36.0*Math.Min(1,c.R/51.0);
                    c=Color.FromArgb((int)(c.R+u*(51-c.R)),(int)(c.G+u*(4-c.G)),(int)(c.B+u*(4-c.B)));
                    b.SetPixel(x,y,c);
                }
                // White turns red, darker edges in proportion.
                double k=inside/36.0;
                b.SetPixel(x,y,Color.FromArgb((int)(c.R+k*(125-255)*c.R/255),(int)(c.G+k*(41-255)*c.G/255),(int)(c.B+k*(44-255)*c.B/255)));
            }
        }
        // Another fit: the same picture with its two dividers moved. The old ones
        // are filled from the band beside them, the new ones are rotated copies.
        static void Refit(Bitmap b,double first,double second){
            const double x0=844.95,y0=888.87;
            double[] old={223.24,316.77},now={first,second};
            Action<Bitmap,double,double> turn=(copy,at,from)=>{
                for(int y=800;y<975;y++)for(int x=760;x<930;x++){
                    double dx=x+.5-x0,dy=y+.5-y0,r=Math.Sqrt(dx*dx+dy*dy),a=Math.Atan2(dx,-dy)*180/Math.PI-at;
                    a-=360*Math.Floor((a+180)/360);
                    if(r<54 || r>82 || Math.Abs(a)>3)continue;
                    double t=(from+a)*Math.PI/180,u=x0+r*Math.Sin(t)-.5,v=y0-r*Math.Cos(t)-.5;
                    int i=(int)Math.Floor(u),j=(int)Math.Floor(v);
                    u-=i;v-=j;
                    Color c=copy.GetPixel(i,j),n=copy.GetPixel(i+1,j),d=copy.GetPixel(i,j+1),e=copy.GetPixel(i+1,j+1);
                    Func<int,int,int,int,int> mix=(k,l,m,o)=>(int)Math.Round((1-v)*((1-u)*k+u*l)+v*((1-u)*m+u*o));
                    b.SetPixel(x,y,Color.FromArgb(mix(c.R,n.R,d.R,e.R),mix(c.G,n.G,d.G,e.G),mix(c.B,n.B,d.B,e.B)));
                }
            };
            using(var copy=(Bitmap)b.Clone()){
                foreach(double at in old)turn(copy,at,at+8);
                for(int k=0;k<2;k++)turn(copy,now[k],old[k]);
            }
        }
        // Where the first fit shows its texts, measured on the recordings.
        static readonly PointF ShieldText=new PointF(945.5f,738.5f),ArmorText=new PointF(888.9f,761.25f);
        // Another capacitor: turned copies of the top spoke, and of the grid
        // between two spokes everywhere else.
        static void Respoke(Bitmap b,params double[] at){
            const double x0=844.95,y0=888.87;
            using(var copy=(Bitmap)b.Clone())for(int y=850;y<928;y++)for(int x=806;x<885;x++){
                double dx=x+.5-x0,dy=y+.5-y0,r=Math.Sqrt(dx*dx+dy*dy),a=Math.Atan2(dx,-dy)*180/Math.PI;
                if(r<4 || r>34)continue;
                double off=at.Select(v=>a-v-360*Math.Floor((a-v+180)/360)).OrderBy(v=>Math.Abs(v)).First();
                // The grid repeats: a dark line half way between two spokes of eight.
                double far=Math.Abs(off)%45,grid=Math.Min(far,45-far);
                double t=(Math.Abs(off)<20?off:grid<12?Math.Min(19,24-grid):grid)*Math.PI/180,u=x0+r*Math.Sin(t)-.5,q=y0-r*Math.Cos(t)-.5;
                int i=(int)Math.Floor(u),j=(int)Math.Floor(q);
                u-=i;q-=j;
                Color c=copy.GetPixel(i,j),n=copy.GetPixel(i+1,j),d=copy.GetPixel(i,j+1),e=copy.GetPixel(i+1,j+1);
                Func<int,int,int,int,int> mix=(k,l,m,o)=>(int)Math.Round((1-q)*((1-u)*k+u*l)+q*((1-u)*m+u*o));
                b.SetPixel(x,y,Color.FromArgb(mix(c.R,n.R,d.R,e.R),mix(c.G,n.G,d.G,e.G),mix(c.B,n.B,d.B,e.B)));
            }
        }
        static double[] Even(int spokes){return Enumerable.Range(0,spokes).Select(k=>k*360.0/spokes).ToArray();}
        static void WriteTooltip(Bitmap b,PointF anchor,string text){
            using(var g=Graphics.FromImage(b))g.FillRectangle(Brushes.Black,HugeTooltip.Area(anchor));
            double x=anchor.X;
            for(int i=text.Length-1;i>=0;i--){
                if(text[i]==','){x-=2.3;continue;}
                int glyph=text[i]=='/'?10:text[i]-'0';
                var shape=Convert.FromBase64String(HugeTooltip.Shapes[glyph]);
                int left=(int)Math.Round(x-3.5),top=(int)Math.Round(anchor.Y);
                for(int j=0;j<11;j++)for(int k=0;k<7;k++){
                    int v=shape[j*7+k];
                    if(v>b.GetPixel(left+k,top+j).G)b.SetPixel(left+k,top+j,Color.FromArgb(v,v,v));
                }
                x-=glyph==10?23.6-11.4:i>0 && text[i-1]=='/'?11.4:7.4;
            }
        }
        // Put out cells of the full wheel: clockwise from the top spoke, from
        // the rim to the hub. first and last count the cells in that order.
        static void LoseCells(Bitmap b,int first,int last,int spokes=8){
            const double x0=844.95,y0=888.87;
            for(int y=850;y<928;y++)for(int x=806;x<885;x++){
                double dx=x+.5-x0,dy=y+.5-y0,a=Math.Atan2(dx,-dy)*spokes/2/Math.PI;
                int spoke=((int)Math.Round(a)+spokes)%spokes;
                double t=spoke*2*Math.PI/spokes,along=dx*Math.Sin(t)-dy*Math.Cos(t);
                if(along<4 || along>33 || Math.Abs(dx*Math.Cos(t)+dy*Math.Sin(t))>4.5)continue;
                int cell=along<13.7?0:Math.Min(6,1+(int)((along-13.7)/3)),order=spoke*7+6-cell;
                if(order<first || order>last)continue;
                // The grid beside the cell stays as it is.
                int red=b.GetPixel(x,y).R,grey=Math.Max((int)(red*.27),Math.Min(red,20));
                b.SetPixel(x,y,Color.FromArgb(grey,grey,grey));
            }
        }
        static void HugeCapacitorCells(){
            Func<Action<Bitmap>,HugeHud> read=draw=>{
                using(var frame=HugeFrame(HugeDir+"samples/G-hud.png")){
                    draw(frame);
                    var h=ShipHud.Read(frame,p,960,907,120).Huge;
                    var box=Server.HudRegion(1920,1008,p,120);
                    using(var part=frame.Clone(box,frame.PixelFormat)){
                        var crop=ShipHud.ReadArea(part,p,960-box.X,907-box.Y,120,box,frame.Size).Huge;
                        Assert(h!=null && crop!=null && Json.Encode(h.Report())==Json.Encode(crop.Report()),"Huge capacitor equal on both capture paths");
                    }
                    return h;
                }
            };
            var full=read(b=>{});
            Assert(full.Charge.Cells==56 && full.Charge.Pct==100 && full.Lit==64,"Huge full capacitor");
            for(int lost=1;lost<=25;lost++){
                var h=read(b=>LoseCells(b,0,lost-1));
                int cells=56-lost;
                // The blink hides one lit cell, so the charge may be a cell higher.
                Assert(h.Charge.Cells==cells && h.Charge.Reason==null &&
                    h.Charge.Pct-h.Charge.Precision<=100*(cells-.5)/56+1e-6 && h.Charge.Pct+h.Charge.Precision>=Math.Min(100,100*(cells+2.0)/56),
                    "Huge capacitor "+cells+" cells");
                int spokes=lost/7,part=lost%7;
                Assert(h.Lit==64-8*spokes-part,"Huge capacitor "+cells+" cells in points");
            }
            // The widest pairs of cells and tooltip on one recording, GJ of 413.
            foreach(var seen in new[]{new[]{41,314},new[]{48,370},new[]{49,378},new[]{50,370},new[]{50,381},new[]{52,383},new[]{56,411}}){
                var h=read(b=>LoseCells(b,0,55-seen[0]));
                Assert(h.Charge.Cells==seen[0] && Math.Abs(h.Charge.Pct.Value-100*seen[1]/413.0)<=h.Charge.Precision.Value,"Huge capacitor against its tooltip "+seen[0]+" "+seen[1]);
            }
            // Other wheels: the spokes are counted, the total follows from them.
            foreach(int spokes in new[]{3,4,5,6,8,10}){
                int total=7*spokes;
                // Ten spokes overlap the painter's strip at the hub.
                foreach(int lost in spokes<=8?new[]{0,1,total/4}:new[]{0,1}){
                    var h=read(b=>{Respoke(b,Even(spokes));if(lost>0)LoseCells(b,0,lost-1,spokes);});
                    Assert(h.Charge.Spokes==spokes && h.Charge.Cells==total-lost && h.Charge.Total==total && h.Charge.Pct.HasValue &&
                        Math.Abs(h.Charge.Pct.Value-100.0*(total-lost)/total)<=h.Charge.Precision.Value && (spokes==8 || !h.Lit.HasValue),
                        "Huge wheel of "+spokes+" spokes, "+lost+" cells lost, read "+h.Charge.Cells+" "+h.Charge.Reason);
                }
            }
            Assert(Math.Abs(read(b=>{Respoke(b,Even(4));LoseCells(b,0,2,4);}).Charge.Precision.Value-5.36)<.01,"Huge precision of 28 cells");
            foreach(var odd in new[]{new double[]{0,90,180},new double[]{0,45,90,180,270},new double[]{0,180},new double[]{45,135,225,315}}){
                var h=read(b=>Respoke(b,odd));
                Assert(h.Charge.Spokes==0 && !h.Charge.Cells.HasValue && !h.Charge.Pct.HasValue && h.Charge.Reason=="uneven_spokes" && !h.Lit.HasValue,"Huge uneven spokes "+odd.Length);
            }
            // A cruiser fills the wheel with 24 spokes, no dark grid is left between
            // them. The number is counted here too, not taken from the ship.
            foreach(int spokes in new[]{13,16,18,20,23,24}){
                int total=spokes*7;
                foreach(int lost in new[]{0,1,3,6,7,8,20,total/3}){
                    var h=read(b=>{Respoke(b,Even(spokes));if(lost>0)LoseCells(b,0,lost-1,spokes);});
                    string name=" "+spokes+"/"+lost+" read "+h.Charge.Spokes+" "+h.Charge.Cells+" "+h.Charge.Reason;
                    Assert(h.Charge.Spokes==spokes && h.Charge.Cells==total-lost && !h.Lit.HasValue,"Huge dense wheel"+name);
                }
                Assert(Math.Abs(read(b=>{Respoke(b,Even(spokes));LoseCells(b,0,2,spokes);}).Charge.Precision.Value-150.0/total)<.01,"Huge precision of a dense wheel "+spokes);
            }
            foreach(var ink in new[]{Color.Black,Color.FromArgb(17,17,17),Color.FromArgb(38,38,38),Color.FromArgb(51,51,51),Color.White}){
                var h=read(b=>{Respoke(b,Even(24));using(var g=Graphics.FromImage(b))using(var brush=new SolidBrush(ink))g.FillRectangle(brush,836,852,20,28);});
                Assert(!h.Charge.Cells.HasValue && !h.Charge.Pct.HasValue && h.Charge.Reason!=null,"Huge window on a dense wheel "+ink.R+" read "+h.Charge.Cells);
                var all=read(b=>{using(var g=Graphics.FromImage(b))using(var brush=new SolidBrush(ink))g.FillEllipse(brush,811,855,68,68);});
                Assert(!all.Charge.Cells.HasValue && all.Charge.Spokes==0,"Huge plain disc is not a dense wheel "+ink.R);
            }
            // The same pairs for a cruiser, GJ of 1500.
            foreach(var seen in new[]{new[]{91,824},new[]{94,837},new[]{119,1081},new[]{128,1160},new[]{131,1182},new[]{136,1213}}){
                var h=read(b=>{Respoke(b,Even(24));LoseCells(b,0,167-seen[0],24);});
                Assert(h.Charge.Cells==seen[0] && h.Charge.Pct.HasValue && Math.Abs(h.Charge.Pct.Value-seen[1]/15.0)<=h.Charge.Precision.Value,"Huge cruiser capacitor against its tooltip "+seen[0]+" "+seen[1]);
            }
            var hollow=read(b=>{Respoke(b,Even(24));LoseCells(b,30,40,24);});
            Assert(!hollow.Charge.Cells.HasValue && hollow.Charge.Spokes==24,"Huge gap inside a dense wheel "+hollow.Charge.Cells);
            Assert(read(b=>Respoke(b,new[]{22.5,22.5})).Charge.Spokes==0,"Huge single spoke is not a wheel");
            foreach(int lost in new[]{26,30,55,56}){
                var h=read(b=>LoseCells(b,0,lost-1));
                Assert(h.Charge.Cells==56-lost && !h.Charge.Pct.HasValue && h.Charge.CellsPct.HasValue &&
                    h.Charge.Reason=="capacitor_scale_unverified","Huge capacitor "+(56-lost)+" cells has no proven percent");
            }
            foreach(var gap in new[]{new[]{3,3},new[]{7,13},new[]{21,27},new[]{55,55}}){
                var h=read(b=>LoseCells(b,gap[0],gap[1]));
                Assert(!h.Charge.Cells.HasValue && !h.Charge.Pct.HasValue && h.Charge.Reason=="uneven_cells","Huge capacitor cells out of order "+gap[0]);
            }
            foreach(var cover in new[]{new Rectangle(830,850,30,20),new Rectangle(790,885,45,30),new Rectangle(833,881,24,14)}){
                foreach(int alpha in new[]{255,150}){
                    var h=read(b=>{using(var g=Graphics.FromImage(b))using(var ink=new SolidBrush(Color.FromArgb(alpha,0,0,0)))g.FillRectangle(ink,cover);});
                    Assert(!h.Charge.Cells.HasValue && (h.Charge.Reason=="covered" || h.Charge.Reason=="uneven_cells") && h.ShieldGauge.Pct==100,"Huge covered capacitor is not an empty one "+cover);
                }
            }
            // A window over the lost cells must not pass for more of them.
            var both=read(b=>{LoseCells(b,0,6);using(var g=Graphics.FromImage(b))g.FillRectangle(Brushes.Black,838,850,14,30);});
            Assert(!both.Charge.Cells.HasValue && both.Charge.Reason=="covered","Huge covered lost cells");
            // Since midday 25 December the dial sits a third of a pixel to the
            // left and up. The pinned probes then fall between the cells.
            var moved=read(b=>{
                LoseCells(b,0,9);
                using(var copy=(Bitmap)b.Clone())for(int y=790;y<985;y++)for(int x=750;x<940;x++){
                    Color c=copy.GetPixel(x,y),n=copy.GetPixel(x+1,y),d=copy.GetPixel(x,y+1),e=copy.GetPixel(x+1,y+1);
                    Func<int,int,int,int,int> mix=(k,l,m,o)=>(int)(.45*k+.22*l+.22*m+.11*o);
                    b.SetPixel(x,y,Color.FromArgb(mix(c.R,n.R,d.R,e.R),mix(c.G,n.G,d.G,e.G),mix(c.B,n.B,d.B,e.B)));
                }
            });
            Assert(moved.Charge.Cells==46 && moved.Lit==53,"Huge capacitor with the dial moved by a third of a pixel");
        }
        static void HugeShield(){
            Func<Action<Bitmap>,HugeHud> read=draw=>{
                using(var frame=HugeFrame(HugeDir+"samples/G-hud.png")){
                    draw(frame);
                    var h=ShipHud.Read(frame,p,960,907,120).Huge;
                    var box=Server.HudRegion(1920,1008,p,120);
                    using(var part=frame.Clone(box,frame.PixelFormat)){
                        var crop=ShipHud.ReadArea(part,p,960-box.X,907-box.Y,120,box,frame.Size).Huge;
                        Assert(h!=null && crop!=null && Json.Encode(h.Report())==Json.Encode(crop.Report()),"Huge defence equal on both capture paths");
                    }
                    return h;
                }
            };
            Func<double,double> angle=pct=>45-.853*(100-pct);
            var full=read(b=>{});
            Assert(full.ShieldGauge.Pct==100 && full.ArmorGauge.Pct==100 && full.HullGauge.Pct==100 &&
                full.ShieldGauge.Source=="arc" && full.ShieldGauge.TooltipReason=="tooltip_not_shown","Huge three full arcs");
            foreach(double pct in new[]{99,96.5,93,88.8,75.3,62.5,50,41.7,31}){
                var h=read(b=>LoseArc(b,0,angle(pct)));
                Assert(h.ShieldGauge.Pct.HasValue && Math.Abs(h.ShieldGauge.Pct.Value-pct)<=h.ShieldGauge.Precision.Value &&
                    h.ArmorGauge.Pct==100 && h.HullGauge.Pct==100,"Huge shield angle "+pct+" read "+h.ShieldGauge.ArcPct);
            }
            // The first damaged armour of the operator used to blank the shield.
            var worn=read(b=>{LoseArc(b,-90,angle(95.1));LoseArc(b,0,angle(98.2));});
            Assert(Math.Abs(worn.ArmorGauge.Pct.Value-95.1)<=.5 && Math.Abs(worn.ShieldGauge.Pct.Value-98.2)<=.5 &&
                worn.ShieldArc.HasValue && worn.Lit==64,"Huge shield with damaged armour");
            var heavy=read(b=>{LoseArc(b,-90,-29);LoseArc(b,0,angle(12));});
            Assert(!heavy.ShieldGauge.Pct.HasValue && heavy.ShieldGauge.Reason=="shield_scale_unverified" &&
                Math.Abs(heavy.ShieldGauge.ArcPct.Value-12)<1 && !heavy.ArmorGauge.Pct.HasValue &&
                heavy.ArmorGauge.Reason=="armor_scale_unverified" && heavy.HullGauge.Pct==100,"Huge unverified levels stay without a percent");
            var gone=read(b=>LoseArc(b,0,-44));
            // A lost ship took armour damage at this very picture.
            Assert(gone.ShieldGauge.Pct==0 && gone.ShieldGauge.Precision==1 && gone.ArmorGauge.Pct==100,"Huge empty shield is not a covered one");
            // Scales of the other two layers, see HugeGauge.
            foreach(double pct in new[]{91.8,63,48.3,31.9}){
                var h=read(b=>LoseArc(b,-90,45.22-.8992*(100-pct)));
                Assert(h.ArmorGauge.Pct.HasValue && Math.Abs(h.ArmorGauge.Pct.Value-pct)<=.5 && h.ShieldGauge.Pct==100 && h.HullGauge.Pct==100,
                    "Huge armour angle "+pct+" read "+h.ArmorGauge.ArcPct);
            }
            foreach(double pct in new[]{89.7,63,25,15}){
                var h=read(b=>LoseArc(b,180,42.43-.8693*(100-pct)));
                Assert(h.HullGauge.Pct.HasValue && Math.Abs(h.HullGauge.Pct.Value-pct)<=.7 && h.HullGauge.Precision>=1 && h.ShieldGauge.Pct==100,
                    "Huge hull angle "+pct+" read "+h.HullGauge.ArcPct);
            }
            // Red on the ring alone is a patch, the client reddens the inside too.
            foreach(double middle in new double[]{0,-90,180}){
                var h=read(b=>LoseArc(b,middle,10,false));
                var hit=middle==0?h.ShieldGauge:middle<0?h.ArmorGauge:h.HullGauge;
                Assert(!hit.Pct.HasValue && !hit.ArcPct.HasValue && hit.Reason=="covered","Huge red ring without its fill "+middle);
            }
            var last=read(b=>LoseArc(b,180,-40));
            Assert(!last.HullGauge.Pct.HasValue && last.HullGauge.Reason=="hull_scale_unverified" && last.HullGauge.ArcPct<10,"Huge last hull stays unverified");
            var covered=read(b=>{using(var g=Graphics.FromImage(b))g.FillRectangle(Brushes.Black,820,805,60,18);});
            Assert(!covered.ShieldGauge.Pct.HasValue && covered.ShieldGauge.Reason=="covered" &&
                covered.ArmorGauge.Pct==100 && covered.HullGauge.Pct==100,"Huge covered shield, neighbours stay");
            var line=read(b=>{LoseArc(b,0,angle(80));using(var g=Graphics.FromImage(b))g.FillRectangle(Brushes.Black,860,805,16,18);});
            Assert(!line.ShieldGauge.Pct.HasValue,"Huge cover next to the boundary is not damage");
            // Another session may draw the dial a third of a pixel away.
            var moved=read(b=>{
                LoseArc(b,0,angle(80));
                using(var copy=(Bitmap)b.Clone())for(int y=790;y<985;y++)for(int x=750;x<940;x++){
                    Color c=copy.GetPixel(x,y),r=copy.GetPixel(x+1,y),d=copy.GetPixel(x,y+1),e=copy.GetPixel(x+1,y+1);
                    Func<int,int,int,int,int> mix=(k,l,m,n)=>(int)(.45*k+.22*l+.22*m+.11*n);
                    b.SetPixel(x,y,Color.FromArgb(mix(c.R,r.R,d.R,e.R),mix(c.G,r.G,d.G,e.G),mix(c.B,r.B,d.B,e.B)));
                }
            });
            Assert(Math.Abs(moved.ShieldGauge.Pct.Value-80)<=.5 && moved.ArmorGauge.Pct==100,"Huge dial moved by a third of a pixel");
            // The game's own numbers take precedence, unless they contradict the arc.
            var shown=read(b=>{LoseArc(b,0,angle(93.9));WriteTooltip(b,ShieldText,"583/621");});
            Assert(shown.ShieldGauge.Source=="tooltip" && shown.ShieldGauge.Current==583 && shown.ShieldGauge.Maximum==621 &&
                Math.Abs(shown.ShieldGauge.Pct.Value-93.88)<.01 && !shown.ArmorGauge.Current.HasValue,"Huge shield tooltip");
            var longer=read(b=>WriteTooltip(b,ArmorText,"1,648/1,648"));
            Assert(longer.ArmorGauge.Current==1648 && longer.ArmorGauge.Maximum==1648 && longer.ArmorGauge.Pct==100,"Huge four digit armour tooltip");
            foreach(string text in new[]{"583/621","700/621","83"}){
                var h=read(b=>WriteTooltip(b,ShieldText,text));
                Assert(text=="583/621"?!h.ShieldGauge.Pct.HasValue && h.ShieldGauge.Reason=="arc_and_tooltip_disagree":
                    h.ShieldGauge.Pct==100 && h.ShieldGauge.Source=="arc" && h.ShieldGauge.TooltipReason=="tooltip_unreadable","Huge tooltip rejects "+text);
            }
            // The combat log is a reference for the offline checker only.
            foreach(string file in Directory.GetFiles("src","*.cs",SearchOption.AllDirectories))
                if(File.ReadAllText(file).IndexOf("Gamelogs",StringComparison.OrdinalIgnoreCase)>=0)throw new Exception("combat log in "+file);
            Assert(true,"combat log stays outside the pilot and the reflexes");
        }
        // The last seconds of a lost ship: hardly any white ring is left and the
        // alarm tints it. Every frame is read on its own, nothing before it.
        static void HugeDying(){
            Func<string,Action<Bitmap>,HugeHud> read=(name,draw)=>{
                using(var frame=HugeFrame(HugeDir+"samples/"+name+".png")){
                    if(draw!=null)draw(frame);
                    var h=ShipHud.Read(frame,p,960,907,120).Huge;
                    var box=Server.HudRegion(1920,1008,p,120);
                    using(var part=frame.Clone(box,frame.PixelFormat)){
                        var crop=ShipHud.ReadArea(part,p,960-box.X,907-box.Y,120,box,frame.Size).Huge;
                        Assert((h==null)==(crop==null) && (h==null || Json.Encode(h.Report())==Json.Encode(crop.Report())),"Huge dying ship equal on both capture paths");
                    }
                    return h;
                }
            };
            // Armour, hull and cells of the frame, by the combat log and by eye.
            foreach(var g in new System.Collections.Generic.Dictionary<string,double[]>{{"0138",new double[]{48.3,100,42}},{"0140",new double[]{31.9,100,42}},
                {"0144",new double[]{0,82.8,43}},{"0150",new double[]{0,63,37}},{"0156",new double[]{0,14.4,38}}}){
                var h=read("dying/"+g.Key,null);
                Assert(h!=null && h.Vessel=="ship" && h.ShieldGauge.Pct==0 && Math.Abs(h.ArmorGauge.Pct.Value-g.Value[0])<=.5 &&
                    Math.Abs(h.HullGauge.Pct.Value-g.Value[1])<=.5 && h.Charge.Cells==(int)g.Value[2],
                    "Huge dying ship "+g.Key+" "+(h==null?"unseen":h.ArmorGauge.Pct+" "+h.HullGauge.Pct+" "+h.Charge.Cells));
            }
            // The scene behind the capsule does not look like a module.
            var bright=read("dying/0158",b=>{for(int y=805;y<970;y++)for(int x=950;x<1210;x++)b.SetPixel(x,y,Color.FromArgb(150-(x+y)%40,140-(x+y)%40,120));});
            Assert(bright.Vessel=="capsule","Huge capsule on a bright scene");
            // A capsule behind a window must not pass for a healthy ship.
            foreach(var box in new[]{new Rectangle(774,886,82,84),new Rectangle(795,870,90,100)}){
                var pod=read("dying/0157",b=>{using(var g=Graphics.FromImage(b))g.FillRectangle(Brushes.Black,box);});
                Assert(pod==null || new[]{pod.ShieldGauge,pod.ArmorGauge,pod.HullGauge}.All(v=>!v.Pct.HasValue),"Huge covered capsule");
            }
            var icons=read("dying/0150",null);
            Assert(icons.CompleteBank && icons.CloakSlot.Name=="upper-2","Huge modules of a dying ship");
            // The capsule has other gaps in the ring and four spokes.
            foreach(string name in new[]{"0157","0158"}){
                var pod=read("dying/"+name,null);
                Assert(pod!=null && pod.Vessel=="capsule" && !pod.ShieldArc.HasValue && !pod.Lit.HasValue && pod.Arcs.All(a=>a=="unknown") &&
                    new[]{pod.ShieldGauge,pod.ArmorGauge,pod.HullGauge}.All(v=>!v.Pct.HasValue && !v.ArcPct.HasValue && v.Reason=="capsule") &&
                    !pod.Charge.Cells.HasValue && pod.Charge.Reason=="capsule","Huge capsule is not a repaired ship "+name);
            }
            Assert(read("G-hud",null).Vessel=="ship","Huge ship is named");
            Assert(read("dying/0158",b=>{using(var g=Graphics.FromImage(b))g.FillRectangle(Brushes.White,838,810,14,10);}).Vessel=="capsule","Huge capsule is named by its wheel");
            // Not a HUD, or not enough of it: no reading at all.
            Action<Bitmap,double> dim=(b,k)=>{
                for(int y=790;y<985;y++)for(int x=750;x<940;x++){Color c=b.GetPixel(x,y);b.SetPixel(x,y,Color.FromArgb((int)(k*c.R),(int)(k*c.G),(int)(k*c.B)));}
            };
            foreach(string name in new[]{"dying/0144","dying/0156"}){
                foreach(double k in new[]{.9,.7,.4,.1})Assert(read(name,b=>dim(b,k))==null,"Huge dimmed dying ship "+name+" "+k);
                Assert(read(name,b=>{using(var g=Graphics.FromImage(b))g.Clear(Color.Black);})==null,"Huge black screen");
                foreach(int shade in new[]{0,17,51,255})
                    Assert(read(name,b=>{using(var g=Graphics.FromImage(b))using(var ink=new SolidBrush(Color.FromArgb(shade,shade,shade)))g.FillRectangle(ink,760,800,90,100);})==null,
                        "Huge window over a dying ship "+shade);
                foreach(int shift in new[]{-3,3})
                    Assert(read(name,b=>{using(var copy=(Bitmap)b.Clone())using(var g=Graphics.FromImage(b)){g.Clear(Color.Black);g.DrawImage(copy,shift,0,1920,1008);}})==null,"Huge moved dying ship");
            }
            // A window over the wheel or the ring must not pass for a loss.
            var wheel=read("G-hud",b=>{using(var g=Graphics.FromImage(b))using(var ink=new SolidBrush(Color.FromArgb(51,51,51)))g.FillRectangle(ink,805,848,80,82);});
            Assert(!wheel.Charge.Cells.HasValue && wheel.Charge.Reason=="covered" && wheel.ShieldGauge.Pct==100,"Huge grey window is not an empty capacitor");
            var patch=read("dying/0156",b=>{using(var g=Graphics.FromImage(b))g.FillRectangle(Brushes.White,843,940,60,40);});
            Assert(patch==null || !patch.HullGauge.Pct.HasValue || Math.Abs(patch.HullGauge.Pct.Value-14.4)<1,"Huge white patch is not hull");
        }
        // The dividers between the layers move with the fit, so no length of an
        // arc is a constant. Only one fit was compared with the game's numbers.
        static void HugeFits(){
            Func<Action<Bitmap>,HugeHud> read=draw=>{
                using(var frame=HugeFrame(HugeDir+"samples/G-hud.png")){
                    draw(frame);
                    var h=ShipHud.Read(frame,p,960,907,120).Huge;
                    var box=Server.HudRegion(1920,1008,p,120);
                    using(var part=frame.Clone(box,frame.PixelFormat)){
                        var crop=ShipHud.ReadArea(part,p,960-box.X,907-box.Y,120,box,frame.Size).Huge;
                        Assert(h!=null && crop!=null && Json.Encode(h.Report())==Json.Encode(crop.Report()),"Huge fit equal on both capture paths");
                    }
                    return h;
                }
            };
            Action<Bitmap,Rectangle,Color> cover=(b,box,ink)=>{using(var g=Graphics.FromImage(b))using(var brush=new SolidBrush(ink))g.FillRectangle(brush,box);};
            var known=read(b=>{});
            Assert(known.Ring.Checked && Math.Abs(known.Ring.Hull.Value-86.8)<.3 && Math.Abs(known.Ring.Armor.Value-90.4)<.3 && Math.Abs(known.Ring.Shield.Value-86.5)<.3,"Huge known fit");
            foreach(var at in new[]{new[]{169.8,221.5},new[]{190.0,290.0},new[]{241.9,340.0}}){
                string name=" "+at[0]+"/"+at[1];
                var full=read(b=>Refit(b,at[0],at[1]));
                Assert(full.Vessel=="ship" && full.Ring!=null && !full.Ring.Checked && Math.Abs(full.Ring.Hull.Value-(at[0]-136.45))<.3 &&
                    Math.Abs(full.Ring.Shield.Value-(403.25-at[1]))<.3,"Huge other fit measured"+name);
                // Turning the divider blurs the painted ends by a tenth of a degree.
                Assert(new[]{full.ShieldGauge,full.ArmorGauge,full.HullGauge}.All(v=>v.Pct>=99.5) && full.ShieldArc>=99.5 && full.Lit==64,"Huge other fit, full"+name);
                double start=at[1]+1.55,span=404.81-start;
                foreach(double left in new[]{.88,.5,.3}){
                    var h=read(b=>{Refit(b,at[0],at[1]);LoseArc(b,0,start+left*span-360);});
                    Assert(h.ShieldGauge.Pct.HasValue && Math.Abs(h.ShieldGauge.Pct.Value-100*left)<=h.ShieldGauge.Precision.Value+.7 &&
                        Math.Abs(h.ShieldArc.Value-100*left)<.7 && h.ArmorGauge.Pct>=99.5 && h.HullGauge.Pct>=99.5,
                        "Huge other fit shield "+left+name+" read "+h.ShieldGauge.Pct);
                }
                double from=at[0]+1.55,to=at[1]-1.55;
                var worn=read(b=>{Refit(b,at[0],at[1]);LoseArc(b,-90,from+.6*(to-from)-270,true,at[1]-270);});
                Assert(Math.Abs(worn.ArmorGauge.Pct.Value-60)<=worn.ArmorGauge.Precision.Value && worn.ArmorGauge.Precision>known.ArmorGauge.Precision &&
                    worn.ShieldGauge.Pct>=99.5 && worn.HullGauge.Pct>=99.5 && worn.Arcs[1]=="red_visible","Huge other fit armour"+name+" read "+worn.ArmorGauge.Pct);
            }
            // A hidden divider leaves only the layer on the far side of the other
            // one, and only when that layer is in sight from end to end.
            Func<HugeGauge,bool> blind=v=>!v.Pct.HasValue && !v.ArcPct.HasValue && v.Reason=="dividers_unseen";
            foreach(var ink in new[]{Color.Black,Color.White,Color.FromArgb(51,51,51)}){
                var low=read(b=>{Refit(b,169.8,221.5);cover(b,new Rectangle(845,945,30,30),ink);});
                Assert(low.Ring!=null && !low.Ring.Whole && low.ShieldGauge.Pct>=99.5 && blind(low.ArmorGauge) && blind(low.HullGauge),"Huge first divider hidden "+ink.R);
                var high=read(b=>{Refit(b,169.8,221.5);cover(b,new Rectangle(780,925,30,30),ink);});
                Assert(high.Ring!=null && !high.Ring.Whole && high.HullGauge.Pct>=99.5 && blind(high.ArmorGauge) && blind(high.ShieldGauge) &&
                    !high.ShieldArc.HasValue && high.Arcs[0]=="unknown","Huge second divider hidden "+ink.R);
                var both=read(b=>{Refit(b,169.8,221.5);cover(b,new Rectangle(845,945,30,30),ink);cover(b,new Rectangle(780,925,30,30),ink);});
                Assert(both.Ring==null && blind(both.ShieldGauge) && blind(both.ArmorGauge) && blind(both.HullGauge) && both.Arcs.All(a=>a=="unknown"),"Huge both dividers hidden "+ink.R);
            }
            // The place of a tooltip follows its layer. The numbers are the client's.
            var places=new[]{HugeTooltip.Place(223.01,404.81,false),HugeTooltip.Place(171.25,220.03,false),HugeTooltip.Place(134.9,168.28,true)};
            Assert(Math.Abs(places[0].X-932.1)<1.5 && Math.Abs(places[0].Y-738.5)<1 && Math.Abs(places[1].X-925.5)<1.5 && Math.Abs(places[1].Y-851.3)<1 &&
                Math.Abs(places[2].X-976.5)<1.5 && places.All(q=>HugeTooltip.Places.Contains(HugeTooltip.Area(q))),"Huge tooltip places of the second fit");
            // One tooltip gives the maximum of the other layers, until a refit.
            var fit=new HugeFit();
            var hovered=read(b=>{Refit(b,169.8,221.5);WriteTooltip(b,new PointF(932.1f,738.5f),"2,415/2,415");});
            var plain=read(b=>Refit(b,169.8,221.5));
            Assert(hovered.ShieldGauge.Maximum==2415 && hovered.ShieldGauge.Current==2415 && hovered.ArmorGauge.Current==null && hovered.HullGauge.Current==null,"Huge thousands in a tooltip");
            fit.Add(plain,0);
            Assert(!fit.Estimate(0).HasValue,"Huge arcs alone are not HP");
            fit.Add(hovered,500);fit.Add(plain,1000);fit.Add(null,5000);fit.Add(plain,6000);
            Assert(fit.Exact(0)==2415 && !fit.Exact(1).HasValue && Math.Abs(fit.Estimate(1).Value-648)<=5 && Math.Abs(fit.Estimate(2).Value-442)<=5,
                "Huge maximum HP by arc length "+fit.Estimate(1)+" "+fit.Estimate(2));
            Assert(Json.Encode(plain.Report(fit)).Contains("arc_length") && !Json.Encode(plain.Report()).Contains("arc_length"),"Huge maximum HP reported");
            var hidden=read(b=>{Refit(b,169.8,221.5);cover(b,new Rectangle(845,945,30,30),Color.Black);});
            fit.Add(hidden,6500);
            Assert(fit.Exact(0)==2415,"Huge covered divider is not a refit");
            fit.Add(known,7000);
            Assert(!fit.Exact(0).HasValue && !fit.Estimate(1).HasValue,"Huge refit drops the maximum");
            fit.Add(hovered,7500);fit.Add(plain,7500+HugeFit.Absent+1);
            Assert(!fit.Exact(0).HasValue,"Huge long absence drops the maximum");
            fit.Add(hovered,20000);
            using(var frame=HugeFrame(HugeDir+"samples/dying/0158.png"))fit.Add(ShipHud.Read(frame,p,960,907,120).Huge,20500);
            Assert(!fit.Exact(0).HasValue,"Huge capsule drops the maximum");
            // Numbers of the fitting window, given before undocking: 621, 648 and
            // 552 HP. The third fit measures 90.0, 94.1 and 80.2 degrees, its
            // dividers are a third of a degree narrower than the painted ones.
            var third=read(b=>Refit(b,216.6,313.2));
            Assert(Math.Abs(third.Ring.Shield.Value-90.04)<.5 && Math.Abs(third.Ring.Armor.Value-94.13)<.5 && Math.Abs(third.Ring.Hull.Value-80.22)<.5 &&
                !third.Ring.Checked && third.Vessel=="ship","Huge third fit measured "+third.Ring.Shield+" "+third.Ring.Armor+" "+third.Ring.Hull);
            var plan=new HugeFit();
            plan.Give(621,648,552);
            Assert(!plan.Exact(0).HasValue && Json.Encode(third.Report(plan)).Contains("waiting"),"Huge given numbers wait for the HUD");
            plan.Add(third,60000);
            Assert(plan.Exact(0)==621 && plan.Exact(1)==648 && plan.Exact(2)==552 && !plan.OutOfDate,"Huge given numbers fit the dividers");
            plan.Add(hidden,60500);
            Assert(plan.Exact(2)==552,"Huge covered divider keeps the given numbers");
            foreach(var other in new[]{known,plain}){
                var late=new HugeFit();
                late.Give(621,648,552);late.Add(other,0);
                Assert(late.OutOfDate && Enumerable.Range(0,3).All(i=>!late.Exact(i).HasValue) &&
                    Json.Encode(other.Report(late)).Contains("out_of_date"),"Huge given numbers out of date");
                late.Add(third,500);
                Assert(late.OutOfDate,"Huge out of date stays so");
                late.Give(621,648,552);late.Add(third,1000);
                Assert(late.Exact(2)==552,"Huge numbers given again");
            }
            plan.Give(2415,648,442);plan.Add(hovered,70000);
            Assert(plan.Exact(0)==2415 && !plan.OutOfDate && plan.Exact(2)==442,"Huge given numbers agree with a tooltip");
            plan.Give(4830,1296,884);plan.Add(hovered,70500);
            Assert(plan.OutOfDate && plan.Exact(0)==2415,"Huge tooltip outweighs given numbers of the same proportion");
            // Another hull: 607, 379 and 232 HP, and a capacitor of four spokes for
            // 210 GJ. The capsule has four spokes too. This is no capsule.
            var small=read(b=>{Refit(b,186.9,272.0);Respoke(b,Even(4));});
            Assert(small.Vessel=="ship" && small.Charge.Spokes==4 && small.Charge.Cells==28 && small.Charge.Total==28 && small.Charge.Pct==100 && !small.Lit.HasValue &&
                new[]{small.ShieldGauge,small.ArmorGauge,small.HullGauge}.All(v=>v.Pct>=99.5) && small.Arcs.All(a=>a!="unknown"),"Huge ship with four spokes "+small.Charge.Spokes+" "+small.Vessel+" "+small.Charge.Cells+" "+small.Charge.Reason);
            plan.Give(607,379,232);plan.Add(small,80000);
            Assert(plan.Exact(1)==379 && !plan.OutOfDate,"Huge arc law on another hull");
            // A cruiser: 7935, 1440 and 1610 HP, two short layers and a full wheel.
            var cruiser=read(b=>{Refit(b,175.25,212.75);Respoke(b,Even(24));});
            Assert(cruiser.Vessel=="ship" && cruiser.Charge.Cells==168 && Math.Abs(cruiser.Ring.Shield.Value-190.5)<.5 && Math.Abs(cruiser.Ring.Armor.Value-34.6)<.5 &&
                Math.Abs(cruiser.Ring.Hull.Value-38.8)<.5 && new[]{cruiser.ShieldGauge,cruiser.ArmorGauge,cruiser.HullGauge}.All(v=>v.Pct>=99.5),
                "Huge cruiser "+cruiser.Vessel+" "+cruiser.Charge.Cells+" "+cruiser.Ring.Shield+" "+cruiser.Ring.Armor+" "+cruiser.Ring.Hull);
            plan.Give(7935,1440,1610);plan.Add(cruiser,90000);
            Assert(plan.Exact(0)==7935 && !plan.OutOfDate,"Huge arc law on a cruiser");
            var hit=read(b=>{Refit(b,175.25,212.75);LoseArc(b,0,214.3+.7*190.51-360);});
            Assert(Math.Abs(hit.ShieldGauge.Pct.Value-70)<=hit.ShieldGauge.Precision.Value+.7,"Huge cruiser shield read "+hit.ShieldGauge.Pct);
            // Not even the arcs of the capsule make one while a module is in sight.
            var twin=read(b=>{Refit(b,241.9,359.1);Respoke(b,Even(4));});
            Assert(twin.Ring.Pod && twin.Vessel=="ship" && twin.ShieldGauge.Pct>=99.5,"Huge ship with the arcs of a capsule");
            // Without wheel, slots and known arcs nobody can tell. The layers stay.
            var bare=read(b=>{Refit(b,186.9,272.0);Respoke(b,Even(4));cover(b,new Rectangle(950,805,260,165),Color.Black);});
            Assert(bare.Vessel==null && bare.ShieldGauge.Pct>=99.5 && bare.Charge.Cells==28,"Huge unnamed vessel keeps its layers");
            // Tooltips that break the proportion leave no estimate.
            fit.Add(hovered,21000);
            fit.Add(read(b=>{Refit(b,169.8,221.5);WriteTooltip(b,new PointF(925.5f,851.3f),"900/900");}),21500);
            Assert(fit.Exact(0)==2415 && fit.Exact(1)==900 && !fit.Estimate(2).HasValue,"Huge broken proportion gives no estimate");
            // The scene around the dial is not part of it.
            var nebula=read(b=>{
                Refit(b,169.8,221.5);
                for(int y=790;y<985;y++)for(int x=750;x<890;x++)if(Math.Sqrt(Square(x-844.5)+Square(y-888.4))>84)b.SetPixel(x,y,Color.FromArgb(150-(x+y)%40,140-(x+y)%40,120));
            });
            Assert(nebula.ShieldGauge.Pct>=99.5 && nebula.Ring!=null && nebula.Vessel=="ship","Huge other fit on a bright scene");
        }
        static double Square(double v){return v*v;}
        static void HugeTelemetry(){
            HugeShield();
            HugeFits();
            HugeDying();
            HugeCapacitorCells();
            HugeSlots();
            HugeMwd();
            HugeCloak();
            HugeCommands();
            using(var frame=HugeFrame(HugeDir+"samples/G-hud.png")){
                var h=ShipHud.Read(frame,p,960,907,120);
                Assert(IsPassive(h) && h.Huge.ShieldArc==100 && h.Huge.Lit==64 &&
                       h.CenterX==845 && h.CenterY==888,"Huge separate from trusted readings");
                Assert(ShipHud.Read(frame,p,960,907,96).Huge==null,"Huge rejects mismatched DPI");
                var keys=PilotChannel.AstraKeys();
                var fit=Json.Parse(Json.Encode(keys.Keyboard.Fit(h))).AsMap();
                Assert(fit.Str("status")=="guarded" && fit.Str("mwd")=="recheck" && fit.Str("cloak")=="verify_binding" &&
                    h.Huge.IconState(h.Huge.CloakSlot)=="active","Huge independent fit, working cloak on a recorded frame");
                // Raw pictures over a light nebula. The cloak works on every one of them.
                foreach(string name in "J P00 P01 P02 P03 P04 P05 P06 P09".Split(' '))
                using(var other=HugeFrame(HugeDir+"samples/"+name+"-hud.png")){
                    var seen=ShipHud.Read(other,p,960,907,120).Huge;
                    if(seen.CloakSlot.Name!="upper-2" || seen.IconState(seen.CloakSlot)!="active")throw new Exception("cloak on "+name);
                }
                var journal=new ShipEvents();
                journal.Add(h,0,p);journal.Add(h,200,p);
                Assert(journal.Snapshot(p,200,null,false).Get("hugeHud")!=null &&
                       journal.Snapshot(p,1001,null,false).Get("hugeHud")==null &&
                       journal.Snapshot(p,201,"paused",false).Get("hugeHud")==null,"Huge freshness and pause");
                using(var shifted=new Bitmap(1920,1008)){
                    using(var g=Graphics.FromImage(shifted))g.DrawImage(frame,20,0,1920,1008);
                    Assert(ShipHud.Read(shifted,p,960,907,120).Huge==null,"Huge rejects moved HUD");
                }
                var demo=new Demo{Width=1920,Height=1008,TestDpi=120};
                demo.TestDraw=(g,n)=>g.DrawImage(frame,0,0,1920,1008);
                demo.TestHudRegion=box=>frame.Clone(box,frame.PixelFormat);
                service=new Server("mouse",new Session("mouse",demo,true,keys,true));
                int observations=0;
                service.SensorSink=(key,data,state,age)=>{
                    if(key=="hud" && data!=null && Json.Parse(Json.Encode(data)).AsMap().Get("hugeHud")!=null)
                        Interlocked.Increment(ref observations);
                };
                Call("screenshot",new Map{{"regions",new object[]{new Map{{"name","Ship"},{"x",620},{"y",602},{"width",640},{"height",406}}}}},false,2);
                const string tool="ship_telemetry";
                var sample=Call(tool,new Map{{"action","sample"}})["shipTelemetry"].AsMap();
                var info=sample.Get("hugeHud").AsMap();
                var modules=info.Get("modules").AsMap();
                Assert(modules.Get("mwd").AsMap().Str("slot")=="middle-1" &&
                    modules.Get("cloak").AsMap().Str("slot")=="upper-2" &&
                    sample.Str("mwd")=="unknown" && sample.Str("cloak")=="unknown",
                    "Huge MCP reports icon evidence separately from activity");
                Assert((bool)info["observationOnly"] && Equals(info["shieldArcWhitePct"],100) &&
                    Equals(info["capacitorLit"],64) && Equals(info["capacitorProbes"],64) &&
                    sample["shieldPct"]==null && sample["capacitorPct"]==null &&
                    Equals(sample["reason"],ShipHud.HugeReason),"Huge MCP sample");
                Call(tool,new Map{{"action","inspect"},{"indicator","gauges"}},false,2);
                Call(tool,new Map{{"action","start"},{"fps",5}});
                Thread.Sleep(510);
                var end=Call(tool,new Map{{"action","stop"}})["shipTelemetry"].AsMap();
                Assert((int)end["regionSamples"]>0 && (int)end["regionRejects"]==0 &&
                       observations>=4 && ((object[])end["alerts"]).Length==0 &&
                       Json.Encode(end.Get("hugeHud"))==Json.Encode(info),"Huge background region, bus and stop");
                // A missing module must not disable a verified navigation shortcut.
                var allowed=Call("get_window",new Map()).Items("allowedKeys",128);
                Assert(allowed.Contains("Ctrl+Space") && allowed.Contains("Alt+F1") &&
                    Enumerable.Range(1,8).All(i=>allowed.Contains("Alt+F"+i)==MiddleKeys.Contains("Alt+F"+i)),"Huge pilot key catalog");
                Func<string,Map> command=key=>{
                    var f=Call("screenshot",new Map{{"regions",new object[]{new Map{{"name","Ship"},
                        {"x",620},{"y",602},{"width",640},{"height",406}}}}},false,2);
                    return new Map{{"sessionId",f["sessionId"]},{"sourceFrameId",f["frameId"]},
                        {"operationId","huge-"+f["frameId"]},{"key",key},{"uiReady",true}};
                };
                var masked=command("F2");
                masked["desired"]="active";masked["bindingVerified"]=true;
                var kept=Call("press_key",masked);
                Assert(kept.Str("status")=="already_satisfied" && kept.Str("current")=="active" && Equals(kept["keyEvents"],0),
                    "Huge working cloak needs no key");
                var stop=command("Ctrl+Space");
                stop.Remove("uiReady");
                Assert(Call("press_key",stop,true).Str("reason")=="ui_not_ready","Huge stop requires UI check");
                stop=command("Ctrl+Space");
                stop["waitAfterMs"]=0;
                var sent=Call("press_key",stop,false,2);
                Assert(Equals(sent["keyEvents"],4) && Equals(sent["releaseSucceeded"],true),
                    "Huge Ctrl+Space press and release on virtual device");
            }
        }
        static void HugeReplay(string dir,string csv,bool expectCycle){
            var rows=File.ReadAllLines(csv).Skip(1).ToArray();
            var events=new ShipEvents();
            var regional=new ShipEvents();
            var transitions=new System.Collections.Generic.List<string>();
            var box=Server.HudRegion(1920,1008,p,120);
            var times=new System.Collections.Generic.List<double>();
            int mwd=0,cloak=0;
            foreach(string row in rows){
                var fields=row.Split(',');
                string id=fields[0].PadLeft(6,'0');
                using(var image=HugeFrame(Path.Combine(dir,id+"-hud.png")))
                using(var part=image.Clone(box,image.PixelFormat)){
                    var watch=Stopwatch.StartNew();
                    var full=ShipHud.Read(image,p,960,907,120);
                    watch.Stop();
                    times.Add(watch.Elapsed.TotalMilliseconds);
                    var crop=ShipHud.ReadArea(part,p,960-box.X,907-box.Y,120,box,image.Size);
                    if(full.Huge!=null){
                        var m=full.Huge.MwdSlot;var c=full.Huge.CloakSlot;
                        if((m.Name!=null && m.Name!="middle-1") || (c.Name!=null && c.Name!="upper-2"))
                            throw new Exception("Unexpected slot on fixed layout "+id);
                        if(m.Name!=null)mwd++;
                        if(c.Name!=null)cloak++;
                    }
                    // The table left the top arc blank where the pixel count failed.
                    // The measured line may fill such a row, never change a value.
                    bool filled=full.Huge!=null && fields[8]=="" && fields[3]=="unknown" &&
                        full.Huge.ShieldArc.HasValue && full.Huge.ShieldGauge.ArcPct.HasValue;
                    if(filled){
                        string near=rows.Take(Array.IndexOf(rows,row)).Select(x=>x.Split(',')[8]).Last(x=>x!="");
                        if(Math.Abs(full.Huge.ShieldArc.Value-double.Parse(near,System.Globalization.CultureInfo.InvariantCulture))>4)
                            throw new Exception("Huge replay filled value "+id);
                        fields[8]=full.Huge.ShieldArc.Value.ToString("F1",System.Globalization.CultureInfo.InvariantCulture);
                        fields[3]=full.Huge.Arcs[0];
                    }
                    if(!IsPassive(full) || !IsPassive(crop) ||
                        Json.Encode(full.Huge.Report())!=Json.Encode(crop.Huge.Report()) ||
                        (full.Huge.ShieldArc.HasValue?full.Huge.ShieldArc.Value.ToString("F1",System.Globalization.CultureInfo.InvariantCulture):"")!=fields[8] ||
                        full.Huge.Lit.ToString()!=fields[6] || string.Join(",",full.Huge.Arcs)!=string.Join(",",fields.Skip(3).Take(3)) ||
                        full.CenterX!=620+int.Parse(fields[9]) || full.CenterY!=602+int.Parse(fields[10]))
                        throw new Exception("Huge replay "+id);
                    events.Add(full,long.Parse(fields[1]),p);
                    regional.Add(crop,long.Parse(fields[1]),p);
                    if(events.MwdReading!=regional.MwdReading || events.CloakReading!=regional.CloakReading ||
                        !events.Changes().Select(e=>e.Str("event")).SequenceEqual(regional.Changes().Select(e=>e.Str("event"))))
                        throw new Exception("Huge region transition mismatch "+id);
                    foreach(var change in events.Changes()){
                        transitions.Add(change.Str("event"));
                        Console.WriteLine("Frame "+id+" "+change.Str("event"));
                    }
                }
            }
            times.Sort();
            Assert(mwd>0 && cloak>0,"Huge fixed layout matches: MWD "+mwd+"/"+times.Count+
                ", cloak "+cloak+"/"+times.Count+", no incorrect slot");
            string[] expected=expectCycle?new[]{"CLOAK_OFF","MWD_ON","MWD_DEACTIVATING","MWD_OFF"}:new string[0];
            Assert(times.Count>0 && transitions.SequenceEqual(expected),
                "Huge full/region "+times.Count+" frames with expected transitions, p50="+times[times.Count/2].ToString("F2")+
                " ms p95="+times[(int)Math.Ceiling(times.Count*.95)-1].ToString("F2")+" ms");
        }
#if COMBAT_REFLEX
        internal static void HugeBlocked(){
            using(var frame=HugeFrame(HugeDir+"samples/G-hud.png")){
                var vision=new CombatVision("Sansha's Servant","test",s=>{},true);
                Assert(vision.Read(frame)==null && vision.Reason==ShipHud.HugeReason,"Huge blocks live band before target choice");
            }
        }
#endif
        static void Mcp()
        {
            DScanFixture.LoseFocusAfterTwo=false;
            var demo=new Demo();
            demo.TestDraw=(g,n)=>Paint(g,640,923,100);
            var session=new Session("mouse",demo,true,PilotChannel.AstraKeys(),true);
            service=new Server("mouse",session);
            int samplesOnBus=0,stopsOnBus=0;
            service.SensorSink=(source,data,state,age)=>{
                if(source!="hud")return;
                if(data==null)stopsOnBus++;
                else if(Equals(Json.Parse(Json.Encode(data)).AsMap().Get("armorPct"),100))samplesOnBus++;
            };
            const string tool="ship_telemetry";
            var start=new Map{{"action","start"},{"fps",10}};
            Assert(Call(tool,start,true).Str("reason")=="screenshot_required","cannot bind a new input source");
            var crop=new Map{{"regions",new object[]{new Map{{"name","Icon"},{"x",0},{"y",0},{"width",100},{"height",200}}}}};
            var frame=Call("screenshot",crop,false,2);
            demo.TestHudRegion=box=>{
                var b=new Bitmap(box.Width,box.Height);
                using(var g=Graphics.FromImage(b))Paint(g,640-box.X,923-box.Y,100);
                return b;
            };
            Assert(!frame.ContainsKey("shipTelemetry"),"opt in only");
            Assert(Call(tool,new Map{{"action","sample"}}).Str("status")=="sample" && !service.Monitoring,"single sample");
            Assert(Call(tool,new Map{{"action","start"},{"fps",11}},true).Str("reason")=="invalid_fps","fps bound");
            Call(tool,new Map{{"action","start"}});
            Call(tool,new Map{{"action","watch"},{"expectCloak",true}});
            Thread.Sleep(470);
            var end=Call(tool,new Map{{"action","stop"}});
            var before=end["shipTelemetry"].AsMap();
            Assert(samplesOnBus>=2 && stopsOnBus>0,"HUD telemetry reaches the local bus and stops");
            service.SensorSink=(source,data,state,age)=>{throw new InvalidOperationException("observer disconnected");};
            Assert(!service.Monitoring && (int)before["samples"]>=2 && (int)before["targetFps"]==5 && (int)before["regionSamples"]>0 &&
                (bool)before["expectCloak"] && !Call("get_window",new Map()).ContainsKey("shipTelemetry"),"watch, 5 fps, explicit stop");
            demo.TestHudRegion=box=>new Bitmap(box.Width,box.Height);
            demo.TestPrintRegion=box=>{
                var b=new Bitmap(box.Width,box.Height);
                using(var g=Graphics.FromImage(b))Paint(g,640-box.X,923-box.Y,100);
                return b;
            };
            Call(tool,start);
            Thread.Sleep(460);
            var print=Call(tool,new Map{{"action","stop"}})["shipTelemetry"].AsMap();
            Assert(service.SensorSink==null,"failed observer detached without breaking telemetry");
            Assert((int)print["printRegionSamples"]>=2 && (int)print["fallbackSamples"]==0 &&
                print.Str("lastRegionFailure")=="empty_region" && (int)print["armorPct"]==100,"empty GDI to printRegion");
            int seq=0;
            demo.TestPrintRegion=box=>{
                int tick=Interlocked.Increment(ref seq);
                var b=new Bitmap(box.Width,box.Height);
                int x=640-box.X,y=923-box.Y;
                using(var g=Graphics.FromImage(b)){
                    Paint(g,x,y,100);
                    if(tick>=3 && tick<10){
                        using(var pen=new Pen(tick<6?Color.LimeGreen:Color.Red,5))
                            g.DrawEllipse(pen,x+p.Mwd.X-23,y+p.Mwd.Y-23,46,46);
                    }
                    if(tick>=12 && tick<18){
                        using(var pen=new Pen(Color.LimeGreen,5))
                            g.DrawEllipse(pen,x+p.Cloak.X-23,y+p.Cloak.Y-23,46,46);
                    }
                }
                return b;
            };
            Call(tool,start);
            Assert(SpinWait.SpinUntil(()=>Volatile.Read(ref seq)>=27,5500),"timer delivered simulated cycle");
            var received=Call("get_window",new Map())["shipTelemetry"].AsMap().Items("events",8);
            var journal=Call(tool,new Map{{"action","status"}})["shipTelemetry"].AsMap();
            var stopped=Call(tool,new Map{{"action","stop"}})["shipTelemetry"].AsMap();
            var names=String.Join(",",received.Select(e=>e.AsMap().Str("event")));
            Assert(names=="MWD_ON,MWD_DEACTIVATING,CLOAK_ON,MWD_OFF,CLOAK_OFF" && !journal.ContainsKey("events") &&
                journal.Items("history",8).Length==5 && stopped.Items("history",8).Length==5,"MCP timer history after delivery "+names);
            demo.TestPrintRegion=null;
            // Model the measured 294ms full capture. A slower fallback must
            // neither wait for the next 200ms grid slot nor overlap reads.
            var starts=new System.Collections.Generic.List<long>();
            var clock=Stopwatch.StartNew();
            demo.TestDraw=(g,n)=>{starts.Add(clock.ElapsedMilliseconds);Thread.Sleep(294);Paint(g,640,923,100);};
            Call(tool,new Map{{"action","start"}});
            Thread.Sleep(1050);
            var slow=Call(tool,new Map{{"action","stop"}})["shipTelemetry"].AsMap();
            var gaps=starts.Skip(2).Select((t,i)=>t-starts[i+1]).ToArray();
            Assert(gaps.Length>=1 && gaps.Min()>=294 && (int)slow["overruns"]>=2 && (int)slow["regionSamples"]==0,
                "294ms fallback, sequential starts ms "+String.Join(",",gaps));
            demo.TestDraw=(g,n)=>Paint(g,640,923,100);
            Assert(Call(tool,start).Str("status")=="running","monitor start");
            Thread.Sleep(550);
            var detail=Call(tool,new Map{{"action","status"}})["shipTelemetry"].AsMap();
            Assert((int)detail["samples"]>=3 && Equals(detail["armorPct"],100) && (int)detail["fallbackSamples"]>=2 &&
                (int)detail["regionSamples"]==0,"empty region fallback "+Json.Encode(detail));
            var inspect=Call(tool,new Map{{"action","inspect"},{"indicator","cloak"}},false,2);
            Assert(!inspect.ContainsKey("frameId") && Equals(inspect["inputEvents"],0),"inspect sends no input, no source");
            var w=Call("get_window",new Map());
            Assert(w.ContainsKey("shipTelemetry") && (int)w["window"].AsMap()["simulation"].AsMap()["clicks"]==0,"compact telemetry, no autonomous click");
            var a=new Map(crop){{"sessionId",session.Id},{"sourceFrameId",frame["frameId"]},{"x",30},{"y",160},{"durationMs",0},{"waitAfterMs",30}};
            var hover=Call("hover",a,false,2);
            Assert(hover.ContainsKey("shipTelemetry") && (int)hover["frameId"]==(int)frame["frameId"]+1,"timer preserves original source and response");
            Assert(Call("hover",a,true).ContainsKey("shipTelemetry"),"failed replay stays rejected");
            demo.LoseFocus=true;
            Thread.Sleep(340);
            var paused=Call(tool,new Map{{"action","status"}},true);
            Assert(!service.Monitoring && session.LostControl && paused.Str("reason")=="order_revoked","focus loss stops monitor and revokes managed channel");
            service.Retire();
            Assert(!service.Monitoring,"retired");
        }
        static Map MixedCall(string tool,Map args)
        {
            var result=Json.Parse(Json.Encode(service.SimulatedMouseCall(tool,args))).AsMap();
            var meta=Json.Parse((string)result.Items("content",12)[0].AsMap()["text"]).AsMap();
            if(!Equals(result.Get("isError"),false))throw new Exception(tool+" "+Json.Encode(meta));
            return meta;
        }

        // Simulate the measured order of magnitude of the two capture paths.
        // The waits model a busy capture device, not CPU use or actual EVE FPS.
        static void Mixed(bool keyboard=false,bool observe=true)
        {
            DScanFixture.LoseFocusAfterTwo=false;
            var demo=new Demo();
            var session=new Session("mouse",demo,true,PilotChannel.AstraKeys(),true);
            service=new Server("mouse",session);
            var box=Server.HudRegion(1280,1024,p);
            int scanUpdates=0,hudUpdates=0;
            if(observe)service.SensorSink=(source,payload,key,age)=>{
                if(payload==null)return;
                if(source=="scan")Interlocked.Increment(ref scanUpdates);
                if(source=="hud")Interlocked.Increment(ref hudUpdates);
            };
            var crop=new Map{{"regions",new object[]{new Map{{"name","Icon"},{"x",0},{"y",0},{"width",160},{"height",170}}}}};
            int clicks=0,presses=0,toggles=0;
            demo.AfterEffect=(kind,code)=>{
                if(kind=="key.down" && code==112 && demo.Held(18))toggles++;
                if(kind=="button.down")Interlocked.Increment(ref clicks);
                if(kind=="key.down" && code==86)Interlocked.Increment(ref presses);
            };
            using(var hud=new Bitmap(box.Width,box.Height)){
                using(var g=Graphics.FromImage(hud))Paint(g,640-box.X,923-box.Y,100);
                Action<Graphics> draw=g=>{
                    g.DrawImageUnscaled(hud,0,0);
                    if(toggles%2==1)using(var pen=new Pen(Color.LimeGreen,5))
                        g.DrawEllipse(pen,640-box.X+p.Mwd.X-23,923-box.Y-23,46,46);
                };
                demo.TestDraw=(g,n)=>{Thread.Sleep(210);g.TranslateTransform(box.X,box.Y);draw(g);};
                demo.TestPrintRegion=area=>{
                    Thread.Sleep(63);
                    var b=new Bitmap(hud.Width,hud.Height);
                    using(var g=Graphics.FromImage(b))draw(g);
                    return b;
                };
                try{
                    MixedCall("screenshot",crop);
                    var preview=MixedCall("dscan",new Map{{"action","preview"},{"x",20},{"y",780},{"width",480},{"height",240}});
                    MixedCall("ship_telemetry",new Map{{"action","start"},{"fps",10}});
                    // D-Scan and HUD timers have commensurate periods. Probe
                    // contention 25ms into a nominal 63ms HUD read.
                    Thread.Sleep(25);
                    MixedCall("dscan",new Map{{"action","start"},{"previewId",preview["previewId"]},{"intervalSeconds",5}});
                    if(keyboard){
                        var blocked=Call("press_key",new Map{{"key","Ctrl+B"},{"uiReady",true}},true);
                        Assert(blocked.Str("reason")=="stop_dscan_first","block bookmark shortcut during D-Scan");
                    }
                    var clock=Stopwatch.StartNew();
                    for(int i=0;i<6;i++){
                        int due=(keyboard?850:1450)+2500*i;
                        Thread.Sleep(Math.Max(0,due-(int)clock.ElapsedMilliseconds));
                        var frame=MixedCall("screenshot",crop);
                        if(keyboard){
                            string goal=i%2==0?"active":"inactive";
                            var module=MixedCall("press_key",new Map{{"sessionId",session.Id},{"sourceFrameId",frame["frameId"]},
                                {"module","mwd"},{"desired",goal},{"uiReady",true},{"operationId","toggle-"+i}});
                            bool pending=goal=="inactive" && module.Str("status")=="pending";
                            Assert((pending || module.Str("status")=="confirmed") && Equals(module["imageBytes"],0) &&
                                module["shipTelemetry"].AsMap().Str("mwd")==module.Str("current"),"local MWD "+goal+" with HUD + D-Scan");
                            if(pending){
                                Thread.Sleep(980);
                                var status=MixedCall("ship_telemetry",new Map{{"action","status"}});
                                Assert(status["shipTelemetry"].AsMap().Str("mwd")=="inactive","OFF settled without another press");
                            }
                            continue;
                        }
                        var click=new Map(crop){{"sessionId",session.Id},{"sourceFrameId",frame["frameId"]},
                            {"x",55+5*i},{"y",65},{"kind","left"},{"operationId","mixed-"+i}};
                        var result=MixedCall("click",click);
                        if(!Equals(result.Get("inputCompleted"),true))throw new Exception("unconfirmed simulated click");
                    }
                    Thread.Sleep(Math.Max(0,16600-(int)clock.ElapsedMilliseconds));
                    var scan=MixedCall("dscan",new Map{{"action","status"}})["dscan"].AsMap();
                    MixedCall("dscan",new Map{{"action","stop"}});
                    var end=MixedCall("ship_telemetry",new Map{{"action","stop"}})["shipTelemetry"].AsMap();
                    Console.WriteLine("D-Scan {0}, missed {1}, virtual V {2}, clicks {3}, HUD {4:F2} Hz, HUD waits {5}",
                        scan["scanId"],scan["missed"],presses,clicks,1000.0*(int)end["samples"]/(int)end["elapsedMs"],scan["hudWaits"]);
                    Console.WriteLine(Json.Encode(end));
                    Assert(clicks==(keyboard?0:6) && toggles==(keyboard?6:0) && presses==(int)scan["scanId"] &&
                        !demo.Held(86) && !demo.Held(18) && !demo.Held(112) && !service.Monitoring,
                        "simulated input count, V released, timers stopped");
                    Assert(presses==3 && Equals(scan["missed"],0),"three D-Scan ticks despite simultaneous HUD timer");
                    if(observe)Assert(scanUpdates==3 && hudUpdates>0,"combined D-Scan and HUD sensor feed");
                }finally{service.Retire();}
            }
        }

        // Replay local Mouse archives through the actual preview/start guards.
        // The simulator is smaller than the physical display, but both panels
        // fit at their original client coordinates without any rescaling.
        static void ScanField()
        {
            const string folder="bin/dscan-field/";
            var demo=new Demo();
            service=new Server("mouse",new Session("mouse",demo,true,PilotChannel.AstraKeys(),true));
            int effects=0;
            demo.AfterEffect=(kind,code)=>Interlocked.Increment(ref effects);
            try{
                foreach(string file in new[]{"34-400.jpg","49-396.jpg","18-full.jpg"})
                using(var original=new Bitmap(folder+file)){
                    foreach(var area in new[]{new Rectangle(35,744,400,254),new Rectangle(37,746,396,249)}){
                        if(original.Width!=1920 && original.Size!=area.Size)continue;
                        using(var panel=original.Clone(original.Width==1920?area:new Rectangle(Point.Empty,original.Size),
                            System.Drawing.Imaging.PixelFormat.Format32bppRgb)){
                            // Archived JPEGs carry 120 DPI metadata. Specify both
                            // rectangles in pixels to prevent a second 120 -> 96 conversion.
                            demo.TestDraw=(g,n)=>g.DrawImage(panel,area,0,0,panel.Width,panel.Height,GraphicsUnit.Pixel);
                            var args=new Map{{"action","preview"},{"x",area.X},{"y",area.Y},{"width",area.Width},{"height",area.Height}};
                            var preview=MixedCall("dscan",args);
                            Assert(Equals(preview["headerVerified"],true) && Equals(preview["headerReference"],true) &&
                                Equals(preview["angle360Detected"],true) && Equals(preview["inputEvents"],0),
                                file+" "+area.Width+" preview "+preview.Str("headerMethod")+" / "+preview.Str("angleMethod"));
                            MixedCall("dscan",new Map{{"action","start"},{"previewId",preview["previewId"]},{"profile","site"}});
                            MixedCall("dscan",new Map{{"action","stop"}});
                            var verified=ScanText.Read(panel,false,null,true);
                            var check=ScanText.Read(panel,true,verified.Reference);
                            Assert(check.Angle360 && check.HeaderExcluded && check.Keys.Length==1 &&
                                check.Keys[0]=="Omen Navy Issue","second check and ship type "+check.HeaderMethod);
                            using(var g=Graphics.FromImage(panel))g.FillRectangle(Brushes.Black,0,area.Height-52,area.Width,52);
                            Assert(!ScanText.Read(panel,false,verified.Reference).Angle360,"no reuse of old angle");
                            using(var g=Graphics.FromImage(panel))g.FillRectangle(Brushes.Black,0,0,area.Width,25);
                            var reject=Call("dscan",args,true);
                            Assert(reject.Str("reason")=="dscan_header_missing","no header remains blocked");
                        }
                    }
                }
                Assert(effects==0 && !service.Monitoring,"no keys, gestures or remaining timer");
            }finally{service.Retire();}
        }
        static void Replay(string dir)
        {
            int total=0,recognized=0,matched=0,unknown=0,on=0,off=0,energy=0;
            var time=new Stopwatch();
            foreach(var file in Directory.GetFiles(dir,"*.jpg").OrderBy(s=>s)){
                using(var b=new Bitmap(file)){
                    int x=b.Width==375?170:b.Width==340?140:b.Width/2;
                    int y=b.Height==310?225:b.Height==235?150:b.Height-101;
                    var id=Path.GetFileNameWithoutExtension(file);
                    var fields=id.Split('-');
                    if(fields.Length==3){x=int.Parse(fields[1]);y=int.Parse(fields[2]);}
                    time.Start();
                    bool field=dir.TrimEnd('\\','/').EndsWith("hud-field");
                    bool calibration=dir.TrimEnd('\\','/').EndsWith("hud-calibration");
                    var h=ShipHud.Read(b,p,x,y,field || calibration?120:96);
                    time.Stop();
                    total++;
                    if(h.Visible)recognized++;
                    if(h.Matched)matched++;
                    if(h.Cap.HasValue)energy++;
                    if(calibration){
                        bool red=id.StartsWith("044_") || id.StartsWith("098_");
                        Assert(h.Matched && (h.Mwd=="deactivating")==red,"field "+id+" mwd="+h.Mwd);
                        if(id.StartsWith("093_1") || id.StartsWith("038_0"))Assert(h.Mwd=="active","active MWD");
                    }
                    if(field){
                        if(b.Width==1920)Assert(!h.Visible && !h.Matched,"docked at 120 DPI "+id);
                        else {
                            Assert(h.Visible && h.Shield==100 && h.Armor==100 && h.Hull==100 && h.Scale==.8,
                                "field gauges at 120 DPI "+id);
                            if(b.Width==480)Assert(h.Matched && h.Cap.HasValue && (id.StartsWith("69-")?h.Cap<100:h.Cap==100)
                                && h.Cloak=="inactive" && h.Mwd=="inactive" && h.CenterX==161 && h.CenterY==148,
                                "field modules and capacitor "+id+" "+h.Cap);
                            if(b.Width==480){
                                var region=Server.HudRegion(1920,1008,p);
                                region.Offset(-800,-780);
                                using(var part=b.Clone(region,System.Drawing.Imaging.PixelFormat.Format32bppRgb)){
                                    var measured=ShipHud.Read(part,p,x-region.X,y-region.Y,120);
                                    Assert(measured.Matched && measured.Cap==h.Cap && measured.Cloak==h.Cloak &&
                                        measured.Mwd==h.Mwd && measured.Shield==h.Shield,"field fast region "+id);
                                }
                            }
                        }
                    }
                    if(h.Cloak=="unknown")unknown++;else if(h.Cloak=="active")on++;else off++;
                    if(id=="136-181-229")Assert(h.Mwd=="active" && h.Propulsion.X==283 && h.Cloak=="inactive","fourth slot propulsion, lingering blue badge");
                    if(id=="373-160-222")Assert(h.Shield<95 && h.Cloak=="inactive","shield loss, no false cloak");
                    if(id=="380-160-222")Assert(h.Shield<85 && h.Armor==100 && h.Cloak=="inactive","shield damage only");
                    if(id=="0325-0" || id=="0415-0" || id=="0217-1" || id=="0163-2" || id=="0609-0"){
                        if(id=="0415-0"){
                            var native=ShipHud.Read(b,p,x,y,120);
                            Assert(native.Matched && native.Scale==1 && native.Cloak=="active","native HUD at 120 DPI");
                        }
                        string expected=id=="0163-2"?"unknown":id=="0217-1" || id=="0325-0"?"inactive":"active";
                        Assert(h.Cloak==expected,"archive "+id+" "+h.Cloak+" cap="+h.Cap);
                    }
                }
            }
            Console.WriteLine("Frames {0}, HUD {1}, matched {2}, energy {3}, cloak on/off/unknown {4}/{5}/{6}, analysis mean {7:F2} ms",
                total,recognized,matched,energy,on,off,unknown,time.Elapsed.TotalMilliseconds/Math.Max(1,total));
            Assert(total>0 && matched>0,"replay");
        }
        static void ProfileTest(){
            string yaml=File.ReadAllText(PilotProfile.PathName());
            string fit=File.ReadAllText(KeyboardProfile.PathName());
            Func<string,string,string,KeyBindings> load=(data,hardware,mission)=>
                PilotChannel.ProfileKeys(new PilotProfile(data,file=>hardware,mission));
            var standard=load(yaml,fit,"standard");
            var old=new KeyBindings(new[]{"Alt+C","Alt+P","Ctrl+D"},new[]{"Ctrl"},new CombatProfile(),true,true);
            Assert(standard.Names.SequenceEqual(old.Names) && standard.ClickModifiers.SequenceEqual(old.ClickModifiers)
                && standard.AllowReflex && standard.AllowBookmark,"pilot standard compatibility");
            var navigation=load(yaml,fit,"navigation");
            Assert(navigation.Names.Contains("Ctrl+Space") && !navigation.Names.Contains("Alt+F1") &&
                !navigation.Names.Contains("F") && !navigation.AllowReflex,"navigation excludes drones, modules and reflex");
            var shadow=load(yaml,fit,"shadow-03");
            Assert(shadow.Names.SequenceEqual(new[]{"E"}) && shadow.ClickModifiers.SequenceEqual(new[]{"E"}) &&
                shadow.Combat.Commands.SequenceEqual(new[]{"keep_at_range"}) && !shadow.AllowReflex &&
                !shadow.AllowsPilotTool("type_bookmark") && !shadow.AllowsPilotTool("dscan") &&
                !shadow.AllowsPilotTool("drone") && shadow.Keyboard.Modules.Length==0,"shadow restricted catalog");
            var demo=new Demo();
            int effects=0;
            demo.AfterEffect=(kind,code)=>effects++;
            var session=new Session("mouse",demo,true,shadow,true);
            service=new Server("mouse",session);
            var info=Call("get_window",new Map());
            Assert(info["pilotProfile"].AsMap().Str("mission")=="shadow-03" &&
                info.Items("allowedKeys",64).Length==1,"pilot profile visible in MCP");
            Func<Map> source=()=>{
                var frame=Call("screenshot",new Map(),false,2);
                return new Map{{"sessionId",session.Id},{"sourceFrameId",frame["frameId"]},{"operationId","profile-"+frame["frameId"]}};
            };
            var a=source();a["key"]="W";
            Assert(Call("press_key",a,true).Str("reason")=="unsupported_key","pilot rejects raw key");
            a=source();a["command"]="orbit";
            Assert(Call("shortcut",a,true).Str("reason")=="unbound_shortcut","pilot rejects shortcut");
            a=source();a["kind"]="left";a["x"]=650;a["y"]=450;a["modifier"]="Ctrl";
            Assert(Call("click",a,true).Str("reason")=="unsupported_click_modifier","pilot rejects click modifier");
            a=source();a["module"]="mwd";a["desired"]="active";a["uiReady"]=true;
            Assert(Call("press_key",a,true).Str("reason")=="module_slot_unbound" && effects==0,
                "pilot rejects module by name, no effects");
            a=source();a["command"]="keep_at_range";a["waitAfterMs"]=0;
            Assert(Equals(Call("shortcut",a,false,2)["keyEvents"],2) && effects==2,"pilot permits E on virtual device");
            service.Retire();
            var motion=load(yaml,fit,"motion");
            var arrows=new[]{"Left","Right","Up","Down"};
            Assert(motion.Names.Length==5 && arrows.All(motion.Names.Contains) && motion.Names.Contains("E") &&
                motion.ClickModifiers.SequenceEqual(shadow.ClickModifiers) && !motion.AllowReflex && !motion.AllowBookmark &&
                motion.Keyboard.Modules.Length==0 && motion.Combat.Commands.SequenceEqual(shadow.Combat.Commands),
                "motion permits only arrows and Keep");
            demo=new Demo();
            var events=new System.Collections.Generic.List<string>();
            demo.AfterEffect=(kind,code)=>events.Add(kind+code);
            session=new Session("mouse",demo,true,motion,true);
            service=new Server("mouse",session);
            foreach(string key in arrows){
                a=source();a["key"]=key;a["waitAfterMs"]=0;
                Assert(Equals(Call("press_key",a,false,2)["keyEvents"],2),"motion arrow "+key);
            }
            Assert(string.Join(",",events)=="key.down37,key.up37,key.down39,key.up39,key.down38,key.up38,key.down40,key.up40",
                "motion arrow codes and releases");
            service.Retire();
            Action<string,string,string> reject=(data,hardware,mission)=>{
                bool rejected=false;
                try{load(data,hardware,mission);}
                catch(InvalidDataException){rejected=true;}
                catch(ArgumentException){rejected=true;}
                Assert(rejected,"reject invalid pilot profile "+mission);
            };
            reject(yaml+"\nship: duplicate",fit,null);
            reject(yaml.Replace("keyboard.json","../keyboard.json"),fit,null);
            reject(yaml.Replace("range: [keep_at_range]","range: [Alt+F4]"),fit,null);
            reject(yaml.Replace("range: [keep_at_range]","range: [Alt+F1]"),fit,null);
            reject(yaml.Replace("shadow-03: [range]","shadow-03: [missing]"),fit,null);
            reject(yaml.Replace("mission: standard","mission: shadow-03"),fit,"standard");
            reject(yaml,fit.Replace("Alt+F1","Alt+F4"),null);
            reject(yaml,fit,"missing");
        }
        static void KeySchema(string mission,KeyBindings keys)
        {
            var catalog=Json.Parse(Json.Encode(Tools.List("mouse",bindings:keys,focus:true))).AsMap();
            var tool=catalog.Items("tools",64).Select(t=>t.AsMap()).Single(t=>t.Str("name")=="press_key");
            var schema=tool["inputSchema"].AsMap();
            var props=schema["properties"].AsMap();
            var names=props["key"].AsMap().Items("enum",128).Cast<string>();
            bool modules=mission=="standard", shortcuts=modules || mission=="navigation";
            Assert(Equals(schema["additionalProperties"],false) && names.OrderBy(k=>k).SequenceEqual(keys.Names.OrderBy(k=>k)) &&
                props.ContainsKey("uiReady")==shortcuts && props.ContainsKey("module")==modules &&
                props.ContainsKey("desired")==modules && props.ContainsKey("bindingVerified")==modules,
                mission+" press_key schema follows fitted keys and permissions");
            if(shortcuts){
                var condition=modules?schema["else"].AsMap():schema;
                var shortcut=condition["then"].AsMap();
                var regular=condition["else"].AsMap();
                Assert(Equals(regular["properties"].AsMap()["uiReady"],false) &&
                    shortcut.Items("required",2).Contains("uiReady") && Equals(shortcut["properties"].AsMap()["holdMs"],false) &&
                    Equals(shortcut["properties"].AsMap()["burst"],false) && !props["holdMs"].AsMap().ContainsKey("default"),
                    mission+" schema excludes shortcut timing and ordinary uiReady");
            }
            if(modules){
                var moduleRule=schema["then"].AsMap();
                Assert(moduleRule.Items("required",2).Contains("desired") &&
                    moduleRule["then"].AsMap().Items("required",1).Contains("bindingVerified") &&
                    Equals(moduleRule["properties"].AsMap()["regions"],false) &&
                    moduleRule["properties"].AsMap()["key"].AsMap().Items("enum",12).OrderBy(k=>k).SequenceEqual(keys.Keyboard.SlotKeys().Values.OrderBy(k=>k)),
                    "module schema limits chords, forbids regions and requires candidate confirmation");
            }
            const string common="sessionId sourceFrameId operationId ";
            bool ordinary=false,stop=false,slot=false;
            foreach(var example in schema.Items("examples",64).Select(e=>e.AsMap())){
                if(!common.Trim().Split(' ').All(example.ContainsKey))throw new Exception("incomplete press_key example");
                string key=example.Str("key","");
                if(key!="" && !keys.Names.Contains(key))throw new Exception("unavailable key in "+mission+" example");
                if(example.ContainsKey("module") || keys.Keyboard.SlotKeys().ContainsValue(key)){
                    example.Only(common+"module key uiReady desired bindingVerified");
                    if(!modules || !Equals(example.Get("uiReady"),true) ||
                        (example.ContainsKey("module") && !keys.Keyboard.Modules.Contains(example.Str("module"))) ||
                        !new[]{"active","inactive"}.Contains(example.Str("desired")))throw new Exception("invalid module example");
                    slot=true;
                }else if(new[]{"Ctrl+Space","Ctrl+B","Alt+D","F9","L"}.Contains(key)){
                    example.Only(common+"key uiReady waitAfterMs regions format");
                    if(!Equals(example.Get("uiReady"),true))throw new Exception("missing shortcut confirmation");
                    stop|=key=="Ctrl+Space";
                }else{
                    example.Only(common+"key holdMs waitAfterMs regions format burst");
                    if(key=="")throw new Exception("missing ordinary key");
                    ordinary=true;
                }
            }
            string help=((string)tool["description"]).ToLowerInvariant();
            Assert(ordinary && stop==shortcuts && slot==modules && help.Contains("ordinary") &&
                (!shortcuts || help.Contains("shortcut")) && (!modules || help.Contains("module")),
                mission+" describes and exemplifies available press_key variants");
        }
        static void KeyRefusals(Session session,Func<Map,Map> request,System.Collections.Generic.List<string> events)
        {
            const string marker="private-test-marker";
            string dir=Path.Combine(Path.GetTempPath(),"eveos-key-"+Guid.NewGuid().ToString("N"));
            string file=Path.Combine(dir,ErrorLog.FileName);
            int rejected=0;
            try{
                using(var log=new DebugLog(session,dir,errorsOnly:true)){
                    Action<Map,string,string,string> reject=(a,variant,field,reason)=>{
                        var trace=log.Begin("press_key",a,Stopwatch.GetTimestamp());
                        var reply=Json.Parse(Json.Encode(service.SimulatedMouseCall("press_key",a,trace))).AsMap();
                        var r=Json.Parse((string)reply.Items("content",1)[0].AsMap()["text"]).AsMap();
                        trace.Delivery="local";
                        trace.Finish();
                        string detail=reason=="unexpected_field"?"unexpectedField":"missingField";
                        Assert(Equals(reply["isError"],true) && r.Str("status")=="rejected" && r.Str("reason")==reason &&
                            trace.Reason==reason && r.Str("keyVariant")==variant && trace.Fields.Str("keyVariant")==variant &&
                            (field==null || (Equals(r.Get(detail),field) && Equals(trace.Fields.Get(detail),field))) &&
                            !Json.Encode(new {r,trace.Fields}).Contains(marker) && Equals(r["inputEvents"],0) &&
                            Equals(r["keyEvents"],0) && events.Count==0,variant+" refuses "+(field??"private field")+" "+reason);
                        rejected++;
                    };
                    var left=request(new Map{{"key","Left"},{"holdMs",180},{"uiReady",true}});
                    reject(left,"ordinary","uiReady","unexpected_field");
                    left.Remove("uiReady");left["operationId"]="fresh-operation";
                    Assert(Call("press_key",left,true).Str("reason")=="stale_frame" && events.Count==0,
                        "a rejected key consumes its matching source even with a different operation ID");
                    reject(request(new Map{{"key","Down"},{"uiReady",false}}),"ordinary","uiReady","unexpected_field");
                    reject(request(new Map{{"key","Right"},{marker,marker}}),"ordinary",null,"unexpected_field");
                    reject(request(new Map()),"ordinary","key","invalid_key");
                    var noId=request(new Map{{"key","Up"}});
                    noId.Remove("operationId");
                    reject(noId,"ordinary","operationId","invalid_operationId");
                    noId.Add("operationId","new-id");
                    Assert(Call("press_key",noId,true).Str("reason")=="stale_frame","missing operation consumes matching source");
                    reject(request(new Map{{"key","Ctrl+Space"}}),"shortcut","uiReady","ui_not_ready");
                    var forbidden=new Map{{"holdMs",270},{"burst",new Map{{"fps",1}}},{"waitAfterMs",0},
                        {"regions",new object[]{new Map{{"name",marker},{"x",0},{"y",0},{"width",10},{"height",10}}}},{"format","png"}};
                    foreach(var extra in forbidden){
                        if(extra.Key=="holdMs" || extra.Key=="burst")
                            reject(request(new Map{{"key","Ctrl+Space"},{"uiReady",true},{extra.Key,extra.Value}}),
                                "shortcut",extra.Key,"unexpected_field");
                        reject(request(new Map{{"module","mwd"},{"desired","active"},{"uiReady",true},{extra.Key,extra.Value}}),
                            "module",extra.Key,"unexpected_field");
                    }
                    reject(request(new Map{{"module","mwd"},{"desired","active"}}),"module","uiReady","ui_not_ready");
                    reject(request(new Map{{"key","Alt+F1"},{"uiReady",true}}),"module","desired","invalid_desired");
                    reject(request(new Map{{"module","cloak"},{"uiReady",true},{"desired","active"}}),
                        "module","bindingVerified","verify_module_binding");
                }
                string raw=File.ReadAllText(file);
                var errors=File.ReadAllLines(file).Select(line=>Json.Parse(line).AsMap()).ToArray();
                Assert(errors.Length==rejected && errors.All(e=>e.Str("tool")=="press_key" && Equals(e["keyEvents"],0) &&
                    Equals(e["inputAttempts"],0) && e.Get("keyVariant")!=null && !e.ContainsKey("holdMs")) &&
                    errors.Any(e=>e.Str("keyVariant")=="ordinary" && Equals(e.Get("unexpectedField"),"uiReady")) &&
                    errors.Any(e=>e.Str("keyVariant")=="shortcut" && Equals(e.Get("unexpectedField"),"holdMs")) &&
                    errors.Any(e=>e.Str("keyVariant")=="module" && Equals(e.Get("missingField"),"desired")) &&
                    !raw.Contains(marker) && !raw.Contains(session.Id),"error.log keeps variant and field without private arguments");
            }finally{
                File.Delete(file);
                if(Directory.Exists(dir))Directory.Delete(dir);
            }
        }
        static void ManualFlight()
        {
            foreach(var mission in new[]{"standard","motion","navigation","shadow-03"}){
                var keys=PilotChannel.ProfileKeys(PilotProfile.Load(mission));
                int captures=0,inputs=0;
                var demo=new Demo{Width=1920,Height=1008,TestDpi=120};
                demo.TestDraw=(g,n)=>{captures++;PaintHuge(g,"idle","idle");};
                demo.AfterEffect=(kind,code)=>inputs++;
                var session=new Session("mouse",demo,true,keys,true);
                service=new Server("mouse",session);
                var window=Call("get_window",new Map());
                var info=window.Get("manualFlight");
                bool steer=mission!="shadow-03";
                Assert((info!=null)==steer && keys.PressKeys.Description().Contains("Arrows steer")==steer &&
                    Json.Encode(info)==Json.Encode(keys.PressKeys.ManualFlight) && captures==0,mission+" steering matches key catalog");
                if(steer){
                    var manual=info.AsMap();
                    Assert(manual.Items("steeringKeys",4).Cast<string>().OrderBy(k=>k).SequenceEqual(new[]{"Down","Left","Right","Up"}) &&
                        manual.ContainsKey("startFromRestKey") && manual["startFromRestKey"]==null &&
                        Equals(manual["mwdMapped"],mission=="standard") &&
                        Equals(manual["stopKey"],mission=="motion"?null:"Ctrl+Space"),mission+" stop, propulsion and manual start are distinct");
                }
                var full=Call("screenshot",new Map(),false,2);
                Assert(full.ContainsKey("ownSpeedDisplay")==steer && inputs==0 && captures==1,mission+" reuse source image without input");
                if(mission=="standard"){
                    var hint=full["ownSpeedDisplay"].AsMap();
                    var region=hint["region"].AsMap();
                    Assert(Equals(hint["imageIndex"],0) && !hint.ContainsKey("speed") &&
                        (int)region["x"]<=712 && (int)region["y"]<=936 &&
                        (int)region["x"]+(int)region["width"]>=753 &&
                        (int)region["y"]+(int)region["height"]>=978,"Huge speed display covers digits and units without inferring motion");
                    var cut=new Map(region);
                    cut["name"]="partial";
                    cut["width"]=(int)region["width"]-1;
                    var partial=Call("screenshot",new Map{{"regions",new[]{cut}}},false,2);
                    Assert(partial["ownSpeedDisplay"].AsMap()["imageIndex"]==null && captures==2,
                        "partial crop locates display but gives no image index");
                    var wide=new Map{{"name","wide"},{"x",600},{"y",800},{"width",500},{"height",208}};
                    var selected=Call("screenshot",new Map{{"regions",new[]{cut,wide,region}}},false,4);
                    Assert(Equals(selected["ownSpeedDisplay"].AsMap()["imageIndex"],2) && captures==3,
                        "prefer smallest complete crop and preserve image order");
                    var trace=new CallTrace(null,1,Stopwatch.GetTimestamp());
                    trace.Start("ship_telemetry",new Map());
                    var bad=Json.Parse(Json.Encode(service.SimulatedMouseCall("ship_telemetry",new Map(),trace))).AsMap();
                    var failure=Json.Parse((string)bad.Items("content",1)[0].AsMap()["text"]).AsMap();
                    Assert(Equals(bad["isError"],true) && failure.Str("reason")=="invalid_action" &&
                        trace.Reason=="invalid_action" && CallTrace.SafeReason("private-action")==null && inputs==0,
                        "missing action has same bounded reason in telemetry and diagnostics");
                    foreach(string speed in new[]{"0.0","307"}){
                        demo.TestDraw=(g,n)=>{
                            PaintHuge(g,"idle","idle");
                            g.DrawString(speed,SystemFonts.DefaultFont,Brushes.White,715,937);
                        };
                        var seen=Call("screenshot",new Map(),false,2);
                        var key=new Map{{"sessionId",session.Id},{"sourceFrameId",seen["frameId"]},
                            {"operationId","manual-"+seen["frameId"]},{"key","Right"},{"holdMs",50},{"waitAfterMs",0}};
                        int prior=inputs;
                        var effect=Call("press_key",key,false,2);
                        Assert(seen.ContainsKey("ownSpeedDisplay") && inputs-prior==2 &&
                            Equals(effect["releaseSucceeded"],true) && Equals(effect["inputCompleted"],true) &&
                            Equals(effect["visualConfirmed"],false) && effect.Str("visualStatus")=="not_checked",
                            "Right releases once without claiming a turn at displayed speed "+speed);
                    }
                    demo.TestDpi=96;
                    Assert(!Call("screenshot",new Map(),false,2).ContainsKey("ownSpeedDisplay"),"unsupported DPI removes the speed hint");
                    demo.TestDpi=120;
                    demo.TestDraw=(g,n)=>g.Clear(Color.Black);
                    Assert(!Call("screenshot",new Map(),false,2).ContainsKey("ownSpeedDisplay"),"lost HUD cannot reuse a speed display");
                    session.ShowPressKeys=false;
                    Assert(Call("get_window",new Map()).Get("manualFlight")==null,"no steering advertised when press_key is hidden");
                }
                service.Retire();
            }
        }
        static void KeyContract()
        {
            ManualFlight();
            foreach(string mission in new[]{"standard","motion","navigation","shadow-03"}){
                var keys=PilotChannel.ProfileKeys(PilotProfile.Load(mission));
                KeySchema(mission,keys);
                var demo=new Demo();
                demo.TestDraw=(g,n)=>Paint(g,640,923,100);
                var session=new Session("mouse",demo,true,keys,true);
                service=new Server("mouse",session);
                var events=new System.Collections.Generic.List<string>();
                bool interrupt=false;
                demo.AfterEffect=(kind,code)=>{
                    events.Add(kind+code);
                    if(interrupt && kind=="key.down" && code!=17)demo.LoseFocus=true;
                };
                Func<Map,Map> request=a=>{
                    var frame=Call("screenshot",new Map(),false,2);
                    a.Add("sessionId",session.Id);a.Add("sourceFrameId",frame["frameId"]);
                    a.Add("operationId","key-"+frame["frameId"]);
                    return a;
                };
                if(mission=="standard")KeyRefusals(session,request,events);
                if(mission=="motion" || mission=="shadow-03")
                    Assert(Call("press_key",request(new Map{{"key","Ctrl+Space"}}),true).Str("reason")=="unsupported_key" &&
                        events.Count==0,mission+" cannot issue stop");
                if(mission!="shadow-03"){
                    int code=37;
                    foreach(string key in new[]{"Left","Up","Right","Down"}){
                        events.Clear();
                        var a=request(new Map{{"key",key},{"holdMs",120},{"waitAfterMs",0}});
                        var r=Call("press_key",a,false,2);
                        Assert(Equals(r["holdMs"],120) && (int)r["heldMs"]>=120 && Equals(r["holdCompleted"],true) &&
                            Equals(r["releaseSucceeded"],true) && Equals(r["keyEvents"],2) && !demo.Held(code) &&
                            String.Join(",",events)=="key.down"+code+",key.up"+code,mission+" holds and releases "+key);
                        events.Clear();interrupt=true;
                        var interrupted=Call("press_key",request(new Map{{"key",key},{"holdMs",120}}),true);
                        Assert(interrupted.Str("reason")=="focus_or_geometry_changed" && Equals(interrupted["holdCompleted"],false) &&
                            Equals(interrupted["releaseSucceeded"],true) && !demo.Held(code) &&
                            String.Join(",",events)=="key.down"+code+",key.up"+code,mission+" releases "+key+" on interruption");
                        // A focus loss revokes the channel. Only a new session can test the next key.
                        service.Retire();
                        interrupt=false;demo.LoseFocus=false;
                        session=new Session("mouse",demo,true,keys,true);
                        service=new Server("mouse",session);
                        code++;
                    }
                }
                if(mission=="standard" || mission=="navigation"){
                    const string sequence="key.down17,key.down32,key.up32,key.up17";
                    foreach(bool lost in new[]{false,true}){
                        events.Clear();interrupt=lost;
                        var a=request(new Map{{"key","Ctrl+Space"},{"uiReady",true},{"waitAfterMs",0}});
                        var r=Call("press_key",a,lost,lost?1:2);
                        Assert(Equals(r["holdCompleted"],!lost) && Equals(r["releaseSucceeded"],true) &&
                            Equals(r["keyEvents"],4) && !demo.Held(17) && !demo.Held(32) && String.Join(",",events)==sequence &&
                            (!lost || (r.Str("reason")=="focus_or_geometry_changed" && r.Str("status")=="unconfirmed")),
                            mission+" releases Ctrl+Space exactly once"+(lost?" after focus loss":""));
                    }
                }
                service.Retire();
            }
        }
        static void ClassicCalibration()
        {
            var path=Path.Combine(Path.GetDirectoryName(KeyboardProfile.PathName()),"Astero-317.json");
            var data=Json.Parse(File.ReadAllText(path)).AsMap();
            var positions=data["classicSlots"].AsMap();
            foreach(string invalid in new[]{"upper-1","middle-8"}){
                positions["mwd"]=invalid;
                bool rejected=false;
                try{new HudProfile(data);}
                catch(ArgumentException e){rejected=e.Message=="invalid_classic_slots";}
                Assert(rejected,"classic refuses "+invalid+" calibration for MWD");
            }
            data.Remove("classicSlots");
            var legacy=new HudProfile(data);
            var keyboard=PilotChannel.AstraKeys().Keyboard;
            using(var b=new Bitmap(640,320)){
                using(var g=Graphics.FromImage(b))Paint(g,250,200,100);
                var current=ShipHud.Read(b,p,250,200);
                var observed=keyboard.Fit(current).AsMap();
                Assert(observed.Str("mwdSlot")=="middle-1" && observed.Str("cloakSlot")=="upper-2",
                    "classic reports calibrated positions independently of keyboard bindings");
                var old=ShipHud.Read(b,legacy,250,200);
                var fit=keyboard.Fit(old).AsMap();
                Assert(old.Matched && old.Mwd=="inactive" && old.Cloak=="inactive" &&
                    fit.Str("mwd")=="unbound" && fit.Str("cloak")=="unbound","old profile retains telemetry only");
                foreach(string name in new[]{"mwd","cloak"}){
                    var args=new Map{{"module",name},{"desired","active"},{"bindingVerified",true},
                        {"sessionId","test"},{"sourceFrameId",1},{"operationId","test"}};
                    var order=new Map(args);
                    bool rejected=false;
                    try{keyboard.Prepare(ref order,PressKeyContract.Module,old);}
                    catch(ArgumentException e){rejected=e.Message=="module_slot_unbound";}
                    Assert(rejected,name+" cannot use an uncalibrated profile");
                    var request=keyboard.Prepare(ref args,PressKeyContract.Module,current);
                    Assert(request.State(old)=="unknown",name+" cannot confirm after loss of calibration");
                }
            }
        }
        static void ClassicEffects()
        {
            foreach(string name in new[]{"mwd","cloak"}){
                bool mwd=name=="mwd";
                var target=mwd?p.Mwd:p.Cloak;
                var neighbor=mwd?p.Cloak:p.Mwd;
                var demo=new Demo();
                var session=new Session("mouse",demo,true,PilotChannel.AstraKeys(),true);
                service=new Server("mouse",session);
                string effect=null;
                bool pressed=false;
                int events=0;
                demo.TestDraw=(g,n)=>{
                    Paint(g,640,923,100);
                    if(!pressed)return;
                    if(effect=="lost")g.FillRectangle(Brushes.Black,640+target.X-15,923+target.Y-15,30,30);
                    if(effect=="other" || effect=="active"){
                        var icon=effect=="other"?neighbor:target;
                        using(var pen=new Pen(Color.LimeGreen,5))
                            g.DrawEllipse(pen,640+icon.X-23,923+icon.Y-23,46,46);
                    }
                };
                demo.AfterEffect=(kind,code)=>{
                    events++;
                    if(kind=="key.down" && code==(mwd?112:113))pressed=true;
                };
                try{
                    foreach(string result in new[]{"ignored","other","lost","active"}){
                        pressed=false;events=0;effect=result;
                        bool monitor=result=="active";
                        if(monitor)Call("ship_telemetry",new Map{{"action","start"},{"fps",5}});
                        var frame=Call("screenshot",new Map(),false,2);
                        var order=new Map{{"sessionId",session.Id},{"sourceFrameId",frame["frameId"]},
                            {"operationId","classic-"+result},{"module",name},{"desired","active"},{"uiReady",true}};
                        if(!mwd)order["bindingVerified"]=true;
                        var r=Call("press_key",order);
                        if(monitor)Call("ship_telemetry",new Map{{"action","stop"}});
                        Assert(r.Str("status")==(monitor?"confirmed":"unconfirmed") && pressed &&
                            events==(mwd?4:2),"classic "+name+" "+result+" single gesture"+(monitor?" with monitor":""));
                    }
                }finally{service.Retire();}
            }
        }
        static void ModuleSlots()
        {
            DScanFixture.LoseFocusAfterTwo=false;
            ClassicCalibration();
            ClassicEffects();
            string yaml=File.ReadAllText(PilotProfile.PathName());
            string fit=PlainFit();
            foreach(var which in new[]{"wrong-mwd","unsupported","wrong-cloak","duplicate","moved","alternate","swap",
                                      "wrong-huge","duplicate-huge","swap-huge","alt-release","alt-release-huge"}){
                bool huge=which.EndsWith("-huge"),cloak=which=="wrong-cloak" || which=="swap-huge";
                bool interrupt=which.StartsWith("alt-release");
                string config=fit;
                if(which=="wrong-mwd" || which=="unsupported" || which=="wrong-huge")
                    config=fit.Replace("middle-1",which=="unsupported"?"middle-8":"middle-4")
                              .Replace("Alt+F1","Ctrl+F6");
                if(which=="wrong-cloak")config=fit.Replace("upper-2","upper-3");
                if(which=="alternate")config=fit.Replace("130","283").Replace("middle-1","middle-4").Replace("Alt+F1","Ctrl+F6");
                var keys=PilotChannel.ProfileKeys(new PilotProfile(yaml,f=>config));
                var demo=huge ? new Demo{Width=1920,Height=1008,TestDpi=120} : new Demo();
                var session=new Session("mouse",demo,true,keys,true);
                service=new Server("mouse",session);
                var events=new System.Collections.Generic.List<string>();
                demo.AfterEffect=(kind,code)=>{
                    events.Add(kind+code);
                    if(interrupt && kind=="key.down" && code==18)demo.LoseFocus=true;
                };
                demo.TestDraw=(g,n)=>{
                    if(huge){
                        PaintHuge(g,"idle","idle");
                        if(which=="duplicate-huge")PaintModule(g,p.Mwd,1062,889,"idle");
                        if(which=="swap-huge"){
                            PaintModule(g,p.Cloak,1008,889,"idle");
                            PaintModule(g,p.Mwd,1035,836,"idle");
                        }
                    }else{
                        Paint(g,640,923,100);
                        bool moved=which=="moved" || which=="alternate";
                        if(which=="duplicate" || moved)PaintIcon(g,p.Mwd,640+p.AlternateMwd.X,923);
                        if(moved)g.FillRectangle(Brushes.Black,640+p.Mwd.X-15,908,30,30);
                        if(which=="swap"){
                            PaintIcon(g,p.Cloak,640+p.Mwd.X,923);
                            PaintIcon(g,p.Mwd,640+p.Cloak.X,923+p.Cloak.Y);
                        }
                    }
                };
                try{
                    var frame=Call("screenshot",new Map(),false,2);
                    var order=new Map{{"sessionId",session.Id},{"sourceFrameId",frame["frameId"]},
                        {"operationId","slots-"+which},{"desired","active"},{"uiReady",true}};
                    if(which=="wrong-mwd")order["key"]="Ctrl+F6";
                    else order["module"]=cloak?"cloak":"mwd";
                    if(cloak)order["bindingVerified"]=true;
                    var r=Call("press_key",order,true);
                    if(interrupt){
                        Assert(r.Str("reason")=="focus_or_geometry_changed" && Equals(r["releaseSucceeded"],true) &&
                            string.Join(",",events)=="key.down18,key.up18" && !demo.Held(18) && !demo.Held(112),
                            which+" interruption releases Alt without sending F1");
                    }else{
                        bool unrecognized=which=="duplicate" || which=="swap";
                        Assert(r.Str("reason")== (unrecognized?"module_profile_unrecognized":"module_slot_unbound") &&
                            Equals(r["inputEvents"],0) && events.Count==0,which+" no input on slot mismatch");
                        if(!huge && !unrecognized)
                            Assert(frame["keyboardFit"].AsMap().Str(cloak?"cloak":"mwd")=="unbound",
                                which+" keyboardFit and executor agree");
                    }
                }finally{service.Retire();}
            }
        }
        static void Keyboard()
        {
            DScanFixture.LoseFocusAfterTwo=false;
            var demo=new Demo();
            var keys=PilotChannel.AstraKeys();
            var session=new Session("mouse",demo,true,keys,true);
            service=new Server("mouse",session);
            var events=new System.Collections.Generic.List<string>();
            bool lit=false,cloak=false,changed=false,ignore=false,shutting=false;
            demo.AfterEffect=(kind,code)=>{
                events.Add(kind+code);
                if(kind=="key.down" && !ignore){
                    if(code==112 && demo.Held(18))lit=!lit;
                    if(code==113)cloak=!cloak;
                }
            };
            demo.TestDraw=(g,n)=>{
                Paint(g,640,923,100);
                using(var pen=new Pen(shutting?Color.Red:Color.LimeGreen,5)){
                    if(lit || shutting)g.DrawEllipse(pen,640+p.Mwd.X-23,923-23,46,46);
                    if(cloak)g.DrawEllipse(pen,640+p.Cloak.X-23,923+p.Cloak.Y-23,46,46);
                }
                if(changed)g.FillRectangle(Brushes.Black,640+p.Mwd.X-18,923-18,36,36);
            };
            var window=Call("get_window",new Map());
            Assert(window.Get("keyboard")!=null && new[]{"F2","Alt+F1","Ctrl+B","Ctrl+Space","Alt+D","F9","L","S","D","V","Shift+R"}
                .All(keys.Names.Contains),"Keyboard First profile and existing controls");
            var invalid=Json.Parse(File.ReadAllText(KeyboardProfile.PathName())).AsMap();
            invalid.Items("modules",12)[0].AsMap()["key"]="Alt+F4";
            bool denied=false;
            try{new KeyboardProfile(invalid,p,new System.Collections.Generic.Dictionary<string,int[]>());}
            catch(ArgumentException){denied=true;}
            Assert(denied,"Alt+F4 rejected outside middle-4");
            var crop=new Map{{"regions",new object[]{new Map{{"name","HUD"},{"x",520},{"y",830},{"width",440},{"height",190}}}}};
            Func<Map> request=()=>{
                var f=Call("screenshot",crop,false,2);
                return new Map{{"sessionId",session.Id},{"sourceFrameId",f["frameId"]},{"operationId","kf-"+f["frameId"]},
                    {"module","mwd"},{"desired","active"},{"uiReady",true}};
            };
            const string tool="press_key";
            var a=request();a.Remove("uiReady");
            Assert(Call(tool,a,true).Str("reason")=="ui_not_ready","no input without UI check");
            a=request();a["key"]="F2";
            Assert(Call(tool,a,true).Str("reason")=="module_slot_unbound","wrong slot");
            a=request();a["module"]="cloak";
            Assert(Call(tool,a,true).Str("reason")=="verify_module_binding","unverified cloak");
            a=request();changed=true;
            Assert(Call(tool,a,true).Str("reason")=="module_observation_changed","HUD changed after screenshot");
            Assert(Call(tool,request(),true).Str("reason")=="module_profile_unrecognized","occlusion");
            changed=false;shutting=true;
            Assert(Call(tool,request(),true).Str("reason")=="module_state_uncertain" && events.Count==0,"shutdown and rejected commands sent nothing");
            shutting=false;
            a=request();
            var r=Call(tool,a);
            Assert(r.Str("status")=="confirmed" && r.Str("current")=="active" && Equals(r["imageBytes"],0) &&
                string.Join(",",events)=="key.down18,key.down112,key.up112,key.up18" && (int)r["completedMoves"]==0,
                "MWD Alt+F1, reverse release, local confirmation, zero images or movement");
            Call(tool,a,true);
            Assert(Call(tool,request()).Str("status")=="already_satisfied" && events.Count==4,"no double toggle or replay");
            a=request();a.Remove("module");a["key"]="Alt+F1";a["desired"]="inactive";
            Assert(Call(tool,a).Str("status")=="pending" && !lit,"explicit Alt+F1 off needs stable observation");
            a=request();a["module"]="cloak";a["bindingVerified"]=true;
            Assert(Call(tool,a).Str("status")=="confirmed" && cloak,"verified cloak");
            ignore=true;
            a=request();int before=events.Count;
            Assert(Call(tool,a).Str("status")=="unconfirmed" && events.Count==before+4,"no automatic retry when activation fails");
            a=request();a.Remove("module");a.Remove("desired");a["key"]="Ctrl+Space";a["waitAfterMs"]=0;
            Assert(Equals(Call(tool,a,false,2)["keyEvents"],4),"stop ship");
            a=request();demo.LoseFocus=true;before=events.Count;
            Assert(Call(tool,a,true).Str("reason")=="focus_or_geometry_changed" && events.Count==before,"module focus guard");
            service.Retire();
        }
        static void MissedClick(string file)
        {
            using(var crop=new Bitmap(file))
            using(var b=new Bitmap(1920,1008)){
                using(var g=Graphics.FromImage(b))
                    g.DrawImage(crop,new Rectangle(850,810,380,195),0,0,380,195,GraphicsUnit.Pixel);
                var h=PilotChannel.AstraKeys().Keyboard.Read(b,120);
                Assert(h.Matched && h.Mwd=="inactive" && h.Propulsion.X==130 &&
                    Math.Abs(h.CenterX+Math.Round(h.Scale*h.Propulsion.X)-1065)<=2 && Math.Abs(h.CenterY-928)<=2,
                    "trial 4: identifies middle-1 at 1065,928 instead of click 1091,962");
            }
        }
        static int Main(string[] args)
        {
            try {
                p=HudProfile.Load();
                if(args.Length==1 && args[0]=="--profile"){ProfileTest();return 0;}
                if(args.Length==1 && args[0]=="--key-contract"){KeyContract();return 0;}
                if(args.Length>0 && args[0]=="--keyboard"){Keyboard();if(args.Length==2)MissedClick(args[1]);return 0;}
                if(args.Length==1 && args[0]=="--mixed"){Mixed();return 0;}
                if(args.Length==1 && args[0]=="--mixed-keys"){Mixed(true);return 0;}
                if(args.Length==1 && args[0]=="--mixed-keys-no-events"){Mixed(true,false);return 0;}
                if(args.Length==1 && args[0]=="--scan-field"){ScanField();return 0;}
                if(args.Length==1 && args[0]=="--middle-slots"){MiddleSlots();return 0;}
                if(args.Length==1 && args[0]=="--module-slots"){ModuleSlots();return 0;}
                if(args.Length==1 && args[0]=="--huge-shield"){HugeShield();return 0;}
                if(args.Length==1 && args[0]=="--huge-capacitor"){HugeCapacitorCells();return 0;}
                if(args.Length==1 && args[0]=="--huge-dying"){HugeDying();return 0;}
                if(args.Length==1 && args[0]=="--huge-fits"){HugeFits();return 0;}
                if(args.Length==1 && args[0]=="--huge-slots"){HugeSlots();return 0;}
                if(args.Length==1 && args[0]=="--huge"){HugeTelemetry();return 0;}
                if(args.Length==1 && args[0]=="--huge-mwd"){HugeMwd();return 0;}
                if(args.Length==1 && args[0]=="--huge-cloak"){HugeCloak();return 0;}
                if(args.Length==1 && args[0]=="--huge-commands"){HugeCommands();return 0;}
                if(args.Length==1 && args[0]=="--mwd-confirmation"){MwdConfirmationTests();return 0;}
                if(args.Length==1 && args[0]=="--module-keys"){ModuleKeysTest();return 0;}
                if(args.Length==2 && args[0]=="--module-replay"){ModuleReplay(args[1]);return 0;}
                if(args.Length==3 && (args[0]=="--huge-replay" || args[0]=="--huge-replay-mwd")){
                    HugeReplay(args[1],args[2],args[0]=="--huge-replay-mwd");return 0;
                }
                Pixels();ScaleCheck();Events();Mcp();Keyboard();HugeTelemetry();ProfileTest();
                if(args.Length>=2 && args[0]=="--archive")foreach(var dir in args.Skip(1))Replay(dir);
                return 0;
            } catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
