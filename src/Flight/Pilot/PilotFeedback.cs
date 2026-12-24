using System;
using System.Collections.Generic;
using System.Text;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS
{
    // A corrected request is a new decision after observation. Never replay a failed action.
    static class PilotFeedback
    {
        static readonly HashSet<string> Correctable=new HashSet<string>((
            "invalid_sessionId invalid_sourceFrameId invalid_operationId invalid_cursorId invalid_x invalid_y "+
            "invalid_toX invalid_toY invalid_durationMs invalid_waitAfterMs invalid_dragMs invalid_holdMs invalid_burst invalid_fps "+
            "invalid_modifierLeadMs invalid_modifierTailMs invalid_speed invalid_moveAway invalid_kind invalid_ticks "+
            "invalid_modifier invalid_format invalid_key invalid_regions invalid_name invalid_width invalid_height "+
            "invalid_profile invalid_waitForActiveMs unexpected_field expected_object duplicate_region "+
            "full_rejects_regions profile_not_calibrated expected_regions_in_order unknown_profile "+
            "modifier_required modifier_requires_left_click move_away_requires_plain_left drag_too_short "+
            "target_not_in_source target_not_in_output drag_not_in_source stale_frame expired_frame "+
            "stale_cursor expired_cursor get_cursor_required").Split(' '),StringComparer.Ordinal);
        static readonly HashSet<string> Eligible=new HashSet<string>(new[]{"click","hover","drag","scroll",
            "move_cursor","press_key","shortcut","screenshot"},StringComparer.Ordinal);
        static readonly string[] Counters={"moveAttempts","completedMoves","completedClicks","buttonEvents",
            "keyEvents","wheelEvents","completedPresses","completedSteps","ticksSent"};
        internal static string Reason(Map m)
        {
            string code=m.Get("reason") as string;
            if(code=="order_revoked" || code=="busy") return code;
            return CallTrace.SafeReason(code)??(Equals(m.Get("status"),"stopped")?"mcp_stopped":"mcp_refused");
        }
        internal static bool CanCorrect(string tool,Map m,string session,long effects)
        {
            if(effects!=0 || !Eligible.Contains(tool) || !Correctable.Contains(Reason(m)) ||
                !Equals(m.Get("mode"),"mouse") || !Equals(m.Get("sessionId"),session) ||
                !Equals(m.Get("status"),"rejected") || !Equals(m.Get("inputEvents"),0) ||
                !Equals(m.Get("inputCompleted"),false) || !Equals(m.Get("releaseSucceeded"),true)) return false;
            foreach(string key in Counters)
                if(m.ContainsKey(key) && !Equals(m[key],0)) return false;
            return true;
        }
        static readonly string[] Numeric={"sourceFrameId","x","y","toX","toY","durationMs","dragMs","waitAfterMs",
            "waitForActiveMs","holdMs","modifierLeadMs","modifierTailMs","ticks","width","height","frameId","inputEvents"};
        static readonly string[] Labels={"kind","speed","format","action","profile"};
        static readonly HashSet<string> Values=new HashSet<string>((
            "left right double fast normal png jpeg FULL status preview start stop configure monitor "+
            "prewarp launch recall engage drone_status").Split(' '),StringComparer.Ordinal);
        // Never write raw arguments, IDs, chat, arbitrary strings, keyboard contents or image data.
        internal static string Fields(Map m)
        {
            var b=new StringBuilder();
            foreach(string key in Numeric)
                if(m.ContainsKey(key)) b.Append(" ").Append(key).Append("=").Append(m[key] is int?m[key].ToString():"invalid");
            foreach(string key in Labels)
                if(m.Get(key)!=null) b.Append(" ").Append(key).Append("=").Append(Values.Contains(m[key] as string)?m[key]:"other");
            var burst=m.Get("burst") as Map;
            if(burst!=null) foreach(var k in new[]{"fps","durationMs","capturedFrames","missedFrames"})
                if(burst.Get(k) is int) b.Append(" ").Append(k).Append("=").Append(burst[k]);
            if(m.ContainsKey("moveAway")) b.Append(" moveAway=").Append(m["moveAway"] is bool?m["moveAway"].ToString():"invalid");
            foreach(string key in new[]{"operationId","sessionId","cursorId"})
                if(m.Get(key)!=null) {
                    string id=m[key] as string;
                    b.Append(" ").Append(key).Append("=").Append(String.IsNullOrWhiteSpace(id)||id.Length>96?"invalid":"present");
                }
            return b.ToString();
        }
        internal static object Feedback(string tool,string code,Map result=null)
        {
            var key=tool=="press_key"?result:null;
            return new {success=false,contentItems=new[]{new {type="inputText",text=Json.Encode(new {
                tool,status="rejected",reason=code,inputEvents=0,inputCompleted=false,releaseSucceeded=true,
                keyVariant=key==null?null:key.Get("keyVariant"),missingField=key==null?null:key.Get("missingField"),
                unexpectedField=key==null?null:key.Get("unexpectedField"),
                canCorrect=true,requiresFreshObservation=true,
                recovery="No input sent. Inspect a NEW full eveos_screenshot first. For move_cursor then use get_cursor. "+
                    "Reassess the target. Only if still needed, issue a corrected call with a fresh source and new operationId where required. "+
                    (tool=="press_key"?"Use only the fields of the indicated key variant. ":
                    "Use integer client pixels, durationMs 0..1500 and waitAfterMs 0..3000. hover has no operationId. ")+
                    "Do not replay the old call."
            })}}};
        }
    }
}
