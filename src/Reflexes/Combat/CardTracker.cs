using System;
using System.Linq;

namespace EveOS
{
    // Run-local identity of locked target cards. The client fills places from
    // the right and closes a gap itself, then makes another card active. So a
    // vanished card ends every identity instead of guessing who has moved.
    sealed class CardTracker
    {
        // With MWD one printed update was 2,650 m away from the previous one.
        internal const int StepM=4000,GapMs=1500;
        internal sealed class Track {
            internal int Ref;
            internal TargetCard Card;
            internal int Distance;
            internal long ReadAt;
            // From the last picture on which this card showed its own distance. A card
            // without one may already be somebody else's (#176).
            internal double[][] Name;
            internal int NameLines;
        }
        internal Track[] Tracks {get;private set;}
        // Cards on the last readable frame, with or without an identity.
        internal int Count {get;private set;}
        long seenAt;
        int next;
        internal CardTracker(){Tracks=new Track[0];}

        // Null cards mean an unreadable frame, not an empty target list. known: a
        // longer step of this card is explained by the row of its pilot.
        internal void Observe(TargetCard[] cards,long captured,Func<TargetCard,bool> known=null){
            var old=Tracks;
            if(cards==null || captured-seenAt>GapMs)old=new Track[0];
            if(cards==null){Tracks=old;return;}
            seenAt=captured;Count=cards.Length;
            // Cards without an identity are not in old, so its length alone does
            // not tell that the place of a named one still exists.
            bool same=old.All(t=>{
                if(t.Card.Slot>=cards.Length)return false;
                var c=cards[t.Card.Slot];
                return c.Distance.HasValue?Math.Abs(c.Distance.Value-t.Distance)<=StepM || known!=null && known(c):captured-t.ReadAt<=GapMs;
            });
            Tracks=cards.Select(c=>{
                bool own=c.Distance.HasValue && !c.Lent;
                var t=same?old.FirstOrDefault(o=>o.Card.Slot==c.Slot):null;
                // Never name a card before its first distance is read.
                if(t==null && !c.Distance.HasValue)return null;
                var n=new Track{Ref=t==null?++next:t.Ref,Card=c,
                    Distance=c.Distance??t.Distance,ReadAt=c.Distance.HasValue?captured:t.ReadAt,
                    Name=t==null || own?c.Name:t.Name,NameLines=t==null || own?c.NameLines:t.NameLines};
                return n;
            }).Where(t=>t!=null).ToArray();
        }
        internal object Report(){
            return Tracks.Select(t=>new {cardRef=t.Ref,slot=t.Card.Slot,active=t.Card.Active,
                distanceM=t.Card.Distance,covered=t.Card.Covered}).ToArray();
        }
    }
}
