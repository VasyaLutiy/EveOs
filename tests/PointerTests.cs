using System;
using System.Drawing;
using System.Threading;
using EveOS;
using Map=System.Collections.Generic.Dictionary<string,object>;

// All motion is virtual, including the tests for user interference.
static class PointerTests
{
    internal sealed class Fake : Device
    {
        public string Label="A001 Назад",Typed="";
        public int UnicodeUps;
        public bool InterruptTyping;
        internal override string AtlasLabel(string id){return Label;}
        internal override void UnicodeKey(char value,bool down){
            if(down) Typed+=value;
            else { UnicodeUps++; if(InterruptTyping) Focus=false; }
        }
        public int X=927,Y=259,Pressed,Moves;
        public bool Focus=true,Obstructed;
        public Action AfterMove,OnCapture,AfterArrival,DuringHold;
        public Action OnActivate;
        public Action<Bitmap> DrawPanel;
        public int Activations,LastWait;
        public override void Activate(int waitMs,CancellationToken token,Action check)
        {
            check(); Activations++; LastWait=waitMs;
            if (OnActivate!=null) OnActivate();
            Focus=true;
        }
        public Func<int,bool> ReadHeld;
        public bool FailCapture;
        public bool AllowButtons,AllowWheel;
        public int Ticks,Notches;
        public Action OnWheel;
        public Point? BlockedPoint;
        public int Owned,OwnedModifier;
        public bool ModifierLost,KeyLost;
        public string Buttons="";
        public Action<bool> OnButton;
        public bool AllowKeys;
        public string Keys="";
        public Action<int,bool> OnKey;
        int arrivals;
        public Fake() { Width=1920; Height=1111; }
        public override int Dpi { get { return 120; } }
        public override object Describe() { return new {}; }
        public override void BeginFrame() { Check(); }
        public override Map ReadCursor() { return CursorSample(X-1700,Y+32,-1700,32,Width,Height,Dpi); }
        public override bool Held(int code) { return Pressed==code || (!KeyLost && Owned==code) || (!ModifierLost && OwnedModifier==code) || (ReadHeld!=null && ReadHeld(code)); }
        public override void Check()
        {
            if (Owned>=8 && DuringHold!=null) DuringHold();
            if (!Focus)
            {
                if (Trace!=null) Trace.Detail="focus_lost";
                throw new InvalidOperationException("focus_or_geometry_changed");
            }
        }
        public override void VerifyPointer(int x,int y)
        {
            if (Moves>0 && ++arrivals==2 && AfterArrival!=null) AfterArrival();
            if (X!=x || Y!=y)
            {
                if (Trace!=null) Trace.Position(x,y,X,Y);
                throw new InvalidOperationException("pointer_moved");
            }
        }
        public override void Move(int x,int y,Action beforeMove=null)
        {
            Check();
            if (Obstructed) throw new InvalidOperationException("point_obstructed");
            beforeMove();
            Moves++; X=x; Y=y;
            if (AfterMove!=null) AfterMove();
        }
        public override void CheckDestination(int x,int y)
        {
            Check();
            if (BlockedPoint==new Point(x,y)) throw new InvalidOperationException("point_obstructed");
        }
        public override Bitmap Capture()
        {
            if (FailCapture) throw new InvalidOperationException("empty_or_failed_capture");
            if (OnCapture!=null) OnCapture();
            var b=new Bitmap(Width,Height);
            if(DrawPanel!=null) DrawPanel(b);
            if (Moves>0 && X+10<Width) b.SetPixel(X+10,Y,Color.Lime);
            return b;
        }
        public override void Button(int b,bool down)
        {
            if (!AllowButtons || (down?Owned!=0:Owned!=b)) throw new Exception("unexpected button");
            if (OnButton!=null) OnButton(down);
            Buttons+=(down?"+":"-")+b;
            Owned=down ? b : 0;
        }
        public override void Key(int code,bool down)
        {
            bool modifier=code>=16 && code<=18;
            int owned=modifier?OwnedModifier:Owned;
            if (!AllowKeys || (down?owned!=0:owned!=code)) throw new Exception("unexpected key");
            if (OnKey!=null) OnKey(code,down);
            Keys+=(down?"+":"-")+code;
            if (modifier) OwnedModifier=down?code:0;
            else Owned=down?code:0;
        }
        public override void Wheel(int ticks)
        {
            if (!AllowWheel || Owned!=0 || Math.Abs(ticks)!=1) throw new Exception("unexpected wheel");
            Ticks+=ticks;
            Notches++;
            if (OnWheel!=null) OnWheel();
        }
    }

    static Map Call(Session s,string name,Map args,bool error=false,CancellationToken token=default(CancellationToken))
    {
        Map result=Json.Parse(Json.Encode(s.Call(name,args,token))).AsMap();
        string text=(string)result.Items("content",9)[0].AsMap()["text"];
        if ((bool)result["isError"]!=error) throw new Exception(text);
        return Json.Parse(text).AsMap();
    }
    static Map Request(Session s)
    {
        var c=Call(s,"get_cursor",new Map());
        return new Map { {"sessionId",c["sessionId"]},{"cursorId",c["cursorId"]},{"x",1007},{"y",259},{"durationMs",0} };
    }
    static bool Blocked(Session s,Map args,string why)
    {
        var r=Call(s,"move_cursor",args,true);
        return (string)r["reason"]==why && (int)r["moveAttempts"]==0 && (string)r["status"]=="rejected";
    }

    static Map Crop(int x)
    {
        return new Map {{"regions",new object[]{new Map {
            {"name","icon"},{"x",x},{"y",100},{"width",200},{"height",200}
        }}},{"format","png"}};
    }

    static Map HoverRequest(Session s)
    {
        var c=Call(s,"screenshot",Crop(0));
        var a=Crop(10);
        a["sourceFrameId"]=c["frameId"];
        a["sessionId"]=c["sessionId"];
        a["x"]=30; a["y"]=160; a["durationMs"]=0; a["waitAfterMs"]=30;
        return a;
    }

    static void VisionChecks(Action<bool,string> verify)
    {
        verify(!Tools.Allows("capture","hacking_vision") && !Tools.Allows("mouse","hacking_vision",true,true,false)
            && Tools.Allows("mouse","hacking_vision",true,true,true),"vision tool scope");
        var device=new Fake{AllowButtons=true};
        var session=new Session("mouse",device,true,new KeyBindings(new[]{"Alt+C"},new[]{"Ctrl"},new CombatProfile()),true);
        var missing=Call(session,"hacking_vision",new Map());
        verify(missing.Str("status")=="board_not_found" && !missing.ContainsKey("frameId"),"no board, no action source");
        device.DrawPanel=delegate(Bitmap b) {
            using(var g=Graphics.FromImage(b)) {
                g.Clear(Color.Black);
                g.TranslateTransform(220,200);
                g.FillRectangle(Brushes.White,19,11,13,13);
                g.FillRectangle(Brushes.White,48,465,31,3);
                g.FillRectangle(Brushes.White,57,472,11,7);
                g.FillEllipse(Brushes.DarkOrange,92,134,18,18);
                g.FillEllipse(Brushes.White,95,137,12,12);
                g.FillEllipse(Brushes.Orange,160,134,18,18);
                g.FillEllipse(Brushes.Black,163,137,12,12);
            }
        };
        var found=Call(session,"hacking_vision",new Map());
        var vision=found["hackingVision"].AsMap();
        var nodes=vision.Items("nodes",90);
        verify(vision.Str("status")=="observed" && (int)found["pixels"]==716*516 &&
            (int)found["inputEvents"]==0 && (int)vision["frameId"]==(int)found["frameId"],
            "one read-only vision crop shares its source frame");
        verify(nodes.Length==1 && nodes[0].AsMap().Str("kind")=="cache" &&
            (int)nodes[0].AsMap()["x"]==321 && (int)nodes[0].AsMap()["y"]==343,
            "cache vs empty ring, client coordinates");
        var a=new Map{{"sessionId",session.Id},{"sourceFrameId",found["frameId"]},{"x",321},{"y",343},
            {"operationId","vision-test"},{"kind","left"},{"waitAfterMs",0},
            {"regions",new object[]{new Map{{"name","Board"},{"x",220},{"y",200},{"width",716},{"height",516}}}}};
        var after=Call(session,"click",a);
        var post=after["hackingVision"].AsMap();
        verify(post.Str("status")=="observed" && (int)post["frameId"]==(int)after["frameId"] &&
            (int)post.Items("nodes",90)[0].AsMap()["x"]==321 && device.Buttons=="+1-1",
            "post-click board is measured without another gesture");
        var fresh=Call(session,"hacking_vision",new Map());
        a["sourceFrameId"]=fresh["frameId"]; a["operationId"]="outside-vision";
        a["x"]=219;
        verify(Call(session,"click",a,true).Str("reason")=="target_not_in_source" && device.Buttons=="+1-1",
            "vision only permits targets in returned crop");
        var small=Crop(50); small.Items("regions",1)[0].AsMap()["name"]="Board";
        verify(Call(session,"screenshot",small)["hackingVision"].AsMap().Str("status")=="region_too_small",
            "small board crop cannot authorize a detection");
    }

