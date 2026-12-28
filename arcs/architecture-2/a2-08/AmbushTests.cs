#if !BLUEPRINT_TESTS || !AUTHORITY_TESTS || !DIRECT_GUARD_TESTS
#error Only for the offline Demo build.
#endif
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // The ambush (#141) from the row of a pilot to the modules, through the tool
    // of the pilot and the real loop, on the simulator. No model and no game.
    static class AmbushTests
    {
        static string record,crops,ship,plan;
        static int failed;
        static string Trap(Action<Map> change=null,int within=20000,int most=2){
            var m=Json.Parse(File.ReadAllText(plan)).AsMap();
            m["max_enemies"]=most;
            m["ambush"]=new Map{{"within_m",within},{"why","test"}};
            if(change!=null)change(m["ambush"].AsMap());
            return Json.Encode(m);
        }
        static PilotBench Bench(string text=null){
            var b=new PilotBench(record,text??Trap(),ship,true,crops,null);
            b.Client.CaptureMs=60;
            return b;
        }
        static string Start(PilotBench b,int seconds=60){
            var r=b.Fight("start","requestId","one","blueprint","group","durationSec",seconds);
            if((string)r.Get("state")!="accepted")return Json.Encode(r);
            return b.Until(()=>(string)b.Status()["state"]=="waiting_target",9000)?null:"never waits "+Json.Encode(b.Status());
        }
        static Map State(PilotBench b){return b.Status().Get("ambush") as Map??new Map();}
        static bool Waits(PilotBench b,string code,int ms=4000){return b.Until(()=>Equals(State(b).Get("code"),code),ms);}
        static Map[] Log(PilotBench b){
            string folder=Directory.GetDirectories(Path.Combine(b.Root,"chase")).Single();
            using(var f=new StreamReader(new FileStream(Path.Combine(folder,"decisions.jsonl"),FileMode.Open,FileAccess.Read,FileShare.ReadWrite)))
                return f.ReadToEnd().Split('\n').Select(x=>x.Trim()).Where(x=>x.EndsWith("}")).Select(x=>Json.Parse(x).AsMap()).ToArray();
        }
        static string[] Steps(PilotBench b){return Log(b).Where(x=>(string)x["type"]=="ambush").Select(x=>(string)x["step"]).ToArray();}
        static int Clicks(PilotBench b){return b.Client.Log.Count(x=>x.Value.StartsWith("Ctrl+"));}
        static bool Has(PilotBench b,string step,int ms){return b.Until(()=>Steps(b).Contains(step),ms);}
        static string Stop(PilotBench b,string bad=null){
            if(bad!=null)Console.WriteLine("  "+b.Client.Sent+"\r\n  "+Json.Encode(b.Status())+"\r\n  "+String.Join(" ",Steps(b))+"\r\n  "+String.Join(" ",Log(b).Where(x=>(string)x["type"]=="strike").Select(Json.Encode)));
            b.Fight("stop");
            if(!b.Stopped(5000))return bad??"never stops";
            return bad??b.Quiet();
        }

        // An NPC is locked and active. He comes in warp, lands, is locked, his card
        // is made active, the rules fly. He leaves, an orange one comes after him.
        static string Chain(){
            using(var b=Bench()){
                b.Client.Npc(9000);
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                if(!Waits(b,"nobody"))return Stop(b,"does not wait for anybody");
                Console.WriteLine("  "+Json.Encode(State(b)));
                Thread.Sleep(1500);
                if(b.Sent!=0)return Stop(b,"pressed while nobody was there");
                var f=b.Client.Comes(ShowClient.Red,100);
                if(!Waits(b,"in_warp",3000))return Stop(b,"the warp is not seen");
                if(!b.Until(()=>b.Client.At("Alt+F2").Length>0 && b.Client.At("Alt+F4").Length>0,30000))return Stop(b,"no tackle");
                long landed=f.Comes+2000,click=b.Client.At("Ctrl+pilot 0").FirstOrDefault(),order=b.Client.At("W+card").FirstOrDefault();
                Console.WriteLine("  out of warp → click "+(click-landed)+" ms, → his card active "+(b.Client.At("+other 1").FirstOrDefault()-landed)+" ms, → order "+(order-landed)+" ms");
                if(click<landed)return Stop(b,"clicked in warp");
                if(click-landed>1500)return Stop(b,"late "+(click-landed));
                if(Clicks(b)!=1 || b.Client.At("+other 1").Length!=1)return Stop(b,"clicks");
                if(b.Client.Log.Where(x=>x.Key<b.Client.At("+other 1")[0]).Any(x=>x.Value!="Ctrl+pilot 0"))return Stop(b,"used on the NPC");
                if(b.Client.Slots.IndexOf(b.Client.Target)!=1)return Stop(b,"the NPC is the target");
                b.Client.Leave(f);
                if(!Has(b,"lost",9000))return Stop(b,"loss not told");
                long at=b.Client.Now;
                Thread.Sleep(2500);
                // The client made the NPC active. Nobody has told the reflex to attack him.
                if(b.Client.Log.Any(x=>x.Key>at))return Stop(b,"fought the NPC");
                var o=b.Client.Comes(ShowClient.Orange);
                if(!b.Until(()=>b.Client.At("Alt+F2").Any(t=>t>at) && b.Client.At("Alt+F4").Any(t=>t>at),30000))return Stop(b,"the second one");
                var steps=Steps(b);
                Console.WriteLine("  "+b.Client.Sent+"\r\n  "+String.Join(" ",steps));
                if(String.Join(" ",steps).Replace("leaves ","")!="in_warp out_of_warp click card pick active lost in_warp out_of_warp click card pick active")return Stop(b,"steps");
                if(!Json.Encode(b.Status()).Contains("оранжевый"))return Stop(b,"the colour is not told");
                bad=Stop(b);
                Console.WriteLine(File.ReadAllText(Path.Combine(Directory.GetDirectories(Path.Combine(b.Root,"chase")).Single(),"report.txt")));
                return bad;
            }
        }
        // Everybody who is no enemy of the active profile, close and out of warp.
        static string Others(){
            using(var b=Bench()){
                foreach(var c in new[]{ShowClient.Blue,ShowClient.Grey,ShowClient.Violet})b.Client.Stands(c,5000+1000*b.Client.Pilots.Count);
                b.Client.Comes(ShowClient.Grey,2000);b.Client.Comes(ShowClient.Blue,2000);b.Client.Comes(ShowClient.Violet,2000);
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                Thread.Sleep(8000);
                Console.WriteLine("  "+Json.Encode(State(b)));
                if(b.Sent!=0 || b.Client.Sent!="")return Stop(b,"clicked "+b.Client.Sent);
                return Stop(b,Equals(State(b).Get("code"),"nobody")?null:"waits");
            }
        }
        static string Nullsec(){
            var known=AttackProfile.FromFile();
            AttackProfile.Use(AttackProfile.Read(File.ReadAllText(PilotProfile.PathName()).Replace("attackProfile: fw","attackProfile: nullsec"),known));
            try{
                using(var b=Bench()){
                    b.Client.Stands(ShowClient.Blue,5000);
                    b.Client.Stands(ShowClient.Grey,9000);
                    string bad=Start(b);
                    if(bad!=null)return Stop(b,bad);
                    if(!Has(b,"active",9000))return Stop(b,"grey is not taken");
                    var status=b.Status();
                    Console.WriteLine("  "+b.Client.Sent+" "+Json.Encode(status["attack"]));
                    return Stop(b,b.Client.At("Ctrl+pilot 1").Length==1 && Clicks(b)==1 && (string)status["attack"].AsMap()["name"]=="nullsec"?null:"whom");
                }
            }finally{AttackProfile.Use(null);}
        }
        static string Far(){
            using(var b=Bench(Trap(null,10000))){
                var f=b.Client.Stands(ShowClient.Red,15000);
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                if(!Waits(b,"too_far"))return Stop(b,"not too far");
                Thread.Sleep(1500);
                if(b.Sent!=0)return Stop(b,"clicked");
                f.RangeM=9000;
                return Stop(b,Has(b,"active",6000) && Clicks(b)==1?null:"not taken when he came near");
            }
        }
        static string Leaves(){
            using(var b=Bench()){
                b.Client.LockMs=4000;
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                var f=b.Client.Comes(ShowClient.Red);
                if(!Has(b,"click",6000))return Stop(b,"no click");
                b.Client.Leave(f);
                if(!Has(b,"left",5000))return Stop(b,"not told");
                Thread.Sleep(4000);
                return Stop(b,Clicks(b)==1 && b.Client.Log.Count==1?null:"pressed "+b.Client.Sent);
            }
        }
        // The client locks nobody. No second click without a reason, three at most.
        static string Refused(){
            using(var b=Bench()){
                string bad=Start(b,120);
                if(bad!=null)return Stop(b,bad);
                var f=b.Client.Stands(ShowClient.Red,15000);
                f.Refuses=true;
                if(!b.Until(()=>Steps(b).Count(x=>x=="no_card")==1,16000))return Stop(b,"never gives up");
                if(!Waits(b,"tried"))return Stop(b,"the reason");
                Thread.Sleep(3000);
                if(Clicks(b)!=1)return Stop(b,"repeated blindly");
                foreach(double m in new[]{9837.0,6830}){
                    f.RangeM=m;
                    int n=Clicks(b)+1;
                    if(!b.Until(()=>Clicks(b)==n,3000))return Stop(b,"nearer is no reason");
                    if(!b.Until(()=>Steps(b).Count(x=>x=="no_card")==n,16000))return Stop(b,"never gives up "+n);
                }
                f.RangeM=2689;
                Thread.Sleep(3000);
                Console.WriteLine("  "+b.Client.Sent);
                return Stop(b,Clicks(b)==3?null:"clicks "+Clicks(b));
            }
        }
        static string Two(){
            using(var b=Bench()){
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                // The nearer one is still in warp when the other stands there already.
                b.Client.Stands(ShowClient.Orange,14000);
                b.Client.Stands(ShowClient.Red,8896);
                if(!Has(b,"active",9000))return Stop(b,"nobody taken");
                Thread.Sleep(3000);
                return Stop(b,b.Client.At("Ctrl+pilot 1").Length==1 && Clicks(b)==1?null:"whom "+b.Client.Sent);
            }
        }
        static string Many(){
            using(var b=Bench()){
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                foreach(double m in new[]{8896.0,12000})b.Client.Stands(ShowClient.Red,m).Refuses=false;
                var third=b.Client.Stands(ShowClient.Orange,14000);
                // All three at once, before any look can see two.
                if(Clicks(b)>0)return Stop(b,"too early to tell");
                if(!Waits(b,"more_enemies"))return Stop(b,"the reason");
                Thread.Sleep(4000);
                if(b.Sent!=0)return Stop(b,"clicked with three");
                if((string)b.Status()["state"]!="waiting_target")return Stop(b,"ended");
                b.Client.Leave(third);
                return Stop(b,Has(b,"active",9000) && b.Client.At("Ctrl+pilot 0").Length==1?null:"not taken when one has left");
            }
        }
        static string Blind(){
            using(var b=Bench()){
                b.Client.Stands(ShowClient.Red,9000);
                foreach(var x in new Dictionary<string,Action<bool>>{{"another tab",on=>b.Client.OtherTab=on},{"hidden heading",on=>b.Client.NoHeading=on},{"a window",on=>b.Client.Window=on}}){
                    x.Value(true);
                    if(b.Client.Pilots.Count==0 || (string)b.Status().Get("reason")=="no_run" || (string)b.Status().Get("state")=="stopped"){
                        string bad=Start(b,120);
                        if(bad!=null)return Stop(b,x.Key+": "+bad);
                    }
                    Thread.Sleep(3000);
                    Console.WriteLine("  "+x.Key+": "+State(b).Get("waitingFor"));
                    if(b.Sent!=0)return Stop(b,x.Key+": clicked");
                    if(!new[]{"table_unread","nobody","distance_unread"}.Contains(State(b).Get("code")))return Stop(b,x.Key+": "+State(b).Get("code"));
                    // The next one hides the table before this one is gone.
                    if(x.Key=="another tab")b.Client.NoHeading=true;
                    if(x.Key=="hidden heading")b.Client.Window=true;
                    x.Value(false);
                }
                return Stop(b,Has(b,"active",6000)?null:"not taken when the table is back");
            }
        }
        static string Pointer(){
            using(var b=Bench()){
                b.Client.Panel.Hand(1500,400);
                b.Client.Stands(ShowClient.Red,9000);
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                if(!Waits(b,"cursor_over_table"))return Stop(b,"the reason");
                Thread.Sleep(2000);
                return Stop(b,b.Sent==0?null:"clicked");
            }
        }
        // The pilot stops it, or the operator takes the mouse, at every step.
        static string Cut(string step,bool mouse){
            using(var b=Bench()){
                b.Client.Npc(9000);
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                if(step!="")b.Client.Comes(ShowClient.Red);
                if(step!="" && !b.Until(()=>Log(b).Any(x=>(string)x["type"]=="ambush" && (string)x["step"]==step),15000))return Stop(b,"no "+step);
                long at=b.Client.Now;
                if(mouse)b.Client.Panel.Hand(1100,420);else b.Fight("stop");
                if(!b.Stopped(5000))return "still "+Json.Encode(b.Status());
                var end=b.Status();
                Console.WriteLine("  "+step+": "+end["reason"]+", "+b.Client.Sent);
                if((string)end["reason"]!=(mouse?"operator_mouse":"pilot_stop"))return "ended "+end["reason"];
                if(b.Client.Log.Any(x=>x.Key>at+250))return "pressed later "+b.Client.Sent;
                return b.Quiet();
            }
        }
        // The table is sorted anew between the frame and the button.
        static string Moves(){
            using(var b=Bench()){
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                var other=b.Client.Stands(ShowClient.Grey,14000);
                int times=0;
                b.Client.Pressed=what=>{if(what=="key.down 17" && Interlocked.Increment(ref times)==1)other.RangeM=5000;};
                b.Client.Stands(ShowClient.Red,8896);
                if(!Has(b,"active",12000))return Stop(b,"never taken");
                return Stop(b,Steps(b).Contains("not_clicked") && Clicks(b)==1 && b.Client.At("Ctrl+pilot 1").Length==1?null:"whom "+b.Client.Sent);
            }
        }
        // His card never becomes the active one. The NPC must not get the rules.
        static string Stuck(){
            using(var b=Bench()){
                b.Client.Npc(5000);
                b.Client.Stuck=true;
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                b.Client.Stands(ShowClient.Red,8896);
                if(!Has(b,"pick",12000))return Stop(b,"no click on his card");
                Thread.Sleep(9000);
                return Stop(b,b.Client.Sent=="Ctrl+pilot 0 +other 1 +other 1" && Waits(b,"card_not_active")?null:"did "+b.Client.Sent);
            }
        }
        // An NPC that was locked before him dies, and every card moves up.
        static string Shifts(){
            using(var b=Bench()){
                var npc=b.Client.Npc(31000);
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                b.Client.Stands(ShowClient.Red,8896);
                if(!Has(b,"active",12000))return Stop(b,"never taken");
                b.Client.Gone(npc);
                if(!Has(b,"same",6000))return Stop(b,"his card is not found again");
                Thread.Sleep(1500);
                return Stop(b,!Steps(b).Contains("lost") && Clicks(b)==1 && (string)State(b)["state"]=="held" && State(b)["code"]==null?null:"lost him");
            }
        }
        static string Time(){
            using(var b=Bench()){
                string bad=Start(b,15);
                if(bad!=null)return Stop(b,bad);
                if(!b.Stopped(20000))return "never ended";
                return (string)b.Status()["reason"]=="time_over" && b.Sent==0?b.Quiet():Json.Encode(b.Status());
            }
        }
        // What the blueprint may ask, and what the pilot may do beside it.
        static string Words(){
            Func<string,string> why=text=>{
                using(var b=new PilotBench(record,text,ship,true,crops,null)){
                    var g=b.Fight("list").Items("blueprints",9).Select(x=>x.AsMap()).First(x=>(string)x["name"]=="group");
                    if(Equals(g["ok"],true))return "ok "+g["ambush"];
                    var no=b.Fight("start","requestId","one","blueprint","group");
                    return (string)no["reason"]!="blueprint_refused"?"flies "+Json.Encode(no):String.Join(" ",g.Items("why",9));
                }
            };
            foreach(var x in new Dictionary<string,string>{
                {Trap(),"красный, оранжевый"},{Trap(m=>m["colours"]=null),"красный, оранжевый"},{Trap(m=>m["colours"]=new[]{"orange"}),"пилотов (оранжевый)"},
                {Trap(m=>m["colours"]=new[]{"red","grey"}),"чертёж называет grey"},{Trap(m=>m["colours"]=new[]{"pink"}),"чертёж называет pink"},{Trap(m=>m["colours"]=new string[0]),"[empty]"},
                {Trap(null,60000),"[target_beyond_lock]"},{Trap(m=>m["ship"]="x"),"[unknown_field]"},{Trap(m=>m.Remove("why")),"[missing_field]"},{Trap(m=>m["within_m"]="far"),"[wrong_type]"}}){
                string said=why(x.Key);
                Console.WriteLine("  "+said);
                if(!said.Contains(x.Value) || said.StartsWith("flies"))return x.Value;
            }
            using(var b=Bench(Trap(m=>m["colours"]=new[]{"orange"}))){
                b.Client.Stands(ShowClient.Red,8000);
                string bad=Start(b);
                if(bad!=null)return Stop(b,bad);
                var no=b.Call("shortcut",new Map{{"command","lock_target"},{"x",1500},{"y",224},{"operationId","l1"}});
                if((string)no["reason"]!="reflex_locks")return Stop(b,"the pilot locks too "+Json.Encode(no));
                Thread.Sleep(3000);
                if(b.Sent!=0)return Stop(b,"red, but the blueprint said orange");
                b.Client.Stands(ShowClient.Orange,12000);
                return Stop(b,Has(b,"active",8000) && b.Client.At("Ctrl+pilot 1").Length==1?null:"orange is not taken");
            }
        }
        static int Main(string[] args){
            Console.OutputEncoding=new UTF8Encoding(false);
            record=args[0];crops=args[1];plan=args[2];ship=args[3];
            string only=args.Length>4?args[4]:"";
            Action<string,Func<string>> run=(name,test)=>{
                if(only!="" && !only.Split(',').Any(o=>name.StartsWith(o+" ",StringComparison.Ordinal)))return;
                var t=Stopwatch.StartNew();
                string wrong;
                try{wrong=test();}catch(Exception e){wrong=e.ToString();}
                if(wrong!=null)failed++;
                Console.WriteLine((wrong==null?"PASS ":"FAIL ")+name+" ("+(t.ElapsedMilliseconds/1000)+" s)"+(wrong==null?"":"\r\n  "+wrong));
            };
            run("1 warp, row, card, modules, the next one",Chain);
            run("2 blue, grey and not recognised",Others);
            run("3 grey in the profile nullsec",Nullsec);
            run("4 too far",Far);
            run("5 leaves before the lock",Leaves);
            run("6 the client refuses the lock",Refused);
            run("7 two enemies",Two);
            run("8 one enemy too many",Many);
            run("9 the table cannot be read",Blind);
            run("10 the mouse over the table",Pointer);
            run("11 time is over",Time);
            run("12 words of the blueprint",Words);
            run("13 the row moves under the key",Moves);
            run("14 the cards move up",Shifts);
            run("15 the NPC stays active",Stuck);
            int n=16;
            foreach(string step in new[]{"","in_warp","click","card","active"})foreach(bool mouse in new[]{false,true}){
                string s=step;bool m=mouse;
                run(n+++" "+(m?"the mouse":"stop")+" at "+(s==""?"nobody there":s),()=>Cut(s,m));
            }
            Console.WriteLine(failed==0?"PASS ambush":"FAILED "+failed);
            return failed==0?0:1;
        }
    }
}
