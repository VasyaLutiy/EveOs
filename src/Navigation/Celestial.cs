using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS {
partial class Chain {
    const double AU=149597870700d;
    static readonly int[] Angles={5,15,30,60,90,180,360};
    static readonly string[] Kinds={"belt","planet","moon","station","gate","star"};
    static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
    class Spot {
        internal string kind,label,key;
        internal double x,y,z;
        internal double[] XYZ(){return new[]{x,y,z};}
        internal double Dist(Spot b){
            double u=x-b.x,v=y-b.y,w=z-b.z;
            return Math.Sqrt(u*u+v*v+w*w)/AU;
        }
        internal Spot At(Spot b,double f){
            return new Spot{x=x+(b.x-x)*f,y=y+(b.y-y)*f,z=z+(b.z-z)*f};
        }
        internal double[] Axis(Spot b){
            double m=Dist(b)*AU;
            if(m==0) throw new ArgumentException("coincident_points");
            return new[]{(b.x-x)/m,(b.y-y)/m,(b.z-z)/m};
        }
        internal double Degrees(Spot b,double[] axis){
            double[] u=Axis(b);
            double dot=u[0]*axis[0]+u[1]*axis[1]+u[2]*axis[2];
            return Math.Acos(Math.Max(-1,Math.Min(1,dot)))*180/Math.PI;
        }
    }
    class Sky {
        const string FileStem="3857798.celestial";
        readonly string path=System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,FileStem);
        internal readonly Dictionary<string,string[]> index=new Dictionary<string,string[]>();
        internal readonly string release;
        internal Sky(){
            using(var reader=File.OpenText(path+".tsv")){
                var header=reader.ReadLine().Split('\t');
                if(header[0]!="3857798") throw new InvalidDataException();
                release=header[1];
                string line;
                while((line=reader.ReadLine())!=null){
                    var row=line.Split('\t');
                    index.Add(row[0],row);
                }
            }
        }
        internal Spot[] Load(string id){
            string[] row;
            if(!index.TryGetValue(id,out row)) throw new InvalidDataException();
            using(var file=File.OpenRead(path+".gz")){
                file.Position=long.Parse(row[2],Inv);
                var block=new BinaryReader(file).ReadBytes(int.Parse(row[3],Inv));
                using(var input=new StreamReader(new GZipStream(new MemoryStream(block),CompressionMode.Decompress))){
                    var result=new List<Spot>();
                    string line;
                    while((line=input.ReadLine())!=null){
                        var f=line.Split('\t');
                        result.Add(new Spot{key=f[0],kind=f[1],label=f[2],
                            x=double.Parse(f[3],Inv),y=double.Parse(f[4],Inv),z=double.Parse(f[5],Inv)});
                    }
                    return result.ToArray();
                }
            }
        }
    }
    Sky sky;
    static string LocalName(string text){
        return text.Replace('–','-').Replace('—','-').Trim().ToLowerInvariant();
    }
    static Spot Locate(Spot[] all,string text){
        string name=LocalName(text);
        if(name=="sun" && all.Any(p=>p.kind=="star")) name=LocalName(all.First(p=>p.kind=="star").label);
        if(name.EndsWith(" gate")) name="stargate ("+name.Substring(0,name.Length-5)+")";
        var hits=all.Where(p=>p.key==name || LocalName(p.label)==name).ToArray();
        if(hits.Length!=1) throw new ArgumentException(hits.Length==0?"unknown_landmark":"ambiguous_landmark_use_id");
        return hits[0];
    }
    static double Value(Map q,string key,double min,double max,double fallback){
        if(!q.ContainsKey(key)) return fallback;
        var raw=q[key];
        if(raw is int || raw is decimal || raw is double){
            double x=Convert.ToDouble(raw,Inv);
            if(x>=min && x<=max) return x;
        }
        throw new ArgumentException("invalid_numeric_value");
    }
    static double RoundAU(double value){return Math.Round(value,9);}
    static Map Totals(IEnumerable<Spot> all){
        var counts=new Map();
        foreach(var k in Kinds) counts[k]=all.Count(p=>p.kind==k);
        return counts;
    }
    static double Diameter(Spot[] all,out Spot a,out Spot b){
        double max=0;a=b=all[0];
        for(int i=0;i<all.Length;i++) for(int j=i+1;j<all.Length;j++){
            double d=all[i].Dist(all[j]);
            if(d>max){max=d;a=all[i];b=all[j];}
        }
        return RoundAU(max);
    }
    static void Page(Map output,Map q,IEnumerable<object> rows){
        int offset=q.Num("offset",0,10000000,0),limit=q.Num("limit",1,100,24);
        var page=rows.Skip(offset).Take(limit+1).ToArray();
        output["items"]=page.Take(limit).ToArray();
        output["nextOffset"]=page.Length>limit?(int?)(offset+limit):null;
    }
    static void InspectSky(Map output,Map q,Spot[] all){
        Spot a,b;
        output["diameterAU"]=Diameter(all,out a,out b);
        output["endpoints"]=new[]{a.label,b.label};
        string detail=q.Str("detail","summary");
        if(detail=="summary") return;
        var filtered=all.AsEnumerable();
        if(q.ContainsKey("kind")){
            string kind=q.Str("kind");
            if(!Kinds.Contains(kind)) throw new ArgumentException("invalid_kind");
            filtered=filtered.Where(p=>p.kind==kind);
        }
        if(detail=="distances"){
            if(q.ContainsKey("origin")){
                var o=Locate(all,q.Str("origin"));
                Page(output,q,filtered.Where(p=>p!=o).OrderBy(o.Dist).Select(p=>new {id=p.key,p.label,au=RoundAU(o.Dist(p))}));
            }else{
                Page(output,q,filtered.SelectMany((p,i)=>filtered.Skip(i+1).Select(s=>new {a=p.key,b=s.key,au=RoundAU(p.Dist(s))})));
            }
        }else if(detail=="objects" || detail=="coordinates"){
            Page(output,q,filtered.Select(p=>detail=="objects"?(object)new {id=p.key,p.kind,p.label}:new {id=p.key,p.kind,p.label,xyzMeters=p.XYZ()}));
        }else throw new ArgumentException("invalid_detail");
    }
    static void Coverage(Map output,Map q,Spot[] all,Spot o,double range){
        var ordered=all.OrderBy(o.Dist).ToArray();
        output["covered"]=Totals(ordered.Where(p=>o.Dist(p)<=range));
        var belts=ordered.Where(p=>p.kind=="belt").ToArray();
        if(belts.Length>0){
            output["nearestBelt"]=new {name=belts.First().label,au=RoundAU(o.Dist(belts.First()))};
            output["farthestBelt"]=new {name=belts.Last().label,au=RoundAU(o.Dist(belts.Last()))};
        }
        var additional=Cover(all,belts.Where(p=>o.Dist(p)>range).ToArray(),range);
        output["additionalPositions"]=additional.points.Select(p=>p.label).ToArray();
        output["minimumProven"]=additional.exact;
        string detail=q.Str("detail","summary");
        if(detail=="summary") return;
        if(detail!="objects") throw new ArgumentException("invalid_detail");
        string kind=q.Str("kind","all");
        if(kind!="all" && !Kinds.Contains(kind)) throw new ArgumentException("invalid_kind");
        Page(output,q,ordered.Where(p=>kind=="all" || p.kind==kind).Select(p=>new {
            id=p.key,p.label,p.kind,au=RoundAU(o.Dist(p)),inside=o.Dist(p)<=range}));
    }
    static void Cone(Map output,Map q,Spot[] all,Spot o,double range){
        var target=Locate(all,q.Str("target"));
        double distance=o.Dist(target);
        var axis=o.Axis(target);
        int angle=q.Num("angle",5,360,5);
        if(!Angles.Contains(angle)) throw new ArgumentException("unsupported_angle");
        var others=all.Where(p=>p!=target && o.Dist(p)>0).Select(p=>new {point=p,deg=o.Degrees(p,axis),d=o.Dist(p)}).OrderBy(p=>p.deg).ToArray();
        var near=others.Where(p=>p.d<=range).ToArray();
        var inside=near.Where(p=>p.deg<=angle/2d+1e-9).ToArray();
        var isolated=Angles.Where(n=>distance<=range && !near.Any(p=>p.deg<=n/2d+1e-9)).ToArray();
        output["target"]=target.label;output["distanceAU"]=RoundAU(distance);
        output["directionXYZ"]=axis.Select(n=>Math.Round(n,10)).ToArray();
        output["angle"]=angle;output["halfAngleDeg"]=angle/2d;output["targetInRange"]=distance<=range;
        output["minimumIsolationAngle"]=isolated.Cast<int?>().FirstOrDefault();
        output["widestIsolationAngle"]=isolated.Cast<int?>().LastOrDefault();
        output["otherCount"]=inside.Length;
        Func<Spot,double,double,object> hit=(p,d,a)=>new {name=p.label,au=RoundAU(d),offAxisDeg=Math.Round(a,6)};
        output["nearestByAngle"]=others.Take(3).Select(p=>hit(p.point,p.d,p.deg)).ToArray();
        Page(output,q,inside.Select(p=>hit(p.point,p.d,p.deg)));
        double km=distance*AU/1000;
        output["rangeCheckKm"]=new {below=Math.Ceiling(km)-1,atOrAbove=Math.Ceiling(km),withinRequestedRange=Math.Ceiling(km)<=range*AU/1000};
        if(distance<=range){
            // Coarse bracket in AU for manual checks. The integer km threshold above is only theoretical.
            double margin=Math.Min(.05,distance/2);
            output["probeBracketAU"]=new[]{RoundAU(distance-margin),RoundAU(Math.Min(range,distance+margin))};
        }
    }
}
}
