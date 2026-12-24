#if !LAB_OFFLINE
#error Offline laboratory only
#endif
using System;
using System.Collections.Generic;
using System.Linq;
using Point = System.Numerics.Complex;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace EveOS.Lab {
    // Inertial 2D coordinates, metres and seconds. The NPC coasts at constant velocity.
    sealed partial class Arena {
        Point ship, velocity, npc, npcVelocity;
        readonly double cruise, acceleration, braking, boostSpeed, boostTau, width;
        int boostStart, boostEnd;
        readonly bool calibrated, radialKeep;
        bool Boosting { get { return time>=boostStart && time<boostEnd; } }
        double speed { get { return Boosting?boostSpeed:cruise; } }
        double tau { get { return Boosting?boostTau:mode=="Stop"?braking:acceleration; } }
        readonly int step, orbit;
        int time;
        string mode;
        internal double Distance {get{return (ship-npc).Magnitude;}}
        Point Outward {
            get {var r=ship-npc;return r.Magnitude<1e-8?Point.One:r/r.Magnitude;}
        }
        internal double Radial {
            get {return ((velocity-npcVelocity)*Point.Conjugate(Outward)).Real;}
        }
        internal Arena(Map config) {
            cruise=config.Num("speed",1,10000);
            acceleration=config.Num("tauMs",100,60000)/1000.0;
            calibrated=config.Get("inertia")!=null;
            if(calibrated){
                var fit=config.Get("inertia").AsMap();
                braking=fit.Num("brakeMs",100,60000)/1000.0;
                boostSpeed=fit.Num("boostTenths",100,100000)/10.0;
                boostTau=fit.Num("boostMs",100,60000)/1000.0;
                boostStart=fit.Num("fromMs",0,120000);
                boostEnd=fit.Num("untilMs",boostStart,120000);
                if(boostSpeed<cruise)throw new ArgumentException("boost_speed");
            }
            width=config.Num("width",1,50000);
            step=config.Num("step",1,100,20);
            orbit=config.Num("orbit",1,50000,15000);
            radialKeep=config.Num("radialKeep",0,1,0)==1;
            ship=new Point(config.Num("distance",1,500000),0);
            npcVelocity=new Point(config.Num("npcV",-5000,5000),0);
            velocity=npcVelocity+new Point(config.Num("radial",-10000,10000),config.Num("tangent",-5000,5000));
            // A ship can already be coasting above cruise speed on the first frame.
            if(velocity.Magnitude>(calibrated?boostSpeed:speed))throw new ArgumentException("initial_speed");
            Command(config.Str("mode"));
        }
        internal void Command(string key) {
            if(key!="Q" && key!="W" && key!="E" && !(calibrated && key=="Stop"))
                throw new ArgumentException("unknown_maneuver");
            mode=key;
        }
        Point Desired(int keepMetres=30000){
            if(mode=="Stop")return Point.Zero;
            var dir=Outward;
            if(mode=="Q")return -speed*dir;
            if(mode=="E"){
                // Alternative hypothesis for a fast moving target. Cap the final
                // radial request, without attempting to match transverse motion.
                if(radialKeep){
                    double along=(npcVelocity*Point.Conjugate(dir)).Real+(keepMetres-Distance)/tau;
                    return dir*Math.Max(-speed,Math.Min(speed,along));
                }
                double closing=Math.Max(-speed,Math.Min(speed,(keepMetres-Distance)/tau));
                var desired=npcVelocity+closing*dir;
                return desired.Magnitude>speed?desired*(speed/desired.Magnitude):desired;
            }
            // Blend a tangent with a radial correction towards the orbit.
            double radial=Math.Max(-.95,Math.Min(.95,(orbit-Distance)/width));
            return speed*dir*new Point(radial,Math.Sqrt(1-radial*radial));
        }
        internal void Advance(int until){
            if(until<time)throw new ArgumentException("clock_regression");
            while(time<until){
                int dt=Math.Min(step,until-time);
                // Split even when the thrust transition lies between two observation times.
                if(time<boostStart)dt=Math.Min(dt,boostStart-time);
                else if(time<boostEnd)dt=Math.Min(dt,boostEnd-time);
                double bound=Math.Max(speed,velocity.Magnitude);
                double seconds=dt/1000.0;
                var target=Desired();
                // Exact integration while target velocity is held within this substep.
                double fraction=1-Math.Exp(-seconds/tau);
                ship+=target*seconds+(velocity-target)*(tau*fraction);
                velocity+=(target-velocity)*fraction;
                npc+=npcVelocity*seconds;
                time+=dt;
                if(velocity.Magnitude>bound+1e-6 || double.IsNaN(Distance))
                    throw new InvalidOperationException("integration_failed");
            }
        }
        internal object Snapshot(){
            return new {ms=time,mode,x=Math.Round(ship.Real,2),y=Math.Round(ship.Imaginary,2),
                npcX=Math.Round(npc.Real,2),npcY=Math.Round(npc.Imaginary,2),
                distance=Math.Round(Distance,2),radial=Math.Round(Radial,2),speed=Math.Round(velocity.Magnitude,2)};
        }

#if !MOTION07
        // No window, input APIs, device authority, network or real-time timers.
        static object Run(Map spec){
            var arena=new Arena(spec);
            var samples=new HashSet<int>();
            var events=new SortedSet<int>();
            foreach(var ms in spec.Items("times",4000).Cast<int>()){
                if(ms<0 || ms>120000)throw new ArgumentException("sample_time");
                events.Add(ms);samples.Add(ms);
            }
            int last=events.Max;
            var actions=new Dictionary<int,string>();
            var commands=spec.Get("commands") as object[];
            if(commands==null || commands.Length>500)throw new ArgumentException("invalid_commands");
            foreach(var obj in commands){
                var cmd=obj.AsMap();
                int at=cmd.Num("ms",0,last);
                actions.Add(at,cmd.Str("key"));events.Add(at);
            }
            var trace=new List<object>();
            var decisions=new List<object>();
            bool local=Equals(spec.Get("reflex"),true);
            CombatReflex controller=null;
            const int period=250, age=100, inputDelay=100;
            if(local){
                if(actions.Count!=0)throw new ArgumentException("mixed_command_sources");
                controller=new CombatReflex();
                var order=CombatReflex.Order.Astero("lab","BloodHerald","QWE",last+1000,"orbit");
                var start=Json.Parse(Json.Encode(controller.Handle(order))).AsMap();
                if(start.Str("reason")!="start")throw new Exception("controller_start");
                for(int ms=0;ms<=last;ms+=period){
                    events.Add(ms);
                    if(ms+age<=last)events.Add(ms+age);
                    if(ms+age+inputDelay<=last)events.Add(ms+age+inputDelay);
                }
            }
            Map frame=null;
            foreach(int at in events){
                arena.Advance(at);
                string key;
                if(actions.TryGetValue(at,out key))arena.Command(key);
                if(local && at%period==0){
                    // Synthetic sensors expose only the current observation.
                    frame=new Map{{"op","frame"},{"ms",at+age},{"captured",at},{"run","lab"},
                        {"ship","317"},{"revision",1},{"selection",1},{"target","BloodHerald"},
                        {"validation","shadow_match"},{"focusSafe",true},{"mouseBusy",false},{"authority",true},
                        {"distance",(int)Math.Round(arena.Distance)},{"radial",(int)Math.Round(arena.Radial)},
                        {"mode",arena.mode},{"modeTarget","BloodHerald"},{"modeRange",arena.mode=="W"?15000:30000}};
                }
                if(local && at%period==age){
                    var result=Json.Parse(Json.Encode(controller.Handle(frame))).AsMap();
                    string reason=result.Str("reason");
                    if(result.Str("state")=="paused")throw new Exception("controller_pause: "+reason);
                    string proposed=result.Get("key") as string;
                    int? apply=null;
                    if(reason=="would_switch" && proposed!=null && at+inputDelay<=last){
                        apply=at+inputDelay;
                        actions.Add(apply.Value,proposed);
                    }
                    decisions.Add(new {captured=at-age,decided=at,reason,proposed,apply,
                        distance=frame["distance"],radial=frame["radial"],forecast=result.Get("forecastM")});
                }
                if(samples.Contains(at))trace.Add(arena.Snapshot());
            }
            return new {trace,decisions};
        }
        static int Main(){
            try{
                string line;
                while((line=Console.ReadLine())!=null)
                    Console.WriteLine(Json.Encode(Run(Json.Parse(line).AsMap())));
                return 0;
            }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
#endif
    }
}
