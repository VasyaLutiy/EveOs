#if DIRECT_PILOT
using System;
using System.Diagnostics;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // One connection to the local Codex server that holds the pilot's window
    // (#133). It opens for a message and closes after it. It never subscribes to
    // a thread, so approvals and the operator's questions stay with the window.
    sealed class CodexSocket : IDisposable
    {
        internal sealed class Refused : Exception {internal Refused(string why):base(why){}}
        readonly ClientWebSocket socket=new ClientWebSocket();
        readonly byte[] buffer=new byte[65536];
        int sequence;

        internal CodexSocket(int port,string token,int waitMs){
            socket.Options.Proxy=null;
            socket.Options.SetRequestHeader("Authorization","Bearer "+token);
            Wait(c=>socket.ConnectAsync(new Uri("ws://127.0.0.1:"+port),c),waitMs);
            Call("initialize",new {clientInfo=new {name="eveos_wake",title="EveOS",version="1"},capabilities=new {experimentalApi=true}},waitMs);
            Send(new {method="initialized"},waitMs);
        }
        static void Wait(Func<CancellationToken,Task> work,int waitMs){
            using(var limit=new CancellationTokenSource(Math.Max(1,waitMs))){
                try{work(limit.Token).GetAwaiter().GetResult();}
                catch(OperationCanceledException){throw new TimeoutException("server_timeout");}
            }
        }
        void Send(object message,int waitMs){
            var data=new ArraySegment<byte>(new UTF8Encoding(false).GetBytes(Json.Encode(message)));
            Wait(c=>socket.SendAsync(data,WebSocketMessageType.Text,true,c),waitMs);
        }
        internal Map Call(string method,object args,int waitMs=3000){
            int id=++sequence;
            var clock=Stopwatch.StartNew();
            Send(new {id,method,@params=args},waitMs);
            while(true){
                var text=new MemoryStream();
                WebSocketReceiveResult part=null;
                do{
                    Wait(async c=>{part=await socket.ReceiveAsync(new ArraySegment<byte>(buffer),c);},waitMs-(int)clock.ElapsedMilliseconds);
                    if(part.MessageType==WebSocketMessageType.Close)throw new IOException("server_closed");
                    text.Write(buffer,0,part.Count);
                }while(!part.EndOfMessage);
                var m=Json.Parse(Encoding.UTF8.GetString(text.ToArray())).AsMap();
                // Notifications, and requests that the window answers.
                if(m.ContainsKey("method") || !Equals(m.Get("id"),id))continue;
                if(m.Get("error")!=null)throw new Refused(m["error"].AsMap().Get("message") as string??"refused");
                return m["result"].AsMap();
            }
        }
        public void Dispose(){socket.Dispose();}
    }

    // Puts one text into the pilot's own thread: into the turn that runs, or as a
    // new turn when none does.
    sealed class WakeLink
    {
        internal const string PortName="EVEOS_WAKE_PORT",TokenName="EVEOS_WAKE_TOKEN",Left="another_session";
        // A message that waited longer tells of a screen that is gone.
        internal int PatienceMs=15000;
        readonly int port;
        readonly string token;
        // Null without a server: the direct launch, or somebody else's client.
        internal static WakeLink FromEnvironment(){
            int port;
            string key=Environment.GetEnvironmentVariable(TokenName);
            // Nothing this process starts needs it.
            Environment.SetEnvironmentVariable(TokenName,null);
            return int.TryParse(Environment.GetEnvironmentVariable(PortName),out port) && port>0 && port<65536 && !String.IsNullOrEmpty(key)?
                new WakeLink(port,key):null;
        }
        internal WakeLink(int port,string token){this.port=port;this.token=token;}
        internal sealed class Outcome {internal bool Delivered;internal string How,Reason;internal int Attempts;}

        // id: the same for every attempt. The server keeps it with the message,
        // so after a lost answer the thread itself tells whether it got through.
        internal Outcome Deliver(string thread,string text,string id,CancellationToken stop){
            var clock=Stopwatch.StartNew();
            var o=new Outcome();
            bool doubt=false;
            while(true){
                o.Attempts++;
                bool asked=false;
                try{
                    using(var s=new CodexSocket(port,token,3000)){
                        if(LeftBehind(s,thread)){o.Reason=Left;return o;}
                        while(true){
                            string turn,status;
                            Latest(s,thread,doubt?id:null,out turn,out status);
                            if(status=="delivered"){o.Delivered=true;o.How=o.How??"found";return o;}
                            doubt=false;
                            var input=new[]{new {type="text",text}};
                            o.How=status=="inProgress"?"steer":"start";
                            try{
                                asked=true;
                                if(status=="inProgress")s.Call("turn/steer",new {threadId=thread,expectedTurnId=turn,clientUserMessageId=id,input});
                                else s.Call("turn/start",new {threadId=thread,clientUserMessageId=id,input});
                                o.Delivered=true;o.Reason=null;
                                return o;
                            }catch(CodexSocket.Refused e){
                                // The turn ended or changed in between, or takes no
                                // messages for a while. An answer means: not taken.
                                asked=false;
                                o.Reason=PilotRpc.Safe(e.Message);
                                if(clock.ElapsedMilliseconds>PatienceMs || stop.WaitHandle.WaitOne(o.Attempts<5?50:500))return o;
                                o.Attempts++;
                            }
                        }
                    }
                }catch(CodexSocket.Refused e){o.Reason=PilotRpc.Safe(e.Message);}
                catch(Exception e){
                    doubt|=asked;
                    var known=e as TimeoutException;
                    o.Reason=known!=null?known.Message:e is WebSocketException?"server_unreachable":e is IOException?"server_closed":e.GetType().Name;
                }
                if(clock.ElapsedMilliseconds>PatienceMs || stop.WaitHandle.WaitOne(500)){
                    if(doubt)o.Reason="uncertain_"+o.Reason;
                    return o;
                }
            }
        }
        // After /new the server keeps the old session with its own tools, and nobody
        // sees it any more. A message would wake a pilot behind the window. The one
        // in the window is the last that was begun or spoken to.
        static bool LeftBehind(CodexSocket s,string thread){
            long own=0,other=0;
            foreach(var id in (s.Call("thread/loaded/list",new {}).Get("data") as object[])??new object[0]){
                Map t;
                try{t=s.Call("thread/read",new {threadId=id})["thread"].AsMap();}
                catch(CodexSocket.Refused){continue;}
                // Helpers of the pilot and the threads that only make a title.
                if(!Equals(id,thread) && (!Equals(t.Get("threadSource"),"user") || t.Get("parentThreadId")!=null || Equals(t.Get("ephemeral"),true)))continue;
                long at=Convert.ToInt64(t.Get("recencyAt")??t.Get("createdAt")??0L);
                if(Equals(id,thread))own=at;else other=Math.Max(other,at);
            }
            return other>own;
        }
        // sent: also look for a message with this id among the last turns.
        static void Latest(CodexSocket s,string thread,string sent,out string turn,out string status){
            turn=null;status="none";
            var list=s.Call("thread/turns/list",new {threadId=thread,limit=sent==null?1:2,sortDirection="desc",itemsView=sent==null?"notLoaded":"full"});
            var data=list.Get("data") as object[];
            if(data==null || data.Length==0)return;
            if(sent!=null)foreach(var t in data)foreach(var i in (t.AsMap().Get("items") as object[])??new object[0])
                if(Equals(i.AsMap().Get("clientId"),sent)){status="delivered";return;}
            turn=data[0].AsMap().Str("id");status=data[0].AsMap().Str("status");
        }
    }
}
#endif