    static void FocusChecks(Action<bool,string> verify)
    {
        var f=new Fake {X=-250,Y=50,Focus=false};
        var s=new Session("mouse",f,true,null,true);
        var r=Call(s,"focus_game",new Map());
        verify(f.LastWait==15000 && r.ContainsKey("focusWaitMs"),"focus default wait and telemetry");
        f.OnActivate=delegate { f.ForegroundAccepted=false; throw new InvalidOperationException("eve_focus_timeout"); };
        var denied=Call(s,"focus_game",new Map {{"waitForActiveMs",0}},true);
        verify(f.LastWait==0 && !(bool)denied["foregroundAccepted"] && !(bool)denied["active"] &&
            !(bool)denied["cursorMoved"] && (int)denied["inputEvents"]==0 && denied.ContainsKey("focusWaitMs"),
            "foreground declined without debug or input");
        f.OnActivate=null;
        f.Focus=false; f.X=-250; f.Moves=f.Activations=0;
        r=Call(s,"focus_game",new Map());
        verify(r["foregroundAccepted"]==null,"foreground result cleared between calls");
        verify(f.Focus && f.Activations==1 && f.Moves==1 && f.X==960 && f.Y==555 &&
            (bool)r["cursorMoved"] && (bool)r["cursor"].AsMap()["insideClient"] &&
            (int)r["inputEvents"]==1 && f.Keys=="" && f.Buttons=="","focus returns outside cursor once without click");
        var a=new Map {{"sessionId",s.Id},{"sourceFrameId",r["frameId"]},{"x",960},{"y",555},{"waitAfterMs",0}};
        verify(Call(s,"hover",a).Str("status")=="captured" &&
            Call(s,"hover",a,true).Str("reason")=="stale_frame","focus supplies one usable image source");
        f.X=37; f.Y=45;
        r=Call(s,"focus_game",new Map());
        verify(!(bool)r["cursorMoved"] && f.Moves==1 && f.X==37 && f.Y==45,"focus preserves inside cursor");
        foreach (var reason in new[]{"mouse_button_held","modifier_held","escape_stop","ambiguous_client",
            "eve_focus_timeout","point_obstructed","focus_or_geometry_changed","empty_or_failed_capture",
            "invalid_waitForActiveMs","unexpected_field","cancelled","pointer_moved"})
        using (var cts=new CancellationTokenSource())
        {
            var d=new Fake {X=1950,Y=30};
            var session=new Session("mouse",d,true,null,true);
            var args=new Map();
            switch(reason)
            {
                case "mouse_button_held": d.Pressed=1; break;
                case "modifier_held": d.Pressed=17; break;
                case "escape_stop": d.Pressed=27; break;
                case "ambiguous_client": case "eve_focus_timeout":
                    d.OnActivate=delegate {throw new InvalidOperationException(reason);}; break;
                case "point_obstructed": d.BlockedPoint=new Point(960,555); break;
                case "focus_or_geometry_changed": d.AfterMove=delegate { d.Focus=false; }; break;
                case "empty_or_failed_capture": d.FailCapture=true; break;
                case "invalid_waitForActiveMs": args["waitForActiveMs"]=30001; break;
                case "unexpected_field": args["x"]=123; break;
                case "cancelled": d.OnActivate=delegate {cts.Cancel();}; break;
                case "pointer_moved": d.OnCapture=delegate {d.X++;}; break;
            }
            var error=Call(session,"focus_game",args,true,cts.Token);
            bool moved=reason=="focus_or_geometry_changed" || reason=="empty_or_failed_capture" || reason=="pointer_moved";
            verify(error.Str("reason")==reason && d.Moves==(moved?1:0) && d.Keys=="" && d.Buttons=="" &&
                !error.ContainsKey("frameId"),"focus guard "+reason);
        }
        verify(!Tools.Allows("mouse","focus_game") && !Tools.Allows("capture","focus_game",false,false,true),
            "focus tool needs explicit mouse permission");
    }
    static void HoverChecks(Action<bool,string> verify)
    {
        var f=new Fake();
        var s=new Session("hover",f);
        foreach (var name in new[]{"mouse","keyboard","execute_sequence","move_cursor"})
            if (Tools.Allows("hover",name)) throw new Exception("unexpected tool "+name);
        verify(Tools.Allows("hover","hover") && !Tools.Allows("pointer","hover") &&
            !Tools.Allows("capture","hover"),"hover mode keeps the tool boundary");
        var a=HoverRequest(s);
        var old=HoverRequest(s);
        verify((string)Call(s,"hover",a,true)["reason"]=="stale_frame","new frame supersedes hover source");
        a=old;
        var data=Json.Parse(Json.Encode(s.Call("hover",a,CancellationToken.None))).AsMap();
        var content=data.Items("content",9);
        var meta=Json.Parse((string)content[0].AsMap()["text"]).AsMap();
        var motion=meta["motion"].AsMap();
        verify(content.Length==2 && (string)meta["status"]=="captured" && (int)meta["waitedMs"]>=30 &&
            (int)meta["sourceFrameId"]==(int)a["sourceFrameId"] && (int)meta["frameId"]>(int)a["sourceFrameId"] &&
            (int)motion["buttonEvents"]==0 && (int)motion["wheelEvents"]==0 && (int)motion["keyEvents"]==0 &&
            (int)motion["actual"].AsMap()["x"]==30 && (int)meta["inputEvents"]==1 && f.Moves==1,
            "one hover, measured dwell, verified motion and new frame");
        var image=content[1].AsMap();
        using (var stream=new System.IO.MemoryStream(Convert.FromBase64String((string)image["data"])))
        using (var bmp=new Bitmap(stream))
            verify((string)image["mimeType"]=="image/png" && bmp.Width==200 && bmp.Height==200 &&
                bmp.GetPixel(30,60).ToArgb()==Color.Lime.ToArgb(),"post-hover image has expected marker in client crop");
        verify((string)Call(s,"hover",a,true)["reason"]=="stale_frame" && f.Moves==1,"hover cannot be replayed");
        a["sourceFrameId"]=meta["frameId"];
        verify((string)Call(s,"hover",a,true)["reason"]=="stale_frame","result image cannot authorize another hover");
        foreach (string reason in new[]{"target_not_in_source","target_not_in_output","invalid_waitAfterMs","invalid_format",
            "unexpected_field","wrong_session","pointer_moved","mouse_button_held","focus_or_geometry_changed"})
        {
            f=new Fake();
            s=new Session("hover",f);
            a=HoverRequest(s);
            switch(reason)
            {
                case "target_not_in_source": a["x"]=200; break;
                case "target_not_in_output": a["x"]=9; break;
                case "invalid_waitAfterMs": a["waitAfterMs"]=3001; break;
                case "invalid_format": a["format"]="gif"; break;
                case "unexpected_field": a["button"]="left"; break;
                case "wrong_session": a["sessionId"]="other"; break;
                case "pointer_moved": f.X++; Call(s,"get_cursor",new Map()); break;
                case "mouse_button_held": f.Pressed=1; break;
                case "focus_or_geometry_changed": f.Focus=false; break;
            }
            var r=Call(s,"hover",a,true);
            verify((string)r["reason"]==reason && (string)r["status"]=="rejected" && f.Moves==0,"hover preflight "+reason);
        }
        foreach (string reason in new[]{"pointer_moved","cancelled","escape_stop","empty_or_failed_capture","focus_or_geometry_changed"})
        using (var cts=new CancellationTokenSource())
        {
            f=new Fake();
            s=new Session("hover",f);
            a=HoverRequest(s);
            f.AfterArrival=delegate {
                if (reason=="pointer_moved") f.X=42;
                if (reason=="cancelled") cts.Cancel();
                if (reason=="escape_stop") f.Pressed=27;
            };
            f.FailCapture=reason=="empty_or_failed_capture";
            f.OnCapture=delegate { if (reason=="focus_or_geometry_changed") f.Focus=false; };
            var r=Call(s,"hover",a,true,cts.Token);
            verify((string)r["status"]=="unconfirmed" && (string)r["reason"]==reason &&
                (int)r["moveAttempts"]==1 && f.Moves==1 && !r.ContainsKey("frameId") &&
                s.Halted==(reason=="escape_stop") && (reason!="pointer_moved" || f.X==42),
                "hover stops after arrival without recovery moves: "+reason);
        }
    }

    static Map ClickRequest(Session s,string kind)
    {
        var a=HoverRequest(s);
        a["operationId"]="one"; a["kind"]=kind; a["waitAfterMs"]=0;
        return a;
    }

    static void ClickChecks(Action<bool,string> verify)
    {
        foreach(var variant in new[]{"down","up","right","double","keep","invalid","intervention","small","blocked"})
        {
            var f=new Fake {AllowButtons=true,X=30,Y=160};
            var s=new Session("mouse",f,true) {AutoMoveAway=true};
            var a=ClickRequest(s,variant=="right" || variant=="double"?variant:"left");
            if(variant=="up") a["y"]=285;
            if(variant=="keep") a["moveAway"]=false;
            if(variant=="invalid") a["moveAway"]="true";
            if(variant=="small") {
                var tiny=Crop(20);
                var rect=tiny.Items("regions",1)[0].AsMap();
                rect["width"]=rect["height"]=32; rect["y"]=150;
                a["sourceFrameId"]=Call(s,"screenshot",tiny)["frameId"];
            }
            if(variant=="blocked") f.BlockedPoint=new Point(30,208);
            if(variant=="intervention") f.OnButton=delegate(bool down) {if(!down) f.X++;};
            f.AfterMove=delegate {if(f.Owned!=0) throw new Exception("moved with button down");};
            bool fail=variant=="blocked" || variant=="intervention" || variant=="invalid";
            var reply=Call(s,"click",a,fail);
            if(fail) {
                verify(f.Moves==0 && f.Buttons==(variant=="invalid"?"":"+1-1") &&
                    reply.Str("reason")== (variant=="blocked"?"point_obstructed":variant=="invalid"?"invalid_moveAway":"pointer_moved"),
                    "move away guard "+variant);
            } else {
                bool moved=variant=="down" || variant=="up";
                verify((bool)reply["movedAway"]==moved && f.X==30 && f.Y==(variant=="down"?208:variant=="up"?237:160) &&
                    f.Owned==0 && (!moved || (f.Buttons=="+1-1" && (int)reply["buttonEvents"]==2)),
                    "click move away "+variant);
            }
        }
        foreach(bool panic in new[]{false,true})
        {
            var input=new Fake {AllowButtons=true,X=30,Y=160};
            var server=new Session("mouse",input);
            server.UsePanicChord();
            input.Pressed=27;
            verify(!server.EmergencyPressed(),"Esc between calls does not halt panic-chord session");
            input.Pressed=0;
            input.ReadHeld=code=>code==17 || code==16;
            verify(!server.EmergencyPressed(),"Ctrl+Shift alone is not a panic chord");
            input.ReadHeld=null;
            var request=ClickRequest(server,"double");
            input.OnButton=delegate(bool down) {
                if(!down) return;
                if(panic) input.ReadHeld=code=>code==17 || code==16 || code==123;
                else input.Pressed=27;
            };
            var failedClick=Call(server,"click",request,true);
            verify(server.EmergencyPressed()==panic && server.Halted==panic &&
                failedClick.Str("reason")== (panic?"panic_stop":"escape_cancelled") &&
                input.Buttons=="+1-1" && (bool)failedClick["releaseSucceeded"],
                panic?"panic chord releases mouse and halts":"Esc cancels double click without halting");
            input.Pressed=0; input.ReadHeld=null;
            if(!panic) verify(Call(server,"screenshot",new Map()).ContainsKey("frameId"),
                "fresh observation after Esc without restart");
        }
        foreach (var name in new[]{"mouse","keyboard","execute_sequence","move_cursor","hover"})
            if (Tools.Allows("click",name)) throw new Exception("unexpected tool "+name);
        foreach (string mode in new[]{"demo","live","capture","pointer","hover"})
            if (Tools.Allows(mode,"click")) throw new Exception("unexpected mode "+mode);
        verify(Tools.Allows("click","click"),"only click mode exposes click, no raw input tools");
        foreach (string kind in new[]{"left","right","double"})
        {
            var d=new Fake { AllowButtons=true };
            var s=new Session("click",d);
            var a=ClickRequest(s,kind);
            var r=Call(s,"click",a);
            int n=kind=="double"?2:1;
            string expected=kind=="double"?"+1-1+1-1":kind=="right"?"+2-2":"+1-1";
            verify((string)r["status"]=="captured" && d.Buttons==expected && d.Owned==0 && d.Moves==1 &&
                (int)r["completedClicks"]==n && (int)r["buttonEvents"]==2*n && (int)r["inputEvents"]==1+2*n &&
                (int)r["keyEvents"]==0 && (int)r["wheelEvents"]==0 && (bool)r["releaseSucceeded"] &&
                (int)r["frameId"]>(int)a["sourceFrameId"],"balanced "+kind+" click and post-action frame");
            a["operationId"]="two"; a["sourceFrameId"]=r["frameId"];
            verify((string)Call(s,"click",a,true)["reason"]=="stale_frame" && d.Buttons==expected,
                kind+" click result cannot authorize next click");
            a=ClickRequest(s,kind);
            verify((string)Call(s,"click",a,true)["reason"]=="operation_already_seen" &&
                d.Buttons==expected && d.Moves==1,kind+" operation deduplicated across fresh frames");
        }
        foreach (string reason in new[]{"invalid_kind","invalid_operationId","unexpected_field","invalid_width",
            "target_not_in_source","wrong_session","stale_frame","pointer_moved","modifier_held","mouse_button_held"})
        {
            var d=new Fake { AllowButtons=true };
            var s=new Session("click",d);
            var a=ClickRequest(s,"left");
            switch(reason)
            {
                case "invalid_kind": a["kind"]="drag"; break;
                case "invalid_operationId": a.Remove("operationId"); break;
                case "unexpected_field": a["button"]="middle"; break;
                case "invalid_width": a.Items("regions",8)[0].AsMap()["width"]=99999; break;
                case "target_not_in_source": a["x"]=200; break;
                case "wrong_session": a["sessionId"]="foreign"; break;
                case "stale_frame": a["sourceFrameId"]=123; break;
                case "pointer_moved": d.X++; break;
                case "modifier_held": d.Pressed=16; break;
                case "mouse_button_held": d.Pressed=1; break;
            }
            var r=Call(s,"click",a,true);
            verify((string)r["reason"]==reason && (string)r["status"]=="rejected" && (int)r["inputEvents"]==0 &&
                d.Moves==0 && d.Buttons=="","click preflight "+reason);
        }
        foreach (string reason in new[]{"cancelled","focus_or_geometry_changed","pointer_moved","escape_stop",
            "mouse_button_held","cancel_between","release_failed","down_failed","empty_or_failed_capture"})
        using (var cts=new CancellationTokenSource())
        {
            var d=new Fake { AllowButtons=true, X=30, Y=160 };
            var s=new Session("click",d);
            var a=ClickRequest(s,reason=="empty_or_failed_capture"?"left":"double");
            d.OnButton=delegate(bool down) {
                if (down)
                {
                    if (reason=="cancelled") cts.Cancel();
                    if (reason=="focus_or_geometry_changed") d.Focus=false;
                    if (reason=="pointer_moved") d.X++;
                    if (reason=="escape_stop") d.Pressed=27;
                    if (reason=="mouse_button_held") d.Pressed=2;
                    if (reason=="down_failed") throw new InvalidOperationException(reason);
                }
                else
                {
                    if (reason=="cancel_between") cts.Cancel();
                    if (reason=="release_failed") throw new InvalidOperationException(reason);
                }
            };
            d.FailCapture=reason=="empty_or_failed_capture";
            var r=Call(s,"click",a,true,cts.Token);
            bool failed=reason=="release_failed";
            verify((string)r["status"]=="unconfirmed" && (string)r["reason"]==(reason=="cancel_between"?"cancelled":reason) &&
                (bool)r["releaseSucceeded"]==!failed && d.Owned==(failed?1:0) && !r.ContainsKey("frameId") &&
                d.Buttons==(failed?"+1":reason=="down_failed"?"":"+1-1") && d.Moves==0 &&
                s.Halted==(reason=="escape_stop" || failed),"click cleanup "+reason);
        }
    }

