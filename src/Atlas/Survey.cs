using System;
using System.Linq;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS {
partial class Chain {
    class Solution {
        internal List<Spot> points=new List<Spot>();
        internal bool exact=true;
    }
    // Exact discrete set cover on known landmarks. Drop dominated sets, branch on the rarest uncovered target.
    static Solution Cover(Spot[] all,Spot[] goals,double range){
        var solution=new Solution();
        if(goals.Length==0) return solution;
        var sets=new Dictionary<Spot,HashSet<Spot>>();
        foreach(var p in all){
            var group=new HashSet<Spot>(goals.Where(g=>p.Dist(g)<=range));
            if(group.Count==0 || sets.Values.Any(v=>group.IsSubsetOf(v))) continue;
            foreach(var key in sets.Keys.Where(k=>sets[k].IsSubsetOf(group)).ToList()) sets.Remove(key);
            sets.Add(p,group);
        }
        var left=new HashSet<Spot>(goals);
        while(left.Count>0){
            var p=sets.Keys.OrderByDescending(k=>sets[k].Count(left.Contains)).First();
            solution.points.Add(p);left.ExceptWith(sets[p]);
        }
        var choices=goals.ToDictionary(g=>g,g=>sets.Keys.Where(p=>sets[p].Contains(g)).OrderByDescending(p=>sets[p].Count).ToArray());
        var ranked=goals.OrderBy(g=>choices[g].Length).ToArray();
        var stack=new List<Spot>();
        int budget=30000;
        Action<HashSet<Spot>> search=null;
        search=remaining=>{
            if(remaining.Count==0){
                if(stack.Count<solution.points.Count) solution.points=stack.ToList();
                return;
            }
            if(stack.Count+1>=solution.points.Count || !solution.exact) return;
            if(--budget<0){solution.exact=false;return;}
            int most=sets.Values.Max(v=>v.Count(remaining.Contains));
            if(stack.Count+(remaining.Count+most-1)/most>=solution.points.Count) return;
            foreach(var p in choices[ranked.First(remaining.Contains)]){
                var next=new HashSet<Spot>(remaining);
                next.ExceptWith(sets[p]);
                stack.Add(p);search(next);stack.RemoveAt(stack.Count-1);
            }
        };
        search(new HashSet<Spot>(goals));
        return solution;
    }
    static void Vantage(Map data,Map q,Spot[] all,double range){
        string kind=q.Str("kind","belt");
        if(!Kinds.Contains(kind)) throw new ArgumentException("invalid_kind");
        var goals=all.Where(p=>p.kind==kind).ToArray();
        var plan=Cover(all,goals,range);
        data["kind"]=kind;data["targetCount"]=goals.Length;
        data["minimumPositions"]=plan.exact?(int?)plan.points.Count:null;
        data["positions"]=plan.points.Select(p=>p.label).ToArray();
        data["minimumProven"]=plan.exact;
        var ranked=all.Select(p=>new {p.label,p.kind,covered=goals.Count(g=>p.Dist(g)<=range)})
            .OrderByDescending(row=>row.covered);
        Page(data,q,ranked.Cast<object>());
    }
    Activity survey;
    void GroupSurvey(Map data,Map q,Catalog atlas,List<string> missing,List<string> warnings){
        string group=q.Str("name").Trim();
        var ids=sky.index.Where(k=>String.Equals(k.Value[1],group,StringComparison.OrdinalIgnoreCase))
            .Select(k=>k.Key).OrderBy(Name).ToArray();
        if(ids.Length==0) throw new ArgumentException("unknown_constellation");
        if(ids.Length>100) throw new ArgumentException("ambiguous_constellation");
        if(survey==null) survey=stats.Survey();
        survey.send=send;
        if(survey.Update(1900,false)) warnings.Add("esi_pending");
        survey.Dotlan(x=>Id(x),false,false);
        now=DateTime.UtcNow;
        data["constellation"]=sky.index[ids[0]][1];
        data["activitySources"]=survey.data.Select(s=>s.Source(now)).ToArray();
        foreach(var s in survey.data)
            if(s.State(now)!="fresh" || ids.Any(id=>!s.rows.ContainsKey(int.Parse(id)))) missing.Add(s.key);
        var rows=new List<object>();
        foreach(var id in ids){
            Spot a,b;
            var all=sky.Load(id);
            if(all.Length==0){
                missing.Add("sde_geometry:"+id);
                rows.Add(new {name=Name(id),partial=true});
                continue;
            }
            int n=int.Parse(id);
            var map=new Map();
            for(int i=0;i<4;i++){
                var s=survey.data[i];int[] values;
                if(s.rows.TryGetValue(n,out values) && s.State(now)=="fresh"){
                    for(int j=0;j<values.Length;j++) map[Activity.Names[i][j]+(i<2?"1h":"3h")]=values[j];
                }
            }
            rows.Add(new {name=Name(id),security=systems[id]["security"],securityClass=systems[id]["class"],
                belts=all.Count(p=>p.kind=="belt"),diameterAU=Diameter(all,out a,out b),
                gates=Neighbors(id).Select(Name).ToArray(),highSecExits=Neighbors(id).Count(s=>Pass(s,true)),
                confirmedBookmarks=atlas.marks.Values.Count(m=>Confirmed(m) && Equals(m["systemId"],n)),activity=map});
        }
        data["systems"]=rows;
    }
}
}
