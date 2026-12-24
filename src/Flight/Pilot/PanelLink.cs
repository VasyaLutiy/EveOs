using System;
namespace EveOS
{
    // Host-side control only. Never pass credentials, arbitrary assistant replies or images.
    sealed class PanelLink
    {
        readonly object gate=new object();
        Action cancel;
        Func<string,bool> submit;
        internal int HintCount;
        internal string EventRun {get;set;}
        internal string FailureCode {get;set;}
        internal Action Started {get;set;}
        internal Action ReportHint {get;set;}
        internal Action<string,object,string,long> Sensor {get;set;}
        internal void ConfirmHint()
        {
            System.Threading.Interlocked.Increment(ref HintCount);
            HintAccepted=true;
            if(ReportHint!=null)ReportHint();
        }
        internal volatile bool Stopping,Done,HintAccepted,Locked,Attached;
        internal volatile string Fact="Подключаю Малую.";
        internal long Seen;
        internal readonly PilotReports Reports=new PilotReports();
        internal volatile object Usage;
        internal volatile string Outcome;
        internal int ToolCalls,Images;
        internal void CountUsage(object value)
        {
            var usage=value as System.Collections.Generic.Dictionary<string,object>;
            if(usage==null)return;
            var total=usage.Get("total") as System.Collections.Generic.Dictionary<string,object>;
            if(total==null)return;
            var counts=new System.Collections.Generic.Dictionary<string,object>();
            foreach(string name in new[]{"inputTokens","cachedInputTokens","outputTokens","reasoningOutputTokens","totalTokens"}){
                object n=total.Get(name);
                if(n is int || n is long)counts[name]=n;
            }
            if(counts.Count!=0)Usage=counts;
        }
        internal void Observation(int frame)
        {
            long ticks=DateTime.UtcNow.Ticks;
            Reports.Image(frame,ticks);
            System.Threading.Interlocked.Exchange(ref Seen,ticks);
        }
        internal RoutePanel Route { get; set; }
        internal FlightPermit Live { get; set; }
        internal string MissionOrder { get; set; }
        internal string[] Skills { get; set; }
        internal Func<string,string> ResolveSkill { get; set; }
#if CAPTURE_ONLY
        internal Action<string,System.Collections.Generic.Dictionary<string,object>> SimulateRequest {get;set;}
#endif
        internal string ThreadId { get; set; }
        internal void Attach(Action stop,Func<string,bool> hint)
        {
            lock(gate) {
                cancel=stop; submit=hint; Attached=true;
                if(Stopping) stop();
                else if(Started!=null)Started();
            }
        }
        internal void Stop()
        {
            lock(gate) {
                Stopping=true;
                if(cancel!=null) cancel();
            }
        }
        internal bool Hint(string text)
        {
            lock(gate) {
                if(Stopping || submit==null || text.Length>320 || String.IsNullOrWhiteSpace(text)) return false;
                return submit("/hint "+text);
            }
        }
        internal void Observe(string tool,int frame)
        {
            if(tool=="eveos_click") { Fact="Клик отправлен. Результат ещё не подтверждён."; return; }
            Fact=tool=="eveos_get_window"?"Виртуальная панель активна.":"Получен кадр "+frame+".";
            System.Threading.Interlocked.Exchange(ref Seen,DateTime.UtcNow.Ticks);
        }
        internal void Detach(bool locked)
        {
            lock(gate) { cancel=null;submit=null;Locked=locked;Attached=false; }
        }
    }
}
