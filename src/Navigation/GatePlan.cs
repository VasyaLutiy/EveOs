using System;
using System.Collections.Generic;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS {
partial class Chain {
    internal Activity stats;
    string Name(string id){return systems[id].Str("name");}
    bool Known(string id){return new[]{"hs","ls","ns"}.Contains(systems[id].Str("class"));}
    bool Pass(string id,bool high){return Known(id) && (!high || systems[id].Str("class")=="hs");}
    IEnumerable<string> Neighbors(string id){
        return gates.ContainsKey(id)?gates[id].Where(x=>systems.ContainsKey(x) && Known(x)):Enumerable.Empty<string>();
    }
    List<string> Radius(string start,int depth){
        var list=new List<string>{start};var seen=new HashSet<string>{start};
        int first=0;
        while(depth-->0 && Known(start)){
            int n=list.Count;
            for(;first<n;first++) foreach(var x in Neighbors(list[first])) if(seen.Add(x)) list.Add(x);
        }
        return list;
    }
    List<string> Ids(Map q,string field){
        if(!q.ContainsKey(field)) return new List<string>();
        var array=q[field] as object[];
        if(array==null || array.Length>100) throw new ArgumentException("invalid_system_list");
        return array.Select(Id).ToList();
    }
    // Breadth first search with ordered waypoints and a strict admission predicate.
    List<string> Find(List<string> points,int limit,Func<string,bool> allowed,string blocked){
        if(points.Any(x=>!allowed(x))) return null;
        var path=new List<string>{points[0]};
        for(int i=1;i<points.Count;i++){
            string dest=points[i],start=path.Last();
            var previous=new Dictionary<string,string>{{start,null}};
            var queue=new Queue<string>();queue.Enqueue(start);
            int hops=path.Count-1;
            while(queue.Count>0 && !previous.ContainsKey(dest) && hops++<limit){
                int count=queue.Count;
                while(count-->0){
                    var id=queue.Dequeue();
                    foreach(string x in Neighbors(id)){
                        if(previous.ContainsKey(x) || !allowed(x) || blocked!=null && id+"/"+x==blocked) continue;
                        previous.Add(x,id);queue.Enqueue(x);
                    }
                }
            }
            if(!previous.ContainsKey(dest)) return null;
            var tail=new List<string>();
            for(var id=dest;id!=start;id=previous[id]) tail.Add(id);
            tail.Reverse();path.AddRange(tail);
        }
        return path;
    }
    class Plan {
        public List<string> ids;
        public string error;
        public readonly List<string> failures=new List<string>();
        public string[] gaps;
        public int? pods,ships;
        public string[] worstPods,worstShips;
        public int hops {get{return ids.Count-1;}}
        public bool covered {get{return error==null && gaps.Length==0;}}
    }
    Plan Score(List<string> ids,bool high,int limit){
        var p=new Plan{ids=ids};
        if(ids.Count==0 || ids.Count>101) throw new ArgumentException("invalid_path_length");
        if(p.hops>limit) p.failures.Add("hop_limit");
        for(int i=0;i<ids.Count;i++){
            if(!Known(ids[i])) p.failures.Add("requires_known_exit");
            else if(!Pass(ids[i],high)) p.failures.Add("security_filter:"+Name(ids[i]));
            if(i>0 && !Neighbors(ids[i-1]).Contains(ids[i])) p.failures.Add("not_adjacent:"+Name(ids[i-1])+"/"+Name(ids[i]));
        }
        p.error=p.failures.FirstOrDefault();
        p.gaps=ids.Distinct().Where(x=>!stats.Covered(int.Parse(x),now)).Select(Name).ToArray();
        var middle=ids.Skip(1).Take(ids.Count-2).Distinct().ToList();
        if(p.covered && middle.Count>0){
            p.pods=middle.Max(x=>Loss(x,1));p.ships=middle.Max(x=>Loss(x,0));
            p.worstPods=middle.Where(x=>Loss(x,1)==p.pods).Select(Name).ToArray();
            p.worstShips=middle.Where(x=>Loss(x,0)==p.ships).Select(Name).ToArray();
        }
        return p;
    }
    int Loss(string id,int col){return stats.data[0].rows[int.Parse(id)][col];}
    List<Plan> Auto(Map q,bool high,int limit,List<string> warnings){
        var points=Ids(q,"via"); points.Insert(0,Id(q.Get("from")));points.Add(Id(q.Get("to")));
        var avoid=new HashSet<string>(Ids(q,"avoid"));
        Func<string,bool> allowed=id=>Pass(id,high) && !avoid.Contains(id);
        var paths=new List<Plan>();
        var shortest=Find(points,limit,allowed,null);
        if(shortest==null){
            warnings.Add(points.Any(id=>!Known(id))?"requires_known_exit":points.Any(avoid.Contains)?"avoided_waypoint":
                high && Find(points,limit,id=>Pass(id,false) && !avoid.Contains(id),null)!=null?"security_filter":"no_path_within_limits");
            return paths;
        }
        paths.Add(Score(shortest,high,limit));
        Action<List<string>> add=ids=>{
            if(ids!=null && !paths.Any(p=>p.ids.SequenceEqual(ids))) paths.Add(Score(ids,high,limit));
        };
        // Feasibility is monotone in each ceiling. Minimize pods, then ships, then hops.
        if(paths[0].covered && shortest.Count>2){
            int[] ceiling={int.MaxValue,int.MaxValue};
            Func<string,bool> admit=id=>allowed(id) && (id==points.First() || id==points.Last() ||
                stats.Covered(int.Parse(id),now) && Loss(id,1)<=ceiling[1] && Loss(id,0)<=ceiling[0]);
            for(int col=1;col>=0;col--){
                var values=stats.data[0].rows.Values.Select(r=>r[col]).Distinct().OrderBy(x=>x).ToArray();
                int lo=0,hi=values.Length-1;
                while(lo<hi){
                    int mid=(lo+hi)/2; ceiling[col]=values[mid];
                    if(Find(points,limit,admit,null)==null) lo=mid+1;else hi=mid;
                }
                ceiling[col]=values[lo];
            }
            add(Find(points,limit,admit,null));
        }
        for(int i=1;i<shortest.Count && paths.Count<3 && i<=12;i++)
            add(Find(points,limit,allowed,shortest[i-1]+"/"+shortest[i]));
        if(shortest.Count>13 && paths.Count<3) warnings.Add("alternative_search_limited");
        return paths;
    }
    object ReturnRoute(string start,string home,int wh,int limit,List<string> ids,List<string> warnings,out bool found){
        var edges=Graph(db.Run("select hex(data) from log order by rowid"));
        var usable=edges.Where(e=>Allowed(e,false) && !Checks(e).Any(s=>s.StartsWith("missing_bookmark"))).ToList();
        var best=Search(start,home,wh,limit,usable).FirstOrDefault();
        var nearby=Near(start,Math.Max(1,wh),edges);
        var blocked=nearby.Where(e=>!usable.Contains(e)).Select(e=>{
            var why=new List<string>();
            if(e.Str("status")!="verified") why.Add(e.Str("status"));
            if(e.Get("conflict")!=null) why.Add("conflict");
            if(Unsafe(e)) why.Add("eol_or_critical");
            if(B(e)==null || e["to"].AsMap()["signature"]==null) why.Add("unconfirmed_reverse");
            foreach(string k in new[]{"from","to"}) if(e[k]==null || e[k].AsMap()["bookmarkRef"]==null) why.Add("missing_bookmark_"+k);
            return new {edge=e,reasons=why,ageSeconds=(int)(now-Date(e.Get("checkedAt")??e["observedAt"])).TotalSeconds};
        }).ToArray();
        found=best!=null;
        if(!found){
            warnings.Add("no_verified_return");
            if(!Known(start) && !usable.Any(e=>Other(e,start)!=null)) warnings.Add("need_verified_exit_and_bookmarks");
            return new {status="no_verified_return",blocked,expectedStatics=Statics(start)};
        }
        var steps=best.Steps().Reverse().Select(p=>{
            ids.Add(p.id);
            var step=Json.Parse(Json.Encode(Step(p))).AsMap();
            if(p.edge!=null){
                step["ageSeconds"]=(int)(now-Date(step["lastCheckedAt"])).TotalSeconds;
                warnings.AddRange(Checks(p.edge));
            }
            return step;
        }).ToArray();
        return new {status="verified",steps,gateHops=best.g,whHops=best.wh,blocked,home=Name(home)};
    }
}
}
