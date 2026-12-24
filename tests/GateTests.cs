using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Net.Http;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS {
static class GateTests {
    static Chain c;
    static Map Nav(string json){
        var result=Json.Parse(Json.Encode(c.Navigate(Json.Parse(json).AsMap()))).AsMap();
        return result["structuredContent"].AsMap();
    }
    static Map Route(Map d,int i){return ((object[])d["routes"])[i].AsMap();}
    static Map Row(Map d){return ((object[])d["systems"])[0].AsMap();}
    static Map Baseline(int[] a){return Json.Parse(Json.Encode(Activity.Baseline(a,4))).AsMap();}
    internal static void Run(Action<bool,string> check){
        using(var db=new Store(":memory:")){
            var lines=new List<string>();
            string[] names={"","A","B","C","D","E","F","Low","Null","WH","Null2"};
            for(int i=1;i<names.Length;i++) lines.Add(i+"\t"+names[i]+"\tX\t"+(i==7?"ls":i==8 || i==10?"ns":i==9?"c2":"hs")+"\t0.7");
            foreach(string pair in new[]{"1 2","2 3","1 4","4 5","5 6","6 3","1 7","7 8","8 10","10 7"}){
                var t=pair.Split(' ');lines.Add(t[0]+"\t"+t[1]);lines.Add(t[1]+"\t"+t[0]);
            }
            c=new Chain(db,15,lines.ToArray());c.stats=new Activity(null);
            var now=DateTime.UtcNow;
            for(int i=0;i<2;i++){
                var snap=new Snapshot{key=Activity.Keys[i],fetched=now,updated=now,expires=now.AddMinutes(5),retry=now.AddMinutes(5)};
                for(int j=1;j<=10;j++) snap.rows.Add(j,i==0?new[]{j==3?90:1,j==3?90:j==2?2:0,999}:new[]{j==2?0:100});
                c.stats.Save(i,snap,now);
            }
            var a=c.stats.data[0];
            const string route="{\"action\":\"route\",\"from\":1,\"to\":3}";
            const string compare="{\"action\":\"compare\",\"paths\":[[1,2,3],[1,4,5,6,3]]}";
            var plan=Nav(route);
            check((int)plan["selectedIndex"]==1 && (int)Route(plan,1)["extraHops"]==2,"detour");
            check((int)Route(plan,0)["maxPodKills"]==2 && (int)Route(plan,1)["maxShipKills"]==1,"ignore endpoints and NPC");
            check((int)Nav(compare)["selectedIndex"]==1,"compare");
            check((bool)Route(Nav("{\"action\":\"compare\",\"paths\":[[1,2]]}"),0)["noIntermediate"],"direct");
            check(Nav("{\"action\":\"compare\",\"paths\":[[1,3]]}").Str("status")=="no_route","adjacency");
            check(Nav("{\"action\":\"route\",\"from\":1,\"to\":8}").Str("status")=="no_route","no lowsec");
            check((int)Route(Nav("{\"action\":\"route\",\"from\":1,\"to\":8,\"security\":\"known_space\"}"),0)["hops"]==2,"opt in");
            check((int)Route(Nav("{\"action\":\"route\",\"from\":1,\"to\":3,\"via\":[5],\"avoid\":[2]}"),0)["hops"]==4,"via and avoid");
            var radius=Nav("{\"action\":\"inspect\",\"system\":8,\"depth\":4}");
            var systems=((object[])radius["systems"]).Cast<Map>().Select(s=>s.Str("name")).ToArray();
            check(systems.Distinct().Count()==systems.Length && systems.Contains("Null2") && systems.Contains("A"),"radius");
            check(Row(Nav("{\"action\":\"inspect\",\"system\":2}"))["esi"].AsMap()["per1000"]==null,"zero traffic");
            a.rows.Remove(2);check(Nav(compare)["selectedIndex"]==null,"missing row");
            a.rows[2]=new[]{1,2,999};a.expires=now.AddMinutes(-1);check(Nav(compare)["selectedIndex"]==null,"stale");
            a.expires=now.AddMinutes(5);
            c.stats.dotPath=new List<string>{"1","4","3"};
            check((int)Route(Nav(compare),0)["dotlan"].AsMap()["firstDifference"]==1,"dotlan mismatch");
            const string home="{\"action\":\"return\",\"system\":9,\"home\":3}";
            check(Nav(home).Str("status")=="no_verified_return","no exit");
            var q=new Map{{"action","observe"},{"observationId","one"},{"observedAt",now.ToString("o")},{"evidence","traversal"},
                {"from",new Map{{"system",9},{"signature","AAA-123"},{"bookmarkRef","entry"}}},{"to",new Map{{"system",1},{"signature","BBB-234"}}}};
            var edge=Json.Parse(Json.Encode(c.Call(q))).AsMap()["structuredContent"].AsMap().Str("edgeId");
            check(Nav(home).Str("status")=="no_verified_return","missing reverse mark");
            q["observationId"]="two";q["edgeId"]=edge;q["to"].AsMap()["bookmarkRef"]="exit";
            c.Call(q);
            check(Nav(home)["returnPath"].AsMap().Str("status")=="verified","WH return");
            c.Call(new Map{{"action","close"},{"edgeId",edge},{"observationId","three"},{"reason","collapsed"},{"observedAt",now.ToString("o")}});
            check(Nav(home).Str("status")=="no_verified_return","no cached closed exit");
            check(Nav("{\"action\":\"return\",\"system\":8,\"home\":1}")["returnPath"].AsMap().Str("status")=="verified","null return");
            var sample=new[]{0,1,1,2,2,3,90};
            check(Convert.ToDouble(Baseline(sample)["median"])==2 && Baseline(sample.Take(6).ToArray())["median"]==null,"median");
            for(int i=0;i<7;i++){
                var t=now.AddDays(-1-i);
                var snap=new Snapshot{key="esi_kills",updated=t,expires=t.AddMinutes(5),fetched=t};
                snap.rows[1]=new[]{sample[i],0,0};
                c.stats.Save(0,snap,t);c.stats.Save(0,snap,t);
            }
            check(c.stats.History(0,1,now).Count==7 && c.stats.History(0,1,now.AddHours(1)).Count==0,"daily dedupe and comparable hour");
            var mock=new Activity(null);mock.send=req=>{throw new TaskCanceledException();};
            check(!mock.Update(1000) && mock.data[0].error=="timeout","timeout");
            var slow=new TaskCompletionSource<HttpResponseMessage>();
            c.stats=new Activity(null);c.stats.send=req=>slow.Task;
            var watch=System.Diagnostics.Stopwatch.StartNew();
            var incomplete=Nav(route);
            watch.Stop();
            slow.SetCanceled();
            check(watch.ElapsedMilliseconds<3000 && incomplete.Str("status")=="partial" && incomplete.Get("selectedIndex")==null,"partial deadline");
            Console.WriteLine("Unresponsive ESI returned partial in "+watch.ElapsedMilliseconds+" ms");
            bool rejected=false;
            try{Activity.ParseDot("<table>unexpected</table>",now,x=>x,new Snapshot(),new Snapshot(),true);}catch(FormatException){rejected=true;}
            check(rejected,"changed DOTLAN");
        }
    }
}
}
