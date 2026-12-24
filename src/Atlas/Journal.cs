using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS {
partial class Chain {
    string Id(object value){
        string key=Convert.ToString(value);
        if(key=="current") throw new ArgumentException("no_sso_supply_system");
        if(!systems.ContainsKey(key)) throw new ArgumentException("unknown_system");
        return systems[key]["systemId"].ToString();
    }
    static string Sig(string v){
        if(!Regex.IsMatch(v,@"\A[A-Z]{3}-[0-9]{3}\z")) throw new ArgumentException("invalid_signature");
        return v;
    }
    Map End(string id,string sig,string type,string mark){
        return new Map{{"systemId",int.Parse(id)},{"name",systems[id]["name"]},{"class",systems[id]["class"]},{"signature",sig},{"type",type},{"bookmarkRef",mark}};
    }
    Map Side(Map v,Map old,string type,object mark){
        v.Only("system signature type bookmarkRef");
        string id=Id(v.Get("system"));
        if(old==null) old=new Map();
        string sig=v.Get("signature")==null?(string)old.Get("signature"):Sig(v.Str("signature"));
        type=(string)v.Get("type")??type??(string)old.Get("type");
        if(type!=null && !Regex.IsMatch(type,"^[A-Z][0-9]{3}$")) throw new ArgumentException("invalid_type");
        if(old.Get("systemId")!=null && (Id(old["systemId"])!=id || old.Get("signature")!=null && sig!=(string)old["signature"] || old.Get("type")!=null && type!=(string)old["type"])) throw new ArgumentException("edge_conflict");
        var bookmark=(string)(v.Get("bookmarkRef")??mark??old.Get("bookmarkRef"));
        if(bookmark!=null && (bookmark.Length>256 || string.IsNullOrWhiteSpace(bookmark))) throw new ArgumentException("invalid_bookmark");
        return End(id,sig,type,bookmark);
    }
    static string Dest(string type){return type=="B274"?"hs":type=="O477"?"c3":null;}
    static string Canonical(object value){
        var m=value as Map;
        return m==null?Json.Encode(value):"{"+string.Join(",",m.Keys.OrderBy(k=>k,StringComparer.Ordinal).Select(k=>Json.Encode(k)+":"+Canonical(m[k])))+"}";
    }
    Map Write(Map q,bool close,List<Map> history) {
        var oid=q.Str("observationId");
        var prior=history.Find(e=>e.Str("observationId")==oid);
        if(prior!=null){
            if(Canonical(prior["record"])!=Canonical(q)) throw new ArgumentException("observation_id_conflict");
            return history.Last(e=>e.Str("edgeId")==prior.Str("edgeId"));
        }
        var at=Date(q.Get("observedAt"));
        if(at>now.AddSeconds(2)) throw new ArgumentException("future_observation");
        var key=close || q.ContainsKey("edgeId")?q.Str("edgeId"):Guid.NewGuid().ToString("N");
        var old=history.LastOrDefault(e=>e.Str("edgeId")==key);
        if(old==null && (close || q.ContainsKey("edgeId"))) throw new ArgumentException("unknown_edge");
        if(old!=null && (old.Str("status")=="closed" || at<Date(old["observedAt"]))) throw new ArgumentException("closed_or_older");
        var m=old==null?new Map():new Map(old);
        m["previousStatus"]=m.Get("status"); m["observationId"]=oid; m["record"]=q;
        m["observedAt"]=Iso(at); m["edgeId"]=key; m["source"]="pilot";
        if(close){
            m["reason"]=q.Str("reason"); m["status"]="closed";
        }else{
            string evidence=q.Str("evidence");
            if(!new[]{"probe","probe_scanner","show_info","bookmark","traversal","jump","reported"}.Contains(evidence)) throw new ArgumentException("invalid_evidence");
            bool jumped=evidence=="traversal" || evidence=="jump";
            var a=q.Get("from").AsMap(); var b=q.ContainsKey("to")?q["to"].AsMap():null;
            foreach(var field in new[]{"life","mass","showInfo","lifeInterval","massInterval","destinationClass"})
                if(q.ContainsKey(field) && (!(q[field] is string) || ((string)q[field]).Length>2048)) throw new ArgumentException("invalid_observation");
            var left=m.Get("from") as Map; var right=m.Get("to") as Map;
            if(right!=null && Id(a.Get("system"))==Id(right["systemId"])){
                var temp=left; left=right; right=temp;
                m["destinationClass"]=null;
            }
            var marks=q.ContainsKey("bookmarks")?q["bookmarks"].AsMap():new Map();
            marks.Only("from to");
            left=Side(a,left,(string)q.Get("type"),marks.Get("from"));
            if(b!=null) right=Side(b,right,null,marks.Get("to"));
            else if(marks.Get("to")!=null && right!=null) right=Side(new Map{{"system",right["systemId"]}},right,null,marks["to"]);
            else if(marks.Get("to")!=null) throw new ArgumentException("missing_destination");
            if(left["signature"]==null || right!=null && Id(left["systemId"])==Id(right["systemId"])) throw new ArgumentException("invalid_endpoints");
            bool linked=right!=null && right["signature"]!=null;
            if(jumped && b==null) throw new ArgumentException("jump_requires_destination");
            m["from"]=left; m["to"]=right;
            m["destinationClass"]=q.Get("destinationClass")??m.Get("destinationClass")??Dest((string)left["type"]);
            foreach(var field in new[]{"life","mass","showInfo","lifeInterval","massInterval"})
                if(q.ContainsKey(field)) m[field]=q[field];
            if(jumped) m["crossedAt"]=Iso(at);
            if(evidence!="bookmark" && evidence!="reported")
                m["checkedAt"]=Iso(at);
            else if(m.Get("checkedAt")==null) m["checkedAt"]=Iso(at);
            m["status"]=linked && m.Get("crossedAt")!=null?"verified":linked && evidence=="reported"?"reported":"partial";
        }
        var atlas=ReadAtlas();
        m["expeditionId"]=atlas.active;
        if(!close) BindAtlas(m,atlas,true);
        db.Save(false,oid,m);
        history.Add(m);
        return m;
    }
    IEnumerable<Map> Public(){
        Map source;
        if(!cache.TryGetValue("signatures",out source) || source.Get("data")==null) yield break;
        foreach(Map s in (object[])source["data"]){
            if(Date(s["expires_at"])<=now) continue;
            bool outward=(bool)s["wh_exits_outward"];
            yield return new Map{{"edgeId","scout-"+s["id"]},{"source","scout"},{"status",Stale(source)?"stale":"reported"},
                {"observedAt",s["updated_at"]},{"expiresAt",s["expires_at"]},{"wh_exits_outward",outward},
                {"from",End(Id(s["out_system_id"]),s.Str("out_signature"),outward?s.Str("wh_type"):"K162",null)},
                {"to",End(Id(s["in_system_id"]),s.Str("in_signature"),outward?"K162":s.Str("wh_type"),null)}};
        }
    }
    static bool Unsafe(Map e){
        return Regex.IsMatch(Convert.ToString(e.Get("life")),"eol|end.*life|critical|конец|истека|заканч",RegexOptions.IgnoreCase) ||
               Regex.IsMatch(Convert.ToString(e.Get("mass")),"crit|крит",RegexOptions.IgnoreCase);
    }
    static string Endpoint(Map side){return side==null || side.Get("signature")==null?null:side["systemId"]+"/"+side["signature"];}
    List<Map> Graph(List<Map> history,Catalog catalog=null){
        var edges=history.GroupBy(e=>e.Str("edgeId")).Select(g=>new Map(g.Last())).Concat(Public()).ToList();
        var atlas=catalog??ReadAtlas();
        var known=new Dictionary<string,Map>();
        foreach(var e in edges){
            e.Remove("record");
            if(e.Str("source")=="pilot") BindAtlas(e,atlas,false);
            if(e.Str("status")=="closed") continue;
            var a=e["from"].AsMap(); var b=e.Get("to") as Map;
            if(now-Date(e.Get("checkedAt")??e["observedAt"])>=TimeSpan.FromMinutes(ttl)) e["status"]="stale";
            if(e.Str("status")=="stale") continue;
            if(b!=null && new[]{e.Get("destinationClass"),Dest((string)a["type"])}.Any(x=>x!=null && !string.Equals((string)x,b.Str("class"),StringComparison.OrdinalIgnoreCase)) ||
                b!=null && Dest((string)b["type"])!=null && Dest((string)b["type"])!=a.Str("class")) e["conflict"]=true;
            foreach(var side in new[]{a,b}){
                var k=Endpoint(side);
                if(k==null) continue;
                Map other;
                if(known.TryGetValue(k,out other)){
                    var otherEnd=Endpoint(other["from"].AsMap())==k?other.Get("to") as Map:other["from"].AsMap();
                    var opposite=side==a?b:a;
                    var sameSide=Endpoint(other["from"].AsMap())==k?other["from"].AsMap():other["to"].AsMap();
                    if(Endpoint(otherEnd)!=Endpoint(opposite) || other.Str("source")==e.Str("source") || Unsafe(other) || Unsafe(e)
                        || sameSide["type"]!=null && side["type"]!=null && !Equals(sameSide["type"],side["type"]))
                        other["conflict"]=e["conflict"]=true;
                    else e["duplicateReport"]=true;
                }else known[k]=e;
            }
        }
        return edges;
    }
}
}
