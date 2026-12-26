using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace EveOS
{
    // From three captured regions to one ChaseRule.Observation. The replay of a
    // recording and the live observer both use it, so they cannot drift apart.
    // Pixels in, numbers out. No capture and no input.
    static class ChaseSight
    {
        internal static readonly Rectangle PanelArea=new Rectangle(1376,0,544,610);
        // What the recorded ship flies without MWD. The rule learns the speed of
        // another one from the screen.
        internal const int CruiseMps=423;

        internal sealed class Reading {
            internal ChaseRule.Observation Seen;
            internal HugePanelReader.Measurement Panel;
            internal double Glow;
        }
        internal static ChaseRule.Intent Intent(int limitKm){
            return new ChaseRule.Intent{CruiseMps=CruiseMps,Until=long.MaxValue,LimitM=limitKm*1000};
        }
        internal static Reading Read(Bitmap cards,Bitmap panel,Bitmap ship,long at){
            using(var full=new Bitmap(1920,1008)){
                using(var g=Graphics.FromImage(full)){
                    g.DrawImage(panel,PanelArea,0,0,544,610,GraphicsUnit.Pixel);
                    g.DrawImage(ship,HugePanelReader.ShipArea,0,0,640,406,GraphicsUnit.Pixel);
                }
                var r=HugePanelReader.ReadFull(full,true);
                // The round MWD icon, without the space behind its corners.
                double glow=0;
                int points=0;
                for(int y=-23;y<=23;y++)for(int x=-23;x<=23;x++){
                    if(x*x+y*y>=24*24)continue;
                    var c=ship.GetPixel(386+x,286+y);
                    glow+=(c.R+c.G+c.B)/3.0;points++;
                }
                glow/=points;
                return new Reading{Panel=r,Glow=glow,Seen=new ChaseRule.Observation{At=at,
                    Rows=ChaseRule.Enemies(r.Contacts),Cards=HugePanelReader.ReadCardArea(cards),Mode=r.Mode,Caption=r.Caption,Stopping=r.Stopping,
                    RangeKm=r.RangeKm,OwnMps=r.Evidence==null?null:r.Evidence.OwnSpeedMps,MwdOn=ChaseRule.Lit(glow)}};
            }
        }

        // One frame of a recording: 0001-1.png cards, -2 Selected Item and
        // Overview, -3 ship HUD, and its line in log.jsonl.
        internal sealed class Entry {
            internal int N;
            internal long At;
            internal string Files,Line;
        }
        static readonly Regex cursorTime=new Regex("sampledUtc\\\\\":\\\\\"([^\\\\]+)\\\\\".*\"n\":(\\d+)");
        static readonly Regex ownTime=new Regex("\"atMs\":(\\d+)");
        internal static IEnumerable<Entry> Recording(string dir){
            DateTime? start=null;
            foreach(string text in File.ReadLines(Path.Combine(dir,"log.jsonl"))){
                var m=cursorTime.Match(text);
                if(!m.Success)continue;
                int n=int.Parse(m.Groups[2].Value);
                string files=Path.Combine(dir,n.ToString("0000"));
                if(!File.Exists(files+"-3.png"))continue;
                var at=DateTime.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture,DateTimeStyles.AdjustToUniversal);
                if(!start.HasValue)start=at;
                // The observer writes the time its own decision was based on.
                var own=ownTime.Match(text);
                yield return new Entry{N=n,Files=files,Line=text,
                    At=own.Success?long.Parse(own.Groups[1].Value):(long)(at-start.Value).TotalMilliseconds};
            }
        }
    }
}
