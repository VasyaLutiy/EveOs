#if HOVER_ONLY
#define POINTER_ONLY
#endif
#if WINDOW_OBSERVATION && !CAPTURE_ONLY
#error Background window observation requires the input-free capture build
#endif
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.ComponentModel;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace EveOS
{
    // Snapshot the failing check itself. Sampling again in the handler can hide a transient change.
    sealed class PointerFault : InvalidOperationException
    {
        internal string Stage;
        readonly int? x,y,ax,ay;
        internal int? ActualX { get { return ax; } }
        internal int? ActualY { get { return ay; } }
        internal PointerFault(CallTrace trace,string reason,string stage,int? x=null,int? y=null,
            int? ax=null,int? ay=null) : base(reason)
        {
            Stage=stage;
            this.x=x; this.y=y; this.ax=ax; this.ay=ay;
            if(trace==null)return;
            if(reason=="pointer_moved")trace.Position(x.Value,y.Value,ax.Value,ay.Value);
            else trace.Detail=reason;
        }
        internal object Describe()
        {
            return new {stage=Stage,reason=Message,expectedX=x,expectedY=y,actualX=ax,actualY=ay,
                dx=ax-x,dy=ay-y};
        }
        internal static void Check(CallTrace trace,string stage,int x,int y,int? ax,int? ay,bool obstructed)
        {
            if(!ax.HasValue || !ay.HasValue)throw new PointerFault(trace,"cursor_unavailable",stage,x,y);
            if(x!=ax || y!=ay)throw new PointerFault(trace,"pointer_moved",stage,x,y,ax,ay);
            if(obstructed)throw new PointerFault(trace,"point_obstructed",stage,x,y,ax,ay);
        }
    }

    // Preserve the existing wire reason, but distinguish foreground loss from
    // a different EVE client, changed geometry or DPI. Never infer it from a stale trace.
    sealed class FocusUnavailable : InvalidOperationException
    {
        internal FocusUnavailable(string reason) : base(reason) {}
    }

    // The names stay in the exception, its message is the reason on the wire.
    sealed class ModifierHeld : InvalidOperationException
    {
        internal readonly string Keys;
        internal ModifierHeld(string keys) : base("modifier_held") {Keys=keys;}
    }

    // Which program stood in front of EVE, #150. The failed check only notes the
    // process id. The name is looked up on another thread, so that stopping the
    // input never waits for it. Never a title, a path or a command line.
    sealed class Foreground
    {
        internal const string Unknown="unknown";
        const int WaitMs=100;
        readonly System.Threading.ManualResetEventSlim ready=new System.Threading.ManualResetEventSlim();
        readonly string utc=DateTime.UtcNow.ToString("o",System.Globalization.CultureInfo.InvariantCulture);
        volatile string name=Unknown;
        internal Foreground(int pid) : this(()=>NameOf(pid)) {}
        internal Foreground(Func<string> find)
        {
            try {
                System.Threading.ThreadPool.QueueUserWorkItem(_=>{
                    try { var n=find();if(!String.IsNullOrWhiteSpace(n))name=n; }
                    catch(Exception) {}
                    finally { ready.Set(); }
                });
            } catch(Exception) { ready.Set(); }
        }
        // Only after the release. A lookup that hangs leaves the name unknown.
        internal string Process {get{ready.Wait(WaitMs);return name;}}
        internal object Describe(){return new {process=Process,utc};}

        internal static string NameOf(int pid)
        {
            if(pid<=0)return Unknown;
            // From the list of processes, so it also names those of another account.
            try { using(var p=System.Diagnostics.Process.GetProcessById(pid))return p.ProcessName; }
            catch(ArgumentException) {return Unknown;}
            catch(InvalidOperationException) {return Unknown;}
        }
    }

    abstract class Device
    {
        // Set by the last check of the foreground, null when EVE was in front.
        internal volatile Foreground Front;
        // The same question without a check. Null when EVE is in front.
        internal virtual Foreground LookInFront(){return null;}
        // A managed device belongs to one channel for its entire lifetime.
        // The admission lock covers only the actual effect, never a wait or capture.
        Action<string,int,Action> dispatch;
        internal void BindInput(Action<string,int,Action> send)
        {
            if(send==null || System.Threading.Interlocked.CompareExchange(ref dispatch,send,null)!=null)
                throw new InvalidOperationException("device_already_bound");
        }
        protected void Emit(string kind,int code,Action effect)
        {
            if(dispatch==null) { effect(); return; }
            dispatch(kind,code,effect);
            // Verify our own release while the executor still owns deviceGate.
            // Never issue a second up or wait here under the admission lock.
            if(kind=="key.up" || kind=="button.up") {
                for(int i=0;i<10 && Held(code);i++) System.Threading.Thread.Sleep(1);
                if(Held(code)) throw new InvalidOperationException("input_still_held");
            }
        }
        // Session serializes calls. Null unless the current tool has an active trace.
        internal CallTrace Trace;
        internal string GuardDetail { get; set; }
        internal bool PanicChord { get; set; }
        internal bool EmergencyHeld()
        {
            return PanicChord ? Held(123) && Held(17) && Held(16) : Held(27);
        }
        internal void CheckOperatorStop()
        {
            if(EmergencyHeld()) throw new OperationCanceledException("escape");
            if(PanicChord && Held(27)) throw new OperationCanceledException("escape_cancelled");
        }
        internal bool? ForegroundAccepted { get; set; }
        internal virtual string AtlasLabel(string id){throw new InvalidOperationException("atlas_unavailable");}
        internal virtual void UnicodeKey(char value,bool down){throw new NotSupportedException("keys_disabled");}
        internal void SendUnicode(char value,bool down)
        {
            // Never log the character. 231 is VK_PACKET.
            try { UnicodeKey(value,down); }
            catch(Exception ex){if(Trace!=null) Trace.Input(down?"key.down":"key.up",231,ex);throw;}
            if(Trace!=null) Trace.Input(down?"key.down":"key.up",231,null);
        }
        public void SendKey(int code,bool down)
        {
            if (Trace==null) { Key(code,down); return; }
            string action=down?"key.down":"key.up";
            try { Key(code,down); }
            catch(Exception ex) { Trace.Input(action,code,ex); throw; }
            Trace.Input(action,code,null);
        }
        public void SendButton(int code,bool down)
        {
            if (Trace==null) { Button(code,down); return; }
            string action=down?"button.down":"button.up";
            try { Button(code,down); }
            catch(Exception ex) { Trace.Input(action,code,ex); throw; }
            Trace.Input(action,code,null);
        }
        public void SendWheel(int ticks)
        {
            if (Trace==null) { Wheel(ticks); return; }
            try { Wheel(ticks); }
            catch(Exception ex) { Trace.Input("wheel",ticks,ex); throw; }
            Trace.Input("wheel",ticks,null);
        }
        public int Width, Height;
        public virtual int Dpi { get { return 96; } }
        public abstract object Describe();
        public abstract Dictionary<string,object> ReadCursor();
        public virtual Dictionary<string,object> ReadKeyboard(string[] keys)
        {
            Check();
            var sample=KeyboardSample(keys);
            Check();
            return sample;
        }
        protected Dictionary<string,object> KeyboardSample(string[] keys)
        {
            var states=new Dictionary<string,bool>();
            bool ctrl=Held(17), shift=Held(16), alt=Held(18), win=Held(91) || Held(92);
            foreach (string name in keys) states.Add(name,Held(Step.Code(name)));
            return new Dictionary<string,object> {
                {"ctrlPressed",ctrl},{"shiftPressed",shift},{"altPressed",alt},{"winPressed",win},
                {"anyModifierPressed",ctrl || shift || alt || win},{"keyStates",states},
                {"sampledUtc",DateTime.UtcNow.ToString("O",System.Globalization.CultureInfo.InvariantCulture)},
                {"inputEvents",0},{"keyEvents",0}
            };
        }
        // Both points use physical pixels under the same per-monitor DPI context.
        internal Dictionary<string,object> CursorSample(int screenX,int screenY,int originX,int originY,
            int width,int height,int dpi)
        {
            int x=screenX-originX, y=screenY-originY;
            return new Dictionary<string,object> {
                {"x",x},{"y",y},{"insideClient",x>=0 && x<width && y>=0 && y<height},
                {"leftPressed",Held(1)},{"rightPressed",Held(2)},{"middlePressed",Held(4)},
                {"clientWidth",width},{"clientHeight",height},{"dpi",dpi},
                {"sampledUtc",DateTime.UtcNow.ToString("O",System.Globalization.CultureInfo.InvariantCulture)},
                {"inputEvents",0}
            };
        }
        public abstract void BeginFrame();
        public virtual void Activate(int waitMs,System.Threading.CancellationToken token,Action check)
        { throw new InvalidOperationException("focus_unavailable"); }
        public abstract void Check();
        public abstract Bitmap Capture();
#if DSCAN
        internal virtual Bitmap TryHudRegion(Rectangle area) { return null; }
        internal virtual Bitmap PrintHudRegion(Rectangle area,out long printMs,out long scaleMs)
        {printMs=scaleMs=0;return null;}
#endif
        public abstract void Move(int x, int y, Action beforeMove=null);
        public abstract void Button(int button, bool down);
        public abstract void Wheel(int ticks);
        public abstract void Key(int code, bool down);
        public abstract bool Held(int code);
#if DIRECT_PILOT
        // Works while another window is in front. Reads the mouse, never moves it.
        internal virtual Point ScreenCursor()
        {
            var now=ReadCursor();
            return new Point((int)now["x"],(int)now["y"]);
        }
        // Time without any keyboard or mouse input in the whole desktop session.
        internal virtual long IdleMs() { return long.MaxValue; }
#endif
        public abstract void VerifyPointer(int x, int y);
        public virtual void CheckDestination(int x,int y) { Check(); }
    }

    // This backend has no native input calls and works without a visible desktop.
    sealed class Demo : Device
    {
#if AUTHORITY_TESTS || DIRECT_GUARD_TESTS
        internal Action<string,int> AfterEffect { get; set; }
        internal bool FailRelease { get; set; }
        // Geometry, DPI or client change. Never a plain focus loss.
        internal bool LoseFocus { get; set; }
#endif
#if DIRECT_PILOT && DIRECT_GUARD_TESTS
        // The operator's hand. Bypasses Emit, so it never counts as our input.
        internal Action AfterMove { get; set; }
        internal Action OnQuietPoll { get; set; }
        internal Action OnCapture { get; set; }
        internal Action OnVerify { get; set; }
        internal long TestIdleMs=long.MaxValue;
        internal void Nudge(int dx,int dy) { x+=dx; y+=dy; }
        internal Point Cursor { get { return new Point(x,y); } }
        internal override long IdleMs() { return TestIdleMs; }
        internal override Point ScreenCursor()
        {
            if(OnQuietPoll!=null)OnQuietPoll();
            return Cursor;
        }
#endif
#if AUTHORITY_TESTS
        internal int TestDpi { get; set; }
        public override int Dpi { get { return TestDpi>0?TestDpi:base.Dpi; } }
        internal bool StuckButton { get; set; }
        // The operator's mouse on every host. Bypasses Emit, so it is never our
        // input. A press comes before the move, a release after it.
        volatile int hand;
        // Ctrl+Shift+F12 in the operator's hand.
        internal bool Chord {get;set;}
        internal void Hand(int px,int py,int button=0){
            if(button!=0)hand=button;
            x=px;y=py;
            hand=button;
        }
#endif
#if CAPTURE_ONLY || MANAGED_FLIGHT
        internal Bitmap TestBoard { get; set; }
#endif
#if CAPTURE_ONLY
        internal Action<Graphics,int> TestDraw { get; set; }
#if DSCAN
        internal Func<Rectangle,Bitmap> TestHudRegion { get; set; }
        internal Func<Rectangle,Bitmap> TestPrintRegion { get; set; }
        internal override Bitmap PrintHudRegion(Rectangle area,out long printMs,out long scaleMs)
        {
            printMs=scaleMs=0;
            return TestPrintRegion==null?null:TestPrintRegion(area);
        }
        internal override Bitmap TryHudRegion(Rectangle area)
        {
            return TestHudRegion==null?null:TestHudRegion(area);
        }
#endif
#endif
        int x = 50, y = 60, clicks, keys, wheel;
        bool ctrlAtDown,ctrlClick;
        readonly string codeA,codeB;
        readonly HashSet<int> held = new HashSet<int>();
        Point last = new Point(-100, -100);
        public Demo()
        {
            Width = 1280; Height = 1024;
            var rng = new Random(Guid.NewGuid().GetHashCode());
            codeA = rng.Next(10000,100000).ToString();
            do { codeB = rng.Next(10000,100000).ToString(); } while(codeA==codeB);
        }
        public bool Match(string a,string b) { return a==codeA && b==codeB; }
        internal bool InBackground { get; set; }
        internal Func<string> Rival=()=>"rival";
        internal override Foreground LookInFront() { return InBackground?new Foreground(Rival):null; }
        public override object Describe()
        {
            return new { found=true, active=!InBackground, minimized=false, x=0,y=0,width=Width,height=Height,dpi=Dpi,
                simulation=new {heldCount=held.Count, clicks=clicks, keys=keys, wheel=wheel, cursorX=x,cursorY=y,ctrlClick=ctrlClick} };
        }
        public override void BeginFrame() {
#if DIRECT_GUARD_TESTS
            Front=LookInFront();
            if(InBackground)throw new FocusUnavailable("wrong_foreground_client");
#endif
        }
        public override void Activate(int waitMs,System.Threading.CancellationToken token,Action check)
        {
            check();
            Emit("focus",0,delegate { InBackground=false; });
        }
        public override Dictionary<string,object> ReadCursor()
        {
            return CursorSample(x,y,0,0,Width,Height,Dpi);
        }
        public override void Check() {
#if DIRECT_GUARD_TESTS
            Front=LookInFront();
            if(InBackground)throw new FocusUnavailable("focus_or_geometry_changed");
#endif
#if AUTHORITY_TESTS || DIRECT_GUARD_TESTS
            if(LoseFocus) throw new InvalidOperationException("focus_or_geometry_changed");
#endif
        }
        public override bool Held(int code) {
#if AUTHORITY_TESTS
            if(code!=0 && code==hand)return true;
            if(Chord && (code==16 || code==17 || code==123))return true;
#endif
            return held.Contains(code);
        }
        public override void Move(int px, int py, Action beforeMove=null)
        {
            if (beforeMove!=null) beforeMove();
            Emit("move",0,delegate { x = px; y = py; });
#if DIRECT_PILOT && DIRECT_GUARD_TESTS
            // Same order as the native backend: SetCursorPos, then an exact check.
            if(AfterMove!=null) { AfterMove(); PointerFault.Check(Trace,"after_set_cursor",px,py,x,y,false); }
#endif
        }
        public override void Button(int button, bool down)
        {
            Emit(down?"button.down":"button.up",button,delegate { ChangeButton(button,down); });
#if AUTHORITY_TESTS || DIRECT_GUARD_TESTS
            if(AfterEffect!=null) AfterEffect(down?"button.down":"button.up",button);
#endif
        }
        void ChangeButton(int button,bool down)
        {
#if AUTHORITY_TESTS || DIRECT_GUARD_TESTS
            if(!down && FailRelease) throw new InvalidOperationException("simulated_release_failed");
#endif
#if AUTHORITY_TESTS
            if(!down && StuckButton) return;
#endif
            if (down)
            {
                ctrlAtDown=button==1 && Held(17);
                ctrlClick=false;
                held.Add(button); clicks++; last = new Point(x, y);
            }
            else
            {
                ctrlClick=button==1 && ctrlAtDown && Held(17) && Held(1);
                held.Remove(button);
            }
        }
        public override void Key(int code, bool down)
        {
            Emit(down?"key.down":"key.up",code,delegate { ChangeKey(code,down); });
#if AUTHORITY_TESTS || DIRECT_GUARD_TESTS
            if(AfterEffect!=null) AfterEffect(down?"key.down":"key.up",code);
#endif
        }
        void ChangeKey(int code,bool down)
        {
            if (down) { held.Add(code); keys++; }
            else
            {
                if (code==17) ctrlAtDown=false;
                held.Remove(code);
            }
        }
        public override void Wheel(int ticks) { Emit("wheel",0,delegate { wheel += ticks; }); }
        public override void VerifyPointer(int px, int py)
        {
#if DIRECT_PILOT && DIRECT_GUARD_TESTS
            if(OnVerify!=null)OnVerify();
#endif
            PointerFault.Check(Trace,"verify",px,py,x,y,false);
        }
        public override Bitmap Capture()
        {
#if DIRECT_PILOT && DIRECT_GUARD_TESTS
            if(OnCapture!=null)OnCapture();
#endif
            Bitmap frame = new Bitmap(Width, Height, PixelFormat.Format32bppRgb);
            using (Graphics g = Graphics.FromImage(frame))
            using (Font font = new Font(FontFamily.GenericSansSerif, 19f))
            using (Font digits = new Font(FontFamily.GenericMonospace, 40f, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                g.Clear(Color.FromArgb(14, 22, 32));
                g.FillRectangle(Brushes.MidnightBlue, 640, 300, 480, 320);
                g.FillRectangle(Brushes.DarkSlateGray, 20, 780, 480, 240);
                g.DrawString("EveOS  /  DEMO", font, Brushes.White, 22, 18);
                g.DrawString("A   |   clicks " + clicks, font, Brushes.White, 662, 322);
                g.DrawString("B   |   keys " + keys + "   wheel " + wheel, font, Brushes.White, 42, 804);
                if (ctrlClick)
                {
                    g.FillRectangle(Brushes.SpringGreen,662,376,8,28);
                    g.DrawString("Ctrl + ЛКМ",font,Brushes.SpringGreen,680,374);
                }
                // The two independent labels are only sent as pixels, never as metadata.
                g.DrawString(codeA, digits, Brushes.White, 662, 496);
                g.DrawString(codeB, digits, Brushes.White, 42, 900);
#if CAPTURE_ONLY && DSCAN
                DScanFixture.Draw(g,keys);
#endif
                g.FillEllipse(Brushes.Gold, last.X-8, last.Y-8, 16, 16);
                g.FillEllipse(Brushes.Aqua, x-5, y-5, 10, 10);
#if CAPTURE_ONLY || MANAGED_FLIGHT
                if(TestBoard!=null) g.DrawImage(TestBoard,new Rectangle(TestBoard.Width==Width?0:200,TestBoard.Height==Height?0:100,TestBoard.Width,TestBoard.Height),
                    0,0,TestBoard.Width,TestBoard.Height,GraphicsUnit.Pixel);
#endif
#if CAPTURE_ONLY
                if(TestDraw!=null) TestDraw(g,keys);
#endif
            }
            return frame;
        }
    }

    sealed class EveWindow : Device
    {
        [StructLayout(LayoutKind.Sequential)]
        struct PointXY { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)]
        struct Rect { public int Left, Top, Right, Bottom; }
#if !CAPTURE_ONLY && !POINTER_ONLY
        // x64 INPUT: DWORD type, 4 bytes padding, then a 32-byte union.
        [StructLayout(LayoutKind.Explicit, Size = 40)]
        struct Input
        {
            [FieldOffset(0)] public uint Type;
            [FieldOffset(8)] public ushort Vk;
            [FieldOffset(10)] public ushort Scan;
            [FieldOffset(12)] public uint KeyFlags;
            [FieldOffset(16)] public int MouseData;
            [FieldOffset(20)] public uint MouseFlags;
        }
#endif
        const string User = "user32.dll";
        [DllImport(User)] static extern IntPtr GetForegroundWindow();
#if MOUSE_ONLY
        [DllImport(User)] static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport(User)] static extern bool ShowWindowAsync(IntPtr hwnd,int command);
#endif
        [DllImport(User)] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
        [DllImport(User, CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int n);
        [DllImport(User)] static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
        [DllImport(User)] static extern bool ClientToScreen(IntPtr hwnd, ref PointXY p);
        [DllImport(User)] static extern bool GetCursorPos(out PointXY p);
#if DIRECT_PILOT
        [StructLayout(LayoutKind.Sequential)]
        struct LastInput { public uint Size, Tick; }
        [DllImport(User)] static extern bool GetLastInputInfo(ref LastInput info);
        internal override long IdleMs()
        {
            var info=new LastInput{Size=8};
            // Unknown means recent. The caller then watches the mouse itself.
            return GetLastInputInfo(ref info)?unchecked((uint)Environment.TickCount-info.Tick):0;
        }
        internal override Point ScreenCursor()
        {
            PointXY p;
            if(!GetCursorPos(out p)) throw new PointerFault(Trace,"cursor_unavailable","quiet");
            return new Point(p.X,p.Y);
        }
#endif
        [DllImport(User)] static extern bool IsIconic(IntPtr hwnd);
        [DllImport(User)] static extern short GetAsyncKeyState(int code);
        [DllImport(User)] static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
#if DSCAN && !CAPTURE_ONLY
        [DllImport(User)] static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport(User)] static extern int ReleaseDC(IntPtr hwnd,IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dest,int x,int y,int width,int height,
            IntPtr source,int sourceX,int sourceY,uint operation);
        // Local sensor only. Never use a desktop DC, or hand this bitmap to a
        // screenshot, inspection request or input source. Some renderers return
        // black through GDI, so the caller must check for a recognizable HUD.
        internal override Bitmap TryHudRegion(Rectangle area)
        {
            Check();
            if(handle==IntPtr.Zero || area.IsEmpty || !new Rectangle(0,0,Width,Height).Contains(area))return null;
            IntPtr source=GetDC(handle);
            if(source==IntPtr.Zero)return null;
            Bitmap result=null;
            try {
                result=new Bitmap(area.Width,area.Height,PixelFormat.Format32bppRgb);
                using(var g=Graphics.FromImage(result)){
                    var dc=g.GetHdc();
                    try {
                        if(!BitBlt(dc,0,0,area.Width,area.Height,source,area.X,area.Y,0x00CC0020))return null;
                    } finally {g.ReleaseHdc(dc);}
                }
                Check();
                var accepted=result;result=null;
                return accepted;
            } finally {
                if(result!=null)result.Dispose();
                ReleaseDC(handle,source);
            }
        }
#endif
        [DllImport(User)] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr mode);
        [DllImport(User)] static extern IntPtr GetWindowDpiAwarenessContext(IntPtr hwnd);
        [DllImport(User)] static extern uint GetDpiForWindow(IntPtr hwnd);