    static Map GestureRequest(Session s,string tool)
    {
        var a=HoverRequest(s);
        a["operationId"]="test-"+tool;
        a["waitAfterMs"]=0;
        if (tool=="drag")
        {
            a["toX"]=142; a["toY"]=210; a["dragMs"]=150;
        }
        else a["ticks"]=-3;
        return a;
    }

    static void SpeedChecks(Action<bool,string> verify)
    {
        var f=new Fake {AllowButtons=true,AllowWheel=true};
        var s=new Session("mouse",f,true);
        verify(Call(s,"get_window",new Map()).Str("defaultSpeed")=="fast" &&
            Call(new Session("mouse",new Fake()),"get_window",new Map()).Str("defaultSpeed")=="normal",
            "mouse speed is opt-in per process");
        var spec=Json.Parse(Json.Encode(Tools.List("mouse","fast"))).AsMap().Items("tools",9);
        int count=0;
        foreach(object v in spec)
        {
            var fields=v.AsMap()["inputSchema"].AsMap()["properties"].AsMap();
            if(fields.ContainsKey("speed") && fields["speed"].AsMap().Str("default")=="fast") count++;
        }
        verify(count==5 && !Json.Encode(Tools.List("click")).Contains("\"speed\""),
            "speed only advertised on the five mouse actions");
        var a=Request(s);
        a.Remove("durationMs");
        var r=Call(s,"move_cursor",a);
        verify(r.Str("speed")=="fast" && (int)r["durationMs"]==0 && f.Moves==1,"instant guarded fast movement");
        a=Request(s);
        a["speed"]="bogus";
        verify(Blocked(s,a,"invalid_speed") && Blocked(s,a,"stale_cursor"),"invalid speed consumes pointer sample");
        a=HoverRequest(s);
        a.Remove("durationMs"); a.Remove("waitAfterMs");
        r=Call(s,"hover",a);
        verify((int)r["waitAfterMs"]==650 && (int)r["motion"].AsMap()["durationMs"]==0 && f.Owned==0,
            "fast hover retains tooltip wait");
        a=ClickRequest(s,"double");
        a.Remove("durationMs"); a.Remove("waitAfterMs");
        r=Call(s,"click",a);
        verify((int)r["waitAfterMs"]==350 && r.Str("speed")=="fast" && f.Buttons=="+1-1+1-1" && f.Owned==0,
            "fast double click still owns two matching releases");
        a=GestureRequest(s,"drag");
        a.Remove("dragMs"); a.Remove("durationMs"); a.Remove("waitAfterMs");
        r=Call(s,"drag",a);
        verify((int)r["waitAfterMs"]==100 && (int)r["dragMotion"].AsMap()["durationMs"]==130 &&
            (bool)r["releaseSucceeded"] && f.Owned==0 && f.X==142 && f.Y==210,"fast drag default and release");
        verify(Call(s,"drag",a,true).Str("reason")=="operation_already_seen","fast operation cannot replay");
        a=GestureRequest(s,"scroll");
        a.Remove("waitAfterMs");
        r=Call(s,"scroll",a);
        verify((int)r["ticksSent"]==-3 && (int)r["waitAfterMs"]==100 && f.Notches==3,
            "fast scroll preserves individual wheel events");
        a=HoverRequest(s);
        a["speed"]="normal"; a.Remove("durationMs"); a["waitAfterMs"]=0;
        r=Call(s,"hover",a);
        verify(r.Str("speed")=="normal" && (int)r["motion"].AsMap()["durationMs"]==450 &&
            (int)r["waitAfterMs"]==0,"per-action normal override, explicit zero respected");
        a=GestureRequest(s,"drag"); a["operationId"]="custom"; a["durationMs"]=50;
        r=Call(s,"drag",a);
        verify(r.Str("speed")=="fast" && (int)r["motion"].AsMap()["durationMs"]==50 &&
            (int)r["dragMotion"].AsMap()["durationMs"]==150 && (int)r["waitAfterMs"]==0,
            "timings override speed without mutating the default");
        f=new Fake {AllowButtons=true,X=30,Y=160};
        s=new Session("mouse",f);
        a=ClickRequest(s,"left"); a["speed"]=true;
        verify(Call(s,"click",a,true).Str("reason")=="invalid_speed" && Call(s,"click",a,true).Str("reason")=="stale_frame" &&
            f.Buttons=="" && f.Moves==0,"malformed speed consumes the matched source without input");
        a=ClickRequest(s,"left"); a["speed"]="fast"; a.Remove("waitAfterMs");
        r=Call(s,"click",a);
        verify((int)r["waitAfterMs"]==350 && f.Buttons=="+1-1","fast option on a normal server");
        foreach (string reason in new[]{"escape_stop","focus_or_geometry_changed","pointer_moved"})
        {
            f=new Fake {AllowButtons=true,X=30,Y=160};
            s=new Session("mouse",f,true);
            a=GestureRequest(s,"drag"); a.Remove("dragMs");
            f.AfterMove=delegate {
                if(reason=="escape_stop") f.Pressed=27;
                if(reason=="focus_or_geometry_changed") f.Focus=false;
                if(reason=="pointer_moved") f.X++;
            };
            r=Call(s,"drag",a,true);
            verify(r.Str("reason")==reason && (bool)r["releaseSucceeded"] && f.Buttons=="+1-1" &&
                f.Owned==0 && f.Moves==1,"fast drag interrupted "+reason);
        }
    }

    static void KeyboardChecks(Action<bool,string> verify)
    {
        foreach (string mode in new[]{"demo","live","capture","pointer","hover","click"})
            if (Tools.Allows(mode,"get_keyboard")) throw new Exception("unexpected keyboard reader in "+mode);
        verify(Tools.Allows("mouse","get_keyboard") && !Tools.Allows("mouse","keyboard"),
            "keyboard state only in unified mouse mode, no keyboard commands");
        var f=new Fake {FailCapture=true};
        var s=new Session("mouse",f);
        var read=new System.Collections.Generic.List<int>();
        f.ReadHeld=delegate(int code) { read.Add(code); return false; };
        var result=Json.Parse(Json.Encode(s.Call("get_keyboard",new Map(),CancellationToken.None))).AsMap();
        var content=result.Items("content",1);
        var r=Json.Parse((string)content[0].AsMap()["text"]).AsMap();
        verify(!(bool)result["isError"] && content[0].AsMap().Str("type")=="text" &&
            r.Str("sessionId")==s.Id && r.Str("mode")=="mouse" && r.Str("sampledUtc").EndsWith("Z") &&
            (int)r["inputEvents"]==0 && (int)r["keyEvents"]==0 && !r.ContainsKey("cursorId") &&
            !r.ContainsKey("frameId") && r["keyStates"].AsMap().Count==0 && !(bool)r["anyModifierPressed"] &&
            String.Join(",",read)=="17,16,18,91,92","modifiers only by default, one text block, no capture or input");
        foreach(int vk in new[]{17,16,18,91,92})
        {
            f.Pressed=vk;
            r=Call(s,"get_keyboard",new Map());
            verify((bool)r["ctrlPressed"]==(vk==17) && (bool)r["shiftPressed"]==(vk==16) &&
                (bool)r["altPressed"]==(vk==18) && (bool)r["winPressed"]==(vk==91 || vk==92) &&
                (bool)r["anyModifierPressed"],"keyboard modifier VK "+vk);
        }
        f.Pressed=0;
        f.ReadHeld=delegate(int k) {return k==16 || k==17 || k==86 || k==112 || k==123 || k==32;};
        var a=new Map {{"keys", new object[]{"V","F1","F12","Space","Enter","A","0","Left"}},{"waitForActiveMs",30000}};
        r=Call(s,"get_keyboard",a);
        var keys=r["keyStates"].AsMap();
        verify((bool)r["shiftPressed"] && (bool)r["ctrlPressed"] && keys.Count==8 &&
            (bool)keys["V"] && (bool)keys["F1"] && (bool)keys["F12"] && (bool)keys["Space"] &&
            !(bool)keys["Enter"] && !(bool)keys["A"] && !(bool)keys["0"] && !(bool)keys["Left"],
            "simultaneous modifiers and eight requested keys");
        f.ReadHeld=null;
        r=Call(s,"get_keyboard",new Map {{"keys",new object[]{"V"}}});
        verify(r["keyStates"].AsMap().Count==1 && !(bool)r["keyStates"].AsMap()["V"] &&
            !(bool)r["anyModifierPressed"],"released keys have no retained history");
        foreach(string key in Step.ObservableKeys)
            if (Step.Code(key)==27) throw new Exception("escape in keyboard schema");
        f.ReadHeld=delegate(int k) { throw new Exception("read before validation"); };
        foreach(var bad in new [] {
            new Map {{"keys",new object[0]}},new Map {{"keys",new object[9]}},new Map {{"keys","V"}},
            new Map {{"keys",new object[]{86}}},new Map {{"keys",new object[]{"V","V"}}},
            new Map {{"keys",new object[]{"Esc"}}},new Map {{"keys",new object[]{"F13"}}},
            new Map {{"keys",new object[]{"F01"}}},new Map {{"waitForActiveMs",-1}},
            new Map {{"waitForActiveMs",30001}},new Map {{"keyDown","V"}},new Map {{"steps",new object[0]}}
        })
        {
            r=Call(s,"get_keyboard",bad,true);
            var why=r.Str("reason");
            verify((why=="invalid_keys" || why=="unsupported_key" || why=="duplicate_key" ||
                why=="invalid_waitForActiveMs" || why=="unexpected_field") && (int)r["inputEvents"]==0 &&
                !r.ContainsKey("keyStates") && !r.ContainsKey("altPressed"),"keyboard rejects "+Json.Encode(bad));
        }
        f.Focus=false;
        r=Call(s,"get_keyboard",new Map(),true);
        verify(r.Str("reason")=="focus_or_geometry_changed" && !r.ContainsKey("keyStates"),"inactive client blocks keyboard read");
        f.Focus=true; f.FailCapture=false; f.ReadHeld=null;
        var motion=Request(s);
        f.ReadHeld=delegate(int k){f.Focus=false;return true;};
        r=Call(s,"get_keyboard",a,true);
        f.Focus=true; f.ReadHeld=null;
        verify(r.Str("reason")=="focus_or_geometry_changed" && !r.ContainsKey("keyStates") &&
            !r.ContainsKey("ctrlPressed") && Blocked(s,motion,"stale_cursor"),"focus lost during read discards results and pointer source");
        a=HoverRequest(s);
        f.Focus=false;
        Call(s,"get_keyboard",new Map(),true);
        f.Focus=true;
        verify(Call(s,"hover",a,true).Str("reason")=="stale_frame" && f.Moves==0,"keyboard focus failure invalidates source frame");
        using(var token=new CancellationTokenSource())
        {
            f.ReadHeld=delegate(int k){token.Cancel();return true;};
            r=Call(s,"get_keyboard",new Map(),true,token.Token);
            verify(r.Str("reason")=="cancelled" && !r.ContainsKey("keyStates") && f.Moves==0 &&
                f.Buttons=="" && f.Notches==0,"cancelled key read drops all data without any input");
        }
        f.ReadHeld=null;
        motion=Request(s);
        Call(s,"get_keyboard",new Map());
        verify(Call(s,"move_cursor",motion).Str("status")=="verified","keyboard read preserves single-use cursor");
        a=HoverRequest(s);
        Call(s,"get_keyboard",new Map());
        verify(Call(s,"hover",a).Str("status")=="captured" && Call(s,"hover",a,true).Str("reason")=="stale_frame",
            "keyboard read preserves original frame without enabling replay");
    }

