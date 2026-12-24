using System;
using System.IO;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    static partial class PilotProgram
    {
        internal const string Model="gpt-6.3-astra",Skill="eve-flight";
        const string Version="0.179.0";
        static readonly string Root=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,".."));
        internal static void Verify(bool ok,string reason)
        {
            if(!ok) throw new InvalidOperationException(reason);
        }
        internal static void Initialize(PilotRpc rpc)
        {
            var init=rpc.Sync("initialize",new {clientInfo=new {name="eveos_pilot",version="0.3.0"},
                capabilities=new {experimentalApi=true}});
            rpc.Send(new {method="initialized"});
            Verify(init.Str("userAgent").Contains(Version),"unsupported_cli");
            Console.WriteLine("CLI "+Version+" / stdio");
            var account=rpc.Sync("account/read",new {refreshToken=false}).Get("account") as Map;
            bool login=account!=null && Equals(account.Get("type"),"chatgpt");
            Console.WriteLine("ChatGPT account: "+login);
            var models=rpc.Sync("model/list",new {includeHidden=true,limit=200});
            var selected=((object[])models["data"]).Cast<Map>().FirstOrDefault(m=>Equals(m.Get("model"),Model));
            bool ok=selected!=null && ((object[])selected["supportedReasoningEfforts"]).Cast<Map>()
                .Any(e=>Equals(e.Get("reasoningEffort"),"low")) && ((object[])selected["inputModalities"]).Contains("image");
            Console.WriteLine(Model+" / low: "+ok);
            Verify(login && ok,"profile_not_ready");
        }
        static string Check(PilotRpc rpc,string folder,bool mission=false,bool live=false,string[] selected=null,Func<string,string> resolve=null,bool events=false,string order=null)
        {
            Initialize(rpc);
            bool custom=selected!=null;
            var names=selected??new[]{Skill};
            if(resolve==null) resolve=rpc.TurnSkills.Resolve;
            Verify(!live || (custom?RolePolicy.Current.Dispatch:RolePolicy.Current.Flight) &&
                names.All(RolePolicy.Current.Skill),"profile_denied");
            if(names.Length!=0) {
                rpc.Sync("skills/extraRoots/set",new {extraRoots=names.Select(n=>Path.GetDirectoryName(resolve(n))).ToArray()});
                var list=rpc.Sync("skills/list",new {cwds=new[]{folder},forceReload=true});
                var skills=((object[])list["data"]).Cast<Map>().SelectMany(e=>((object[])e["skills"]).Cast<Map>());
                foreach(var name in names) {
                    var matches=skills.Where(s=>Equals(s.Get("name"),name) && Equals(s.Get("enabled"),true)).ToArray();
                    Verify(matches.Length==1 && String.Equals(Path.GetFullPath((string)matches[0]["path"]),resolve(name),
                        StringComparison.OrdinalIgnoreCase),"untrusted_skill_path");
                }
            }
            var tools=custom?MissionStage.Catalog(RolePolicy.Current,order):live?FlightStage.Tools():PanelStage.Tools(mission);
            if(live) tools=PilotReports.Attach(tools,events);
            var response=rpc.Sync("thread/start",new {cwd=folder,model=Model,modelProvider="openai",
                ephemeral=true, isolatedDynamicTools=true, allowProviderModelFallback=false, environments=new object[0],
                sandbox="read-only",approvalPolicy="never",dynamicTools=tools,
                baseInstructions=Prompts.Read(live?"pilot":"training/pilot"),
                developerInstructions=Prompts.PilotInstructions(live,custom,mission)+(events?"\n"+Prompts.Read("event-pilot"):"")});
            return IsolatedThread(response);
        }
        internal static string IsolatedThread(Map response)
        {
            Console.WriteLine("Thread: isolated="+response.Get("isolatedDynamicTools")+" model="+response.Get("model")+
                " sandbox="+response.Get("sandbox").AsMap().Get("type")+" approval="+response.Get("approvalPolicy"));
            var thread=response["thread"].AsMap();
            Verify(Equals(response.Get("isolatedDynamicTools"),true) && Equals(thread.Get("ephemeral"),true)
                && Equals(response.Get("modelProvider"),"openai") && Equals(response.Get("model"),Model)
                && Equals(response["sandbox"].AsMap().Get("type"),"readOnly") && Equals(response.Get("approvalPolicy"),"never")
                && thread.Get("parentThreadId")==null && ((object[])thread["turns"]).Length==0,"thread_isolation");
            return thread.Str("id");
        }
#if CAPTURE_ONLY
        static int Main(string[] args)
        {
            DScanFixture.LoseFocusAfterTwo=false;
            if(args.Length==0 || !new[]{"--test","--check","--verify","--run","--interrupt"}.Contains(args[0]) ||
                (args[0]=="--run" ? args.Length!=2 || (args[1]!="DOCK" && args[1]!="UNDOCK") : args.Length!=1)) {
                Console.Error.WriteLine(@".\cmd_runners\flight\Run-Pilot.cmd --test | --check | --verify | --interrupt | --run DOCK|UNDOCK");
                return 2;
            }
            string folder=Path.Combine(Path.GetTempPath(),"eveos-pilot-"+Guid.NewGuid().ToString("N"));
            try {
                var source=new SkillLibrary(SkillLibrary.Root);
                SkillLibrary.Read(Skill,source.Source(Skill));
                if(args[0]=="--test") {
#if FLIGHT_CHECKS
                    SelfTest(); return 0;
#else
                    return 2;
#endif
                }
                Directory.CreateDirectory(folder);
                using(var rpc=new PilotRpc(folder)) {
                    string thread=Check(rpc,folder);
                    if(args[0]=="--check") return 0;
                    if(args[0]=="--run") { RunTurn(rpc,thread,args[1],false,false); return 0; }
                    if(args[0]=="--verify" || args[0]=="--interrupt") {
                        RunTurn(rpc,thread,"UNDOCK",true,false);
                        if(args[0]=="--interrupt") return 0;
                    }
                }
                using(var rpc=new PilotRpc(folder)) {
                    string thread=Check(rpc,folder);
                    RunTurn(rpc,thread,"DOCK",false,true);
                }
                return 0;
            } catch(Exception e) { Console.Error.WriteLine("STOP / "+PilotRpc.Safe(e.GetBaseException().Message));return 1; }
            finally {
                try { Directory.Delete(folder,false); } catch(IOException) {} catch(UnauthorizedAccessException) {}
            }
        }
#endif
    }
}