#if !CAPTURE_ONLY
        [DllImport(User)] static extern bool SetCursorPos(int x, int y);
        [DllImport(User)] static extern IntPtr WindowFromPoint(PointXY p);
#endif
#if !CAPTURE_ONLY && !POINTER_ONLY
        [DllImport(User, SetLastError=true)] static extern uint SendInput(uint count, ref Input input, int size);
#endif
#if CLICK_ONLY || MOUSE_ONLY
        [DllImport(User)] static extern int GetSystemMetrics(int index);
#endif

        IntPtr handle, previousDpi;
        int pid;
#if DIRECT_PILOT || HUGE_SHADOW
        internal int SelectedPid { get { return pid; } }
#endif
        readonly int targetPid;
        PointXY origin;
        string title;
        uint dpi;
        public override int Dpi { get { return (int)dpi; } }

#if MOUSE_ONLY
        readonly KeyBindings keyboard;
#endif
        public EveWindow(int targetPid,KeyBindings bindings=null)
        {
            this.targetPid=targetPid;
#if MOUSE_ONLY
            keyboard=bindings;
#endif
        }
        // Preserve the pinned client and geometry, but never share per-thread DPI state or diagnostics.
        internal EveWindow CaptureView()
        {
            var view=(EveWindow)MemberwiseClone();
            view.previousDpi=IntPtr.Zero;
            view.Trace=null;
            return view;
        }
        public void Enter()
        {
            previousDpi = SetThreadDpiAwarenessContext(new IntPtr(-4));
            if (previousDpi == IntPtr.Zero) throw new InvalidOperationException("dpi_unavailable");
        }
        public void Leave()
        {
            if (previousDpi != IntPtr.Zero) SetThreadDpiAwarenessContext(previousDpi);
        }
        static string ReadTitle(IntPtr h)
        {
            var name = new StringBuilder(512);
            GetWindowText(h, name, name.Capacity);
            return name.ToString();
        }
        IntPtr FindClient(IntPtr front,out int chosenPid,out int matches,out int processes)
        {
            IntPtr chosen = IntPtr.Zero;
            chosenPid=matches=processes=0;
            foreach (var proc in Process.GetProcessesByName("exefile"))
            {
                using (proc)
                {
                    try
                    {
                        if ((targetPid!=0 && proc.Id!=targetPid) || (handle!=IntPtr.Zero && pid!=proc.Id)) continue;
                        processes++;
                        IntPtr h=proc.MainWindowHandle;
                        if (h==IntPtr.Zero || (handle!=IntPtr.Zero && h!=handle) ||
                            !ReadTitle(h).StartsWith("EVE - ",StringComparison.Ordinal)) continue;
                        matches++;
                        if (chosen==IntPtr.Zero || h==front) { chosen=h; chosenPid=proc.Id; }
                    }
                    catch (InvalidOperationException) { }
                }
            }
            return chosen;
        }
        static Foreground Owner(IntPtr window)
        {
            int id=0;
            if(window!=IntPtr.Zero)GetWindowThreadProcessId(window,out id);
            return new Foreground(id);
        }
        internal override Foreground LookInFront()
        {
            IntPtr front=GetForegroundWindow();
            bool eve=handle!=IntPtr.Zero?front==handle:ReadTitle(front).StartsWith("EVE - ",StringComparison.Ordinal);
            return eve?null:Owner(front);
        }
