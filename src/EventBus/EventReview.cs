using System;
using System.Threading;
using System.Threading.Tasks;

namespace EveOS
{
    // Opt-in advice for Telegram-owned missions only. No tools, no flight intent,
    // no dispatch and no access to the public Command subscription history.
    sealed partial class Director
    {
        EventBus reviewBus;
        CancellationTokenSource reviewStop;
        Task<string> reviewTurn;
        internal Func<object,CancellationToken,string> ReviewModel=ReadEvent;
        static string ReadEvent(object batch,CancellationToken stop)
        {
            var schema=new {type="object",additionalProperties=false,required=new[]{"reply"},
                properties=new {reply=new {type="string",minLength=1,maxLength=320}}};
            var text=SeniorBrain.ReadOnlyTurn(Prompts.Read("event-review"),schema,
                new object[]{new {type="text",text=Json.Encode(batch)}},stop);
            var response=Json.Parse(text).AsMap();
            response.Only("reply");
            return response.Get("reply") as string;
        }
        void BeginReview(PanelLink worker)
        {
            reviewBus=Events.PrivateChannel();
            reviewBus.ReviewEnabled=true;
            BindEvents(worker,Guid.NewGuid().ToString("N"),reviewBus);
        }
        void EndReview()
        {
            if(reviewBus!=null){reviewBus.Stop();reviewBus=null;}
            if(reviewStop!=null){reviewStop.Cancel();reviewStop=null;}
            reviewTurn=null;
        }
        void TickReview()
        {
            if(link==null || link.Stopping || permit.Revoked || flight.IsCompleted ||
                ShutdownRequested || commandActive!=null){
                EndReview();return;
            }
            if(chat.Count>0 || observation!=null)return;
            if(reviewTurn!=null){
                if(!reviewTurn.IsCompleted)return;
                if(!reviewStop.IsCancellationRequested && reviewTurn.Status==TaskStatus.RanToCompletion &&
                    PilotReports.Valid(reviewTurn.Result))ReviewReply(reviewTurn.Result);
                // Advice only. The pilot flies on, so the reason stays in the logs.
                else {
                    string code=reviewStop.IsCancellationRequested?"timeout":reviewTurn.IsFaulted?Refusal.Code(reviewTurn.Exception):"invalid_reply";
                    trace("review_refused_"+code);Log("ОТКАЗ","Разбор тревоги: "+code);
                }
                reviewStop.Dispose();reviewStop=null;reviewTurn=null;
            }
            var batch=reviewBus.TakeReview();
            if(batch==null)return;
            reviewStop=new CancellationTokenSource(30000);
            var token=reviewStop.Token;
            var read=ReviewModel;
            reviewTurn=Task.Run(()=>{token.ThrowIfCancellationRequested();return read(batch,token);});
        }
    }
}
