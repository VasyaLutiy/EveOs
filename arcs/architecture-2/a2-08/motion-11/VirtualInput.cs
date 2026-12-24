#if !LAB_OFFLINE
#error Offline simulator only
#endif
using System;

namespace EveOS.Lab {
    // The flight loop orders intent and feedback. The device also accepts revocation
    // independently, including while a producer is paused between Down and Up.
    sealed class VirtualDevice {
        readonly object gate=new object();
        readonly Action<int,string,string,string> emit;
        string held,owner,closed;
        internal VirtualDevice(Action<int,string,string,string> record){emit=record;}
        internal string Closed {get{lock(gate)return closed;}}
        internal string Held {get{lock(gate)return held;}}
        internal bool Down(int ms,string action,string ticket){
            lock(gate){
                if(closed!=null || held!=null)return false;
                held=action;owner=ticket;
                emit(ms,"input_down",held,owner);
                return true;
            }
        }
        internal bool Up(int ms,string ticket){
            lock(gate){
                if(held==null || owner!=ticket)return false;
                Release(ms);return true;
            }
        }
        void Release(int ms){
            string action=held,id=owner;
            held=owner=null;
            emit(ms,"input_up",action,id);
        }
        internal bool Tap(int ms,string action,string ticket){
            return Down(ms,action,ticket) && Up(ms,ticket);
        }
        internal void Close(int ms,string reason){
            lock(gate){
                if(closed!=null)return;
                closed=reason;
                emit(ms,"input_closed",reason,null);
                if(held!=null)Release(ms);
            }
        }
    }

    // One writer (the virtual host). A selection authorizes only its own
    // follow-up key, on a later fresh frame in the same revision.
    sealed class VirtualInput {
        readonly Action<int,string,string,string> emit;
        internal readonly VirtualDevice Device;
        internal string Prepared {get;private set;}
        internal string RecallId {get;private set;}
        internal int RecallAt {get;private set;}
        internal int RecallConfirmedAt {get;private set;}
        internal bool Recalling {get{return RecallId!=null && RecallConfirmedAt<0;}}
        int serial,selectedAt,selectedFrame,selectedRev;
        string selection;
        internal VirtualInput(Action<int,string,string,string> record){
            emit=record;Device=new VirtualDevice(record);
            RecallAt=RecallConfirmedAt=-1;
        }
        internal void Cancel(int ms){
            if(Prepared==null)return;
            emit(ms,"click_cancelled",Prepared,selection);
            Prepared=selection=null;
        }
        internal bool Select(int ms,int frame,int revision,string key){
            if(Prepared!=null || Recalling || Device.Closed!=null)return false;
            string id="combat-"+(++serial);
            if(!Device.Tap(ms,"Type",id))return false;
            selection=id;Prepared=key;selectedAt=ms;selectedFrame=frame;selectedRev=revision;
            emit(ms,"virtual_select",key,id);
            return true;
        }
        internal bool Commit(int ms,int frame,int revision,string key){
            if(Prepared==null)return false;
            if(Recalling || Device.Closed!=null || Prepared!=key || frame<=selectedFrame ||
               revision!=selectedRev || ms<=selectedAt || ms-selectedAt>500){
                Cancel(ms);return false;
            }
            string id=selection;
            Prepared=selection=null;
            if(!Device.Tap(ms,key,id)){
                emit(ms,"unconfirmed",key,id);return false;
            }
            emit(ms,"virtual_key",key,id);return true;
        }
        // One pre-authorized recall per exercise. A repeated signal or a late
        // duplicate from the pilot can never generate a second gesture.
        internal string Recall(int ms,string signal,int observedAt){
            if(Device.Closed!=null)return "closed";
            if(RecallId!=null)return signal==RecallId?"duplicate":"already_recalled";
            if(String.IsNullOrEmpty(signal) || observedAt<0 || ms<observedAt || ms-observedAt>500)
                return "stale_recall";
            Cancel(ms);
            RecallId=signal;RecallAt=ms;
            if(!Device.Tap(ms,"recall",signal)){
                Device.Close(ms,"recall_interrupted");return "interrupted";
            }
            emit(ms,"virtual_recall","drones",signal);
            return "sent";
        }
        internal bool Feedback(int ms,string signal){
            if(Device.Closed!=null || !Recalling || RecallId!=signal || ms<=RecallAt)return false;
            RecallConfirmedAt=ms;emit(ms,"recall_confirmed","in_bay",signal);return true;
        }
        internal void Close(int ms,string reason){
            Device.Close(ms,reason);Cancel(ms);
            if(Recalling)emit(ms,"unconfirmed","recall",RecallId);
        }
    }
}
