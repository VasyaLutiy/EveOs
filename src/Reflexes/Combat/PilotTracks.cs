using System;
using System.Collections.Generic;
using System.Linq;

namespace EveOS {
    // The pilots of one table from picture to picture, each known by the picture
    // of his name: who is in warp, who is out of it, who leaves. Only those of an
    // attack colour and those whose colour is not recognised. Used by the watcher
    // (#133) and by the ambush (#141). No clock, no input.
    sealed class PilotTracks {
        internal enum Flight {None,Inbound,Landed,Leaving}
        internal sealed class Pilot {
            internal int Ref;
            internal PilotRow Row;
            internal bool Told;
            internal Flight Flight;
            // Out of warp, by his own speed. The client locks nobody in warp.
            internal bool Free;
            internal long SeenAt,FreeAt;
            internal int? LastM;
            internal long Since,SlowAt;
            internal int Swift;
            internal int? Slowest;
            // The row when the speed was at its lowest.
            internal OverviewContact SlowRow;
            internal bool Unsure {get{return Row.Colour==null;}}
        }
        // Rows may be hidden for a moment. Whoever is away longer comes anew.
        internal const int GoneMs=5000;
        // The end of a warp, by the client itself.
        internal const double ExitMps=100;
        // No ship flies like this on its own drive.
        const int SwiftMps=20000;
        // Overview repaints about twice a second.
        const int RepaintMs=600;
        // No warp is watched on the list longer than this.
        const int FlightMs=30000;
        internal const double SameName=HugePanelReader.SameName;
        internal readonly List<Pilot> All=new List<Pilot>();
        // On this very picture: out of the warp that brought him, and still in it.
        internal readonly List<Pilot> Landed=new List<Pilot>(),Coming=new List<Pilot>();
        // How many began to leave on this picture.
        internal int Leaves {get;private set;}
        int next;

        internal void Clear(){All.Clear();Landed.Clear();Coming.Clear();}
        // Null rows: the table was not read, that is no sign of anybody leaving.
        internal void Observe(PilotRow[] rows,long at){
            All.RemoveAll(p=>at-p.SeenAt>GoneMs);
            Landed.Clear();Coming.Clear();Leaves=0;
            var free=All.ToList();
            foreach(var row in (rows??new PilotRow[0]).Where(r=>r.Enemy || r.Colour==null)){
                var p=free.OrderByDescending(x=>HugePanelReader.NameAlike(x.Row.Name,row.Name)).FirstOrDefault(x=>HugePanelReader.NameAlike(x.Row.Name,row.Name)>=SameName);
                if(p==null)All.Add(p=new Pilot{Ref=++next});
                free.Remove(p);
                p.Row=row;p.SeenAt=at;
                if(Lands(p,row,at))Landed.Add(p);
                else if(p.Flight==Flight.Inbound)Coming.Add(p);
                p.LastM=row.Contact.Distance??p.LastM;
            }
        }
        static bool Repainted(OverviewContact a,OverviewContact b){return a.Distance!=b.Distance || a.Radial!=b.Radial || a.Transversal!=b.Transversal;}
        // True on the picture that shows him out of the warp that brought him.
        bool Lands(Pilot p,PilotRow row,long at){
            if(row.SpeedAtLeast>=SwiftMps){
                int? now=row.Contact.Distance;
                bool? closer=row.Closer??(now.HasValue && p.LastM.HasValue && now!=p.LastM?now<p.LastM:(bool?)null);
                p.Swift++;p.Slowest=null;p.Free=false;
                if(closer==false){
                    if(p.Flight!=Flight.Leaving)Leaves++;
                    p.Flight=Flight.Leaving;
                }else if(p.Flight==Flight.Inbound){
                    if(at-p.Since>FlightMs)p.Flight=Flight.Leaving;
                }else if(closer==true && p.Swift>=2){
                    // One picture may be misread.
                    p.Flight=Flight.Inbound;p.Since=at;p.Told=false;
                }
                return false;
            }
            int? speed=row.Contact.Velocity;
            if(!speed.HasValue)return false;
            p.Swift=0;
            if(p.Flight==Flight.Leaving)p.Flight=Flight.None;
            if(p.Free)return false;
            // In warp the speed only falls. The client ends it at 100 m/s, and one
            // who is no slower a repaint later flies on his own drive already. The
            // same row again proves nothing, it may not have been repainted.
            bool rises=speed>p.Slowest*1.03,holds=speed>=p.Slowest*.97 && at-p.SlowAt>=RepaintMs && Repainted(p.SlowRow,row.Contact);
            if(!p.Slowest.HasValue || speed<p.Slowest*.97){p.SlowAt=at;p.SlowRow=row.Contact;}
            p.Slowest=Math.Min(speed.Value,p.Slowest??int.MaxValue);
            if(speed>ExitMps && !rises && !holds)return false;
            p.Free=true;p.FreeAt=at;p.Slowest=null;
            if(p.Flight!=Flight.Inbound)return false;
            p.Flight=Flight.Landed;
            return true;
        }
    }
}
