using System;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS {
partial class Chain {
    internal static object NavTool(){
        var system=new {anyOf=new[]{new {type="integer"},new {type="string"}}};
        var path=new {type="array",items=system,maxItems=101};
        return new {name="navigator",description="Read-only gate navigation. inspect system/depth/offset, route from/to with ordered via and avoid arrays, compare paths in input order, return system/home via fresh bookmarked verified WH only. Gate route/compare default high_only. Choose known_space explicitly for low/null. ESI 1h, optional local DOTLAN 3h snapshot. Check missing, warnings, returnPath. No game actions.",
            annotations=new {readOnlyHint=true},inputSchema=new {type="object",additionalProperties=false,required=new[]{"action"},properties=new {
                action=new {type="string",@enum=new[]{"inspect","route","compare","return"}},system,from=system,to=system,home=system,
                depth=new {type="integer",minimum=0,maximum=4},offset=new {type="integer",minimum=0},
                via=path,avoid=path,paths=new {type="array",minItems=1,maxItems=3,items=path},
                security=new {type="string",@enum=new[]{"high_only","known_space"}},
                maxGateHops=new {type="integer",minimum=0,maximum=100},maxWhHops=new {type="integer",minimum=0,maximum=10}
            }}};
    }
    object ActivityRow(string id){
        var sys=systems[id];int n=int.Parse(id);
        return new {systemId=n,name=Name(id),security=sys["security"],securityClass=sys["class"],region=sys["region"],
            esi=Known(id)?stats.Group(n,0,now):null,dotlan=Known(id)?stats.Group(n,2,now):null,
            explanation=!Known(id)?"Оценка по гейтам неприменима":!stats.Covered(n,now)?"Неполные свежие данные ESI":"Активность системы, не конкретного гейта. Ноль потерь не гарантирует проход."};
    }
    object DotCheck(Plan p,bool high,List<string> notes){
        var dot=stats.dotPath;
        if(dot==null || !high){
            var missing=p.ids.Where(id=>dot==null || !dot.Contains(id)).Select(Name).ToArray();
            return new {mode="selected_systems",missing,allPresent=missing.Length==0};
        }
        if(dot.First()!=p.ids.First() || dot.Last()!=p.ids.Last()){
            notes.Add("dotlan_endpoints_differ");return new {mode="unrelated"};
        }
        int k=0;
        while(k<dot.Count && k<p.ids.Count && dot[k]==p.ids[k]) k++;
        if(k==dot.Count && k==p.ids.Count) return new {mode="prefer_highsec",match=true};
        notes.Add("dotlan_route_differs");
        return new {mode="prefer_highsec",match=false,firstDifference=k,local=k<p.ids.Count?Name(p.ids[k]):null,dotlan=k<dot.Count?Name(dot[k]):null};
    }
    internal object Navigate(Map q){
        var watch=Stopwatch.StartNew();
        var act=q.Str("action");
        switch(act){
            case "inspect":q.Only("action system depth offset");break;
            case "return":q.Only("action system home maxGateHops maxWhHops");break;
            case "route":q.Only("action from to via avoid security maxGateHops");break;
            case "compare":q.Only("action paths security");break;
            default:throw new ArgumentException("invalid_action");
        }
        var mode=q.Str("security","high_only");
        if(mode!="known_space" && mode!="high_only") throw new ArgumentException("invalid_security");
        bool high=mode=="high_only";
        int limit=q.Num("maxGateHops",0,100,act=="compare"?100:40);
        int offset=q.Num("offset",0,100000,0);
        var notes=new List<string>();var ids=new List<string>();var plans=new List<Plan>();
        var text=new List<string>();
        object back=null;bool found=true;truncated=false;
        if(act=="inspect" || act=="return") ids.Add(Id(q.Get("system")));
        if(act=="inspect") ids=Radius(ids.First(),q.Num("depth",0,4,0));
        bool needData=act!="inspect" || Known(ids[0]);
        if(stats.send==null) stats.send=send;
        bool waiting=needData && stats.Update(2250);
        now=DateTime.UtcNow;
        if(needData) stats.Dotlan(x=>Id(x),high && (act=="route" || act=="compare"));
        if(waiting) notes.Add("esi_pending");
        if(act=="return"){
            back=ReturnRoute(ids[0],Id(q.Get("home")),q.Num("maxWhHops",0,10,3),limit,ids,notes,out found);
            if(truncated) notes.Add("search_limited");
        }
        if(act=="route") plans=Auto(q,high,limit,notes);
        if(act=="compare") foreach(var path in q.Items("paths",3)){
            var a=path as object[];
            if(a==null) throw new ArgumentException("invalid_path");
            plans.Add(Score(a.Select(Id).ToList(),high,limit));
        }
        foreach(var p in plans){
            ids.AddRange(p.ids);
            if(p.error!=null) notes.Add(p.error);
        }
        ids=ids.Distinct().ToList();
        var valid=plans.Where(p=>p.error==null).ToList();
        var shortest=valid.OrderBy(p=>p.hops).FirstOrDefault();
        bool same=valid.All(p=>p.ids.First()==shortest.ids.First() && p.ids.Last()==shortest.ids.Last());
        if(!same) notes.Add("different_endpoints");
        bool canRank=valid.Count>0 && valid.All(p=>p.covered) && same;
        var best=canRank?valid.OrderBy(p=>p.pods??0).ThenBy(p=>p.ships??0).ThenBy(p=>p.hops).First():null;
        var routes=plans.Select((p,i)=>new {index=i,systems=p.ids.Select(Name).ToArray(),hops=p.hops,allowed=p.error==null,reason=p.error,failures=p.failures,
            shortest=p==shortest,selected=p==best,extraHops=p.error==null?(int?)(p.hops-shortest.hops):null,missingEsi=p.gaps,
            noIntermediate=p.hops<=1,maxPodKills=p.pods,maxShipKills=p.ships,podSystems=p.worstPods,shipSystems=p.worstShips,
            dotlan=DotCheck(p,high,notes)}).ToArray();
        var ordinary=ids.Where(Known).ToList();
        var gaps=ordinary.Where(id=>!stats.Covered(int.Parse(id),now)).ToArray();
        var dotGaps=ordinary.Where(id=>stats.data.Skip(2).Any(s=>s.State(now)!="fresh" || !s.rows.ContainsKey(int.Parse(id)))).ToArray();
        if(gaps.Length>0) notes.Add("esi_incomplete");
        if(dotGaps.Length>0) notes.Add("dotlan_incomplete");
        if(ordinary.Any(x=>stats.data[1].rows.ContainsKey(int.Parse(x)) && stats.data[1].rows[int.Parse(x)][0]<100)) notes.Add("low_traffic_unstable_ratio");
        if(!needData) notes.Add("requires_known_exit");
        if(act=="inspect" && ids.Count>1){
            ids=ids.Take(1).Concat(ids.Skip(1).OrderByDescending(x=>stats.Covered(int.Parse(x),now))
                .ThenByDescending(x=>stats.data[0].rows.ContainsKey(int.Parse(x))?Loss(x,0)+Loss(x,1):-1)
                .ThenByDescending(x=>stats.data[1].rows.ContainsKey(int.Parse(x))?stats.data[1].rows[int.Parse(x)][0]:-1)).ToList();
        }
        var page=act=="inspect"?ids.Skip(offset).Take(12).ToList():ids;
        bool more=act=="inspect" && offset+page.Count<ids.Count;
        string status=!found?"no_verified_return":(act=="route" || act=="compare") && shortest==null?"no_route":
            !needData?"requires_known_exit":waiting || gaps.Length>0 || dotGaps.Length>0 || !same || watch.ElapsedMilliseconds>=3000?"partial":"ok";
        if(!found) text.Add("Возврат не подтверждён. Проверь адрес выхода, обе стороны и закладки WH.");
        else if(!needData || notes.Contains("requires_known_exit")) text.Add("Нужен известный адрес выхода в обычный космос.");
        else if(status=="no_route") text.Add("Нет допустимого пути в заданных пределах. Проверь гейты и фильтр безопасности.");
        if(gaps.Length>0) text.Add("Пробелы ESI · "+string.Join(", ",gaps.Take(4).Select(Name))+" (всего "+gaps.Length+").");
        if(dotGaps.Length>0) text.Add("DOTLAN 3 ч · нет свежих данных для "+dotGaps.Length+" из "+ordinary.Count+". Оценка по ESI.");
        if(shortest!=null){
            var chosen=best??shortest;
            text.Add((best==null?"Без выбора победителя. Кратчайший":valid.Count==1?"Путь":"По максимумам потерь ESI")+" · "+string.Join(" → ",chosen.ids.Select(Name))+" (+"+(chosen.hops-shortest.hops)+" прыжков).");
            if(chosen.hops<=1) text.Add("Промежуточных систем нет.");
            else if(chosen.covered) text.Add("Максимумы за час без концов пути · капсулы "+chosen.pods+" ("+chosen.worstPods[0]+"), корабли "+chosen.ships+" ("+chosen.worstShips[0]+").");
        }
        if(act=="inspect" && needData){
            text.Add(Name(ids[0])+" · свежие данные ESI для "+(ordinary.Count-gaps.Length)+" из "+ordinary.Count+" систем. "+(more?"Продолжение с offset="+(offset+page.Count)+".":""));
            int n=int.Parse(ids[0]);
            if(stats.Covered(n,now)) text.Add("За час в системе · корабли "+Loss(ids[0],0)+", капсулы "+Loss(ids[0],1)+", прыжки "+stats.data[1].rows[n][0]+".");
        }
        if(act=="return" && found) text.Add("Путь к "+Name(Id(q["home"]))+" найден. "+(notes.Contains("polarization_unknown")?"Проверь состояние WH и поляризацию до перехода.":"Только гейты."));
        if(ordinary.Count>0 && stats.History(0,int.Parse(ordinary[0]),stats.data[0].updated).Count<7)
            text.Add("Для "+Name(ordinary[0])+" база потерь ещё собирается. Нужно 7 дней за тот же час UTC.");
        if(text.Count==0) text.Add("Проверь покрытие и допустимость указанных систем.");
        return new {content=new[]{new {type="text",text=string.Join("\n",text.Take(5))}},structuredContent=new {
            status,asOfUtc=Iso(now),sdeBuild=3857798,sources=stats.data.Select(x=>x.Source(now)).ToArray(),routes,
            systems=page.Select(ActivityRow).ToArray(),warnings=notes.Distinct().ToArray(),
            missing=new {esi=gaps.Take(act=="inspect"?12:ids.Count).Select(Name).ToArray(),esiTotal=gaps.Length,
                dotlan=dotGaps.Take(act=="inspect"?12:ids.Count).Select(Name).ToArray(),dotlanTotal=dotGaps.Length},
            returnPath=back,coverage=new {total=ids.Count,freshEsi=ordinary.Count-gaps.Length,offset,nextOffset=more?(int?)(offset+page.Count):null},
            endpoints=shortest!=null && same?new[]{Name(shortest.ids.First()),Name(shortest.ids.Last())}:null,
            ranking="intermediate max pod_kills, max ship_kills, gate hops",selectedIndex=best==null?(int?)null:plans.IndexOf(best)}};
    }
}
}
