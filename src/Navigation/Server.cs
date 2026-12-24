using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Net;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS {
partial class Chain {
    static object[] Statics(string id){
        if(id!="31000421") return new object[0];
        return new[]{"B274","O477"}.Select(t=>(object)new {type=t,status="expected",destinationClass=Dest(t),
            maxLifeHours=t=="B274"?24:16,maxMassKg=2000000000,maxJumpKg=375000000,version="2026-12-19",
            source="https://www.ellatha.com/eve/WormholeSystemview.asp?key=152433",attributes="https://wiki.eveuniversity.org/Wormhole_attributes"}).ToArray();
    }
    public object Call(Map q){
        now=DateTime.UtcNow; truncated=false;
        var action=q.Str("action");
        bool write=action=="close" || action=="observe";
        switch(action){
            case "refresh":
                q.Only("action provider");
                if(!new[]{"scout","all"}.Contains(q.Str("provider","all"))) throw new ArgumentException("invalid_provider");
                Refresh(); now=DateTime.UtcNow; break;
            case "inspect":q.Only("action system depth"); break;
            case "route":q.Only("action system target maxWhHops maxGateHops returnTo allowReported"); break;
            case "observe":q.Only("action observationId observedAt edgeId from to evidence destinationClass type life mass bookmarks showInfo lifeInterval massInterval");break;
            case "close":q.Only("action observationId observedAt edgeId reason");break;
            default:throw new ArgumentException("invalid_action");
        }
        Map change=null;
        List<Map> history;
        if(write) db.Run("begin immediate");
        try{
            history=db.Run("select hex(data) from log order by rowid");
            if(write){change=Write(q,action=="close",history);db.Run("commit");}
        }catch{if(write) db.Run("rollback");throw;}
        string id=write?A(change):action=="refresh"?null:Id(q.Get("system"));
        var all=Graph(history);
        var near=id==null?new List<Map>():Near(id,q.Num("depth",1,5,2),all);
        var notes=new List<string>(); var checks=new List<string>(); var lines=new List<string>();
        var info=id==null?null:systems[id];
        var statics=Statics(id);
        if(info!=null) lines.Add(info["name"]+" · "+info["class"]+" · "+info["region"]);
        if(statics.Length>0){
            lines.Add("Ожидаются B274 → HS и O477 → C3. Это прогноз по справочнику.");
            checks.Add("Проверить B274 и O477 через Show Info, связать обе стороны после перехода.");
        }
        foreach(string provider in new[]{"systems","signatures"})
            if(!cache.ContainsKey(provider) || Stale(cache[provider])) notes.Add("scout_"+provider+"_stale_or_unavailable");
        if(action=="refresh" && all.Any(e=>e.Str("source")=="scout") && !all.Any(e=>e.Str("status")=="reported" && e.Str("source")=="scout"))
            notes.Add("no_fresh_scout_observations");
        foreach(var e in near){
            string key=e.Str("edgeId");
            if(e.Get("conflict")!=null) notes.Add("conflict:"+key);
            if(Unsafe(e)) notes.Add("eol_or_critical:"+key);
            if(e.Str("status")=="closed") continue;
            if(e.Str("status")!="verified") checks.Add(key+" · "+e["status"]+" · проверить обе стороны");
            if(B(e)!=null) checks.AddRange(Checks(e).Select(x=>key+" · "+x));
        }
        var routes=action=="route"?Routes(q,id,all,notes):new object[0];
        var changed=change==null?null:all.First(e=>Equals(e["edgeId"],change["edgeId"]));
        string status=write?changed.Str("status"):action=="route"?(routes.Length==0?"no_verified_route":Json.Parse(Json.Encode(routes[0])).AsMap().Str("status")):"ok";
        if(write) lines.Add(change["edgeId"]+" · "+status);
        if(action=="refresh") lines.Add("EVE-Scout · systems и signatures · состояние источников в sources.");
        if(action=="inspect"){
            lines.Add("Подтверждено для поиска в цепочке — "+near.Count(e=>Allowed(e,false))+". Наблюдений и сообщений — "+near.Count+".");
            var exits=near.Where(e=>A(e)==id || B(e)==id).Where(e=>e.Str("status")!="closed").Take(4).Select(e=>{
                var side=(A(e)==id?e["from"]:e["to"]).AsMap();
                var dest=Other(e,id);
                return side["signature"]+" → "+(dest==null?"? "+e.Get("destinationClass"):systems[dest]["name"])+" ("+(e.Get("conflict")!=null?"conflict":Unsafe(e)?"EOL/масса":e.Str("status"))+")";
            }).ToArray();
            if(exits.Length>0) lines.Add(string.Join(", ",exits));
        }
        if(action=="route"){
            if(routes.Length==0) lines.Add("Подтверждённый путь не найден в заданных пределах.");
            else {
                var best=Json.Parse(Json.Encode(routes[0])).AsMap();
                lines.Add(best["status"]+" → "+best["destination"].AsMap()["name"]+" · WH "+best["whHops"]+" · гейтов "+best["gateHops"]);
                lines.Add("Обратно к "+best["returnTo"].AsMap()["name"]+" · "+best["returnStatus"]+((int)best["whHops"]>0?". Проверить закладки и поляризацию.":""));
            }
        }
        if(notes.Count>0) lines.Add("Предупреждения · "+string.Join(", ",notes.Take(3)));
        if(checks.Count==0 && action!="refresh" && routes.Length==0) checks.Add("Проверить сигнатуры и обе закладки. Отсутствие отчёта не исключает проход.");
        if(checks.Count>0) lines.Add(checks[0]);
        var sources=new object[]{Source("systems"),Source("signatures"),
            new {provider="CCP SDE",version=3857798,fetchedAt=(string)null,updatedAt="2026-12-17T11:18:34Z",stale=false,error=(string)null},
            new {provider="pilot",fetchedAt=(string)null,updatedAt=history.Select(h=>h.Str("observedAt")).OrderByDescending(t=>t).FirstOrDefault(),stale=false,error=(string)null},
            new {provider="statics",version="2026-12-19",fetchedAt=(string)null,updatedAt=(string)null,stale=false,error=(string)null}};
        return new {content=new[]{new {type="text",text=string.Join("\n",lines.Take(6))}},
            structuredContent=new {asOfUtc=Iso(now),status,system=info,expectedStatics=statics,staticsKnown=statics.Length>0,
                edges=near,routes,warnings=notes,nextChecks=checks,sources,edgeId=change==null?null:change["edgeId"],
                previousStatus=change==null?null:change["previousStatus"],staleMinutes=ttl}};
    }
}
class Server {
    static object Tool(){
        var str=new {type="string"};
        var system=new {anyOf=new object[]{str,new {type="integer"}}};
        var side=new {type="object",properties=new {system,signature=str,type=str,bookmarkRef=str},required=new[]{"system"},additionalProperties=false};
        return new {name="wormhole_chain",description="Local chain journal. Refresh public Scout via refresh. Supply explicit system (no SSO). Statics are expectations only. observe requires unique observationId, observedAt UTC Z, from with signature. Only traversal after actual jump links sides. Update with edgeId. Recheck life, mass, both bookmarks and polarization before jumps. No game input.",
            inputSchema=new {type="object",additionalProperties=false,required=new[]{"action"},properties=new {
                action=new {type="string",@enum=new[]{"inspect","observe","close","route","refresh"}},system,target=system,returnTo=system,
                depth=new {type="integer",minimum=1,maximum=5},maxGateHops=new {type="integer",minimum=0,maximum=60},maxWhHops=new {type="integer",minimum=0,maximum=10},
                allowReported=new {type="boolean"},provider=str,observationId=str,observedAt=str,edgeId=str,reason=str,from=side,to=side,
                evidence=new {type="string",@enum=new[]{"probe","probe_scanner","show_info","bookmark","traversal","jump","reported"}},
                type=str,life=str,mass=str,destinationClass=str,showInfo=str,lifeInterval=str,massInterval=str,
                bookmarks=new {type="object",properties=new {from=str,to=str},additionalProperties=false}
            }}};
    }
    static object Handle(Chain chain,Map req) {
        switch(req.Str("method")){
            case "initialize":return new {protocolVersion=req["params"].AsMap().Str("protocolVersion"),capabilities=new {tools=new {}},serverInfo=new {name="EveOS.Navigator",version="1.3.0"}};
            case "ping":return new {};
            case "tools/list":return new {tools=new[]{Tool(),Chain.NavTool(),Chain.AtlasTool(),Chain.CelestialTool()}};
            case "tools/call":
                var p=req["params"].AsMap();
                if(p.Str("name")=="celestial") return chain.Celestial(p["arguments"].AsMap());
                if(p.Str("name")=="atlas") return chain.Atlas(p["arguments"].AsMap());
                if(p.Str("name")=="navigator") return chain.Navigate(p["arguments"].AsMap());
                if(p.Str("name")!="wormhole_chain") throw new ArgumentException("unknown_tool");
                return chain.Call(p["arguments"].AsMap());
            default:throw new NotSupportedException();
        }
    }
    static void Main(string[] args){
        Console.InputEncoding=Console.OutputEncoding=new UTF8Encoding(false);
        ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
        var root=System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"EveOS","Navigator");
        Directory.CreateDirectory(root);
        var profile=args.Length>0?args[0]:"astra";
        if(!System.Text.RegularExpressions.Regex.IsMatch(profile,"^[a-zA-Z0-9_-]{1,50}$")) return;
        int ttl=args.Length>1?int.Parse(args[1]):15;
        if(ttl<1 || ttl>1440) return;
        using(var db=new Store(System.IO.Path.Combine(root,profile+".sqlite"))){
            var chain=new Chain(db,ttl,File.ReadAllLines(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"3857798.tsv")));
            chain.stats=new Activity(root);
            string line;
            while((line=Console.ReadLine())!=null){
                var reply=new Map{{"jsonrpc","2.0"},{"id",null}};
                try {
                    var req=Json.Parse(line).AsMap();
                    if(!req.ContainsKey("id")) continue;
                    reply["id"]=req["id"];
                    reply["result"]=Handle(chain,req);
                }catch(NotSupportedException){reply["error"]=new {code=-32601,message="method_not_found"};}
                 catch(Exception e){
                    string msg=e is ArgumentException && System.Text.RegularExpressions.Regex.IsMatch(e.Message,"^[a-z_]+$")?e.Message:"invalid_request_or_storage";
                    reply["result"]=new {isError=true,content=new[]{new {type="text",text=msg}}};
                }
                Console.WriteLine(Json.Encode(reply));
            }
        }
    }
}
}
