#if !LAB_OFFLINE
#error Offline simulator only
#endif
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS.Lab {
    static partial class Checks {
        static Map[] Events(VirtualFlight f,string kind){
            return f.Log.Where(e=>Equals(e["kind"],kind)).ToArray();
        }
        static VirtualFlight BeforeW(string scenario="conflict"){
            var f=new VirtualFlight(scenario,8000);
            for(int t=0;t<15000;t+=200){
                f.Tick(t);
                if(f.Prepared=="W")return f;
            }
            throw new InvalidOperationException("no W selection");
        }
        static void Audit(VirtualFlight f){
            string held=null;
            bool closed=false;
            foreach(var e in f.Log){
                string kind=(string)e["kind"];
                if(kind=="input_closed"){Assert(!closed,"double close");closed=true;}
                if(kind=="input_down"){
                    Assert(!closed && held==null,"overlap or input after close");
                    held=e.Str("eventId")+":"+e.Str("value");
                }
                if(kind=="input_up"){
                    Assert(held==e.Str("eventId")+":"+e.Str("value"),"foreign release");
                    held=null;
                }
                if(kind=="virtual_select" || kind=="virtual_key" || kind=="virtual_recall")
                    Assert(!closed && held==null,"effect after revoke or during another gesture");
            }
            Assert(closed && held==null && f.Input.Device.Held==null && f.Prepared==null,"not drained");
            Assert(Events(f,"released").Length==1,"release count");
        }
        static void Offset(int offset){
            var f=BeforeW();
            int t=f.Last;
            f.RecallDue=t+offset;
            if(offset<200)f.Sensor(t+offset); // at equality the sensor must beat the navigation tick
            f.Tick(t+200);
            Assert(f.Input.Recall(t+201,f.Signal,t+200)=="duplicate","replayed recall");
            Assert(f.Input.Recall(t+201,"late-pilot",t+200)=="already_recalled","second recall");
            Assert(!f.Input.Feedback(t+201,"unrelated"),"foreign feedback");
            for(int ms=t+400;ms<=t+4000;ms+=200)f.Tick(ms);
            var sel=Events(f,"virtual_select").Where(e=>e.Str("value")=="W").ToArray();
            var key=Events(f,"virtual_key").Single(e=>e.Str("value")=="W");
            var cancelled=Events(f,"click_cancelled").Single();
            var sent=Events(f,"virtual_recall").Single();
            var ack=Events(f,"recall_confirmed").Single();
            Assert((int)sent["ms"]==t+offset && sent.Str("eventId")==f.Signal &&
                (int)cancelled["seq"]<(int)sent["seq"] && (int)sent["seq"]<(int)ack["seq"],"priority");
            Assert(sel.Length==2 && sel[0].Str("eventId")==cancelled.Str("eventId") &&
                sel[1].Str("eventId")!=sel[0].Str("eventId") && sel[1].Str("eventId")==key.Str("eventId") &&
                (int)ack["frame"]<(int)sel[1]["frame"] && (int)sel[1]["frame"]<(int)key["frame"] &&
                f.Mode=="W" && f.Commands==2 && f.Confirmed==2,"inherited selection");
            f.Stop(t+4001,"end_test");Audit(f);
        }
        static void Revoke(string reason,int stage){
            var f=BeforeW();
            int t=f.Last;
            if(stage>=1)f.Sensor(t+100);
            if(stage>=2){f.Tick(t+200);f.Tick(t+400);f.Tick(t+600);}
            if(stage>=3)f.Tick(t+800);
            int ms=new[]{50,101,601,801}[stage]+t;
            int commands=f.Commands;
            f.Input.Device.Close(ms,reason);
            f.Tick(f.Last+200);f.Tick(t+2000);
            Assert(f.Submit(new Map(),t+2001)=="closed" && f.Reason==reason &&
                f.Commands==commands && f.Input.Recall(t+2001,f.Signal,t+2000)=="closed","late effect");
            Assert(Events(f,"virtual_recall").Length==(stage==0?0:1),"recall after revoke");
            Assert(Events(f,"unconfirmed").Length==((stage==1 || stage==3)?1:0),"unknown outcome");
            Audit(f);
        }
        static void Held(string action,string reason){
            // Stall the producer after the down edge. Closing admission must not
            // wait for its next instruction or a response from the model.
            var trace=new List<string>();
            var device=new VirtualDevice((ms,kind,value,id)=>trace.Add(kind));
            using(var down=new ManualResetEventSlim())
            using(var resume=new ManualResetEventSlim()){
                var worker=Task.Run(()=>{
                    bool ok=device.Down(0,action,"owner");
                    down.Set();resume.Wait();
                    return ok && !device.Up(5,"owner") && !device.Down(6,action,"owner");
                });
                try{
                    Assert(down.Wait(3000),"worker stalled");
                    Assert(!device.Up(1,"foreign") && !device.Down(2,"Type","foreign"),"foreign gesture");
                    device.Close(3,reason);device.Close(4,"second");
                    Assert(device.Held==null && device.Closed==reason,"held at revoke");
                }finally{resume.Set();worker.Wait();}
                Assert(worker.Result && trace.SequenceEqual(new[]{"input_down","input_closed","input_up"}),"duplicate release");
            }
        }
        static void Conflicts(){
            var full=new VirtualFlight("conflict",0);
            for(int now=0;now<=VirtualFlight.Duration;now+=200){
                full.Tick(now);
                if(now==14000)
                    Assert(full.Submit(Reply(full,full.Read(0,now),"keep"),now)=="queued","scripted keep");
            }
            Audit(full);
            Assert((bool)Json.Parse(Json.Encode(full.Score())).AsMap()["correct"],"conflict score");
            Assert(full.Frame==600 && full.Input.RecallAt>=0,"full conflict run");
            for(int i=0;i<=200;i++)Offset(i);
            Console.WriteLine("PASS 11C: 201 recall offsets [0..200 ms], fresh selection, duplicate and foreign receipts");
            foreach(string reason in new[]{"operator_takeover","focus_lost"}){
                for(int i=0;i<4;i++)Revoke(reason,i);
                foreach(string action in new[]{"Type","W","recall"})Held(action,reason);
            }
            Console.WriteLine("PASS 11C: 8 boundary revocations, 6 interrupted holds, no input after closure");
            var f=BeforeW();
            int t=f.Last;
            f.SimulateRecallFeedback=false;
            f.Sensor(t+100);
            for(int ms=t+200;ms<t+3000;ms+=200)f.Tick(ms);
            Assert(f.Reason=="recall_unknown" && f.Commands==1 && Events(f,"virtual_recall").Length==1 &&
                Events(f,"unconfirmed").Single().Str("value")=="recall","blind retry");
            Audit(f);
            var v=BeforeW("confirmed");
            t=v.Last;
            var reply=Reply(v,v.Read(0,t),"keep");
            Assert(v.Submit(reply,t+1)=="queued","pilot change");
            Assert(v.Input.Recall(t+2,v.Signal,t)=="sent","local priority");
            for(int ms=t+200;ms<=t+2000;ms+=200)v.Tick(ms);
            Assert(v.Revision==2 && v.Commands==1 && v.Mode=="E" &&
                Events(v,"click_cancelled").Length==1 && Events(v,"recall_confirmed").Length==1,"revision conflict");
            v.Stop(t+2001,"end_test");Audit(v);
            var late=BeforeW("confirmed");
            t=late.Last;
            Assert(late.Submit(Reply(late,late.Read(0,t),"keep"),t+1)=="queued","queue before revoke");
            late.Input.Device.Close(t+2,"operator_takeover");late.Tick(t+200);
            Assert(late.Revision==1 && Events(late,"revision_cancelled").Length==1,"applied after revoke");
            Audit(late);
            var expired=BeforeW();
            t=expired.Last;
            Assert(!expired.Input.Commit(t+501,expired.Frame+1,1,"W") &&
                expired.Input.Recall(t+501,expired.Signal,t)=="stale_recall","expired input");
            expired.Stop(t+502,"end_test");Audit(expired);
            Console.WriteLine("PASS 11C: unknown recall, concurrent revision, queued decision revoked, expired intent");
        }
    }
}
