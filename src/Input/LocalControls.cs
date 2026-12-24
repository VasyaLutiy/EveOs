#if DSCAN
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace EveOS
{
    // Owned by a dedicated local thread, independent of Codex, its pipe and the desktop focus.
    // No registration at startup. Both function keys must be verified against the user's bindings.
    sealed class LocalControls : IDisposable
    {
        const int First=0x4e10;
        readonly InputAuthority authority;
        readonly Action<ControlMode> feedback;
        readonly int thread=Thread.CurrentThread.ManagedThreadId;
        readonly Action<int> remove;
        int count;
        bool ready;

        [StructLayout(LayoutKind.Sequential)]
        struct Message
        {
            internal IntPtr hwnd;
            internal uint message;
            internal UIntPtr wparam;
            internal IntPtr lparam;
            internal uint time;
            internal int x,y;
            internal uint reserved;
        }
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hwnd,int id,uint modifiers,uint key);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd,int id);
        [DllImport("user32.dll")] static extern bool PeekMessageW(out Message message,IntPtr hwnd,uint min,uint max,uint flags);

        internal LocalControls(InputAuthority owner,int pauseKey,int takeoverKey,ISet<int> verifiedFree,
            Action<ControlMode> signal,Func<int,int,int,bool> register=null,Action<int> unregister=null)
        {
            if(owner==null || signal==null || verifiedFree==null || (register==null)!=(unregister==null))
                throw new ArgumentException("missing_control_backend");
            if(pauseKey==takeoverKey) throw new ArgumentException("key_conflict");
            // F9 is already in use on this laptop. Refuse both roles before any registration.
            if(pauseKey==0x78 || takeoverKey==0x78) throw new ArgumentException("F9_in_use");
            authority=owner;
            feedback=signal;
            remove=unregister ?? (id=>{ UnregisterHotKey(IntPtr.Zero,id); });
            register=register ?? ((id,key,mods)=>RegisterHotKey(IntPtr.Zero,id,(uint)(mods|0x4000),(uint)key));
            try {
                foreach(int key in new[]{pauseKey,takeoverKey}) {
                    // F12 is reserved for the existing panic chord. Never bind gameplay letters.
                    if(key<0x75 || key>0x87 || key==0x7b || !verifiedFree.Contains(key))
                        throw new ArgumentException("key_not_verified");
                    // Include held Alt, Ctrl and Shift. Never synthesize or release modifiers.
                    for(int mods=0;mods<8;mods++) {
                        if(!register(First+count,key,mods)) throw new InvalidOperationException("key_conflict");
                        count++;
                    }
                }
                ready=true;
            } catch { Dispose(); throw; }
        }

        internal bool Receive(int id)
        {
            if(!ready || id<First || id>=First+count) return false;
            if(id<First+8) authority.Pause();
            else authority.TakeOver();
            feedback(authority.Mode);
            return true;
        }
        internal void Run(CancellationToken stop)
        {
            CheckThread();
            if(!ready) throw new ObjectDisposedException("controls");
            try {
                while(!stop.IsCancellationRequested) {
                    Message msg;
                    if(PeekMessageW(out msg,IntPtr.Zero,0x312,0x312,1)) Receive((int)msg.wparam.ToUInt32());
                    else stop.WaitHandle.WaitOne(5);
                }
            } finally { Dispose(); }
        }
        void CheckThread()
        {
            if(thread!=Thread.CurrentThread.ManagedThreadId) throw new InvalidOperationException("wrong_hotkey_thread");
        }
        public void Dispose()
        {
            CheckThread();
            if(ready) {
                ready=false;
                if(authority.Mode==ControlMode.Pilot) authority.Pause();
            }
            while(count>0) remove(First+ --count);
        }
    }
}
#endif
