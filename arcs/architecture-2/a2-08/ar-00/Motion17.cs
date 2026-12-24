#if !LAB_OFFLINE
#error Offline laboratory only
#endif
using System;
using System.Collections.Generic;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS.Lab {
    static class Motion17 {
        static void Main(){Motion16.Compare17();}
    }

    static partial class Motion16 {
        // Regular display readings only. A pre-key frame participates in its own
        // check without changing the sampling grid of subsequent decisions.
        sealed class Trend17 {
            readonly int[] times=new int[11], distances=new int[11];
            int count;
            internal void Add(int t,int d){
                times[count%11]=t; distances[count%11]=d; count++;
            }
            internal int? Estimate(int t,int d,int window){
                long sumT=0,sumD=0,sumTT=0,sumTD=0;
                int n=1,span=0;
                for(int j=count-1;j>=Math.Max(0,count-11);j--){
                    int dt=times[j%11]-t;
                    if(dt==0)continue;
                    if(dt < -window)break;
                    int delta=distances[j%11]-d;
                    sumT+=dt;sumD+=delta;sumTT+=dt*dt;sumTD+=dt*delta;
                    n++;span=-dt;
                }
                if(span<1000)return null;
                return (int)Math.Round(1000.0*(n*sumTD-sumT*sumD)/(n*sumTT-sumT*sumT));
            }
        }

        sealed class Trial17 {
            readonly World world;
            readonly CombatReflex.Order band=CombatReflex.Order.Parse(
                CombatReflex.Order.Astero("lab","selected","WE",End,"band"),0);
            readonly int phase,window,shift;
            readonly string kind,signal;
            readonly bool precise,trace;
            readonly Trend17 trend=new Trend17();
            readonly List<object> events=new List<object>();
            int lastSent=-10000,stop=-1,waiting=-1,valid,commands,changes,gaps,usedTrend;
            string pending;
            internal Trial17(Map spec,Map policy){
                world=new World(spec,policy);
                phase=spec.Num("phase",0,999);
                kind=policy.Str("kind");
                signal=policy.Str("signal");
                shift=policy.Num("shift",0,230);
                window=policy.Num("window",3000,5000);
                precise=(bool)policy["precise"];
                trace=(bool)spec["trace"] && (bool)policy["show"];
            }
            bool Available(int t){
                switch(signal){
                    case "mask":return mask[(t/500+shift)%mask.Length]=='1';
                    case "shuffled":return shuffled[(t/500+shift)%shuffled.Length]=='1';
                    case "row1":return row1[t/500%120]=='1';
                    case "row2":return row2[t/500%120]=='1';
                    case "blackout":return t<50000 || t>=57000;
                    case "none":return false;
                    case "full":return true;
                    default:throw new Exception("signal");
                }
            }
            int Shown(Sensor x){return precise?x.metres:x.d;}
            string DistanceRule(int d,string mode){
                if(d<band.Min)return "E";
                if(d>=(kind=="wide"?band.Max:band.Min+band.Margin))return "W";
                return mode=="E"?"E":"W";
            }
            string Plan(int t,int d,string mode,int? radial,out int? estimate){
                estimate=null;
                if(kind=="distance" || kind=="wide")return DistanceRule(d,mode);
                if(kind=="W" || kind=="E")return kind;
                if(kind=="direction"){
                    if(radial<0 && d<band.Min)return "E";
                    if(radial>0 && d>=band.Min+band.Margin)return "W";
                    return mode=="E" || mode=="W"?mode:d<band.Min?"E":"W";
                }
                if(kind!="trend" && radial.HasValue)estimate=radial;
                else if(kind=="hybrid" || kind=="trend"){
                    estimate=trend.Estimate(t,d,window);
                    if(!estimate.HasValue)return DistanceRule(d,mode);
                }else return null;
                return band.Decide(d,estimate.Value,ReadMs,mode).Key;
            }
            internal object Test(string label){
                for(int at=phase;at+ReadMs<End;at+=500){
                    var x=world.See(at);
                    int d=Shown(x);
                    trend.Add(at,d);
                    if(pending==x.mode)pending=null;
                    bool available=Available(at);
                    if(!available)gaps++;
                    // Two valid reads at startup. Only legacy resets this gate
                    // on every missing speed and releases after six seconds.
                    if(kind=="legacy" && !available){
                        valid=0;
                        if(waiting<0)waiting=at;
                        if(at-waiting>=6000){stop=at;break;}
                        continue;
                    }
                    waiting=-1;
                    if(++valid<2 || pending!=null || at+ReadMs-lastSent<1000)continue;
                    int? v;
                    string key=Plan(at,d,x.mode,available?(int?)x.v:null,out v);
                    if(!available && v.HasValue && (kind=="hybrid" || kind=="trend"))usedTrend++;
                    if(key==null || key==x.mode)continue;
                    int check=at+RecheckMs,submit=check+ReadMs;
                    if(submit>=End)break;
                    var fresh=world.See(check);
                    int? v2;
                    if(fresh.mode!=x.mode ||
                       Plan(check,Shown(fresh),fresh.mode,Available(check)?(int?)fresh.v:null,out v2)!=key)continue;
                    if((key!="W" && key!="E") || submit-lastSent<1000 || pending!=null)
                        throw new Exception("dispatch");
                    int tick=world.Queue(key,submit);
                    if(x.mode=="W" || x.mode=="E")changes++;
                    commands++;pending=key;lastSent=submit;
                    if(trace)events.Add(new {at,submit,tick,key,d,v,available});
                }
                // The last maneuver continues after a simulated release, as in MOTION-16.
                world.Advance(End);
                if(stop>=0 && (kind!="legacy" || lastSent>=stop))throw new Exception("release");
                return new {label,band=120-world.near-world.far,near=world.near,far=world.far,
                    critical=world.critical,min=(int)Math.Round(world.min),commands,changes,gaps,usedTrend,stop,
                    curve=trace?world.ranges:null,events=trace?events:null};
            }
        }
        static string mask,shuffled,row1,row2;
        internal static void Compare17(){
            var t=new Trend17();
            for(int i=0;i<12;i++)t.Add(500*i,30000-500*i);
            if(t.Estimate(5500,24500,3000)!=-1000 || t.Estimate(5700,24300,5000)!=-1000 ||
               new Trend17().Estimate(0,0,3000)!=null)throw new Exception("trend");
            var setup=Json.Parse(Console.ReadLine()).AsMap();
            Configure(setup);
            mask=(string)setup["mask"];
            shuffled=(string)setup["shuffled"];
            row1=(string)setup["row1"];row2=(string)setup["row2"];
            if(mask.Length!=231 || mask.Count(c=>c=='1')!=157)throw new Exception("mask");
            var policies=setup.Items("policies",50).Select(p=>p.AsMap()).ToArray();
            string line;
            while((line=Console.ReadLine())!=null){
                var spec=Json.Parse(line).AsMap();
                Console.WriteLine(Json.Encode(policies.Select(p=>new Trial17(spec,p).Test(p.Str("label"))).ToArray()));
            }
        }
    }
}
