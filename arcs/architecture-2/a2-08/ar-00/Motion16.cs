#if !LAB_OFFLINE
#error Offline laboratory only
#endif
using System;
using System.Linq;
using System.Collections.Generic;
using Point=System.Numerics.Complex;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS.Lab {
    sealed partial class Arena {
        internal void Belt16(int d,int v) {
            ship=velocity=Point.Zero;
            npc=new Point(d,0);
            npcVelocity=new Point(v,0);
        }
        internal void CopyNpc16(Arena reference){
            npc=reference.npc;
            npcVelocity=reference.npcVelocity;
        }
        internal string Mode16 {get{return mode;}}
        static void Move16(ref Point position,ref Point current,Point request,double secondsTo63){
            double f=1-Math.Exp(-1/secondsTo63);
            position+=request+(current-request)*(secondsTo63*f);
            current+=(request-current)*f;
        }
        // One physics step. Freeze BOTH requests at the same initial state for the whole second.
        internal void Evolve16(int profile,int sign,int keepMetres=30000){
            Point desired=Desired(keepMetres);
            if(profile!=0){
                // Synthetic pursuit with periodic retreats. No future course of the player is known.
                double w=2*Math.PI/(profile==1?42:30), angle=w*time/1000;
                double goal=24500+8500*Math.Sin(angle);
                double limit=profile==1?1050:1950;
                double vr=(goal-Distance)/5+0.75*8500*w*Math.Cos(angle);
                var request=-Outward*new Point(Math.Max(-limit,Math.Min(vr,limit)),sign*400);
                Move16(ref npc,ref npcVelocity,request,2);
            }
            Move16(ref ship,ref velocity,desired,tau);
            time+=1000;
            if(velocity.Magnitude>cruise+1e-6 || double.IsNaN(Distance))throw new Exception("invalid physics");
        }
    }

    static partial class Motion16 {
        const int End=120000, ReadMs=170, RecheckMs=200;
        static int[] heard,reply;
        static int[][][] tracks;
        static Dictionary<int,string> anchorKeys;
        static Map fit;
        static int[][] Rows(Map m,string key){
            return m.Items(key,150).Select(a=>((object[])a).Cast<int>().ToArray()).ToArray();
        }
        static int NextTick(int when){return when/1000+1;}
        sealed class Sensor {
            internal int d,v,stamp,metres;
            internal string mode;
            internal bool Same(Sensor b){return b!=null && d==b.d && v==b.v && mode==b.mode;}
        }
        sealed class World {
            readonly Arena ship,anchor;
            readonly int sign,profile,network,keepMetres,source,minMetres,maxMetres;
            readonly int[][] track;
            readonly Sensor[] history=new Sensor[121];
            readonly string[] commands=new string[121];
            readonly int[] visible=new int[121];
            internal readonly int[] ranges=new int[121];
            internal int now,near,far,critical;
            bool untouched=true;
            internal double min=double.MaxValue;
            internal int uplink;
            double angle;
            internal World(Map s,Map policy)
                :this(s,fit,policy.Num("W",20,30)*1000,policy.Num("E",20,30)*1000,20000,30000){}
            internal World(Map s,Map model,int orbitM,int keepM,int lowM,int highM){
                minMetres=lowM;
                maxMetres=highM;
                sign=s.Num("sign",-1,1);
                profile=s.Num("profile",0,2);
                network=s.Num("network",0,2);
                uplink=new[]{60,140,260}[network];
                var spec=new Map(model){{"radialKeep",s.Num("keep",0,1)}};
                source=s.Num("source",0,3);
                spec["mode"]=profile==0 && source<2?"W":"Stop";
                keepMetres=keepM;
                var variant=new Map(spec);
                variant["orbit"]=orbitM;
                ship=new Arena(variant);
                untouched=source<2 && orbitM==30000;
                if(profile==0){
                    track=tracks[source];
                    anchor=new Arena(spec);
                    ship.Init09(source<2?364:0);
                    anchor.Init09(source<2?364:0);
                }else ship.Belt16(s.Num("distance",1,100000),s.Num("radial",-5000,5000));
                for(int i=1;i<=120;i++){
                    int display=network==0?60:network==1?180+(i*73%121)-60:400+(i*197%361)-180;
                    visible[i]=1000*i+display;
                    if(visible[i]<=visible[i-1])throw new Exception("time order");
                }
                Store();
            }
            void Store(){
                if(anchor!=null){
                    int[] r=track[now];
                    anchor.Bind09(anchor,Point.FromPolarCoordinates(1,angle),r[0],r[1],sign*r[2]);
                    ship.CopyNpc16(anchor);
                }
                double d=ship.Distance;
                if(anchor!=null && untouched && Math.Abs(d-track[now][0])>.01)
                    throw new Exception("orbit reconstruction");
                ranges[now]=(int)Math.Round(d);
                if(now<120){
                    if(d<minMetres)near++;
                    if(d>maxMetres)far++;
                    if(d<10000)critical++;
                    min=Math.Min(min,d);
                }
                int shown=d<10000?ranges[now]:(int)Math.Round(d/1000)*1000;
                history[now]=new Sensor{d=shown,metres=ranges[now],v=(int)Math.Round(ship.Radial),stamp=now,mode=ship.Mode16};
            }
            internal void Advance(int t){
                while(now<t/1000){
                    if(anchor!=null){
                        angle+=sign*track[now][2]/(double)track[now][0];
                        if(source>=2 && anchorKeys.ContainsKey(now))anchor.Command(anchorKeys[now]);
                        anchor.Evolve16(0,sign);
                    }
                    ship.Evolve16(profile,sign,keepMetres);
                    now++;
                    if(commands[now]!=null){ship.Command(commands[now]);untouched=false;}
                    Store();
                }
            }
            internal Sensor See(int t){
                Advance(t);
                int i=now;
                while(visible[i]>t)i--;
                return history[i];
            }
            internal int Queue(string key,int sent){
                int k=NextTick(sent+uplink);
                if(k<=now || k*1000<=sent+uplink || (k-1)*1000>sent+uplink)throw new Exception("causality");
                if(k<=120){
                    if(commands[k]!=null)throw new Exception("two commands on the same tick");
                    commands[k]=key;
                }
                return k;
            }
        }
        sealed class Run {
            readonly CombatReflex.Order band=CombatReflex.Order.Parse(
                CombatReflex.Order.Astero("lab","selected","WE",End,"band"),0);
            readonly World world;
            readonly string kind,fault;
            readonly int hz,phase;
            readonly bool trace,reverse;
            readonly List<object> events=new List<object>();
            int scans,plans,commands,extra,cancelled,applied,unique,previous=-1,lastSent=-10000;
            int waiting=-1,stop=-1,seen,skipped,blind,ageSum,leadSum;
            string pending;
            bool confirmed;
            Sensor last;
            internal Run(Map spec,Map policy,bool show){
                world=new World(spec,policy);
                reverse=policy.Str("kind")=="reverse";
                phase=spec.Num("phase",0,999);
                fault=spec.Str("fault");
                hz=policy.Num("hz",0,5);
                kind=policy.Str("kind");
                // The horizon sweep changes a private lab instance only.
                band.Horizon=policy.Num("h",0,5)*1000;
                trace=show;
            }
            bool Lost(int at){return fault!="ok" && at>=50000 && at<57000;}
            bool Gap(int at,Sensor x){
                if(!Lost(at)){waiting=-1;return false;}
                seen=0;last=null;blind++;
                if(fault=="radial" && (kind=="watch" || kind=="candidate") && confirmed && pending==null &&
                   (x.mode=="E" || x.mode=="W")){
                    waiting=-1;
                    return true;
                }
                if(waiting<0)waiting=at;
                if(at-waiting>=6000)stop=at;
                return true;
            }
            void Send(string key,int t,int at,Sensor x){
                if(t>=End)return;
                if((key!="W" && key!="E") || Lost(t) || t<at || pending!=null ||
                   t-lastSent<1000)throw new Exception("invalid send");
                int tick=world.Queue(key,t);
                lastSent=t;
                pending=key;
                confirmed=false;
                commands++;
                if(tick<120){
                    applied++;
                    leadSum+=1000*tick-at;
                }
                if(trace)events.Add(new {at,sent=t,tick,key,d=x.d,v=x.v});
            }
            static string Swap(string key){return key=="W"?"E":key=="E"?"W":key;}
            string Plan(Sensor x,int age){
                if(kind=="edge" || kind=="candidate"){
                    int p=CombatReflex.Project(x.d,x.v,band.Horizon+age);
                    if(x.v>0 && p>band.Max)return "E";
                    if(x.mode=="E" && p>=(band.Min+band.Max)/2)return "E";
                    return "W";
                }
                // Invert both the incoming and requested key so a hold stays a hold.
                string key=band.Decide(x.d,x.v,age,reverse?Swap(x.mode):x.mode).Key;
                return reverse?Swap(key):key;
            }
            internal object Test(string label){
                // Available inputs are visible observations only. Never pass the live world or
                // server phase to Decide. A scheduled W/E must be acknowledged before another.
                int consumed=-1;
                for(int i=0;stop<0;i++){
                    bool pilot=kind=="pilot";
                    if(pilot && i>=heard.Length)break;
                    int at=phase+(pilot?heard[i]:i*1000/hz);
                    int age=pilot?reply[i]-heard[i]:ReadMs;
                    if(at+age>=End)break;
                    if(at<=consumed)continue;
                    Sensor x=world.See(at);
                    scans++;
                    if(x.stamp!=previous){unique++;previous=x.stamp;}
                    if(pending==x.mode){pending=null;confirmed=true;}
                    if(Gap(at,x))continue;
                    if(kind=="W" || kind=="E"){
                        if(x.mode!=kind)Send(kind,at+ReadMs+RecheckMs,at,x);
                        break;
                    }
                    if(++seen<2 && !pilot)continue;
                    if(pending!=null || at+age-lastSent<1000)continue;
                    if((kind=="changes" || kind=="candidate") && x.Same(last)){skipped++;continue;}
                    plans++;ageSum+=at+age-x.stamp*1000;
                    last=x;
                    string key=Plan(x,age);
                    if(key==x.mode)continue;
                    int submit=at+age+RecheckMs;
                    int check=pilot?at+age:submit-ReadMs;
                    if(submit>=End)break;
                    var fresh=world.See(check);
                    consumed=check;
                    extra++;
                    if(Gap(check,fresh) || Lost(submit) || fresh.mode!=x.mode ||
                       (!pilot && Plan(fresh,ReadMs)!=key)){
                        last=null;cancelled++;continue;
                    }
                    Send(key,submit,at,x);
                }
                world.Advance(End);
                if(world.near+world.far>120 || (stop>=0 && lastSent>=stop) ||
                   (fault=="conflict" && stop<0) || (fault=="ok" && stop>=0))throw new Exception("trial guard");
                return new {label,band=120-world.near-world.far,near=world.near,far=world.far,
                     critical=world.critical,min=(int)Math.Round(world.min),scans,extra,plans,unique,
                     commands,applied,skipped,cancelled,ageSum,leadSum,blind,stop,
                     curve=trace?world.ranges:null,events=trace?events:null};
            }
        }
        static void Configure(Map setup){
            if(NextTick(999)!=1 || NextTick(1000)!=2 || NextTick(1001)!=2)throw new Exception("boundary");
            fit=setup.Get("fit").AsMap();
            tracks=new[]{Rows(setup,"selected"),Rows(setup,"overview"),Rows(setup,"slow"),Rows(setup,"fast")};
            anchorKeys=setup.Items("crossings",10).Select(r=>r.AsMap()).ToDictionary(
                r=>r.Num("tick",1,119),r=>r.Str("key"));
            var pilot=Rows(setup,"pilot");
            heard=pilot.Select(r=>r[0]).ToArray();
            reply=pilot.Select(r=>r[1]).ToArray();
        }
        static void Main(){
            var setup=Json.Parse(Console.ReadLine()).AsMap();
            Configure(setup);
            var policies=setup.Items("policies",50).Select(p=>p.AsMap()).ToArray();
            string line;
            while((line=Console.ReadLine())!=null){
                var s=Json.Parse(line).AsMap();
                var result=new List<object>();
                bool show=(bool)s["trace"];
                foreach(var p in policies){
                    if(s.Str("fault")=="ok" ? p.Str("kind")=="watch" : !(bool)p["stress"])continue;
                    result.Add(new Run(s,p,show).Test(p.Str("label")));
                }
                Console.WriteLine(Json.Encode(result));
            }
        }
    }
}