#if MOUSE_ONLY
        public override void Activate(int waitMs,System.Threading.CancellationToken token,Action check)
        {
            int id,matches,processes;
            IntPtr front=GetForegroundWindow();
            IntPtr chosen=FindClient(front,out id,out matches,out processes);
            if (chosen==IntPtr.Zero) throw new InvalidOperationException("no_matching_window");
            if (matches>1 && chosen!=front) throw new InvalidOperationException("ambiguous_client");
            string expected=ReadTitle(chosen);
            if (!expected.StartsWith("EVE - ",StringComparison.Ordinal) || (handle!=IntPtr.Zero && expected!=title))
                throw new InvalidOperationException("wrong_foreground_client");
            int current;
            if (GetWindowThreadProcessId(chosen,out current)==0 || current!=id)
                throw new InvalidOperationException("wrong_process");
            using (var proc=Process.GetProcessById(id))
                if (!String.Equals(proc.ProcessName,"exefile",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("wrong_process");
            check();
            bool minimized=IsIconic(chosen);
            bool request=front!=chosen || minimized;
            if (Trace!=null) { Trace.Fields["activationRequested"]=request; Trace.Fields["minimized"]=minimized; }
            var timer=Stopwatch.StartNew();
            if (minimized) Emit("restore",0,delegate { ShowWindowAsync(chosen,9); });
            if (request)
            {
                bool accepted=false;
                Emit("focus",0,delegate { accepted=SetForegroundWindow(chosen); });
                ForegroundAccepted=accepted;
                if (Trace!=null) Trace.Fields["foregroundAccepted"]=accepted;
            }
            while ((front=GetForegroundWindow())!=chosen || IsIconic(chosen))
            {
                token.ThrowIfCancellationRequested();
                CheckOperatorStop();
                int remaining=waitMs-(int)timer.ElapsedMilliseconds;
                if (remaining<=0) {
                    Front=front==chosen?null:Owner(front);
                    throw new InvalidOperationException("eve_focus_timeout");
                }
                token.WaitHandle.WaitOne(Math.Min(30,remaining));
            }
            // Allow the operator to finish a manual Alt+Tab if Windows denied activation.
            while (Held(18) && timer.ElapsedMilliseconds<waitMs)
            {
                token.ThrowIfCancellationRequested();
                CheckOperatorStop();
                token.WaitHandle.WaitOne(15);
            }
            check();
            // Pin this exact client before ActiveGeometry reads it again.
            if (GetWindowThreadProcessId(chosen,out current)==0 || current!=id || ReadTitle(chosen)!=expected)
                throw new InvalidOperationException("wrong_foreground_client");
            handle=chosen; pid=id; title=expected;
        }
#endif
        public override object Describe()
        {
            int chosenPid,matches,processes;
            IntPtr front=GetForegroundWindow();
            IntPtr chosen=FindClient(front,out chosenPid,out matches,out processes);
            if (Trace!=null)
            {
                Trace.Fields["found"]=chosen!=IntPtr.Zero;
                Trace.Fields["active"]=chosen!=IntPtr.Zero && chosen==front;
                Trace.Fields["ambiguous"]=matches>1 && chosen!=front;
                Trace.Fields["processCount"]=processes;
            }
            if (chosen==IntPtr.Zero) return new {found=false,active=false,processCount=processes,
                reason=processes==0?"no_process":front==IntPtr.Zero?"no_foreground_desktop":"no_matching_window"};
            if (matches>1 && chosen!=front) return new {found=true,active=false,ambiguous=true};
#if WINDOW_OBSERVATION
            // Pin the exact client selected by the first get_window. Never follow another foreground window.
            if(handle==IntPtr.Zero) { handle=chosen;pid=chosenPid;title=ReadTitle(chosen); }
            if(chosen!=handle || chosenPid!=pid || ReadTitle(chosen)!=title)
                throw new InvalidOperationException("client_changed");
#endif
            PointXY o=new PointXY(); Rect r;
            if (!GetClientRect(chosen,out r) || !ClientToScreen(chosen,ref o))
                throw new InvalidOperationException("geometry_unavailable");
            var render=ClientRenderSize(chosen);
            uint windowDpi=GetDpiForWindow(chosen);
            if (Trace!=null) Trace.Geometry(o.X,o.Y,r.Right,r.Bottom,windowDpi,render.Width,render.Height);
            return new {found=true,active=chosen==front,minimized=IsIconic(chosen),pid=chosenPid,
                renderWidth=render.Width,renderHeight=render.Height,
                x=o.X,y=o.Y,width=r.Right,height=r.Bottom,dpi=windowDpi};
        }
        public void WaitForActive(int limitMs, System.Threading.CancellationToken token)
        {
            var timer=Stopwatch.StartNew();
            while (limitMs>0)
            {
                token.ThrowIfCancellationRequested();
                CheckOperatorStop();
                var h=GetForegroundWindow();
                if (h!=IntPtr.Zero && !IsIconic(h) && (handle==IntPtr.Zero || handle==h)
                    && ReadTitle(h).StartsWith("EVE - ",StringComparison.Ordinal)) return;
                int remaining=limitMs-(int)timer.ElapsedMilliseconds;
                if (remaining<=0) {
                    Front=h!=IntPtr.Zero && h==handle?null:Owner(h);
                    throw new InvalidOperationException("eve_focus_timeout");
                }
                token.WaitHandle.WaitOne(Math.Min(100,remaining));
            }
        }
        void ActiveGeometry(out PointXY o,out Rect r,out uint currentDpi,bool observation=false)
        {
            IntPtr h = GetForegroundWindow();
#if WINDOW_OBSERVATION
            if(observation) h=handle;
#endif
            if(h==IntPtr.Zero) { Front=Owner(h); throw new FocusUnavailable("no_foreground_window"); }
            int id;
            GetWindowThreadProcessId(h, out id);
            string name = ReadTitle(h);
            // Another window, unless it proves below to be the client we start with.
            Front=h==handle?null:new Foreground(id);
            if(h!=handle && !name.StartsWith("EVE - ",StringComparison.Ordinal))
                throw new FocusUnavailable("wrong_foreground_client");
            if (id <= 0 || IsIconic(h) || !name.StartsWith("EVE - ", StringComparison.Ordinal) ||
                (targetPid != 0 && id != targetPid) || (handle != IntPtr.Zero && (handle != h || pid != id || name != title)))
                throw new InvalidOperationException("wrong_foreground_client");
            using (var p = Process.GetProcessById(id))
                if (!String.Equals(p.ProcessName, "exefile", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("wrong_process");
            o = new PointXY();
            if (!GetClientRect(h, out r) || !ClientToScreen(h, ref o) || r.Right < 1 || r.Bottom < 1 ||
                (long)r.Right * r.Bottom > 20000000) throw new InvalidOperationException("invalid_window_size");
            currentDpi=GetDpiForWindow(h);
            if(currentDpi==0) throw new InvalidOperationException("dpi_unavailable");
            handle=h; pid=id; title=name;
            Front=null;
            if (Trace!=null) Trace.Geometry(o.X,o.Y,r.Right,r.Bottom,currentDpi);
            CheckGeometry(o,r.Right,r.Bottom,currentDpi);
        }
        public override void BeginFrame()
        {
            Rect r;
            ActiveGeometry(out origin,out r,out dpi,true);
            Width=r.Right; Height=r.Bottom;
        }
        public override Dictionary<string,object> ReadCursor()
        {
            // Keep the geometry associated with the last screenshot untouched.
            PointXY o,p; Rect r; uint currentDpi;
            ActiveGeometry(out o,out r,out currentDpi);
            if (!GetCursorPos(out p)) throw new PointerFault(Trace,"cursor_unavailable","read_cursor");
            var sample=CursorSample(p.X,p.Y,o.X,o.Y,r.Right,r.Bottom,(int)currentDpi);
            CheckGeometry(o,r.Right,r.Bottom,currentDpi);
            return sample;
        }
        public override Dictionary<string,object> ReadKeyboard(string[] keys)
        {
            // A query must never rebind the geometry pinned by a prior pointer source.
            PointXY o; Rect r; uint currentDpi;
            ActiveGeometry(out o,out r,out currentDpi);
            var sample=KeyboardSample(keys);
            CheckGeometry(o,r.Right,r.Bottom,currentDpi);
            return sample;
        }
        public override void Check()
        {
            CheckGeometry(origin,Width,Height,dpi);
        }
        public override bool Held(int code) { return (GetAsyncKeyState(code) & 0x8000) != 0; }
        void CheckGeometry(PointXY expected,int width,int height,uint expectedDpi)
        {
            Rect r; int id; PointXY p = new PointXY();
            CheckOperatorStop();
            string mismatch=null;
#if WINDOW_OBSERVATION
            if (handle==IntPtr.Zero) mismatch="missing_client";
#else
            IntPtr front=GetForegroundWindow();
            bool ahead=handle!=IntPtr.Zero && front==handle;
            Front=ahead?null:Owner(front);
            if (!ahead) mismatch="focus_lost";
#endif
            else if (IsIconic(handle)) mismatch="minimized";
            else if (GetWindowThreadProcessId(handle,out id)==0 || id!=pid || ReadTitle(handle)!=title) mismatch="client_changed";
            else if (!GetClientRect(handle,out r) || !ClientToScreen(handle,ref p)) mismatch="geometry_unavailable";
            else if (r.Right!=width || r.Bottom!=height || p.X!=expected.X || p.Y!=expected.Y)
            {
                mismatch="geometry_changed";
                if (Trace!=null) Trace.GeometryChange(expected.X,expected.Y,width,height,p.X,p.Y,r.Right,r.Bottom);
            }
            else
            {
                uint current=GetDpiForWindow(handle);
                if (current!=expectedDpi)
                {
                    mismatch="dpi_changed";
                    if (Trace!=null) Trace.DpiChange(expectedDpi,current);
                }
            }
            if (mismatch==null) return;
            GuardDetail=mismatch;
            if (Trace!=null) Trace.Detail=mismatch;
            if(handle!=IntPtr.Zero && (mismatch=="focus_lost" || mismatch=="minimized"))
                throw new FocusUnavailable("focus_or_geometry_changed");
            throw new InvalidOperationException("focus_or_geometry_changed");
        }
        // PrintWindow paints in the target's DPI space. Input and regions always
        // use physical client pixels (the per-monitor context installed by Enter).
        static Size ClientRenderSize(IntPtr hwnd)
        {
            IntPtr context=GetWindowDpiAwarenessContext(hwnd);
            if (context==IntPtr.Zero) throw new InvalidOperationException("dpi_unavailable");
            IntPtr old=SetThreadDpiAwarenessContext(context);
            if (old==IntPtr.Zero) throw new InvalidOperationException("dpi_unavailable");
            try
            {
                Rect r;
                if (!GetClientRect(hwnd,out r)) throw new InvalidOperationException("geometry_unavailable");
                return new Size(r.Right,r.Bottom);
            }
            finally
            {
                if (SetThreadDpiAwarenessContext(old)==IntPtr.Zero)
                    throw new InvalidOperationException("dpi_restore_failed");
            }
        }
#if TRIO_FIELD
        internal Bitmap FieldFrame(){return CaptureNative();}
#endif
#if COMBAT_REFLEX
        internal Bitmap CaptureCombat()
        {
            using(var native=CaptureNative()){
                CombatFrameProfile.Mark("scale");
                if(Width!=1920 || Height!=1008 || Dpi!=120)
                    throw new InvalidOperationException("combat_layout");
                return CombatRegions.ScaleCombat(native);
            }
        }
#endif
#if DIRECT_PILOT
        // Overview and the speed on the HUD, for WakeWatch. One print of the client,
        // then only the lines that are read. X stays 0, see CombatRegions.
        internal WakeWatch.Shot CaptureWake(bool ship=false)
        {
            using(var native=CaptureNative())return WakeAreas(native,ship);
        }
        // ship: the modules and the dial as well, else only the speed.
        internal static WakeWatch.Shot WakeAreas(Bitmap native,bool ship=false)
        {
            var panel=WakeWatch.PanelArea;
            var hud=HugePanelReader.ShipArea;
            // Where a cut begins decides how well GDI+ keeps its place between the pixels.
            // On the 2400x1261 of the client a cut from line 602, the first of the HUD, is
            // off by up to 14 of 255 and some digits of the speed are not read. From two
            // lines higher it is off by 1.
            var speed=ship?new Rectangle(0,hud.Y-2,hud.Right,hud.Height+2):new Rectangle(0,hud.Y+330,hud.X+140,60);
            var s=new WakeWatch.Shot();
            try{
                using(var part=ScaleRegion(native,1920,1008,new Rectangle(0,0,1920,panel.Height),false))
                    s.Panel=part.Clone(panel,PixelFormat.Format32bppRgb);
                if(!HasPixels(s.Panel))throw new InvalidOperationException("empty_or_failed_capture");
                s.Ship=new Bitmap(hud.Width,hud.Height,PixelFormat.Format32bppRgb);
                using(var part=ScaleRegion(native,1920,1008,speed,false))
                using(var g=Graphics.FromImage(s.Ship))
                    g.DrawImage(part,new Rectangle(0,speed.Y-hud.Y,speed.Width-hud.X,speed.Height),new Rectangle(hud.X,0,speed.Width-hud.X,speed.Height),GraphicsUnit.Pixel);
                return s;
            }catch{s.Dispose();throw;}
        }
#endif
        Bitmap CaptureNative()
        {
            Check();
            var render=ClientRenderSize(handle);
            if (render.Width<1 || render.Height<1 || (long)render.Width*render.Height>20000000)
                throw new InvalidOperationException("invalid_render_size");
            if (Trace!=null) Trace.Geometry(origin.X,origin.Y,Width,Height,dpi,render.Width,render.Height);
            var frame = PrintClient(handle,render.Width,render.Height,Trace);
            try
            {
                var after=ClientRenderSize(handle);
                if (after!=render)
                {
                    GuardDetail="render_size_changed";
                    if (Trace!=null)
                    {
                        Trace.Detail="render_size_changed";
                        Trace.Fields["actualRenderWidth"]=after.Width;
                        Trace.Fields["actualRenderHeight"]=after.Height;
                    }
                    throw new InvalidOperationException("focus_or_geometry_changed");
                }
                Check();
                return frame;
            }
            catch { frame.Dispose(); throw; }
        }
        public override Bitmap Capture()
        {
            var frame=CaptureNative();
#if CAPTURE_ONLY && BELT_COMPARE
            try { BeltCompare.Native=(Bitmap)frame.Clone(); }
            catch { frame.Dispose(); throw; }
#endif
#if COMBAT_REFLEX
            CombatFrameProfile.Mark("scale");
#endif
            if (frame.Width==Width && frame.Height==Height) return frame;
            long scale=Trace==null?0:Stopwatch.GetTimestamp();
            try { using (frame) return ScaleClient(frame,Width,Height); }
            finally { if (Trace!=null) Trace.Fields["scaleMs"]=Trace.Since(scale); }
        }
        internal static Bitmap ScaleClient(Bitmap source,int width,int height)
        {
            return ScaleRegion(source,width,height,new Rectangle(0,0,width,height),true);
        }
#if DSCAN
        internal override Bitmap PrintHudRegion(Rectangle area,out long printMs,out long scaleMs)
        {
            var clock=Stopwatch.StartNew();
            using(var native=CaptureNative()){
                printMs=clock.ElapsedMilliseconds;
                var part=ScaleRegion(native,Width,Height,area,false);
                scaleMs=clock.ElapsedMilliseconds-printMs;
                return part;
            }
        }
#endif
        // Use the full client's transform even for a small destination. Clipping
        // avoids rounding the source rectangle and shifting fine gauge marks.
        internal static Bitmap ScaleRegion(Bitmap source,int width,int height,Rectangle area,bool validate)
        {
            if(area.Width<=0 || area.Height<=0 || !new Rectangle(0,0,width,height).Contains(area))
                throw new ArgumentException("invalid_capture_region");
            if(!validate && source.Width==width && source.Height==height)
                return source.Clone(area,PixelFormat.Format32bppRgb);
            var result=new Bitmap(area.Width,area.Height,PixelFormat.Format32bppRgb);
            try
            {
                using (var g=Graphics.FromImage(result))
                using (var edges=new ImageAttributes())
                {
                    edges.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY);
                    g.CompositingMode=System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                    g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                    g.PixelOffsetMode=System.Drawing.Drawing2D.PixelOffsetMode.Half;
                    g.DrawImage(source,new Rectangle(-area.X,-area.Y,width,height),0,0,source.Width,source.Height,GraphicsUnit.Pixel,edges);
                }
                if (validate && !HasPixels(result)) throw new InvalidOperationException("empty_or_failed_capture");
                return result;
            }
            catch { result.Dispose(); throw; }
        }
        internal static Bitmap PrintClient(IntPtr hwnd, int width, int height,CallTrace trace=null)
        {
            // Windows can report success without drawing anything. Only a nonblack
            // frame can serve as the basis for the next input operation.
            foreach (uint flags in new uint[] {3,1})
            {
                long start=trace==null?0:Stopwatch.GetTimestamp();
                Bitmap image=TryPrint(hwnd,width,height,flags);
                if (trace!=null) trace.Fields["print"+flags+"Ms"]=trace.Since(start);
                if(image==null) continue;
                try
                {
                    if (trace!=null) start=Stopwatch.GetTimestamp();
                    bool valid=HasPixels(image);
                    if (trace!=null)
                    {
                        trace.Fields["validate"+flags+"Ms"]=trace.Since(start);
                        trace.Fields["valid"+flags]=valid;
                    }
                    if(valid) return image;
                }
                catch { image.Dispose(); throw; }
                image.Dispose();
            }
            throw new InvalidOperationException("empty_or_failed_capture");
        }
        internal static bool HasPixels(Bitmap image)
        {
            var area=new Rectangle(0,0,image.Width,image.Height);
            BitmapData data=image.LockBits(area,ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
            try
            {
                var row=new int[image.Width];
                for(int y=0;y<image.Height;y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),row,0,row.Length);
                    foreach(int pixel in row) if((pixel & 0x00ffffff)!=0) return true;
                }
                return false;
            }
            finally { image.UnlockBits(data); }
        }
        static Bitmap TryPrint(IntPtr hwnd, int width, int height,uint flags)
        {
            var bmp = new Bitmap(width, height, PixelFormat.Format32bppRgb);
            bool printed;
            try
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    IntPtr dc = g.GetHdc();
                    try
                    {
                        printed=PrintWindow(hwnd,dc,flags);
                    }
                    finally { g.ReleaseHdc(dc); }
                }
                if(printed) return bmp;
                bmp.Dispose();
                return null;
            }
            catch { bmp.Dispose(); throw; }
        }
