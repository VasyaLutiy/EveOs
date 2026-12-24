#if !LAB_OFFLINE
#error Offline laboratory only
#endif
using System;
using System.Collections.Generic;
using Point = System.Numerics.Complex;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace EveOS.Lab {
    // The predictor gets a NEW scene built from sensor readings only.
    sealed partial class Arena {
        internal string Mode { get { return mode; } }
        internal double Speed { get { return velocity.Magnitude; } }
        internal void Pulse(int at, int length) {
            if(at<time || boostEnd>0)throw new InvalidOperationException("second_pulse");
            boostStart=at;
            boostEnd=at+length;
        }
        internal static Arena Estimate(Map fit,int range,int radial,int until) {
            var a=new Arena(fit);
            a.ship=new Point(Math.Max(1,range),0);
            a.velocity=new Point(radial,0);
            a.boostEnd=until;
            return a;
        }
    }

    sealed partial class Motion07 {
        const int Step=5, Period=200, Age=100, Gesture=100, Fresh=500;
        readonly int End;
        const int Cycle=10060, ShieldFloor=65, Target=2000, Fast=1000;
        readonly Map fit;
        readonly int lag,actualLag;
        readonly string fault,policy,pulse;
        readonly bool stopGranted;
        readonly Arena world;
        readonly Dictionary<int,bool> mask=new Dictionary<int,bool>();
        readonly List<object> events=new List<object>();
        readonly List<object> samples=new List<object>();
        readonly List<object> trace=new List<object>();
        readonly int cutoff,maskEnd;
        readonly int expiry;
        int now,selectAt=-1,applyAt=-1,sentAt=-1,boostAt=-1,boostUntil;
        int lastGood=-1,previousAt=-1,previousD,shield=100;
        int pendingAt=-1,stopAt=-1;
        bool exiting,stopping,confirmed,released,seenOpening;
        string pendingMode;
        Frame pending;
        double minimum=double.MaxValue,peak,windowMin,windowPeak;
        int closest,near,outer=-1;

        sealed class Frame {
            internal int t,d,v,h,range;
            internal bool bound,hasD,hasV;
            internal string mode,source;
        }
        Motion07(Map spec) {
            fit=spec.Get("fit").AsMap();
            lag=spec.Num("lag",0,5000);
            actualLag=spec.Num("actualLag",0,5000,lag);
            policy=spec.Str("policy");
            pulse=spec.Str("pulse");
            fault=spec.Str("fault");
            world=new Arena(spec.Get("world").AsMap());
            End=spec.Num("durationSec",1,120)*1000;
            cutoff=spec.Num("cutoff",0,End,End);
            stopGranted=Equals(spec.Get("stopGranted"),true);
            expiry=spec.Num("autonomyWindowMs",1,End);
            if(pulse=="inherited") {
                boostAt=0;
                boostUntil=spec.Num("remaining",1,Cycle);
                world.Pulse(0,boostUntil);
            }
            if(fault=="mask"){
                foreach(var item in spec.Items("mask",120)){
                    var m=item.AsMap();
                    mask.Add(m.Num("t",0,End),Equals(m.Get("d"),true));
                }
                maskEnd=spec.Num("resume",1,End);
            }
        }

        // Audit data from the simulated world never goes back into the decision.
        void Log(string action,string reason) {
            events.Add(new {ms=now,action,reason,actual_m=Math.Round(world.Distance,2),
                radial=Math.Round(world.Radial,2),speed=Math.Round(world.Speed,2),shield,mode=world.Mode});
        }
        bool Bound { get {
            return !(fault=="lost" && now>=4000 || fault=="swap" && selectAt>=0 && now>=selectAt+50);
        }}
        bool FrameDue() {
            if(fault=="freeze" && now>=4000)return false;
            if(fault=="mask" && now>=4000 && now<maskEnd)return mask.ContainsKey(now);
            return now%Period==0;
        }
        Frame Capture() {
            bool replay=mask.ContainsKey(now);
            bool d=Bound && !(fault=="one" && now==5600 || fault=="gap" && now>=4000 && now<6000)
                && (!replay || mask[now]);
            bool v=d && !replay && !(fault=="radial" && now>=4000 && now<9000);
            return new Frame {t=now,d=d?(int)Math.Round(world.Distance):0,
                range=world.Mode=="E"?(fault=="wrong_range"?15000:30000):0,
                v=v?(int)Math.Round(world.Radial):0,h=shield,mode=world.Mode,bound=Bound,
                hasD=d,hasV=v,source=!d?"missing":v?"both":"selected"};
        }

        // Horizon is relative to capture. Only the E branch schedules a switch.
        // Include the rest of the boost and follow braking through the minimum.
        int[] Forecast(Frame f,int sendAfter,bool fallback=false,bool brakeNow=false) {
            int residual=Math.Max(0,boostUntil-f.t);
            var a=Arena.Estimate(fit,f.d,f.v,boostAt>f.t?0:residual);
            if(boostAt>f.t)a.Pulse(boostAt-f.t,Cycle);
            int change=sendAfter<0?int.MaxValue:sendAfter+lag;
            if(fallback)change+=lag+3*Period+Age+Step;
            if(!fallback && !brakeNow && pulse=="out" && boostAt<0 && sendAfter>=0 && fault!="unknown")
                a.Pulse((change+Period-1)/Period*Period+Age+1510,Cycle);
            int[] result={0,0,0,f.d,f.d};
            int end=sendAfter<0?5000:10000;
            for(int dt=Step;dt<=end;dt+=Step) {
                a.Advance(dt);
                if(dt==change)a.Command(fallback || brakeNow?"Stop":"E");
                int d=(int)Math.Round(a.Distance);
                if(dt==1000)result[0]=d;
                if(dt==3000)result[1]=d;
                if(dt==5000)result[2]=d;
                if(dt<=3000)result[3]=Math.Min(result[3],d);
                result[4]=Math.Min(result[4],d);
            }
            return result;
        }
        void Boost() {
            if(boostAt>=0 || fault=="unknown" || !Bound || released)return;
            boostAt=now+1510;
            boostUntil=boostAt+Cycle;
            world.Pulse(boostAt,Cycle);
            Log("MWD","one_cycle");
        }
        void Abort(string reason) {
            if(stopping || released)return;
            exiting=stopping=true;
            pendingAt=-1;
            Log("abort",reason);
            if(stopAt>=0)return; // A previously issued Stop must not be repeated.
            if(!stopGranted){Log("unknown","no_stop_authority");return;}
            stopAt=now+actualLag;
            Log("Stop","independent_brake");
        }
        void Exit(string reason) {
            if(exiting)return;
            if(previousAt<0 || now-previousAt>Fresh || previousD>=30000){
                Abort("no_safe_E");
                return;
            }
            exiting=true;
            Log("decide",reason);
            if(!Bound){Abort("target_lost");return;}
            selectAt=now;
            pendingAt=now+Gesture;
            Log("select","Blood_Collector");
        }
        void Observe(Frame f) {
#if MOTION08
            Received(f);
#endif
            int[] q=null,e=null,later=null,brake=null;
            string why="observe";
            if(!f.bound && !confirmed)Abort("target_lost");
            if(f.hasD && f.bound){
                if(!f.hasV && previousAt>=0 && f.t-previousAt<=Fresh && f.d<10000 && previousD<10000) {
                    f.v=(int)Math.Round((f.d-previousD)*1000.0/(f.t-previousAt));
                    f.hasV=true;
                    f.source="history";
                }
                previousAt=f.t;
                previousD=f.d;
                if(f.hasV)lastGood=f.t;
            }
            bool normalReview=!exiting;
#if MOTION08
            if(normalReview && TrialReview(f))normalReview=false;
#endif
            if(normalReview){
                if(f.hasD && f.hasV){
                    q=Forecast(f,-1);
                    e=Forecast(f,Age+Gesture);
                    later=Forecast(f,Age+Gesture+Period);
                    if(policy=="reserve")brake=Forecast(f,Age+Gesture+Period,true);
                    why=f.v < -Fast?"fast_review":"review";
                } else why="no_estimate";
                if(f.h<=ShieldFloor)Exit("shield");
                else if(q!=null) {
                    // 'band' is an explicitly separate research policy.
                    if(brake!=null && brake[4]<=1000)Exit("brake_reserve");
                    else if(policy!="band" && q[3]<=Target)Exit("cross_3s");
                    else if(later[4]<=(policy=="band"?1500:Target))Exit("last_turn");
                    else if(pulse=="in" && boostAt<0 && f.d>10000)Boost();
                }
            }
            if(exiting && !stopping && sentAt>=0 && !confirmed && f.bound && f.t>=sentAt){
                // Synthetic HUD reports the preset belonging to the bound target.
                if(f.mode=="E" && f.range==30000){
                    confirmed=true;
                    Log("confirm","E_30000_Collector");
                    if(pulse=="out" && f.hasD && f.d<30000)Boost();
                } else if(f.t-sentAt>=lag+2*Period)Abort("E_unconfirmed");
            }
            if(stopping && stopAt>=0 && f.t>=stopAt && f.mode=="Stop" && !confirmed){
                confirmed=true;
                Log("confirm","Stop");
            }
            if(exiting && !seenOpening && f.hasV && f.v>0){
                seenOpening=true;
                Log("opening","positive_radial");
            }
            samples.Add(new {capture=f.t,read=now,shield=f.h,mode=f.mode,range=f.range,source=f.source,
                d=f.hasD?(int?)f.d:null,v=f.hasV?(int?)f.v:null,why,q,e,later,brake});
        }

        void Tick() {
            // A dispatched effect can still take place after release. It is not a new input.
            if(now==applyAt)world.Command(pendingMode);
            if(now==stopAt)world.Command("Stop");
            if(released)return;
            if(now>=cutoff || now>=expiry){
                released=true;
                pendingAt=-1;
                Log("release",now>=cutoff?fault:"window_elapsed");
                return;
            }
            if(fault=="shield" && now==4015){
                shield=64;
                Log("threshold","66_to_64");
            }
            if(fault=="shield" && now==0)shield=66;
            if(pending!=null && pending.t+Age==now){Observe(pending);pending=null;}
            if(FrameDue())pending=Capture();
            if(!exiting && now-(lastGood<0?0:lastGood)>Fresh) {
                // A stale image cannot bind a target. Fresh selection with missing
                // numbers still permits the pre-authorized retreat.
                if(previousAt>=0 && now-previousAt<=Fresh && Bound)Exit("velocity_stale");
                else Abort("stale");
            }
            // Reserve time for E confirmation and an independent brake if E fails.
            // This is a known lease deadline, never an early reaction to takeover.
            if(!exiting && policy!="pilot" && expiry-now<=Gesture+2*lag+3*Age+4*Period){
                if(previousAt>=0 && now-previousAt<=Fresh && previousD<30000 && Bound)
                    Exit("window_guard");
                else Abort("window_guard");
            }
            if(now==pendingAt){
                pendingAt=-1;
                if(!Bound)Abort("target_changed");
                else if(now-previousAt>Fresh)Abort("stale_binding");
                else {
                    sentAt=now;
                    Log("E","bound_30000");
                    if(fault!="ignored"){applyAt=now+actualLag;pendingMode="E";}
                }
            }
            if(!stopping && !confirmed && sentAt>=0 && now-sentAt>lag+2*Period+Age+Period)
                Abort("hud_timeout");
        }
        object Run() {
            for(now=0;now<=End;now+=Step){
                world.Advance(now);
                Tick();
                if(world.Distance<minimum){minimum=world.Distance;closest=now;}
                peak=Math.Max(peak,world.Speed);
                if(now==expiry){windowMin=minimum;windowPeak=peak;}
                if(now<End && world.Distance<10000)near+=Step;
                if(sentAt>=0 && outer<0 && world.Distance>=29000 && world.Radial>0)outer=now;
                if(now%100==0)trace.Add(new {ms=now,d=Math.Round(world.Distance,2),
                    v=Math.Round(world.Radial,2),speed=Math.Round(world.Speed,2),shield,mode=world.Mode});
            }
            return new {events,samples,trace,minimum,closest,peak,near,outer,windowMin,windowPeak};
        }
        public static void Main() {
            string line;
            while((line=Console.ReadLine())!=null)
                Console.WriteLine(Json.Encode(new Motion07(Json.Parse(line).AsMap()).Run()));
        }
    }
}
