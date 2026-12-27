using System;
using System.Collections.Generic;
using System.Linq;

namespace EveOS
{
    // "The shield lasts less than 30 s." Percent and time only, so it needs no
    // number of the ship. Recharge is part of every reading: the loss is net.
    //
    // Damage comes in volleys, and one reading may be off by a point or more.
    // So every span up to 12 s that ends now is charged with its biggest single
    // step and with the reading error of both ends, and what is still lost
    // counts. With regular volleys that is the time between them, and a single
    // blow is no rate at all. A shorter span than 5 s counts as 5: a burst
    // must not look like a rate that lasts.
    sealed class ShieldTime
    {
        internal const int WarnS=30;
        const int ShortestMs=5000,WindowMs=12000;
        // Largest error against the combat log, see TELEMETRY.md. A tooltip is
        // exact, but it may stand beside a reading of the arc.
        const double Error=.5;
        sealed class Point {internal long At;internal double Pct,Doubt;}
        readonly List<Point> past=new List<Point>();
        bool before;
        long? shortAt;
        // At most this long at the rate that is proven. Null without a proven loss.
        internal double? LeftS {get;private set;}
        // From the warning until the loss has stayed away for a whole window.
        internal bool Short {get{return shortAt.HasValue;}}

        // True once per episode. An unread shield is no reading: call it only
        // with a number.
        internal bool Observe(long at,double pct,double doubt){
            past.RemoveAll(p=>at-p.At>WindowMs);
            var now=new Point{At=at,Pct=pct,Doubt=Math.Max(Error,doubt)};
            past.Add(now);
            LeftS=null;
            double rate=0,step=0;
            for(int i=past.Count-2;i>=0;i--){
                var p=past[i];
                step=Math.Max(step,p.Pct-past[i+1].Pct);
                rate=Math.Max(rate,(p.Pct-pct-step-p.Doubt-now.Doubt)*1000/Math.Max(ShortestMs,at-p.At));
            }
            if(rate>0)LeftS=pct/rate;
            bool low=pct<=0 || LeftS<WarnS;
            if(pct<=0)LeftS=0;
            bool twice=low && before;
            before=low;
            if(twice){
                bool first=!Short;
                shortAt=at;
                return first;
            }
            if(at-shortAt>WindowMs)shortAt=null;
            return false;
        }
    }
}
