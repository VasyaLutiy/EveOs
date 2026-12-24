using System;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    static class CommandPipe
    {
        static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
        internal static string Name(bool demo)
        {
            return "EveOS.Command.1."+(demo?"sim.":"live.")+WindowsIdentity.GetCurrent().User.Value;
        }
        internal static string EventName(bool demo){return Name(demo)+".events";}
#if !COMMAND_CLIENT
        internal static PipeSecurity LocalAccess()
        {
            var acl=new PipeSecurity();
            acl.SetAccessRuleProtection(true,false);
            acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),
                PipeAccessRights.FullControl,AccessControlType.Deny));
            acl.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User,PipeAccessRights.FullControl,AccessControlType.Allow));
            return acl;
        }
#endif
        internal static Map Read(PipeStream stream,int limit)
        {
            var data=new byte[limit];
            int n=0;
            do {
                if(n==limit)throw new InvalidDataException();
                int count=stream.Read(data,n,limit-n);
                if(count==0)throw new EndOfStreamException();
                n+=count;
            } while(!stream.IsMessageComplete);
            return Json.Parse(Utf8.GetString(data,0,n)).AsMap();
        }
        internal static void Write(PipeStream stream,object item)
        {
            byte[] data=Utf8.GetBytes(Json.Encode(item));
            stream.Write(data,0,data.Length);
        }
        internal static Map Send(bool demo,Map args,CancellationToken cancel=default(CancellationToken))
        {
            bool events=Equals(args.Get("action"),"snapshot") || Equals(args.Get("action"),"wait_events") ||
                Equals(args.Get("action"),"event_log") || Equals(args.Get("action"),"operator_wait");
            int timeout=events?args.Num("timeoutMs",0,900000,Equals(args.Get("action"),"operator_wait")?900000:60000)+6000:6000;
            using(var pipe=new NamedPipeClientStream(".",events?EventName(demo):Name(demo),PipeDirection.InOut,PipeOptions.Asynchronous,
                TokenImpersonationLevel.Identification)){
                pipe.Connect(1200);
                pipe.ReadMode=PipeTransmissionMode.Message;
                using(cancel.Register(pipe.Dispose))
                using(var limit=new Timer(_=>pipe.Dispose(),null,timeout,Timeout.Infinite)){
                    Write(pipe,args);
                    return Read(pipe,131072);
                }
            }
        }
    }

#if !COMMAND_CLIENT
    // All pipe IO runs off the control thread. Only Pump may touch the director.
    sealed class CommandBridge : IDisposable
    {
        sealed class Pending
        {
            internal Map Args;
            internal object Result;
            internal readonly System.Diagnostics.Stopwatch Age=System.Diagnostics.Stopwatch.StartNew();
        }
        readonly bool demo;
        readonly EventEndpoint events;
        readonly object gate=new object();
        readonly NamedPipeServerStream pipe;
        readonly Thread reader;
        Pending waiting;
        volatile bool stopped;
        internal CommandBridge(bool simulation,bool withEvents=true)
        {
            demo=simulation;
            pipe=new NamedPipeServerStream(CommandPipe.Name(demo),PipeDirection.InOut,1,PipeTransmissionMode.Message,
                PipeOptions.Asynchronous,8192,65536,CommandPipe.LocalAccess());
            try{if(withEvents)events=new EventEndpoint(demo);}
            catch(Exception ex){Console.Error.WriteLine("Events disabled / "+ex.GetType().Name);}
            reader=new Thread(ReadLoop){IsBackground=true};
            reader.Start();
        }
        void ReadLoop()
        {
            while(!stopped){
                try{
                    pipe.WaitForConnection();
                    using(var timeout=new Timer(_=>{
                        try{pipe.Disconnect();}catch(IOException){}catch(InvalidOperationException){}
                    },null,4500,Timeout.Infinite)){
                        var job=new Pending{Args=CommandPipe.Read(pipe,8192)};
                        lock(gate){
                            waiting=job;
                            while(!stopped && job.Result==null && job.Age.ElapsedMilliseconds<3000)Monitor.Wait(gate,100);
                            waiting=null;
                        }
                        if(!stopped){
                            CommandPipe.Write(pipe,job.Result??new {ok=false,error="timeout_check_status"});
                            // Disconnect discards unread replies on Windows. The watchdog bounds a stalled reader.
                            pipe.WaitForPipeDrain();
                        }
                    }
                } catch(Exception ex){
                    if(!stopped && !(ex is IOException) && !(ex is ObjectDisposedException))
                        Console.Error.WriteLine("Command / "+ex.GetType().Name);
                } finally {
                    try {if(pipe.IsConnected)pipe.Disconnect();} catch(IOException){} catch(ObjectDisposedException){}
                }
            }
        }
        internal void Pump(Director director,bool connected,long now)
        {
            if(events!=null)director.Events=events.Bus;
            Pending job;
            lock(gate){
                job=waiting;
                if(job==null)return;
                waiting=null;
            }
            object result;
            try{
                result=job.Age.ElapsedMilliseconds>1500 || !pipe.IsConnected?
                    (object)new {ok=false,error="expired"}:director.Command(job.Args,connected,now,demo);
            } catch(ArgumentException){result=new {ok=false,error="invalid_arguments"};}
            lock(gate){job.Result=result;Monitor.PulseAll(gate);}
        }
        public void Dispose()
        {
            stopped=true;
            if(events!=null)events.Dispose();
            lock(gate)Monitor.PulseAll(gate);
            pipe.Dispose();
            reader.Join(1000);
        }
    }
#endif
}
