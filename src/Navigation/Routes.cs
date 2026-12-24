using System;
using System.Linq;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS {
partial class Chain {
    static string A(Map e){return e["from"].AsMap()["systemId"].ToString();}
    static string B(Map e){return e.Get("to")==null?null:e["to"].AsMap()["systemId"].ToString();}
    static string Other(Map e,string id){return A(e)==id?B(e):B(e)==id?A(e):null;}
    static bool Allowed(Map e,bool reports){
        return !Unsafe(e) && e.Get("conflict")==null && e.Get("duplicateReport")==null &&
            (e.Str("status")=="verified" || reports && e.Str("status")=="reported");
    }
    static List<Map> Near(string id,int depth,List<Map> edges){
        var ids=new HashSet<string>{id}; var found=new List<Map>();
        while(depth-->0){
            var next=edges.Where(e=>ids.Contains(A(e)) || ids.Contains(B(e))).Except(found).ToList();
            found.AddRange(next);
            foreach(var e in next.Where(e=>e.Str("status")!="closed" && e.Str("status")!="stale" && e.Get("conflict")==null)){
                ids.Add(A(e)); if(B(e)!=null) ids.Add(B(e));
            }
        }
        return found;
    }
    class Path {
        public string id;
        public Path prev;
        public Map edge;
        public int wh,g,risks,reports;
        public bool Seen(string dest){
            for(Path p=this;p!=null;p=p.prev) if(p.id==dest) return true;
            return false;
        }
        public IEnumerable<Path> Steps(){
            for(Path p=this;p.prev!=null;p=p.prev) yield return p;
        }
        public IEnumerable<string> Holes(){return Steps().Where(p=>p.edge!=null).Select(p=>p.edge.Str("edgeId"));}
    }
    static string[] Checks(Map e){
        var items=new List<string>{"polarization_unknown","recheck_before_jump"};
        if(e.Str("status")=="reported") items.Add("reported_only");
        foreach(string k in new[]{"life","mass"})
            if(!string.Equals((string)e.Get(k),"stable",StringComparison.OrdinalIgnoreCase)) items.Add("check_"+k);
        foreach(string k in new[]{"from","to"}) if(string.IsNullOrWhiteSpace((string)e[k].AsMap()["bookmarkRef"])) items.Add("missing_bookmark_"+k);
        return items.ToArray();
    }
    bool truncated;
    List<Path> Search(string start,string target,int maxWh,int maxG,List<Map> edges) {
        var queue=new Queue<Path>(); queue.Enqueue(new Path{id=start});
        var visited=new Dictionary<string,int>(); var result=new List<Path>();
        while(queue.Count>0){
            if(visited.Count>80000 || result.Count>=64){truncated=true; break;}
            var p=queue.Dequeue();
            if(p.id==target || systems[p.id].Str("class")==target){result.Add(p); continue;}
            var key=p.id+"/"+p.wh+"/"+string.Join(",",p.Holes());
            int best;
            if(visited.TryGetValue(key,out best) && best<=p.risks) continue;
            visited[key]=p.risks;
            Action<string,Map> push=delegate(string id,Map e){
                if(p.Seen(id) || !systems.ContainsKey(id)) return;
                string kind=systems[id].Str("class");
                int risk=kind=="ls" || kind=="ns"?1:0;
                queue.Enqueue(new Path{id=id,prev=p,edge=e,g=p.g+(e==null?1:0),wh=p.wh+(e==null?0:1),
                    risks=p.risks+risk+(e==null?0:Checks(e).Length),reports=p.reports+(e!=null && e.Str("status")=="reported"?1:0)});
            };
            if(p.g<maxG && gates.ContainsKey(p.id)) foreach(var id in gates[p.id]) push(id,null);
            if(p.wh<maxWh) foreach(var e in edges){
                var id=Other(e,p.id); if(id!=null) push(id,e);
            }
        }
        return result.OrderBy(p=>p.reports).ThenBy(p=>p.risks).ThenBy(p=>p.wh+p.g).ToList();
    }
    object Step(Path p){
        var e=p.edge;
        if(e==null) return new {kind="gate",from=End(p.prev.id,null,null,null),to=End(p.id,null,null,null),source="CCP SDE 3857798",lastCheckedAt=(string)null,reason="reciprocal_gate"};
        bool forward=A(e)==p.prev.id;
        var checks=Checks(e);
        if(!forward) checks=checks.Select(x=>x=="missing_bookmark_from"?"missing_bookmark_to":x=="missing_bookmark_to"?"missing_bookmark_from":x).ToArray();
        return new {kind="wormhole",edgeId=e["edgeId"],from=e[forward?"from":"to"],to=e[forward?"to":"from"],source=e["source"],
            lastCheckedAt=e.Get("checkedAt")??e["observedAt"],reason=e["status"],life=e.Get("life"),mass=e.Get("mass"),expiresAt=e.Get("expiresAt"),checks};
    }
    static bool Complete(Path p){return p!=null && p.reports==0 && p.Steps().All(x=>x.edge==null || !Checks(x.edge).Any(c=>c.StartsWith("missing_bookmark")));}
    static int FinalGates(Path p){return p.Steps().TakeWhile(s=>s.edge==null).Count();}
    object[] Routes(Map q,string start,List<Map> edges,List<string> warnings){
        var t=q.Get("target");
        string target=new[]{"hs","ls","ns","c1","c2","c3","c4","c5","c6"}.Contains(t)?(string)t:Id(t);
        string home=q.ContainsKey("returnTo")?Id(q["returnTo"]):start;
        int wh=q.Num("maxWhHops",0,10,3),g=q.Num("maxGateHops",0,60,4);
        bool reports=(bool)(q.Get("allowReported")??false);
        var usable=edges.Where(e=>Allowed(e,reports)).ToList();
        var outgoing=Search(start,target,wh,g,usable);
        var returns=new Dictionary<string,List<Path>>();
        var choices=outgoing.Take(16).Select(p=>{
            if(!returns.ContainsKey(p.id)) returns[p.id]=Search(p.id,home,wh,g,usable);
            var back=returns[p.id].OrderByDescending(Complete).ThenBy(r=>r.Holes().Intersect(p.Holes()).Count()).FirstOrDefault();
            return new {p,back};
        }).OrderByDescending(x=>Complete(x.back)).ThenBy(x=>x.p.reports).ThenBy(x=>x.p.risks).ThenBy(x=>x.p.wh+x.p.g).Take(3).ToList();
        if(truncated || outgoing.Count>16) warnings.Add("search_limited");
        if(choices.Count==0 || choices.All(x=>x.p.reports>0)) warnings.Add("no_verified_route");
        if(choices.Count==1) warnings.Add("no_alternative_found");
        if(choices.Any(x=>x.back==null)) warnings.Add("return_not_found");
        if(choices.Any(x=>x.back!=null && x.back.Holes().Intersect(x.p.Holes()).Any())) warnings.Add("shared_wormholes");
        if(choices.Any(x=>x.p.reports>0 || x.back!=null && x.back.reports>0)) warnings.Add("reported_unverified");
        return choices.Select(x=>{
            var p=x.p; var back=x.back;
            return (object)new {status=p.reports>0?"reported":"verified",destination=systems[p.id],steps=p.Steps().Reverse().Select(Step).ToArray(),
                gateHops=p.g,whHops=p.wh,returnTo=systems[home],returnStatus=back==null?"no_verified_route":back.reports>0?"reported":Complete(back)?"verified":"missing_bookmarks",
                returnSteps=back==null?null:back.Steps().Reverse().Select(Step).ToArray(),
                sharedEdgeIds=back==null?null:p.Holes().Intersect(back.Holes()).ToArray(),
                alternativeReturnFound=returns[p.id].Any(r=>r!=back && !r.Holes().Intersect(p.Holes()).Any()),
                gatesToJita=p.id=="30000142"?(int?)FinalGates(p):home=="30000142" && back!=null?(int?)FinalGates(back):null};
        }).ToArray();
    }
}
}
