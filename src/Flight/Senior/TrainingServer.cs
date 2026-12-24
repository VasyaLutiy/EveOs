using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    sealed partial class SeniorFiles
    {
        // The training adapter accepts a skill name, never a path, command or tool from Senior's catalog.
        internal object Train(string tool,Map args)
        {
            Check(rights.Training("read"),"training_disabled");
            if(tool=="list_skills") {
                args.Only("");
                return new {skills=rights.Names(library.Folder)};
            }
            string name=args.Str("name");
            bool create=tool=="create_skill";
            if(create) Check(rights.Training("create") && rights.Learned(name),"create_denied");
            else Check(rights.Available(name,library.Folder),"skill_denied");
            if(tool=="read_skill") {
                args.Only("name");
                var data=SkillLibrary.Read(name,Current(name));
                return new {name,revision=Digest(data),markdown=Decode(data).Replace("\r\n","\n")};
            }
            string revision=null;
            string body=(args.Get("body") as string??"").Replace("\r\n","\n");
            Check(!body.StartsWith("---\n") && body.Trim().Length>0,"provide_body_without_header");
            string header;
            if(create) {
                args.Only("name description body");
                string description=(args.Get("description") as string??"").Trim();
                Check(description.Length>0 && description.Length<=512 && !Regex.IsMatch(description,@"[\p{C}\p{Zl}\p{Zp}]"),"invalid_description");
                header="---\nname: "+name+"\ndescription: "+Json.Encode(description)+"\n---\n";
            } else {
                Check(tool=="update_skill" && rights.Training("update"),"update_denied");
                args.Only("name revision body");
                revision=args.Str("revision");
                var data=SkillLibrary.Read(name,Current(name));
                Check(Digest(data)==revision,"changed_read_again");
                header=Header(Decode(data).Replace("\r\n","\n"));
            }
            string text=header+"\n"+body.Trim()+"\n";
            Publish(name,text,revision);
            return new {name,saved=true,revision=Digest(Utf8.GetBytes(text))};
        }
    }

    // Private stdio server for the interactive EveElite CLI. No access to the input channel.
    static class TrainingServer
    {
        static object Tool(string name,string description,object properties,params string[] required)
        {
            return new {name,description,inputSchema=new {type="object",properties,required,additionalProperties=false}};
        }
        internal static object[] Catalog(RolePolicy policy)
        {
            var list=new List<object>();
            if(!policy.Training("read")) return list.ToArray();
            var name=new {type="string",pattern="^eve-[a-z0-9]+(-[a-z0-9]+)*$",maxLength=64};
            var body=new {type="string",minLength=1,maxLength=65536,description="Complete Markdown body without YAML frontmatter."};
            list.Add(Tool("list_skills","List available pilot skills.",new Map()));
            list.Add(Tool("read_skill","Get current SKILL.md and revision for an edit.",new {name},"name"));
            if(policy.Training("update"))
                list.Add(Tool("update_skill","Update the project pilot skill. Read it first. Preserve unrelated body sections. Stale revision is rejected.",
                    new {name,revision=new {type="string",pattern="^[A-F0-9]{64}$"},body},"name","revision","body"));
            if(policy.Training("create") && policy.AcceptsLearned)
                list.Add(Tool("create_skill","Create a new named pilot skill. Existing names are rejected.",
                    new {name,description=new {type="string",maxLength=512},body},"name","description","body"));
            return list.ToArray();
        }
        static void Send(object message) {Console.WriteLine(Json.Encode(message));Console.Out.Flush();}
        internal static int Serve(RolePolicy policy,SeniorFiles files)
        {
            Console.InputEncoding=new UTF8Encoding(false);
            Console.OutputEncoding=new UTF8Encoding(false);
            bool initialized=false;
            string line;
            while((line=Console.ReadLine())!=null) {
                object id=null;
                try {
                    var m=Json.Parse(line).AsMap();
                    if(!m.ContainsKey("id")) continue;
                    id=m["id"];
                    var method=m.Str("method");
                    var p=m.Get("params") as Map??new Map();
                    object result;
                    if(method=="initialize") {
                        initialized=true;
                        string protocol=p.Str("protocolVersion");
                        if(protocol!="2024-11-05" && protocol!="2025-03-26" && protocol!="2025-06-18") protocol="2025-11-25";
                        result=new {protocolVersion=protocol,capabilities=new {tools=new {listChanged=false}},
                            serverInfo=new {name="EveOS.Skills",version="1.1.0"}};
                    } else if(method=="ping") result=new Map();
                    else if(initialized && method=="tools/list") result=new {tools=Catalog(policy)};
                    else if(initialized && method=="tools/call") {
                        bool failed=false;
                        object data;
                        try { data=files.Train(p.Str("name"),p.Get("arguments") as Map??new Map()); }
                        catch(Exception e) {
                            failed=true;
                            data=new {error=(e is InvalidDataException || e is ArgumentException || e is InvalidOperationException) &&
                                Regex.IsMatch(e.Message,@"\A[a-z_]{1,64}\z")?e.Message:"skill_unavailable"};
                        }
                        result=new {isError=failed,content=new[]{new {type="text",text=Json.Encode(data)}}};
                    } else {
                        Send(new {jsonrpc="2.0",id,error=new {code=-32601,message="Method not found"}});continue;
                    }
                    Send(new {jsonrpc="2.0",id,result});
                } catch(Exception) { Send(new {jsonrpc="2.0",id,error=new {code=-32602,message="Invalid request"}}); }
            }
            return 0;
        }
    }
}
