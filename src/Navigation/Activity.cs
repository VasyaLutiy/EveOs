using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using System.Text;
using System.Globalization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS {
sealed class Snapshot {
    internal string key,error,tag;
    internal DateTime fetched,updated,expires,retry;
    internal Dictionary<int,int[]> rows=new Dictionary<int,int[]>();
    internal string State(DateTime clock) {
        if(fetched==default(DateTime)) return "unavailable";
        if(updated==default(DateTime)) return "unknown";
        if(clock>=expires || updated>clock.AddMinutes(2) || updated.AddMinutes(key.StartsWith("dot")?65:90)<=clock) return "stale";
        return "fresh";
    }
    internal static string Stamp(DateTime d){return d==default(DateTime)?null:d.ToString("o");}
    internal object Source(DateTime clock){
        return new {provider=key,windowHours=key.StartsWith("dot")?3:1,state=State(clock),error,
            fetchedAt=Stamp(fetched),updatedAt=Stamp(updated),expiresAt=Stamp(expires),retryAt=Stamp(retry),count=rows.Count};
    }
    internal Map Pack(){
        return new Map{{"key",key},{"tag",tag},{"f",fetched.Ticks},{"u",updated.Ticks},{"e",expires.Ticks},{"r",retry.Ticks},{"error",error},
            {"rows",rows.Select(x=>new[]{x.Key}.Concat(x.Value).ToArray()).ToArray()}};
    }
    internal static Snapshot Unpack(Map m){
        Func<string,DateTime> dt=k=>new DateTime(Convert.ToInt64(m[k]),DateTimeKind.Utc);
        var s=new Snapshot{key=m.Str("key"),tag=(string)m["tag"],error=(string)m["error"],fetched=dt("f"),updated=dt("u"),expires=dt("e"),retry=dt("r")};
        foreach(object[] row in (object[])m["rows"]) s.rows.Add((int)row[0],row.Skip(1).Cast<int>().ToArray());
        return s;
    }
    internal Snapshot Copy(){return (Snapshot)MemberwiseClone();}
}

partial class Activity {
    internal static readonly string[] Keys={"esi_kills","esi_jumps","dotlan_kills","dotlan_jumps"};
    internal static readonly string[][] Names={new[]{"ship_kills","pod_kills","npc_kills"},new[]{"ship_jumps"},new[]{"kills"},new[]{"jumps"}};
    internal readonly Snapshot[] data=Keys.Select(k=>new Snapshot{key=k}).ToArray();
    readonly string root;
    Store store;
    readonly Task<Snapshot>[] pending=new Task<Snapshot>[2];
    internal Func<HttpRequestMessage,Task<HttpResponseMessage>> send;
    internal Activity(string path){root=path;}
    void Open(){
        if(store!=null) return;
        store=new Store(root==null?":memory:":Path.Combine(root,"activity.sqlite"));
        store.Run("create table if not exists samples(src integer,sys integer,h integer,d integer,stamp integer,a integer,b integer,c integer,primary key(src,sys,h,d)) without rowid");
        foreach(Map m in store.Run("select hex(data) from cache")){
            var s=Snapshot.Unpack(m); data[Array.IndexOf(Keys,s.key)]=s;
        }
    }
    static int Day(DateTime time){return (int)(time.Date.Ticks/TimeSpan.TicksPerDay);}
    internal void Save(int index,Snapshot s,DateTime clock){
        Open();
        store.Run("begin immediate");
        try{
            if(index<2) store.Save(true,s.key,s.Pack());
            if(s.State(clock)=="fresh" && (index>=2 || data[index].updated!=s.updated || data[index].fetched==default(DateTime))){
                int day=Day(s.updated), hour=s.updated.Hour;
                var sql=new StringBuilder();
                foreach(var r in s.rows){
                    if(sql.Length==0) sql.Append("insert into samples values ");
                    else sql.Append(",");
                    sql.AppendFormat(CultureInfo.InvariantCulture,"({0},{1},{2},{3},{4},{5},{6},{7})",index,r.Key,hour,day,s.updated.Ticks,r.Value[0],r.Value.ElementAtOrDefault(1),r.Value.ElementAtOrDefault(2));
                    if(sql.Length>28000){Upsert(sql);sql.Clear();}
                }
                if(sql.Length>0) Upsert(sql);
                store.Run("delete from samples where d<"+(Day(clock)-29));
            }
            store.Run("commit"); data[index]=s;
        }catch{store.Run("rollback");throw;}
    }
    void Upsert(StringBuilder sql){
        store.Run(sql+" on conflict(src,sys,h,d) do update set stamp=excluded.stamp,a=excluded.a,b=excluded.b,c=excluded.c where excluded.stamp>samples.stamp");
    }
    internal List<Map> History(int index,int system,DateTime when){
        if(store==null || when==default(DateTime)) return new List<Map>();
        return store.Run("select hex('{\"a\":'||a||',\"b\":'||b||',\"c\":'||c||'}') from samples where src="+index+" and sys="+system+" and h="+when.Hour+" and d between "+(Day(when)-28)+" and "+(Day(when)-1));
    }
    internal static object Baseline(IEnumerable<int> sample,int? current){
        var x=sample.OrderBy(value=>value).ToArray(); int n=x.Length;
        double? median=n<7?(double?)null:((double)x[(n-1)/2]+x[n/2])/2;
        double? delta=current-median;
        return new {days=n,median,delta,absoluteDeviation=delta.HasValue?(double?)Math.Abs(delta.Value):null,
            increased=delta.HasValue?(bool?)(delta>0):null,note=n<7?"база ещё собирается":null};
    }
    async Task<Snapshot> Fetch(int index,Snapshot old){
        var s=old.Copy();
        var url="https://esi.evetech.net/latest/universe/system_"+(index==0?"kills":"jumps")+"/";
        s.retry=DateTime.UtcNow.AddMinutes(1);
        try{
            using(var req=new HttpRequestMessage(HttpMethod.Get,url)){
                req.Headers.UserAgent.ParseAdd("EveOS-Navigator/1.1");
                if(old.tag!=null) req.Headers.TryAddWithoutValidation("If-None-Match",old.tag);
                using(var r=await send(req).ConfigureAwait(false)){
                    var now=DateTime.UtcNow;
                    var retry=r.Headers.RetryAfter;
                    if(retry!=null) s.retry=retry.Date.HasValue?retry.Date.Value.UtcDateTime:now.Add(retry.Delta.Value);
                    if(!r.IsSuccessStatusCode && r.StatusCode!=HttpStatusCode.NotModified){
                        s.error="http_"+(int)r.StatusCode;return s;
                    }
                    var cc=r.Headers.CacheControl;
                    if(cc!=null && cc.NoStore) return new Snapshot{key=old.key,error="no_store",retry=s.retry};
                    if(r.StatusCode==HttpStatusCode.OK){
                        var values=Json.Parse(await r.Content.ReadAsStringAsync().ConfigureAwait(false)) as object[];
                        if(values==null || values.Length==0) throw new FormatException();
                        var parsed=new Dictionary<int,int[]>();
                        foreach(Map v in values) parsed.Add(v.Num("system_id",1,int.MaxValue),Names[index].Select(k=>v.Num(k,0,int.MaxValue)).ToArray());
                        s.rows=parsed;
                        s.updated=r.Content.Headers.LastModified.GetValueOrDefault().UtcDateTime;
                        s.tag=r.Headers.ETag==null?null:r.Headers.ETag.ToString();
                    }else if(r.StatusCode!=HttpStatusCode.NotModified || old.rows.Count==0) throw new FormatException();
                    s.fetched=now; s.error=null;
                    s.expires=cc!=null && cc.MaxAge.HasValue?now+cc.MaxAge.Value-(r.Headers.Age??TimeSpan.Zero):
                        r.Content!=null && r.Content.Headers.Expires.HasValue?r.Content.Headers.Expires.Value.UtcDateTime:now.AddMinutes(1);
                    if(cc!=null && cc.NoCache) s.expires=now;
                    s.retry=s.expires>now?s.expires:now.AddSeconds(30);
                }
            }
        }catch(TaskCanceledException){s.error="timeout";}
         catch(HttpRequestException){s.error="network";}
         catch(Exception){s.error="invalid_schema";}
        return s;
    }
    internal Activity Survey(){
        var copy=new Activity(root);
        for(int i=0;i<2;i++) copy.data[i]=data[i].Copy();
        return copy;
    }
    internal bool Update(int waitMs,bool persist=true){
        if(persist) Open();
        for(int i=0;i<2;i++){
            int k=i;
            if(pending[i]==null && data[i].retry<=DateTime.UtcNow)
                pending[i]=Task.Run(()=>Fetch(k,data[k]));
        }
        var tasks=pending.Where(t=>t!=null).Cast<Task>().ToArray();
        if(tasks.Length>0) Task.WaitAll(tasks,Math.Max(0,waitMs));
        for(int i=0;i<2;i++){
            if(pending[i]==null || !pending[i].IsCompleted) continue;
            if(persist) Save(i,pending[i].Result,DateTime.UtcNow);
            else data[i]=pending[i].Result;
            pending[i]=null;
        }
        return pending.Any(t=>t!=null);
    }
    internal bool Covered(int id,DateTime clock){
        return data.Take(2).All(s=>s.State(clock)=="fresh" && s.rows.ContainsKey(id));
    }
    internal Map Group(int id,int first,DateTime clock){
        var group=new Map();
        for(int i=first;i<first+2;i++){
            var snap=data[i];int[] v;
            var state=snap.State(clock);
            if(!snap.rows.TryGetValue(id,out v) && state!="unavailable") state="unknown";
            var history=History(i,id,snap.updated==default(DateTime)?clock:snap.updated);
            for(int j=0;j<Names[i].Length;j++){
                string column="abc"[j].ToString();
                int? value=v==null?(int?)null:v[j];
                group[Names[i][j]]=new {value,state,source=snap.key,windowHours=i<2?1:3,
                    fetchedAt=Snapshot.Stamp(snap.fetched),updatedAt=Snapshot.Stamp(snap.updated),
                    history=Baseline(history.Select(m=>(int)m[column]),state=="fresh"?value:null)};
            }
        }
        int[] losses,traffic;
        var a=data[first];var b=data[first+1];
        if(a.State(clock)=="fresh" && b.State(clock)=="fresh" && a.updated.Date==b.updated.Date && a.updated.Hour==b.updated.Hour &&
            a.rows.TryGetValue(id,out losses) && b.rows.TryGetValue(id,out traffic) && traffic[0]>0){
            var jumps=traffic[0];
            group["per1000"]=new {kills=losses[0],jumps,rate=Math.Round(losses[0]*1000.0/jumps,3),
                podKills=first==0?(int?)losses[1]:null,podRate=first==0?(double?)Math.Round(losses[1]*1000.0/jumps,3):null,
                lowTraffic=jumps<100,updateSkewSeconds=(int)Math.Abs((a.updated-b.updated).TotalSeconds)};
        }else group["per1000"]=null;
        return group;
    }
}
}