    static Map PressRequest(Session s)
    {
        var c=Call(s,"screenshot",Crop(800));
        var a=Crop(50);
        a["sessionId"]=s.Id;
        a["sourceFrameId"]=c["frameId"];
        a["operationId"]="station-help";
        a["key"]="F12";
        a["waitAfterMs"]=0;
        return a;
    }

    static void BookmarkChecks(Action<bool,string> verify)
    {
        var d=new Fake();
        var s=new Session("mouse",d,true,new KeyBindings(new[]{"Alt+C"},new[]{"Ctrl"},new CombatProfile()),true);
        verify(!Tools.Allows("mouse","type_bookmark",true,true,false) && !Tools.Allows("capture","type_bookmark",true,true,true),"Atlas input restricted");
        Func<string,Map> request=op=>{
            var q=PressRequest(s);q.Remove("key");q["operationId"]=op;q["bookmarkId"]="A001";q["nameFieldReady"]=true;
            return q;
        };
        var a=request("mark-one");
        var r=Call(s,"type_bookmark",a);
        verify(d.Typed==d.Label && d.UnicodeUps==d.Label.Length && (int)r["keyEvents"]==2*d.Label.Length &&
            !(bool)r["saveSubmitted"] && !(bool)r["textVerified"] && d.Keys=="" && d.Buttons=="","Atlas Unicode only without submit");
        verify(Call(s,"type_bookmark",a,true).Str("reason")=="operation_already_seen","Atlas replay");
        a["operationId"]="different-id";
        verify(Call(s,"type_bookmark",a,true).Str("reason")=="stale_frame","Atlas stale frame");
        a=request("mark-two");a["nameFieldReady"]=false;
        verify(Call(s,"type_bookmark",a,true).Str("reason")=="name_field_not_ready","Atlas field acknowledgement");
        a=request("mark-three");a["text"]="oops";
        verify(Call(s,"type_bookmark",a,true).Str("reason")=="unexpected_field","Atlas no arbitrary text");
        d.Label="A001 bad\nname";
        verify(Call(s,"type_bookmark",request("mark-four"),true).Str("reason")=="invalid_bookmark_label","Atlas control characters");
        d.Label="A001 BACK";d.Typed="";d.UnicodeUps=0;d.InterruptTyping=true;
        r=Call(s,"type_bookmark",request("mark-five"),true);
        verify(r.Str("status")=="unconfirmed" && d.Typed=="A" && d.UnicodeUps==1,"Atlas stops on focus loss");
    }
    public static void BurstChecks(Action<bool,string> verify)
    {
        var keys=new KeyBindings(new string[0],new string[0],new CombatProfile());
        var f=new Fake{AllowKeys=true};
        var s=new Session("mouse",f,true,keys);
        var args=PressRequest(s);
        args["key"]="V";args.Remove("waitAfterMs");
        args["burst"]=new Map{{"durationMs",3000},{"fps",10}};
        args["holdMs"]=180;
        int count=0;
        bool heldAtStart=false;
        f.OnCapture=()=>{ if(++count==1) heldAtStart=f.Owned==86; };
        f.DrawPanel=b=>b.SetPixel(57,109,Color.FromArgb(count,40,80));
        var raw=Json.Parse(Json.Encode(s.Call("press_key",args,CancellationToken.None))).AsMap();
        var blocks=raw.Items("content",31);
        var m=Json.Parse((string)blocks[0].AsMap()["text"]).AsMap();
        if(!Equals(raw["isError"],false)) throw new Exception(Json.Encode(m));
        var burst=m["burst"].AsMap();
        var frames=burst.Items("frames",30);
        verify(count==frames.Length && count==blocks.Length-1 && count>=24 && count+(int)burst["missedFrames"]==30 &&
            heldAtStart && f.Keys=="+86-86" && f.Owned==0 && (bool)m["holdCompleted"] && (bool)m["releaseSucceeded"],
            "burst starts during V, one down/up, timed frames only");
        long last=-1;
        bool valid=true;
        for(int i=0;i<count;i++) {
            var frame=frames[i].AsMap();
            long at=Convert.ToInt64(frame["startedMs"]);
            valid&=at>last && at>=Convert.ToInt64(frame["scheduledMs"]) && at<3000 &&
                (int)frame["imageIndex"]==i && (int)frame["frameId"]==i+2;
            last=at;
            using(var buffer=new System.IO.MemoryStream(Convert.FromBase64String((string)blocks[i+1].AsMap()["data"])))
            using(var picture=new Bitmap(buffer))
                valid&=picture.Width==200 && picture.Height==200 && picture.GetPixel(7,9).R==i+1;
        }
        verify(valid,"burst ordered crop pixels, individual ids and capture timestamps");
        Console.WriteLine("Burst: "+count+"/30, started "+frames[0].AsMap()["startedMs"]+".."+last+" ms, held "+m["heldMs"]+" ms");
        f.OnCapture=null;f.DrawPanel=null;
        args["sourceFrameId"]=m["frameId"];args["operationId"]="cannot-reuse";
        verify(Call(s,"press_key",args,true).Str("reason")=="stale_frame","burst never grants an input source");
        foreach(var bad in new[]{"durationMs","fps","waitAfterMs","regions","extra"}) {
            args=PressRequest(s);args.Remove("waitAfterMs");args["burst"]=new Map();
            if(bad=="waitAfterMs") args[bad]=10;
            else if(bad=="regions") args[bad]=new object[]{Crop(25).Items("regions",1)[0],new Map{
                {"name","map"},{"x",0},{"y",0},{"width",30},{"height",30}}};
            else args["burst"].AsMap()[bad]=3001;
            verify(Equals(Call(s,"press_key",args,true)["keyEvents"],0),"burst invalid "+bad+" before input");
        }
        foreach(var reason in new[]{"focus_or_geometry_changed","cancelled","empty_or_failed_capture"}) {
            f=new Fake{AllowKeys=true};s=new Session("mouse",f,true,keys);
            args=PressRequest(s);args.Remove("waitAfterMs");args["key"]="V";args["burst"]=new Map();args["holdMs"]=600;
            using(var cancel=new CancellationTokenSource()) {
                f.OnCapture=()=>{
                    if(reason=="cancelled") cancel.Cancel();
                    else if(reason=="empty_or_failed_capture") throw new InvalidOperationException(reason);
                    else f.Focus=false;
                };
                var fail=Call(s,"press_key",args,true,cancel.Token);
                verify(f.Keys=="+86-86" && f.Owned==0 && fail.Str("reason")==reason && (bool)fail["releaseSucceeded"],
                    "burst interrupted and released once: "+reason);
            }
        }
        f=new Fake{AllowKeys=true};s=new Session("mouse",f,true,keys);
        args=PressRequest(s);args.Remove("waitAfterMs");args["key"]="V";args["holdMs"]=50;
        args["burst"]=new Map{{"durationMs",600}};
        f.OnCapture=()=>Thread.Sleep(240);
        var slow=Call(s,"press_key",args);
        verify(Convert.ToInt64(slow["heldMs"])<220 && (int)slow["burst"].AsMap()["missedFrames"]>0 &&
            f.Keys=="+86-86","burst slow capture neither extends key hold nor fabricates missing frames");
    }
    static void PressChecks(Action<bool,string> verify)
    {
        BookmarkChecks(verify);
        var moved=new Fake{AllowKeys=true};
        var ms=new Session("mouse",moved,true,new KeyBindings("Shift+F"));
        var launch=ComboRequest(ms,"Shift+F");
        launch["waitAfterMs"]=100;
        moved.OnKey=delegate(int code,bool down){if(code==16 && !down){moved.X--;moved.Y+=2;}};
        var late=Call(ms,"press_key",launch);
        verify(late.Str("status")=="captured" && (bool)late["inputCompleted"] && (bool)late["releaseSucceeded"] &&
            moved.Moves==0 && moved.Keys=="+16+70-70-16","Shift+F pointer drift after release keeps the result");
        moved=new Fake{AllowKeys=true};
        ms=new Session("mouse",moved,true,new KeyBindings("Shift+F"));
        launch=ComboRequest(ms,"Shift+F");
        ms.ReflexInput=true;
        moved.X++;
        verify(Call(ms,"press_key",launch,true).Str("reason")=="pointer_moved" && moved.Keys=="",
            "the same drift still ends a key of the reflex");
        var pilot=new KeyBindings(new[]{"Alt+C","Alt+P","Ctrl+D"},new[]{"Ctrl"},new CombatProfile(),true);
        foreach(var pair in new[]{"Alt+P:+18+80-80-18","Ctrl+D:+17+68-68-17","Left:+37-37","Right:+39-39","Up:+38-38","Down:+40-40"}){
            var pilotFields=pair.Split(':');
            var keyboard=new Fake{AllowKeys=true};
            var pilotSession=new Session("mouse",keyboard,true,pilot,true);
            var request=PressRequest(pilotSession);
            request["key"]=pilotFields[0];
            var response=Call(pilotSession,"press_key",request);
            verify(keyboard.Keys==pilotFields[1] && (bool)response["releaseSucceeded"] && keyboard.Owned==0 && keyboard.OwnedModifier==0,"pilot key "+pilotFields[0]);
        }
        var f=new Fake {AllowKeys=true};
        var s=new Session("mouse",f,true);
        verify(!Tools.Allows("mouse","press_key") && !(bool)Call(s,"get_window",new Map())["pressEnabled"] &&
            Call(s,"press_key",PressRequest(s),true).Str("reason")=="unknown_tool" && f.Keys=="",
            "press key requires explicit opt-in");
        foreach (string mode in new[]{"capture","pointer","hover","click","live","demo"})
            if (Tools.Allows(mode,"press_key",true)) throw new Exception("press leaked into "+mode);
        var list=Json.Parse(Json.Encode(Tools.List("mouse","fast",new KeyBindings()))).AsMap().Items("tools",10);
        var entry=Array.Find(list,v=>v.AsMap().Str("name")=="press_key").AsMap();
        var schema=entry["inputSchema"].AsMap();
        var fields=schema["properties"].AsMap();
        verify(list.Length==10 && !Tools.Allows("mouse","keyboard",true) && !Tools.Allows("mouse","execute_sequence",true)
            && !(bool)schema["additionalProperties"] && schema.Items("required",4).Length==4
            && (string)fields["key"].AsMap().Items("enum",1)[0]=="F12" && !fields.ContainsKey("durationMs")
            && (int)fields["waitAfterMs"].AsMap()["default"]==650 && !(bool)entry["annotations"].AsMap()["idempotentHint"],
            "press key advertises a single F12 tap without raw commands");
        s=new Session("mouse",f,true,new KeyBindings());
        var a=PressRequest(s);
        a["waitAfterMs"]=15;
        Call(s,"get_keyboard",new Map {{"keys",new object[]{"F12"}}});
        bool releasedAtCapture=false;
        f.OnCapture=delegate { releasedAtCapture=f.Owned==0 && f.Keys=="+123-123"; };
        var result=Json.Parse(Json.Encode(s.Call("press_key",a,CancellationToken.None))).AsMap();
        var content=result.Items("content",9);
        var r=Json.Parse((string)content[0].AsMap()["text"]).AsMap();
        verify(!(bool)result["isError"] && content.Length==2 && content[1].AsMap().Str("mimeType")=="image/png" &&
            releasedAtCapture && r.Str("status")=="captured" && r.Str("key")=="F12" && (bool)r["releaseSucceeded"] &&
            (int)r["keyEvents"]==2 && (int)r["inputEvents"]==2 && (int)r["completedPresses"]==1 && (int)r["keyPressMs"]>=50 &&
            (int)r["waitedMs"]>=15 && (int)r["buttonEvents"]==0 && (int)r["wheelEvents"]==0 && (int)r["completedMoves"]==0 &&
            (int)r["frameId"]>(int)r["sourceFrameId"] && f.Moves==0 && f.Keys=="+123-123",
            "press key releases before capture and returns one image without moving");
        a["operationId"]="second";
        a["sourceFrameId"]=r["frameId"];
        verify(Call(s,"press_key",a,true).Str("reason")=="stale_frame","press key result cannot authorize more input");
        verify(Call(s,"press_key",PressRequest(s),true).Str("reason")=="operation_already_seen" && f.Keys=="+123-123",
            "press key cannot replay on a new frame");
        a=GestureRequest(s,"scroll");
        a["operationId"]="station-help";
        verify(Call(s,"scroll",a,true).Str("reason")=="operation_already_seen","press key and mouse share operation IDs");
        var pointer=new PointerMotion(f);
        pointer.Observe(0);
        string expired="";
        int x,y;
        try { pointer.ConsumeStationarySource(30001,out x,out y); }
        catch (InvalidOperationException e) { expired=e.Message; }
        verify(expired=="expired_cursor","press key expires with original cursor sample");
        foreach (string reason in new[]{"unsupported_key","invalid_key","unexpected_field","wrong_session","invalid_operationId",
            "invalid_waitAfterMs","invalid_format","invalid_width","focus_or_geometry_changed","already_held",
            "modifier_held","mouse_button_held","cursor_outside_client","stale_frame","escape_stop"})
        {
            f=new Fake {AllowKeys=true};
            s=new Session("mouse",f,false,new KeyBindings());
            if (reason=="cursor_outside_client") f.X=-1;
            if (reason=="mouse_button_held") f.Pressed=1;
            a=PressRequest(s);
            f.Pressed=0;
            switch(reason)
            {
                case "unsupported_key": a["key"]="V"; break;
                case "invalid_key": a["key"]=123; break;
                case "unexpected_field": a["durationMs"]=300; break;
                case "wrong_session": a["sessionId"]="foreign"; break;
                case "invalid_operationId": a.Remove("operationId"); break;
                case "invalid_waitAfterMs": a["waitAfterMs"]=3001; break;
                case "invalid_format": a["format"]="bmp"; break;
                case "invalid_width": a.Items("regions",8)[0].AsMap()["width"]=2222; break;
                case "focus_or_geometry_changed": f.Focus=false; break;
                case "already_held": f.Pressed=123; break;
                case "modifier_held": f.Pressed=18; break;
                case "stale_frame": Call(s,"get_cursor",new Map()); break;
                case "escape_stop": f.Pressed=27; break;
            }
            r=Call(s,"press_key",a,true);
            verify(r.Str("reason")==reason && r.Str("status")=="rejected" && (int)r["inputEvents"]==0 &&
                f.Keys=="" && f.Moves==0 && s.Halted==(reason=="escape_stop"),"press key rejects "+reason);
        }
        foreach (string reason in new[]{"cancelled","focus_or_geometry_changed","mouse_button_held","escape_stop","modifier_held",
            "empty_or_failed_capture","down_failed","up_failed","key_still_held"})
        using (var cancel=new CancellationTokenSource())
        {
            f=new Fake {AllowKeys=true};
            s=new Session("mouse",f,true,new KeyBindings());
            a=PressRequest(s);
            f.OnKey=delegate(int code,bool down) {
                if (!down)
                {
                    if (reason=="up_failed") throw new InvalidOperationException(reason);
                    if (reason=="key_still_held") f.Pressed=123;
                    return;
                }
                if (reason=="down_failed") throw new InvalidOperationException(reason);
                if (reason=="cancelled") cancel.Cancel();
                if (reason=="focus_or_geometry_changed") f.Focus=false;
                if (reason=="mouse_button_held") f.Pressed=1;
                if (reason=="escape_stop") f.Pressed=27;
                if (reason=="modifier_held") f.Pressed=17;
                if (reason=="empty_or_failed_capture") f.FailCapture=true;
            };
            r=Call(s,"press_key",a,true,cancel.Token);
            bool fail=reason=="up_failed" || reason=="key_still_held";
            int count=reason=="down_failed"?0:reason=="up_failed"?1:2;
            verify((bool)r["inputCompleted"]==(reason=="empty_or_failed_capture" || reason=="key_still_held") &&
                (bool)r["releaseSucceeded"]==!fail && !(bool)r["visualConfirmed"],"independent outcome "+reason);
            verify(r.Str("status")=="unconfirmed" && r.Str("reason")==reason && (int)r["inputEvents"]==count &&
                f.Keys==(count==0?"":count==1?"+123":"+123-123") && f.Owned==(count==1?123:0) &&
                (bool)r["releaseSucceeded"]==!fail && s.ReleaseFailed==fail && s.Halted==(fail || reason=="escape_stop"),
                "press key handles "+reason+" without replay");
        }
    }

