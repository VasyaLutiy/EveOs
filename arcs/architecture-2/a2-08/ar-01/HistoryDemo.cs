#if !LAB_OFFLINE
#error Build only for the offline AR-01 experiment
#endif
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace EveOS.Lab {
    // One immutable version of a single-target replay. An event is a change,
    // not a copy of every measurement. No device, pilot or input authority.
    sealed class HistoryDemo {
        sealed class Sample {
            public readonly int n,t,d;
            public readonly int? v;
            public Sample(int number,int ms,int distance,int? radial){
                n=number;t=ms;d=distance;v=radial;
            }
        }
        sealed class Change {
            public readonly int seq,n,t,d;
            public readonly string kind;
            public Change(int id,Sample s,string key){
                seq=id;n=s.n;t=s.t;d=s.d;kind=key;
            }
        }
        sealed class Packet {
            public string run;
            public int after,through,lost;
            public Sample latest;
            public Change[] events;
        }
        sealed class Journal {
            readonly int capacity;
            readonly string run;
            readonly Queue<Change> items=new Queue<Change>();
            readonly object gate=new object();
            int head;
            Sample latest;
            internal Journal(string id,int limit){
                if(limit<1)throw new ArgumentOutOfRangeException("limit");
                capacity=limit;run=id;
            }
            static string Zone(int d){return d<20000?"near":d>30000?"far":"band";}
            void Add(Sample s,string kind){
                if(items.Count==capacity)items.Dequeue();
                items.Enqueue(new Change(++head,s,kind));
            }
            internal void Publish(Sample s){
                lock(gate){
                    if(latest!=null){
                        if(s.t<=latest.t || s.n!=latest.n+1)throw new InvalidDataException("sample_order");
                        if(Zone(s.d)!=Zone(latest.d))Add(s,Zone(s.d));
                        if(latest.v<0 && s.v>0)Add(s,"opening");
                        if(latest.v>0 && s.v<0)Add(s,"closing");
                    }
                    latest=s;
                }
            }
            internal Packet Read(string id,int after){
                lock(gate){
                    if(id!=run || after<0 || after>head || latest==null)
                        throw new InvalidOperationException("wrong_cursor");
                    int first=items.Count==0?head+1:items.Peek().seq;
                    return new Packet{run=run,after=after,through=head,lost=Math.Max(0,first-1-after),latest=latest,
                                events=items.Where(e=>e.seq>after).ToArray()};
                }
            }
        }

        static void Check(bool b,string what){if(!b)throw new InvalidDataException(what);}
        static void Reject(Action call){
            try{call();}catch(InvalidOperationException){return;}
            throw new InvalidDataException("cursor_accepted");
        }
        static int Number(string s){return int.Parse(s,CultureInfo.InvariantCulture);}
        static void Main(string[] args){
            var csv=File.ReadAllLines(args[0]);
            Check(csv.Length==677 && csv[0]=="elapsed_ms,speed_m_s,selected_m,overview_row_y,overview_m,radial_m_s,mwd,cap_pct","fixture");
            int origin=Number(csv[1].Split(',')[0]);
            const string run="motion10";
            var journal=new Journal(run,256);
            var tiny=new Journal(run,1);
            var rows=new List<Sample>();
            var heads=new List<int>();
            var json=new JavaScriptSerializer();
            for(int i=1;i<csv.Length;i++){
                string[] c=csv[i].Split(',');
                var sample=new Sample(i,Number(c[0])-origin,Number(c[2]),c[5]==""?(int?)null:Number(c[5]));
                journal.Publish(sample);
                tiny.Publish(sample);
                rows.Add(sample);
                var packet=journal.Read(run,0);
                heads.Add(packet.through);
                if(i!=361)continue;
                int after=heads[337];
                var slice=journal.Read(run,after);
                Check(rows[337].t==60832 && sample.t==64974 && rows[337].d==20000 && sample.d==20000,
                      "endpoints");
                Change[] events=slice.events;
                Check(slice.lost==0 && events.Length==3 && events[0].kind=="near" && events[0].t==60990 &&
                      events[1].kind=="opening" && events[1].t==62203 && events[2].kind=="band" &&
                      events[2].t==64974,"round_trip");
                Check(json.Serialize(slice)==json.Serialize(journal.Read(run,after)),"repeat_read");
                var next=journal.Read(run,slice.through);
                Check(next.events.Length==0,"duplicate");
                var gap=tiny.Read(run,after);
                Check(gap.lost==2 && gap.latest.n==361 && gap.events.Length==1,"gap");
                Reject(()=>journal.Read("old-session",after));
                Reject(()=>journal.Read(run,heads[360]+1));
                Console.WriteLine(json.Serialize(slice));
            }
            var all=journal.Read(run,0);
            Check(all.lost==0,"demo_capacity");
            var data=json.Serialize(new {rows,heads,all.events});
            string template=File.ReadAllText(args[1]);
            Check(template.Contains("__DATA__"),"template");
            File.WriteAllText(args[2],template.Replace("__DATA__",data));
            Console.WriteLine("OK: {0} samples, {1} changes, repeated read, cursor, overflow, wrong run",rows.Count,heads.Last());
        }
    }
}
