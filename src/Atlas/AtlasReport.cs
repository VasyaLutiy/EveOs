using System;
using System.Linq;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS {
partial class Chain {
    static string MarkState(Map b,Map edge){
        if(Archived(b)) return "archived";
        if(edge!=null && edge.Str("status")=="closed") return "closed";
        return Confirmed(b)?"confirmed":"unconfirmed";
    }
    object AtlasResult(Catalog a,List<Map> rows,Map trip,List<Map> log,bool duplicate,object reconciliation,
                       int offset=0,int limit=25,bool report=false,object extra=null){
        if(trip!=null) rows=a.marks.Values.Where(b=>Equals(b.Get("expeditionId"),trip["expeditionId"])).OrderByDescending(b=>b.Str("createdAt")).ToList();
        var graph=Graph(log,a).Where(e=>e.Str("source")=="pilot").ToDictionary(e=>e.Str("edgeId"));
        var items=rows.Skip(offset).Take(limit).Select(b=>{
            var item=new Map(b);Map e=null;
            if(b.Get("edgeId")!=null) graph.TryGetValue(b.Str("edgeId"),out e);
            item["status"]=MarkState(b,e);
            item["gameConfirmed"]=Confirmed(b);
            item["signaturePending"]=b.Str("category")=="BACK" && b.Get("signature")==null;
            if(e!=null){
                item["edgeStatus"]=e["status"];item["conflict"]=e.Get("conflict")!=null;
                item["destination"]=MatchesSide(b,e["from"].AsMap())?e["to"]:e["from"];
                item["life"]=e.Get("life");item["mass"]=e.Get("mass");
                item["edgeCheckedAt"]=e.Get("checkedAt")??e["observedAt"];
            }
            return item;
        }).ToArray();
        var events=trip==null?new List<Map>():log.Where(e=>Equals(e.Get("expeditionId"),trip["expeditionId"])).ToList();
        var visited=events.SelectMany(e=>new[]{"from","to"}.Where(k=>e.Get(k)!=null).Select(k=>e[k].AsMap().Str("name"))).Concat(rows.Select(b=>b.Str("system"))).Distinct().ToArray();
        var summary=trip==null?null:new {systems=visited,observations=events.Count,edges=events.Select(e=>e["edgeId"]).Distinct().Count(),
            traversals=events.Count(e=>new[]{"traversal","jump"}.Contains(e["record"].AsMap().Get("evidence"))),
            closed=events.Count(e=>e.Str("status")=="closed"),
            recent=events.AsEnumerable().Reverse().Take(10).Select(e=>new {edgeId=e["edgeId"],observedAt=e["observedAt"],evidence=e["record"].AsMap().Get("evidence"),
                from=e["from"],to=e["to"],currentStatus=graph[e.Str("edgeId")]["status"]}).ToArray()};
        var labels=items.Take(4).Select(x=>x.Str("gameLabel")+" · "+x.Str("status"));
        string headline=trip!=null?trip["expeditionId"]+" · "+trip["title"]+(trip.Get("finishedAt")==null?" · открыта":" · завершена"):
            report?"Нет открытой экспедиции":"Atlas";
        string text=headline+" · закладок "+rows.Count+"."+(duplicate?" Повтор запроса.":"");
        if(items.Length>0) text+="\n"+string.Join("\n",labels);
        if(items.Any(x=>(bool)x["signaturePending"])) text+="\nBACK ждёт сигнатуру этой стороны. После скана добавь её через update.";
        if(reconciliation!=null) text+="\nОтсутствие в кадре не меняет статус.";
        return new {content=new[]{new {type="text",text}},structuredContent=new {asOfUtc=Iso(now),activeExpeditionId=a.active,
            expedition=trip,summary,bookmarks=items,total=rows.Count,offset,nextOffset=offset+items.Length<rows.Count?(int?)(offset+items.Length):null,
            duplicate,reconciliation,extra}};
    }
    object AtlasRead(Map q,Catalog a,List<Map> log,string action,string op){
        int offset=q.Num("offset",0,int.MaxValue,0),limit=q.Num("limit",1,100,25);
        Map trip=null;
        var rows=a.marks.Values.AsEnumerable();object extra=null;
        bool showArchived=(bool)(q.Get("includeArchived")??false);
        if(action=="expedition"){
            q.Only("action op expeditionId offset limit");
            if(op=="list"){
                var trips=a.trips.Values.OrderByDescending(t=>t.Str("startedAt")).ToList();
                extra=new {expeditions=trips.Skip(offset).Take(limit).ToArray(),total=trips.Count};
                rows=Enumerable.Empty<Map>();
            }else{
                var id=op=="active"?a.active:q.Str("expeditionId");
                if(id!=null && !a.trips.TryGetValue(id,out trip)) throw new ArgumentException("unknown_expedition");
                rows=rows.Where(x=>id!=null && Equals(x.Get("expeditionId"),id));
                showArchived=true;
            }
        }else{
            q.Only("action bookmarkId system signature category expeditionId edgeId includeArchived offset limit");
            if(q.ContainsKey("system")){
                var id=SystemOf(q);rows=rows.Where(b=>b["systemId"].ToString()==id);
            }
            foreach(string field in new[]{"bookmarkId","signature","category","expeditionId","edgeId"}){
                if(!q.ContainsKey(field)) continue;
                string value=q.Str(field);rows=rows.Where(b=>Equals(b.Get(field),value));
            }
            if(action=="cleanup"){
                var closed=new HashSet<string>(log.Where(e=>e.Str("status")=="closed").Select(e=>e.Str("edgeId")));
                rows=rows.Where(b=>!Archived(b) && closed.Contains((string)b.Get("edgeId")));
            }
            if(action=="find" && q.ContainsKey("bookmarkId")){
                showArchived=true;
                var history=a.events.Where(ev=>((object[])ev["changes"]).Cast<Map>().Any(b=>Equals(b["bookmarkId"],q["bookmarkId"]))).Reverse();
                extra=new {history=history.Take(25).Select(ev=>new {at=ev["at"],action=ev["request"].AsMap()["action"],
                    snapshot=((object[])ev["changes"]).Cast<Map>().First(x=>Equals(x["bookmarkId"],q["bookmarkId"]))}).ToArray(),historyTotal=history.Count()};
            }
        }
        if(!showArchived) rows=rows.Where(b=>!Archived(b));
        return AtlasResult(a,rows.OrderByDescending(x=>x.Str("createdAt")).ToList(),trip,log,false,null,offset,limit,op=="active",extra);
    }
    internal object Atlas(Map q){
        now=DateTime.UtcNow;
        var action=q.Str("action");
        if(!actions.Contains(action)) throw new ArgumentException("invalid_action");
        var op=action=="expedition"?q.Str("op","active"):"";
        if(action=="expedition" && !new[]{"start","active","report","finish","list"}.Contains(op)) throw new ArgumentException("invalid_op");
        bool write=action=="expedition"?op=="start" || op=="finish":!new[]{"list","find","cleanup"}.Contains(action);
        db.Run(write?"begin immediate":"begin");
        try{
            var a=ReadAtlas();
            var log=db.Run("select hex(data) from log order by rowid");
            var result=write?AtlasTransaction(q,a,log,action,op):AtlasRead(q,a,log,action,op);
            db.Run("commit");return result;
        }catch{db.Run("rollback");throw;}
    }
}
}
