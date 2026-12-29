using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace EveOS
{
    // Executes a table of rules "conditions, then action". It knows names and
    // numbers only: what can be read and what can be done is told by a list, and
    // a rule that uses anything else is refused at once. What the names mean is
    // the business of whoever makes the list.
    //
    // Readings and state in, at most one action and its reason out. Step is a
    // pure function, it keeps nothing and can reach nothing. A table cannot
    // lift what is built in here:
    // - an unread number makes its condition false;
    // - no action by hand while the caller takes the hands away, and nothing at
    //   all after a stop;
    // - one gesture at a time, and only one that changes something;
    // - a gesture whose effect was not seen is not repeated blindly: it gets
    //   its time first, then only fresh readings and the cooldown of the rule
    //   may lead to a new decision.
    sealed class RuleTable
    {
        internal enum Op { Less, LessOrEqual, Greater, GreaterOrEqual, Equal }
        static readonly Dictionary<string,Op> signs=new Dictionary<string,Op>{
            {"<",Op.Less},{"<=",Op.LessOrEqual},{">",Op.Greater},{">=",Op.GreaterOrEqual},{"==",Op.Equal}};
        internal static Op? Sign(string text){Op op;return text!=null && signs.TryGetValue(text,out op)?op:(Op?)null;}

        internal sealed class Condition {
            internal string Signal;
            internal Op Op;
            internal double Value;
            internal bool Holds(double? read){
                if(!read.HasValue)return false;
                double v=read.Value;
                return Op==Op.Less?v<Value:Op==Op.LessOrEqual?v<=Value:Op==Op.Greater?v>Value:Op==Op.GreaterOrEqual?v>=Value:v==Value;
            }
            public override string ToString(){return Signal+signs.First(x=>x.Value==Op).Key+Value.ToString("0.###",CultureInfo.InvariantCulture);}
        }
        internal class Rule {
            internal string Id,Action;
            internal Condition[] When;
            internal double HoldS,CooldownS;
        }
        // Effect is the signal that proves it and Wanted its value afterwards.
        // Without an effect the action is only words and needs no hands.
        internal sealed class Action {
            internal readonly string Name,Effect;
            internal readonly double Wanted;
            internal Action(string name,string effect=null,double wanted=0){Name=name;Effect=effect;Wanted=wanted;}
        }

        // One look. A name that is missing or null is unread, never zero and
        // never "no".
        internal sealed class Readings {
            internal long At;
            internal IDictionary<string,double?> Values;
            // Number of the thing the hands work on, null when there is none.
            internal int? Subject;
            // Ends everything. NoHands leaves the words.
            internal string Stop,NoHands;
            // Actions the caller forbids now, with the reason.
            internal IDictionary<string,string> Blocked;
            internal double? Read(string name){double? v;return Values!=null && Values.TryGetValue(name,out v)?v:null;}
        }
        // Belongs to Step, the caller only hands it back.
        internal sealed class State {
            internal long? At,BusyUntil;
            internal int? Subject;
            // By rule: since when its conditions hold, and when it fired last.
            internal long?[] Since,Fired;
            // By rule: attempts in a row that never became a gesture, and when the
            // next one may be made.
            internal int[] Vain;
            internal long[] Until;
            // By action: the last gesture, until its effect is seen.
            internal Dictionary<string,Sent> Sent=new Dictionary<string,Sent>();
            internal State Copy(int rules){
                return new State{At=At,BusyUntil=BusyUntil,Subject=Subject,Since=Since==null?new long?[rules]:(long?[])Since.Clone(),
                    Fired=Fired==null?new long?[rules]:(long?[])Fired.Clone(),
                    Vain=Vain==null?new int[rules]:(int[])Vain.Clone(),Until=Until==null?new long[rules]:(long[])Until.Clone(),Sent=new Dictionary<string,Sent>(Sent)};
            }
        }
        // Never changed after it was made, two states may share one.
        internal sealed class Sent {
            internal readonly string Rule;
            internal readonly long At;
            internal readonly bool Told;
            internal Sent(string rule,long at,bool told){Rule=rule;At=at;Told=told;}
        }
        // What became of an earlier gesture.
        internal sealed class Outcome {
            internal string Rule;
            internal bool Seen;
            internal long AfterMs;
            internal object Report(){return new {rule=Rule,seen=Seen,afterMs=AfterMs};}
        }
        internal sealed class Decision {
            internal State Next;
            internal long At;
            // Null when nothing is to be done. Then Reason tells why.
            internal Rule Rule;
            internal long HeldMs;
            internal string Reason;
            // Why each rule stayed silent, null for the one that acts.
            internal string[] Silent;
            internal Outcome[] Outcomes=new Outcome[0];
        }

        readonly Rule[] rules;
        readonly Dictionary<string,Action> actions;
        readonly int gestureMs,gapMs,unconfirmedMs;
        // gestureMs: how long the hands are busy. gapMs: longer without a look,
        // and nothing has held without a break. unconfirmedMs: when an effect
        // that was not seen is reported.
        internal RuleTable(IEnumerable<string> signals,IEnumerable<Action> can,Rule[] table,int gestureMs,int gapMs,int unconfirmedMs){
            actions=can.ToDictionary(a=>a.Name);rules=table;
            this.gestureMs=gestureMs;this.gapMs=gapMs;this.unconfirmedMs=unconfirmedMs;
            var known=new HashSet<string>(signals);
            if(actions.Values.Any(a=>a.Effect!=null && !known.Contains(a.Effect)))throw new ArgumentException("unknown_effect");
            foreach(var r in rules){
                if(!actions.ContainsKey(r.Action))throw new ArgumentException("unknown_action "+r.Action);
                if(r.When.Length==0)throw new ArgumentException("empty_rule "+r.Id);
                var odd=r.When.FirstOrDefault(c=>!known.Contains(c.Signal));
                if(odd!=null)throw new ArgumentException("unknown_signal "+odd.Signal);
            }
        }

        internal Decision Step(Readings r,State before){
            int count=rules.Length;
            if(before.At.HasValue && r.At<=before.At)
                return new Decision{Next=before,At=r.At,Reason="stale_frame",Silent=rules.Select(x=>"stale_frame").ToArray()};
            var s=before.Copy(count);
            var d=new Decision{Next=s,At=r.At,Silent=new string[count]};
            s.At=r.At;
            if(r.At-before.At>gapMs || r.Stop!=null)Array.Clear(s.Since,0,count);
            if(r.Subject!=s.Subject){
                // Another subject, another beginning. A warning does not become
                // news by that.
                s.Subject=r.Subject;s.Sent.Clear();
                for(int i=0;i<count;i++)if(actions[rules[i].Action].Effect!=null){s.Since[i]=s.Fired[i]=null;s.Vain[i]=0;s.Until[i]=0;}
            }
            d.Outcomes=Follow(r,s);
            if(r.Stop!=null){
                d.Reason=r.Stop;
                for(int i=0;i<count;i++)d.Silent[i]=r.Stop;
                return d;
            }
            int acts=-1;
            for(int i=0;i<count;i++){
                var rule=rules[i];
                var no=rule.When.FirstOrDefault(c=>!c.Holds(r.Read(c.Signal)));
                if(no!=null){
                    s.Since[i]=null;
                    d.Silent[i]=(r.Read(no.Signal).HasValue?"not_yet ":"unread ")+no.Signal;
                    continue;
                }
                s.Since[i]=s.Since[i]??r.At;
                string wait=r.At-s.Since[i]<rule.HoldS*1000?"holding":r.At-s.Fired[i]<rule.CooldownS*1000?"cooldown":r.At<s.Until[i]?"not_made":Withheld(actions[rule.Action],r,s);
                // The first one in the order of the table acts, the clocks of
                // the others go on.
                d.Silent[i]=wait??(acts>=0?"after "+rules[acts].Id:null);
                if(d.Silent[i]==null)acts=i;
            }
            if(acts<0){
                d.Reason=d.Silent.FirstOrDefault(x=>x.IndexOf(' ')<0)??"no_rule_applies";
                return d;
            }
            d.Rule=rules[acts];d.Reason="rule "+d.Rule.Id;d.HeldMs=r.At-s.Since[acts].Value;
            // The one before was a gesture, see Unmade.
            if(s.Fired[acts].HasValue)s.Vain[acts]=0;
            s.Fired[acts]=r.At;
            if(actions[d.Rule.Action].Effect!=null){
                s.BusyUntil=r.At+gestureMs;
                s.Sent[d.Rule.Action]=new Sent(d.Rule.Id,r.At,false);
            }
            return d;
        }

        // The decision came to nothing: no key and no button went down. The pause of
        // a rule and the wait for its effect are counted from gestures, so neither
        // begins. The next fit picture may try again at once. A cause that stays is
        // asked after less and less often, at worst as often as the rule may act.
        const int VainMs=500;
        internal State Unmade(State after,Rule rule,long at){
            int i=Array.IndexOf(rules,rule);
            // Another subject since then, so all of this is forgotten already.
            if(i<0 || after.Fired==null || !after.Fired[i].HasValue)return after;
            var s=after.Copy(rules.Length);
            // Another rule may have used the hands since then, that pause stays.
            if(s.BusyUntil==s.Fired[i]+gestureMs)s.BusyUntil=null;
            s.Fired[i]=null;s.Sent.Remove(rule.Action);
            int n=s.Vain[i]++;
            s.Until[i]=n==0?at:at+(long)Math.Min(rule.CooldownS*1000,VainMs*Math.Pow(2,Math.Min(n-1,10)));
            return s;
        }

        // The safeguards of a gesture, null when nothing speaks against it.
        string Withheld(Action a,Readings r,State s){
            if(a.Effect==null)return null;
            if(r.NoHands!=null)return r.NoHands;
            if(!r.Subject.HasValue)return "no_subject";
            double? now=r.Read(a.Effect);
            if(!now.HasValue)return "effect_unread";
            if(now==a.Wanted)return "already";
            string no;
            if(r.Blocked!=null && r.Blocked.TryGetValue(a.Name,out no) && no!=null)return no;
            Sent open;
            if(s.Sent.TryGetValue(a.Name,out open) && r.At-open.At<unconfirmedMs)return "unconfirmed";
            return r.At<s.BusyUntil?"gesture_running":null;
        }
        Outcome[] Follow(Readings r,State s){
            var all=new List<Outcome>();
            foreach(string name in s.Sent.Keys.ToArray()){
                var x=s.Sent[name];
                var a=actions[name];
                if(r.Read(a.Effect)==a.Wanted){
                    all.Add(new Outcome{Rule=x.Rule,Seen=true,AfterMs=r.At-x.At});
                    s.Sent.Remove(name);
                }else if(!x.Told && r.At-x.At>=unconfirmedMs){
                    all.Add(new Outcome{Rule=x.Rule,AfterMs=r.At-x.At});
                    s.Sent[name]=new Sent(x.Rule,x.At,true);
                }
            }
            return all.ToArray();
        }
    }
}
