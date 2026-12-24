using System;
using Map=System.Collections.Generic.Dictionary<string,object>;
namespace EveOS
{
    static class MovementTests
    {
        static CombatReflex engine;
        static int checks;
        static Map Order(string allowed="WE")
        {
            return new Map{{"op","start"},{"ms",0},{"run","test"},{"ship","317"},{"target","A"},
                {"revision",1},{"selection",1},{"allowed",allowed},{"min",18000},{"max",30000},
                {"orbit",20000},{"keep",50000},{"margin",1500},{"horizonMs",1500},{"ttlMs",30000}};
        }
        static Map Frame(int ms,int distance=25000,string mode="none",int v=0)
        {
            return new Map{{"op","frame"},{"ms",ms},{"captured",ms},{"run","test"},{"ship","317"},
                {"revision",1},{"selection",1},{"target","A"},{"validation","shadow_match"},
                {"focusSafe",true},{"mouseBusy",false},{"authority",true},{"distance",distance},
                {"radial",v},{"mode",mode},{"modeTarget","A"},{"modeRange",mode=="W"?20000:50000}};
        }
        static Map Expect(Map m,string reason,string key=null)
        {
            var r=Json.Parse(Json.Encode(engine.Handle(m))).AsMap();
            if(!Equals(r["reason"],reason)||!Equals(r["key"],key)||!Equals(r["shadow"],true))
                throw new Exception("expected "+reason+" / "+key+" got "+Json.Encode(r));
            checks++;
            return r;
        }
        static void Start(string allowed="WE")
        {
            engine=new CombatReflex();
            Expect(Order(allowed),"start");
            Expect(Frame(100),"verify_again");
        }
        static void Reject(string field,object value,string reason)
        {
            Start();
            var f=Frame(200);f[field]=value;
            Expect(f,reason);
            Expect(Frame(300),"inactive");
        }
        internal static void Run()
        {
            Reject("focusSafe",false,"input_busy");
            Reject("mouseBusy",true,"input_busy");
            Reject("authority",false,"no_authority");
            Reject("validation","ambiguous","target_unconfirmed");
            Reject("target","B","target_unconfirmed");
            Reject("selection",2,"target_unconfirmed");
            Reject("ship","other","wrong_owner");
            Reject("run","old","wrong_owner");
            Reject("revision",2,"wrong_owner");
            Reject("captured",100,"invalid_capture");
            Reject("captured",201,"invalid_captured");
            Reject("ms",90,"clock_regression");
            Reject("mode","unknown","hud_unknown");
            Reject("radial","bad","invalid_radial");
            Start("QWE");
            var gap=Frame(200); gap["radial"]=null;Expect(gap,"await_radial");
            Expect(Frame(300),"verify_again");
            Expect(Frame(400,34000),"would_switch","Q");
            Start();var old=Frame(800);old["captured"]=299; Expect(old,"invalid_capture");
            Start();Expect(Frame(601),"stale");
            Start();Expect(Frame(200,34000),"outside_delegation");
            Start("QWE");Expect(Frame(200,34000),"would_switch","Q");
            Expect(Frame(300,33000,"Q"),"confirmed");
            Expect(Frame(400,29200,"Q"),"maintain");
            Expect(Frame(500,27000,"Q"),"cooldown");
            Expect(Frame(900,27000,"Q"),"cooldown");
            Expect(Frame(1200,27000,"Q"),"would_switch","W");
            Expect(Frame(1300,25000,"W"),"confirmed");
            Expect(Frame(1400,25000,"none"),"external_change");
            Start();
            var f=Frame(400,21000,"none",-1800);f["captured"]=200;
            if(!Equals(Expect(f,"would_switch","E")["forecastM"],17940))throw new Exception("prediction");
            Expect(Frame(500,17000),"await_hud");
            Expect(Frame(600,17000,"E"),"confirmed");
            Expect(Frame(1000,19000,"E"),"maintain");
            Expect(Frame(1400,20000,"E"),"would_switch","W");
            var other=Frame(1500,20000,"W");other["modeTarget"]="B";
            Expect(other,"hud_other_target");
            Start();Expect(Frame(200),"would_switch","W");
            for(int t=300;t<2200;t+=100)Expect(Frame(t),"await_hud");
            Expect(new Map{{"op","tick"},{"ms",2200}},"hud_timeout");
            Start();Expect(new Map{{"op","tick"},{"ms",601}},"stale");
            Start();Expect(Frame(200),"would_switch","W");
            Expect(new Map{{"op","pause"}},"pilot_pause");
            Expect(Frame(300),"inactive");
            var update=Order();update["op"]="update";update["revision"]=2;update["ms"]=400;
            update["target"]="B";Expect(update,"invalid_delegation");
            update["selection"]=2;Expect(update,"update");
            Expect(Frame(500),"wrong_owner");
            Expect(new Map{{"op","revoke"}},"revoke");
            update["revision"]=3;update["ms"]=600;
            Expect(update,"invalid_transition");Expect(Frame(700),"inactive");
            engine=new CombatReflex();Expect(Order("WEF"),"invalid_allowed");
            var o=Order();o["ttlMs"]=120;Expect(o,"start");Expect(Frame(120),"expired");
            Start();Expect(new Map{{"op","stop"}},"stop");Expect(Frame(200),"inactive");
            Start();Expect(Frame(200),"would_switch","W");
            var bad=Frame(300,25000,"W");bad["modeRange"]=500;
            Expect(bad,"hud_wrong_range");Expect(Frame(400),"inactive");
            Start();Expect(Frame(200),"would_switch","W");
            var next=Order();next["op"]="update";next["revision"]=2;next["ms"]=300;
            Expect(next,"update");
            var fresh=Frame(400);fresh["revision"]=2;
            Expect(fresh,"verify_again");
            fresh["captured"]=500;fresh["ms"]=500;Expect(fresh,"cooldown");
            Start();var unknown=Frame(200);unknown["x"]=100;
            if(!Equals(Json.Parse(Json.Encode(engine.Handle(unknown))).AsMap()["state"],"paused"))
                throw new Exception("coordinates not rejected");
            Expect(Frame(300),"inactive");
            Start();var belt=Frame(200,18000,"W",-1257);belt["modeRange"]=30000;
            Expect(belt,"hud_wrong_range");Expect(Frame(300),"inactive");
            Console.WriteLine("PASS {0} assertions, shadow only",checks);
        }
    }
}