    static Map ComboRequest(Session s,string key="Alt+C")
    {
        var a=PressRequest(s);
        a["key"]=key;
        a["operationId"]="combo-test";
        return a;
    }

    static void ComboChecks(Action<bool,string> verify)
    {
        var config=new KeyBindings("Alt+C","Ctrl+F","Shift+1");
        var f=new Fake {AllowKeys=true};
        var s=new Session("mouse",f,true,config);
        var list=Json.Parse(Json.Encode(Tools.List("mouse","fast",config))).AsMap().Items("tools",10);
        var entry=Array.Find(list,v=>v.AsMap().Str("name")=="press_key").AsMap();
        var options=entry["inputSchema"].AsMap()["properties"].AsMap()["key"].AsMap().Items("enum",4);
        verify(list.Length==10 && String.Join(",",options)=="F12,Alt+C,Ctrl+F,Shift+1" &&
            Json.Encode(Call(s,"get_window",new Map())["allowedKeys"])==Json.Encode(options),
            "combo schema matches session bindings");
        verify(config.ContainsCode(18) && config.ContainsCode(67) && !config.ContainsCode(9) &&
            !config.ContainsCode(91) && !config.ContainsCode(115),"combo native codes follow configured bindings");
        foreach (string name in new[]{"Alt+F4","Ctrl+Alt+C","Win+R","Alt+Tab","Alt+","Ctrl+Escape","alt+c","Alt+C","Shift++"})
        {
            bool rejected=false;
            try { new KeyBindings("Alt+C",name); }
            catch (ArgumentException ex) { rejected=ex.Message=="invalid_combo"; }
            verify(rejected,"combo disallows invalid or duplicate configuration "+name);
        }
        foreach (string name in new[]{"Alt","C","Ctrl+C","Alt+F","Shift+C","Alt+c","Alt+C+F","Ctrl+Alt+Delete"})
        {
            var r=Call(s,"press_key",ComboRequest(s,name),true);
            verify(r.Str("reason")=="unsupported_key" && (int)r["keyEvents"]==0 && f.Keys=="",
                "combo rejects unconfigured chord "+name);
        }
        var basic=new Session("mouse",f,true,new KeyBindings());
        verify(Call(basic,"press_key",ComboRequest(basic),true).Str("reason")=="unsupported_key",
            "combo unavailable with plain --press");
        foreach (string name in new[]{"Alt+C","Ctrl+F","Shift+1"})
        {
            f=new Fake {AllowKeys=true};
            s=new Session("mouse",f,true,config);
            var a=ComboRequest(s,name);
            bool released=false;
            f.OnCapture=delegate { released=f.Owned==0 && f.OwnedModifier==0; };
            var r=Call(s,"press_key",a);
            string expected=name=="Alt+C"?"+18+67-67-18":name=="Ctrl+F"?"+17+70-70-17":"+16+49-49-16";
            verify(f.Keys==expected && released && r.Str("status")=="captured" && r.Str("key")==name &&
                (int)r["inputEvents"]==4 && (int)r["keyEvents"]==4 && (int)r["completedPresses"]==1 &&
                (bool)r["releaseSucceeded"] && (int)r["completedMoves"]==0 && f.Moves==0 &&
                r.Items("regions",8).Length==1 && !s.Halted,"combo reverse release and image "+name);
            verify(Call(s,"press_key",ComboRequest(s,name),true).Str("reason")=="operation_already_seen" &&
                f.Keys==expected,"combo refuses replay "+name);
        }
        foreach (int held in new[]{16,17,18,67,91,1})
        {
            f=new Fake {AllowKeys=true};
            s=new Session("mouse",f,true,config);
            var a=ComboRequest(s);
            f.Pressed=held;
            var r=Call(s,"press_key",a,true);
            verify((int)r["keyEvents"]==0 && f.Keys=="" && r.Str("status")=="rejected" && f.Pressed==held,
                "combo does not touch operator input "+held);
        }
        foreach (string scenario in new[]{"modifier_down","primary_down","cancel_first","cancel_second","escape","focus_first",
            "focus_second","foreign_key","other_modifier","right_alt","modifier_lost","primary_up","modifier_up","both_up",
            "stuck_modifier","stuck_primary","failed_capture"})
        using (var token=new CancellationTokenSource())
        {
            f=new Fake {AllowKeys=true};
            s=new Session("mouse",f,true,config);
            var a=ComboRequest(s);
            f.OnKey=delegate(int code,bool down) {
                if (!down)
                {
                    if (scenario=="both_up" || scenario==(code==18?"modifier_up":"primary_up"))
                        throw new InvalidOperationException("up_failed");
                    if (scenario=="stuck_modifier" && code==18) f.Pressed=18;
                    if (scenario=="stuck_primary" && code==67) f.Pressed=67;
                    return;
                }
                if (scenario==(code==18?"modifier_down":"primary_down")) throw new InvalidOperationException("down_failed");
                if (scenario==(code==18?"cancel_first":"cancel_second")) token.Cancel();
                if (scenario==(code==18?"focus_first":"focus_second")) f.Focus=false;
                if (scenario=="escape" && code==67) f.Pressed=27;
                if (scenario=="foreign_key") f.Pressed=67;
                if (scenario=="other_modifier") f.Pressed=17;
                if (scenario=="right_alt") f.Pressed=165;
                if (scenario=="modifier_lost") f.ModifierLost=true;
                if (scenario=="failed_capture") f.FailCapture=true;
            };
            var r=Call(s,"press_key",a,true,token.Token);
            bool failed=scenario.EndsWith("_up") || scenario.StartsWith("stuck_");
            bool first=scenario.EndsWith("_first") || scenario=="primary_down" || scenario=="other_modifier" ||
                scenario=="foreign_key" || scenario=="right_alt" || scenario=="modifier_lost";
            string expected=scenario=="modifier_down"?"":first?"+18-18":
                scenario=="primary_up"?"+18+67-18":scenario=="modifier_up"?"+18+67-67":scenario=="both_up"?"+18+67":"+18+67-67-18";
            string reason=scenario.EndsWith("_down")?"down_failed":scenario.EndsWith("_up")?"up_failed":
                scenario.StartsWith("stuck_")?"key_still_held":scenario.StartsWith("focus_")?"focus_or_geometry_changed":
                scenario.StartsWith("cancel_")?"cancelled":scenario=="escape"?"escape_stop":scenario=="foreign_key"?"already_held":
                scenario=="failed_capture"?"empty_or_failed_capture":scenario=="modifier_lost"?"modifier_lost":"modifier_held";
            verify(r.Str("status")=="unconfirmed" && r.Str("reason")==reason && f.Keys==expected && (int)r["inputEvents"]==expected.Length/3 &&
                (int)r["completedPresses"]==(expected=="+18+67-67-18" && !failed?1:0) &&
                (bool)r["releaseSucceeded"]==!failed && s.Halted==(failed || scenario=="escape") &&
                (failed || f.Owned==0 && f.OwnedModifier==0) && !r.ContainsKey("frameId"),
                "combo cleanup "+scenario);
        }
    }

