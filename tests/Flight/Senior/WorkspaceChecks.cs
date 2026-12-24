#if CAPTURE_ONLY
using System;
using System.IO;
using System.Drawing;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    static partial class SeniorProgram
    {
        static void WorkspaceChecks(bool codex)
        {
            string folder=SeniorBrain.DirectoryForTurn();
            string root=Directory.CreateDirectory(Path.Combine(folder,"EveElite")).FullName;
            var library=Path.Combine(folder,"pilot","skills");
            try {
                foreach(string id in new[]{"eve-flight","eve-dscan"}) {
                    var dir=Directory.CreateDirectory(Path.Combine(library,id)).FullName;
                    File.Copy(Path.Combine(SkillLibrary.Root,id,"SKILL.md"),Path.Combine(dir,"SKILL.md"));
                }
                var rights=RolePolicy.Parse("{\"version\":1,\"senior\":[\"files_read\",\"files_write\",\"skills_write\"],"+
                    "\"pilot\":[],\"skills\":[\"eve-flight\"]}");
                Func<SeniorFiles> fresh=()=>new SeniorFiles(rights,root,library);
                var files=fresh();
                if(!codex) CheckTraining(root,library,files);
                const string skill="skills/eve-flight/SKILL.md",note="Notes/Идея.md";
                var actual=Path.Combine(root,note);
                if(codex) {
                    Func<string,Intent> ask=text=>SeniorBrain.AnswerFlight(Json.Encode(new {current=text,card="На паузе."}),
                        rights,fresh(),CancellationToken.None);
                    Require(ask("Запиши в Notes/Идея.md мою мысль «Полезно показывать возраст доклада». Только запись.").Kind=="chat" &&
                        File.ReadAllText(actual).Contains("возраст"),"codex_note");
                    Require(ask("Обнови навык eve-flight. Добавь в конец отдельный абзац «Метка учебного стенда ORBIT71». Только правка файла.").Kind=="chat","codex_edit");
                    var next=fresh();
                    Require(File.ReadAllText(next.ResolveSkill("eve-flight")).Contains("ORBIT71"),"codex_skill");
                    VerifyEditedSkill(next);
                    return;
                }
                Func<string,object,bool> call=(name,arg)=>{
                    var response=files.Invoke("workspace_"+name,Json.Parse(Json.Encode(arg)).AsMap());
                    return Equals(Json.Parse(Json.Encode(response)).AsMap()["success"],true);
                };
                Require(call("list",new {path=""}) && call("list",new {path="skills"}) &&
                    call("write",new {path=note,mode="create",text="раз\r\nдва"}) &&
                    !call("write",new {path=note,mode="create",text="overwrite"}) &&
                    !call("write",new {path=note,mode="append",text="blind"}) &&
                    call("read",new {path=note}) && call("write",new {path=note,mode="edit",oldText="два",text="три"}) &&
                    File.ReadAllText(actual)=="раз\r\nтри","note_operation");
                Require(call("read",new {path=note}),"note_read");
                File.AppendAllText(actual,"!");
                Require(!call("write",new {path=note,mode="append",text="late"}) &&
                    File.ReadAllText(actual).EndsWith("!"),"note_conflict");
                foreach(string path in new[]{"../outside.md",@"C:\outside.md","notes/test.md:stream.md","skills/other/SKILL.md",
                    "a/../x.md","x.cmd","AGENTS.md","sKiLLs/x.md","CON.txt",".codex/s.md","AUX/xx.md","sKILLs~1/x.md"})
                    Require(!call("write",new {path,mode="create",text="no"}),"workspace_escape");
                var reader=new SeniorFiles(RolePolicy.Parse("{\"version\":1,\"senior\":[\"files_read\"],\"pilot\":[],\"skills\":[]}"),root,library);
                MustDeny(()=>reader.Invoke("workspace_write",new Map()));
                var original=files.ResolveSkill("eve-flight");
                Require(call("read",new {path=skill}) &&
                    !call("write",new {path=skill,mode="edit",oldText="name: eve-flight",text="name: stealth"}) &&
                    call("write",new {path=skill,mode="append",text="\nTest 317\n"}),"skill_update");
                var published=fresh().ResolveSkill("eve-flight");
                Require(original!=published && original==files.ResolveSkill("eve-flight") &&
                    File.ReadAllText(published).Contains("Test 317") && call("read",new {path=skill}) &&
                    call("write",new {path=skill,mode="edit",oldText="Test 317",text="Test 318"}),"skill_revision");
                var current=fresh().ResolveSkill("eve-flight");
                Require(current!=published && File.ReadAllText(current).Contains("Test 318"),"skill_switch");
                Require(File.ReadAllText(Path.Combine(library,"eve-flight","SKILL.md"))==File.ReadAllText(current) &&
                    !Directory.Exists(Path.Combine(root,"skills","eve-flight")),"skill_project_write");
                File.AppendAllText(current,"tampered");
                MustDeny(()=>fresh().ResolveSkill("eve-flight"));
                Console.WriteLine("PASS / isolated workspace, conflict and permissions, versioned skills, tamper refusal");
            } finally {Directory.Delete(folder,true);}
        }
        static void CheckTraining(string root,string library,SeniorFiles disabled)
        {
            var rights=RolePolicy.Parse("{\"version\":1,\"senior\":[\"files_read\",\"skills_write\"],"+
                "\"training\":[\"read\",\"create\",\"update\"],\"pilot\":[],\"skills\":[\"eve-dscan\",\"learned\"]}");
            var cli=new SeniorFiles(rights,root,library);
            var other=new SeniorFiles(rights,root,library);
            MustDeny(()=>disabled.Train("list_skills",new Map()));
            const string name="eve-simulated-lesson";
            var create=new Map{{"name",name},{"description","Проверка: учебный навык."},{"body","# Первая версия"}};
            foreach(var bad in new[]{"../outside","eve-../x","eve-astero-drones","eve-dscan","EVE-X","eve-","eve-a--b"}) {
                var attempt=new Map(create);attempt["name"]=bad;
                MustDeny(()=>cli.Train("create_skill",attempt));
            }
            cli.Train("create_skill",create);
            MustDeny(()=>cli.Train("create_skill",create));
            Func<string,Map> read=id=>Json.Parse(Json.Encode(cli.Train("read_skill",new Map{{"name",id}}))).AsMap();
            var before=read(name);
            Require(read("eve-dscan").ContainsKey("markdown") && Array.IndexOf(rights.Names(library),name)>=0,"training_discovery");
            string path="skills/"+name+"/SKILL.md";
            other.Invoke("workspace_read",new Map{{"path",path}});
            var edit=new Map{{"name",name},{"revision",before["revision"]},{"body","# Вторая версия"}};
            cli.Train("update_skill",edit);
            MustDeny(()=>cli.Train("update_skill",edit));
            var append=new Map{{"path",path},{"mode","append"},{"text","\nНаблюдение"}};
            Require(Equals(Json.Parse(Json.Encode(other.Invoke("workspace_write",append))).AsMap()["success"],false),"training_conflict");
            other.Invoke("workspace_read",new Map{{"path",path}});
            other.Invoke("workspace_write",append);
            Require(((string)read(name)["markdown"]).Contains("Наблюдение") &&
                File.ReadAllText(other.ResolveSkill(name)).Contains("Вторая версия"),"shared_training_version");
            var source=Path.Combine(library,name,"SKILL.md");
            var frozen=other.ResolveSkill(name);
            edit["revision"]=read(name)["revision"];
            File.AppendAllText(source,"\nНовый текст из проекта\n");
            MustDeny(()=>cli.Train("update_skill",edit));
            Require(((string)read(name)["markdown"]).Contains("Новый текст из проекта") &&
                !SkillLibrary.ReadSnapshot(name,other.ResolveSkill(name)).Contains("Новый текст из проекта") &&
                SkillLibrary.ReadSnapshot(name,cli.ResolveSkill(name)).Contains("Новый текст из проекта"),"skill_source_reload");
            string copy=Directory.CreateDirectory(Path.Combine(root,"skills",name)).FullName;
            File.Copy(frozen,Path.Combine(copy,"SKILL.md"));
            File.WriteAllText(source,File.ReadAllText(source).Replace("name: "+name,"name: eve-other"));
            MustDeny(()=>read(name));
            File.Delete(source);
            MustDeny(()=>read(name));
            Require(other.ResolveSkill(name)==frozen,"mission_keeps_snapshot_without_source");
            MustDeny(()=>new SeniorFiles(rights,root,library).ResolveSkill(name));
            MustDeny(()=>disabled.ResolveSkill("eve-dscan"));
            Require(Array.IndexOf(rights.Names(library),name)<0,"skill_no_fallback");
            Console.WriteLine("PASS / project skills, CLI and senior edits, frozen turn, stale writes and no fallback");
        }
        static void VerifyEditedSkill(SeniorFiles workspace)
        {
            using(var owner=new InputAuthority(5000))
            using(var board=new Bitmap(1280,1024))
            using(var font=new Font("Segoe UI",30,FontStyle.Bold,GraphicsUnit.Pixel)) {
                using(var g=Graphics.FromImage(board)) {
                    g.Clear(Color.FromArgb(14,25,43));
                    g.DrawString("TRAINER / 317 (Astero) / HANGAR / Simbeloud",font,Brushes.White,90,150);
                }
                var permit=new FlightPermit(owner,t=>owner.Grant("mock",1,"run",t,new Demo{TestBoard=board}),Console.WriteLine);
                Require(permit.Claim(true),"workspace_grant");
                var link=new PanelLink{Live=permit,Skills=new[]{"eve-flight"},ResolveSkill=workspace.ResolveSkill,
                    MissionOrder="На виртуальном стенде только get_window и screenshot, без фокуса и ввода. В fact укажи номер корабля с экрана и метку учебного стенда из навыка eve-flight."};
                using(var timer=new Timer(_=>permit.Pulse(),null,0,300)) {
                    try {Launch(link,"SIMULATED WORKSPACE");} finally {permit.End();}
                }
                Console.WriteLine("Synthetic result / "+link.Fact);
                Require(link.Done && owner.Effects==0 && link.Fact.Contains("317") && link.Fact.Contains("ORBIT71"),"pilot_skill_version");
                Console.WriteLine("PASS / Senior Codex wrote a note and updated a skill, new pilot confirmed the marker, no input");
            }
        }
    }
}
#endif
