using System;
using System.IO;

namespace EveOS
{
    // Shared by ordinary servers, exclusive during managed control. The two
    // environments have separate domains; a simulator never claims the desktop.
    sealed class InputHost : IDisposable
    {
        FileStream file;
        readonly string path;
        readonly bool exclusive,perOrder;
        internal bool RecoveryRequired { get { return file!=null && file.Length!=0; } }

        internal InputHost(bool simulation,bool managed,bool perOrder=false)
        {
            if(perOrder && !managed) throw new ArgumentException("not_controller");
            this.perOrder=perOrder;
            exclusive=managed;
            string root=simulation?Path.GetTempPath():Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string dir=Path.Combine(root,"EveOS","Control");
            Directory.CreateDirectory(dir);
            path=Path.Combine(dir,simulation?"simulation.state":"desktop.state");
            file=Open(managed && !perOrder);
            if((!managed || perOrder) && RecoveryRequired) {
                file.Dispose();
                throw new InvalidOperationException("input_host_locked");
            }
            if(perOrder) { file.Dispose();file=null; }
        }

        FileStream Open(bool own)
        {
            try {
                return new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,
                    own?FileShare.None:FileShare.ReadWrite);
            } catch(IOException ex) { throw new IOException("input_host_busy",ex); }
        }

        // Write before issuing a capability. An abrupt process exit leaves the
        // marker set. Only a verified stop or explicit recovery clears it.
        internal void Mark(bool dirty)
        {
            if(!exclusive) throw new InvalidOperationException("not_controller");
            if(perOrder && file==null) {
                if(!dirty) return; // An idle stop must never clear another owner's marker.
                FileStream candidate;
                try { candidate=Open(true); }
                catch(IOException ex) { throw new InvalidOperationException("input_host_busy",ex); }
                // Recheck under FileShare.None, even after a successful process preflight.
                try {
                    if(candidate.Length!=0) throw new InvalidOperationException("input_host_locked");
                    candidate.SetLength(1);
                    candidate.Flush(true);
                    file=candidate;
                } catch {candidate.Dispose();throw;}
                return;
            }
            file.SetLength(dirty?1:0);
            file.Flush(true);
            if(perOrder && !dirty) {file.Dispose();file=null;}
        }
        public void Dispose() { if(file!=null) file.Dispose(); }
    }
}