    static void HoldChecks(Action<bool,string> verify)
    {
        var bindings=new KeyBindings("Alt+C","Ctrl+F","Shift+1");
        var list=Json.Parse(Json.Encode(Tools.List("mouse","fast",bindings))).AsMap().Items("tools",10);
        var schema=Array.Find(list,v=>v.AsMap().Str("name")=="press_key").AsMap()["inputSchema"].AsMap();
        var field=schema["properties"].AsMap()["holdMs"].AsMap();
        verify(field.Str("type")=="integer" && (int)field["minimum"]==10 && (int)field["maximum"]==3000 &&
            (int)field["default"]==50 && !Array.Exists(schema.Items("required",4),v=>(string)v=="holdMs"),
            "timed hold optional and bounded");
        foreach (object bad in new object[]{null,false,"100",9,0,-1,3001,10.5,Int32.MaxValue})
        {
            var f=new Fake {AllowKeys=true};
            var s=new Session("mouse",f,true,bindings);
            var a=ComboRequest(s);
            a["holdMs"]=bad;
            var r=Call(s,"press_key",a,true);
            a["holdMs"]=100;
            verify(r.Str("reason")=="invalid_holdMs" && r.Str("status")=="rejected" && !(bool)r["holdCompleted"] &&
                r["heldMs"]==null && (int)r["inputEvents"]==0 && Call(s,"press_key",a,true).Str("reason")=="stale_frame" &&
                f.Keys=="","timed hold rejects "+Json.Encode(bad)+" before modifier down");
        }
        foreach (string name in new[]{"F12","Alt+C","Ctrl+F","Shift+1","default"})
        {
            var f=new Fake {AllowKeys=true};
            var s=new Session("mouse",f,name!="Ctrl+F",bindings);
            bool single=name=="F12" || name=="default";
            var a=single?PressRequest(s):ComboRequest(s,name);
            int hold=name=="F12"?180:name=="Alt+C"?3000:name=="Ctrl+F"?10:name=="Shift+1"?100:50;
            if (name!="default") a["holdMs"]=hold;
            a["waitAfterMs"]=25;
            var watch=new System.Diagnostics.Stopwatch();
            long untilCapture=-1;
            bool released=false;
            f.OnKey=delegate(int code,bool down) {
                if (code>=16 && code<=18) return;
                if (down) watch.Start(); else watch.Stop();
            };
            f.OnCapture=delegate { released=f.Owned==0 && f.OwnedModifier==0; untilCapture=watch.ElapsedMilliseconds; };
            var r=Call(s,"press_key",a);
            int measured=(int)r["heldMs"];
            verify(released && (int)r["holdMs"]==hold && measured>=hold && untilCapture>=hold &&
                (int)r["keyPressMs"]>=measured && (int)r["waitedMs"]>=25 && (int)r["stepsAndWaitMs"]>=measured+25 &&
                (bool)r["holdCompleted"] && (bool)r["releaseSucceeded"] && (int)r["completedPresses"]==1 &&
                (int)r["inputEvents"]==(single?2:4) && (int)r["keyEvents"]==(single?2:4) && f.Moves==0,
                "timed hold "+name+" requested "+hold+" ms measured "+measured+" ms");
        }
        foreach (string scenario in new[]{"cancelled","escape_stop","focus_or_geometry_changed","moved_mouse",
            "modifier_held","mouse_button_held","key_lost","modifier_lost","up_failed","empty_or_failed_capture","first_read_lag"})
        using (var cancel=new CancellationTokenSource())
        {
            var f=new Fake {AllowKeys=true};
            var s=new Session("mouse",f,true,bindings);
            bool single=scenario=="escape_stop" || scenario=="key_lost";
            var a=single?PressRequest(s):ComboRequest(s);
            bool moves=scenario=="moved_mouse",works=moves || scenario=="first_read_lag";
            bool complete=scenario=="empty_or_failed_capture" || works;
            int hold=complete || scenario=="up_failed"?100:3000;
            a["holdMs"]=hold;
            int samples=0;
            f.DuringHold=delegate {
                samples++;
                if (scenario=="first_read_lag") f.KeyLost=samples==1;
                if (samples!=2) return;
                if (scenario=="cancelled") cancel.Cancel();
                if (scenario=="escape_stop") f.Pressed=27;
                if (scenario=="focus_or_geometry_changed") f.Focus=false;
                if (moves) f.X++;
                if (scenario=="modifier_held") f.Pressed=17;
                if (scenario=="mouse_button_held") f.Pressed=1;
                if (scenario=="key_lost") f.KeyLost=true;
                if (scenario=="modifier_lost") f.ModifierLost=true;
                if (scenario=="empty_or_failed_capture") f.FailCapture=true;
            };
            bool failedUp=scenario=="up_failed";
            if (failedUp) f.OnKey=delegate(int code,bool down) {
                if (!down && code==67) throw new InvalidOperationException("up_failed");
            };
            var r=Call(s,"press_key",a,!works,cancel.Token);
            verify(samples>=2 && (int)r["holdMs"]==hold && (bool)r["holdCompleted"]==complete &&
                (works ? r.Str("status")=="captured" && f.Moves==0 :
                    r.Str("status")=="unconfirmed" && r.Str("reason")==scenario && !r.ContainsKey("frameId")) &&
                (failedUp ? r["heldMs"]==null : ((int)r["heldMs"]>=hold)==complete) &&
                (bool)r["releaseSucceeded"]==!failedUp && f.OwnedModifier==0 && f.Owned==(failedUp?67:0) &&
                f.Keys==(single?"+123-123":failedUp?"+18+67-18":"+18+67-67-18") &&
                s.Halted==(scenario=="escape_stop" || failedUp),"timed hold handles "+scenario);
        }
    }

