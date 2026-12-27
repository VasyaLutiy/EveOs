using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace EveOS
{
    // One look at the client, as it goes to the disk.
    sealed class ChaseFrame
    {
        internal int N {get;set;}
        // Start of the capture. At is on the clock of the rule.
        internal DateTime Utc {get;set;}
        internal long At {get;set;}
        // Null for a recording, where nobody was waiting for the answer.
        internal Stopwatch Age {get;set;}
        // As they came: 1 cards, 2 Selected Item and Overview, 3 ship HUD.
        internal byte[][] Png {get;set;}
        // A picture of the whole client was being taken at that moment.
        internal bool Beside {get;set;}
        internal string Cursor {get;set;}
    }

    // All disk work. Pictures wait in a short queue and are dropped when it is
    // full, lines of the decision log are never dropped.
    sealed class ChaseWriter : IDisposable
    {
        // About 40 s of frames, 25 MB.
        internal const int Limit=120;
        const long MinFree=700L*1024*1024;
        readonly Queue<KeyValuePair<bool,Action>> queue=new Queue<KeyValuePair<bool,Action>>();
        readonly Thread thread;
        readonly StreamWriter log,decisions;
        readonly bool pictures;
        // The tests make the disk slow with it.
        readonly Action before;
        int waiting;
        bool closed;
        internal readonly string Folder;
        internal int Saved,Dropped,WholeSaved,WholeDropped;
        internal string Trouble;

        internal ChaseWriter(string folder,bool save,Action slow=null){
            Folder=folder;pictures=save;before=slow;
            Directory.CreateDirectory(folder);
            decisions=new StreamWriter(Path.Combine(folder,"decisions.jsonl"),false,new UTF8Encoding(false)){AutoFlush=true};
            if(save)log=new StreamWriter(Path.Combine(folder,"log.jsonl"),false,new UTF8Encoding(false)){AutoFlush=true};
            thread=new Thread(Work){Name="chase files",IsBackground=true,Priority=ThreadPriority.BelowNormal};
            thread.Start();
        }
        bool Add(bool picture,Action job){
            lock(queue){
                if(closed || picture && waiting>=Limit)return false;
                if(picture)waiting++;
                queue.Enqueue(new KeyValuePair<bool,Action>(picture,job));
                Monitor.Pulse(queue);
                return true;
            }
        }
        void Work(){
            while(true){
                KeyValuePair<bool,Action> job;
                lock(queue){
                    while(queue.Count==0){if(closed)return;Monitor.Wait(queue);}
                    job=queue.Dequeue();
                    if(job.Key)waiting--;
                }
                if(before!=null)before();
                job.Value();
            }
        }
        // A full disk must not end the observation.
        bool Try(Action write,bool picture){
            try{
                if(picture && new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Folder))).AvailableFreeSpace<MinFree)
                    throw new IOException("low_disk");
                write();
                return true;
            }catch(Exception e){
                Trouble=Trouble??e.Message;
                return false;
            }
        }
        // False when the files of this frame will not exist.
        internal bool Frame(ChaseFrame f){
            if(!pictures)return false;
            bool taken=Add(true,()=>{
                string file=Path.Combine(Folder,f.N.ToString("0000"));
                // The order of the fields is what the replay looks for.
                string line=Json.Encode(new {cursor=f.Cursor,t=f.Utc.ToLocalTime().ToString("HH:mm:ss.fff",CultureInfo.InvariantCulture),
                    capturedUtc=Stamp(f.Utc),atMs=f.At,n=f.N});
                bool done=Try(()=>{
                    for(int i=0;i<f.Png.Length;i++)File.WriteAllBytes(file+"-"+(i+1)+".png",f.Png[i]);
                    log.WriteLine(line);
                },true);
                if(done)Interlocked.Increment(ref Saved);
                else{
                    Interlocked.Increment(ref Dropped);
                    for(int i=1;i<=f.Png.Length;i++){string half=file+"-"+i+".png";Try(()=>File.Delete(half),false);}
                }
            });
            if(!taken)Interlocked.Increment(ref Dropped);
            return taken;
        }
        internal void Whole(int n,byte[] jpeg){
            if(!pictures)return;
            if(!Add(true,()=>{
                if(Try(()=>File.WriteAllBytes(Path.Combine(Folder,n.ToString("0000")+"-full.jpg"),jpeg),true))WholeSaved++;
                else Interlocked.Increment(ref WholeDropped);
            }))Interlocked.Increment(ref WholeDropped);
        }
        internal void Line(object facts){Add(false,()=>Try(()=>decisions.WriteLine(Json.Encode(facts)),false));}
        internal static string Stamp(DateTime utc){return utc.ToString("O",CultureInfo.InvariantCulture);}
        // Everything accepted is written before the counts are final.
        internal void Finish(){
            lock(queue){closed=true;Monitor.PulseAll(queue);}
            thread.Join();
        }
        // The last line needs the final counts, so it is written after Finish.
        internal void Last(object facts){Try(()=>decisions.WriteLine(Json.Encode(facts)),false);}
        public void Dispose(){
            Finish();
            decisions.Dispose();
            if(log!=null)log.Dispose();
        }
    }
}
