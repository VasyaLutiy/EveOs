#if !DSCAN || (!CAPTURE_ONLY && !(MANAGED_FLIGHT && MOUSE_ONLY))
#error Requires simulator or explicit managed flight build
#endif
using System;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Collections.Generic;
using System.Globalization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    sealed class Profile
    {
        public string Token;
        public long Bot,Chat,User,Offset,Revision,Observed;
        public string Last="ready",Fact="Поручений пока нет.",Preference="";
        public bool Running,Pending;
        public bool Locked;
        public Mission Mission;
        public List<string> Recent=new List<string>();
    }

    sealed class Vault : IDisposable
    {
        readonly string file;
        readonly FileStream exclusive;
        internal Vault(string root)
        {
            Directory.CreateDirectory(root);
            file=Path.Combine(root,"operator.bin");
            exclusive=new FileStream(Path.Combine(root,"running.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        }
        internal bool Exists { get { return File.Exists(file); } }
        internal void Save(Profile profile)
        {
            var clear=Encoding.UTF8.GetBytes(Json.Encode(profile));
            string tmp=file+".new";
            try {
                var encrypted=ProtectedData.Protect(clear,null,DataProtectionScope.CurrentUser);
                using(var output=new FileStream(tmp,FileMode.Create,FileAccess.Write,FileShare.None)) {
                    output.Write(encrypted,0,encrypted.Length);
                    output.Flush(true);
                }
                if(Exists) File.Replace(tmp,file,null); else File.Move(tmp,file);
            } finally { Array.Clear(clear,0,clear.Length); }
        }
        internal Profile Load()
        {
            var bytes=ProtectedData.Unprotect(File.ReadAllBytes(file),null,DataProtectionScope.CurrentUser);
            try {
                var profile=new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Profile>(Encoding.UTF8.GetString(bytes));
                if(profile==null || profile.Chat<=0 || profile.User<=0 || profile.Bot<=0 || profile.Offset<0)
                    throw new InvalidDataException();
                return profile;
            } finally { Array.Clear(bytes,0,bytes.Length); }
        }
        internal void Unlink() { File.Delete(file); File.Delete(file+".new"); }
        public void Dispose() { exclusive.Dispose(); }
    }

    sealed class TelegramFailure : Exception
    {
        internal readonly int Code;
        internal TelegramFailure(int code) : base("Telegram unavailable") { Code=code; }
    }

    sealed class Telegram
    {
        readonly string token;
        internal Telegram(string value)
        {
            if(value==null || !Regex.IsMatch(value,@"\A[0-9]{5,20}:[A-Za-z0-9_-]{25,128}\z"))
                throw new TelegramFailure(401);
            token=value;
        }
        object Post(string method,object args)
        {
            try {
                var request=(HttpWebRequest)WebRequest.Create("https://api.telegram.org/bot"+token+"/"+method);
                request.Method="POST";
                request.AllowAutoRedirect=false;
                request.ContentType="application/json; charset=utf-8";
                request.Timeout=10000;
                request.ReadWriteTimeout=10000;
                var body=Encoding.UTF8.GetBytes(Json.Encode(args));
                request.ContentLength=body.Length;
                using(var s=request.GetRequestStream()) s.Write(body,0,body.Length);
                using(var response=request.GetResponse())
                using(var r=new StreamReader(response.GetResponseStream(),Encoding.UTF8)) {
                    var data=Json.Parse(r.ReadToEnd()).AsMap();
                    if(!Equals(data.Get("ok"),true)) throw new TelegramFailure(0);
                    return data["result"];
                }
            } catch(WebException e) {
                using(var response=e.Response as HttpWebResponse)
                    throw new TelegramFailure(response==null?0:(int)response.StatusCode);
            } catch(TelegramFailure) { throw; }
            catch { throw new TelegramFailure(0); } // Never log the request URL or exception.
        }
        internal Map Identity()
        {
            var bot=Post("getMe",new {}).AsMap();
            if(!Equals(bot.Get("is_bot"),true)) throw new TelegramFailure(401);
            if(!Equals(Post("getWebhookInfo",new {}).AsMap().Get("url"),"")) throw new TelegramFailure(409);
            return bot;
        }
        internal object[] Poll(long offset)
        {
            return (object[])Post("getUpdates",new {offset,limit=30,timeout=2,allowed_updates=new[]{"message"}});
        }
        internal void Send(long chat,string text)
        {
            if(chat<=0 || !Safe(text) || text.Contains(token)) throw new InvalidDataException();
            Post("sendMessage",new {chat_id=chat,text,link_preview_options=new {is_disabled=true}});
        }
        internal static bool Safe(string text)
        {
            return !String.IsNullOrWhiteSpace(text) && text.Length<=2400 &&
                !Regex.IsMatch(text,@"(?i)(?:[0-9]{5,20}:[a-z0-9_-]{25,}|sk-(?:or-|proj-)?[a-z0-9_-]{15,}|wsk_live_|bearer\s+\S+|data:image|base64,|[a-z0-9+/]{180,})");
        }
    }

    sealed class Incoming
    {
        internal long Id,Date,User,Chat;
        internal string Text;
        internal static long Number(object x) { return x is int || x is long ? Convert.ToInt64(x,CultureInfo.InvariantCulture) : -1; }
        internal static Incoming Parse(Map update)
        {
            var m=update.Get("message") as Map;
            if(m==null || update.ContainsKey("edited_message") || m.ContainsKey("forward_origin") ||
                m.ContainsKey("forward_date") || m.ContainsKey("forward_from") || m.ContainsKey("sender_chat") ||
                m.ContainsKey("via_bot") || m.ContainsKey("edit_date") || m.ContainsKey("is_automatic_forward")) return null;
            var from=m.Get("from") as Map;
            var chat=m.Get("chat") as Map;
            var text=m.Get("text") as string;
            if(chat==null || from==null || !Equals(from.Get("is_bot"),false) ||
                !Equals(chat.Get("type"),"private") || !Telegram.Safe(text)) return null;
            var item=new Incoming {Id=Number(update.Get("update_id")),User=Number(from.Get("id")),
                Chat=Number(chat.Get("id")),Date=Number(m.Get("date")),Text=text.Trim()};
            return item.Id>=0 && item.Chat>0 && item.User>0 && item.Date>0?item:null;
        }
        // Why a message of the bound operator was dropped. Strangers get neither an answer nor a record.
        internal static string Dropped(Map update,Profile profile)
        {
            var m=update.Get("message") as Map;
            var from=m==null?null:m.Get("from") as Map;
            var chat=m==null?null:m.Get("chat") as Map;
            if(from==null || chat==null || Number(from.Get("id"))!=profile.User || Number(chat.Get("id"))!=profile.Chat ||
                !Equals(chat.Get("type"),"private")) return null;
            var text=m.Get("text") as string;
            if(text==null) return "message_not_text";
            return Telegram.Safe(text) && !text.Contains(profile.Token)?"message_forwarded":"message_unsafe";
        }
        internal bool Bound(Profile profile) { return Chat==profile.Chat && User==profile.User; }
        internal bool Fresh(long now,long since) { return Date>=since && Date<=now+5 && now-Date<=90; }
    }
}