    static void ModifierTimingChecks(Action<bool,string> verify)
    {
        var ctrl=new KeyBindings(new[]{"Alt+C"},new[]{"Ctrl"});
        foreach (string field in new[]{"modifierLeadMs","modifierTailMs"})
        {
            foreach (object bad in new object[]{field=="modifierLeadMs"?19:-1,501,null,true,"100",1.5})
            {
                var f=new Fake {AllowKeys=true,AllowButtons=true};
                var s=new Session("mouse",f,true,ctrl);
                var a=ClickRequest(s,"left");
                a["modifier"]="Ctrl"; a[field]=bad;
                var r=Call(s,"click",a,true);
                verify(r.Str("reason")=="invalid_"+field && f.Keys=="" && f.Buttons=="" && f.Moves==0,
                    field+" rejects "+Json.Encode(bad)+" before movement");
            }
            var empty=new Fake {AllowKeys=true,AllowButtons=true};
            var session=new Session("mouse",empty,true,ctrl);
            var plain=ClickRequest(session,"left");
            plain[field]=100;
            verify(Call(session,"click",plain,true).Str("reason")=="modifier_required" && empty.Moves==0 &&
                empty.Keys=="" && empty.Buttons=="",field+" requires an explicit modifier");
        }
        foreach (var pair in new[]{new[]{20,100},new[]{120,0},new[]{120,80},new[]{500,500}})
        {
            var f=new Fake {AllowKeys=true,AllowButtons=true};
            var s=new Session("mouse",f,true,ctrl);
            var a=ClickRequest(s,"left");
            a["modifier"]="Ctrl"; a["modifierLeadMs"]=pair[0]; a["modifierTailMs"]=pair[1];
            var timer=new System.Diagnostics.Stopwatch();
            long lead=-1,tail=-1;
            f.OnKey=delegate(int code,bool down) { if (down) timer.Start(); else tail=timer.ElapsedMilliseconds; };
            f.OnButton=delegate(bool down) { if (down) lead=timer.ElapsedMilliseconds; else timer.Restart(); };
            var r=Call(s,"click",a);
            verify(lead>=pair[0] && tail>=pair[1] && (int)r["modifierLeadMs"]==pair[0] &&
                (int)r["modifierTailMs"]==pair[1] && Convert.ToDouble(r["modifierLeadActualMs"])>=pair[0] &&
                Convert.ToDouble(r["modifierTailActualMs"])>=pair[1] && (int)r["completedClicks"]==1 &&
                f.Owned==0 && f.OwnedModifier==0 && f.Keys=="+17-17" && f.Buttons=="+1-1",
                "modifier lead and tail measured independently "+pair[0]+"/"+pair[1]);
        }
        foreach (string reason in new[]{"cancelled","escape_stop","focus_or_geometry_changed",
            "pointer_moved","modifier_lost","button_up"})
        using (var cancel=new CancellationTokenSource())
        {
            var f=new Fake {X=30,Y=160,AllowKeys=true,AllowButtons=true};
            var s=new Session("mouse",f,true,ctrl);
            var a=ClickRequest(s,"left");
            a["modifier"]="Ctrl"; a["modifierTailMs"]=500;
            var timer=new System.Diagnostics.Stopwatch();
            f.OnButton=delegate(bool down) {
                if (down) return;
                timer.Start();
                switch (reason)
                {
                    case "cancelled": cancel.Cancel(); break;
                    case "escape_stop": f.Pressed=27; break;
                    case "focus_or_geometry_changed": f.Focus=false; break;
                    case "pointer_moved": f.X++; break;
                    case "modifier_lost": f.ModifierLost=true; break;
                    case "button_up": throw new InvalidOperationException(reason);
                }
            };
            f.OnKey=delegate(int code,bool down) { if (!down) timer.Stop(); };
            var r=Call(s,"click",a,true,cancel.Token);
            bool failed=reason=="button_up";
            verify(timer.ElapsedMilliseconds<400 && r.Str("reason")==reason && r.Str("status")=="unconfirmed" &&
                f.OwnedModifier==0 && f.Keys=="+17-17" && f.Buttons==(failed?"+1":"+1-1") &&
                (int)r["completedClicks"]==(failed?0:1) && (r.Get("modifierTailActualMs")==null)==failed &&
                s.Halted==(failed || reason=="escape_stop") && !r.ContainsKey("frameId"),
                "modifier tail interrupted without delayed release "+reason);
        }
    }
    static void ModifiedClickChecks(Action<bool,string> verify)
    {
        var ctrl=new KeyBindings(new[]{"Alt+C"},new[]{"Ctrl"});
        verify(ctrl.ContainsCode(17) && ctrl.ContainsCode(18) && !ctrl.ContainsCode(16) &&
            String.Join(",",ctrl.Names)=="F12,Alt+C","modified click native and press permissions are separate");
        foreach (var invalid in new[]{new[]{"Win"},new[]{"Ctrl","Ctrl"},new[]{"alt"},new[]{"Ctrl+Shift"},new[]{""}})
        {
            bool rejected=false;
            try { new KeyBindings(new string[0],invalid); }
            catch(ArgumentException ex) { rejected=ex.Message=="invalid_click_modifier"; }
            verify(rejected,"modified click invalid startup permission "+String.Join(",",invalid));
        }
        foreach (string mode in new[]{"mouse","click"})
        {
            var bindings=mode=="mouse"?new KeyBindings("Ctrl+F"):ctrl;
            var list=Json.Parse(Json.Encode(Tools.List(mode,"normal",bindings))).AsMap().Items("tools",10);
            var entry=Array.Find(list,v=>v.AsMap().Str("name")=="click").AsMap();
            var f=new Fake {AllowKeys=true,AllowButtons=true};
            var s=new Session(mode,f,true,bindings);
            var a=ClickRequest(s,"left");
            a["modifier"]="Ctrl";
            verify(!entry["inputSchema"].AsMap()["properties"].AsMap().ContainsKey("modifier") &&
                !entry["inputSchema"].AsMap()["properties"].AsMap().ContainsKey("modifierLeadMs") &&
                !entry["inputSchema"].AsMap()["properties"].AsMap().ContainsKey("modifierTailMs") &&
                Call(s,"click",a,true).Str("reason")=="unsupported_click_modifier" && f.Keys=="" && f.Buttons=="" && f.Moves==0,
                "modified click needs explicit permission in "+mode);
        }
        foreach (string name in new[]{"Ctrl","Shift","Alt"})
        {
            var f=new Fake {AllowKeys=true,AllowButtons=true};
            var s=new Session("mouse",f,name!="Shift",new KeyBindings(new string[0],new[]{name}));
            var a=ClickRequest(s,"left");
            a["modifier"]=name;
            int vk=name=="Ctrl"?17:name=="Shift"?16:18;
            string trace="";
            f.AfterMove=delegate {trace+=f.OwnedModifier==0?"M":"?";};
            f.OnKey=delegate(int code,bool down) {
                trace+=code==vk && f.Owned==0 && f.X==30 && f.Y==160?(down?"K":"k"):"?";
            };
            f.OnButton=delegate(bool down) {trace+=f.Held(vk)?(down?"B":"b"):"?";};
            f.OnCapture=delegate { trace+=f.Owned==0 && f.OwnedModifier==0?"C":"?"; };
            var r=Call(s,"click",a);
            verify(trace=="MKBbkC" && r.Str("modifier")==name && (int)r["modifierHeldMs"]>=50 &&
                (int)r["modifierLeadMs"]==20 && (int)r["modifierTailMs"]==0 &&
                (int)r["clickMs"]>=(int)r["modifierHeldMs"] && (bool)r["releaseSucceeded"] &&
                (int)r["keyEvents"]==2 && (int)r["buttonEvents"]==2 && (int)r["inputEvents"]==5 &&
                (int)r["completedClicks"]==1 && (int)r["wheelEvents"]==0,
                "modified click ordered move, key, button, reverse release, capture "+name);
            f.OnCapture=null;
            var next=PressRequest(s);
            next["operationId"]=a["operationId"];
            verify(Call(s,"press_key",next,true).Str("reason")=="operation_already_seen" && trace=="MKBbkC",
                "modified click rejects cross-tool replay "+name);
        }
        foreach (string scenario in new[]{"right","double","Alt","ctrl","drag","hover","scroll","null","array",
            "wrong_session","stale_frame","modifier_held","mouse_button_held","target_not_in_source","invalid_format"})
        {
            var f=new Fake {AllowKeys=true,AllowButtons=true,AllowWheel=true};
            var s=new Session("mouse",f,true,ctrl);
            string tool=scenario=="drag" || scenario=="scroll" || scenario=="hover"?scenario:"click";
            var a=tool=="click"?ClickRequest(s,"left"):tool=="hover"?HoverRequest(s):GestureRequest(s,tool);
            a["modifier"]="Ctrl";
            string reason=scenario;
            switch(scenario)
            {
                case "right": case "double": a["kind"]=scenario; reason="modifier_requires_left_click"; break;
                case "Alt": case "ctrl": a["modifier"]=scenario; reason="unsupported_click_modifier"; break;
                case "drag": case "scroll": case "hover": reason="unexpected_field"; break;
                case "null": a["modifier"]=null; reason="invalid_modifier"; break;
                case "array": a["modifier"]=new[]{"Ctrl"}; reason="invalid_modifier"; break;
                case "wrong_session": a["sessionId"]="wrong"; break;
                case "stale_frame": Call(s,"get_cursor",new Map()); break;
                case "modifier_held": f.Pressed=17; break;
                case "mouse_button_held": f.Pressed=1; break;
                case "target_not_in_source": a["x"]=222; break;
                case "invalid_format": a["format"]="gif"; break;
            }
            var r=Call(s,tool,a,true);
            verify(r.Str("reason")==reason && r.Str("status")=="rejected" && f.Keys=="" &&
                f.Buttons=="" && f.Moves==0 && f.Notches==0,"modified click preflight "+scenario);
        }
        foreach (string scenario in new[]{"key_down","button_down","button_up","key_up","both_up","stuck_key","stuck_button",
            "cancel_key","cancel_button","focus_key","focus_button","escape_key","escape_button","right_ctrl","pointer_moved",
            "lost_after_down","modifier_lost","button_lost","failed_capture"})
        using (var cancel=new CancellationTokenSource())
        {
            var f=new Fake {AllowKeys=true,AllowButtons=true,X=30,Y=160};
            var s=new Session("mouse",f,true,ctrl);
            var a=ClickRequest(s,"left");
            a["modifier"]="Ctrl";
            f.OnKey=delegate(int code,bool down) {
                if (down)
                {
                    if (scenario=="key_down") throw new InvalidOperationException(scenario);
                    if (scenario=="cancel_key") cancel.Cancel();
                    if (scenario=="focus_key") f.Focus=false;
                    if (scenario=="escape_key") f.Pressed=27;
                    if (scenario=="right_ctrl") f.Pressed=163;
                    if (scenario=="modifier_lost") f.ModifierLost=true;
                }
                else
                {
                    if (scenario=="key_up" || scenario=="both_up") throw new InvalidOperationException("key_up");
                    if (scenario=="stuck_key") f.Pressed=17;
                }
            };
            f.OnButton=delegate(bool down) {
                if (down)
                {
                    if (scenario=="button_down") throw new InvalidOperationException(scenario);
                    if (scenario=="cancel_button") cancel.Cancel();
                    if (scenario=="focus_button") f.Focus=false;
                    if (scenario=="escape_button") f.Pressed=27;
                    if (scenario=="pointer_moved") f.X++;
                    if (scenario=="button_lost") f.KeyLost=true;
                    if (scenario=="lost_after_down") f.ModifierLost=true;
                    if (scenario=="failed_capture") f.FailCapture=true;
                }
                else
                {
                    if (scenario=="button_up" || scenario=="both_up") throw new InvalidOperationException("button_up");
                    if (scenario=="stuck_button") f.Pressed=1;
                }
            };
            var r=Call(s,"click",a,true,cancel.Token);
            bool failedKey=scenario=="key_up" || scenario=="both_up";
            bool failedButton=scenario=="button_up" || scenario=="both_up";
            bool failed=failedKey || failedButton || scenario.StartsWith("stuck_");
            bool beforeButton=scenario=="key_down" || scenario=="button_down" || scenario=="modifier_lost" ||
                scenario=="right_ctrl" || scenario=="focus_key" || scenario=="cancel_key" || scenario=="escape_key";
            int keys=scenario=="key_down"?0:failedKey?1:2;
            int buttons=beforeButton?0:failedButton?1:2;
            string reason=scenario.StartsWith("stuck_")?"input_still_held":scenario.StartsWith("cancel_")?"cancelled":
                scenario.StartsWith("escape_")?"escape_stop":scenario.StartsWith("focus_")?"focus_or_geometry_changed":
                scenario=="right_ctrl"?"modifier_held":scenario=="failed_capture"?"empty_or_failed_capture":
                scenario=="lost_after_down"?"modifier_lost":scenario=="both_up"?"key_up":scenario;
            verify(r.Str("reason")==reason && r.Str("status")=="unconfirmed" && !r.ContainsKey("frameId") &&
                (int)r["keyEvents"]==keys && (int)r["buttonEvents"]==buttons && (int)r["inputEvents"]==keys+buttons &&
                f.Keys==(keys==0?"":keys==1?"+17":"+17-17") && f.Buttons==(buttons==0?"":buttons==1?"+1":"+1-1") &&
                f.Owned==(failedButton?1:0) && f.OwnedModifier==(failedKey?17:0) && (bool)r["releaseSucceeded"]==!failed &&
                s.Halted==(failed || scenario.StartsWith("escape_")),"modified click cleanup "+scenario);
        }
    }

