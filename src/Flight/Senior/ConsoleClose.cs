using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace EveOS
{
    // The window cross, sign-out and power-off. .NET reports only Ctrl+C and Ctrl+Break.
    // Windows ends the process about five seconds after the event or when the handler
    // returns, so input is revoked first and the service gets the rest of that time.
    sealed class ConsoleClose : IDisposable
    {
        internal const int GraceMs=4300;
        delegate bool Handler(uint kind);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool SetConsoleCtrlHandler(Handler handler,bool add);
        const uint CloseEvent=2,LogoffEvent=5,ShutdownEvent=6;
        readonly Handler handler; // The field keeps the delegate alive for Windows.
        readonly ManualResetEvent finished=new ManualResetEvent(false);
        internal ConsoleClose(Action revoke)
        {
            handler=kind=>{
                if(kind!=CloseEvent && kind!=LogoffEvent && kind!=ShutdownEvent) return false;
                var time=Stopwatch.StartNew();
                try { revoke(); } catch(Exception) {} // The marker stays set, the next start asks for inspection.
                finished.WaitOne((int)Math.Max(0,GraceMs-time.ElapsedMilliseconds));
                return true;
            };
            if(!SetConsoleCtrlHandler(handler,true)) throw new InvalidOperationException("console_handler_failed");
        }
        // The service has saved its state. The handler may return at once.
        public void Dispose() { finished.Set();SetConsoleCtrlHandler(handler,false); }
    }
}
