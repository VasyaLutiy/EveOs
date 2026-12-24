#if DSCAN
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace EveOS {
    // For NPC ranking only. No input grant, detector thresholds or movement setpoints.
    internal sealed class TargetSelectionPolicy {
        internal static readonly TargetSelectionPolicy Default=new TargetSelectionPolicy(20000,2000,2000);
        internal readonly int ThreatM,LookAheadMs,SwitchAdvantageM;
        TargetSelectionPolicy(int threat,int horizon,int advantage){
            if(threat<1 || threat>500000 || horizon<0 || horizon>5000 ||
                advantage<0 || advantage>500000)
                throw new InvalidDataException("pilot_profile_target_selection_range");
            ThreatM=threat;LookAheadMs=horizon;SwitchAdvantageM=advantage;
        }
        static int Number(IDictionary<string,string> fields,string key){
            string text;
            int n;
            if(!fields.TryGetValue(key,out text) ||
                !int.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out n) ||
                n.ToString(CultureInfo.InvariantCulture)!=text)
                throw new InvalidDataException("pilot_profile_target_selection_"+key);
            return n;
        }
        internal static TargetSelectionPolicy Parse(IDictionary<string,string> fields){
            if(fields.Count!=3)throw new InvalidDataException("pilot_profile_target_selection_fields");
            return new TargetSelectionPolicy(Number(fields,"threatM"),Number(fields,"lookAheadMs"),
                Number(fields,"switchAdvantageM"));
        }
        internal object Report(){
            return new {version=1,threatM=ThreatM,lookAheadMs=LookAheadMs,switchAdvantageM=SwitchAdvantageM};
        }
        internal static TargetSelectionPolicy Restore(Map fields){
            fields.Only("version threatM lookAheadMs switchAdvantageM");
            fields.Num("version",1,1);
            return new TargetSelectionPolicy(fields.Num("threatM",1,500000),fields.Num("lookAheadMs",0,5000),
                fields.Num("switchAdvantageM",0,500000));
        }
        // Render only validated numbers. No YAML text becomes a model instruction.
        internal string Briefing(){
            return String.Format(CultureInfo.InvariantCulture,
                "Only when tasked to rank hostile NPCs with free target choice, prefer incoming aggression, then a visible lock. "+
                "Within the same tier prioritize range <= {0} m now or projected {1} ms ahead, then smaller projected range. "+
                "If any radial in that tier is missing, compare current ranges for the tier. "+
                "Within the same risk class retain the selected contact unless the alternative is at least {2} m closer. "+
                "Respect explicit targets and task limits. Ranking never authorizes input or changes movement setpoints.",
                ThreatM,LookAheadMs,SwitchAdvantageM);
        }
    }
}
#endif
