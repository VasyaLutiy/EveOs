using System;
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
        static void SelfTest()
        {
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
