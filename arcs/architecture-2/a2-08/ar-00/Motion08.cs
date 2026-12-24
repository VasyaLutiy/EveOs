#if !LAB_OFFLINE || !MOTION08
#error MOTION-08 is an offline experiment only
#endif
using System;
using System.Collections.Generic;
using System.Linq;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace EveOS.Lab {
    // Same world, filtering, gesture, confirmation, Stop and authority as MOTION-07.
    sealed partial class Motion07 {
        bool detail,waitingBrake;
        Frame lastSeen;
        int sensorRead=-1,receivedFrames,passiveFrames,rev=1;
        int sentRevision,requestAt,due,answerNo;
        string reply,inject;
        int[] waits;
        readonly List<object> messages=new List<object>();

        static string Advice(Frame f) {
            if(f.h<=ShieldFloor)return "E";
            if(!f.bound || !f.hasD || !f.hasV)return "unknown";
            // Only one approach. E latches permanently; hold never initiates Q.
            return f.d+3*f.v<=20000?"E":"hold";
        }
        bool TrialReview(Frame f) {
            if(policy=="guard")return false;
            bool considerBrake=policy=="brake" || policy=="bounded";
            if((policy=="local" || considerBrake || (policy=="once" && f.t==0)) && Advice(f)=="E"){
                // Optional brake-first experiment. No access to actualLag or E outcome
                // when deciding whether a rejected E would leave a braking margin.
                if(considerBrake && stopGranted && f.bound && f.hasD && f.hasV &&
                   f.v<0 && Forecast(f,Age+Gesture,true)[4]<=Target &&
                   (policy=="brake" || Forecast(f,Age,false,true)[4]>Target)) {
                    exiting=waitingBrake=true;
                    Log("decide","at_risk_if_E_ignored");
                    stopAt=now+actualLag;
                    Log("Stop","brake_first");
                } else Exit(f.h<=ShieldFloor?"shield":"D3");
            }
            return true;
        }
        void Received(Frame f) {
            lastSeen=f;
            sensorRead=f.t;
            receivedFrames++;
            if(released)passiveFrames++;
            if(!released && !stopping && waitingBrake && f.mode=="Stop" && f.bound &&
               f.hasD && f.d<30000 && now+Gesture<expiry && Bound) {
                waitingBrake=false;
                Log("braked","Stop_mode_confirmed");
                selectAt=now;
                pendingAt=now+Gesture;
                Log("select","Blood_Collector");
            }
        }
        void Ask() {
            if(answerNo>=waits.Length || released || now>=cutoff || now>=expiry) {
                due=-1;
                return;
            }
            requestAt=now;
            sentRevision=rev;
            // Independent request capture. The delay already includes observation.
            reply=FrameDueForPilot()?Advice(Capture()):"unknown";
            if(answerNo==0 && inject!="none")reply=inject;
            due=now+waits[answerNo++];
        }
        bool FrameDueForPilot() {return fault!="freeze" || now<4000;}

        void Reply() {
            string result;
            // An answer is tactical advice, never a new lease. Even before expiry
            // an E needs a recent bound observation; no late Q may reopen approach.
            if(now>=cutoff)result="revoked";
            else if(released || now>=expiry)result="expired";
            else if(exiting || sentRevision!=rev)result="exit_latched";
            else if(reply=="unknown")result="unknown";
            else if(!Bound || previousAt<0 || now-previousAt>Fresh)result="no_fresh_target";
            else if(reply=="E"){
                Exit("pilot_E");
                result=stopping?"brake":"accepted_E";
            }
            else if(reply=="Q")result=now-requestAt>Fresh?"stale_Q":"already_approaching";
            else result="hold";
            messages.Add(new {requestAt,ms=now,reply,result,age=now-requestAt,
                frameAge=sensorRead<0?(int?)null:now-sensorRead,revision=sentRevision,
                latestD=lastSeen!=null && lastSeen.hasD?(int?)lastSeen.d:null});
            if(result=="accepted_E" || result=="brake")rev++;
            Ask();
        }

        // The monitor has no input authority. Keep observing beyond expiry; an
        // operator takeover or loss of focus ends observation too.
        void Monitor08() {
            if(!released || now>=cutoff)return;
            if(pending!=null && pending.t+Age==now){Received(pending);pending=null;}
            if(FrameDue())pending=Capture();
        }

        object Run08(Map spec) {
            detail=Equals(spec.Get("detail"),true);
            inject=spec.Str("inject","none");
            waits=spec.Items("waits",50).Cast<int>().ToArray();
            if(waits.Any(ms=>ms<1 || ms>60000) ||
               !new[]{"pilot","timer","local","once","guard","brake","bounded"}.Contains(policy) ||
               !new[]{"none","Q","E","unknown"}.Contains(inject))
                throw new ArgumentException("invalid_experiment");
            int retained=0,blind=-1,cross=-1,firstDanger=-1,afterExpiry=0;
            double atExpiry=0,minAtReply=0;
            for(now=0;;) {
                world.Advance(now);
                bool wasExiting=exiting;
                Tick();
                Monitor08();
                if(!wasExiting && exiting)rev++;
                if(now==0)Ask();
                if(now==due)Reply();

                if(world.Distance<minimum){minimum=world.Distance;closest=now;}
                if(cross<0 && world.Distance<10000)cross=now;
                if(firstDanger<0 && world.Distance<1000)firstDanger=now;
                if(now==expiry){windowMin=minimum;atExpiry=world.Distance;}
                if(now==31233){blind=receivedFrames;minAtReply=minimum;}
                if(now%100==0 && detail)trace.Add(new {ms=now,d=Math.Round(world.Distance,2),
                    v=Math.Round(world.Radial,2),mode=world.Mode,h=shield});
                if(now==End)break;

                // Split a 5 ms integration step on non-grid message and input times.
                int next=Math.Min(End,now+Step-now%Step);
                foreach(int at in new[]{due,pendingAt,applyAt,stopAt,cutoff,expiry,31233})
                    if(at>now && at<next)next=at;
                if(world.Distance<10000){
                    retained+=next-now;
                    if(now>=expiry)afterExpiry+=next-now;
                }
                now=next;
            }
            return new {minimum,closest,windowMin,atExpiry,minAtReply,firstDanger,cross,
                inside10=retained,afterExpiry,blind,receivedFrames,passiveFrames,events,messages,trace};
        }
    }

    static class Motion08 {
        public static void Main() {Motion07.Main08();}
    }
    sealed partial class Motion07 {
        internal static void Main08(){
            string line;
            while((line=Console.ReadLine())!=null){
                var spec=Json.Parse(line).AsMap();
                var sim=new Motion07(spec);
                Console.WriteLine(Json.Encode(sim.Run08(spec)));
            }
        }
    }
}
