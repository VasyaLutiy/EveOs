using System;
using System.IO;
using System.Collections.Generic;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    sealed partial class PanelStage
    {
        // Deterministic stand-in for the model only. Use the same host tools and JSON validator.
        internal static void Simulate(PanelLink l,string goal)
        {
            var r=l.Route;
            using(var owner=new InputAuthority(15000))
            using(var s=new PanelStage(owner,Guid.NewGuid().ToString("N"),goal,r)) {
                s.Invoke("1","eveos_get_window",new Map());
                s.Invoke("2","eveos_screenshot",new Map());
                s.Invoke("3","eveos_identify",new Map{{"frame",s.Frame},{"position",r.Position},{"check",r.Mark}});
                if(!r.ReadOnly) {
                    s.Invoke("4","eveos_click",new Map{{"x",s.targetX+100},{"y",180},{"frame",s.Frame}});
                    s.Invoke("5","eveos_screenshot",new Map());
                }
                var result=s.Validate(Json.Encode(new {status=r.Away?"need_order":"done",frame=s.Frame,
                    fact=r.Home?"HOME "+r.Mark:r.Away?null:goal+" "+s.code,reason=r.Away?"outside_system":null}));
                owner.Pause();
                PilotProgram.Verify(owner.Mode==ControlMode.Paused && (!r.ReadOnly || owner.Effects==0),"unexpected_effect");
                l.Done=Equals(result["status"],"done");
            }
        }
        internal static void CheckObservation()
        {
            var r=new RoutePanel("","SUN","DOCK");
            using(var owner=new InputAuthority(15000))
            using(var s=new PanelStage(owner,"test","DOCK",r)) {
                s.Invoke("1","eveos_get_window",new Map());
                s.Invoke("2","eveos_screenshot",new Map());
                try {
                    s.Invoke("3","eveos_identify",new Map{{"frame",s.Frame},{"position","OUTSIDE"},{"check",r.Mark}});
                    throw new Exception("stale_observation");
                } catch(InvalidOperationException e) { if(e.Message!="unverified_position") throw; }
                s.Invoke("4","eveos_identify",new Map{{"frame",s.Frame},{"position","SUN"},{"check",r.Mark}});
                s.Invoke("5","eveos_screenshot",new Map());
                try {
                    s.Invoke("6","eveos_click",new Map{{"frame",s.Frame},{"x",s.targetX+100},{"y",180}});
                    throw new Exception("stale_identification");
                } catch(InvalidOperationException e) { if(e.Message!="route_input_denied") throw; }
                PilotProgram.Verify(owner.Effects==0,"stale_input");
                owner.Pause();
            }
        }
    }

    static partial class SeniorProgram
    {
        static void Show(Director d)
        {
            while(d.HasOutput) Console.WriteLine("TRAINER / "+d.Pop());
        }
        static int CheckHandoff(bool live)
        {
            string root=SeniorBrain.DirectoryForTurn();
            var runs=new List<PanelLink>();
            Action<PanelLink,string> fly=(l,t)=>{
                runs.Add(l);
                if(!live) { PanelStage.Simulate(l,t);return; }
                try { Launch(l,t); }
                catch(InvalidOperationException ex) {
                    Console.Error.WriteLine("PILOT / "+PilotRpc.Safe(ex.Message));
                    throw;
                }
            };
            try {
                var p=Sample();
                p.Recent.Add("outdated private chat");
                p.Preference="old tip";
                long now=Now();
                string id;
                using(var vault=new Vault(root)) {
                    var d=new Director(p,vault.Save,null,fly,now);
                    d.Receive(Message(1,"/mission",now),now);
                    Settle(d,now,live?180000:5000);Show(d);
                    Require(p.Mission.State=="manual" && !p.Running && runs.Count==1,"departure");
                    id=p.Mission.Id;
                    now=Now();
                    d.Receive(Message(2,"/move sun",now),now);Show(d);
                    Require(p.Mission.Position=="SUN" && p.Mission.LastSeen=="OUTSIDE","manual_move");
                }
                using(var vault=new Vault(root)) {
                    p=vault.Load();now=Now();
                    var d=new Director(p,vault.Save,null,fly,now);
                    d.Tick(now);
                    Require(!d.Busy && p.Mission.Id==id && p.Mission.Position=="SUN" && p.Mission.LastSeen=="OUTSIDE","reload");
                    Console.WriteLine("RESTORED / "+d.Status(now));
                    d.Receive(Message(2,"/return",now),now);
                    d.Receive(Message(3,"/undock",now),now);
                    Require(!d.Busy && runs.Count==1,"replay");
                    Drain(d);
                    d.Receive(Message(4,"/return",now),now);
                    Settle(d,now,live?180000:5000);Show(d);
                    Require(p.Mission.State=="complete" && p.Mission.LastSeen=="HOME" && runs.Count==2,"return_home");
                    var r=runs[1].Route;
                    var brief=Json.Parse(r.Briefing).AsMap();
                    Require(Equals(brief["origin"],RoutePanel.Station) && Equals(brief["mission_id"],id) &&
                        Equals(brief["last_confirmed_position"],"OUTSIDE") && Equals(brief["objective"],"DOCK") &&
                        Equals(brief["limits"].AsMap()["system_changes"],0) && Equals(brief["limits"].AsMap()["combat"],false)
                        && !r.Briefing.Contains("SUN") && !r.Briefing.Contains("private chat") && !r.Briefing.Contains("old tip")
                        && !r.Briefing.Contains("frame") && !r.Briefing.Contains("image") &&
                        r.Position=="SUN" && r.Identified && r.Attempted,"briefing");
                    if(live) Require(!String.IsNullOrEmpty(runs[1].ThreadId) && runs[1].ThreadId!=runs[0].ThreadId,"thread_reuse");
                    d.Receive(Message(5,"/return",now),now);
                    Require(!d.Busy && runs.Count==2,"duplicate_return");
                    Console.WriteLine("PASS / UNDOCK -> manual SUN -> encrypted reload -> fresh DOCK, no repeated orders");
                    if(!live) EdgeCases(vault);
                }
                return 0;
            } finally {
                File.Delete(Path.Combine(root,"operator.bin"));
                File.Delete(Path.Combine(root,"operator.bin.new"));
                File.Delete(Path.Combine(root,"running.lock"));SeniorBrain.Release(root);
            }
        }
        static void EdgeCases(Vault vault)
        {
            PanelStage.CheckObservation();
            Console.WriteLine("PASS / stale position and superseded frame rejected before input");
            foreach(string where in new[]{"home","away"}) {
                var p=Sample();
                var d=new Director(p,vault.Save,null,PanelStage.Simulate,1);
                d.Receive(Message(1,"/mission",1),1);Settle(d,1);
                d.Receive(Message(2,"/move "+where,2),2);
                d.Receive(Message(3,"/return",3),3);Settle(d,3);
                Require(p.Mission.State==(where=="home"?"complete":"manual") && p.Mission.LastSeen==where.ToUpperInvariant()
                    && p.Mission.Origin==RoutePanel.Station,"read_only");
            }
            Console.WriteLine("PASS / already docked and foreign system, zero clicks");
            var stopped=Sample();
            var cancel=new Director(stopped,vault.Save,null,(link,goal)=>{
                PanelStage.Simulate(link,goal);
                link.Stop(); // A late done cannot authorize the next stage after revocation.
            },1);
            cancel.Receive(Message(1,"/mission",1),1);Settle(cancel,1);
            cancel.Receive(Message(2,"/return",2),2);
            Require(!cancel.Busy && stopped.Mission.State=="uncertain","late_completion");
            cancel.Receive(Message(3,"/end",3),3);
            Require(stopped.Mission==null && !stopped.Running,"trainer_reset");
            Console.WriteLine("PASS / revoked result cannot open the next stage");
            var lost=Sample();
            lost.Mission=new Mission();lost.Running=true;lost.Offset=20;
            var pending=new PanelLink{Route=lost.Mission.Begin("UNDOCK",Now())};
            PanelStage.Simulate(pending,"UNDOCK");
            lost.Mission.Finish(pending,false,Now());
            var interrupted=new PanelLink{Route=lost.Mission.Begin("DOCK",Now())};
            vault.Save(lost);
            PanelStage.Simulate(interrupted,"DOCK"); // Simulate crash before committing the result.
            Require(interrupted.Route.Attempted,"missing_click");
            int launches=0;
            for(int i=0;i<2;i++) {
                var p=vault.Load();
                var d=new Director(p,vault.Save,null,(link,t)=>launches++,10);
                d.Receive(Message(19,"/return",10),10);
                d.Receive(Message(20+i*2,"/return",10),10);
                d.Receive(Message(21+i*2,"/dock",10),10);
                Require(p.Locked && p.Mission.State=="uncertain" && p.Mission.LastSeen=="OUTSIDE" &&
                    !p.Running && !d.Busy && launches==0,"restart_lock");
            }
            Console.WriteLine("PASS / uncommitted result -> locked across two restarts, no replay");
        }
    }
}
