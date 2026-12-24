#if DSCAN
using System;
using System.Collections.Generic;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    sealed partial class KeyboardProfile
    {
        HashSet<string> grantedSlots;
        readonly HashSet<string> emptySlots=new HashSet<string>();

        // Absence of a match is not evidence of an empty slot. Only a separate
        // statement about the fit can supply that information.
        void ReadEmptySlots(Map file)
        {
            if(!file.ContainsKey("emptySlots"))return;
            var empty=file["emptySlots"] as object[];
            if(empty==null || empty.Length>8)throw new ArgumentException("invalid_empty_slots");
            foreach(var item in empty){
                var position=item as string;
                if(position==null || !System.Text.RegularExpressions.Regex.IsMatch(position,@"\Amiddle-[1-8]\z") ||
                    !emptySlots.Add(position))throw new ArgumentException("invalid_empty_slots");
            }
        }
        object[] MiddleSlots(ShipHud frame,bool pressAllowed)
        {
            var result=new object[8];
            var huge=frame==null?null:frame.Huge;
            for(int n=1;n<=8;n++){
                string slot="middle-"+n;
                bool missionAllowed=pressAllowed && (grantedSlots==null || grantedSlots.Contains(slot));
                var bound=missionAllowed?slots.SingleOrDefault(s=>s.Str("slot")==slot):null;
                string module=bound==null?null:bound.Str("module");
                string source=bound==null?null:bound.Str("source");
                string key=bound==null?null:bound.Str("key");
                string binding=!missionAllowed?"restricted":bound==null?"unmapped":source=="candidate"?"candidate":"verified";
                string visibility=huge!=null?huge.MiddleVisibility(n):frame!=null && frame.Matched?"unsupported":"unknown";
                string observedModule=null,state="unknown",presence="unknown";
                if(visibility=="visible"){
                    var icon=huge.MwdSlot.Name==slot?huge.MwdSlot:huge.CloakSlot.Name==slot?huge.CloakSlot:null;
                    if(icon!=null){
                        observedModule=icon==huge.MwdSlot?"mwd":"cloak";
                        state=huge.IconState(icon);
                        presence="present";
                    }else if(emptySlots.Contains(slot))presence="empty";
                }
                bool conflict=observedModule!=null && (emptySlots.Contains(slot) ||
                    module!=null && observedModule!=module);
                if(conflict)binding="conflict";
                string reason=null,status="blocked";
                if(!missionAllowed)reason="mission_denied";
                else if(conflict)reason="binding_conflict";
                else if(n==4 && bound==null)reason="system_shortcut";
                else if(visibility=="unsupported")reason="unsupported_geometry";
                else if(frame!=null && huge==null)reason="hud_unrecognized";
                else if(huge!=null && visibility!="visible")reason="slot_not_visible";
                else if(presence=="empty")reason="no_module";
                else if(bound==null)reason="unmapped";
                else if(frame==null)reason="frame_required";
                else if(observedModule==null)reason="icon_unknown";
                else if(state=="unknown")reason="module_state_uncertain";
                else if(source=="candidate"){status="verify_binding";reason="binding_unconfirmed";}
                else status="recheck";
                result[n-1]=new {slot,visibility,presence,observedModule,state,module,key,source,binding,
                    missionAllowed,systemRestriction=n==4?"Alt+F4":null,status,reason};
            }
            return result;
        }
    }
}
#endif
