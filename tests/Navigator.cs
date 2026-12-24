using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace EveOS {
class NavigatorTests {
    static Chain c;
    static int passed;
    static void Check(bool value,string name){
        if(!value) throw new Exception(name);
        passed++;
    }
    static string Time(int delta){return DateTime.UtcNow.AddMinutes(delta).ToString("o");}
    static Map Call(Map q){
        return Json.Parse(Json.Encode(c.Call(q))).AsMap()["structuredContent"].AsMap();
    }
    static Map Inspect(){return Call(new Map{{"action","inspect"},{"system","J152433"}});}
    static Map Route(string target,int gates=0,bool reports=false){
        return Call(new Map{{"action","route"},{"system",31000421},{"target",target},{"allowReported",reports},{"returnTo","J152433"},{"maxGateHops",gates}});
    }
    static Map Side(string name,string sig){return new Map{{"system",name},{"signature",sig},{"bookmarkRef","Возврат к выходу"}};}
    static Map Jump(string oid,string a,string b,string sig){
        return new Map{{"action","observe"},{"observationId",oid},{"observedAt",Time(0)},{"from",Side(a,sig)},{"to",Side(b,sig)},{"evidence","traversal"}};
    }
    static object[] List(Map m,string k){return (object[])m[k];}
    static string[] fixture={"31000421\tJ152433\tB-R00004\tc2\t-1","2\tCThree\tX\tc3\t-1","3\tLow\tX\tls\t0.2","4\tA\tX\ths\t0.7","5\tB\tX\ths\t0.9","6\tC\tX\ths\t0.9","7\tNull\tX\tns\t0","30000142\tJita\tX\ths\t0.9"};
    static string[] graph=fixture.Concat(new[]{"3\t4","4\t3","4\t5","5\t4","5\t6","6\t5","6\t7","7\t6","6\t30000142","30000142\t6"}).ToArray();
    static void Main(){
        using(var db=new Store(":memory:")){
            c=new Chain(db,15,fixture);
            Check(List(Inspect(),"expectedStatics").Length==2,"catalog");
            foreach(var target in new[]{"Jita","c3","ns"}) Check(Route(target).Str("status")=="no_verified_route","no phantom");
            var old=Jump("old","J152433","Jita","OLD-001");old["observedAt"]=Time(-16);old["evidence"]="bookmark";
            Check(Call(old).Str("status")=="stale" && List(Route("Jita"),"routes").Length==0,"old mark");
            var one=Jump("one","J152433","CThree","AAA-001");one.Remove("to");one["evidence"]="show_info";one["type"]="O477";
            var part=Call(one);
            Check(part.Str("status")=="partial" && List(Route("c3"),"routes").Length==0,"unknown exit");
            var two=Jump("two","J152433","CThree","AAA-001");two["edgeId"]=part["edgeId"];
            Check(Call(two).Str("status")=="verified" && List(Route("c3"),"routes").Length==1,"crossed");
            var three=Jump("three","CThree","Low","BBB-001");
            three["to"].AsMap().Remove("bookmarkRef");
            Call(three);
            Check(List(Route("ls"),"routes")[0].AsMap().Str("returnStatus")=="missing_bookmarks","bookmark risk");
            Check(List(Route("ns",4),"routes").Length==0,"no gates");
            c=new Chain(db,15,graph);
            Check(List(Route("ls"),"routes")[0].AsMap()["steps"] is object[] && List(List(Route("ls"),"routes")[0].AsMap(),"steps")[0].AsMap()["from"].AsMap().Str("bookmarkRef")=="Возврат к выходу","unicode");
            Check(List(Route("ns",3),"routes").Length==0,"limit");
            var trip=List(Route("ns",4),"routes")[0].AsMap();
            Check(List(trip,"returnSteps").Length==6 && List(trip,"sharedEdgeIds").Length==2,"back");
            Check((int)List(Route("Jita",4),"routes")[0].AsMap()["gatesToJita"]==4,"Jita gates");
            var other=Jump("parallel","J152433","CThree","CCC-001");
            Call(other);Call(other);
            Check(List(Route("c3"),"routes").Length==2,"parallel");
            Call(new Map{{"action","close"},{"observationId","end"},{"edgeId",part["edgeId"]},{"reason","collapsed"},{"observedAt",Time(0)}});
            Check(List(Route("c3"),"routes").Length==1 && List(Inspect(),"edges").Length==4,"close only one");
            foreach(string k in new[]{"life","mass"}){
                var bad=Jump(k,"J152433","Null",k=="life"?"DDD-001":"EEE-001");bad[k]=k=="life"?"EOL":"critical";
                Call(bad);Check(List(Route("ns"),"routes").Length==0,k);
            }
            var conflict=Jump("conflict","J152433","Low","CCC-001"); Call(conflict);
            Check(List(Route("c3"),"routes").Length==0,"conflict");
        }
        using(var db=new Store(":memory:")){
            c=new Chain(db,15,fixture);
            string data=Json.Encode(new[]{new{id="1",completed=true,signature_type="wormhole",out_system_id=31000421,in_system_id=3,wh_exits_outward=false,wh_type="X123",out_signature="QQQ-123",in_signature="TTT-001",updated_at=Time(-1),expires_at=Time(60)}});
            int mode=0;
            c.send=req=>{
                if(!req.RequestUri.AbsoluteUri.StartsWith("https://api.eve-scout.com/v2/public/") || req.RequestUri.Query!="" || req.Content!=null) throw new Exception();
                if(mode==3) throw new TaskCanceledException();
                var r=new HttpResponseMessage(mode==1?HttpStatusCode.NotFound:mode==2?(HttpStatusCode)429:mode==5?HttpStatusCode.NotModified:HttpStatusCode.OK){Content=new StringContent(mode==4?"{}":data)};
                r.Headers.ETag=new System.Net.Http.Headers.EntityTagHeaderValue("\"v1\"");
                if(mode==5 && req.Headers.IfNoneMatch.Count==0) throw new Exception();
                r.Headers.CacheControl=new System.Net.Http.Headers.CacheControlHeaderValue{MaxAge=TimeSpan.FromSeconds(60)};
                return Task.FromResult(r);
            };
            c.now=DateTime.UtcNow;c.Refresh();
            Check(List(Route("ls"),"routes").Length==0 && Route("ls",0,true).Str("status")=="reported","reports opt-in");
            var saved=List(Inspect(),"sources")[1].AsMap().Str("fetchedAt");
            foreach(var error in new[]{"http_404","http_429","timeout","invalid_schema"}){
                mode++; c.now=DateTime.UtcNow.AddMinutes(mode*2); c.Refresh();
                var src=List(Inspect(),"sources")[1].AsMap();
                Check(src.Str("error")==error && src.Str("fetchedAt")==saved && List(Inspect(),"edges").Length==1 && List(Route("ls",0,true),"routes").Length==0,error);
            }
            mode=5;c.now=DateTime.UtcNow.AddMinutes(12);c.Refresh();
            Check(List(Inspect(),"sources")[1].AsMap()["error"]==null && List(Inspect(),"edges")[0].AsMap().Str("observedAt")==((object[])Json.Parse(data))[0].AsMap().Str("updated_at"),"etag unchanged observation");
        }
        GateTests.Run(Check);
        string atlasFile=System.IO.Path.GetTempFileName();
        try{
            using(var db=new Store(atlasFile)){
                c=new Chain(db,15,fixture);
                c.Atlas(new Map{{"action","register"},{"requestId","one"},{"system","J152433"},{"label","Назад"},{"category","SAFE"}});
                Check(Store.LookupLabel(atlasFile,"A001")=="A001 Назад","read-only Atlas lookup");
                c.Atlas(new Map{{"action","update"},{"requestId","two"},{"bookmarkId","A001"},{"label","EXIT"}});
                Check(Store.LookupLabel(atlasFile,"A001")=="A001 EXIT","latest Atlas label");
                c.Atlas(new Map{{"action","archive"},{"requestId","three"},{"bookmarkId","A001"},{"reason","test"}});
                bool denied=false;
                try{Store.LookupLabel(atlasFile,"A001");}catch(InvalidOperationException ex){denied=ex.Message=="atlas_not_active";}
                Check(denied,"archive prevents typing");
            }
        }finally{System.IO.File.Delete(atlasFile);}
        Console.WriteLine("Navigator checks passed: "+passed);
    }
}
}
