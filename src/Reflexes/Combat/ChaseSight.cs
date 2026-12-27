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
        // Speeds a ship may have without its module. Also the limits of the option.
        internal const int MinCruise=20,MaxCruise=3000;
        // cruiseMps is the speed of this ship and fit, null when nobody told.
        internal static ChaseRule.Intent Intent(int limitKm,int? cruiseMps=null,ChaseRule.Propulsion propulsion=ChaseRule.Propulsion.Unknown){
            if(cruiseMps<MinCruise || cruiseMps>MaxCruise)throw new ArgumentOutOfRangeException("cruiseMps");
            return new ChaseRule.Intent{CruiseMps=cruiseMps??CruiseMps,CruiseKnown=cruiseMps.HasValue,Propulsion=propulsion,
                StaysOn=propulsion==ChaseRule.Propulsion.Afterburner,
                Until=long.MaxValue,LimitM=limitKm*1000};
        }
        internal static ChaseRule.Propulsion? Propulsion(string word){
            return word=="mwd"?ChaseRule.Propulsion.Mwd:word=="ab"?ChaseRule.Propulsion.Afterburner:(ChaseRule.Propulsion?)null;
        }
        // The first place of the middle row. The client puts a cyan mark over
        // the icon of a working module, beside it under the mouse. The mark is
        // the same for every module. That a module is off is known only for the
        // MWD icon, any other one stays unread until the ship is described.
        static bool? Module(Bitmap ship,out double glow){
            var p=HugeOverview.Raster.Pixels(ship);
            int points=0,mark=0,bright=0;
            glow=0;
            for(int y=-26;y<=26;y++)for(int x=-26;x<=26;x++){
                int c=p[(286+y)*ship.Width+386+x],r=c>>16&255,g=c>>8&255,b=c&255,far=x*x+y*y;
                // Round, without the space behind its corners.
                if(far<24*24){glow+=(r+g+b)/3.0;points++;}
                if(far<17*17 && Math.Min(r,Math.Min(g,b))>=130)bright++;
                if(y<=-20 && Math.Abs(x)<=4 && b>115 && b-r>30 && g-r>20)mark++;
            }
            glow/=points;
            return Lit(glow,bright,mark);
        }
        // glow is the mean brightness, bright the light points of the drawing,
        // mark the cyan points over it. Recorded: idle MWD 74-79 with 221-223
        // points, under the mouse 86 with 238. A countdown hides the drawing.
        internal static bool? Lit(double glow,int bright,int mark){
            if(mark>=12)return bright>=160?true:(bool?)null;
            if(glow>=88 && bright>=236)return true;
            return glow>=73 && glow<=79 && Math.Abs(bright-222)<=2?false:(bool?)null;
        }
        // The first reading compiles the readers. Nobody should wait for that.
        internal static void Warm(){
            using(var a=new Bitmap(580,140))using(var b=new Bitmap(544,610))using(var c=new Bitmap(640,406))Read(a,b,c,0);
        }
        internal static Reading Read(Bitmap cards,Bitmap panel,Bitmap ship,long at){
            using(var full=new Bitmap(1920,1008)){
                using(var g=Graphics.FromImage(full)){
                    g.DrawImage(panel,PanelArea,0,0,544,610,GraphicsUnit.Pixel);
                    g.DrawImage(ship,HugePanelReader.ShipArea,0,0,640,406,GraphicsUnit.Pixel);
                }
                var r=HugePanelReader.ReadFull(full,true);
                double glow;
                bool? on=Module(ship,out glow);
                return new Reading{Panel=r,Glow=glow,Seen=new ChaseRule.Observation{At=at,
                    Rows=ChaseRule.Enemies(r.Contacts),Cards=HugePanelReader.ReadCardArea(cards),Mode=r.Mode,Caption=r.Caption,Stopping=r.Stopping,
                    RangeM=r.RangeM,OwnMps=r.Evidence==null?null:r.Evidence.OwnSpeedMps,MwdOn=on}};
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
