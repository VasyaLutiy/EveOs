using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS {
partial class Chain {
    readonly Dictionary<string,Map> systems=new Dictionary<string,Map>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,List<string>> gates=new Dictionary<string,List<string>>();
    readonly Dictionary<string,Map> cache=new Dictionary<string,Map>();
    readonly Store db;
    readonly int ttl;
    static readonly HttpClient client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}) {
        Timeout=TimeSpan.FromSeconds(5), MaxResponseContentBufferSize=5000000
    };
    internal Func<HttpRequestMessage,Task<HttpResponseMessage>> send=client.SendAsync;
    internal DateTime now;
    static string Iso(DateTime t){return t.ToString("o",CultureInfo.InvariantCulture);}
    static DateTime Date(object v) {
        string s=v as string;
        DateTime d;
        if(s==null || !s.EndsWith("Z") || !DateTime.TryParseExact(s,new[]{"yyyy-MM-dd'T'HH:mm:ss'Z'","yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"},CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out d))
            throw new ArgumentException("invalid_utc");
        return d;
    }
    public Chain(Store store,int minutes,string[] lines) {
        db=store; ttl=minutes;
        db.Run("create table if not exists atlas_events(request blob primary key,data blob not null)");
        foreach(var line in lines){
            var p=line.Split('\t');
            if(p.Length==2){
                if(!gates.ContainsKey(p[0])) gates[p[0]]=new List<string>();
                gates[p[0]].Add(p[1]); continue;
            }
            systems[p[0]]=systems[p[1]]=new Map{{"systemId",int.Parse(p[0])},{"name",p[1]},{"region",p[2]},{"class",p[3]},{"security",double.Parse(p[4],CultureInfo.InvariantCulture)}};
        }
        foreach(var m in db.Run("select hex(data) from cache")) cache[m.Str("provider")]=m;
        if(cache.ContainsKey("systems") && cache["systems"].Get("data")!=null) ApplySystems((object[])cache["systems"]["data"]);
    }
    void ApplySystems(object[] rows) {
        foreach(Map s in rows){
            string id=s["system_id"].ToString();
            var canonical=systems.ContainsKey(id)?systems[id].Str("name"):s.Str("system_name");
            systems[id]=systems[canonical]=systems[s.Str("system_name")]=new Map{{"systemId",s["system_id"]},{"name",canonical},{"region",s["region_name"]},{"class",s["system_class"]},{"security",s["security_status"]}};
        }
    }
    object[] Validate(string name,string json){
        var rows=Json.Parse(json) as object[];
        if(rows==null) throw new FormatException();
        var ids=new HashSet<string>();
        var list=new List<object>();
        foreach(Map s in rows){
            if(name=="systems"){
                var id=s.Num("system_id",1,int.MaxValue).ToString();
                var sec=s.Get("security_status");
                if(!(sec is int || sec is decimal || sec is double) || !ids.Add(id) || (systems.ContainsKey(s.Str("system_name")) && Id(s["system_name"])!=id)) throw new FormatException();
                s.Str("region_name"); s.Str("system_name"); s.Str("system_class");
            } else {
                if(!(bool)s["completed"]) continue;
                if(s.Str("signature_type")!="wormhole") continue;
                var a=Id(s["out_system_id"]); var b=Id(s["in_system_id"]);
                if(a==b || !(s["wh_exits_outward"] is bool) || !ids.Add(s.Str("id"))) throw new FormatException();
                s.Str("wh_type"); Sig(s.Str("out_signature")); Sig(s.Str("in_signature"));
                if(Date(s["expires_at"])<=Date(s["updated_at"])) continue;
            }
            list.Add(s);
        }
        if(name=="systems" && (!ids.Contains("31000421") || ids.Count<7000)) throw new FormatException();
        return list.ToArray();
    }
    async Task<Map> Fetch(string name) {
        Map old;
        if(!cache.TryGetValue(name,out old)) old=new Map{{"provider",name}};
        if(old.Get("retry")!=null && Date(old["retry"])>now) return old;
        var m=new Map(old);
        m["retry"]=Iso(now.AddSeconds(30));
        try {
            using(var req=new HttpRequestMessage(HttpMethod.Get,"https://api.eve-scout.com/v2/public/"+name)){
                req.Headers.UserAgent.ParseAdd("EveOS-Navigator/1.0");
                if(old.Get("etag")!=null) req.Headers.TryAddWithoutValidation("If-None-Match",(string)old["etag"]);
                using(var r=await send(req)){
                    var retry=r.Headers.RetryAfter;
                    if(retry!=null) m["retry"]=Iso(retry.Date.HasValue?retry.Date.Value.UtcDateTime:now.Add(retry.Delta.Value));
                    if(r.StatusCode!=HttpStatusCode.NotModified && r.StatusCode!=HttpStatusCode.OK || r.StatusCode==HttpStatusCode.NotModified && old.Get("data")==null){
                        m["error"]="http_"+(int)r.StatusCode; return m;
                    }
                    var cc=r.Headers.CacheControl;
                    if(cc!=null && cc.NoStore) return new Map{{"provider",name},{"error","no_store"}};
                    var data=r.StatusCode==HttpStatusCode.OK?Validate(name,await r.Content.ReadAsStringAsync()):(object[])old["data"];
                    var life=cc!=null && cc.MaxAge.HasValue?cc.MaxAge.Value:TimeSpan.FromMinutes(5);
                    var until=now+life-(r.Headers.Age??TimeSpan.Zero);
                    if((cc==null || !cc.MaxAge.HasValue) && r.Content!=null && r.Content.Headers.Expires.HasValue) until=r.Content.Headers.Expires.Value.UtcDateTime;
                    if(cc!=null && cc.NoCache) until=now;
                    m["data"]=data; m["fetchedAt"]=Iso(now); m["error"]=null;
                    m["etag"]=r.Headers.ETag!=null?r.Headers.ETag.ToString():r.StatusCode==HttpStatusCode.NotModified?old.Get("etag"):null;
                    m["retry"]=m["validUntil"]=Iso(until);
                    if(name=="signatures") m["updatedAt"]=data.Cast<Map>().Select(s=>s.Str("updated_at")).OrderByDescending(x=>x).FirstOrDefault();
                }
            }
        } catch(TaskCanceledException){m["error"]="timeout";}
          catch(HttpRequestException){m["error"]="network";}
          catch(Exception){m["error"]="invalid_schema";}
        return m;
    }
    internal void Refresh(){
        var results=Task.WhenAll(Fetch("systems"),Fetch("signatures")).GetAwaiter().GetResult();
        foreach(var m in results){
            string key=m.Str("provider");
            if(cache.ContainsKey(key) && cache[key]==m) continue;
            db.Save(true,key,m); cache[key]=m;
            if(key=="systems" && m.Get("data")!=null) ApplySystems((object[])m["data"]);
        }
    }
    bool Stale(Map s){return s.Get("error")!=null || s.Get("validUntil")==null || Date(s["validUntil"])<=now;}
    object Source(string name) {
        Map s;
        if(!cache.TryGetValue(name,out s)) s=new Map{{"error","not_fetched"}};
        return new {provider=name,fetchedAt=s.Get("fetchedAt"),updatedAt=s.Get("updatedAt"),stale=Stale(s),error=s.Get("error"),
            ageSeconds=s.Get("fetchedAt")==null?(int?)null:(int)(now-Date(s["fetchedAt"])).TotalSeconds,
            count=s.Get("data")==null?(int?)null:((object[])s["data"]).Length,retryAt=s.Get("retry")};
    }
}
}
