using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // Private return addresses on the event pipe. Never persist messages in the telemetry journal.
    sealed class OperatorInbox
    {
        internal sealed class Ticket
        {
            internal readonly string Id;
            internal readonly OperatorInbox Owner;
            internal readonly Queue<object> History=new Queue<object>();
            internal int Seq;
            internal bool Closed;
            internal Ticket(OperatorInbox owner,string id){Owner=owner;Id=id;}
            internal void Complete(string kind,string text=null){Owner.Write(this,kind,text,true);}
            internal void Notice(string kind,string text){Owner.Write(this,kind,text,false);}
        }
        readonly object gate=new object();
        readonly Dictionary<string,Ticket> records=new Dictionary<string,Ticket>(StringComparer.Ordinal);
        readonly Queue<string> completed=new Queue<string>();
        readonly HashSet<string> seen=new HashSet<string>(StringComparer.Ordinal);
        bool stopped;

        internal Ticket Accept(string id,out string error)
        {
            lock(gate){
                error=stopped?"offline":seen.Contains(id)?"duplicate_message":seen.Count>=4096?"session_limit":null;
                if(error!=null)return null;
                var t=new Ticket(this,id);
                seen.Add(id);
                records.Add(id,t);
                return t;
            }
        }
        void Write(Ticket ticket,string kind,string text,bool done)
        {
            lock(gate){
                if(stopped || ticket.Closed)return;
                if(ticket.History.Count==8)ticket.History.Dequeue();
                ticket.History.Enqueue(new {seq=++ticket.Seq,kind,text,terminal=done});
                if(done){
                    ticket.Closed=true;
                    completed.Enqueue(ticket.Id);
                    if(completed.Count>32)records.Remove(completed.Dequeue());
                }
                Monitor.PulseAll(gate);
            }
        }
        internal object Wait(Map args,Func<bool> disconnected)
        {
            args.Only("action id after timeoutMs");
            string id=args.Str("id");
            int after=args.Num("after",0,int.MaxValue,0);
            int timeout=args.Num("timeoutMs",0,900000,900000);
            var clock=Stopwatch.StartNew();
            lock(gate){
                Ticket t;
                if(!records.TryGetValue(id,out t))return new {ok=false,error=seen.Contains(id)?"message_expired":"unknown_message"};
                if(after>t.Seq)return new {ok=false,error="future_cursor"};
                while(t.Seq==after && !t.Closed && !stopped && !disconnected()){
                    long left=timeout-clock.ElapsedMilliseconds;
                    if(left<=0)break;
                    Monitor.Wait(gate,(int)Math.Min(250,left));
                }
                if(stopped || disconnected())return new {ok=false,error="cancelled"};
                int first=t.Seq-t.History.Count;
                return new {ok=true,id,after=t.Seq,terminal=t.Closed,gap=after<first,
                    timedOut=after==t.Seq && !t.Closed,messages=t.History.Skip(Math.Max(0,after-first)).ToArray()};
            }
        }
        internal void Stop(){lock(gate){stopped=true;Monitor.PulseAll(gate);}}
    }
}
