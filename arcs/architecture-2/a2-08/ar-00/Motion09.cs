#if !LAB_OFFLINE
#error Offline laboratory only
#endif
using System;
using System.Collections.Generic;
using System.Linq;
using Point = System.Numerics.Complex;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace EveOS.Lab {
    sealed partial class Arena {
        internal void Init09(int speed0){
            ship=Point.Zero;
            velocity=speed0*new Point(-.95,-Math.Sqrt(1-.95*.95));
        }
        internal void Bind09(Arena reference,Point bearing,double range,double radial,double transverse){
            npc=reference.ship+bearing*range;
            npcVelocity=reference.velocity+bearing*new Point(radial,transverse);
        }
        internal void Pulse09(int t){
            if(boostEnd!=0)throw new InvalidOperationException("duplicate_pulse");
            boostStart=t+1510;
            boostEnd=boostStart+10060;
        }
    }

    static class Motion09 {
        // Interpolation belongs to the environment. The controller sees only delayed observations.
        sealed class Knot {
            internal int t,d,v,tr,reply;
            internal string key;
            internal bool pulse,missing;
            internal Knot(Map p){
                t=p.Num("t",0,180000);
                d=p.Num("d",1000,100000);
                v=p.Num("v",-5000,5000);
                tr=p.Num("tr",0,5000);
                reply=p.Num("reply",t,180000);
                key=p.Str("key");
                pulse=(bool)p["pulse"];
                missing=(bool)p["missing"];
            }
            internal void At(Knot next,int now,out double dNow,out double vNow,out double trNow){
                double dt=(next.t-t)/1000.0, x=(now-t)/(1000*dt);
                double a=3*(next.d-d)-dt*(2*v+next.v), b=2*(d-next.d)+dt*(v+next.v);
                dNow=d+x*(dt*v+x*(a+x*b));
                vNow=v+x*(2*a+3*x*b)/dt;
                trNow=tr+x*(next.tr-tr);
            }
        }
        const int Step=10;
        sealed class Controller {
            readonly CombatReflex.Order band=CombatReflex.Order.Parse(
                CombatReflex.Order.Astero("offline","Blood Collector","WE",120000,"band"),0);
            internal string mode="W";
            internal int switches,pulses;
            internal List<object> events=new List<object>();
            string pending,requested="W";
            int when,expires=10000;
            double sampledD,sampledV,d,v;
            internal void Tick(int t,Arena ship,string policy,Knot answer,int lag){
                if(pending!=null && t>=when){
                    ship.Command(pending);
                    mode=pending;
                    pending=null;
                }
                if(t%200==0){sampledD=ship.Distance; sampledV=ship.Radial;}
                if(t%200==100){d=sampledD; v=sampledV;}
                if(policy=="orbit")return;
                bool local=policy=="local", combined=policy=="combined";
                if(answer!=null){
                    expires=t+10000;
                    if(!local && answer.key!="hold")requested=answer.key;
                }
                if(t>=expires || t<100)return;
                int age=100+(t-100)%200;
                var decision=band.Decide((int)Math.Round(d),(int)Math.Round(v),age,mode);
                bool danger=v<0 && decision.ForecastM<band.Min;
                bool fresh=t%200==100;
                if(local && fresh)requested=decision.Key;
                bool protect=combined && danger && requested=="W";
                if(protect)requested="E";
                if(pending==null && requested!=mode && (!local || fresh)){
                    pending=requested;
                    when=t+100+((lag+Step-1)/Step)*Step;
                    switches++;
                    events.Add(new {t,when,key=requested,reason=protect?"guard":local?"local":"pilot",
                                    d=(int)d,v=(int)v});
                }
                if(answer!=null && answer.pulse && !local && policy!="dry"){
                    bool grant=!combined || (danger && mode=="E");
                    if(grant){ship.Pulse09(t);pulses++;}
                    events.Add(new {t,when=t+1510,key=grant?"MWD":"skip",reason="pilot",d=(int)d,v=(int)v});
                }
            }
        }
        static object Run(Map spec){
            var knots=spec.Items("packets",50).Select(o=>new Knot(o.AsMap())).ToArray();
            if(spec.Str("policy")=="trace"){
                var order=CombatReflex.Order.Parse(CombatReflex.Order.Astero("offline","Blood Collector","WE",120000,"band"),0);
                var rows=new List<object>();
                string mode="W",pilot="W";
                foreach(var k in knots){
                    var plan=k.missing?null:order.Decide(k.d,k.v,0,mode);
                    string before=mode;
                    if(plan!=null)mode=plan.Key;
                    if(k.key!="hold")pilot=k.key;
                    rows.Add(new {sequence=rows.Count+1,k.t,k.d,radial=k.missing?(int?)null:k.v,
                        k.key,pilot,forecast=plan==null?(int?)null:plan.ForecastM,
                        action=plan==null?"gap":mode==before?"hold":mode,mode});
                }
                return rows;
            }
            int sign=spec.Num("sign",-1,1),lag=spec.Num("lag",0,4000);
            string policy=spec.Str("policy");
            var fit=spec.Get("fit").AsMap();
            var reference=new Arena(fit);
            var ship=new Arena(fit);
            reference.Init09(spec.Num("initial",0,423));
            ship.Init09(spec.Num("initial",0,423));
            int end=Math.Min(120000,knots.Last().t), near=0,far=0,idx=0,reply=0;
            double min=double.MaxValue,max=0,angle=0;
            var control=new Controller();
            var series=new List<int[]>();
            for(int t=0;t<=end;t+=Step){
                if(idx+2<knots.Length && t>=knots[idx+1].t)idx++;
                double d,v,tr;
                knots[idx].At(knots[idx+1],t,out d,out v,out tr);
                var bearing=Point.FromPolarCoordinates(1,angle);
                reference.Bind09(reference,bearing,d,v,sign*tr);
                ship.Bind09(reference,bearing,d,v,sign*tr);
                var answer=reply<knots.Length && knots[reply].reply<=t ? knots[reply++] : null;
                control.Tick(t,ship,policy,answer,lag);
                double range=ship.Distance;
                if(policy=="orbit" && Math.Abs(range-d)>1e-5)throw new InvalidOperationException("anchor");
                if(t%200==0 || t==end)series.Add(new[]{t,(int)Math.Round(range)});
                min=Math.Min(min,range);
                max=Math.Max(max,range);
                if(t==end)break;
                if(range<20000)near+=Step;
                if(range>30000)far+=Step;
                angle+=sign*tr/d*Step/1000;
                reference.Advance(t+Step);
                ship.Advance(t+Step);
            }
            return new {policy,sign,lag,end,near,far,band=end-near-far,min=(int)Math.Round(min),
                        max=(int)Math.Round(max),control.switches,control.pulses,control.events,series};
        }
        static void Main(){
            string line;
            while((line=Console.ReadLine())!=null)Console.WriteLine(Json.Encode(Run(Json.Parse(line).AsMap())));
        }
    }
}
