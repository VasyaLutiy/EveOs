using System;
using System.Collections.Generic;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS {
partial class Chain {
    // Distances along a segment are in AU. Squared distances to objects share the
    // same quadratic term. Their lower envelope can peak only at a change of nearest object.
    static double RemoteFraction(Spot[] all,Spot a,Spot b){
        double d=a.Dist(b),best=-1,result=.5;
        var axis=a.Axis(b);
        var projections=all.Select(p=>new {
            along=((p.x-a.x)*axis[0]+(p.y-a.y)*axis[1]+(p.z-a.z)*axis[2])/AU,
            squared=Math.Pow(a.Dist(p),2)}).OrderBy(p=>p.along).ThenBy(p=>p.squared).ToArray();
        var hull=new List<int>();
        var start=new List<double>();
        for(int i=0;i<projections.Length;i++){
            var v=projections[i];
            if(i>0 && projections[i-1].along==v.along) continue;
            double x=double.NegativeInfinity;
            while(hull.Count>0){
                var u=projections[hull.Last()];
                x=(v.squared-u.squared)/(2*(v.along-u.along));
                if(x>start.Last()) break;
                hull.RemoveAt(hull.Count-1);start.RemoveAt(start.Count-1);
            }
            start.Add(hull.Count==0?double.NegativeInfinity:x);hull.Add(i);
        }
        foreach(double x in start.Where(t=>t>0 && t<d)){
            double nearest=all.Min(p=>p.Dist(a.At(b,x/d)));
            if(nearest>best){best=nearest;result=x/d;}
        }
        return result;
    }
    // Exponential warp model, SI units internally. No alignment phase or HUD detection lag.
    class WarpClock {
        readonly double distance,k,j,peak,rise,fall,acc,cruise,dec;
        internal WarpClock(double au,double speed,double subwarp){
            distance=au*AU;k=speed;j=Math.Min(2,k/3);
            peak=Math.Min(speed*AU,distance*k*j/(k+j));
            rise=peak/k;fall=peak/j;
            acc=Math.Log(rise)/k;
            cruise=Math.Max(0,(distance-rise-fall)/peak);
            dec=Math.Log(peak/Math.Min(100,subwarp/2))/j;
        }
        internal double Duration { get {return 1000*(acc+cruise+dec);} }
        internal object Phases(){
            return new {accelerationMs=Math.Round(acc*1000),cruiseMs=Math.Round(cruise*1000),
                decelerationMs=Math.Round(dec*1000),peakAU=Math.Round(peak/AU,6)};
        }
        internal double When(double au){
            double s=au*AU;
            if(s<=1) return 0;
            if(s<rise) return 1000*Math.Log(s)/k;
            if(s<=distance-fall) return 1000*(acc+(s-rise)/peak);
            if(s>=distance) return Duration;
            return Math.Min(Duration,1000*(acc+cruise+Math.Log(fall/(distance-s))/j));
        }
    }
    void BookmarkPreview(Map data,Map q,string id,Catalog atlas){
        if(q.ContainsKey("bookmarkId")){
            Map mark;
            if(!atlas.marks.TryGetValue(q.Str("bookmarkId"),out mark) || Archived(mark) ||
                !Equals(mark["systemId"],int.Parse(id)) || !Equals(mark["category"],"SAFE") || Confirmed(mark))
                throw new ArgumentException("expected_pending_safe_in_system");
            data["bookmarkName"]=mark["gameLabel"];data["bookmarkStatus"]="reserved";
        }else{
            var log=db.Run("select hex(data) from log order by rowid");
            int number=1;string label;
            do{label="SAFE "+Name(id)+" "+(number++).ToString("D2");}
            while(atlas.marks.Values.Any(b=>b.Str("gameLabel").EndsWith(" "+label,StringComparison.OrdinalIgnoreCase)));
            var preview=new Map{{"bookmarkId",NextAtlasCode(atlas,log)}};
            SetLabel(preview,label);
            data["bookmarkName"]=preview["gameLabel"];data["bookmarkStatus"]="previewOnly";
        }
    }
    static void Predict(Map data,Map q,double d,double f,List<string> missing,List<string> warnings){
        string ship=q.Str("ship","custom");
        // SDE 3857798 dogma 37, 600, 1281, role bonus 2789. Fitted values take precedence.
        int velocity=ship=="Astero"?312:ship=="Buzzard"?306:ship=="Heron"?340:0;
        double speed=Value(q,"warpSpeedAU",.1,100,velocity==0?0:ship=="Buzzard"?8:5);
        double sub=Value(q,"subwarpMps",1,100000,velocity==0?200:velocity);
        data["ship"]=ship;data["confidence"]="estimated";data["timeOrigin"]="confirmedWarpStart";
        data["optimalSaveMs"]=null;data["saveWindowMs"]=null;data["optimalOpenMs"]=null;
        if(d*AU<150000){data["insufficientWarpTime"]=true;warnings.Add("below_minimum_warp_distance");return;}
        if(speed==0){missing.Add("warpSpeedAU");return;}
        if(!q.ContainsKey("warpSpeedAU")) warnings.Add("base_hull_speed_check_fit");
        if(velocity==0 && !q.ContainsKey("subwarpMps")) warnings.Add("assumed_dropout_100_mps");
        var clock=new WarpClock(d,speed,sub);
        double target=d*f,hit=clock.When(target);
        data["warpSpeedAU"]=speed;data["subwarpMps"]=sub;
        data["warpDurationMs"]=Math.Round(clock.Duration);data["phases"]=clock.Phases();
        data["targetPassageMs"]=Math.Round(hit);
        double tol=Value(q,"toleranceAU",.000001,1000,.5);
        data["toleranceAU"]=tol;
        int open=q.Num("openDelayMs",0,120000,0),save=q.Num("saveDelayMs",0,120000,0);
        int jitter=q.Num("uncertaintyMs",0,120000,0);
        string mode=q.Str("registration","unknown");
        if(mode!="save" && mode!="open" && mode!="unknown") throw new ArgumentException("invalid_registration");
        data["registration"]=mode;
        if(q.ContainsKey("calibration")){
            var c=q["calibration"].AsMap();
            c.Only("observedDistanceAU openedMs savedMs");
            double x=Value(c,"observedDistanceAU",0,d,-1);
            int opened=c.Num("openedMs",0,3600000),saved=c.Num("savedMs",opened,3600000);
            if(x<0 || saved>clock.Duration) throw new ArgumentException("invalid_calibration");
            double at=clock.When(x);
            data["calibration"]=new {inferredPassageMs=Math.Round(at),relativeToOpenMs=Math.Round(at-opened),
                relativeToSaveMs=Math.Round(at-saved),targetErrorAU=RoundAU(x-target),singleTrial=true};
        }
        foreach(var key in new[]{"openDelayMs","saveDelayMs","uncertaintyMs"}) if(!q.ContainsKey(key)) missing.Add(key);
        if(mode=="unknown") missing.Add("registration");
        double early=clock.When(target-tol),late=clock.When(target+tol);
        data["passageWindowMs"]=new[]{Math.Ceiling(early),Math.Floor(late)};
        if(clock.Duration<=open+save+2*jitter){data["insufficientWarpTime"]=true;return;}
        if(missing.Count>0){data["insufficientWarpTime"]=null;return;}
        // Open delay includes preparing the label. For open registration, openDelayMs
        // means time to dialog appearance and saveDelayMs includes all remaining work.
        double before=mode=="save"?open+save:open,after=mode=="save"?0:save;
        double lo=Math.Ceiling(Math.Max(early,before)+jitter);
        double hi=Math.Floor(Math.Min(late,clock.Duration-after)-jitter);
        data["insufficientWarpTime"]=lo>hi;
        if(lo>hi) return;
        double stamp=Math.Max(lo,Math.Min(hi,Math.Round(hit)));
        data["optimalOpenMs"]=stamp-before;
        data["optimalSaveMs"]=stamp-before+open;
        data["saveWindowMs"]=new[]{lo-before+open,hi-before+open};
        data["openWindowMs"]=new[]{lo-before,hi-before};
        data["registrationEstimateMs"]=stamp;
        if(mode=="open") warnings.Add("open_controls_position_save_immediately_when_ready");
    }
    void Safe(Map data,Map q,string id,Catalog atlas,Spot[] all,double range,List<string> missing,List<string> warnings){
        Spot a=q.ContainsKey("origin")?Locate(all,q.Str("origin")):null;
        Spot b=q.ContainsKey("destination")?Locate(all,q.Str("destination")):null;
        if(b!=null && a==null) throw new ArgumentException("origin_required");
        if(b==null){
            var options=all.SelectMany((p,i)=>(a==null?all.Skip(i+1):all.Where(t=>t!=p && p==a))
                .Select(t=>new {from=p,to=t,d=p.Dist(t)})).OrderByDescending(pair=>pair.d).Take(5).ToArray();
            if(options.Length==0) throw new ArgumentException("no_route");
            data["longRoutes"]=options.Select(pair=>new {origin=pair.from.label,destination=pair.to.label,au=RoundAU(pair.d)});
            a=options[0].from;b=options[0].to;
        }
        double distance=a.Dist(b);
        if(distance==0) throw new ArgumentException("coincident_points");
        double f=q.ContainsKey("fraction")?Value(q,"fraction",.000001,.999999,0):RemoteFraction(all,a,b);
        var point=a.At(b,f);
        var ordered=all.OrderBy(point.Dist).ToArray();
        data["origin"]=a.label;data["destination"]=b.label;data["distanceAU"]=RoundAU(distance);
        data["fraction"]=Math.Round(f,10);data["fromOriginAU"]=RoundAU(f*distance);
        data["predictedXYZm"]=point.XYZ().Select(v=>Math.Round(v)).ToArray();
        data["nearestCelestialAU"]=RoundAU(point.Dist(ordered[0]));
        data["nearest"]=ordered.Take(3).Select(p=>new {p.label,au=RoundAU(point.Dist(p))});
        data["covered"]=Totals(ordered.Where(p=>point.Dist(p)<=range));
        warnings.Add("predicted_only_confirm_bookmark_in_game");
        BookmarkPreview(data,q,id,atlas);
        Predict(data,q,distance,f,missing,warnings);
    }
}
}
