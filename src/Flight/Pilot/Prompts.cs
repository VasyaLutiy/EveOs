using System;
using System.IO;
using System.Text;

namespace EveOS
{
    // Only the host selects files. No chat, order, skill or tool result is a file name.
    static class Prompts
    {
        static readonly string Root=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
            "..","pilot-control","prompts"));
        static readonly string[] Names={
            "senior","senior-tools","read-only","observer","observer-status","event-review","event-pilot",
            "pilot","pilot-reports","pilot-mission","pilot-flight",
            "training/senior","training/pilot","training/flight","training/route","training/button"
        };
        // Read once per new thread. A running pilot never changes instructions mid-turn.
        internal static string Read(string name)
        {
            return ReadFrom(Root,name);
        }
        internal static string ReadFrom(string root,string name)
        {
            if(Array.IndexOf(Names,name)<0) throw new InvalidOperationException("unknown_prompt");
            string path=Path.Combine(root,name+".md");
            try {
                using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete)) {
                    if(file.Length>65536) throw new InvalidDataException();
                    using(var reader=new StreamReader(file,new UTF8Encoding(false,true),false)) {
                        string text=reader.ReadToEnd().TrimStart('\uFEFF').Trim();
                        if(text.Length==0 || text.IndexOf('\0')>=0) throw new InvalidDataException();
                        return text;
                    }
                }
            } catch(Exception e) {
                if(!(e is IOException || e is UnauthorizedAccessException || e is InvalidDataException ||
                     e is DecoderFallbackException)) throw;
                throw new PromptError(name,e);
            }
        }
        internal sealed class PromptError : InvalidOperationException
        {
            internal readonly string FileName;
            internal PromptError(string name,Exception cause)
                : base("prompt_invalid_"+name.Replace('/','_').Replace('-','_'),cause) { FileName=name+".md"; }
        }
        internal static void Check()
        {
            foreach(string name in Names) Console.WriteLine("OK / "+name+".md / "+Read(name).Length);
        }
        internal static string PilotInstructions(bool live,bool custom,bool mission)
        {
            if(!live) return Read(mission?"training/route":"training/button");
            var reports=Read("pilot-reports")+"\n\n";
            if(custom) return reports+Read("pilot-mission")+"\n"+PilotRuntime.Current.TargetSelection.Briefing();
#if CAPTURE_ONLY
            reports+=Read("training/flight")+"\n\n";
#endif
            return reports+Read("pilot-flight")+"\n"+FlightStage.ReasonCodes;
        }
    }
}