#if CAPTURE_ONLY
        public override void Move(int x, int y, Action beforeMove=null) { throw new NotSupportedException("capture_only"); }
        public override void VerifyPointer(int x, int y) { throw new NotSupportedException("capture_only"); }
#else
        public override void CheckDestination(int x,int y)
        {
            Check();
            PointXY p = new PointXY { X = origin.X + x, Y = origin.Y + y };
            if (WindowFromPoint(p) != handle)
            {
                throw new PointerFault(Trace,"point_obstructed","destination",x,y);
            }
        }
        public override void Move(int x, int y, Action beforeMove=null)
        {
            CheckDestination(x,y);
#if POINTER_ONLY || CLICK_ONLY || MOUSE_ONLY
            if (beforeMove==null) throw new InvalidOperationException("missing_pointer_guard");
#endif
            if (beforeMove!=null) beforeMove();
            Emit("move",0,delegate {
                if (!SetCursorPos(origin.X+x,origin.Y+y)) throw new InvalidOperationException("move_failed");
            });
            VerifyPosition(x,y,"after_set_cursor");
        }
        public override void VerifyPointer(int x, int y)
        {
            VerifyPosition(x,y,"verify");
        }
        void VerifyPosition(int x,int y,string stage)
        {
            PointXY p;
            bool read=GetCursorPos(out p);
            bool blocked=read && p.X==x+origin.X && p.Y==y+origin.Y && WindowFromPoint(p)!=handle;
            PointerFault.Check(Trace,stage,x,y,read?(int?)(p.X-origin.X):null,read?(int?)(p.Y-origin.Y):null,blocked);
        }
