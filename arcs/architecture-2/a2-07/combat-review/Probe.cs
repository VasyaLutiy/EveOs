#if !CAPTURE_ONLY || !AUTHORITY_TESTS
#error Requires the offline Demo target
#endif
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Globalization;

namespace EveOS {
    static partial class CombatExecutionTests {
        static PveManeuver Trio(int distance, bool third=true, bool match=true){
            return new PveManeuver(new[]{
                new PveContact{Row=226,Selected=true,Name="BloodCollector",Distance=distance,Radial=0},
                new PveContact{Row=245,Name="BloodSeeker",Distance=distance+5000,Radial=0},
                new PveContact{Row=264,Name="BloodSeeker",Distance=distance+9000,Radial=third?(int?)0:null}
            },"BloodCollector",match);
        }
        static Rig ReviewRig(string allowed,int distance,string objective=null){
            var r=new Rig(false,allowed,null,30000,true,objective);
            r.panel.Width=1920;r.panel.Height=1008;r.row=226;r.mode="E";r.group=Trio(distance);
            return r;
        }
        internal static void ProbeLogic(){
            foreach(string objective in new[]{"orbit","keep"})
            foreach(string allowed in new[]{"WE","QWE"})using(var r=ReviewRig(allowed,30000,objective)){
                r.lit=true;
                var a=r.Step(100,30000);
                var b=r.Step(400,30000);
                var c=r.executor.Stopped?"stopped":r.Step(700,30000);
                Console.WriteLine("30km E MWD already active, pulse denied, {0}: {1}, {2}, {3}; objective={4} requiredKey={5} events={6}",
                    allowed,a,b,c,objective,r.executor.RequiredKey??"none",String.Join(",",r.events));
            }
            using(var r=ReviewRig("WE",30000)){
                r.unreadableKeep=true;
                for(int t=100;t<=10000 && !r.executor.Stopped;t+=300){r.permit.Pulse();r.Step(t,30000);}
                Console.WriteLine("waitMs={0} reason={1}",r.executor.WaitingMs,r.executor.WaitReason);
                Console.WriteLine("10s missing setpoint: stopped={0} events={1} last={2}",r.executor.Stopped,r.events.Count,r.log.Last(s=>s.StartsWith("combat frame=")));
            }
            foreach(bool third in new[]{true,false})using(var r=ReviewRig("QWE",10000)){
                r.mode="W";
                var steps=new List<string>();
                for(int t=100;t<=700;t+=300)steps.Add(r.Step(t,10000));
                if(r.mode!="E")throw new Exception("expected Demo E");
                r.group=Trio(10000,third);
                for(int t=1000;t<=2800 && !r.executor.Stopped;t+=300)steps.Add(r.Step(t,10000));
                Console.WriteLine("After E, third radial present={0}: {1}; events={2}",third,String.Join(",",steps),String.Join(",",r.events));
                Console.WriteLine("feedback={0} forecastGap={1}",Json.Encode(r.executor.LastManeuver),r.executor.ForecastGap??"none");
            }
            using(var r=ReviewRig("QWE",10000)){
                r.mode="W";
                for(int t=100;t<=700;t+=300)r.Step(t,10000);
                if(r.mode!="E")throw new Exception("expected Demo E");
                r.unreadableKeep=true;
                string result="";
                for(int t=1000;t<=3100 && !r.executor.Stopped;t+=300)result=r.Step(t,10000);
                Console.WriteLine("After E, range unreadable 2400 ms after command: {0}, stopped={1}",result,r.executor.Stopped);
                Console.WriteLine("feedback={0}",Json.Encode(r.executor.LastManeuver));
            }
            using(var r=ReviewRig("WE",13500)){
                r.Step(100,13500);
                Console.WriteLine("Group E at 13500 m: "+r.Step(400,13500));
            }
            using(var r=new Rig(false,"WE",null,30000,false)){
                r.panel.Width=1920;r.panel.Height=1008;r.row=226;r.mode="E";
                r.Step(100,13500);
                Console.WriteLine("Single E at 13500 m: "+r.Step(400,13500));
            }
            using(var r=ReviewRig("QWE",10000)){
                r.group=Trio(10000,false);
                r.Step(100,10000);
                string result=r.Step(400,10000);
                Console.WriteLine("10km, third radial missing: {0} HUD={1} events={2}",result,r.executor.GroupHudTarget,r.events.Count);
            }
            using(var r=ReviewRig("QWE",10000)){
                for(int t=100;t<=1600;t+=300){
                    r.time=t;
                    var f=new Dictionary<string,object>{{"op","frame"},{"captured",t},{"run","run"},{"ship","317"},
                        {"selection",1},{"revision",1},{"target",PveManeuver.Target},{"validation","shadow_match"},
                        {"focusSafe",true},{"mouseBusy",false},{"mode","E"},{"modeTarget",PveManeuver.Target},{"modeRange",30000}};
                    var result=r.executor.Observe(t,f,"unknown",90,226,r.group);
                    if(t==100 || t==1600)Console.WriteLine("Pulse denied, MWD unknown but capacitor known, t={0}: {1}",t,result);
                }
            }
            Console.WriteLine("cursor x=1600 y=900 blocks={0}",MissionStage.CursorBlocksCombat(1600,900));
        }
    }
    static class CombatReview {
        static int? Number(string s){return s==""?(int?)null:int.Parse(s);}
        static void Main(string[] args){
            System.Threading.Thread.CurrentThread.CurrentCulture=CultureInfo.InvariantCulture;
            CombatExecutionTests.ProbeLogic();
            if(!File.Exists(args[0])){Console.WriteLine("Field trace unavailable");return;}
            var lines=File.ReadAllLines(args[0]);
            var header=CombatFrameProfile.Header.Split(',');
            var profiles=lines.Where(l=>l.Contains("combat profile=") && !l.Contains("cursor_on_overview"))
                .Select(l=>l.Split('=')[1].Split(',')).ToArray();
            var groups=lines.Where(l=>l.Contains("pve selected=")).ToArray();
            if(profiles.Length!=groups.Length || profiles.Length!=70 || profiles.Any(p=>p.Length!=header.Length))
                throw new Exception("unexpected trace");
            foreach(string phase in new[]{"total","capture","scale","movement","selectedDistance","itemName","decision","jsonEncode","jsonParse","metaParse"}){
                int index=Array.IndexOf(header,phase+"Ms");
                Console.WriteLine("{0} avg ms = {1:F3}",phase,profiles.Average(p=>p[index]==""?0:double.Parse(p[index])));
            }
            var choices=new List<string>();
            int pairs=0;
            for(int i=0;i<groups.Length;i++){
                var g=groups[i];
                if(int.Parse(profiles[i][0])!=826+i)throw new Exception("frame order");
                int selected=int.Parse(Regex.Match(g,@"selected=(\d+)").Groups[1].Value);
                var contacts=Regex.Matches(g,@"(\d+)/(Blood\w+)/(\d*)/(-?\d*)").Cast<Match>().Select(m=>
                    new PveContact{Row=int.Parse(m.Groups[1].Value),Name=m.Groups[2].Value,
                        Selected=selected==int.Parse(m.Groups[1].Value),Distance=Number(m.Groups[3].Value),
                        Radial=Number(m.Groups[4].Value)}).ToArray();
                if(contacts.Length!=3)throw new Exception("contact count");
                // Isolate choice only. Assume a matching panel without changing Overview
                // distances. The actual capture age is approximated by total profiled time.
                var candidate=new PveManeuver(contacts,"BloodCollector",true);
                string key;
                candidate.Choose((int)Math.Round(double.Parse(profiles[i][3])),out key);
                if(key!=null && choices.LastOrDefault()!=null)pairs++;
                choices.Add(key);
            }
            Console.WriteLine("Assuming ItemMatches only: "+String.Join(", ",choices.GroupBy(x=>x).Select(g=>(g.Key??"incomplete")+"="+g.Count()))+"; consecutive complete pairs="+pairs);
        }
    }
}
