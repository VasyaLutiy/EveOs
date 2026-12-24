#if !LAB_OFFLINE
#error Offline laboratory only
#endif
using System;
using System.Collections.Generic;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS.Lab {
    static class Motion18 {
        static void Main(){Motion16.Compare18();}
    }

    static partial class Motion16 {
        // The adapter below speaks Arena's W/E protocol. It cannot send game input.
        static RangeMode Mode18(string mode){
            switch(mode){
                case "W":return RangeMode.Orbit;
                case "E":return RangeMode.KeepAtRange;
                case "Stop":return RangeMode.Stopped;
                default:return RangeMode.Unknown;
            }
        }
        static string Action18(RangePolicy policy,Sensor sample){
            switch(policy.Decide(sample.d,Mode18(sample.mode))){
                case RangeIntent.Orbit:return "W";
                case RangeIntent.KeepAtRange:return "E";
                default:return null;
            }
        }
        static Map Model18(Map hull){
            hull.Only("id speedMps accelMs brakeMs");
            int speed=hull.Num("speedMps",1,10000);
            int accel=hull.Num("accelMs",100,60000);
            // Arena requires inertia data to model a stationary start. Boost is disabled.
            return new Map{{"speed",speed},{"tauMs",accel},{"width",3000},{"distance",1},{"npcV",0},
                {"radial",0},{"tangent",0},{"inertia",new Map{{"brakeMs",hull.Num("brakeMs",100,60000)},
                    {"fromMs",0},{"untilMs",0},{"boostTenths",Math.Max(100,speed*10)},{"boostMs",accel}}}};
        }
        static RangePolicy Policy18(Map range,Map tuning){
            range.Only("id minM maxM orbitM keepM");
            tuning.Only("id resumeOffsetM");
            return new RangePolicy(range.Num("minM",1,50000),range.Num("maxM",1,50000),
                tuning.Num("resumeOffsetM",1,50000),range.Num("orbitM",1,50000),range.Num("keepM",1,50000));
        }
        static object Trial18(Map s,Map model,RangePolicy policy){
            // Recorded tracks depend on their original ship. Only the reactive belt
            // supports swapping mobility without changing a reconstruction.
            s.Num("profile",1,2);
            var world=new World(s,model,policy.OrbitM,policy.KeepM,policy.MinM,policy.MaxM);
            int phase=s.Num("phase",0,999),sent=-10000,commands=0,changes=0;
            string pending=null;
            for(int at=phase;at+ReadMs<End;at+=500){
                var current=world.See(at);
                if(pending==current.mode)pending=null;
                if(at==phase || pending!=null || at+ReadMs-sent<1000)continue;
                string key=Action18(policy,current);
                if(key==null)continue;
                int check=at+RecheckMs;
                if(check+ReadMs>=End)break;
                var fresh=world.See(check);
                if(fresh.mode!=current.mode || Action18(policy,fresh)!=key)continue;
                sent=check+ReadMs;
                world.Queue(key,sent);
                pending=key;
                commands++;
                if(current.mode!="Stop")changes++;
            }
            world.Advance(End);
            return new {band=120-world.near-world.far,near=world.near,far=world.far,
                min=(int)Math.Round(world.min),commands,changes};
        }
        static void Test18(){
            var p=new RangePolicy(12000,22000,3000,21000,22000);
            if(p.Decide(null,RangeMode.Orbit)!=RangeIntent.Observe ||
               p.Decide(0,RangeMode.Orbit)!=RangeIntent.Observe ||
               p.Decide(13000,RangeMode.Unknown)!=RangeIntent.Observe ||
               p.Decide(11999,RangeMode.Orbit)!=RangeIntent.KeepAtRange ||
               p.Decide(11999,RangeMode.KeepAtRange)!=RangeIntent.Maintain ||
               p.Decide(12000,RangeMode.Orbit)!=RangeIntent.Maintain ||
               p.Decide(14999,RangeMode.KeepAtRange)!=RangeIntent.Maintain ||
               p.Decide(15000,RangeMode.KeepAtRange)!=RangeIntent.Orbit ||
               p.Decide(22001,RangeMode.Stopped)!=RangeIntent.Orbit)
                throw new Exception("range boundary");
            foreach(var invalid in new Action[]{
                ()=>new RangePolicy(10,10,1,10,10),()=>new RangePolicy(10,20,11,10,20),
                ()=>new RangePolicy(10,20,5,9,20),()=>new RangePolicy(10,20,5,15,14)}){
                try{invalid();}catch(ArgumentException){continue;}
                throw new Exception("invalid profile accepted");
            }
        }
        internal static void Compare18(){
            Test18();
            var config=Json.Parse(Console.ReadLine()).AsMap();
            config.Only("mobility ranges tuning");
            var profiles=(from h in config.Items("mobility",50).Select(x=>x.AsMap())
                          from r in config.Items("ranges",50).Select(x=>x.AsMap())
                          from t in config.Items("tuning",50).Select(x=>x.AsMap())
                          select new {model=Model18(h),policy=Policy18(r,t)}).ToArray();
            string line;
            while((line=Console.ReadLine())!=null){
                var spec=Json.Parse(line).AsMap();
                Console.WriteLine(Json.Encode(profiles.Select(p=>Trial18(spec,p.model,p.policy)).ToArray()));
            }
        }
    }
}