#endif
#if CAPTURE_ONLY || POINTER_ONLY
        public override void Button(int button, bool down) { throw new NotSupportedException("buttons_disabled"); }
        public override void Key(int code, bool down) { throw new NotSupportedException("keys_disabled"); }
        public override void Wheel(int ticks) { throw new NotSupportedException("wheel_disabled"); }
#else
        static void Send(Input e)
        {
            if (SendInput(1, ref e, 40) != 1) throw new Win32Exception(Marshal.GetLastWin32Error(), "send_input_failed");
        }
#if MOUSE_ONLY && ATLAS_INPUT
        internal override string AtlasLabel(string id)
        {
            return Store.LookupLabel(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "EveOS","Navigator","astra.sqlite"),id);
        }
        internal override void UnicodeKey(char value,bool down)
        {
            if(keyboard==null || keyboard.Combat==null) throw new InvalidOperationException("keys_disabled");
            Emit(down?"unicode.down":"unicode.up",65536+value,delegate {
                Send(new Input{Type=1,Scan=value,KeyFlags=down?4u:6u});
            });
        }
#endif
        public override void Button(int button, bool down)
        {
#if CLICK_ONLY || MOUSE_ONLY
            if (button!=1 && button!=2) throw new NotSupportedException("button_disabled");
            if (down && GetSystemMetrics(23)!=0) throw new InvalidOperationException("buttons_swapped");
#endif
            uint flags = button == 1 ? 2u : button == 2 ? 8u : 32u;
            Emit(down?"button.down":"button.up",button,delegate {
                Send(new Input { MouseFlags = down ? flags : flags << 1 });
            });
        }
#if CLICK_ONLY
        public override void Wheel(int ticks) { throw new NotSupportedException("wheel_disabled"); }
#else
        public override void Wheel(int ticks)
        {
            Emit("wheel",0,delegate { Send(new Input { MouseFlags = 0x800, MouseData = ticks * 120 }); });
        }
#endif
#if CLICK_ONLY
        public override void Key(int code, bool down) { throw new NotSupportedException("keys_disabled"); }
#else
        public override void Key(int code, bool down)
        {
#if MOUSE_ONLY
            if (keyboard==null || !keyboard.ContainsCode(code)) throw new NotSupportedException("unsupported_key");
#endif
            bool extended = code >= 33 && code <= 46;
            Emit(down?"key.down":"key.up",code,delegate {
                Send(new Input { Type = 1, Vk = (ushort)code, KeyFlags = (down ? 0u : 2u) | (extended ? 1u : 0u) });
            });
        }
#endif
#endif
    }
}
