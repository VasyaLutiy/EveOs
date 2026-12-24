using System;

namespace EveOS {
    // A recommendation for one verified contact. The host owns all input checks.
    internal enum RangeMode { Unknown, Stopped, Orbit, KeepAtRange }
    internal enum RangeIntent { Observe, Maintain, Orbit, KeepAtRange }

    internal sealed class RangePolicy {
        internal readonly int MinM,MaxM,ResumeM,OrbitM,KeepM;

        internal RangePolicy(int minM,int maxM,int resumeOffsetM,int orbitM,int keepM){
            if(minM<=0 || maxM<=minM || resumeOffsetM<=0 || resumeOffsetM>maxM-minM)
                throw new ArgumentException("invalid_range");
            MinM=minM;MaxM=maxM;ResumeM=minM+resumeOffsetM;
            if(orbitM<minM || orbitM>maxM || keepM<ResumeM || keepM>maxM)
                throw new ArgumentException("invalid_setpoint");
            OrbitM=orbitM;KeepM=keepM;
        }

        internal RangeIntent Decide(int? distanceM,RangeMode mode){
            if(!distanceM.HasValue || distanceM<=0 ||
                (mode!=RangeMode.Orbit && mode!=RangeMode.KeepAtRange && mode!=RangeMode.Stopped))
                return RangeIntent.Observe;
            if(distanceM<MinM)
                return mode==RangeMode.KeepAtRange?RangeIntent.Maintain:RangeIntent.KeepAtRange;
            if(mode==RangeMode.Orbit || (distanceM<ResumeM && mode==RangeMode.KeepAtRange))
                return RangeIntent.Maintain;
            return RangeIntent.Orbit;
        }
    }
}