    static void MouseChecks(Action<bool,string> verify)
    {
        const string mode="mouse";
        var tools=Json.Parse(Json.Encode(Tools.List(mode))).AsMap().Items("tools",9);
        var names=new System.Collections.Generic.HashSet<string>();
        foreach (object entry in tools) names.Add(entry.AsMap().Str("name"));
        verify(names.SetEquals(new[]{"get_window","get_cursor","get_keyboard","screenshot","move_cursor","hover","click","drag","scroll"})
            && !Tools.Allows(mode,"keyboard") && !Tools.Allows(mode,"mouse") && !Tools.Allows(mode,"execute_sequence"),
            "mouse server lists nine bounded tools and rejects raw actions");
        foreach (string other in new[]{"demo","live","capture","pointer","hover","click"})
            if (Tools.Allows(other,"drag") || Tools.Allows(other,"scroll")) throw new Exception("leaked gesture");
        var f=new Fake {AllowButtons=true,AllowWheel=true};
        var s=new Session(mode,f);
        var a=GestureRequest(s,"drag");
        var pos=Request(s);
        verify((string)Call(s,"drag",a,true)["reason"]=="stale_frame" && f.Moves==0,
            "mouse get_cursor invalidates prior image source");
        verify((string)Call(s,"move_cursor",pos)["mode"]==mode && f.X==1007,"mouse move_cursor with own sample");
        pos=Request(s);
        a=HoverRequest(s);
        verify((string)Call(s,"move_cursor",pos,true)["reason"]=="get_cursor_required","mouse image supersedes cursor");
        verify((string)Call(s,"hover",a)["status"]=="captured" && f.X==30,"mouse hover");
        verify((int)Call(s,"click",ClickRequest(s,"left"))["buttonEvents"]==2 && f.Owned==0,"mouse click");
        f=new Fake {AllowButtons=true};
        s=new Session(mode,f);
        a=GestureRequest(s,"drag");
        int heldMoves=0;
        var start=Point.Empty;
        var end=Point.Empty;
        f.AfterMove=delegate { if (f.Owned==1) heldMoves++; };
        f.OnButton=delegate(bool down) { if(down) start=new Point(f.X,f.Y); else end=new Point(f.X,f.Y); };
        f.OnCapture=delegate { if (f.Owned!=0) throw new Exception("capture before release"); };
        var data=Call(s,"drag",a);
        var leg=data["dragMotion"].AsMap();
        verify(start==new Point(30,160) && end==new Point(142,210) && heldMoves>1 && f.Owned==0 &&
            (int)leg["completedMoves"]==heldMoves && (int)data["completedMoves"]==heldMoves+1 &&
            (int)data["inputEvents"]==heldMoves+3 && (int)data["buttonEvents"]==2 && (int)data["completedClicks"]==0 &&
            (bool)data["releaseSucceeded"] && (string)data["status"]=="captured","approach, held drag, release, capture at 120 DPI");
        verify((string)Call(s,"drag",a,true)["reason"]=="operation_already_seen" && f.Buttons=="+1-1",
            "drag deduplicated");
        a=GestureRequest(s,"scroll"); a["operationId"]="test-drag";
        verify((string)Call(s,"scroll",a,true)["reason"]=="operation_already_seen" && f.Notches==0,
            "cross-tool replay is rejected");
        foreach (int ticks in new[]{-3,2})
        {
            f=new Fake {AllowWheel=true};
            s=new Session(mode,f);
            a=GestureRequest(s,"scroll"); a["ticks"]=ticks;
            data=Call(s,"scroll",a);
            verify(f.Notches==Math.Abs(ticks) && f.Ticks==ticks && (int)data["wheelEvents"]==f.Notches &&
                (int)data["ticksSent"]==ticks && (int)data["buttonEvents"]==0 && (int)data["inputEvents"]==1+f.Notches &&
                (int)data["keyEvents"]==0 && f.X==30 && f.Y==160,"signed single-notch scroll "+ticks);
        }
        foreach (string reason in new[]{"drag_too_short","drag_not_in_source","invalid_toX","invalid_toY","invalid_dragMs",
            "invalid_ticks","too_many_ticks","unexpected_field","point_obstructed","invalid_format","invalid_width"})
        {
            f=new Fake {AllowButtons=true,AllowWheel=true,X=30,Y=160};
            s=new Session(mode,f);
            string tool=reason.Contains("ticks")?"scroll":"drag";
            a=GestureRequest(s,tool);
            switch(reason)
            {
                case "drag_too_short": a["toX"]=37; a["toY"]=159; break;
                case "drag_not_in_source": a["toX"]=200; break;
                case "invalid_toX": a["toX"]=1920; break;
                case "invalid_toY": a["toY"]=-1; break;
                case "invalid_dragMs": a["dragMs"]=99; break;
                case "invalid_ticks": a["ticks"]=0; break;
                case "too_many_ticks": a["ticks"]=-11; break;
                case "unexpected_field": a["button"]="right"; break;
                case "point_obstructed": f.BlockedPoint=new Point(142,210); break;
                case "invalid_format": a["format"]="jpg"; break;
                case "invalid_width": a.Items("regions",8)[0].AsMap()["width"]=1921; break;
            }
            var r=Call(s,tool,a,true);
            verify((string)r["reason"]==(reason=="too_many_ticks"?"invalid_ticks":reason) &&
                (string)r["status"]=="rejected" && f.Buttons=="" && f.Moves==0 && f.Notches==0,"mouse preflight "+reason);
        }
        foreach (string reason in new[]{"cancelled","escape_stop","focus_or_geometry_changed","pointer_moved",
            "mouse_button_held","modifier_held","release_failed","empty_or_failed_capture"})
        using (var cts=new CancellationTokenSource())
        {
            f=new Fake {AllowButtons=true,X=30,Y=160};
            s=new Session(mode,f);
            a=GestureRequest(s,"drag");
            f.AfterMove=delegate {
                if (reason=="cancelled") cts.Cancel();
                if (reason=="escape_stop") f.Pressed=27;
                if (reason=="focus_or_geometry_changed") f.Focus=false;
                if (reason=="pointer_moved") f.X=925;
                if (reason=="mouse_button_held") f.Pressed=2;
                if (reason=="modifier_held") f.Pressed=16;
            };
            bool failed=reason=="release_failed";
            if (failed) f.OnButton=delegate(bool down) { if (!down) throw new InvalidOperationException("release_failed"); };
            f.FailCapture=reason=="empty_or_failed_capture";
            var r=Call(s,"drag",a,true,cts.Token);
            verify((string)r["reason"]==reason && (string)r["status"]=="unconfirmed" &&
                (bool)r["releaseSucceeded"]==!failed && f.Owned==(failed?1:0) && f.Buttons==(failed?"+1":"+1-1") &&
                s.Halted==(reason=="escape_stop" || failed) && (failed || f.FailCapture || f.Moves==1) &&
                (reason!="pointer_moved" || f.X==925),"drag cleanup "+reason);
        }
        foreach (string reason in new[]{"cancelled","focus_or_geometry_changed","pointer_moved","escape_stop"})
        using (var cts=new CancellationTokenSource())
        {
            f=new Fake {AllowWheel=true};
            s=new Session(mode,f);
            a=GestureRequest(s,"scroll");
            f.OnWheel=delegate {
                if(reason=="cancelled") cts.Cancel();
                if(reason=="focus_or_geometry_changed") f.Focus=false;
                if(reason=="pointer_moved") f.X++;
                if(reason=="escape_stop") f.Pressed=27;
            };
            var r=Call(s,"scroll",a,true,cts.Token);
            verify((string)r["reason"]==reason && (string)r["status"]=="unconfirmed" && f.Notches==1 &&
                (int)r["wheelEvents"]==1 && (int)r["ticksSent"]==-1 && f.Buttons=="","scroll interrupted "+reason);
        }
    }

    // Test-only path. All actions use the same in-memory demo scene and a fixed
    // start point. Timing excludes setup and the reference image.
    public static void Benchmark()
    {
        var demo=new Demo();
        var s=new Session("mouse",demo,true);
        var view=new Map {{"regions",new object[] {new Map {
            {"name","board"},{"x",640},{"y",300},{"width",480},{"height",320}
        }}}};
        int op=0;
        Console.WriteLine("Demo device, in-process, one 480x320 JPEG, milliseconds");
        foreach(string action in new[]{"click","drag","scroll","hover"})
        {
            var normal=new System.Collections.Generic.List<long>();
            var fast=new System.Collections.Generic.List<long>();
            for(int i=0;i<7;i++)
            {
                bool quick=i==0 || i==2 || i==3 || i==6;
                demo.Move(710,410);
                var before=Call(s,"screenshot",view);
                var a=new Map(view) {
                    {"sessionId",s.Id},{"sourceFrameId",before["frameId"]},{"x",850},{"y",460},
                    {"speed",quick?"fast":"normal"}
                };
                if(action!="hover") a["operationId"]="bench-"+(++op);
                if(action=="drag") {a["toX"]=910;a["toY"]=420;}
                if(action=="scroll") a["ticks"]=-2;
                if(action=="click") a["kind"]="left";
                var elapsed=System.Diagnostics.Stopwatch.StartNew();
                var r=Call(s,action,a);
                elapsed.Stop();
                var pos=demo.ReadCursor();
                if(r.Str("status")!="captured" || (int)r["pixels"]!=480*320 || (int)r["imageBytes"]<=0 ||
                    (int)pos["x"]!=(action=="drag"?910:850) || (int)pos["y"]!=(action=="drag"?420:460) ||
                    demo.Held(1) || demo.Held(2) || (action!="hover" && !(bool)r["releaseSucceeded"]))
                    throw new Exception("Invalid benchmark result "+action);
                if(i!=0) (quick?fast:normal).Add(elapsed.ElapsedMilliseconds);
            }
            normal.Sort(); fast.Sort();
            Console.WriteLine("{0}: normal=[{1}] fast=[{2}] median {3} -> {4} ms",action,
                String.Join(",",normal),String.Join(",",fast),normal[1],fast[1]);
        }
    }

    public static void Run(Action<bool,string> verify)
    {
        MouseChecks(verify);
        KeyboardChecks(verify);
        PressChecks(verify);
        BurstChecks(verify);
        ComboChecks(verify);
        HoldChecks(verify);
        ModifiedClickChecks(verify);
        FocusChecks(verify);
        VisionChecks(verify);
        ModifierTimingChecks(verify);
        SpeedChecks(verify);
        ClickChecks(verify);
        HoverChecks(verify);
        var f=new Fake();
        var s=new Session("pointer",f);
        var old=Request(s);
        var a=Request(s);
        verify(Blocked(s,old,"stale_cursor"),"new sample supersedes old cursorId");
        a["durationMs"]=160;
        var r=Call(s,"move_cursor",a);
        var actual=r["actual"].AsMap();
        verify((string)r["status"]=="verified" && (int)actual["x"]==1007 && (int)actual["y"]==259 &&
            (int)actual["dpi"]==120 && f.Moves>1 && (int)r["completedMoves"]==f.Moves &&
            (int)r["buttonEvents"]==0 && (int)r["wheelEvents"]==0 && (int)r["keyEvents"]==0,
            "smooth +80 at 120 DPI with negative screen origin, verified endpoint");
        verify(Blocked(s,a,"stale_cursor"),"cursorId spent after move");
        r=Call(s,"move_cursor",Request(s));
        verify((int)r["moveAttempts"]==0,"already at target, no movement");
        a=Request(s); a["x"]=1919; a["y"]=1110;
        r=Call(s,"move_cursor",a);
        verify(f.X==1919 && f.Y==1110 && (int)r["moveAttempts"]==1,"instant move to last client pixel");
        a=Request(s); a["sessionId"]="other";
        verify(Blocked(s,a,"wrong_session"),"foreign pointer session");
        a=Request(s); a["x"]=1920;
        verify(Blocked(s,a,"invalid_x") && Blocked(s,a,"stale_cursor"),"out-of-bounds target consumes cursorId");
        a=Request(s); a["y"]=-1;
        verify(Blocked(s,a,"invalid_y"),"negative target rejected");
        a=Request(s); a["durationMs"]=1501;
        verify(Blocked(s,a,"invalid_durationMs"),"duration limit");
        a=Request(s); a["button"]="left";
        verify(Blocked(s,a,"unexpected_field"),"move cannot specify a button");
        a=Request(s);
        Call(s,"screenshot",new Map {{"regions",new object[]{new Map {{"name","crop"},{"x",0},{"y",0},{"width",8},{"height",8}}}}});
        verify(Blocked(s,a,"stale_cursor"),"screenshot invalidates cursorId");
        var motion=new PointerMotion(f);
        a=Request(s); a["cursorId"]=motion.Observe(5)["cursorId"];
        bool expired=false;
        try { motion.Move(a,s.Id,30006,CancellationToken.None); }
        catch (InvalidOperationException ex) { expired=ex.Message=="expired_cursor"; }
        verify(expired && motion.Attempts==0,"cursor age limit");
        f.X=-1;
        verify(Blocked(s,Request(s),"cursor_outside_client"),"start outside client");
        f.X=927;
        a=Request(s); f.X++;
        verify(Blocked(s,a,"pointer_moved"),"operator moved before request");
        a=Request(s); f.Focus=false;
        verify(Blocked(s,a,"focus_or_geometry_changed"),"lost focus before request");
        f.Focus=true; f.Obstructed=true;
        verify(Blocked(s,Request(s),"point_obstructed"),"obstructed destination");
        f.Obstructed=false;
        f.Pressed=1; a=Request(s); f.Pressed=0;
        verify(Blocked(s,a,"mouse_button_held"),"button held at sampling");
        foreach (int key in new[]{1,2,4,5,6,16,17,18,91,92})
        {
            a=Request(s); f.Pressed=key;
            if (!Blocked(s,a,key<10?"mouse_button_held":"modifier_held")) throw new Exception("held "+key);
            f.Pressed=0;
        }
        verify(true,"five buttons and five modifiers checked before movement");
        foreach (string reason in new[]{"pointer_moved","focus_or_geometry_changed","mouse_button_held","cancelled","escape_stop"})
        {
            var d=new Fake();
            var session=new Session("pointer",d);
            a=Request(session); a["durationMs"]=250;
            using(var source=new CancellationTokenSource())
            {
                d.AfterMove=delegate {
                    if (reason=="pointer_moved") d.X=42;
                    if (reason=="focus_or_geometry_changed") d.Focus=false;
                    if (reason=="mouse_button_held") d.Pressed=2;
                    if (reason=="cancelled") source.Cancel();
                    if (reason=="escape_stop") d.Pressed=27;
                };
                r=Call(session,"move_cursor",a,true,source.Token);
            }
            verify((string)r["reason"]==reason && (string)r["status"]=="unconfirmed" && d.Moves==1 &&
                (int)r["moveAttempts"]==1 && session.Halted==(reason=="escape_stop") &&
                (reason!="pointer_moved" || d.X==42),"no corrective movement after "+reason);
        }
    }
}
