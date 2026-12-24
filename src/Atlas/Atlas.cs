using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS {
partial class Chain {
    static readonly string[] categories={"WH","EXIT","BACK","PROXY","SAFE","RELIC","DATA","PING","OTHER"};
    static readonly string[] actions={"register","confirm","find","list","update","archive","reconcile","cleanup","expedition"};
    internal static object AtlasTool(){
        var str=new {type="string"};
        return new {name="atlas",description="Local bookmarks and expeditions. No game or network access. expedition op active/start/report/finish/list. Unique requestId for each write. register(system,category,label) reserves an ID and returns gameLabel. Save that label in EVE, then confirm(bookmarkId,system,gameLabel) only after seeing it in Locations. BACK can be registered before scanning. Omit signature and edgeId until identified. Use update with signature later, optionally changing OTHER to BACK. WH, EXIT and PROXY require signature. Link by edgeId or pass the ID as wormhole_chain bookmarkRef. reconcile(system,visible) takes exact labels from a visible subset, never infers deletion. cleanup only suggests review. archive changes SQLite only.",
            inputSchema=new {type="object",additionalProperties=false,required=new[]{"action"},properties=new {
                action=new {type="string",@enum=actions},op=new {type="string",@enum=new[]{"start","active","report","finish","list"}},
                system=new {anyOf=new[]{new {type="integer"},new {type="string"}}},category=new {type="string",@enum=categories},
                label=str,gameLabel=str,title=str,requestId=str,bookmarkId=str,expeditionId=str,edgeId=str,signature=str,
                type=str,destinationClass=str,notes=str,reason=str,observedAt=str,includeArchived=new {type="boolean"},
                offset=new {type="integer",minimum=0},limit=new {type="integer",minimum=1,maximum=100},
                visible=new {type="array",items=str,maxItems=200}
            }}};
    }

    sealed class Catalog {
        public readonly Dictionary<string,Map> marks=new Dictionary<string,Map>();
        public readonly Dictionary<string,Map> trips=new Dictionary<string,Map>();
        public readonly List<Map> events=new List<Map>();
        public string active;
        public void Apply(Map ev){
            events.Add(ev);
            foreach(Map b in (object[])ev["changes"]) marks[b.Str("bookmarkId")]=b;
            if(ev.Get("trip")==null) return;
            var trip=ev["trip"].AsMap();
            var id=trip.Str("expeditionId");
            trips[id]=trip; active=trip.Get("finishedAt")==null?id:null;
        }
    }
    Catalog ReadAtlas(){
        var a=new Catalog();
        foreach(var ev in db.Run("select hex(data) from atlas_events order by rowid")) a.Apply(ev);
        return a;
    }
    void Append(Catalog a,string key,Map request,List<Map> changes,Map trip){
        var ev=new Map{{"at",Iso(now)},{"request",request},{"key",key},{"changes",changes.ToArray()},
            {"trip",trip},{"expeditionId",trip==null?a.active:trip["expeditionId"]}};
        db.Run("insert into atlas_events values("+Store.Literal(key)+","+Store.Literal(Json.Encode(ev))+")");
        a.Apply(ev);
    }
    static bool Archived(Map b){return b.Get("archivedAt")!=null;}
    static bool Confirmed(Map b){return !Archived(b) && b.Get("lastVerifiedAt")!=null;}
    static bool MatchesSide(Map b,Map side){
        return side!=null && b.Get("signature")!=null && Equals(b["systemId"],side["systemId"]) && Equals(b["signature"],side["signature"]);
    }
    // Project the current catalog onto the WH graph without rewriting original observations.
    void BindAtlas(Map e,Catalog a,bool writing){
        var changes=new List<Map>();
        string edge=e.Str("edgeId");
        foreach(string k in new[]{"from","to"}){
            if(e.Get(k)==null) continue;
            var side=new Map(e[k].AsMap());e[k]=side;
            string code=(string)side.Get("bookmarkRef");
            if(code!=null && code.Contains(" ")){
                string prefix=code.Split(' ')[0];
                if(a.marks.ContainsKey(prefix)) code=prefix;
            }
            var linked=a.marks.Values.FirstOrDefault(b=>!Archived(b) && Equals(b.Get("edgeId"),edge) && MatchesSide(b,side));
            Map bmark=null;
            if(code!=null && Regex.IsMatch(code,@"^A[0-9]{3,}$") && (writing || a.marks.ContainsKey(code))){
                if(!a.marks.TryGetValue(code,out bmark) || !MatchesSide(bmark,side) ||
                    bmark.Get("edgeId")!=null && !Equals(bmark["edgeId"],edge)){
                    if(writing) throw new ArgumentException("atlas_reference_mismatch");
                    side["bookmarkRef"]=null;side["atlasStatus"]="mismatch";continue;
                }
                if(writing && bmark.Get("edgeId")==null){
                    if(Archived(bmark) || linked!=null) throw new ArgumentException("atlas_link_conflict");
                    bmark=new Map(bmark);bmark["edgeId"]=edge;changes.Add(bmark);
                }
            }
            if(linked!=null) bmark=linked;
            if(bmark==null) continue;
            side["atlasId"]=bmark["bookmarkId"];
            side["atlasStatus"]=Confirmed(bmark)?"confirmed":Archived(bmark)?"archived":"unconfirmed";
            side["bookmarkRef"]=writing || Confirmed(bmark)?bmark["bookmarkId"]:null;
            side["gameLabel"]=bmark["gameLabel"];
        }
        if(changes.Count>0) Append(a,"wh/"+e.Str("observationId"),new Map{{"action","link"},{"edgeId",edge}},changes,null);
    }
    static string Clean(Map q,string key){
        string value=q.Str(key).Trim();
        if(value.Any(char.IsControl)) throw new ArgumentException("invalid_text");
        return value;
    }
    static void Note(Map q,Map row){
        if(!q.ContainsKey("notes")) return;
        string notes=q.Get("notes") as string;
        if(notes==null || notes.Length>1200) throw new ArgumentException("invalid_notes");
        row["notes"]=notes;
    }
    static void SetLabel(Map row,string label){
        string full=row["bookmarkId"]+" "+label;
        if(full.Length>64) throw new ArgumentException("label_too_long");
        if(!Equals(row.Get("gameLabel"),full)) row["lastVerifiedAt"]=null;
        row["gameLabel"]=full;
    }
    void Link(Map b,Catalog a,string edge,List<Map> log){
        if(b.Get("signature")==null) throw new ArgumentException("signature_required_for_link");
        var e=log.LastOrDefault(x=>x.Str("edgeId")==edge);
        if(e==null || e.Str("status")=="closed") throw new ArgumentException("edge_not_open");
        if(b.Get("edgeId")!=null && !Equals(b["edgeId"],edge)) throw new ArgumentException("edge_already_bound");
        if(!MatchesSide(b,e["from"].AsMap()) && !MatchesSide(b,e.Get("to") as Map)) throw new ArgumentException("atlas_reference_mismatch");
        if(a.marks.Values.Any(x=>!Archived(x) && Equals(x.Get("edgeId"),edge) && MatchesSide(b,x) && !Equals(b["bookmarkId"],x["bookmarkId"])))
            throw new ArgumentException("atlas_link_conflict");
        b["edgeId"]=edge;
    }
    string SystemOf(Map q){return Id(q.Get("system"));}
    void Verify(Map b,string id,string label,DateTime at){
        if(!Equals(b["gameLabel"],label) || b["systemId"].ToString()!=id) throw new ArgumentException("label_or_system_mismatch");
        if(b.Get("lastVerifiedAt")!=null && Date(b["lastVerifiedAt"])>at) throw new ArgumentException("older_confirmation");
        b["lastVerifiedAt"]=Iso(at);
    }
    static string NextAtlasCode(Catalog a,List<Map> log){
        int next=a.marks.Count+1;
        string code;
        do{code="A"+(next++).ToString("D3");}
        while(a.marks.ContainsKey(code) || log.Any(e=>new[]{"from","to"}.Any(k=>e.Get(k)!=null && Convert.ToString(e[k].AsMap()["bookmarkRef"]).Split(' ')[0]==code)));
        return code;
    }
    object AtlasTransaction(Map q,Catalog a,List<Map> log,string action,string op){
        string key="pilot/"+Clean(q,"requestId");
        var prior=a.events.FirstOrDefault(ev=>ev.Str("key")==key);
        if(prior!=null){
            if(Canonical(prior["request"])!=Canonical(q)) throw new ArgumentException("request_id_conflict");
            var latest=((object[])prior["changes"]).Cast<Map>().Select(b=>a.marks[b.Str("bookmarkId")]).ToList();
            var oldTrip=prior.Get("trip") as Map;
            return AtlasResult(a,latest,oldTrip==null?null:a.trips[oldTrip.Str("expeditionId")],log,true,null);
        }
        var changes=new List<Map>();Map trip=null;
        object reconciliation=null;
        var at=q.ContainsKey("observedAt")?Date(q["observedAt"]):now;
        if(at>now.AddSeconds(2)) throw new ArgumentException("future_observation");
        if(action=="expedition"){
            if(op=="start"){
                q.Only("action op requestId title notes");
                if(a.active!=null) throw new ArgumentException("expedition_already_active");
                trip=new Map{{"expeditionId","EXP-"+(a.trips.Count+1).ToString("D4")},{"title",Clean(q,"title")},{"startedAt",Iso(now)}};
            }else{
                q.Only("action op requestId expeditionId notes");
                if(a.active==null || q.Str("expeditionId")!=a.active) throw new ArgumentException("active_expedition_mismatch");
                trip=new Map(a.trips[a.active]);trip["finishedAt"]=Iso(now);
                if(q.ContainsKey("notes")) trip["openingNotes"]=trip.Get("notes");
            }
            Note(q,trip);
        }else if(action=="register"){
            q.Only("action requestId system category label signature edgeId type destinationClass notes");
            var id=SystemOf(q);var category=q.Str("category");
            if(!categories.Contains(category)) throw new ArgumentException("invalid_category");
            string code=NextAtlasCode(a,log);
            var b=new Map{{"bookmarkId",code},{"systemId",int.Parse(id)},{"system",Name(id)},{"category",category},
                {"createdAt",Iso(now)},{"lastVerifiedAt",null},{"expeditionId",a.active}};
            SetLabel(b,Clean(q,"label"));Note(q,b);
            if(category=="BACK" && (q.Get("signature")==null || Equals(q["signature"],""))) b["signature"]=null;
            else if(q.ContainsKey("signature") || new[]{"WH","EXIT","PROXY"}.Contains(category)) b["signature"]=Sig(q.Str("signature"));
            foreach(var field in new[]{"type","destinationClass"}) if(q.ContainsKey(field)) b[field]=Clean(q,field);
            if(q.ContainsKey("edgeId")) Link(b,a,q.Str("edgeId"),log);
            changes.Add(b);
        }else if(action=="reconcile"){
            q.Only("action requestId system visible observedAt");
            string id=SystemOf(q);
            var visible=q.Get("visible") as object[];
            if(visible==null || visible.Length>200 || visible.Any(v=>!(v is string) || ((string)v).Length>256)) throw new ArgumentException("invalid_visible");
            var unknown=new List<string>();var mismatches=new List<string>();
            var labels=visible.Cast<string>().Select(x=>x.Trim()).Distinct().ToList();
            foreach(var label in labels){
                var code=label.Split(' ')[0];Map existing;
                if(!a.marks.TryGetValue(code,out existing)){unknown.Add(label);continue;}
                if(Archived(existing) || !Equals(existing["gameLabel"],label) || existing["systemId"].ToString()!=id ||
                    labels.Count(x=>x.Split(' ')[0]==code)!=1){mismatches.Add(label);continue;}
                var b=new Map(existing);Verify(b,id,label,at);changes.Add(b);
            }
            var seen=new HashSet<string>(changes.Select(x=>x.Str("bookmarkId")));
            reconciliation=new {unregistered=unknown,mismatches,notSeen=a.marks.Values.Where(x=>!Archived(x) && x["systemId"].ToString()==id && !seen.Contains(x.Str("bookmarkId"))).Select(x=>x["bookmarkId"]).ToArray()};
        }else{
            Map current;
            if(!a.marks.TryGetValue(q.Str("bookmarkId"),out current) || Archived(current)) throw new ArgumentException("unknown_or_archived");
            var b=new Map(current);
            if(action=="confirm"){
                q.Only("action requestId bookmarkId system gameLabel observedAt");
                Verify(b,SystemOf(q),Clean(q,"gameLabel"),at);
            }else if(action=="archive"){
                q.Only("action requestId bookmarkId reason");
                b["archivedAt"]=Iso(now);b["reason"]=Clean(q,"reason");
            }else{
                q.Only("action requestId bookmarkId label edgeId notes type destinationClass category signature");
                if(q.ContainsKey("category") && !Equals(q["category"],b["category"])){
                    if(b.Str("category")!="OTHER" || q.Str("category")!="BACK" || b.Get("edgeId")!=null)
                        throw new ArgumentException("invalid_category_change");
                    b["category"]="BACK";
                }
                if(q.ContainsKey("signature")){
                    var sig=Sig(q.Str("signature"));
                    if(b.Get("signature")!=null && !Equals(b["signature"],sig)) throw new ArgumentException("signature_conflict");
                    if(b.Get("signature")==null && b.Str("category")!="BACK") throw new ArgumentException("invalid_category");
                    b["signature"]=sig;
                }
                if(q.ContainsKey("label")) SetLabel(b,Clean(q,"label"));
                if(q.ContainsKey("edgeId")) Link(b,a,q.Str("edgeId"),log);
                foreach(var field in new[]{"type","destinationClass"}) if(q.ContainsKey(field)) b[field]=Clean(q,field);
                Note(q,b);
            }
            changes.Add(b);
        }
        Append(a,key,q,changes,trip);
        return AtlasResult(a,changes,trip,log,false,reconciliation);
    }
}
}
