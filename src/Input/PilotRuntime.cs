#if DSCAN
using System;
using System.Threading;

namespace EveOS {
    // Resolve once at the host boundary. Consumers receive only their own settings.
    internal sealed class PilotRuntime {
        internal readonly KeyBindings Keys;
        internal readonly TargetSelectionPolicy TargetSelection;
        readonly AttackProfile attack;
        internal PilotRuntime(PilotProfile profile):this(profile,
            new[]{"Alt+C","Alt+P","Ctrl+D"},new[]{"Ctrl"},true){}
        internal PilotRuntime(PilotProfile profile,string[] combos,string[] modifiers,bool arrows){
            TargetSelection=profile.TargetSelection;
            attack=profile.Attack;
            Keys=new KeyBindings(combos,modifiers,new CombatProfile(),arrows,true,profile);
        }

        static readonly Lazy<PilotRuntime> defaults=new Lazy<PilotRuntime>(()=>new PilotRuntime(PilotProfile.Load()));
#if DIRECT_PILOT
        static PilotRuntime direct;
        internal static void ConfigureDirect(PilotRuntime runtime){
            if(runtime==null || Interlocked.CompareExchange(ref direct,runtime,null)!=null)
                throw new InvalidOperationException("pilot_profile_already_set");
            AttackProfile.Use(runtime.attack);
        }
#endif
        internal static PilotRuntime Current {get{
#if DIRECT_PILOT
            if(direct!=null)return direct;
#endif
            return defaults.Value;
        }}
    }
}
#endif
