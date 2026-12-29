using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace EveOS
{
    // Apply per-request defaults before validation. All explicit timing fields
    // still go through the normal bounds checks, including an explicit zero.
    static class MouseTiming
    {
        // Opening Inventory can still show the prior view after 140 ms.
        public const int FastClickWaitMs=350;
        public static string Resolve(string tool,ref Map args,string fallback)
        {
            string speed=args.Str("speed",fallback);
            if (speed!="normal" && speed!="fast") throw new ArgumentException("invalid_speed");
            args=new Map(args);
            args.Remove("speed");
            if (speed=="fast")
            {
                if (!args.ContainsKey("durationMs")) args["durationMs"]=0;
                if (tool=="drag" && !args.ContainsKey("dragMs")) args["dragMs"]=130;
                if (tool!="move_cursor" && !args.ContainsKey("waitAfterMs"))
                    args["waitAfterMs"]=tool=="hover" ? 650 : tool=="click" ? FastClickWaitMs : 100;
            }
            return speed;
        }
    }

    // Bind a move to the cursor position and geometry sampled by its source request.
    // Device.Check compares the window with the geometry pinned by BeginFrame.
    sealed class PointerMotion
    {
        public const int MaxAgeMs=30000, MaxDurationMs=1500, MaxWaitMs=3000;
        // Net displacement a resting mouse may add to a gesture. Never applied to a
        // drag or to a modified click once its key is down. Recorded jitter: 1, 1, 3 and 5 px. A real hand: 259 px.
        // Mouse and Flight keep the exact check.
#if DIRECT_PILOT
        internal const int JitterPx=5;
        // After a pause the operator's mouse must rest this long before focus_game acts.
        internal const int QuietMs=2500;
#else
        internal const int JitterPx=0;
#endif
        readonly Device device;
        string cursorId;
        int startX, startY;
        bool buttonAtStart;
        long sampledAt;
        // Offset at the last check, and the sum already corrected in this request.
        // The signed sum lets noise cancel out while a slow push still adds up.
        int offX,offY,driftX,driftY;
        // A key acts on the focused client wherever the mouse is. Set for one key
        // request of the pilot. Focus, mouse buttons, modifiers and the stop keys
        // are checked as always.
        internal bool AnyPosition { get; set; }
        internal bool Drifted { get { return offX!=0 || offY!=0 || driftX!=0 || driftY!=0; } }
        internal object Drift { get { return new {dx=driftX+offX,dy=driftY+offY}; } }
        internal void ResetDrift() { offX=offY=driftX=driftY=0; }
        internal long SampleAge(long now) { return now-sampledAt; }
        public int Attempts { get; private set; }
        public int Completed { get; private set; }

        public PointerMotion(Device device) { this.device=device; }
        public void Invalidate() { cursorId=null; }

        public Map Observe(long now,bool alreadyBound=false)
        {
            Invalidate();
            if (!alreadyBound) device.BeginFrame();
            var sample=device.ReadCursor();
            device.Check();
            startX=(int)sample["x"];
            startY=(int)sample["y"];
            buttonAtStart=(bool)sample["leftPressed"] || (bool)sample["rightPressed"] ||
                (bool)sample["middlePressed"] || device.Held(5) || device.Held(6);
            sampledAt=now;
            cursorId=Guid.NewGuid().ToString("N");
            sample["cursorId"]=cursorId;
            sample["maxCursorAgeMs"]=MaxAgeMs;
            return sample;
        }

        // Only focus_game may enter from outside the client. Never click to focus.
        public void Prepare(int waitMs,CancellationToken token,bool returning=false)
        {
            Attempts=Completed=0;
            Action idle=delegate { CheckInput(0,0,0); token.ThrowIfCancellationRequested(); };
            idle();
            var trace=device.Trace;
#if DIRECT_PILOT
            if (returning) AwaitQuiet(token,idle);
#endif
            if (trace!=null) trace.Stage="focus";
            var started=Stopwatch.GetTimestamp();
            device.ForegroundAccepted=null;
            try { device.Activate(waitMs,token,idle); }
            finally {
                FocusWaitMs=CallTrace.Ms(Stopwatch.GetTimestamp()-started);
                if (trace!=null) trace.Fields["focusWaitMs"]=FocusWaitMs;
            }
            // Validate the previous binding before BeginFrame can overwrite it.
            if(returning && device.Width>0)device.Check();
#if DIRECT_PILOT
            // The operator switched by hand. The mouse may still be in use.
            if (returning && FocusWaitMs>QuietMs) AwaitQuiet(token,idle);
#endif
            device.BeginFrame();
            idle();
            var sample=device.ReadCursor();
            device.Check();
            int x=(int)sample["x"],y=(int)sample["y"];
            if ((bool)sample["insideClient"]) { CheckAt(x,y,token); return; }
            int cx=device.Width/2,cy=device.Height/2;
            if (trace!=null) { trace.Stage="park"; trace.BeginMove(x,y); }
            Step(cx,cy,0,delegate {
                var current=ReadAt(x,y,"before_park");
                if (!Within((int)current["x"]-x,(int)current["y"]-y))
                    throw new PointerFault(trace,"pointer_moved","before_park",x,y,(int)current["x"],(int)current["y"]);
                device.CheckDestination(cx,cy);
                idle();
                Attempts++;
                if (trace!=null) trace.AttemptMove();
            });
            Completed++;
            if (trace!=null) { trace.Moved(cx,cy); trace.EndMove(); }
            CheckAt(cx,cy,token);
        }
#if DIRECT_PILOT
        // Before a gesture that needs no focus_game. cut: the reflex wants the ship.
        internal void AwaitRest(CancellationToken token,Action cut)
        {
            Action idle=delegate { CheckInput(0,0,0); token.ThrowIfCancellationRequested(); cut(); };
            idle();
            AwaitQuiet(token,idle);
        }
        // Never longer than QuietMs. Any real movement ends it at once with a refusal.
        void AwaitQuiet(CancellationToken token,Action idle)
        {
            if (device.IdleMs()>=QuietMs) return;
            if (device.Trace!=null) device.Trace.Stage="quiet";
            var start=device.ScreenCursor();
            var timer=Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds<QuietMs)
            {
                token.WaitHandle.WaitOne(30);
                idle();
                var now=device.ScreenCursor();
                if (!Within(now.X-start.X,now.Y-start.Y))
                    throw new InvalidOperationException("operator_mouse_active");
            }
        }
#endif
        internal double FocusWaitMs { get; private set; }
        void CheckInput(int ownButton,int ownModifier,int ownKey)
        {
            device.CheckOperatorStop();
            if ((ownButton!=1 && device.Held(1)) || (ownButton!=2 && device.Held(2)) ||
                device.Held(4) || device.Held(5) || device.Held(6))
                throw new InvalidOperationException("mouse_button_held");
            // SendInput uses the left modifier. The opposite side remains an operator input.
            bool shift=device.Held(ownModifier==16 || ownKey==16?161:16),ctrl=device.Held(ownModifier==17 || ownKey==17?163:17),
                alt=device.Held(ownModifier==18 || ownKey==18?165:18),win=device.Held(91) || device.Held(92);
            if (shift || ctrl || alt || win)
                throw new ModifierHeld(String.Join("+",new[]{ctrl?"Ctrl":null,shift?"Shift":null,alt?"Alt":null,win?"Win":null}.Where(k=>k!=null)));
        }
        Map ReadAt(int x,int y,string stage)
        {
            try { return device.ReadCursor(); }
            catch(PointerFault e) {
                if(e.Message!="cursor_unavailable")throw;
                throw new PointerFault(device.Trace,e.Message,stage,x,y);
            }
        }
        // Callers ask for exact during a drag and from key down to button up of a
        // modified click. A plain click only presses exactly on target, see Settle.
        void Guard(int x,int y,CancellationToken token,int ownButton=0,int ownModifier=0,int ownKey=0,string stage="stationary",bool exact=false)
        {
            CheckInput(ownButton,ownModifier,ownKey);
            Locate(x,y,exact,stage);
            token.ThrowIfCancellationRequested();
        }
        bool Within(int dx,int dy)
        {
            return Math.Abs(driftX+dx)<=JitterPx && Math.Abs(driftY+dy)<=JitterPx;
        }
        void Locate(int x,int y,bool exact,string stage)
        {
            if (AnyPosition) return;
            string detail=device.Trace==null?null:device.Trace.Detail;
            int px=x,py=y;
            for (int i=0;;i++)
            {
                // At the shifted point this still verifies that no other window covers it.
                try { device.VerifyPointer(px,py); break; }
                catch(PointerFault e)
                {
                    if (e.Message!="pointer_moved") { e.Stage=stage; throw; }
                    int ax=e.ActualX.Value,ay=e.ActualY.Value;
                    if (exact || i==3 || !Within(ax-x,ay-y))
                        throw new PointerFault(device.Trace,e.Message,stage,x,y,ax,ay);
                    px=ax; py=ay;
                }
            }
            offX=px-x; offY=py-y;
            if ((offX!=0 || offY!=0) && device.Trace!=null)
            {
                device.Trace.Detail=detail;
                device.Trace.Fields["cursorDrift"]=Drift;
            }
        }
        void Correct() { driftX+=offX; driftY+=offY; offX=offY=0; }
        void Step(int x,int y,int ownButton,Action before)
        {
            try { device.Move(x,y,before); }
            catch(PointerFault e)
            {
                // The cursor was set. The next guard measures and corrects the same shift.
                if (e.Message!="pointer_moved" || e.Stage!="after_set_cursor" || ownButton!=0 ||
                    !Within(e.ActualX.Value-x,e.ActualY.Value-y)) throw;
            }
        }
        // Last check before a click or a wheel tick. Put the cursor back on the
        // gesture's own target, then require it there exactly.
        internal void Settle(int x,int y,CancellationToken token)
        {
            CheckAt(x,y,token);
            for (int i=0;offX!=0 || offY!=0;i++)
            {
                if (i==3) { CheckAt(x,y,token,true); return; }
                Step(x,y,0,delegate {
                    Guard(x,y,token,stage:"before_set_cursor");
                    Correct();
                    Attempts++;
                    if (device.Trace!=null) device.Trace.AttemptMove();
                });
                Completed++;
                if (device.Trace!=null) device.Trace.Moved(x,y);
                CheckAt(x,y,token);
            }
        }

        public void CheckAt(int x,int y,CancellationToken token,bool exact=false)
        {
            device.Check();
            Guard(x,y,token,exact:exact);
        }

        public long WaitAt(int x,int y,int waitMs,CancellationToken token,int ownButton=0,int ownModifier=0,int ownKey=0,bool exact=false,Func<bool> cut=null)
        {
            var timer=Stopwatch.StartNew();
            bool firstSample=true;
            while (true)
            {
                device.Check();
                Guard(x,y,token,ownButton,ownModifier,ownKey,"wait_at",exact);
                int remaining=waitMs-(int)timer.ElapsedMilliseconds;
                // Allow one asynchronous state update after a down. The modifier
                // must already be held before and throughout the primary input.
                bool settled=!firstSample || remaining<=0;
                if (ownModifier!=0 && (settled || ownKey!=0 || ownButton!=0) && !device.Held(ownModifier))
                    throw new InvalidOperationException("modifier_lost");
                if (ownKey!=0 && !device.Held(ownKey) && (settled || ownButton!=0))
                    throw new InvalidOperationException("key_lost");
                if (ownModifier!=0 && ownButton!=0 && settled && !device.Held(ownButton))
                    throw new InvalidOperationException("button_lost");
                firstSample=false;
                if (remaining<=0 || cut!=null && cut()) return timer.ElapsedMilliseconds;
                token.WaitHandle.WaitOne(Math.Min(16,remaining));
            }
        }

        void ValidateStart(long now)
        {
            if (now-sampledAt>MaxAgeMs) throw new InvalidOperationException("expired_cursor");
            if (buttonAtStart) throw new InvalidOperationException("mouse_button_held");
            if (startX<0 || startX>=device.Width || startY<0 || startY>=device.Height)
                throw new InvalidOperationException("cursor_outside_client");
        }

        // Session has already consumed the paired frame. Keep the mouse stationary.
        public void ConsumeStationarySource(long now,out int x,out int y)
        {
            if (cursorId==null) throw new InvalidOperationException("stale_cursor");
            Invalidate();
            ValidateStart(now);
            x=startX;
            y=startY;
        }

        public object Move(Map args,string sessionId,long now,CancellationToken token,string mode="pointer",bool fromFrame=false,string speed="normal")
        {
            Attempts=Completed=0;
            if (args.Str("sessionId")!=sessionId) throw new InvalidOperationException("wrong_session");
            // For image-based actions, Session checks the frame paired with this sample.
            string source=fromFrame ? cursorId : args.Str("cursorId");
            if (source==null || source!=cursorId) throw new InvalidOperationException("stale_cursor");
            Invalidate();
            if (device.Trace!=null && !fromFrame) device.Trace.Fields["consumedCursor"]=true;
            if (!fromFrame && mode=="mouse") speed=MouseTiming.Resolve("move_cursor",ref args,speed);
            if (!fromFrame) args.Only("sessionId cursorId x y durationMs");
            ValidateStart(now);
            int x=args.Num("x",0,device.Width-1), y=args.Num("y",0,device.Height-1);
            int duration=args.Num("durationMs",0,MaxDurationMs,450);
            if (device.Trace!=null) { device.Trace.Fields["durationMs"]=duration; device.Trace.Fields["speed"]=speed; }
            return Travel(startX,startY,x,y,duration,token,0,mode,sessionId,source,speed);
        }

        public object DragTo(int fromX,int fromY,int x,int y,int duration,CancellationToken token,string speed)
        {
            return Travel(fromX,fromY,x,y,duration,token,1,"mouse",null,null,speed);
        }

        public object MoveAway(int fromX,int fromY,int x,int y,CancellationToken token)
        {
            // Allow the client to consume mouse-up before leaving the control.
            WaitAt(fromX,fromY,35,token);
            device.CheckDestination(x,y);
            return Travel(fromX,fromY,x,y,0,token,0,"mouse",null,null,"fast");
        }

        object Travel(int fromX,int fromY,int x,int y,int duration,CancellationToken token,
            int ownButton,string mode,string sessionId,string source,string speed)
        {
            bool exact=ownButton!=0; // A drag never tolerates a shift.
            int px=fromX, py=fromY, initialAttempts=Attempts, initialCompleted=Completed;
            if (device.Trace!=null) device.Trace.BeginMove(px,py);
            device.Check();
            Guard(px,py,token,ownButton,stage:"move_start",exact:exact);
            var timer=Stopwatch.StartNew();
            // Interpolate by elapsed time. A delayed tick never causes a burst of catch-up moves.
            while (px!=x || py!=y)
            {
                if (duration>0)
                {
                    int remaining=duration-(int)timer.ElapsedMilliseconds;
                    if (remaining>0) token.WaitHandle.WaitOne(Math.Min(16,remaining));
                }
                token.ThrowIfCancellationRequested();
                double t=duration==0 ? 1.0 : Math.Min(1.0,timer.Elapsed.TotalMilliseconds/duration);
                int nx=fromX+(int)Math.Round((x-fromX)*t);
                int ny=fromY+(int)Math.Round((y-fromY)*t);
                if ((nx==px && ny==py) || (t<1.0 && nx==x && ny==y))
                {
                    device.Check();
                    Guard(px,py,token,ownButton,stage:"between_steps",exact:exact);
                    continue;
                }
                Step(nx,ny,ownButton,delegate {
                    // The native backend runs this after checking the destination, immediately before SetCursorPos.
                    Guard(px,py,token,ownButton,stage:"before_set_cursor",exact:exact);
                    if (ownButton!=0 && !device.Held(ownButton))
                        throw new InvalidOperationException("button_lost");
                    Correct();
                    Attempts++;
                    if (device.Trace!=null) device.Trace.AttemptMove();
                });
                Completed++;
                if (device.Trace!=null) device.Trace.Moved(nx,ny);
                px=nx; py=ny;
            }
            var actual=ReadAt(x,y,"move_end");
            if (ownButton==0 && ((int)actual["x"]!=x || (int)actual["y"]!=y) &&
                Within((int)actual["x"]-x,(int)actual["y"]-y))
            {
                Settle(x,y,token);
                actual=ReadAt(x,y,"move_end");
            }
            device.Check();
            if ((int)actual["x"]!=x || (int)actual["y"]!=y)
            {
                throw new PointerFault(device.Trace,"pointer_moved","move_end",x,y,(int)actual["x"],(int)actual["y"]);
            }
            Guard(x,y,token,ownButton,stage:"move_end",exact:exact);
            if (device.Trace!=null) device.Trace.EndMove();
            return new { mode=mode,sessionId=sessionId,cursorId=source,status="verified",speed=speed,
                inputCompleted=true,releaseSucceeded=true,visualConfirmed=false,visualStatus="not_checked",
                from=new { x=fromX,y=fromY },target=new { x=x,y=y },actual=actual,
                durationMs=duration,elapsedMs=timer.ElapsedMilliseconds,
                moveAttempts=Attempts-initialAttempts,completedMoves=Completed-initialCompleted,buttonEvents=0,keyEvents=0,wheelEvents=0 };
        }
    }

    // One bounded gesture. No input is ever left down between MCP requests.
    sealed class MouseGesture
    {
        public const int MinDragMs=100,MaxDragMs=2000;
        public const int DefaultLeadMs=20,DefaultTailMs=0,MaxModifierDelayMs=500;
        public readonly int ModifierLeadMs, ModifierTailMs;
        long keyDownAt,buttonDownAt,buttonUpAt,keyUpAt;
        readonly int button, count, dragMs, ticks, modifierCode,secondCode;
        readonly string speed;
        public readonly int EndX, EndY;
        public readonly string Kind;
        public readonly string Modifier;
        // Host only, no tool argument reaches it. Runs once while the modifier
        // is held, before the button. An exception ends the gesture unclicked.
        internal Action UnderKey { get; set; }
        public int Events { get; private set; }
        public int KeyEvents { get; private set; }
        public long? ModifierHeldMs { get; private set; }
        public double? ModifierLeadActualMs { get { return buttonDownAt==0 ? (double?)null : CallTrace.Ms(buttonDownAt-keyDownAt); } }
        public double? ModifierTailActualMs { get { return buttonUpAt==0 || keyUpAt==0 ? (double?)null : CallTrace.Ms(keyUpAt-buttonUpAt); } }
        public void DescribeModifier(Map target)
        {
            if (Modifier==null) return;
            target["modifier"]=Modifier;
            target["modifierHeldMs"]=ModifierHeldMs;
            target["modifierLeadMs"]=ModifierLeadMs;
            target["modifierTailMs"]=ModifierTailMs;
            target["modifierLeadActualMs"]=ModifierLeadActualMs;
            target["modifierTailActualMs"]=ModifierTailActualMs;
        }
        public int WheelEvents { get; private set; }
        public int TicksSent { get { return Math.Sign(ticks)*WheelEvents; } }
        public object DragMotion { get; private set; }
        public int Completed { get; private set; }
        public bool Attempted { get; private set; }
        public bool ReleaseFailed { get; private set; }
        public long ElapsedMs { get; private set; }

        public MouseGesture(string tool,Map args,int x,int y,int width,int height,string speed="normal",KeyBindings bindings=null)
        {
            this.speed=speed;
            const string fields="sessionId sourceFrameId operationId x y durationMs waitAfterMs regions format";
            EndX=x; EndY=y;
            if (tool=="click")
            {
                args.Only(fields+" kind modifier modifierLeadMs modifierTailMs");
                Kind=args.Str("kind");
                if (Kind!="left" && Kind!="right" && Kind!="double") throw new ArgumentException("invalid_kind");
                if (args.ContainsKey("modifier"))
                {
                    if (bindings==null) throw new ArgumentException("unsupported_click_modifier");
                    if (Kind!="left") throw new ArgumentException("modifier_requires_left_click");
                    Modifier=args.Str("modifier");
                    var codes=bindings.ClickModifier(Modifier);
                    modifierCode=codes[0];
                    if (codes.Length==2) secondCode=codes[1];
                    ModifierLeadMs=args.Num("modifierLeadMs",DefaultLeadMs,MaxModifierDelayMs,DefaultLeadMs);
                    ModifierTailMs=args.Num("modifierTailMs",0,MaxModifierDelayMs,DefaultTailMs);
                }
                else if (args.ContainsKey("modifierLeadMs") || args.ContainsKey("modifierTailMs"))
                    throw new ArgumentException("modifier_required");
            }
            else if (tool=="drag")
            {
                args.Only(fields+" toX toY dragMs");
                Kind=tool;
                EndX=args.Num("toX",0,width-1);
                EndY=args.Num("toY",0,height-1);
                if (Math.Max(Math.Abs(EndX-x),Math.Abs(EndY-y))<8) throw new ArgumentException("drag_too_short");
                dragMs=args.Num("dragMs",MinDragMs,MaxDragMs,550);
            }
            else if (tool=="scroll")
            {
                args.Only(fields+" ticks");
                Kind=tool;
                ticks=args.Num("ticks",-10,10);
                if (ticks==0) throw new ArgumentException("invalid_ticks");
            }
            else throw new ArgumentException("unknown_gesture");
            button=Kind=="right" ? 2 : 1;
            count=Kind=="double" ? 2 : 1;
        }

        public void CheckKeyAvailable(Device device)
        {
            // Guard already checks all modifiers. A held letter or digit is also
            // operator input, even before moving to the click target.
            int code=secondCode==0?modifierCode:secondCode;
            if (code>18 && device.Held(code)) throw new InvalidOperationException("already_held");
        }
        public void Run(Device device,PointerMotion pointer,int x,int y,CancellationToken token)
        {
            var timer=Stopwatch.StartNew();
            try { RunGesture(device,pointer,x,y,token); }
            finally { ElapsedMs=timer.ElapsedMilliseconds; }
        }
        void RunGesture(Device device,PointerMotion pointer,int x,int y,CancellationToken token)
        {
            bool fast=speed=="fast";
            if (Kind=="scroll")
            {
                for (int n=0;n<Math.Abs(ticks);n++)
                {
                    pointer.WaitAt(x,y,fast ? 25 : n==0 ? 60 : 45,token);
                    // No button is down between ticks. Each one goes out exactly on target.
                    if (pointer.Drifted) pointer.Settle(x,y,token);
                    Attempted=true;
                    device.SendWheel(Math.Sign(ticks));
                    WheelEvents++;
                }
                return;
            }
            for (int i=0;i<count;i++)
            {
                pointer.WaitAt(x,y,i==0 ? (fast ? 20 : 35) : 75,token);
                if (Kind=="drag") device.CheckDestination(EndX,EndY);
                // Also before the second press of a double click. No button is down here.
                pointer.Settle(x,y,token);
                CheckKeyAvailable(device);
                token.ThrowIfCancellationRequested();
                Attempted=true;
                if (modifierCode==0) PressButton(device,pointer,x,y,token);
                else ModifiedClick(device,pointer,x,y,token);
            }
        }

        void ModifiedClick(Device device,PointerMotion pointer,int x,int y,CancellationToken token)
        {
            var held=new Stopwatch();
            bool secondDown=false;
            device.SendKey(modifierCode,true);
            try
            {
                held.Start();
                KeyEvents++;
                if (device.Trace!=null) device.Trace.Stage="modifier_lead";
                if (secondCode!=0)
                {
                    pointer.WaitAt(x,y,20,token,ownModifier:modifierCode,exact:true);
                    if (device.Held(secondCode)) throw new InvalidOperationException("already_held");
                    token.ThrowIfCancellationRequested();
                    device.SendKey(secondCode,true);
                    secondDown=true;
                    KeyEvents++;
                }
                keyDownAt=Stopwatch.GetTimestamp();
                pointer.WaitAt(x,y,ModifierLeadMs,token,ownModifier:modifierCode,ownKey:secondCode,exact:true);
                if (UnderKey!=null)
                {
                    UnderKey();
                    pointer.WaitAt(x,y,0,token,ownModifier:modifierCode,ownKey:secondCode,exact:true);
                }
                token.ThrowIfCancellationRequested();
                if (device.Trace!=null) device.Trace.Stage="input";
                PressButton(device,pointer,x,y,token);
                // Never delay cleanup on a failed button up or interrupted click.
                if (ModifierTailMs>0)
                {
                    if (device.Trace!=null) device.Trace.Stage="modifier_tail";
                    pointer.WaitAt(x,y,ModifierTailMs,token,ownModifier:modifierCode,ownKey:secondCode);
                }
            }
            finally
            {
                // Unwind only successful downs. Always try the outer key even
                // if the button or the inner key failed to release.
                try
                {
                    try
                    {
                        if (secondDown)
                        {
                            device.SendKey(secondCode,false);
                            keyUpAt=Stopwatch.GetTimestamp();
                            KeyEvents++;
                        }
                    }
                    finally
                    {
                        device.SendKey(modifierCode,false);
                        if (secondCode==0) keyUpAt=Stopwatch.GetTimestamp();
                        KeyEvents++;
                        ModifierHeldMs=held.ElapsedMilliseconds;
                    }
                    for (int i=0;i<10 && StillHeld(device,secondDown);i++) Thread.Sleep(1);
                    if (StillHeld(device,secondDown)) throw new InvalidOperationException("input_still_held");
                }
                catch { ReleaseFailed=true; throw; }
            }
        }

        bool StillHeld(Device device,bool secondDown)
        {
            return device.Held(modifierCode) || (secondDown && device.Held(secondCode)) || (Events==2 && device.Held(button));
        }

        void PressButton(Device device,PointerMotion pointer,int x,int y,CancellationToken token)
        {
            bool fast=speed=="fast";
            device.SendButton(button,true);
            try
            {
                if (modifierCode!=0) buttonDownAt=Stopwatch.GetTimestamp();
                Events++;
                // The press already landed on target. A tremor of a plain click must not
                // cut it short: release as planned, the shift is reported as cursorDrift.
                pointer.WaitAt(x,y,fast ? 30 : 45,token,button,modifierCode,secondCode,modifierCode!=0 || Kind=="drag");
                if (Kind=="drag")
                {
                    DragMotion=pointer.DragTo(x,y,EndX,EndY,dragMs,token,speed);
                    pointer.WaitAt(EndX,EndY,fast ? 20 : 35,token,button,exact:true);
                    if (!device.Held(button)) throw new InvalidOperationException("button_lost");
                }
            }
            finally
            {
                // Never gate the release on foreground, cursor position, cancellation or Esc.
                try
                {
                    device.SendButton(button,false);
                    if (modifierCode!=0) buttonUpAt=Stopwatch.GetTimestamp();
                    Events++;
                }
                catch { ReleaseFailed=true; throw; }
            }
            if (Kind!="drag") Completed++;
        }
    }
}
