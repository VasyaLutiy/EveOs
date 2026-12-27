using System;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;
using Ticket=EveOS.OperatorInbox.Ticket;

namespace EveOS
{
    sealed partial class Director
    {
        // The Director event loop is the sole writer. Each asynchronous continuation
        // keeps the address of its own sender, never that of the most recent speaker.
        Ticket replyTo,flightReply,lookReply,questionReply;
        bool localHint;
        void WithSender(Ticket to,Action callback)
        {
            var previous=replyTo;
            replyTo=to;
            try{callback();}
            finally{replyTo=previous;}
        }
        void ReplyTo(Ticket to,string text,string kind="reply")
        {
            if(to==null){SayTelegram(text);return;}
            if(!Telegram.Safe(text) || text.Contains(p.Token)){
                trace("reply_unavailable");Log("ОТКАЗ","reply_unavailable");
                to.Complete("reply_unavailable");return;
            }
            Log("СТАРШАЯ · локально",text);
            to.Complete(kind,text);
        }
        void ReviewReply(string text)
        {
            if(flightReply==null)SayTelegram(text);
            else if(Telegram.Safe(text) && !text.Contains(p.Token))flightReply.Notice("attention",text);
        }
        void EndQuestion(long now,PilotReports.Snapshot answer)
        {
            var to=questionReply;
            questionReply=null;
            if(answer!=null)ReplyTo(to,answer.Status(now));
            else ReplyTo(to,"Малая завершила поручение без отдельного ответа на вопрос.");
        }
        void CancelQuestion()
        {
            if(questionReply!=null){questionReply.Complete("cancelled");questionReply=null;}
        }
        object OperatorMessage(Map request,bool online,long now,bool demo)
        {
            if(Events==null || Events.Inbox==null)return DenyCommand("operator_disabled");
            if(request.Str("action")=="operator_status"){
                request.Only("action");
                return new {ok=true,mode=demo?"simulation":"live",online,epoch=commandEpoch};
            }
            request.Only("action id epoch text");
            string id=request.Str("id");
            if(!CommandId(id))return DenyCommand("invalid_id");
            if(!online)return DenyCommand("offline");
            string text=request.Get("text") as string;
            if(!Telegram.Safe(text) || text.Contains(p.Token) ||
                text.Any(c=>Char.IsControl(c) && c!='\r' && c!='\n' && c!='\t'))
                return DenyCommand("invalid_message");
            text=text.Trim();
            string lower=text.ToLowerInvariant();
            if(lower=="/shutdown" || lower=="/forget" || lower.StartsWith("/remember "))
                return DenyCommand("telegram_admin_only");
            if(!Equals(request.Get("epoch"),commandEpoch))return DenyCommand("stale_epoch");
            string error;
            var ticket=Events.Inbox.Accept(id,out error);
            if(ticket==null)return DenyCommand(error);
            // Never synthesize an update_id, advance the Telegram offset or pulse the lease.
            Log("ОПЕРАТОР · локально",text);
            WithSender(ticket,()=>HandleText(text,now,now));
            return new {ok=true,id,accepted=true,mode=demo?"simulation":"live"};
        }
    }
}
