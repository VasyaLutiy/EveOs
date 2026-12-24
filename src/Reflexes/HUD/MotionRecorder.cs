#if DSCAN && COMBAT_REFLEX
using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace EveOS
{
    // Offline calibration channel only. Never supplies control, predictions or a frameId.
    sealed class MotionRecorder
    {
        readonly string id=Guid.NewGuid().ToString("N");
        readonly string debugRun;
        readonly long start;
        readonly SpeedReader speed;
        StreamWriter writer;
        long last=-1,maxGap;
        int count,speeds,ranges,radials,modules;
        string state="recording";
        internal bool Active { get { return writer!=null; } }
        const string Header="utc,elapsed_ms,gap_ms,source,speed_m_s,speed_score,selected_m,overview_row_y,overview_m,radial_m_s,mwd,mwd_raw,cap_pct,hud,capture_ms,debug_run";
        internal MotionRecorder(long started,string run)
        {
            start=started;debugRun=run;
            try {
                speed=new SpeedReader();
                CombatNumbers.Warm();
            } catch(Exception){throw new InvalidOperationException("motion_assets_unavailable");}
            try {
                string directory=Path.Combine(LogFiles.DirectoryPath,"Motion");
                Directory.CreateDirectory(directory);
                string path=Path.Combine(directory,"motion-"+id+".csv");
                writer=new StreamWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read),
                    new UTF8Encoding(false));
                writer.AutoFlush=true;
                writer.WriteLine(Header);
            } catch(Exception){
                Close("write_failed");
                throw new InvalidOperationException("motion_log_unavailable");
            }
        }
        internal void Close(string reason)
        {
            if(writer==null)return;
            state=reason;
            try{writer.Dispose();}catch(Exception){state="write_failed";}
            writer=null;
        }
        internal object Summary()
        {
            return new {id,state,rows=count,speedSamples=speeds,distanceSamples=ranges,
                radialSamples=radials,mwdSamples=modules,maxGapMs=maxGap,debugRun};
        }
        // No Windows OCR on the timer. Read the line adjacent to the Selected Item name.
        internal static int? Distance(Bitmap frame)
        {
            int meters=CombatVision.SelectedDistance(frame,CombatVision.ItemLeft(frame),allowFallback:false);
            return meters>0?(int?)meters:null;
        }
        internal static void Overview(Bitmap frame,int? selected,out int? row,out int? range,out int? radial)
        {
            row=range=radial=null;
            // Calibrated General and compact layouts. A hover or a second selection
            // must not silently attach a different contact's velocity to this range.
            for(int y=230;y<=268;y+=19){
                if(!CombatVision.Highlight(frame,y))continue;
                if(row.HasValue){row=null;return;}
                row=CombatVision.Highlight(frame,y-11)?y-4:y;
            }
            if(!row.HasValue)return;
            range=CombatNumbers.OverviewDistance(frame,row.Value);
            if(selected.HasValue && range.HasValue && Math.Abs(selected.Value-range.Value)<=1000)
                radial=CombatNumbers.Radial(frame,row.Value);
        }
        internal void Sample(Bitmap frame,ShipHud hud,string filteredMwd,long at,DateTime utc,string source,long? captureMs)
        {
            if(!Active || at<start || at<=last)return;
            int? row=null,range=null,radial=null,selected=null;
            double? value=null;
            double confidence=0;
            try {
                if(hud.Visible)value=speed.Read(frame,out confidence);
                selected=Distance(frame);
                Overview(frame,selected,out row,out range,out radial);
            }catch(Exception){Close("analysis_failed");return;}
            long gap=last<0?0:at-last;
            try {
                writer.WriteLine(String.Format(CultureInfo.InvariantCulture,
                    "{0:O},{1},{2},{3},{4:0.0},{5:0.000},{6},{7},{8},{9},{10},{11},{12},{13},{14},{15}",
                    utc,at-start,gap,source,value,confidence,selected,row,range,radial,
                    filteredMwd,hud.Mwd,hud.Cap,hud.Confidence,captureMs,debugRun));
            }catch(Exception){Close("write_failed");return;}
            last=at;maxGap=Math.Max(gap,maxGap);count++;
            if(value.HasValue)speeds++;
            if(selected.HasValue)ranges++;
            if(radial.HasValue)radials++;
            if(filteredMwd!="unknown")modules++;
        }
    }

    // At 120 DPI / 100% UI the centered m/s suffix moves with the format.
    // Correlate normalized green-channel patches. No extrapolation across misses.
    sealed class SpeedReader
    {
        sealed class Glyph
        {
            internal string Label;
            internal double[] Shape;
        }
        readonly Glyph[] digits;
        readonly Glyph[][] units;
        static readonly string[] Formats={"u2","u3","ud","u4"};
        internal SpeedReader()
        {
            var path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","assets","motion","astero-speed.csv");
            var all=File.ReadAllLines(path).Select(line=>{
                var parts=line.Split(',');
                var shape=Convert.FromBase64String(parts[1]).Select(x=>(double)x).ToArray();
                if(parts.Length!=2 || shape.Length!=(parts[0].Length==1?40:160))
                    throw new InvalidDataException("motion_glyph");
                return new Glyph{Label=parts[0],Shape=Normalize(shape)};
            }).ToArray();
            digits=all.Where(g=>g.Label.Length==1).ToArray();
            units=Formats.Select(label=>all.Where(g=>g.Label==label).ToArray()).ToArray();
            if(String.Concat(digits.Select(g=>g.Label).Distinct().OrderBy(x=>x))!="0123456789" ||
                units.Any(group=>group.Length==0) || all.Any(g=>g.Label.Length!=1 && !Formats.Contains(g.Label)))
                throw new InvalidDataException("motion_bank");
        }
        static double[] Normalize(double[] a)
        {
            double mean=a.Average(),sum=0;
            for(int i=0;i<a.Length;i++){a[i]-=mean;sum+=a[i]*a[i];}
            double norm=Math.Sqrt(Math.Max(1,sum));
            for(int i=0;i<a.Length;i++)a[i]/=norm;
            return a;
        }
        static double[] ReadPatch(Bitmap b,int x,int width)
        {
            var a=new double[width*8];
            for(int i=0;i<a.Length;i++)a[i]=b.GetPixel(x+i%width,966+i/width).G;
            return Normalize(a);
        }
        static double Score(double[] a,double[] b)
        {
            double score=0;
            for(int i=0;i<a.Length;i++)score+=a[i]*b[i];
            return score;
        }
        static readonly int[] Suffix={962,964,965,966};
        static readonly int[][] Slots={new[]{944,952},new[]{942,948,954},
            new[]{941,947,954},new[]{939,944,950,956}};
        internal double? Read(Bitmap frame,out double confidence)
        {
            confidence=0;
            if(frame.Width!=1920 || frame.Height!=1008)return null;
            var matches=new double[4];
            // Compare the best sample of each format. Two variants of one
            // suffix must never count as competing formats in the margin test.
            for(int i=0;i<units.Length;i++){
                var patch=ReadPatch(frame,Suffix[i],20);
                matches[i]=units[i].Max(g=>Score(g.Shape,patch));
            }
            int format=Array.IndexOf(matches,matches.Max());
            Array.Sort(matches);
            confidence=matches[3];
            if(confidence<.81 || confidence-matches[2]<.07)return null;
            int value=0;
            foreach(int x in Slots[format]){
                var a=ReadPatch(frame,x,5);
                var scores=new double[10];
                foreach(var g in digits){
                    int k=g.Label[0]-'0';
                    scores[k]=Math.Max(scores[k],Score(g.Shape,a));
                }
                int digit=Array.IndexOf(scores,scores.Max());
                Array.Sort(scores);
                confidence=Math.Min(confidence,scores[9]);
                if(scores[9]<.76 || scores[9]-scores[8]<.055)return null;
                value=value*10+digit;
            }
            if(format==0)return value/10.0;
            if(format==2)return value>=100?(double?)(value/10.0):null;
            return value>=(format==1?100:1000)?(double?)value:null;
        }
    }
}
#endif
