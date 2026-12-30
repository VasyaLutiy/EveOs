using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace EveOS
{
    // Owned by a single MCP session. Session.Call serializes access.
    sealed class CaptureProfiles
    {
        static readonly Dictionary<string,string[]> Names = new Dictionary<string,string[]> {
            {"FULL", new string[0]},
            {"STATION", new [] {"Locations","Hangars","Local"}},
            {"EXPLORATION", new [] {"Probe Scanner","D-Scan","Local"}},
            {"HACKING", new [] {"Board","D-Scan","Overview"}},
            {"COMBAT", new [] {"Overview","HUD","Selected Item","Local"}},
            {"NAVIGATION", new [] {"Route","Overview","Local"}}
#if DIRECT_PILOT
            ,{Tabs, new [] {"Tabs"}}
#endif
        };
        // Found on every picture anew, so nobody lays it out (#184).
        internal const string Tabs="TABS";
        internal static readonly Rectangle RightSide=Rectangle.FromLTRB(1376,140,1920,1008);
        public static string[] Choices { get { return Names.Keys.ToArray(); } }
        sealed class Layout
        {
            public int Width, Height, Dpi;
            public List<RegionSpec> Regions;
        }
        readonly Dictionary<string,Layout> saved=new Dictionary<string,Layout>();
        public CaptureProfiles(bool station)
        {
            if (station)
                Save("STATION",1920,1111,120,new List<RegionSpec> {
                    new RegionSpec {Name="Locations", Bounds=new Rectangle(46,463,448,302)},
                    new RegionSpec {Name="Hangars", Bounds=new Rectangle(1651,397,269,214)},
                    new RegionSpec {Name="Local", Bounds=new Rectangle(1289,767,631,344)}
                });
        }
        public object Describe()
        {
            return Names.Select(entry => {
                Layout layout;
                saved.TryGetValue(entry.Key,out layout);
                return new {name=entry.Key, areas=entry.Value, configured=entry.Key=="FULL" || entry.Key==Tabs || layout!=null,
                    geometry=layout==null ? null : new {width=layout.Width,height=layout.Height,dpi=layout.Dpi}};
            }).ToArray();
        }
        public List<RegionSpec> Resolve(string profile,Map args,int width,int height,int dpi)
        {
            if (profile==null) return RegionSpec.Read(args,width,height);
            if (!Names.ContainsKey(profile)) throw new ArgumentException("unknown_profile");
            if (profile=="FULL")
            {
                if (args.ContainsKey("regions")) throw new ArgumentException("full_rejects_regions");
                return RegionSpec.Read(args,width,height);
            }
            if (profile==Tabs)
            {
                if (args.ContainsKey("regions")) throw new ArgumentException("tabs_rejects_regions");
                if (width!=1920 || height!=1008 || dpi!=120) throw new ArgumentException("profile_geometry_mismatch");
                return new List<RegionSpec> {new RegionSpec {Name="Right side",Bounds=RightSide}};
            }
            if (args.ContainsKey("regions"))
            {
                var parts=RegionSpec.Read(args,width,height);
                if (!parts.Select(p=>p.Name).SequenceEqual(Names[profile],StringComparer.OrdinalIgnoreCase))
                    throw new ArgumentException("expected_regions_in_order: "+String.Join(", ",Names[profile]));
                return parts;
            }
            Layout layout;
            if (!saved.TryGetValue(profile,out layout))
                throw new ArgumentException("profile_not_calibrated: "+String.Join(", ",Names[profile]));
            if (layout.Width!=width || layout.Height!=height || layout.Dpi!=dpi)
                throw new ArgumentException("profile_geometry_mismatch");
            return layout.Regions;
        }
        public void Save(string profile,int width,int height,int dpi,List<RegionSpec> parts)
        {
            saved[profile]=new Layout {Width=width,Height=height,Dpi=dpi,Regions=parts};
        }
    }
}
