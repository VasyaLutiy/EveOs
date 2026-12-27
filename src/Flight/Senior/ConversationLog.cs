using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace EveOS
{
    // The operator writes from a phone and cannot copy the chat. This local file lets
    // an engineer follow a failure without them. It holds text only: no token, no chat or
    // user id, no image. It never leaves the computer and /forget deletes it.
    sealed class ConversationLog
    {
        internal const string FileName="conversation.log";
        internal const int MaxBytes=1024*1024,KeepDays=7,MaxText=2400;
        static readonly UTF8Encoding Utf8=new UTF8Encoding(true); // A mark, so Windows tools read Russian at once.
        readonly object gate=new object();
        readonly string path,run;
        readonly string[] ids;
        readonly string token;
        readonly Func<DateTime> clock;
        readonly int limit;
        DateTime oldest=DateTime.MaxValue;
        bool warned;
        internal ConversationLog(string folder,string runId,Profile profile,Func<DateTime> utc=null,int maxBytes=MaxBytes)
        {
            path=Path.Combine(folder,FileName);
            run=runId.Length>8?runId.Substring(0,8):runId;
            token=profile.Token;
            ids=new[]{profile.Chat,profile.User,profile.Bot}.Where(n=>n>0).Distinct()
                .Select(n=>n.ToString(CultureInfo.InvariantCulture)).ToArray();
            clock=utc??(()=>DateTime.UtcNow);limit=maxBytes;
            lock(gate) Guard(()=>{Read();Trim();});
        }
        internal string Clean(string text)
        {
            if(text==null) return "";
            if(!String.IsNullOrEmpty(token)) text=text.Replace(token,"[скрыто]");
            text=Regex.Replace(text,@"(?i)[0-9]{5,20}:[a-z0-9_-]{25,}|sk-[a-z0-9_-]{15,}|wsk_live_\S*|bearer\s+\S+|"+
                @"data:image\S*|base64,\S*|[a-z0-9+/=_-]{60,}","[скрыто]");
            foreach(string id in ids) text=Regex.Replace(text,"(?<![0-9])"+id+"(?![0-9])","[скрыто]");
            text=Regex.Replace(text,@"\s*[\r\n]+\s*"," / ");
            text=Regex.Replace(text,@"[\p{Cc}\p{Zl}\p{Zp}]"," ").Trim();
            return text.Length>MaxText?text.Substring(0,MaxText)+"…":text;
        }
        internal void Write(string who,string text)
        {
            lock(gate) Guard(()=>{
                var now=clock();
                string line=now.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'",CultureInfo.InvariantCulture)+" "+run+" "+who+" | "+Clean(text)+"\r\n";
                Trim();
                using(var file=new FileStream(path,FileMode.Append,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete)) {
                    var bytes=(file.Length==0?Utf8.GetPreamble():new byte[0]).Concat(Utf8.GetBytes(line)).ToArray();
                    file.Write(bytes,0,bytes.Length);
                }
                if(oldest==DateTime.MaxValue) oldest=now;
            });
        }
        // False means that the text may still be on disk. The operator must hear that.
        internal bool Forget()
        {
            lock(gate) return Guard(()=>{Erase(Path.GetDirectoryName(path));oldest=DateTime.MaxValue;});
        }
        internal static void Erase(string folder)
        {
            File.Delete(Path.Combine(folder,FileName));
            File.Delete(Path.Combine(folder,FileName+".new"));
        }
        // A full disk or an open editor must not stop the flight service.
        bool Guard(Action work)
        {
            try { work();return true; }
            catch(IOException) {} catch(UnauthorizedAccessException) {}
            if(!warned) {warned=true;Console.Error.WriteLine("Журнал разговора "+FileName+" недоступен. Служба работает без него.");}
            return false;
        }
        static DateTime Stamp(string line)
        {
            DateTime at;
            int end=line.IndexOf(' ');
            return end>0 && DateTime.TryParseExact(line.Substring(0,end),"yyyy-MM-dd'T'HH:mm:ss.fff'Z'",CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out at)?at:DateTime.MinValue;
        }
        void Read()
        {
            if(!File.Exists(path)) return;
            using(var reader=new StreamReader(path,Utf8)) {
                string first=reader.ReadLine();
                oldest=first==null?DateTime.MaxValue:Stamp(first);
            }
        }
        void Trim()
        {
            var info=new FileInfo(path);
            if(!info.Exists) {oldest=DateTime.MaxValue;return;}
            var cut=clock().AddDays(-KeepDays);
            bool large=info.Length>limit;
            if(!large && oldest>=cut) return;
            var kept=new List<string>();
            long size=0;
            // Newest first. A large file shrinks to half, so this work stays rare.
            foreach(string line in File.ReadAllLines(path,Utf8).Reverse()) {
                size+=Utf8.GetByteCount(line)+2;
                if(Stamp(line)<cut || large && size>limit/2) break;
                kept.Add(line);
            }
            kept.Reverse();
            if(kept.Count==0) {File.Delete(path);oldest=DateTime.MaxValue;return;}
            string next=path+".new";
            File.WriteAllText(next,String.Join("\r\n",kept)+"\r\n",Utf8);
            File.Replace(next,path,null);
            oldest=Stamp(kept[0]);
        }
    }
    // control.log: fixed routing labels of the service. Two threads write it.
    static class ControlLog
    {
        internal static Action<string> Open(string folder,string run)
        {
            var gate=new object();
            string path=Path.Combine(folder,"control.log");
            return label=>{
                // An editor that holds the file must not stop the service or hide the cause it was told.
                try { lock(gate) File.AppendAllText(path,DateTime.UtcNow.ToString("O")+" "+run+" "+label+Environment.NewLine); }
                catch(IOException) {} catch(UnauthorizedAccessException) {}
            };
        }
    }
}
