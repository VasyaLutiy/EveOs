#if DIRECT_PILOT
using System;
using System.Drawing;
using System.Linq;

namespace EveOS {
    // The speed on the HUD together with its unit. In warp the client counts in
    // AU/s, then km/s, then m/s, so the number alone means nothing.
    struct WarpSpeed {
        internal enum Scale {Unread,Metres,Kilometres,Au}
        internal Scale Unit;
        // Null when only the unit is legible, and always for AU/s.
        internal double? Mps;
    }
    static partial class HugePanelReader {
        // The unit is told by the shapes before its slash, which have one place
        // each: "m" alone, "km" joined and taller, "A" and "U" apart.
        internal static WarpSpeed ReadWarpSpeed(Bitmap ship){
            var r=new WarpSpeed();
            if(!Ready || ship.Size!=ShipArea.Size || binding.Value==null)return r;
            var b=new Raster(ship);
            foreach(int threshold in new[]{48,64,80}){
                var ink=Split(b,70,360,70,20,1,threshold);
                Func<int,int,int,int,bool> at=(i,x,w,h)=>Math.Abs(ink[i].x-x)<=1 && Math.Abs(ink[i].w-w)<=1 && Math.Abs(ink[i].h-h)<=1;
                if(ink.Count<2 || ink.Count>3 || !at(ink.Count-1,113,12,11))continue;
                r.Unit=ink.Count==3?at(0,99,6,9) && at(1,106,6,9)?WarpSpeed.Scale.Au:WarpSpeed.Scale.Unread:
                    at(0,102,10,8)?WarpSpeed.Scale.Metres:at(0,96,16,10)?WarpSpeed.Scale.Kilometres:WarpSpeed.Scale.Unread;
                if(r.Unit!=WarpSpeed.Scale.Unread)break;
            }
            if(r.Unit==WarpSpeed.Scale.Metres || r.Unit==WarpSpeed.Scale.Kilometres){
                double? n=SpeedNumber(b);
                r.Mps=r.Unit==WarpSpeed.Scale.Kilometres?n*1000:n;
            }
            return r;
        }
        // "118", "55", "93.6", "5,667", "497,904". A longer number is cut by the
        // left edge of the HUD and stays unread.
        static double? SpeedNumber(Raster b){
            const int left=62,right=125;
            var run=Split(b,left,340,right+3-left,16,1,48);
            if(run.Count==0 || run.Count>7 || run[0].x<=left+1 || run.Last().x+run.Last().w!=right)return null;
            double value=0;
            int digits=0,dot=-1,comma=-1;
            for(int i=0;i<run.Count;i++){
                var g=run[i];
                if(i>0 && g.x-run[i-1].x-run[i-1].w>4)return null;
                if(g.w<=3 && g.h<=5 && g.y>=350){
                    if(digits==0 || dot>=0 || comma>=0)return null;
                    if(g.h<=3)dot=digits;else comma=digits;
                    continue;
                }
                char c=binding.Value.SpeedDigit(g);
                if(c=='?')return null;
                value=value*10+c-'0';digits++;
            }
            // The comma stands before three digits, the dot before one.
            if(comma>=0?digits-comma!=3:digits>3)return null;
            if(dot<0)return value;
            return digits-dot==1?value/10:(double?)null;
        }
        // The picture of the open tab: its name above the bright line. The name
        // is not read. It only has to be the same picture again.
        internal static string OpenTab(Bitmap panel,Rectangle? table){
            if(!table.HasValue)return null;
            var b=new Raster(panel);
            int row=table.Value.Y,x0=0,x1=0;
            for(int y=row-44;y<=row-28;y++){
                if(y<16)continue;
                for(int x=4,from=-1;x<b.w-4;x++){
                    bool lit=b.G(x,y)>=62;
                    if(lit && from<0)from=x;
                    if(lit || from<0)continue;
                    // A line, not a letter: long and nothing just under it.
                    if(x-from>=12 && x-from>x1-x0 && Enumerable.Range(from,x-from).All(i=>b.G(i,y+2)<45 && b.G(i,y-2)<45)){x0=from;x1=x;row=y;}
                    from=-1;
                }
            }
            if(x1==0 || x1-x0>120)return null;
            var ink=new byte[(x1-x0)*14];
            for(int i=0;i<ink.Length;i++)ink[i]=(byte)b.G(x0+i%(x1-x0),row-18+i/(x1-x0));
            return (x1-x0)+":"+Convert.ToBase64String(ink);
        }
        static double TabAlike(byte[] p,int wp,byte[] q,int wq){return Alike(p.Select(x=>(double)x).ToArray(),wp,q.Select(x=>(double)x).ToArray(),wq,14,1);}
        internal static bool SameTab(string a,string c){
            if(a==null || c==null)return false;
            if(a==c)return true;
            int i=a.IndexOf(':'),j=c.IndexOf(':');
            // The line is as wide as the name, give or take the fraction of a pixel
            // the window stands at. At any of them the same one is .91 alike and more,
            // another one .64 at most.
            int wa,wc;
            if(i<1 || j<1 || !int.TryParse(a.Substring(0,i),out wa) || !int.TryParse(c.Substring(0,j),out wc) || Math.Abs(wa-wc)>3 || wa<12 || wc<12)return false;
            byte[] p,q;
            try{p=Convert.FromBase64String(a.Substring(i+1));q=Convert.FromBase64String(c.Substring(j+1));}
            catch(FormatException){return false;}
            return p.Length==wa*14 && q.Length==wc*14 && TabAlike(p,wa,q,wc)>=.80;
        }
        // Rows of the open tab, null when no known table is there. pilots: the
        // rows of the table with the heading Militia, where a side is a colour.
        internal static OverviewContact[] WakeRows(Bitmap panel,out Rectangle? table,out PilotRow[] pilots){string lost;return WakeRows(panel,out table,out pilots,out lost);}
        // lost: the heading that was not found, null when a table was read. A table
        // with it: whole and in sight, but without the heading Militia.
        internal static OverviewContact[] WakeRows(Bitmap panel,out Rectangle? table,out PilotRow[] pilots,out string lost){
            table=null;pilots=null;lost=null;
            if(!Ready)return null;
            int? km,dx;
            HugeOverview.Header layout;
            var rows=Rows(panel,out km,out dx,MotionReaderVersion,out layout);
            if(rows==null)pilots=PilotRows(panel,out layout,out lost);
            if(layout!=null && (rows!=null || pilots!=null || lost!=null))table=new Rectangle(layout.Left,layout.Row,1,1);
            return rows;
        }
    }
}
#endif
