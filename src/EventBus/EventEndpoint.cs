using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;

namespace EveOS
{
    // Separate, bounded read-only listeners. Never wait for a client on the Director thread.
    sealed class EventEndpoint : IDisposable
    {
        const int Slots=4;
        readonly CancellationTokenSource shutdown=new CancellationTokenSource();
        readonly bool demo;
        internal readonly EventBus Bus;
        readonly Thread[] workers=new Thread[Slots];

        internal EventEndpoint(bool simulation)
        {
            demo=simulation;
            Bus=EventBus.Load();
            try{
                for(int i=0;i<Slots;i++){
                    var first=Open();
                    workers[i]=new Thread(()=>Serve(first)){IsBackground=true,Name="EveOS.Events"};
                    workers[i].Start();
                }
            }catch{Dispose();throw;}
        }
        NamedPipeServerStream Open()
        {
            return new NamedPipeServerStream(CommandPipe.EventName(demo),PipeDirection.InOut,Slots,
                PipeTransmissionMode.Message,PipeOptions.Asynchronous,8192,65536,CommandPipe.LocalAccess());
        }
        void Serve(NamedPipeServerStream first)
        {
            while(!shutdown.IsCancellationRequested){
                try{
                    using(var pipe=first??Open())
                    using(shutdown.Token.Register(pipe.Dispose)){
                        first=null;
                        pipe.WaitForConnection();
                        using(var timer=new Timer(_=>pipe.Dispose(),null,4000,Timeout.Infinite)){
                            object reply;
                            try{
                                var args=CommandPipe.Read(pipe,8192);
                                int limit=args.Num("timeoutMs",0,900000,Equals(args.Get("action"),"operator_wait")?900000:60000);
                                timer.Change(limit+5000,Timeout.Infinite);
                                // One request per connection. EOF or a second message cancels the subscription.
                                var eof=pipe.ReadAsync(new byte[1],0,1);
                                reply=Bus.Request(args,()=>eof.IsCompleted);
                            }catch(ArgumentException){reply=new {ok=false,error="invalid_arguments"};}
                            timer.Change(4000,Timeout.Infinite);
                            CommandPipe.Write(pipe,reply);
                            pipe.WaitForPipeDrain();
                        }
                    }
                }catch(Exception ex){
                    if(shutdown.IsCancellationRequested)return;
                    if(!(ex is IOException || ex is ObjectDisposedException || ex is InvalidOperationException))
                        Console.Error.WriteLine("Event listener / "+ex.GetType().Name);
                    Thread.Sleep(25);
                }
            }
        }
        public void Dispose()
        {
            Bus.Stop();
            shutdown.Cancel();
            foreach(var t in workers)if(t!=null && t.IsAlive)t.Join(500);
        }
    }
}
