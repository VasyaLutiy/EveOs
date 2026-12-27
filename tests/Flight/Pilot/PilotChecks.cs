using System;
using System.Collections.Generic;
using System.IO;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    static partial class PilotProgram
    {
        static void Deny(Action run,string expected)
        {
            try { run(); } catch(Exception e) { if(e.Message==expected) return; throw; }
            throw new Exception("expected_denial_"+expected);
        }
        static Map ThreadReply()
        {
            return new Map{{"isolatedDynamicTools",true},{"modelProvider","openai"},{"model",Model},{"approvalPolicy","never"},
                {"sandbox",new Map{{"type","readOnly"}}},{"instructionSources",new object[0]},
                {"thread",new Map{{"id","t"},{"ephemeral",true},{"turns",new object[0]}}}};
        }
        static void CompatibilityChecks()
        {
            const string rest=" (Windows 10.0; x86_64) unknown (eveos_pilot; 0.3.0)";
            Verify(RequireCli("eveos_pilot/0.180.0"+rest)=="0.180.0","checked_cli");
            foreach(var agent in new[]{"eveos_pilot/0.179.0"+rest,"eveos_pilot/0.181.0"+rest,"eveos_pilot/0.180.01"+rest,
                "eveos_pilot/10.180.0"+rest,"eveos_pilot/0.180.0-beta"+rest,"eveos_pilot/0.180.0+1"+rest,"eveos_pilot/0.180"+rest,
                "eveos_pilot/0.181.0 (Windows; x86_64) unknown (eveos_pilot; 0.180.0)","eveos_pilot (0.180.0)","0.180.0","",null}) {
                Deny(()=>RequireCli(agent),"unsupported_cli");
            }
            try { RequireCli("eveos_pilot/0.181.0"+rest); }
            catch(UnsupportedCli e) { Verify(e.Detail.Contains("0.181.0") && e.Detail.Contains("0.180.0"),"cli_detail"); }
            try { RequireCli(null); }
            catch(UnsupportedCli e) { Verify(e.Detail.Contains("неизвестной") && e.Detail.Contains("0.180.0"),"cli_detail"); }
            Console.WriteLine("PASS / exact CLI release, similar and missing versions denied, both versions named");

            Verify(IsolatedThread(ThreadReply())=="t","isolated_thread");
            var broken=new List<Action<Map>>{
                m=>m.Remove("isolatedDynamicTools"),m=>m["isolatedDynamicTools"]=false,m=>m["isolatedDynamicTools"]="true",
                m=>m["instructionSources"]=new object[]{"AGENTS.md"},m=>m["approvalPolicy"]="on-request",m=>m["model"]="other",
                m=>m["modelProvider"]="other",m=>m["sandbox"]=new Map{{"type","workspaceWrite"}},
                m=>m["thread"].AsMap()["ephemeral"]=false,m=>m["thread"].AsMap()["parentThreadId"]="p",
                m=>m["thread"].AsMap()["turns"]=new object[]{new Map()}};
            foreach(var spoil in broken) {
                var reply=ThreadReply();spoil(reply);
                Deny(()=>IsolatedThread(reply),"thread_isolation");
            }
            Console.WriteLine("PASS / "+broken.Count+" replies without confirmed isolation denied");
        }
        static void SelfTest()
        {
            CompatibilityChecks();
            Verify(OutputSchema().Items("required",4).Length==4,"schema");
            Verify(!Timely("old","current",false) && !Timely("current","current",true),"stale_hint");
            bool paused=false;
            string message;
            var inbox=new OperatorInbox("active",()=>paused=true);
            inbox.Submit("/hint test");
            Verify(!inbox.Next("foreign",out message) && inbox.Next("active",out message) && message=="test","wrong_inbox");
            inbox.Submit("/hint stale");
            inbox.Submit("/stop");
            Verify(paused && !inbox.Next("active",out message),"hint_after_stop");
            Verify(!inbox.Submit("/hint closed"),"closed_inbox");
            var full=new OperatorInbox("active",()=>{});
            for(int i=0;i<4;i++)Verify(full.Submit("/hint test"),"hint_capacity");
            Verify(!full.Submit("/hint overflow"),"hint_overflow");
            Deny(()=>CheckIds(new Map{{"threadId","fresh"},{"turnId","old"}},"fresh","current"),"foreign_turn");
            var file=Path.GetTempFileName();
            try { Deny(()=>SkillLibrary.ReadSnapshot(Skill,file),"skill_changed"); } finally { File.Delete(file); }
            Console.WriteLine("PASS / schema, skill version, stale hint and foreign turn");
            using(var owner=new InputAuthority(15000))
            using(var stage=new PanelStage(owner,"t1","DOCK")) {
                foreach(string tool in new[]{"shell","apply_patch","spawn_agent","mcp_tool","eveos_press_key"})
                    Deny(()=>stage.Invoke("bad",tool,new Map()),"tool_denied_or_duplicate");
                Deny(()=>stage.Validate("{\"status\":\"done\",\"frame\":null,\"fact\":\"done\",\"reason\":null}"),"unverified_done");
                stage.Invoke("w","eveos_get_window",new Map());
                stage.Invoke("s","eveos_screenshot",new Map());
                Deny(()=>stage.Invoke("s","eveos_screenshot",new Map()),"tool_denied_or_duplicate");
                Deny(()=>stage.Invoke("b","eveos_click",new Map{{"x",2},{"y",2},{"frame",stage.Frame}}),"outside_order");
                Deny(()=>stage.Invoke("c","eveos_click",new Map()),"repeat_denied");
                Verify(owner.Effects==0,"unexpected_input");
                owner.Pause();
            }
            Console.WriteLine("PASS / tool restrictions, false done, duplicate, wrong target, retry");
            PanelStage.TestRoundtrip();
        }
    }
}
