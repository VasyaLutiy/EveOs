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
                // Ships may have different modules here, always with the same key.
                var here=slots.Where(s=>missionAllowed && s.Str("slot")==slot).ToArray();
                string seen=huge==null || huge.MiddleVisibility(n)!="visible"?null:huge.At(slot);
                var likely=here.Any(s=>s.Str("module")==seen)?here.Where(s=>s.Str("module")==seen).ToArray():Likely(here,huge);
                var bound=likely.FirstOrDefault();
                string module=likely.Length==1?bound.Str("module"):null;
                string source=bound==null?null:bound.Str("source");
                string key=bound==null?null:bound.Str("key");
                string binding=!missionAllowed?"restricted":bound==null?"unmapped":source=="candidate"?"candidate":"verified";
                string visibility=huge!=null?huge.MiddleVisibility(n):frame!=null && frame.Matched?"unsupported":"unknown";
                string observedModule=seen,state="unknown",presence="unknown";
                if(visibility=="visible"){
                    if(observedModule!=null){
                        state=huge.IconState(huge.Module(observedModule));
                        presence="present";
                    }else if(emptySlots.Contains(slot))presence="empty";
                }
                bool conflict=observedModule!=null && (emptySlots.Contains(slot) ||
                    bound!=null && observedModule!=module);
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
                result[n-1]=new {slot,visibility,presence,observedModule,state,module,oneOf=likely.Length>1?likely.Select(s=>s.Str("module")).ToArray():null,key,source,binding,
                    missionAllowed,systemRestriction=n==4 && key!="Alt+F4"?"Alt+F4":null,status,reason};
            }
            return result;
        }
    }
}
#endif
